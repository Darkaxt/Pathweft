#if DEBUG
using System.Text.Json.Nodes;

namespace FileExplorer;

// The new calls of the network service (NET-80 to NET-99) for the checks, with a memory of what was changed. Traffic comes
// from one list of flows, so a filter's sums can be compared with the flows it names. Everything else is left to FakeNetworkService.
internal sealed class NetworkParityFake
{
    internal sealed record Flow(long App, string Ip, string Port, long In, long Out);
    internal sealed class Event { public long Id, T, Last, Count = 1; public string Kind, Severity, Subject; public long? App; public string AppName; public JsonNode Detail; public bool Read; }

    internal readonly List<Flow> Flows =
    [
        new(24, "8.8.8.8", "tcp/443", 20_000_000, 5_000_000),
        new(24, "192.168.1.1", "udp/53", 1_000, 500),
        new(32, "193.0.6.139", "tcp/22", 3_000_000, 1_000_000),
        new(30, "193.0.6.139", "udp/123", 500_000, 20_000),
    ];
    static readonly Dictionary<long, string> Names = new() { [24] = "The curl executable", [30] = "Host Process for Windows Services", [32] = "foreign.exe" };
    internal readonly HashSet<string> Alerts = [];
    internal readonly List<Event> Events = [];
    internal bool Old, LeftOutLocal;
    internal long[] LeftOutApps = [];
    internal long PlanIn, PlanOut;
    internal string RefuseFilter, RefuseMode, Mode = "click", Before = "click", Problem;
    internal List<(long App, string Name, string Publisher)> Asks = [];
    internal readonly List<(string Name, string Mode)> Profiles = [];
    internal string Profile;
    internal string[] ProfileFailures = [];
    int profilePolls;
    long nextEvent;

