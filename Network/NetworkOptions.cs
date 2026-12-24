using System.Text.Json;

namespace FileExplorer;

// NET-82, NET-91, NET-93: the service's own options (`options`, `options_set`), as the service last gave them.
internal sealed record NetworkOptions(
    HashSet<string> Alerts, bool EventLog, long[] ExcludedApps, bool ExcludeLocal, long? LeftOutSince, int? UnusedAllowDays,
    Dictionary<string, long> History, Dictionary<string, (long Low, long High)> Limits, Dictionary<string, string> Problems, NetworkSuspicious Suspicious)
{
    // Raised after a change the service took.
    internal static event Action Changed;

    internal static async Task<NetworkOptions> ReadAsync(NetworkClient client, CancellationToken token) =>
        await client.RequestAsync("options", null, token) is { } answer ? Parse(answer) : null;

    // Sends only what changes; the service checks every value and answers with what is in force.
    internal static async Task<NetworkOptions> SetAsync(NetworkClient client, object change, CancellationToken token)
    {
        if (await client.RequestAsync("options_set", change, token) is not { } answer) throw new InvalidOperationException(client.LastError ?? "The network monitor service is not running.");
        var options = Parse(answer); Changed?.Invoke(); return options;
    }

    internal static NetworkOptions Parse(JsonElement root)
    {
        var o = Child(root, "options");
        var history = new Dictionary<string, long>();
        if (Child(root, "history") is { ValueKind: JsonValueKind.Object } h)
            foreach (var p in h.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt64(out long n)) history[p.Name] = n;
        var limits = new Dictionary<string, (long, long)>();
        if (Child(root, "limits") is { ValueKind: JsonValueKind.Object } l)
            foreach (var p in l.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 2) limits[p.Name] = (p.Value[0].GetInt64(), p.Value[1].GetInt64());
        var problems = new Dictionary<string, string>();
        if (Child(root, "problems") is { ValueKind: JsonValueKind.Object } w)
            foreach (var p in w.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.String) problems[p.Name] = p.Value.GetString();
        var s = Child(root, "suspicious");
        return new(
            Child(o, "alerts") is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().Select(x => x.GetString()).ToHashSet() : [],
            Child(o, "event_log").ValueKind == JsonValueKind.True,
            Child(o, "excluded_apps") is { ValueKind: JsonValueKind.Array } e ? e.EnumerateArray().Select(x => x.GetInt64()).ToArray() : [],
            Child(o, "exclude_local").ValueKind == JsonValueKind.True,
            Number(o, "left_out_since"), (int?)Number(o, "unused_allow_days"), history, limits, problems,
            s.ValueKind == JsonValueKind.Object ? new(NetworkEvent.Text(s, "name"), NetworkEvent.Text(s, "date"), NetworkTraffic.Long(s, "ranges")) : null);
    }

    static JsonElement Child(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
    static long? Number(JsonElement e, string name) => Child(e, name) is { ValueKind: JsonValueKind.Number } v ? v.GetInt64() : null;
}

internal sealed record NetworkSuspicious(string Name, string Date, long Ranges);
