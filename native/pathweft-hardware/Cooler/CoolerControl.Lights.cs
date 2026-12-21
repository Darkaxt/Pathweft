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

    private sealed record LightWrites(long Total, DateOnly Day, int AccentToday, long Uncertain = 0,
        Dictionary<string, int> AccentByDate = null)
    {
        // Migrate the first ledger format without dropping its last charged day. Keep every charged date.
        static string Key(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        public int Reserved(DateOnly day) => AccentByDate?.GetValueOrDefault(Key(day)) ?? (Day == day ? AccentToday : 0);
        public LightWrites Reserve(DateOnly day, int today)
        {
            var byDate = AccentByDate == null ? new Dictionary<string, int>() : new Dictionary<string, int>(AccentByDate);
            if (AccentByDate == null && AccentToday > 0) byDate[Key(Day)] = AccentToday;
            byDate[Key(day)] = today + 1;
            return this with { Day = day, AccentToday = today + 1, Uncertain = Uncertain + 1, AccentByDate = byDate };
        }
    }
    private LightWrites lightWrites;
    private bool lightWritesDirty, lightWritesUnavailable;
    private volatile bool accentReplayPending;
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

    private bool SaveLightWrites(LightWrites writes)
    {
        try
        {
            string tmp = LightWritesPath + ".tmp";
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, writes, Protocol.Json);
                stream.Flush(flushToDisk: true);
            }
            // Durable replacement: the acknowledgement of a reservation must survive a service restart.
            if (!MoveFileEx(tmp, LightWritesPath, 0x1 | 0x8)) // REPLACE_EXISTING | WRITE_THROUGH
                throw new IOException("Replacing the light upload ledger failed (Win32 " + System.Runtime.InteropServices.Marshal.GetLastPInvokeError() + ").");
            lightWrites = writes;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write("Cooler: cannot save the light upload count: " + ex.Message);
            return false;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string from, string to, int flags);

    private DateOnly LightCommitDay()
    {
        lock (sync) return DateOnly.FromDateTime(clock ?? DateTime.Now);
    }

    private DateOnly LightCommitDayAfterReservation()
    {
        lock (sync)
        {
            // Console fixture clock: advance at this exact boundary without racing the file flush.
            if (clockAfterLightReservation is DateTime after)
            {
                clock = after;
                clockAfterLightReservation = null;
            }
            return DateOnly.FromDateTime(clock ?? DateTime.Now);
        }
    }

    private void UploadProgram(CoolerConfig cfg, bool automatic)
    {
        var program = CoolerLights.Program(cfg.Lights,
            cfg.Colours.Select(c => Rgb.Parse(c == "accent" ? cfg.AccentRgb ?? "FFFFFF" : c)).ToArray(), cfg.LightSpeed, cfg.Brightness);
        var count = ReadLightWrites();
        if (!device.UploadLights(program, automatic ? CheckBudget : null, automatic ? Reserve : null)) return;

        var confirmed = count with { Total = count.Total + 1, Uncertain = count.Uncertain - (automatic ? 1 : 0) };
        if (!lightWritesUnavailable && SaveLightWrites(confirmed)) lightWritesDirty = false;
        else if (!lightWritesUnavailable)
        {
            // Leave the durable reservation intact and retain this known confirmation for a later ledger save.
            lightWrites = confirmed;
            lightWritesDirty = true;
            log.Write("Cooler: light upload confirmed, but its confirmed total is not yet durable.");
        }

        void CheckBudget() => CheckDay(LightCommitDay());

        void Reserve()
        {
            DateOnly day = LightCommitDay();
            int today = CheckDay(day);
            var reserved = count.Reserve(day, today);
            if (!SaveLightWrites(reserved)) throw new CoolerException("The accent light upload could not reserve its daily allowance.");
            lightWritesDirty = false;
            count = reserved;
            // Recheck after the durable flush, not before. A rollover never sends a commit charged to the wrong date.
            if (LightCommitDayAfterReservation() != day)
                throw new CoolerException("The local date changed while reserving the accent upload; no flash commit was sent.");
        }

        int CheckDay(DateOnly day)
        {
            if (lightWritesUnavailable) throw new CoolerException("The cooler light upload count could not be read.");
            if (lightWritesDirty && !SaveLightWrites(count)) throw new CoolerException("The cooler light upload count could not be saved.");
            lightWritesDirty = false;
            int today = count.Reserved(day);
            if (today < 10) return today;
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
        if (!current.UsesAccent || !current.Enabled || device == null || !device.HasLightStrip || !replayed || !lightsApplied || thrmRunning || suspended || shutDown)
            return Answer("waiting");
        if (nextRgb == current.AccentRgb && !accentReplayPending) return Answer("applied");
        var next = current.Clone();
        next.AccentRgb = nextRgb;
        UploadProgram(next, automatic: true);
        if (nextRgb != current.AccentRgb) Save(next);
        accentReplayPending = false;
        lock (sync) lightsError = null;
        return Answer("applied");
    }

    private void ApplyLights(CoolerConfig cfg, bool explicitApply = false)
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
                else if (cfg.UsesAccent && (!explicitApply || cfg.AccentRgb == null))
                {
                    // A replay must wait for the user-session host to supply a currently settled RGB.
                    ResetSmartLight();
                    accentReplayPending = true;
                    lightsApplied = true;
                    return;
                }
                else UploadProgram(cfg, automatic: false);
            }
            catch (CoolerException) { lightPreset = -1; throw; }
            ResetSmartLight();
        }
        accentReplayPending = false;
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
        return DeviceInfoPayload(d);
    }

    private object DeviceInfoPayload(CoolerDevice d)
    {
        var writes = ReadLightWrites();
        var s = d.Status;
        return new
        {
            ok = true, model = d.Model, family = d.IsBs1 ? "bs1" : "bs23", transport = d.Transport == CoolerTransport.Ble ? "ble" : "usb", product = d.Product.ToString("X4"), info = d.Info,
            light_uploads = lightWritesUnavailable ? (long?)null : writes.Total,
            light_uploads_uncertain = writes.Uncertain,
            light_uploads_unsaved = lightWritesDirty,
            live = s == null ? null : new
            {
                gear = s.Gear, max_gear = s.MaxGear, realtime = s.Realtime, current_rpm = s.CurrentRpm, target_rpm = s.TargetRpm,
                smart_start_stop = s.SmartStartStop,
            },
        };
    }
}
