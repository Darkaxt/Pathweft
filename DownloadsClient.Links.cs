using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileExplorer;

internal sealed class DownloadsTorBoxSettings
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    /// both, torrents or hosters.
    [JsonPropertyName("use")] public string Use { get; set; } = "both";
}

internal sealed class DownloadsClickNLoadSettings
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
}

/// One file inside a torrent or metalink (DL-24).
internal sealed record ResolvedTorrentFile(int Index, string Path, long Size);

/// One file the service found (DL-13, DL-24). State: online, offline or unknown. TorBox: no, yes or cached.
internal sealed record ResolvedLink(int Id, string Package, string Name, string Folder, long? Size, string State, string Host, string Url, string Detail, string TorBox, bool Mirror,
    string Kind = "file", ResolvedTorrentFile[] Files = null, bool NoFile = false)
{
    /// Taken unless it is gone. A mirror is taken too: it serves when the first address gives no file (DL-35).
    internal bool Wanted => State != "offline";
    /// The files these links lead to: a mirror counts only when its file's own link is not among them.
    internal static IEnumerable<T> FilesOf<T>(IEnumerable<T> all, Func<T, ResolvedLink> link) => all.GroupBy(x => link(x) is { Name: { } n } l ? (l.Folder + "\\" + n).ToLowerInvariant() : null)
        .SelectMany(g => g.Any(x => !link(x).Mirror) ? g.Where(x => !link(x).Mirror) : g.Take(1));
    internal static ResolvedLink[] FilesOf(IEnumerable<ResolvedLink> all) => [.. FilesOf(all, l => l)];
    internal string ShownName => (Folder.Length > 0 ? Folder + "\\" : "") + (Name ?? Url);
}
internal sealed record ResolvedList(bool Done, int Checked, int Total, string Note, ResolvedLink[] Links)
{
    internal bool NeedsPassword => Links.Any(l => l.Detail?.Contains("needs its password", StringComparison.Ordinal) == true);
}

/// A site TorBox fetches from (DL-33). A limit of 0 is none.
internal sealed record TorBoxSite(string Name, string Domains, bool Up, bool Stream, string Note, long LinksUsed, long LinksLimit, long BytesUsed, long BytesLimit);

/// DL-14: the TorBox key's only place is Credential Manager; the service reads it there.
internal static class TorBoxKey
{
    internal static string Target = "Pathweft/TorBox/ApiKey/v1";
    internal static bool Saved
    {
        get
        {
            try { return RemoteCredentials.Read(Target) is { Length: > 0 }; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }
    }
    internal static void Save(string key) => RemoteCredentials.Write(Target, "TorBox", key.Trim());
    internal static void Remove() => RemoteCredentials.Delete(Target);
}

// DL-13, DL-14, DL-16, DL-17: the calls of the service's own port (docs/DOWNLOADS.md, the interface).
internal sealed partial class DownloadsClient
{
    // Adding a few hundred links or asking TorBox takes longer than the engine's calls.
    static readonly HttpClient LinksHttp = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };

    /// Why Click'n'Load does not listen, as of the last list.
    internal string ClickNLoadProblem { get; private set; }

    internal static bool IsJob(string gid) => gid?.StartsWith("job-", StringComparison.Ordinal) == true;

    int ResolverPort() => ReadRpcInfo()?.Resolver ?? 0;

    /// Throws InvalidOperationException with the service's words when it refuses, DownloadUncertainOutcomeException when a change's
    /// answer was lost, IOException when it cannot be asked.
    async Task<JsonElement> CallLinksAsync(string method, object args, bool changes, CancellationToken cancel)
    {
        if (Enabled && !await IsAliveAsync(cancel) && !await StartAsync(cancel)) throw new IOException(LastError ?? "The downloads service did not start.");
        if (ReadRpcInfo() is not { Resolver: int port } info || port == 0) throw new IOException("The downloads service is not running.");
        try { return (await CallRawAsync(port, info.Secret, method, [args ?? new { }], cancel, LinksHttp)).Value; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            if (changes) throw new DownloadUncertainOutcomeException("The downloads service's answer was lost; look at the list before trying again.", ex);
            throw new IOException("The downloads service did not answer: " + ex.Message, ex);
        }
    }

    internal async Task<string> ResolveAsync(string text, string[] files = null, string password = null, CancellationToken cancel = default) =>
        (await CallLinksAsync("pathweft.resolve", new { text = text ?? "", files = files ?? [], password }, false, cancel)).GetProperty("id").GetString();

