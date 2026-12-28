using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

/// One setting of Settings, Downloads, for the page's rules and for another program (docs/DOWNLOADS-PARITY.md, PROG-22). Write throws ArgumentException
/// with the reason when the value can't be taken.
internal sealed record DownloadSetting(string Id, string Kind, Func<DownloadsSettings, JsonNode> Read, Action<DownloadsSettings, JsonElement> Write)
{
    internal string[] Values { get; init; }
    internal long? Min { get; init; }
    internal long? Max { get; init; }
}

/// Two engine options that the page has as one choice.
internal sealed record EngineChoice(string Id, (string Text, string Value)[] Choices, string[] Options, Func<Func<string, string>, string> Read, Func<string, string[]> Values)
{
    internal Dictionary<string, string> For(string choice) => Options.Zip(Values(choice)).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal);
}

/// What the Downloads settings page and the command for programs both go by: choices, limits, defaults and checks.
internal static class DownloadsRules
{
    internal const string ByparrUrl = "http://localhost:8191", BadFrom = "Enter a valid start time from 00:00 to 23:59.", BadTo = "Enter a valid end time from 00:00 to 23:59.";

    internal static readonly (string Text, int Value)[] SpeedLimits =
    [
        ("No limit", 0), ("256 KB/s", 256), ("512 KB/s", 512), ("1 MB/s", 1024),
        ("2 MB/s", 2048), ("5 MB/s", 5120), ("10 MB/s", 10240), ("25 MB/s", 25600),
        ("50 MB/s", 51200), ("100 MB/s", 102400),
    ];
    internal static readonly (string Text, string Value)[] SmallestParts = [("1 MB", "1M"), ("5 MB", "5M"), ("10 MB", "10M"), ("20 MB", "20M"), ("50 MB", "50M")];
    internal static readonly (string Text, string Value)[] Seeding = [("Don't seed", "none"), ("Until a limit", "until"), ("Always", "always")];
    internal static readonly (string Text, string Value)[] TorBoxUses = [("Both", "both"), ("Torrents and magnets", "torrents"), ("Hoster links", "hosters")];
    internal static readonly (string Text, string Value)[] MegaDamaged = [("Keep it", "keep"), ("Delete it", "delete"), ("Fetch it again, then keep it", "again_keep"), ("Fetch it again, then delete it", "again_delete")];

    internal static readonly EngineChoice Exists = new("when_exists", [("New name", "rename"), ("Overwrite", "overwrite")], ["allow-overwrite", "auto-file-renaming"],
        now => On(now("allow-overwrite")) ? "overwrite" : "rename", c => c == "overwrite" ? ["true", "false"] : ["false", "true"]);
    internal static readonly EngineChoice Encryption = new("encryption", [("Allowed", "allowed"), ("Required", "required"), ("Full encryption", "full")], ["bt-require-crypto", "bt-force-encryption"],
        now => On(now("bt-force-encryption")) ? "full" : On(now("bt-require-crypto")) ? "required" : "allowed", c => [c is "required" or "full" ? "true" : "false", c == "full" ? "true" : "false"]);
    internal static readonly EngineChoice[] EngineChoices = [Exists, Encryption];

    /// Engine options that are set by a setting of Pathweft's own; the engine's name is not offered for them.
    internal static readonly Dictionary<string, string> OwnedOptions = new(StringComparer.Ordinal)
    {
        ["dir"] = "dir", ["max-concurrent-downloads"] = "max_concurrent", ["max-connection-per-server"] = "connections_per_server", ["max-overall-download-limit"] = "max_download_kbps",
        ["max-overall-upload-limit"] = "max_upload_kbps", ["seed-ratio"] = "seed_ratio", ["seed-time"] = "seed_minutes", ["all-proxy"] = "proxy.address", ["no-proxy"] = "proxy.bypass",
        ["allow-overwrite"] = "when_exists", ["auto-file-renaming"] = "when_exists", ["bt-require-crypto"] = "encryption", ["bt-force-encryption"] = "encryption",
    };
    /// Never given back: headers may hold a sign-in (Contract 8).
    internal static readonly string[] SecretOptions = ["header"];

    static readonly DownloadsSettings Standard = Fresh();
    static DownloadsSettings Fresh() { var s = new DownloadsSettings(); s.Normalize(); return s; }
    internal static JsonNode Default(DownloadSetting setting) => setting.Read(Standard);