    internal Event Add(string kind, string severity, string subject, JsonNode detail, long? app = null, DateTimeOffset? time = null)
    {
        lock (this)
        {
            long t = (time ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
            var e = new Event { Id = ++nextEvent, T = t, Last = t, Kind = kind, Severity = severity, Subject = subject, Detail = detail, App = app, AppName = app is { } a ? Names.GetValueOrDefault(a) : null };
            Events.Add(e); return e;
        }
    }

    static bool Has(JsonObject r, string name) => r[name] != null;
    static T[] Values<T>(JsonNode node) => node is JsonArray a ? a.Select(x => x.GetValue<T>()).ToArray() : null;
    internal static bool Takes(JsonNode filter, long? app, Flow f) => (app == null || f.App == app)
        && (Values<long>(filter?["apps"]) is not { } apps || apps.Contains(f.App))
        && (Values<string>(filter?["ips"]) is not { } ips || ips.Contains(f.Ip))
        && (Values<string>(filter?["ports"]) is not { } ports || ports.Contains(f.Port));

    internal object Answer(JsonObject request)
    {
        lock (this)
        {
            string op = (string)request["op"];
            if (Old) return null;
            var filter = request["filter"]; long? app = request["app"]?.GetValue<long>();
            if (filter != null && RefuseFilter != null && (filter["ips"] != null || filter["ports"] != null)) return Refused(RefuseFilter);
            var flows = Flows.Where(f => Takes(filter, app, f)).ToArray();
            switch (op)
            {
                case "options": return Options();
                case "options_set":
                    if (request["alerts"] is JsonObject kinds) foreach (var k in kinds) if (k.Value.GetValue<bool>()) Alerts.Add(k.Key); else Alerts.Remove(k.Key);
                    return Options();
                case "usage":
                    return new { v = 1, ok = true, tier = "minute", left_out = new { apps = LeftOutApps, local = LeftOutLocal, since = 1 },
                        apps = flows.GroupBy(f => f.App).Select(g => new { app = g.Key, name = Names[g.Key], kind = "app", @in = g.Sum(f => f.In), @out = g.Sum(f => f.Out), by_iface = new { physical = new { @in = g.Sum(f => f.In), @out = g.Sum(f => f.Out) } } }).ToArray(),
                        totals = new { }, gaps = Array.Empty<object>() };
                case "series": return Series(request, flows);
                case "hosts" when request["limit"]?.GetValue<int>() == 1:
                    return new { v = 1, ok = true, source = "day", hosts = Array.Empty<object>(), scopes = new { internet = new { @in = PlanIn, @out = PlanOut }, lan = new { @in = 900_000_000_000L, @out = 0L } }, gaps = Array.Empty<object>() };
                case "hosts":
                    return new { v = 1, ok = true, source = "fine", app, hosts = flows.GroupBy(f => f.Ip).Select(g => new { ip = g.Key, name = (string)null, scope = g.Key.StartsWith("192.168") ? "lan" : "internet", @in = g.Sum(f => f.In), @out = g.Sum(f => f.Out), ports = new[] { 443 }, apps = g.Select(f => f.App).Distinct().ToArray() }).ToArray(),
                        scopes = new { internet = new { @in = flows.Where(f => !f.Ip.StartsWith("192.168")).Sum(f => f.In), @out = flows.Where(f => !f.Ip.StartsWith("192.168")).Sum(f => f.Out) } }, gaps = Array.Empty<object>() };
                case "ports":
                    return new { v = 1, ok = true, app, covered = true, ports = flows.GroupBy(f => f.Port).Select(g => new { proto = g.Key.Split('/')[0], port = long.Parse(g.Key.Split('/')[1]), @in = g.Sum(f => f.In), @out = g.Sum(f => f.Out) }).ToArray() };
                case "events": return ReadEvents(request);
                case "events_read": return Change(request, remove: false);
                case "events_remove": return Change(request, remove: true);
                case "event_add":
                {
                    string kind = (string)request["kind"];
                    if (kind is not ("data_plan" or "ask_connect") && !Alerts.Contains(kind)) return new { v = 1, ok = true, id = (long?)null, @new = false };
                    var e = Add(kind, (string)request["severity"], (string)request["subject"], request["detail"]?.DeepClone());
                    return new { v = 1, ok = true, id = (long?)e.Id, @new = true };
                }
                case "protect_modes":
                    if (profilePolls > 0) profilePolls--;
                    return Modes();
                case "protect_mode":
                {
                    if (RefuseMode != null) return Refused(RefuseMode);
                    string mode = (string)request["mode"]; Before = mode == "block_all" ? Mode : "click"; Mode = mode; if (mode == "click") Asks.Clear();
                    return Modes();
                }
                case "protect_ask": Asks.RemoveAll(a => a.App == request["app"].GetValue<long>()); return Modes();
                case "protect_profile":
                {
                    string name = (string)request["name"];
                    if ((string)request["action"] == "save") { Profiles.RemoveAll(p => p.Name == name); Profiles.Add((name, Mode)); Profile = name; }
                    else if ((string)request["action"] == "remove") { Profiles.RemoveAll(p => p.Name == name); if (Profile == name) Profile = null; }
                    else { Profile = name; profilePolls = 1; }
                    return Modes();
                }
                default: return null;
            }
        }
    }

    static object Refused(string error) => new { v = 1, ok = false, error };
    object Options() => new
    {
        v = 1, ok = true,
        options = new { alerts = Alerts.ToArray(), event_log = false, excluded_apps = LeftOutApps, exclude_local = LeftOutLocal, left_out_since = (long?)null, unused_allow_days = (int?)null },
        history = new { fine_days = 14, minute_hours = 48, hour_days = 90, day_days = 730, size_cap_mb = 1024 },
        limits = new { fine_days = new[] { 1, 365 }, minute_hours = new[] { 24, 744 }, hour_days = new[] { 7, 730 }, day_days = new[] { 30, 3650 }, size_cap_mb = new[] { 64, 20480 } },
        kinds = NetworkEvent.Kinds.Select(k => k.Id).ToArray(), problems = new { }, suspicious = (object)null,
    };
    object Modes() => new
    {
        v = 1, ok = true, mode = Mode, since = 1, before = Before, walled = Mode == "block_all", problem = Problem, profile = Profile,
        asks = Asks.Select(a => new { app = a.App, name = a.Name, path = @"C:\Tools\" + a.Name, publisher = a.Publisher, t = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }).ToArray(),
        profiles = Profiles.Select(p => new { name = p.Name, mode = p.Mode, blocks = 2, allows = 1, in_force = p.Name == Profile }).ToArray(),
        job = Profile == null ? null : new { name = Profile, total = 3, done = profilePolls > 0 ? 1 : 3, running = profilePolls > 0, failures = profilePolls > 0 ? [] : ProfileFailures },
    };

    // The sum lies in the tenth slice before the end: ten minutes ago with minutes, 50 seconds ago with 5 seconds.
    static object Series(JsonObject request, Flow[] flows)
    {
        var end = DateTimeOffset.FromUnixTimeSeconds(request["end"].GetValue<long>()); bool fine = Has(request, "step"); long unit = fine ? 5 : 60;
        var at = DateTimeOffset.FromUnixTimeSeconds(end.ToUnixTimeSeconds() / unit * unit - 10 * unit);
        return new { v = 1, ok = true, tier = fine ? "fine" : "minute", step = unit, covered = true, coverage_from = at.AddDays(-2).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            points = new[] { new object[] { at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), flows.Sum(f => f.In), flows.Sum(f => f.Out) } }, gaps = Array.Empty<object>() };
    }

    object ReadEvents(JsonObject request)
    {
        var kinds = Values<string>(request["kinds"]); string severity = (string)request["severity"]; bool unread = request["unread"]?.GetValue<bool>() == true;
        long? app = request["app"]?.GetValue<long>(), before = request["before"]?.GetValue<long>(), after = request["after"]?.GetValue<long>(); int limit = request["limit"]?.GetValue<int>() ?? 200;
        var found = Events.Where(e => (kinds == null || kinds.Contains(e.Kind)) && (severity == null || e.Severity == severity) && (!unread || !e.Read) && (app == null || e.App == app) && (before == null || e.Id < before) && (after == null || e.Id > after))
            .OrderByDescending(e => e.Id).ToArray();
        return new { v = 1, ok = true, truncated = found.Length > limit, unread = Events.Count(e => !e.Read), unread_warnings = Events.Count(e => !e.Read && e.Severity == "warning"), total = Events.Count,
            events = found.Take(limit).Select(e => new { id = e.Id, t = e.T, last = e.Last, count = e.Count, kind = e.Kind, severity = e.Severity, app = e.App, app_name = e.AppName, subject = e.Subject, detail = e.Detail, read = e.Read }).ToArray() };
    }
    object Change(JsonObject request, bool remove)
    {
        var ids = Values<long>(request["ids"]); long? through = request["through"]?.GetValue<long>();
        var hit = Events.Where(e => ids?.Contains(e.Id) == true || e.Id <= through).ToArray();
        foreach (var e in hit) if (remove) Events.Remove(e); else e.Read = true;
        return new { v = 1, ok = true, changed = hit.Length };
    }
}
#endif
