using System.Globalization;
using System.IO;
using System.Text.Json;

namespace FileExplorer;

// NET-80, NET-81: one event of the service's list. The service keeps the parts; the words are made here.
internal sealed record NetworkEvent(long Id, DateTimeOffset Time, DateTimeOffset Last, long Count, string Kind, bool Warning, long? App, string AppName, string Subject, JsonElement Detail, bool Read)
{
    // Every kind: its name in the pipe, its name here, what turns up, its glyph. Always: it has no switch (another setting causes it).
    internal static readonly (string Id, string Label, string About, string Glyph, bool Always)[] Kinds =
    [
        ("app_new", "First network activity", "A program uses the network for the first time", "\uE710", false),
        ("app_changed", "Program changed", "A known program has another version, publisher or contents, or lost its signature", "\uE8AB", false),
        ("suspicious_host", "Suspicious host", "A program reached an address of the downloaded list", "\uE7BA", false),
        ("remote_desktop", "Remote Desktop", "Somebody connected to this PC or left", "\uE8AF", false),
        ("firewall", "Firewall changed", "Another program changed Windows Firewall's rules or switched it off", "\uEA18", false),
        ("connection", "Connection settings", "The DNS servers, proxy, hosts file or router changed", "\uE839", false),
        ("internet", "Internet lost and back", "How long the connection was away", "\uEB5E", false),
        ("wifi", "Wi-Fi protection", "An open network, or a known one with weaker protection than before", "\uE701", false),
        ("device", "Devices on the network", "A device joined or left the local network", "\uE975", false),
        ("data_plan", "Data plan", "75 % and 100 % of the plan are used", "\uE9D9", true),
        ("ask_connect", "Ask to connect", "A new program waits for an answer", "\uE897", true),
    ];
    internal static string Label(string kind) => Kinds.FirstOrDefault(k => k.Id == kind).Label ?? kind;
    internal static string Glyph(string kind) => Kinds.FirstOrDefault(k => k.Id == kind).Glyph ?? "\uE946";

    internal static NetworkEvent[] Parse(JsonElement root) =>
        !root.TryGetProperty("events", out var list) || list.ValueKind != JsonValueKind.Array ? [] : list.EnumerateArray().Select(e =>
        {
            DateTimeOffset At(string name) => DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(NetworkTraffic.Long(e, name), 0, 253402300799));
            return new NetworkEvent(NetworkTraffic.Long(e, "id"), At("t"), At("last"), Math.Max(1, NetworkTraffic.Long(e, "count")), Text(e, "kind") ?? "", Text(e, "severity") == "warning",
                e.TryGetProperty("app", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt64() : null, Text(e, "app_name"), Text(e, "subject") ?? "",
                e.TryGetProperty("detail", out var d) ? d : default, e.TryGetProperty("read", out var r) && r.ValueKind == JsonValueKind.True);
        }).ToArray();

