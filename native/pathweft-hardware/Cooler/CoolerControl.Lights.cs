using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace Pathweft.Hardware.Cooler;

// The lights (presets, bands, the by-temperature light) and Device information (split from CoolerControl.cs, audit
// issue 147).
internal sealed partial class CoolerControl
{
    private void ResetSmartLight()
    {
        lightBand = lightPreset = pendingPreset = -1;
        lightBands = null;
        pendingSince = lastLightTry = 0;
    }

    private sealed record LightWrites(long Total, DateOnly Day, int AccentToday);
    private LightWrites lightWrites;
    private bool lightWritesDirty, lightWritesUnavailable;
    private DateOnly capReported;
    private string LightWritesPath => Path.Combine(Path.GetDirectoryName(path)!, "cooler-light-writes.json");

    private LightWrites ReadLightWrites()
    {
        if (lightWrites != null) return lightWrites;
        try { return lightWrites = JsonSerializer.Deserialize<LightWrites>(File.ReadAllText(LightWritesPath), Protocol.Json) ?? throw new JsonException(); }
        catch (FileNotFoundException) { return lightWrites = new(0, default, 0); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log.Write("Cooler: cannot read the light upload count: " + ex.GetType().Name);
            lightWritesUnavailable = true;
            return lightWrites = new(0, default, 0);
        }
    }