    internal async Task<ResolvedList> ResolveStatusAsync(string id, CancellationToken cancel = default)
    {
        var r = await CallLinksAsync("pathweft.resolveStatus", new { id }, false, cancel);
        var links = new List<ResolvedLink>();
        foreach (var p in r.GetProperty("packages").EnumerateArray())
        {
            string package = Str(p, "name");
            foreach (var l in p.GetProperty("links").EnumerateArray())
            {
                ResolvedTorrentFile[] tfiles = null;
                if (l.TryGetProperty("files", out var fl) && fl.ValueKind == JsonValueKind.Array && fl.GetArrayLength() > 0)
                {
                    var list = new List<ResolvedTorrentFile>();
                    foreach (var f in fl.EnumerateArray())
                        list.Add(new((int)ParseLong(f, "index"), Str(f, "path") ?? "", ParseLong(f, "size")));
                    tfiles = list.ToArray();
                }
                links.Add(new((int)ParseLong(l, "id"), package, Str(l, "name"), Str(l, "folder") ?? "", ParseLong(l, "size", -1) is >= 0 and var size ? size : null, Str(l, "state"), Str(l, "host"),
                    Str(l, "url"), Str(l, "detail"), Str(l, "torbox") ?? "no", l.TryGetProperty("mirror", out var m) && m.ValueKind == JsonValueKind.True,
                    Str(l, "kind") ?? "file", tfiles, l.TryGetProperty("nofile", out var none) && none.ValueKind == JsonValueKind.True));
            }
        }
        return new(Str(r, "state") == "done", (int)ParseLong(r, "checked"), (int)ParseLong(r, "total"), Str(r, "note"), links.ToArray());
    }

    /// Asks until the list is complete; the service itself stops after three minutes.
    internal async Task<ResolvedList> ResolvedAsync(string id, IProgress<ResolvedList> progress = null, CancellationToken cancel = default)
    {
        while (true)
        {
            var list = await ResolveStatusAsync(id, cancel);
            progress?.Report(list);
            if (list.Done) return list;
            await Task.Delay(250, cancel);
        }
    }