    internal static readonly DownloadSetting[] All =
    [
        new("dir", "folder", s => s.Dir, (s, v) => s.Dir = Folder(v) is { Length: > 0 } dir ? dir : DownloadsSettings.DefaultDir()),
        new("folders.enabled", "bool", s => s.Folders.Enabled, (s, v) => SortByType(s.Folders, Flag(v))),
        new("folders.rules", "rules", s => new JsonArray([.. s.Folders.Rules.Select(r => new JsonObject { ["name"] = r.Name, ["types"] = Texts(r.Types), ["dir"] = r.Dir })]), (s, v) => s.Folders.Rules = Rules(v)),
        Count("max_concurrent", 1, 16, s => s.MaxConcurrent, (s, n) => s.MaxConcurrent = n),
        Count("concurrent_below_kbps", 0, int.MaxValue, s => s.ConcurrentBelowKbps, (s, n) => s.ConcurrentBelowKbps = n),
        Count("connections_per_server", 1, 16, s => s.ConnectionsPerServer, (s, n) => s.ConnectionsPerServer = n),
        Count("max_download_kbps", 0, int.MaxValue, s => s.MaxDownloadKbps, (s, n) => s.MaxDownloadKbps = n),
        Count("max_upload_kbps", 0, int.MaxValue, s => s.MaxUploadKbps, (s, n) => s.MaxUploadKbps = n),
        new("schedule.enabled", "bool", s => s.Schedule.Enabled, (s, v) => s.Schedule.Enabled = Flag(v)),
        new("schedule.days", "list", s => new JsonArray([.. s.Schedule.Days.Select(d => (JsonNode)d)]), (s, v) => s.Schedule.Days = [.. Each(v, JsonValueKind.Number).Select(d => (int)Number(d, 1, 7)).Distinct().Order()]) { Min = 1, Max = 7 },
        new("schedule.from", "time", s => s.Schedule.From, (s, v) => s.Schedule.From = Time(Text(v), out string at) ? at : throw new ArgumentException(BadFrom)),
        new("schedule.to", "time", s => s.Schedule.To, (s, v) => s.Schedule.To = Time(Text(v), out string at) ? at : throw new ArgumentException(BadTo)),
        Count("schedule.max_download_kbps", 0, int.MaxValue, s => s.Schedule.MaxDownloadKbps, (s, n) => s.Schedule.MaxDownloadKbps = n),
        Count("schedule.max_upload_kbps", 0, int.MaxValue, s => s.Schedule.MaxUploadKbps, (s, n) => s.Schedule.MaxUploadKbps = n),
        Choice("seeding", Seeding, s => SeedingOf(s).Mode, (s, c) => { var (_, ratio, minutes) = SeedingOf(s); (s.Seeding, s.SeedRatio, s.SeedMinutes) = (c, ratio, minutes); }),
        new("seed_ratio", "number", s => SeedingOf(s).Ratio, (s, v) => { double ratio = Fraction(v); Modern(s); s.SeedRatio = ratio; }) { Min = 0 },
        Count("seed_minutes", 0, int.MaxValue, s => SeedingOf(s).Minutes, (s, n) => { Modern(s); s.SeedMinutes = n; }),
        new("proxy.enabled", "bool", s => s.Proxy.Enabled, (s, v) => s.Proxy.Enabled = Flag(v)),
        new("proxy.address", "text", s => s.Proxy.Address, (s, v) =>
        {
            var (address, user, password) = Proxy(Text(v));
            if (password != null) throw new ArgumentException("Give the password as secrets.proxy_password; it is kept in Credential Manager only.");
            s.Proxy.Address = address;
            if (user != null) s.Proxy.User = user;
        }),
        new("proxy.user", "text", s => s.Proxy.User, (s, v) => s.Proxy.User = Text(v).Trim()),
        new("proxy.bypass", "list", s => Texts(s.Proxy.Bypass), (s, v) => s.Proxy.Bypass = [.. Each(v, JsonValueKind.String).SelectMany(h => Parts(h.GetString()))]),
        new("byparr.enabled", "bool", s => s.Byparr.Enabled, (s, v) => s.Byparr.Enabled = Flag(v)),
        new("byparr.url", "text", s => s.Byparr.Url, (s, v) => s.Byparr.Url = OrByparr(Text(v))),
        new("torbox.enabled", "bool", s => s.TorBox.Enabled, (s, v) => s.TorBox.Enabled = Flag(v)),
        Choice("torbox.use", TorBoxUses, s => s.TorBox.Use, (s, c) => s.TorBox.Use = c),
        new("clicknload.enabled", "bool", s => s.ClickNLoad.Enabled, (s, v) => s.ClickNLoad.Enabled = Flag(v)),
        new("hosts.dailyUpdate", "bool", s => s.Hosts.DailyUpdate, (s, v) => s.Hosts.DailyUpdate = Flag(v)),
        new("mega.allWait", "bool", s => s.Mega.AllWait, (s, v) => s.Mega.AllWait = Flag(v)),
        new("mega.largeNeedPaid", "bool", s => s.Mega.LargeNeedPaid, (s, v) => s.Mega.LargeNeedPaid = Flag(v)),
        Count("mega.folderMinutes", 0, 60, s => s.Mega.FolderMinutes, (s, n) => s.Mega.FolderMinutes = n),
        Choice("mega.damaged", MegaDamaged, s => s.Mega.Damaged, (s, c) => s.Mega.Damaged = c),
        new("unpack.enabled", "bool", s => s.Unpack.Enabled, (s, v) => s.Unpack.Enabled = Flag(v)),
        new("unpack.recycle", "bool", s => s.Unpack.Recycle, (s, v) => s.Unpack.Recycle = Flag(v)),
        new("agent.enabled", "bool", s => s.Agent.Enabled, (s, v) => s.Agent.Enabled = Flag(v)),
        new("agent.dir", "folder", s => s.Agent.Dir, (s, v) => s.Agent.Dir = AgentDir(s.Dir, Folder(v))),
    ];

