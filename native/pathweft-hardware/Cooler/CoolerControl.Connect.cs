// THERM-53 (docs/THERMALS-COOLER.md): cooler discovery, family-memory BLE scan rules and connection lifecycle
// (split from CoolerControl.cs, audit A2).
using System.Diagnostics;

namespace Pathweft.Hardware.Cooler;

internal sealed partial class CoolerControl
{
    /// THERM-53 (THRM device.go): family-memory BLE scan permission rule.
    internal static bool ShouldAllowBleScan(bool manual, string lastFamily, bool hasScannedBefore, TimeSpan sinceLastScan)
        => Bs1Logic.ShouldAllowBleScan(manual, lastFamily, hasScannedBefore, sinceLastScan);

    private void Connect(bool manual = false)
    {
        if (open == null) { connectFailure = "This instance opens no cooler."; SetState("no_device"); Schedule(null); return; }
        string lastFamily;
        lock (sync) lastFamily = config.LastFamily;
        bool allowBle = ShouldAllowBleScan(manual, lastFamily, lastBleScanAt != 0,
            lastBleScanAt == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(lastBleScanAt));
        if (allowBle && !manual && lastFamily == null) lastBleScanAt = Stopwatch.GetTimestamp();

        CoolerOpenResult result;
        connectFailure = "No cooler was found. Check that it is plugged in.";
        // A1: any exception from open() becomes no_device + retry instead of crashing the service.
        try { result = open(allowBle, lastBleAddress); }
        catch (Exception ex)
        {
            result = new(null);
            connectFailure = "The cooler could not be opened: " + ex.Message;
            log.Write("Cooler: open failed: " + ex.Message);
        }
        if (result.Bs1Unresponsive)
        {
            const string msg = "The BS1 cooler over USB did not respond. Unplug and replug it.";
            lock (sync) { bs1Unresponsive = true; error = msg; }
            connectFailure = msg;
            SetState("unresponsive");
            Schedule("Cooler: BS1 USB HID did not respond to probe; unplug and replug it.");
            return;
        }
        if (result.BleUnavailable)
        {
            lock (sync) bs1Unresponsive = false;
            connectFailure = "Bluetooth unavailable";
            SetState("no_device");
            Schedule("Cooler: Bluetooth unavailable.");
            return;
        }
        var link = result.Link;
        // PC-11: bind control to the chosen unit; never send to an unmatched or ambiguous unit.
        if (result.Units is { Length: > 0 } units)
        {
            string savedUnit;
            lock (sync) { presentUnits = units; savedUnit = config.SelectedUnit; }
            var (chosen, needsChoice, _) = CoolerConfig.MatchUnit(savedUnit, units.Select(u => u.UnitId).ToArray());
            if (needsChoice || (chosen != null && result.OpenedUnitId != null && !string.Equals(result.OpenedUnitId, chosen, StringComparison.OrdinalIgnoreCase)))
            {
                link?.Dispose();
                lock (sync) { unitChoiceNeeded = true; bs1Unresponsive = false; }
                SetState("choose_unit");
                Schedule(null);
                return;
            }
            if (chosen != null && string.IsNullOrEmpty(savedUnit))
            {
                CoolerConfig bound;
                lock (sync) { config.SelectedUnit = chosen; unitChoiceNeeded = false; bound = config; }
                try { bound.Save(path); }
                catch (IOException ex) { log.Write("Cooler: saving selected unit failed: " + ex.Message); }
            }
            else
            {
                lock (sync) unitChoiceNeeded = false;
            }
        }
        else
        {
            lock (sync) { presentUnits = []; unitChoiceNeeded = false; }
        }
        if (link == null) { lock (sync) bs1Unresponsive = false; SetState("no_device"); Schedule(null); return; }
        var next = new CoolerDevice(link, log);
        lock (sync) next.SetDebugCapture(config.DebugMode);
        try { next.Query(); }
        catch (CoolerException ex)
        {
            next.Dispose();
            connectFailure = "The cooler did not answer: " + ex.Message;
            Schedule("Cooler query failed: " + ex.Message);
            return;
        }
        // THERM-28 (THRM waitForDeviceReady): an opened handle that never answers is not a connected cooler.
        if (!next.WaitReady())
        {
            next.Dispose();
            SetState("no_device");
            connectFailure = "The cooler opened but did not answer within 6 s.";
            Schedule("Cooler: the device opened but did not answer within 6 s; trying again later.");
            return;
        }
        if (shutDown) { next.Dispose(); return; }
        if (result.BleAddress.HasValue) lastBleAddress = result.BleAddress;
        string fam = next.IsBs1 ? "bs1" : "bs23";
        bool saveFamily = false;
        CoolerConfig snapshot = null;
        lock (sync)
        {
            device = next; state = "connected"; error = null; lightsError = null; bs1Unresponsive = false;
            connectedSampleSeq = sampleSeq;
            replayDeferred = !replayNextConnection && config.FollowCoolerButton;
            replayNextConnection = false;
            if (config.LastFamily != fam) { config.LastFamily = fam; saveFamily = true; snapshot = config; }
        }
        if (saveFamily)
        {
            try { snapshot.Save(path); }
            catch (IOException ex) { log.Write("Cooler: saving last device family failed: " + ex.Message); }
        }
        Timeline.Add(CoolerTimeline.Mode, CoolerTimeline.DeviceConnected);
        reconnectIndex = 0;
        replayed = lightsApplied = accentReplayPending = false;
        ResetSmartLight();
        lastTarget = -1;
        connectFailure = null;
        connectedAt = Stopwatch.GetTimestamp();
        log.Write($"Cooler: connected {next.Model} via {next.TransportName} (firmware {next.Firmware ?? "unknown"}, tier {next.Tier}).");
    }
}
