using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace Pathweft.Hardware.Cooler;

// Plug-in, sleep and resume, shutdown and the Lenovo Fn+Q takeover (split from CoolerControl.cs, audit issue 147).
internal sealed partial class CoolerControl
{
    /// THERM-29 (THRM powernotify, handleDeviceArrival): Windows reports a cooler plugged in: connect now instead of waiting out
    /// the backoff. While asleep or after a wake without you it only renews the quiet hold; after Disconnect it does nothing.
    public void DeviceArrived() => work.Add(() =>
    {
        if (shutDown || userDisconnected || device != null) return;
        if (suspended)
        {
            if (deferring && resumeWanted) { quietHeld = false; lastQuietTry = 0; }
            return;
        }
        log.Write("Cooler: Windows reports a cooler plugged in; connecting now.");
        reconnectIndex = 0;
        nextConnect = 0;
    });

    public void Suspend()
    {
        // THERM-33 (THRM system_device.go): recorded at the notice, before the cooler is handed off.
        Timeline.Add(CoolerTimeline.Resume, CoolerTimeline.SystemSuspended);
        resumeRecorded = false;
        var done = new ManualResetEventSlim();
        work.Add(() =>
        {
            try
            {
                EndTest("suspended");
                CoolerConfig cfg;
                lock (sync) cfg = config;
                if (device != null && !device.Broken && cfg.SuspendTurnOff)
                {
                    // THERM-28 (THRM powerOffDeviceOutputsForSuspend): each output separately, so one failure leaves the others.
                    // Each step is logged (THRM logs the power-off too), so a cooler still running in sleep can be traced.
                    log.Write("Cooler: going to sleep; turning the fan, lights and gear light off.");
                    if (Try("fan off before sleep", () => device.SetRpm(0))) log.Write("Cooler: fan off before sleep: done.");
                    if (device.HasLightStrip && Try("lights off before sleep", device.LightsOff)) log.Write("Cooler: lights off before sleep: done.");
                    if (!device.IsBs1 && Try("gear light off before sleep", () => device.SetGearLight(false))) log.Write("Cooler: gear light off before sleep: done.");
                }
                else log.Write(device == null || device.Broken ? "Cooler: going to sleep with no cooler connected." : "Cooler: going to sleep; the fan and lights stay as they are (Fan and lights off while asleep is off).");
                // THRM resumeReconnectWanted: the cooler is taken back after a wake only if Pathweft was driving it.
                resumeWanted = cfg.Enabled && !thrmRunning && !userDisconnected;
                deferring = false;
                SaveLearned(force: true);
                Release(handBack: false);
                laptop.Restore("suspended", now: true);
                suspended = true;
                SetState("suspended");
            }
            finally { done.Set(); }
        });
        done.Wait(TimeSpan.FromSeconds(2)); // THRM's 2 s grace; the rest continues in the background.
    }

    /// THERM-28 (THRM PBT_APMRESUMEAUTOMATIC): the PC woke on its own (a timer, maintenance, the network); nobody is at it.
    /// The cooler waits for you (PBT_APMRESUMESUSPEND follows when you use the PC) or 10 minutes, with its fan held quiet.
    public void ResumeAutomatic()
    {
        RecordResume(always: true);
        work.Add(ResumeAutomaticWork);
    }

    /// THERM-33 (THRM handleResume): one resume event per wake, whichever of Windows' two notices comes first; an automatic
    /// wake without a sleep notice is recorded too, unless a resume was recorded in the last minute (issue 107: the notices
    /// of one wake arrive within seconds of each other).
    private void RecordResume(bool always)
    {
        if (resumeRecorded && (!always || resumeRecordedAt != 0 && Stopwatch.GetElapsedTime(resumeRecordedAt) < TimeSpan.FromMinutes(1))) return;
        resumeRecorded = true;
        resumeRecordedAt = Stopwatch.GetTimestamp();
        Timeline.Add(CoolerTimeline.Resume, CoolerTimeline.ResumeFromSleep);
    }

    private void ResumeAutomaticWork()
    {
        if (!suspended)
        {
            if (shutDown) return;
            log.Write("Cooler: the PC woke without a sleep notice; reconnecting.");
            replayNextConnection = true;
            Release(handBack: false);
            SetState("no_device");
            reconnectIndex = 0;
            nextConnect = 0;
            return;
        }
        deferring = true;
        quietHeld = false;
        deferStart = Stopwatch.GetTimestamp();
        lastQuietTry = 0;
        log.Write("Cooler: the PC woke without you; the cooler waits until you are back, with its fan held quiet.");
        SetState("wake_deferred");
    }

    /// You are at the PC after a wake: take the cooler back now.
    public void Resume()
    {
        RecordResume(always: false);
        work.Add(ResumeWork);
    }

    private void ResumeWork()
    {
        if (deferring) log.Write("Cooler: you are back after an automatic wake; taking the cooler back.");
        EndDeferral();
    }

    private void EndDeferral()
    {
        deferring = false;
        suspended = false;
        if (device == null) replayNextConnection = true;
        reconnectIndex = 0;
        nextConnect = 0;
    }