    static DownloadSetting Count(string id, int min, int max, Func<DownloadsSettings, int> read, Action<DownloadsSettings, int> write) =>
        new(id, "number", s => read(s), (s, v) => write(s, (int)Number(v, min, max))) { Min = min, Max = max == int.MaxValue ? null : max };

    static DownloadSetting Choice(string id, (string Text, string Value)[] choices, Func<DownloadsSettings, string> read, Action<DownloadsSettings, string> write)
    {
        string[] values = [.. choices.Select(c => c.Value)];
        return new(id, "enum", s => read(s), (s, v) => write(s, OneOf(Text(v), values))) { Values = values };
    }

    // --- values from another program ---

    internal static string OneOf(string value, string[] values) => values.Contains(value) ? value : throw new ArgumentException("must be one of: " + string.Join(", ", values));
    static bool Flag(JsonElement v) => v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw new ArgumentException("must be true or false");
    static string Text(JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() is { Length: <= 8192 } s && !s.Any(char.IsControl) ? s : throw new ArgumentException("must be a text of one line");
    static long Number(JsonElement v, long min, long max) => v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) && n >= min && n <= max ? n
        : throw new ArgumentException(max == int.MaxValue ? $"must be a whole number from {min}" : $"must be a whole number from {min} to {max}");
    static double Fraction(JsonElement v) => v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) && d >= 0 && double.IsFinite(d) ? d : throw new ArgumentException("must be a number from 0");
    static JsonElement[] Each(JsonElement v, JsonValueKind kind) => v.ValueKind == JsonValueKind.Array && v.GetArrayLength() <= 1000 && v.EnumerateArray().All(i => i.ValueKind == kind) ? [.. v.EnumerateArray()] : throw new ArgumentException("must be a list");
    static JsonArray Texts(IEnumerable<string> texts) => new([.. texts.Select(t => (JsonNode)t)]);

    static string Folder(JsonElement v)
    {
        string dir = Text(v).Trim();
        return dir.Length == 0 || Path.IsPathFullyQualified(dir) && DownloadsClient.FullOrNull(dir) != null ? dir : throw new ArgumentException("must be a full path, or empty for the default");
    }

    static List<DownloadsFolderRule> Rules(JsonElement v) =>
    [
        .. Each(v, JsonValueKind.Object).Select(r =>
        {
            if (r.EnumerateObject().Any(m => m.Name is not ("name" or "types" or "dir"))) throw new ArgumentException("a rule has name, types and dir");
            return new DownloadsFolderRule
            {
                Name = r.TryGetProperty("name", out var name) ? Text(name).Trim() : "", Dir = r.TryGetProperty("dir", out var dir) ? Text(dir).Trim() : "",
                Types = r.TryGetProperty("types", out var types) ? Types(string.Join(' ', Each(types, JsonValueKind.String).Select(t => t.GetString()))) : [],
            };
        }),
    ];

    // --- what is typed on the page ---

    static bool On(string value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    /// Hosts, or file endings, one after the other.
    internal static List<string> Parts(string typed) => [.. (typed ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    internal static List<string> Types(string typed) => [.. Parts(typed).Select(t => t.TrimStart('.').ToLowerInvariant()).Distinct()];

    /// DL-28: switched on without a rule, the usual ones are there.
    internal static void SortByType(DownloadsFoldersSettings folders, bool on)
    {
        folders.Enabled = on;
        if (on && folders.Rules.Count == 0) folders.Rules = DownloadsSettings.DefaultFolderRules();
    }

    internal static bool Time(string raw, out string normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var parts = raw.Trim().Split(':');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int m)) return false;
        if (h < 0 || h > 23 || m < 0 || m > 59) return false;
        normalized = $"{h:00}:{m:00}";
        return true;
    }

    /// DL-20: a sign-in inside the address goes to its own places; the settings and the engine's session file never hold it. Null: none was in it.
    internal static (string Address, string User, string Password) Proxy(string typed)
    {
        string address = (typed ?? "").Trim();
        if (address.Length == 0) return ("", null, null);
        if (!address.Contains("://", StringComparison.Ordinal)) address = "http://" + address;
        int start = address.IndexOf("://", StringComparison.Ordinal) + 3, at = address.LastIndexOf('@');
        if (at < start) return (address, null, null);
        string[] signIn = address[start..at].Split(':', 2);
        return (address[..start] + address[(at + 1)..], signIn[0].Length > 0 ? Uri.UnescapeDataString(signIn[0]) : null, signIn.Length == 2 && signIn[1].Length > 0 ? Uri.UnescapeDataString(signIn[1]) : null);
    }

    internal static string OrByparr(string typed) => string.IsNullOrWhiteSpace(typed) ? ByparrUrl : typed.Trim();

    /// The agent's folder is kept only when it is another than the one that follows the download folder.
    internal static string AgentDir(string downloads, string typed) =>
        typed?.Trim() is { Length: > 0 } dir && !dir.Equals(DownloadsAgent.EffectiveDir(new() { Dir = downloads }), StringComparison.OrdinalIgnoreCase) ? dir : "";

    /// Seeding as it is now; ratio1 and hour1 are how older versions wrote it.
    internal static (string Mode, double Ratio, int Minutes) SeedingOf(DownloadsSettings s) => s.Seeding switch
    {
        "ratio1" => ("until", 1.0, 0), "hour1" => ("until", 0, 60), _ => (s.Seeding, s.SeedRatio, s.SeedMinutes),
    };
    static void Modern(DownloadsSettings s) => (s.Seeding, s.SeedRatio, s.SeedMinutes) = SeedingOf(s);

    /// The engine writes 256K; the page and programs say KB/s.
    internal static string EngineSpeed(int kbps) => kbps > 0 ? $"{kbps}K" : "0";
    internal static string EngineSpeed(string kbps) => EngineSpeed(int.TryParse(kbps?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0);
    internal static string SpeedText(string raw) => string.IsNullOrWhiteSpace(raw) || raw == "0" ? "0" : raw.TrimEnd('K', 'k');
    internal static int SpeedOf(string raw) => int.TryParse(SpeedText(raw), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? Math.Max(0, n) : 0;

    // --- engine options (DL-18, DL-19) ---

    static string Said(string raw) => raw?.Trim() ?? "";

    /// The changes that are none are left out; what is wrong comes back by its name. Throws as the service does when it can't be asked.
    internal static async Task<(Dictionary<string, string> Changes, Dictionary<string, string> Errors)> CheckEngineAsync(DownloadsClient client, IReadOnlyDictionary<string, string> asked, Func<string, string> standard)
    {
        var now = client.ReadSettings().Engine;
        var changes = asked.Where(c => Said(c.Value) != (now.TryGetValue(c.Key, out string v) ? v : standard(c.Key))).ToDictionary(c => c.Key, c => Said(c.Value), StringComparer.Ordinal);
        var check = changes.Where(c => c.Value.Length > 0 && c.Value != standard(c.Key)).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        return (changes, check.Count == 0 ? [] : await client.CheckOptionsAsync(check, "engine"));
    }

    /// What equals the engine's default is not written down.
    internal static void WriteEngine(DownloadsSettings s, IReadOnlyDictionary<string, string> changes, Func<string, string> standard)
    {
        foreach (var (name, raw) in changes)
            if (Said(raw) is { Length: > 0 } value && value != standard(name)) s.Engine[name] = value;
            else s.Engine.Remove(name);
    }

    /// Contract 8: a tracker's address without what may be a passkey.
    internal static string WithoutPasskey(string tracker)
    {
        if (!Uri.TryCreate(tracker, UriKind.Absolute, out var uri)) return "…";
        var path = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(p => p is "announce" or "scrape" or "announce.php" or "tracker" ? p : "…");
        return $"{uri.Scheme}://{uri.Authority}{string.Concat(path.Select(p => "/" + p))}{(uri.Query.Length > 0 ? "?…" : "")}";
    }
}
