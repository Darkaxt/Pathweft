using System.IO;
using System.Text.Json.Nodes;

namespace FileExplorer;

// docs/DOWNLOADS-TORRENTS.md, TORR-02, TORR-06: a file of a torrent by its own id, `<gid>#<number>`, for programs and agents. A plain id is the whole.

/// A file of a torrent in the list as a download of its own.
internal static class DownloadFileItems
{
    const int MostNamed = 20;

    internal static bool IsFile(string id) => DownloadFileId.TryParse(id, out _, out _);
    internal static string GidOf(string id) => DownloadFileId.TryParse(id, out string gid, out _) ? gid : id;

    /// The id of a file after a change: a torrent that had ended can go on under another one.
    internal static string Now(string id, IReadOnlyDictionary<string, string> moved) =>
        DownloadFileId.TryParse(id, out string gid, out int number) && moved.TryGetValue(gid, out string to) ? DownloadFileId.Of(to, number) : id;

    /// What belongs to the whole torrent (its speed, its error, its archive, its queue) is left out.
    internal static DownloadItem Of(DownloadItem i, DownloadTorrentFile f) => i with
    {
        Gid = $"{i.Gid}#{f.Index}", Name = i.Name + "\\" + f.Name.Replace('/', '\\'), Status = f.State, TotalLength = f.Length, CompletedLength = f.Done, DownloadSpeed = 0, UploadSpeed = 0, PayloadRateUnknown = true,
        Dir = Path.GetDirectoryName(f.Place) ?? i.Dir, Files = [f.Place], FileLengths = [f.Length], ErrorCode = "", ErrorMessage = f.Error ?? "", ModuleNote = "", Stopping = false, Unresolved = null, Blocked = null,
        FailureEpisode = null, Again = 0, Returning = false, Unpack = null, Uploaded = 0, Seeding = false, SelectedFileCount = 1, Chooses = null, TorrentFiles = null,
    };

    /// The download or the file that an id names; null with the reason.
    internal static DownloadItem Find(IEnumerable<DownloadItem> list, string id, out string why)
    {
        why = null;
        bool file = DownloadFileId.TryParse(id, out string gid, out int number);
        var item = list.FirstOrDefault(i => i.Gid == (file ? gid : id));
        if (item == null) { why = DownloadSets.Members(list, id).Length > 0 ? $"{id} stands for several downloads; name one of them by its id." : $"{id} is not in the list of downloads."; return null; }
        if (!file) return item;
        if (item.TorrentFiles is not { Length: > 0 } files) { why = $"{id} is no file of a torrent whose files are chosen; {gid} names the download."; return null; }
        if (files.FirstOrDefault(f => f.Index == number) is { } found) return Of(item, found);
        why = $"{gid} has no chosen file {number}. It has {string.Join(", ", files.Take(MostNamed).Select(f => $"{f.Index} ({f.Name})"))}" + (files.Length > MostNamed ? $" and {files.Length - MostNamed} more." : ".");
        return null;
    }

    internal static string PriorityOf(IEnumerable<DownloadItem> list, string id) =>
        DownloadFileId.TryParse(id, out string gid, out int number) ? list.FirstOrDefault(i => i.Gid == gid)?.TorrentFiles?.FirstOrDefault(f => f.Index == number)?.Priority : null;

    /// Of these ids, those that are there.
    internal static IEnumerable<DownloadItem> Named(IReadOnlyCollection<DownloadItem> list, IReadOnlySet<string> ids) =>
        list.Where(i => ids.Contains(i.Gid)).Concat(ids.Where(IsFile).Select(id => Find(list, id, out _)).OfType<DownloadItem>());

    /// What Clear finished takes off the list: ended downloads, and complete files of torrents that go on.
    internal static IEnumerable<DownloadItem> Finished(IEnumerable<DownloadItem> list) =>
        list.SelectMany(i => DownloadsClient.HasEnded(i) ? new[] { i } : (i.TorrentFiles ?? []).Where(f => f.State == "complete").Select(f => Of(i, f)));

    /// Of a torrent with chosen files, each with its id.
    internal static JsonArray Listed(DownloadItem i) => i.TorrentFiles is not { Length: > 0 } files ? null : new([.. files.Select(f => (JsonNode)new JsonObject
    {
        ["id"] = $"{i.Gid}#{f.Index}", ["name"] = f.Name, ["folder"] = Path.GetDirectoryName(f.Place), ["size"] = f.Length, ["done"] = f.Done, ["state"] = f.State, ["priority"] = f.Priority,
    })]);
}