    /// THRM holdDeviceQuietDuringUnattendedResume: open the cooler, wait until it answers, stop the fan, close it again.
    private void HoldQuiet()
    {
        lastQuietTry = Stopwatch.GetTimestamp();
        if (open == null) return;
        ICoolerLink link;
        string[] confirmed;
        lock (sync) confirmed = [.. config.SelectedUnits]; // PC-11
        try { link = open(false, lastBleAddress, confirmed)?.Link; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        if (link == null) return;
        using var quiet = new CoolerDevice(link, log);
        try
        {
            if (!quiet.WaitReady()) return;
            quiet.SetRpm(0);
            quietHeld = true;
            log.Write("Cooler: fan held quiet until you are back.");
        }
        catch (CoolerException ex) { log.Write("Cooler: holding the fan quiet failed: " + ex.Message); }
    }

    /// THERM-28 (THRM session_end.go): Windows is shutting down. Within 1.5 s the fan stops and the light strip goes off;
    /// the gear light keeps its saved setting. A service's shutdown notice cannot be cancelled, so nothing is restored.
    public void Shutdown()
    {
        long start = Stopwatch.GetTimestamp();
        shutDown = true; // Checked by Step, Connect, Replay and the requests before they drive the cooler.
        StopOutputs();
        SetState("shutdown");
        var done = new ManualResetEventSlim();
        work.Add(() =>
        {
            try
            {
                EndTest("shutdown");
                SaveLearned(force: true);
                // Closed, so a later request only saves its settings and nothing drives the cooler until the service restarts.
                Release(handBack: false);
                SetState("shutdown");
            }
            finally { done.Set(); }
        });
        var left = TimeSpan.FromMilliseconds(1500) - Stopwatch.GetElapsedTime(start);
        if (left > TimeSpan.Zero) done.Wait(left);
    }

    private void StopOutputs()
    {
        CoolerDevice d;
        CoolerConfig cfg;
        lock (sync) { d = device; cfg = config; }
        if (d == null || d.Broken) return;
        outputsStopped = true;
        string result = d.StopForShutdown(cfg.Lights != "off" && d.HasLightStrip, TimeSpan.FromMilliseconds(1200));
        log.Write("Cooler: Windows is shutting down: " + result + ".");
        if (result.Contains("failed")) lock (sync) error = "At shutdown: " + result;
    }

    // ------------------------------------------------------------------ THERM-42: Lenovo Fn+Q takeover (THRM plugins_hotkeys.go)

    private readonly LenovoFnQ fnq;
    private volatile object fnqSupportedBox;
    private bool? fnqSupported => fnqSupportedBox as bool?;

    /// On the control thread: the power mode is read only while the setting is on and the laptop has the interface (THRM
    /// applyPluginConfig); the host check runs once.
    private void SyncFnQ(CoolerConfig cfg)
    {
        if (fnqSupportedBox == null) fnqSupportedBox = fnq.Supported;
        if (cfg.FnQ.Enabled && fnqSupported == true) fnq.Start(); else fnq.Stop();
    }

    /// THRM applyLegionFnQFanMapping: with the takeover on and the cooler connected, the mode's gear and level are chosen as
    /// on the Cooling tab (the curve or a fixed speed gives way to the gear).
    private void FnQChanged(int raw)
    {
        if (testLease != null) { deferredTestFnQ = raw; return; } // applied when the test ends (audit N5)
        CoolerConfig cfg;
        CoolerDevice d;
        lock (sync) { cfg = config; d = device; }
        if (!cfg.FnQ.Enabled || !cfg.FnQ.TakeOver || !cfg.Enabled) return;
        string mode = LenovoFnQ.ModeName(raw);
        if (d == null) { log.Write($"Cooler: Fn+Q {mode}: no cooler connected; nothing changed."); return; }
        if (cfg.FnQ.Mapping.GetValueOrDefault(mode) is not { } target) return;
        try
        {
            using var request = JsonDocument.Parse(JsonSerializer.Serialize(new { op = "cooler_set", mode = "gear", gear = target.Gear, level = target.Level }));
            Set(request.RootElement);
            log.Write($"Cooler: Fn+Q {mode}: gear {target.Gear}, {target.Level}.");
        }
        catch (Exception ex) when (ex is CoolerException or IOException or UnauthorizedAccessException)
        {
            log.Write($"Cooler: Fn+Q {mode}: the gear could not be chosen: {ex.Message}");
        }
    }

    private bool Try(string what, Action action)
    {
        try { action(); return true; }
        catch (CoolerException ex) { log.Write($"Cooler: {what} failed: {ex.Message}"); return false; }
    }

    private object Power(JsonElement r)
    {
        switch (r.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null)
        {
            case "suspend": Suspend(); break;
            case "resume_automatic": ResumeAutomatic(); break;
            case "resume": Resume(); break;
            case "shutdown": Shutdown(); break;
            case "arrival": DeviceArrived(); break;
            default: throw new RequestException("event is suspend, resume_automatic, resume, shutdown or arrival");
        }
        return new { ok = true };
    }
}