    private void SaveLightWrites()
    {
        try
        {
            string tmp = LightWritesPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(lightWrites, Protocol.Json));
            FileReplace.Move(tmp, LightWritesPath);
            lightWritesDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lightWritesDirty = true;
            log.Write("Cooler: cannot save the light upload count: " + ex.GetType().Name);
        }
    }

    private void UploadProgram(CoolerConfig cfg, bool automatic)
    {
        var program = CoolerLights.Program(cfg.Lights,
            cfg.Colours.Select(c => Rgb.Parse(c == "accent" ? cfg.AccentRgb ?? "FFFFFF" : c)).ToArray(), cfg.LightSpeed, cfg.Brightness);
        var day = DateOnly.FromDateTime(DateTime.Now);
        var count = ReadLightWrites();
        int today = count.Day == day ? count.AccentToday : 0;
        if (!device.UploadLights(program, automatic ? CheckBudget : null)) return;
        lightWrites = new(count.Total + 1, day, today + (automatic ? 1 : 0));
        if (!lightWritesUnavailable) SaveLightWrites();

        void CheckBudget()
        {
            if (lightWritesUnavailable) throw new CoolerException("The cooler light upload count could not be read.");
            if (lightWritesDirty) SaveLightWrites();
            if (lightWritesDirty) throw new CoolerException("The cooler light upload count could not be saved.");
            if (today < 10) return;
            if (capReported != day)
            {
                capReported = day;
                log.Write("Cooler: accent light upload refused: daily limit reached.");
            }
            throw new CoolerException("The daily limit for accent light uploads has been reached.");
        }
    }

    private object SetAccent(JsonElement request, string rgb)
    {
        if (request.EnumerateObject().Any(p => p.Name is not ("op" or "v" or "accent_rgb")))
            throw new CoolerException("An automatic accent update must be sent on its own.");
        string nextRgb = Rgb.Parse(rgb).ToString();
        var current = config;
        if (!current.UsesAccent || !current.Enabled || device == null || !device.HasLightStrip || !replayed || thrmRunning || suspended || shutDown)
            return Answer("waiting");
        if (nextRgb == current.AccentRgb) return Answer("applied");
        var next = current.Clone();
        next.AccentRgb = nextRgb;
        UploadProgram(next, automatic: true);
        Save(next);
        return Answer("applied");
    }

    private void ApplyLights(CoolerConfig cfg)
    {
        // THRM's HasLightStrip: only the Pro models take light commands.
        if (!device.HasLightStrip) { ResetSmartLight(); lightsApplied = true; return; }
        if (cfg.Lights == "smart_temp")
        {
            // THERM-30 (THRM applySmartTemperatureLightLocked): already running on this connection, it is not started again;
            // new bands or hysteresis only make the next reading choose its band afresh.
            if (lightBands != null && lightPreset >= 0)
            {
                if (!lightBands.SequenceEqual(cfg.Bands) || lightHysteresis != cfg.BandHysteresis)
                {
                    lightBands = [.. cfg.Bands];
                    lightHysteresis = cfg.BandHysteresis;
                    lightBand = pendingPreset = -1;
                    pendingSince = lastLightTry = 0;
                }
            }
            else
            {
                ResetSmartLight();
                device.SetPreset(cfg.Bands[0].Preset, activate: true);
                lightBand = 0;
                lightPreset = cfg.Bands[0].Preset;
                lightBands = [.. cfg.Bands];
                lightHysteresis = cfg.BandHysteresis;
            }
        }
        else
        {
            // Audit issue 81: a refused change away from the lights by temperature keeps its tracking (the setting stays
            // saved as it was); the shown preset is unknown, so the next reading sends it again.
            try
            {
                if (cfg.Lights == "off") device.LightsOff();
                else if (!cfg.UsesAccent || cfg.AccentRgb != null) UploadProgram(cfg, automatic: false);
            }
            catch (CoolerException) { lightPreset = -1; throw; }
            ResetSmartLight();
        }
        lightsApplied = true;
        lock (sync) lightsError = null;
    }

    /// THERM-30: a port of THRM's updateSmartTemperatureLightLocked, once per control step with a temperature.
    private void UpdateSmartLight(int temp)
    {
        int index = CoolerLights.Select(lightBands, lightHysteresis, temp, lightPreset >= 0 ? lightBand : -1);
        int next = lightBands[index].Preset;
        long now = Stopwatch.GetTimestamp();
        if (lightPreset >= 0 && next == lightPreset)
        {
            lightBand = index;
            pendingPreset = -1;
            pendingSince = 0;
            if (lastLightTry == 0) lastLightTry = now;
            return;
        }
        if (lastLightTry != 0)
        {
            if (pendingPreset != next) { pendingPreset = next; pendingSince = now; }
            if (Stopwatch.GetElapsedTime(pendingSince) < LightConfirm || Stopwatch.GetElapsedTime(lastLightTry) < LightSpacing) return;
        }
        lastLightTry = now;
        // THRM monitoring_tick.go: a light failure is logged and the temperature decision continues.
        try { device.SetPreset(next, activate: false); }
        catch (CoolerException ex)
        {
            lightPreset = -1;
            lock (sync) lightsError = "Lights: " + ex.Message;
            log.Write("Cooler: switching the light band failed: " + ex.Message);
            return;
        }
        pendingPreset = -1;
        pendingSince = 0;
        lightPreset = next;
        lightBand = index;
        lock (sync) lightsError = null;
    }

    /// THERM-30 (THRM RefreshDeviceSettings): the cooler's own description, read again when refresh is set. The serial and
    /// device ID go only to the asking client (the Cooling tab's Device information), never to the log.
    private object DeviceInfo(JsonElement request)
    {
        var d = device;
        if (d == null) throw new CoolerException("The cooler is not connected.");
        if (request.TryGetProperty("refresh", out var r) && r.ValueKind == JsonValueKind.True) d.Query();
        var writes = ReadLightWrites();
        var s = d.Status;
        return new
        {
            ok = true, model = d.Model, product = d.Product.ToString("X4"), info = d.Info,
            light_uploads = lightWritesUnavailable ? (long?)null : writes.Total,
            live = s == null ? null : new
            {
                gear = s.Gear, max_gear = s.MaxGear, realtime = s.Realtime, current_rpm = s.CurrentRpm, target_rpm = s.TargetRpm,
                smart_start_stop = s.SmartStartStop,
            },
        };
    }
}