/// TORR-10: the files that TorBox fetches of one torrent stand in one row, `torbox:<number>`, as on the page. Each is a download with its own id.
internal static class DownloadSets
{
    const string Key = "torbox:";

    internal static bool IsSet(string id) => id?.StartsWith(Key, StringComparison.Ordinal) == true;
    internal static DownloadItem[] Members(IEnumerable<DownloadItem> list, string id) => IsSet(id) ? [.. list.Where(i => i.Set is { } set && Key + set.Id == id)] : [];
    internal static IEnumerable<string> Expand(IReadOnlyCollection<DownloadItem> list, IEnumerable<string> ids) =>
        ids.SelectMany(id => Members(list, id) is { Length: > 0 } members ? members.Select(m => m.Gid) : [id]);

    /// The page's rows. Members is null for a download; one that is left of its set stands by itself and says which torrent it is of.
    internal static IEnumerable<(DownloadItem Item, DownloadItem[] Members, string Note)> Rows(IEnumerable<DownloadItem> items, Func<DownloadItem, string> note = null)
    {
        note ??= i => i.Unpack;
        foreach (var node in DownloadTree.Rows(items, [], note: note))
        {
            if (node.Kind == DownloadRowKind.Set) { yield return (node.Item, node.Members, node.Note); continue; }
            var item = node.Members is [{ Set: not null }] ? node.Item : node.Whole ?? node.Item;
            // The page counts a torrent with several files by its chosen ones; here each file tells its own.
            yield return (node.Kind == DownloadRowKind.Torrent ? items.First(i => i.Gid == item.Gid) : item, null, note(item));
        }
    }

    /// One item for each row, for whatever counts or names downloads.
    internal static DownloadItem[] Lines(IEnumerable<DownloadItem> items) => [.. Rows(items.ToArray()).Select(r => r.Item)];

    internal static string CandidateNote(DownloadItem item, string note)
    {
        if (item.AutoTorrentHeld) return item.AutoTorrentSelection;
        if (item.ProgramCandidates > 0 && item.Chooses != null && item.Status == "paused")
            return string.IsNullOrEmpty(note) ? DownloadsClient.ProgramChoiceHelp : note + " · " + DownloadsClient.ProgramChoiceHelp;
        return string.IsNullOrEmpty(note) ? null : note;
    }

    internal static JsonArray Listed(DownloadItem[] members) => new([.. members.Select(m => (JsonNode)new JsonObject
    {
        ["id"] = m.Gid, ["name"] = string.IsNullOrEmpty(m.SetPath) ? m.Name : m.SetPath, ["folder"] = m.Dir, ["size"] = m.TotalLength, ["done"] = m.CompletedLength, ["state"] = m.Status, ["priority"] = null,
        ["phase"] = m.DisplayPhase, ["tries_again_in"] = m.TriesAgainIn,
        ["note"] = CandidateNote(m, m.Unpack ?? m.ModuleNote),
    })]);
}

internal sealed partial class DownloadProgramsCommand
{
    static string NoteOf(DownloadItem i, DownloadsState state) => !string.IsNullOrEmpty(i.Unpack) ? i.Unpack : state?.Notes.GetValueOrDefault(i.Gid);

    internal static JsonArray RowsOf(List<DownloadItem> items, DownloadsState state) =>
        new([.. DownloadSets.Rows(items, i => NoteOf(i, state)).Select(r => r.Members == null ? Row(r.Item, r.Note) : Row(r.Item, r.Note).Also("torrent_files", DownloadSets.Listed(r.Members)))]);

    /// How many rows less than downloads there are of this kind, as each set is one row.
    static int Merged(List<DownloadItem> items, params string[] states) =>
        DownloadSets.Rows(items).Where(r => r.Members != null).Sum(r => r.Members.Count(m => states.Contains(m.Status)) - (states.Contains(r.Item.Status) ? 1 : 0));

    /// One download is named, not a row that stands for several.
    static bool NamesOne(Request ask) => ask.Downloads is [var id] && !DownloadSets.IsSet(id);

