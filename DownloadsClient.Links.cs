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

/// One file the service found (DL-13, DL-24). State: online, offline or unknown. TorBox: no, yes or cached. Ready: what the account said of it, if it did.
internal sealed record ResolvedLink(int Id, string Package, string Name, string Folder, long? Size, string State, string Host, string Url, string Detail, string TorBox, bool Mirror,
    string Kind = "file", ResolvedTorrentFile[] Files = null, bool NoFile = false, long? RetryAt = null, string Source = null, bool? Ready = null, bool Chosen = true, bool Taken = false, string Hash = null)
{
    /// Taken unless it is gone. A mirror is taken too: it serves when the first address gives no file (DL-35).
    internal bool Wanted => State != "offline" && !NotAFile;
    /// Taken when nobody chooses. Not chosen: what a shared folder has when the linked place in it is gone (MEGA-R6). Taken: by a program, from
    /// this list, before (MEGA-R4).
    internal bool Ticked => Wanted && Chosen && !Taken;
    /// A share whose files are not known (its key is missing, its site wants to be asked later), or a remark about one. An address that only
    /// did not answer as a file may still be one.
    internal bool NotAFile => NoFile && Kind == "host";
    internal bool NeedsPassword => Detail?.Contains("needs its password", StringComparison.Ordinal) == true;
    /// From then on its site gives the list again.
    internal DateTime? ListFrom => NotAFile && RetryAt is { } at ? DateTimeOffset.FromUnixTimeSeconds(at).LocalDateTime : null;
    /// The files these links lead to: a mirror counts only when its file's own link is not among them.
    internal static IEnumerable<T> FilesOf<T>(IEnumerable<T> all, Func<T, ResolvedLink> link) => all.GroupBy(x => link(x) is { Name: { } n } l ? (l.Folder + "\\" + n).ToLowerInvariant() : null)
        .SelectMany(g => g.Any(x => !link(x).Mirror) ? g.Where(x => !link(x).Mirror) : g.Take(1));
    internal static ResolvedLink[] FilesOf(IEnumerable<ResolvedLink> all) => [.. FilesOf(all, l => l)];
    /// The sites these come from, for a sign-in.
    internal static string[] SitesOf(IEnumerable<ResolvedLink> links) =>
        [.. links.Select(l => Uri.TryCreate(l.Url, UriKind.Absolute, out var u) ? u.Host : l.Host).Where(h => !string.IsNullOrWhiteSpace(h)).Distinct(StringComparer.OrdinalIgnoreCase)];
    internal string ShownName => (Folder.Length > 0 ? Folder + "\\" : "") + (Name ?? Url);
}
internal sealed record ResolvedList(bool Done, int Checked, int Total, string Note, ResolvedLink[] Links)
{
    internal bool NeedsPassword => Links.Any(l => l.NeedsPassword);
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
#if DEBUG
        if (ResolverOverrideForVerification != null) return await ResolverOverrideForVerification(method, args);
#endif
        if (Enabled && !await IsAliveAsync(cancel) && !await StartAsync(cancel)) throw new IOException(LastError ?? "The downloads service did not start.");
        if (ReadRpcInfo() is not { Resolver: int port } info || port == 0) throw new IOException("The downloads service is not running.");
        try { return (await CallRawAsync(port, info.Secret, method, [args ?? new { }], cancel, LinksHttp)).Value; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            if (changes) throw new DownloadUncertainOutcomeException("The downloads service's answer was lost; look at the list before trying again.", ex);
            throw new IOException("The downloads service did not answer: " + ex.Message, ex);
        }
    }

    internal async Task<string> ResolveAsync(string text, string[] files = null, string password = null, CancellationToken cancel = default, bool torbox = true, bool fresh = false, bool? lookup = null) =>
        (await CallLinksAsync("pathweft.resolve", new { text = text ?? "", files = files ?? [], password, torbox, lookup = lookup ?? torbox, fresh }, false, cancel)).GetProperty("id").GetString();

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
                    Str(l, "kind") ?? "file", tfiles, l.TryGetProperty("nofile", out var none) && none.ValueKind == JsonValueKind.True,
                    ParseLong(l, "retry_at") is > 0 and var again ? again : null, Str(l, "source"), l.TryGetProperty("ready", out var ready) && ready.ValueKind is JsonValueKind.True or JsonValueKind.False ? ready.GetBoolean() : null,
                    !l.TryGetProperty("chosen", out var chosen) || chosen.ValueKind != JsonValueKind.False, l.TryGetProperty("taken", out var taken) && taken.ValueKind == JsonValueKind.True, Str(l, "hash")));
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

    /// A list nobody needs any more. One that a web page has sent stays until it is decided (DL-17).
    internal async Task ForgetResolveAsync(string id)
    {
        try { await EndListAsync(id); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { } // it is forgotten after half an hour anyway
    }

    /// Whether the list was there and is ended now, or waits for an answer to the web page that sent it. One that a program has begun to take
    /// is ended by that program only.
    internal async Task<(bool Ended, bool Waits)> EndListAsync(string id, string program = null, CancellationToken cancel = default)
    {
        var r = await CallLinksAsync("pathweft.resolveCancel", new { id, program }, true, cancel);
        return (r.GetProperty("cancelled").GetBoolean(), r.GetProperty("waits").GetBoolean());
    }

    /// The box is closed or shows something else: a web page's links it showed are decided with that (DL-17).
    internal async Task LeaveListAsync(string id)
    {
        try { if ((await EndListAsync(id)).Waits) await DropPendingAsync([id]); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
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
        static int[] Numbers(JsonElement of, string name) => of.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Array ? [.. n.EnumerateArray().Select(x => x.GetInt32())] : null;
        DownloadJoin[] torrents = r.TryGetProperty("torrents", out var told) && told.ValueKind == JsonValueKind.Array
            ? [.. told.EnumerateArray().Select(t => new DownloadJoin(Str(t, "gid"), t.TryGetProperty("joined", out var j) && j.ValueKind == JsonValueKind.True, Numbers(t, "added"), Numbers(t, "present")))] : null;
        return new(ids.Count + errors.Count, ids, errors, unknown, 0, Str(r, "accountTrouble"), torrents);
    }

    /// What the service keeps beside the engine's rows. Returning: failed and complete rows that go on by themselves, with the reason (DL-46). Moved: old ids and
    /// the ones their downloads have now. Sources is null when the service does not tell them.
    sealed record JobsRead(List<DownloadItem> Jobs, Dictionary<string, string> Notes, Dictionary<string, DownloadSource> Sources, HashSet<string> Replaced,
        Dictionary<string, string> Returning, Dictionary<string, string> Moved, string Error)
    {
        /// DL-32: they start again once their name has an address.
        internal HashSet<string> GoingOn { get; init; } = [];
        /// DL-29: by download, what Pathweft's window did with its archive; empty while no window runs.
        internal Dictionary<string, string> Unpack { get; init; } = [];
        /// MEGA-R1: engine downloads that used the saved site account.
        internal HashSet<string> WithAccount { get; init; } = [];
        internal Dictionary<string, KeptTorrent> Torrents { get; init; } = [];
        /// TORR-10: by job or download.
        internal Dictionary<string, KeptSet> Sets { get; init; } = [];
        internal static JobsRead Failed(string why) => new([], [], null, [], [], [], why);
    }

    /// The service says of these rows, which the engine lists as failed or complete, whether they go on: a complete one may be a page in place of
    /// the file, and the next address is asked (DL-36).
    Task<JobsRead> ReadJobsAsync(IReadOnlyCollection<DownloadItem> ended, CancellationToken cancel) =>
        ReadJobsAsync([.. ended.Where(i => i.Status == "error").Select(i => i.Gid)], [.. ended.Where(i => i.Status == "complete").Select(i => i.Gid)], cancel);

    async Task<JobsRead> ReadJobsAsync(string[] failed, string[] complete, CancellationToken cancel)
    {
        int port = 0;
        string secret = null;
#if DEBUG
        // A wholly scripted client has no service. A scripted resolver alone changes nothing here.
        bool scripted = RpcReadOverrideForVerification != null && ResolverOverrideForVerification != null;
        if (!scripted)
#endif
        {
            if (ReadRpcInfo() is not { } info || info.Resolver == 0) return JobsRead.Failed("The downloads service descriptor could not be read.");
            if (info.Resolver is not int resolver) // only a readable pre-resolver descriptor for a live service proves no jobs list
                return JobsRead.Failed(IsDownloaddProcess(info.Pid) ? null : "The downloads service is unavailable.");
            (port, secret) = (resolver, info.Secret);
        }
        try
        {
#if DEBUG
            if (SilentForVerification?.Invoke("pathweft.jobs") == true) throw new TaskCanceledException();
            var r = scripted ? await ResolverOverrideForVerification("pathweft.jobs", new { failed, complete })
                : (await CallRawAsync(port, secret, "pathweft.jobs", [new { failed, complete }], cancel)).Value;
#else
            var r = (await CallRawAsync(port, secret, "pathweft.jobs", [new { failed, complete }], cancel)).Value;
#endif
            var jobs = new List<DownloadItem>();
            foreach (var j in r.GetProperty("jobs").EnumerateArray())
            {
                string state = Str(j, "state"), note = Str(j, "note") ?? "", chooses = Str(j, "chooses");
                bool ended = state == "failed";
                bool? torBox = DownloadSource.Route(j);
                var source = j.TryGetProperty("from", out var from) ? DownloadSource.Read(from) : null;
                source = source == null ? torBox == true ? DownloadSource.ByTorBox : null : source with { TorBox = source.TorBox ?? torBox };
                jobs.Add(new(Str(j, "id"), Str(j, "name"), state switch { "failed" => "error", "fetching" => "active", _ => state }, ParseLong(j, "size"), ParseLong(j, "done"), ParseLong(j, "speed"), 0,
                    Str(j, "dir"), [], "", ended ? note : "", false, ended ? "" : note, [], Unresolved: Str(j, "unresolved"),
                    FailureEpisode: ended ? Str(j, "failureEpisode") : null, From: source, Again: ParseLong(j, "again"),
                    WithAccount: j.TryGetProperty("withAccount", out var wa) && wa.ValueKind == JsonValueKind.True, Chooses: chooses) { Phase = Str(j, "phase"), ProgramCandidates = chooses != null ? 1 : 0 });
            }
            Dictionary<string, string> Words(string name) => r.TryGetProperty(name, out var all) && all.ValueKind == JsonValueKind.Object
                ? all.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal) : [];
            Dictionary<string, DownloadSource> sources = null;
            if (r.TryGetProperty("sources", out var known) && known.ValueKind == JsonValueKind.Object)
            {
                sources = new(StringComparer.Ordinal);
                foreach (var s in known.EnumerateObject())
                    if (DownloadSource.Read(s.Value) is { } source) sources[s.Name] = source;
            }
            var replaced = new HashSet<string>(StringComparer.Ordinal);
            if (r.TryGetProperty("replaced", out var gone) && gone.ValueKind == JsonValueKind.Array)
                replaced.UnionWith(gone.EnumerateArray().Select(g => g.GetString()));
            var withAccount = new HashSet<string>(StringComparer.Ordinal);
            if (r.TryGetProperty("withAccount", out var used) && used.ValueKind == JsonValueKind.Object)
                foreach (var p in used.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.True) withAccount.Add(p.Name);
            ClickNLoadProblem = Str(r, "clicknload");
            return new(jobs, Words("notes"), sources, replaced, Words("returning"), Words("moved"), null) { Unpack = Words("unpack"), WithAccount = withAccount, Torrents = ReadKeptTorrents(r), Sets = ReadSets(r), GoingOn = r.TryGetProperty("allowed", out var going) && going.ValueKind == JsonValueKind.Array ? [.. going.EnumerateArray().Select(g => g.GetString())] : [] };
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidOperationException or KeyNotFoundException
            || ex is OperationCanceledException && !cancel.IsCancellationRequested) { return JobsRead.Failed(Reason(ex)); }
    }

    const string StartingAgain = "Starting again";
    /// Ids the service still knows and the engine does not, asked once.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> forgotten = new(StringComparer.Ordinal);

    static DownloadItem Waiting(DownloadItem ended, string why) => ended with { Status = "waiting", ErrorCode = "", ErrorMessage = "", ModuleNote = why, DownloadSpeed = 0, UploadSpeed = 0, Returning = true,
        TorrentFiles = ended.TorrentFiles?.Select(f => f.State == "error" ? f with { State = "waiting", Error = "" } : f).ToArray() };

    /// DL-46, MEGA-R1: enriches one engine row with service state (waiting-on-retry for ended rows, and withAccount for all states).
    async Task<(DownloadItem Item, string Error)> GoesOnAsync(DownloadItem item, CancellationToken cancel)
    {
        if (item == null || IsJob(item.Gid)) return (item, null);
        bool ended = item.Status is "error" or "complete";
        var known = await ReadJobsAsync([item], cancel);
        if (known.Error != null) return ended ? (null, known.Error) : (item, null);
        if (ended) item = known.Moved.ContainsKey(item.Gid) ? Waiting(item, StartingAgain) : known.Returning.TryGetValue(item.Gid, out string why) ? Waiting(item, why) : item;
        if (known.WithAccount.Contains(item.Gid)) item = item with { WithAccount = true };
        return (WithKept(item, known), null);
    }

    /// The engine's rows and the waiting ones as one list. They are read one after the other while downloads move between them: each download is in it
    /// once, and one that goes on by itself never as failed (DL-46).
    async Task<(List<DownloadItem> Items, string Error)> OneListAsync(List<DownloadItem> read, JobsRead known, Dictionary<string, DownloadModuleNote> modules, CancellationToken cancel)
    {
        var order = new List<string>();
        var rows = new Dictionary<string, DownloadItem>(StringComparer.Ordinal);
        string error = null;
        foreach (var i in read)
        {
            if (!rows.ContainsKey(i.Gid)) order.Add(i.Gid);
            rows[i.Gid] = i; // the later answer
        }
        foreach (string gid in (known.Sources?.Keys ?? Enumerable.Empty<string>()).Concat(known.Moved.Values).Distinct().ToArray())
        {
            // Handed to the engine after its lists were read.
            if (IsJob(gid) || rows.ContainsKey(gid) || forgotten.ContainsKey(gid)) continue;
            string before = LastError;
            var (answer, unread) = await TryReadOnceAsync("aria2.tellStatus", [gid], cancel);
            if (answer is { ValueKind: JsonValueKind.Object } row)
            {
                var (item, goesErr) = await GoesOnAsync(ParseItem(row, modules), cancel);
                if (goesErr != null) error ??= goesErr;
                else { order.Add(gid); rows[gid] = item; }
            }
            else if (!unread && LastError is { } said && (said.Contains("not found", StringComparison.Ordinal) || said.Contains("No such", StringComparison.Ordinal)))
            {
                // One that is only just being added is asked for again.
                if (!known.Moved.ContainsValue(gid)) forgotten[gid] = true;
            }
            else
            {
                error ??= LastError ?? $"Could not read status for {gid}.";
            }
            LastError = before;
        }
        var jobs = known.Jobs.Select(j => j.Gid).ToHashSet(StringComparer.Ordinal);
        var list = new List<DownloadItem>(order.Count + jobs.Count);
        foreach (string gid in order)
        {
            var i = rows[gid];
            if (known.Moved.TryGetValue(gid, out string now))
            {
                if (rows.ContainsKey(now) || jobs.Contains(now)) continue;
                i = Waiting(i, StartingAgain);
            }
            else if (known.Replaced.Contains(gid)) continue; // the engine still lets go of it; its successor is in the list
            else if (i.Status is "error" or "complete" && known.Returning.TryGetValue(gid, out string why)) i = Waiting(i, why);
            if (i.ModuleNote.Length == 0 && known.Notes.TryGetValue(gid, out string note)) i = i with { ModuleNote = note };
            // What the service does not name the engine fetches by itself.
            if (known.Sources != null) i = i with { From = known.Sources.GetValueOrDefault(gid) ?? (i.From == null ? null : i.From with { TorBox = false }) };
            if (known.WithAccount.Contains(gid)) i = i with { WithAccount = true };
            list.Add(WithKept(known.Unpack.TryGetValue(gid, out string unpacked) ? i with { Unpack = unpacked } : i, known));
        }
        // CHO-6: the engine starts it once the other download of that torrent has ended.
        var running = list.Where(i => i.Status == "active" && !string.IsNullOrEmpty(i.InfoHash)).Select(i => i.InfoHash).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int n = 0; n < list.Count; n++)
            if (list[n] is { Status: "waiting", ModuleNote.Length: 0, InfoHash.Length: > 0 } i && running.Contains(i.InfoHash)) list[n] = i with { ModuleNote = "Another download of this torrent is running" };
        list.AddRange(known.Jobs.Select(j => j.ModuleNote == CaptchaNote && Preview.CaptchaQuiet.Busy(j.Gid) ? j with { ModuleNote = CheckNote } : j).Select(j => WithKept(j, known)));
        return (list, error);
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

    /// What web pages sent through Click'n'Load and nobody has answered yet (DL-17).
    internal async Task<(string Id, string Package)[]> PendingAsync(CancellationToken cancel = default) =>
        (await CallLinksAsync("pathweft.pending", null, false, cancel)).EnumerateArray().Select(p => (Str(p, "id"), Str(p, "package"))).ToArray();

    /// Nobody gets these requests of web pages; those that had been answered already are not in the reply.
    internal async Task<string[]> DropPendingAsync(string[] ids, CancellationToken cancel = default) =>
        [.. (await CallLinksAsync("pathweft.drop", new { ids }, true, cancel)).GetProperty("dropped").EnumerateArray().Select(g => g.GetString())];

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
    internal async Task<string> ResumeAsync(string gid, CancellationToken cancel = default) =>
        Str(await CallLinksAsync("pathweft.resume", new { id = gid }, true, cancel), "id");

    /// DL-32: it asks no more until its name is allowed; nothing is changed when a person paused or started it.
    internal Task StopForNameAsync(string id) => CallLinksAsync("pathweft.jobPause", new { id, paused = true, block = true }, true, CancellationToken.None);

    /// PROG-25: `downloads`: ids with the name each stands on. Those that go on by themselves now.
    internal async Task<string[]> NameAllowedAsync(string domain, Dictionary<string, string> downloads, CancellationToken cancel = default) =>
        [.. (await CallLinksAsync("pathweft.nameAllowed", new { domain, downloads }, true, cancel)).EnumerateArray().Select(g => g.GetString())];

    /// DL-29: all notes about unpacking, for whoever reads the list.
    internal Task TellUnpackNotesAsync(IReadOnlyDictionary<string, string> notes) => CallLinksAsync("pathweft.unpackNotes", new { notes }, false, CancellationToken.None);

    /// DET-2: the last five minutes, from the service; it samples whether a page is open or not.
    internal async Task<(DateTimeOffset Time, double? Down, double? Up)[]> SpeedsAsync(string id, CancellationToken cancel = default) =>
        [.. (await CallLinksAsync("pathweft.speeds", new { id }, false, cancel)).EnumerateArray().Select(s => (DateTimeOffset.FromUnixTimeSeconds(s[0].GetInt64()), (double?)s[1].GetInt64(), (double?)s[2].GetInt64()))];

    /// REM-6: a list of links like the one this download came from, and the folder it is in.
    internal async Task<(string Id, string Folder)> AgainAsync(string id, bool torbox, bool? lookup = null, CancellationToken cancel = default)
    {
        var r = await CallLinksAsync("pathweft.again", new { id, torbox, lookup = lookup ?? torbox }, false, cancel);
        return (Str(r, "id"), Str(r, "folder"));
    }

    internal async Task StartCandidateAsync(string id, string choice, CancellationToken cancel = default) =>
        _ = await CallLinksAsync("pathweft.startCandidate", new { id, choice }, true, cancel);

    // A held shared request is addressable by Resume but is not a second row in the Downloads page.
    internal async Task<Dictionary<string, string>> SavedTorBoxHoldsAsync()
    {
        var r = await CallLinksAsync("pathweft.jobs", new { }, false, CancellationToken.None);
        return r.TryGetProperty("savedTorBoxHolds", out var held) && held.ValueKind == JsonValueKind.Object
            ? held.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString(), StringComparer.Ordinal) : new(StringComparer.Ordinal);
    }

    internal const string ChooseFirst = "Its files are still to be chosen";
    internal const string ProgramChoiceActivity = "Waiting for requesting program";
    internal const string ProgramChoiceHelp = "On hold until the requesting program chooses files. There is no desktop chooser for these candidates.";
    internal static string StillWait(ResumedMany result) => StillWait(result.Waiting)
        + (result.Left.Any(IsJob) ? " " + ProgramChoiceHelp : "");
    internal static bool WaitsForChoice(DownloadItem i) => !i.AutoTorrentHeld && i.Chooses != null;
    /// CHO-2: what resuming several downloads left alone. No reason is named: a list is also held for another one than its files.
    internal static string StillWait(int torrents) => torrents == 1 ? "1 download is still on hold and was not started." : $"{torrents} downloads are still on hold and were not started.";

    /// CHO-2: several downloads that were named, resumed together. The service leaves those alone whose files are still to be chosen: Left has their
    /// ids, Waiting the number of their torrents. Now: the new id of a failed one that was added again.
    internal sealed record ResumedMany((string Id, string Error)[] Errors, string[] Left, int Waiting, Dictionary<string, string> Now);
    internal async Task<ResumedMany> ResumeManyAsync(string[] ids, CancellationToken cancel = default)
    {
        if (ids.Length == 0) return new([], [], 0, []);
        var told = await CallLinksAsync("pathweft.resume", new { ids }, true, cancel);
        return new([.. told.GetProperty("errors").EnumerateArray().Select(e => (Str(e, "id"), Str(e, "message")))], [.. told.GetProperty("left").EnumerateArray().Select(e => e.GetString())],
            (int)ParseLong(told, "waiting"), told.GetProperty("ids").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString(), StringComparer.Ordinal));
    }

    internal const string WaitingUnread = "Everything that could be was started; whether downloads are still on hold could not be read.";

    /// Everything paused or failed. What could not be started, with its name, and how many wait for a choice of their files.
    internal async Task<string[]> ResumeAllAsync(CancellationToken cancel = default)
    {
        var told = await CallLinksAsync("pathweft.resume", new { }, true, cancel);
        // null: it could not be read (#781).
        bool unread = told.TryGetProperty("waiting", out var number) && number.ValueKind == JsonValueKind.Null;
        int waiting = unread ? 0 : (int)ParseLong(told, "waiting");
        string left = unread ? WaitingUnread : waiting > 0 ? StillWait(waiting) : null;
        if (ParseLong(told, "program_waiting") > 0) left = left == null ? ProgramChoiceHelp : left + " " + ProgramChoiceHelp;
        return [.. told.GetProperty("errors").EnumerateArray().Select(e => e.GetString()), .. left != null ? new[] { left } : []];
    }

    /// DL-48: by speed, one more start for this download without pausing another. Not started, with nothing changed, while the engine starts them by
    /// number. Left, with nothing changed: its files are still to be chosen. whole: the user started this one row that he saw waiting for that (#766).
    internal async Task<(bool Started, bool Left)> ForceStartAsync(string gid, bool whole = false, CancellationToken cancel = default)
    {
        var told = await CallLinksAsync("pathweft.forceStart", new { id = gid, whole }, true, cancel);
        return (told.GetProperty("started").GetBoolean(), told.GetProperty("left").GetBoolean());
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