    internal async Task ForgetResolveAsync(string id)
    {
        try { await CallLinksAsync("pathweft.resolveCancel", new { id }, false, CancellationToken.None); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { } // it is forgotten after half an hour anyway
    }

    /// Adds links of a finished list. Ids are the engine's or a waiting job's.
    internal async Task<DownloadAddResult> AddResolvedAsync(string id, ResolvedLink[] links, string folder, bool subfolders, bool torBox, bool plain = false, CancellationToken cancel = default,
        Dictionary<string, string> options = null, Dictionary<string, int[]> files = null, string start = null)
    {
        var r = await CallLinksAsync("pathweft.addResolved", new { id, links = links.Select(l => l.Id).ToArray(), dir = folder, subfolders, torbox = torBox, plain, options, files, start }, true, cancel);
        // One id for each file; a mirror has the id of its file (DL-35).
        var ids = r.GetProperty("gids").EnumerateArray().Concat(r.GetProperty("jobs").EnumerateArray()).Select(g => g.GetString()).Distinct().ToList();
        bool unknown = false;
        var errors = new List<(string, string)>();
        foreach (var e in r.GetProperty("errors").EnumerateArray())
        {
            long link = ParseLong(e, "link");
            errors.Add((links.FirstOrDefault(l => l.Id == link)?.ShownName ?? "link", Str(e, "error")));
            unknown |= e.TryGetProperty("uncertain", out var u) && u.ValueKind == JsonValueKind.True;
        }
        if (ids.Count > 0) DownloadProgressWatcher.NotifyChanged();
        return new(ids.Count + errors.Count, ids, errors, unknown, 0);
    }

    async Task<(List<DownloadItem> Jobs, Dictionary<string, string> Notes, Dictionary<string, DownloadSource> Sources, HashSet<string> Replaced, string Error)> ReadJobsAsync(CancellationToken cancel)
    {
        var jobs = new List<DownloadItem>();
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        var sources = new Dictionary<string, DownloadSource>(StringComparer.Ordinal);
        var replaced = new HashSet<string>(StringComparer.Ordinal);
        if (ReadRpcInfo() is not { } info || info.Resolver == 0)
            return (jobs, notes, sources, replaced, "The downloads service descriptor could not be read.");
        if (info.Resolver is not int port) // only a readable pre-resolver descriptor for a live service proves no jobs list
            return (jobs, notes, sources, replaced, IsDownloaddProcess(info.Pid) ? null : "The downloads service is unavailable.");
        try
        {
#if DEBUG
            if (SilentForVerification?.Invoke("pathweft.jobs") == true) throw new TaskCanceledException();
#endif
            var r = (await CallRawAsync(port, info.Secret, "pathweft.jobs", [new { }], cancel)).Value;
            foreach (var j in r.GetProperty("jobs").EnumerateArray())
            {
                string state = Str(j, "state"), note = Str(j, "note") ?? "";
                bool failed = state == "failed";
                jobs.Add(new(Str(j, "id"), Str(j, "name"), state switch { "failed" => "error", "fetching" => "active", _ => state }, ParseLong(j, "size"), ParseLong(j, "done"), ParseLong(j, "speed"), 0,
                    Str(j, "dir"), [], "", failed ? note : "", false, failed ? "" : note, [], Unresolved: Str(j, "unresolved"),
                    FailureEpisode: failed ? Str(j, "failureEpisode") : null,
                    From: j.TryGetProperty("from", out var from) ? DownloadSource.Read(from) : null, Again: ParseLong(j, "again")));
            }
            foreach (var n in r.GetProperty("notes").EnumerateObject()) notes[n.Name] = n.Value.GetString();
            if (r.TryGetProperty("sources", out var known) && known.ValueKind == JsonValueKind.Object)
                foreach (var s in known.EnumerateObject())
                    if (DownloadSource.Read(s.Value) is { } source) sources[s.Name] = source;
            if (r.TryGetProperty("replaced", out var gone) && gone.ValueKind == JsonValueKind.Array)
                replaced.UnionWith(gone.EnumerateArray().Select(g => g.GetString()));
            ClickNLoadProblem = Str(r, "clicknload");
            return (jobs, notes, sources, replaced, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidOperationException or KeyNotFoundException
            || ex is OperationCanceledException && !cancel.IsCancellationRequested) { return ([], new(StringComparer.Ordinal), new(StringComparer.Ordinal), [], Reason(ex)); }
    }

    /// DL-32: which of these failed downloads stand on a name without a usable address ("" for the others).
    internal async Task<Dictionary<string, string>> UnresolvedAsync(string[] gids, CancellationToken cancel = default) =>
        (await CallLinksAsync("pathweft.unresolved", new { gids }, false, cancel)).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal);

    async Task<JsonElement?> PauseJobAsync(string id, bool paused, CancellationToken cancel)
    {
        try { return await CallLinksAsync("pathweft.jobPause", new { id, paused }, true, cancel); }
        catch (IOException ex) when (id == null && ex is not DownloadUncertainOutcomeException) { return null; } // Pause all: the engine's own answer tells
    }

    async Task<DownloadDeleteResult> RemoveJobAsync(string id, CancellationToken cancel)
    {
        bool removed = (await CallLinksAsync("pathweft.jobRemove", new { id }, true, cancel)).GetProperty("removed").GetBoolean();
        return new(removed, [], [], removed ? null : "It is no longer waiting; look at the list again.");
    }

    /// What web pages sent through Click'n'Load since the last look (DL-17).
    internal async Task<(string Id, string Package)[]> PendingAsync(CancellationToken cancel = default) =>
        (await CallLinksAsync("pathweft.pending", null, false, cancel)).EnumerateArray().Select(p => (Str(p, "id"), Str(p, "package"))).ToArray();

    internal async Task<(bool Ok, string Message)> CheckTorBoxAsync(CancellationToken cancel = default)
    {
        var r = await CallLinksAsync("pathweft.torboxCheck", null, false, cancel);
        return (r.GetProperty("ok").GetBoolean(), Str(r, "message"));
    }

    /// The sites TorBox fetches from, as the account has them now (DL-33).
    internal async Task<TorBoxSite[]> TorBoxSitesAsync(CancellationToken cancel = default) =>
        [.. (await CallLinksAsync("pathweft.torboxSites", null, false, cancel)).EnumerateArray().Select(h => new TorBoxSite(Str(h, "name"), string.Join(", ", h.GetProperty("domains").EnumerateArray().Select(d => d.GetString())),
            h.GetProperty("up").GetBoolean(), h.GetProperty("stream").GetBoolean(), Str(h, "note"), ParseLong(h, "linksUsed"), ParseLong(h, "linksLimit"), ParseLong(h, "bytesUsed"), ParseLong(h, "bytesLimit")))];

    /// DL-34: Resume or Try again. A failed download asks its source for a new address and goes on with the file it has. The id it has from now on.
    internal Task<string> ResumeAsync(string gid, CancellationToken cancel = default)
    {
        Blocks.UserChangesPause(gid);
        return ResumeForBlockAsync(gid, cancel);
    }

    internal async Task<string> ResumeForBlockAsync(string gid, CancellationToken cancel = default) =>
        Str(await CallLinksAsync("pathweft.resume", new { id = gid }, true, cancel), "id");

    internal Task<JsonElement?> PauseForBlockAsync(string gid) => PauseJobAsync(gid, true, CancellationToken.None);

    /// Everything paused or failed. What could not be started, with its name.
    internal async Task<string[]> ResumeAllAsync(CancellationToken cancel = default)
    {
        Blocks.UserChangesPause(null);
        return [.. (await CallLinksAsync("pathweft.resume", new { }, true, cancel)).GetProperty("errors").EnumerateArray().Select(e => e.GetString())];
    }

    /// The event the service sets when a page sent links: the name of its single-instance mutex, with Grab (win.rs).
    internal string GrabEventName
    {
        get
        {
            string full = FinalDirectoryOrNull(ProfileDir) ?? ProfileDir;
            if (full.StartsWith(@"\\?\", StringComparison.Ordinal)) full = full[4..];
            byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(full.TrimEnd('\\', '/').ToLowerInvariant()));
            return @"Local\Pathweft.Downloads.Grab." + Convert.ToHexStringLower(hash)[..16];
        }
    }
}