    /// The priority of files inside their torrent: those named by their ids, or chosen in the same request, or all open ones of a torrent.
    async Task RankFilesAsync(Request ask, DownloadItem[] items, Action<string, string> fail)
    {
        const string Finished = "It is finished";
        var ids = new List<string>();
        foreach (var i in items)
        {
            string[] open = DownloadFileItems.IsFile(i.Gid) ? i.Status == "complete" ? [] : [i.Gid]
                : ask.Files.Length > 0 ? [.. ask.Files.Distinct().Select(n => $"{i.Gid}#{n}")]
                : [.. (i.TorrentFiles ?? []).Where(f => f.State != "complete").Select(f => $"{i.Gid}#{f.Index}")];
            ids.AddRange(open);
            if (open.Length == 0 && !ask.All) fail(i.Gid, DownloadFileItems.IsFile(i.Gid) || i.TorrentFiles is { Length: > 0 } ? Finished : NoPriority);
        }
        if (ids.Count == 0) return;
        foreach (var (id, error) in (await client.ChangeFilesAsync([.. ids], "priority", priority: ask.Priority)).Errors) fail(id, error);
    }

    /// Pause, resume and cancel of files by their ids, each torrent told once. `ids` gets the new ones of files whose torrent had ended.
    async Task OnFilesAsync(Request ask, DownloadItem[] files, HashSet<string> ids, Action<string, string> fail, JsonArray deleted, JsonArray kept)
    {
        if (ask.Kind == "cancel")
        {
            // Contract 6, as for a whole download: what another submission or the owner uses too keeps its files.
            HashSet<string> shared = ask.Delete ? [.. await client.ProgramSharedAsync()] : [];
            var own = files.ToLookup(f => ask.Delete && !shared.Contains(DownloadFileItems.GidOf(f.Gid)));
            foreach (var f in own[false].Where(f => ask.Delete && System.IO.File.Exists(f.FirstFile))) kept.Add(new JsonObject { ["path"] = f.FirstFile, ["reason"] = UsedToo });
            await ChangeAsync([.. own[false]], "remove", false);
            var there = own[true].Where(f => System.IO.File.Exists(f.FirstFile)).ToArray();
            await ChangeAsync([.. own[true]], "remove", true);
            foreach (var f in there)
                if (System.IO.File.Exists(f.FirstFile)) kept.Add(new JsonObject { ["path"] = f.FirstFile, ["reason"] = "it could not be deleted" }); else deleted.Add(f.FirstFile);
            return;
        }
        bool pause = ask.Kind == "pause";
        foreach (var f in files.Where(f => !Fits(f))) fail(f.Gid, pause ? "Only a file that is running or waiting can be paused." : "Only a paused or failed file can be resumed.");
        await ChangeAsync([.. files.Where(Fits)], ask.Kind, false);

        bool Fits(DownloadItem f) => pause ? CanPause(f) : CanResume(f);

        async Task ChangeAsync(DownloadItem[] these, string action, bool delete)
        {
            if (these.Length == 0) return;
            try
            {
                var (_, errors, moved) = await client.ChangeFilesAsync([.. these.Select(f => f.Gid)], action, delete);
                foreach (var (id, error) in errors) fail(id, error);
                foreach (var f in these)
                    if (DownloadFileItems.Now(f.Gid, moved) is var now && now != f.Gid) { ids.Remove(f.Gid); ids.Add(now); }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { foreach (var f in these) fail(f.Gid, ex.Message); }
        }
    }
}

internal static partial class McpTools
{
    internal static object[] DownloadRows(IEnumerable<DownloadItem> items) => [.. DownloadSets.Rows(items).Select(r => (object)new
    {
        id = r.Item.Gid,
        name = r.Item.Name,
        status = r.Item.Status,
        phase = r.Item.DisplayPhase,
        tries_again_in = r.Item.TriesAgainIn,
        size = r.Item.TotalLength,
        done = r.Item.CompletedLength,
        down_speed = r.Item.DownloadSpeed,
        up_speed = r.Item.UploadSpeed,
        folder = r.Item.Dir,
        files = r.Members == null ? DownloadFileItems.Listed(r.Item) : DownloadSets.Listed(r.Members),
        with_account = r.Item.WithAccount,
        note = DownloadSets.CandidateNote(r.Item, r.Item.HasDeadline ? r.Item.ModuleNote ?? r.Note : r.Note ?? r.Item.ModuleNote)
    })];