    internal static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.ToString() : null : null;
    static string List(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? string.Join(", ", v.EnumerateArray().Select(x => x.ToString())) : "";
    string D(string name) => Text(Detail, name);
    long N(string name) => NetworkTraffic.Long(Detail, name);
    static string Or(string text, string other) => string.IsNullOrEmpty(text) ? other : text;
    static string Many(long n, string one) => $"{n:N0} {one}{(n == 1 ? "" : "s")}";

    internal string Program => Or(AppName, Or(D("name"), D("program")));
    internal string Path => D("path");

    // One line: what happened.
    internal string Title => (Kind, D("what")) switch
    {
        ("app_new", _) => $"{Or(Program, "A program")} used the network for the first time",
        ("app_changed", "version") => $"{Or(Program, "A program")} was updated",
        ("app_changed", "publisher") => $"{Or(Program, "A program")} has another publisher",
        ("app_changed", "unsigned") => $"{Or(Program, "A program")} is no longer signed",
        ("app_changed", _) => $"{Or(Program, "A program")} has other contents",
        ("remote_desktop", "connected") => "Remote Desktop: somebody connected to this PC",
        ("remote_desktop", _) => "Remote Desktop: the session ended",
        ("firewall", "off") => "Windows Firewall was switched off",
        ("firewall", "on") => "Windows Firewall was switched on",
        ("firewall", "reset") => "Windows Firewall was reset to its defaults",
        ("firewall", "all_removed") => "Every Windows Firewall rule was removed",
        ("firewall", _) => $"{Or(FileName(D("by")), "A program")} changed Windows Firewall's rules",
        ("connection", "router") => "The router's hardware address changed",
        ("connection", "network") => $"Connected to {Or(D("network"), "another network")}",
        ("connection", "dns") => "The DNS servers changed",
        ("connection", "hosts") => "The hosts file changed",
        ("connection", "proxy") => "The proxy setting changed",
        ("internet", "lost") => "The internet connection was lost",
        ("internet", _) => "The internet connection is back",
        ("wifi", "open") => $"Wi-Fi network {D("name")} has no protection",
        ("wifi", _) => $"Wi-Fi network {D("name")} has weaker protection than before",
        ("suspicious_host", _) => $"{Or(Program, "A program")} reached a suspicious address",
        ("device", "left") => $"{Or(D("name"), "A device")} left the network",
        ("device", _) => $"{Or(D("name"), "A device")} joined the network",
        ("data_plan", _) => $"{D("percent")} % of the data plan is used",
        ("ask_connect", _) => $"{Or(Program, "A new program")} wants to use the network",
        _ => Label(Kind),
    };

    // The rest: old and new values, addresses, the publisher.
    internal string Text2
    {
        get
        {
            string publisher = Or(D("publisher"), "Unsigned");
            string body = (Kind, D("what")) switch
            {
                ("app_new", _) or ("ask_connect", _) => publisher,
                ("app_changed", "version") => $"{Or(D("old_version"), "?")} → {Or(D("new_version"), "?")}",
                ("app_changed", _) => $"{Or(D("old_publisher"), "unsigned")} → {Or(D("new_publisher"), "unsigned")}",
                ("remote_desktop", _) => string.Join(" · ", new[] { D("user"), D("address") }.Where(x => !string.IsNullOrEmpty(x))),
                ("firewall", "off" or "on") => $"{List(Detail, "profiles")} · by {Or(FileName(D("by")), "an unknown program")}",
                ("firewall", "rules") => string.Join(", ", new[] { (N("added"), "added"), (N("changed"), "changed"), (N("removed"), "removed") }.Where(x => x.Item1 > 0).Select(x => $"{x.Item1:N0} {x.Item2}")) + ": " + List(Detail, "rules") + (N("more") > 0 ? $" and {N("more"):N0} more" : ""),
                ("firewall", _) => "by " + Or(FileName(D("by")), "an unknown program"),
                ("connection", "router") => $"{D("address")}: {D("old")} → {D("new")}",
                ("connection", "network") => string.Join(" · ", new[] { D("adapter"), D("address") }.Where(x => !string.IsNullOrEmpty(x))),
                ("connection", "dns") => $"{D("adapter")}: {Or(List(Detail, "old"), "none")} → {Or(List(Detail, "new"), "none")}",
                ("connection", "hosts") when Detail.TryGetProperty("added_count", out _) => $"{Many(N("added_count"), "line")} added, {Many(N("removed_count"), "line")} removed: {string.Join(", ", new[] { List(Detail, "added"), List(Detail, "removed") }.Where(x => x.Length > 0))}",
                ("connection", "hosts") => $"{Many(N("old_count"), "line")} → {Many(N("new_count"), "line")}",
                ("connection", "proxy") => $"{Or(D("old"), "none")} → {Or(D("new"), "none")}",
                ("internet", "back") => "It was away for " + Span(N("away_s")),
                ("wifi", "weaker") => $"{D("old")} → {D("new")}",
                ("suspicious_host", _) => $"{Or(D("host"), D("address"))}{(D("host") != null && D("host") != D("address") ? $" ({D("address")})" : "")} · {D("list")}, {D("date")}",
                ("device", _) => string.Join(" · ", new[] { D("address"), D("maker"), D("mac") }.Where(x => !string.IsNullOrEmpty(x))),
                ("data_plan", _) => $"{D("used")} of {D("limit")} since {D("from")}",
                _ => "",
            };
            return Count > 1 ? $"{body}{(body.Length > 0 ? " · " : "")}{Count:N0} times, last {Last.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}" : body;
        }
    }

    internal static string Span(long seconds) => seconds < 60 ? Many(Math.Max(0, seconds), "second") : seconds < 3600 ? Many(seconds / 60, "minute")
        : seconds < 86400 ? $"{Many(seconds / 3600, "hour")} {Many(seconds % 3600 / 60, "minute")}" : $"{Many(seconds / 86400, "day")} {Many(seconds % 86400 / 3600, "hour")}";
    static string FileName(string path) { if (string.IsNullOrEmpty(path)) return path; int i = path.LastIndexOfAny(['\\', '/']); return i < 0 ? path : path[(i + 1)..]; }
}
