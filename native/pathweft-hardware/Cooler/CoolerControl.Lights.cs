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
                else device.UploadLights(CoolerLights.Program(cfg.Lights, cfg.Colours.Select(Rgb.Parse).ToArray(), cfg.LightSpeed, cfg.Brightness));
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
        var s = d.Status;
        return new
        {
            ok = true, model = d.Model, product = d.Product.ToString("X4"), info = d.Info,
            live = s == null ? null : new
            {
                gear = s.Gear, max_gear = s.MaxGear, realtime = s.Realtime, current_rpm = s.CurrentRpm, target_rpm = s.TargetRpm,
                smart_start_stop = s.SmartStartStop,
            },
        };
    }
}