    static async Task<(DownloadItem Item, DownloadItem[] Members)> DownloadSetAsync(string id, CancellationToken cancel)
    {
        var list = await McpDownloadsClient.ListAllPagedAsync(cancel) ?? throw new InvalidOperationException(McpDownloadsClient.LastError ?? "The Pathweft downloads service is not running.");
        var members = DownloadSets.Members(list.Items, id);
        return members.Length == 0 ? throw new InvalidOperationException($"Download {id} was not found.") : (DownloadSets.Rows(members).First().Item with { Gid = id }, members);
    }

    /// All files of a torrent that TorBox fetches, as the buttons do for its row on the page.
    static async Task<object> DownloadSetChange(string action, string id, bool delete, CancellationToken cancel)
    {
        var (row, members) = await DownloadSetAsync(id, cancel);
        string verb = action switch { "pause" => "Pause", "resume" => "Resume", _ => "Remove" };
        string label = $"{verb} {row.Name} ({id})" + (delete ? " and delete its files" : "");
        return await DownloadReviewWrite(verb + " download — Pathweft", label + "?", [label, .. members.Select(m => $"{m.Name} ({m.Gid})")], async ct =>
        {
            if (RequireEnabledAtApply() is { } off) return off;
            var errors = new List<string>();
            var changed = new List<string>();
            List<string> deleted = [];
            if (action == "resume")
            {
                try
                {
                    var targets = members.Where(DownloadProgramsCommand.CanResume).Select(m => m.Gid).ToArray();
                    var result = await McpDownloadsClient.ResumeManyAsync(targets, ct);
                    var skipped = result.Left.ToHashSet(StringComparer.Ordinal);
                    var failed = result.Errors.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
                    changed.AddRange(targets.Where(gid => !skipped.Contains(gid) && !failed.Contains(gid)).Select(gid => result.Now.GetValueOrDefault(gid, gid)));
                    errors.AddRange(result.Errors.Select(e => $"{e.Id}: {e.Error}"));
                    if (result.Waiting > 0) errors.Add(DownloadsClient.StillWait(result));
                }
                catch (DownloadUncertainOutcomeException ex) { return new DownloadChangeWindow.Outcome("Unknown", ex.Message, new { id, changed, errors }); }
                catch (Exception ex) when (ex is InvalidOperationException or IOException) { errors.Add(ex.Message); }
            }
            foreach (var m in members.Where(m => action == "remove" || action == "pause" && DownloadProgramsCommand.CanPause(m)))
                try
                {
                    if (action == "remove")
                    {
                        var gone = await McpDownloadsClient.RemoveAndDeleteAsync(m.Gid, delete, ct);
                        deleted.AddRange(gone.Deleted);
                        errors.AddRange(gone.Failed.Select(f => $"{f.Path}: {f.Error}"));
                        errors.AddRange((gone.Kept ?? []).Select(k => $"{k.Path}: {k.Reason}"));
                        if (gone.Error != null) errors.Add($"{m.Gid}: {gone.Error}");
                        if (gone.Removed) changed.Add(m.Gid);
                    }
                    else if (await McpDownloadsClient.PauseAsync(m.Gid, ct) == null) throw new IOException(McpDownloadsClient.LastError ?? "The service did not answer.");
                    else changed.Add(m.Gid);
                }
                catch (DownloadUncertainOutcomeException ex) { return new DownloadChangeWindow.Outcome("Unknown", ex.Message, new { id, changed, errors }); }
                catch (Exception ex) when (ex is InvalidOperationException or IOException) { errors.Add($"{m.Gid}: {ex.Message}"); }
            object after = new { id, action, changed, deleted, errors };
            if (errors.Count > 0) return new DownloadChangeWindow.Outcome(changed.Count > 0 ? "Partly applied" : "Not applied", string.Join(" ", errors), after);
            return changed.Count == 0 ? new DownloadChangeWindow.Outcome("Not applied", $"None of its files can be {action}d now.", after) : new DownloadChangeWindow.Outcome("Accepted", label + " was accepted.", after);
        }, cancel);
    }

