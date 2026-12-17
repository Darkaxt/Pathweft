using System.Globalization;
using System.Text.Json;

namespace FileExplorer.Thermals;

/// THERM-37: one change of a drive's media error count, as the hardware service observed it ("increase" or "reset").
internal sealed record DriveErrorEvent(long Id, string Kind, double From, double To, DateTimeOffset FromAt, DateTimeOffset At, string Name);
/// THERM-37: a drive's tracked count: the baseline (its first valid count), the last successful check and the changes.
internal sealed record DriveTracking(string Name, double Baseline, DateTimeOffset BaselineAt, double Last, DateTimeOffset LastAt, DateTimeOffset? UnavailableAt, DriveErrorEvent[] Events)
{
    internal double Rise => Events.Where(e => e.Kind == "increase" && e.At >= BaselineAt).Sum(e => e.To - e.From);
}
/// THERM-36, THERM-37: one drive the hardware service read (temperature for USB drives behind a known bridge; the media
/// error count for NVMe drives); null values are unknown, never zero.
internal sealed record HardwareDrive(int Disk, string Name, bool Usb, double? Temp, double? MediaErrors, DateTimeOffset? Checked, string Problem, DriveTracking Tracked);

internal sealed record HardwareDrives(HardwareDrive[] Drives, DriveTracking[] Tracked)
{
    internal IEnumerable<DriveErrorEvent> Increases => Tracked.SelectMany(t => t.Events).Where(e => e.Kind == "increase");
    internal long LastId => Tracked.SelectMany(t => t.Events).Select(e => e.Id).DefaultIfEmpty(0).Max();

    internal static HardwareDrives Parse(JsonElement root)
    {
        static DriveTracking Tracking(JsonElement t)
        {
            if (t.ValueKind != JsonValueKind.Object) return null;
            string name = HardwareClient.Text(t, "name") ?? "";
            var events = t.TryGetProperty("events", out var e) && e.ValueKind == JsonValueKind.Array
                ? e.EnumerateArray().Select(x => HardwareClient.Number(x, "id") is double id && HardwareClient.Time(x, "at") is { } at
                    ? new DriveErrorEvent((long)id, HardwareClient.Text(x, "kind") ?? "", HardwareClient.Number(x, "from") ?? 0, HardwareClient.Number(x, "to") ?? 0,
                        HardwareClient.Time(x, "from_at") ?? at, at, name) : null).Where(x => x != null).ToArray() : [];
            return HardwareClient.Number(t, "baseline") is double baseline && HardwareClient.Number(t, "last") is double last
                ? new(name, baseline, HardwareClient.Time(t, "baseline_at") ?? default, last, HardwareClient.Time(t, "last_at") ?? default, HardwareClient.Time(t, "unavailable_at"), events) : null;
        }
        var drives = root.TryGetProperty("drives", out var d) && d.ValueKind == JsonValueKind.Array
            ? d.EnumerateArray().Select(x => HardwareClient.Number(x, "disk") is double disk ? new HardwareDrive((int)disk, HardwareClient.Text(x, "name") ?? "",
                x.TryGetProperty("usb", out var u) && u.ValueKind == JsonValueKind.True, HardwareClient.Number(x, "temp"), HardwareClient.Number(x, "media_errors"),
                HardwareClient.Time(x, "checked"), HardwareClient.Text(x, "problem"), x.TryGetProperty("tracked", out var t) ? Tracking(t) : null) : null).Where(x => x != null).ToArray() : [];
        var tracked = root.TryGetProperty("tracked", out var all) && all.ValueKind == JsonValueKind.Array ? all.EnumerateArray().Select(Tracking).Where(x => x != null).ToArray() : [];
        return new(drives, tracked);
    }
}

/// THERM-37: the notice for a rise: the drive, both counts, the change, the interval and what to do. No failure prediction.
internal static class DriveAlerts
{
    internal const string Title = "Drive media errors rose";
    internal static string Text(DriveErrorEvent e) => string.Create(CultureInfo.CurrentCulture,
        $"{e.Name}: media errors went from {e.From:N0} to {e.To:N0} (+{e.To - e.From:N0}) between {e.FromAt.ToLocalTime():g} and {e.At.ToLocalTime():g}. "
        + $"Back up the files you care about, then run the drive maker's diagnostic tool. Pathweft repairs nothing and doesn't predict failures.");
}
