using System.Windows.Automation;

namespace FileExplorer;

internal sealed record DeviceChange(ScannerDevice Device, bool Joined);

// NET-90: compares a network scan against the previous one to report devices that joined or left
// without bursts on first scan, brief phone sleep, legacy state files, or waking on another network.
internal static class NetworkDevices
{
    internal static List<DeviceChange> Compare(
        ScannerState state,
        IReadOnlyCollection<string> knownBefore,
        IReadOnlyCollection<string> foundMacs,
        DateTimeOffset? previousScan,
        bool onlyUnknown)
    {
        var changes = new List<DeviceChange>();
        if (state?.Devices == null) return changes;

        // First scan ever: establish baseline silently.
        if (previousScan == null)
        {
            foreach (var d in state.Devices) { d.Away = false; d.Missed = 0; }
            return changes;
        }

        var found = new HashSet<string>(foundMacs ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        // A scan with no answers at all means the network is away; change no flags and emit no events.
        if (found.Count == 0) return changes;

        var known = new HashSet<string>(knownBefore ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        bool IsFound(ScannerDevice d) => d.Mac != null && found.Contains(d.Mac);
        bool WasKnown(ScannerDevice d) => d.Mac != null && known.Contains(d.Mac);

        // Before anything else on later scans: devices kept from before Away/Missed existed
        // (or already missed by the previous scan) become Away silently.
        var prev = previousScan.Value;
        foreach (var d in state.Devices)
        {
            if (!IsFound(d) && d.Missed == 0 && !d.Away && d.LastSeen < prev)
                d.Away = true;
        }

        // Another network: none of the found devices was already known and present here.
        // A network where every device was away is quiet for one scan, too.
        bool anyKnownHere = state.Devices.Any(d => IsFound(d) && WasKnown(d) && !d.Away);
        if (!anyKnownHere)
        {
            foreach (var d in state.Devices)
            {
                if (IsFound(d)) { d.Away = false; d.Missed = 0; }
                else { d.Away = true; d.Missed = 0; }
            }
            return changes;
        }

        foreach (var d in state.Devices)
        {
            if (IsFound(d))
            {
                if (!WasKnown(d)) changes.Add(new DeviceChange(d, true));
                else if (d.Away && !onlyUnknown) changes.Add(new DeviceChange(d, true));
                d.Away = false;
                d.Missed = 0;
            }
            else if (!d.Away)
            {
                d.Missed++;
                if (d.Missed >= 2)
                {
                    d.Away = true;
                    if (!onlyUnknown) changes.Add(new DeviceChange(d, false));
                }
            }
        }
        return changes;
    }

    internal static string IntervalText(int minutes)
    {
        if (minutes >= 1440 && minutes % 1440 == 0)
        {
            int days = minutes / 1440;
            return days == 1 ? "1 day" : $"{days} days";
        }
        if (minutes >= 60 && minutes % 60 == 0)
        {
            int hours = minutes / 60;
            return hours == 1 ? "1 hour" : $"{hours} hours";
        }
        return minutes == 1 ? "1 minute" : $"{minutes} minutes";
    }
}

internal sealed partial class PerformancePanel
{
    bool ScannerScheduled => !disposed && (scannerState?.AutoScan == true || NetworkAlertOn("device"));

    internal void ApplyScannerSchedule()
    {
        int minutes = Math.Max(1, NetworkPrefs.Shared.ScanMinutes);
        var interval = TimeSpan.FromMinutes(minutes);
        if (scannerTimer.Interval != interval) scannerTimer.Interval = interval;
        bool run = ScannerScheduled;
        if (run && !scannerTimer.IsEnabled) scannerTimer.Start();
        else if (!run && scannerTimer.IsEnabled) scannerTimer.Stop();
        string tip = $"Scan every {NetworkDevices.IntervalText(minutes)} while Pathweft runs";
        scannerAuto.ToolTip = tip;
        AutomationProperties.SetName(scannerAuto, tip);
    }
}