    /// One file of a torrent through the same window as a whole download.
    static async Task<object> DownloadFileChange(string action, string id, bool delete, CancellationToken cancel)
    {
        var item = await McpDownloadsClient.TellStatusAsync(DownloadFileItems.GidOf(id), cancel) ?? throw new InvalidOperationException(McpDownloadsClient.LastError ?? $"Download {id} was not found.");
        var file = DownloadFileItems.Find([item], id, out string why) ?? throw new InvalidOperationException(why);
        string verb = action switch { "pause" => "Pause", "resume" => "Resume", _ => "Remove" };
        string label = $"{verb} {file.Name} ({id})" + (delete ? " and delete it from the disk" : "");
        return await DownloadReviewWrite(verb + " download — Pathweft", label + "?", [label], async ct =>
        {
            if (RequireEnabledAtApply() is { } off) return off;
            try
            {
                bool was = delete && File.Exists(file.FirstFile);
                var (_, errors, moved) = await McpDownloadsClient.ChangeFilesAsync([id], action, delete, cancel: ct);
                string error = errors.GetValueOrDefault(id), nowId = DownloadFileItems.Now(id, moved);
                var list = await McpDownloadsClient.ListAllPagedAsync(ct);
                var now = list == null ? null : DownloadFileItems.Find(list.Items, nowId, out _);
                bool stays = was && File.Exists(file.FirstFile);
                bool done = action switch { "pause" => now?.Status == "paused", "resume" => now?.Status is "active" or "waiting" or "complete", _ => list is { Complete: true } && now == null };
                object after = action switch
                {
                    "pause" => new { paused = id, status = now?.Status },
                    "resume" => new { resumed = id, id = nowId, status = now?.Status, errors = Array.Empty<string>() },
                    _ => new
                    {
                        removed = done ? id : null, stopped = false, deleted = was && !stays ? new[] { file.FirstFile } : [], kept = Array.Empty<object>(),
                        failed = stays ? new object[] { new { path = file.FirstFile, error = error ?? "It could not be deleted." } } : [], uncertain = false,
                    },
                };
                if (error != null || stays) return new DownloadChangeWindow.Outcome(done && action == "remove" ? "Partly applied" : "Not applied", error ?? "It is off the list, but it could not be deleted.", after);
                return new DownloadChangeWindow.Outcome(done ? "Confirmed" : "Accepted", done ? label + "." : label + " was accepted; the new state was not read back yet.", after);
            }
            catch (DownloadUncertainOutcomeException ex) { return new DownloadChangeWindow.Outcome("Unknown", ex.Message, null); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { return new DownloadChangeWindow.Outcome("Not applied", ex.Message, null); }
        }, cancel);
    }

    /// TORR-02: of these links, the torrents that the list has already, and what an add of them would do.
    static async Task<string[]> JoinRowsAsync(ResolvedLink[] links, CancellationToken cancel)
    {
        // What goes to TorBox is no torrent of this list.
        var torrents = links.Where(l => l.Hash is { Length: > 0 } && l.TorBox == "no").ToArray();
        if (torrents.Length == 0 || await McpDownloadsClient.ListAllPagedAsync(cancel) is not { } list) return [];
        var rows = new List<string>();
        foreach (var l in torrents)
        {
            if (list.Items.FirstOrDefault(i => i.Status is "active" or "waiting" or "paused" && l.Hash.Equals(i.InfoHash, StringComparison.OrdinalIgnoreCase)) is not { } row) continue;
            if (l.Files is not { Length: > 0 } files || row.TorrentFiles is not { } chosen) { rows.Add($"In the list already: {l.ShownName} joins that download"); continue; }
            int there = files.Count(f => chosen.Any(c => c.Index == f.Index));
            rows.Add($"In the list already: {l.ShownName}, {JoinText(files.Length - there, there)}");
        }
        return [.. rows];
    }

    internal static string JoinText(int added, int there) => added == 0 ? "nothing new, " + Files(there) + " there"
        : Files(added) + " added" + (there == 0 ? "" : $", {there} there before");

    static string Files(int n) => n == 1 ? "1 file" : $"{n} files";

    static string JoinedText(DownloadAddResult added)
    {
        var joined = (added.Torrents ?? []).Where(t => t.Joined).ToArray();
        return string.Concat(joined.Select(t => " A torrent was in the list already: " + (t.Added is { } a && t.Present is { } p ? JoinText(a.Length, p.Length) : "its files are not known yet") + "."));
    }

    static object[] JoinedTold(DownloadAddResult added) =>
        [.. (added.Torrents ?? []).Where(t => t.Joined).Select(t => (object)new { id = t.Gid, files_added = t.Added?.Length, files_there = t.Present?.Length })];
}
