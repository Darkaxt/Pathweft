using System.Globalization;
using System.IO;
using System.Text.Json;

namespace FileExplorer;

/// One chosen file of a torrent (TORR-04). Name: its path inside the torrent, with "/". State: waiting, active, paused, complete or error. A second copy
/// that failed leaves the state as it is and says so in Error.
internal sealed record DownloadTorrentFile(int Index, string Name, string Place, long Length, long Done, string State, string Error, string Priority)
{
    /// DL-29: what happened to the archive.
    internal string Unpack { get; init; }
}

/// A torrent TorBox has, of which each file is a download of its own (TORR-10).
internal sealed record DownloadSet(string Id, string Name, string Hash);

/// What an added torrent did: it is a new download or joined the one that has it. Added and Present are null while its files are not known.
internal sealed record DownloadJoin(string Gid, bool Joined, int[] Added, int[] Present)
{
    /// Of those that were in the list already; null when there is none.
    internal static string Said(DownloadJoin[] torrents, Func<string, string> name = null)
    {
        var lines = (torrents ?? []).Where(t => t.Joined).Select(t => (name?.Invoke(t.Gid) ?? "The torrent") + " is in the list already" + t.Added switch
        {
            null => ".",
            [] => ", with the files you chose.",
            [_] => "; 1 file was added to it.",
            { Length: int n } => $"; {n:N0} files were added to it.",
        }).ToArray();
        return lines.Length == 0 ? null : string.Join(" ", lines);
    }
}

/// `<gid>#<index>`: one file of a torrent, counted from 1.
internal static class DownloadFileId
{
    internal static string Of(string gid, int index) => gid + "#" + index.ToString(CultureInfo.InvariantCulture);

    internal static bool TryParse(string id, out string gid, out int index)
    {
        (gid, index) = (null, 0);
        int at = id?.IndexOf('#') ?? -1;
        if (at <= 0 || !int.TryParse(id.AsSpan(at + 1), NumberStyles.None, CultureInfo.InvariantCulture, out index) || index < 1) { index = 0; return false; }
        gid = id[..at];
        return true;
    }

    /// The files a magnet names (BEP 53, counted from 0 there), or null when it names none.
    internal static HashSet<int> NamedIn(string magnet)
    {
        if (magnet?.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) != true) return null;
        string list = magnet[8..].Split('&').FirstOrDefault(p => p.StartsWith("so=", StringComparison.OrdinalIgnoreCase));
        if (list == null) return null;
        var named = new HashSet<int>();
        foreach (string part in Uri.UnescapeDataString(list[3..]).Split(','))
        {
            string[] ends = part.Split('-');
            if (ends.Length <= 2 && int.TryParse(ends[0], NumberStyles.None, CultureInfo.InvariantCulture, out int from) && int.TryParse(ends[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int to))
                for (int n = from; n <= to && n - from < 100_000; n++) named.Add(n + 1);
        }
        return named.Count == 0 ? null : named;
    }

    /// The same magnet for just these files.
    internal static string Name(string magnet, IEnumerable<int> files) =>
        string.Join('&', magnet.Split('&').Where(p => !p.StartsWith("so=", StringComparison.OrdinalIgnoreCase))) + "&so=" + string.Join(',', files.Order().Select(n => (n - 1).ToString(CultureInfo.InvariantCulture)));
}

// docs/DOWNLOADS-TORRENTS.md: the chosen files of a torrent, each by itself.
internal sealed partial class DownloadsClient
{
    /// What the service keeps of a torrent's files beside the engine.
    sealed record KeptTorrent(HashSet<int> Cleared, Dictionary<int, string> Errors);
    sealed record KeptSet(DownloadSet Set, string Path);

    /// pathweft.fileChange: pause, resume, remove, clear or priority. Moved: the new ids of downloads that had ended and go on. Throws as CallLinksAsync does.
    internal async Task<(string[] Changed, Dictionary<string, string> Errors, Dictionary<string, string> Moved)> ChangeFilesAsync(string[] ids, string action, bool delete = false, string priority = null, CancellationToken cancel = default)
    {
        if (ids.Length == 0) return ([], [], []);
        static Dictionary<string, string> Words(JsonElement o) => o.EnumerateObject().ToDictionary(e => e.Name, e => e.Value.GetString() ?? "", StringComparer.Ordinal);
        var r = await CallLinksAsync("pathweft.fileChange", new { ids, action, delete, priority }, true, cancel);
        return ([.. r.GetProperty("changed").EnumerateArray().Select(i => i.GetString())],
            Words(r.GetProperty("errors")), r.TryGetProperty("moved", out var moved) ? Words(moved) : []);
    }

    /// A whole torrent with its files, as one request (#1003). The service deletes what is proven to be the download's own and names the rest.
    async Task<DownloadDeleteResult> RemoveTorrentAsync(DownloadItem item, CancellationToken cancel)
    {
        JsonElement r;
        try { r = await CallLinksAsync("pathweft.fileChange", new { ids = new[] { item.Gid }, action = "remove", delete = true, priority = (string)null }, true, cancel); }
        catch (DownloadUncertainOutcomeException ex) { return new(false, [], [], ex.Message, Uncertain: true); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { return new(false, [], [], ex.Message); }
        if (r.GetProperty("errors").EnumerateObject().Select(e => e.Value.GetString()).FirstOrDefault() is { } error) return new(false, [], [], error);
        string[] deleted = r.TryGetProperty("deleted", out var gone) ? [.. gone.EnumerateArray().Select(p => p.GetString())] : [];
        (string Path, string Reason)[] kept = r.TryGetProperty("kept", out var stay) ? [.. stay.EnumerateArray().Select(k => (Str(k, "path"), Str(k, "reason")))] : [];
        return new(true, deleted, [], kept.Length == 0 ? null : KeptText(kept), kept, Stopped: item.Status is "active" or "waiting" or "paused")
        {
            Files = r.TryGetProperty("files", out var files) ? [.. files.EnumerateArray().Select(f => ((int)ParseLong(f, "number"), f.GetProperty("deleted").GetBoolean()))] : [],
        };
    }

    static bool HasFiles(JsonElement el, out JsonElement files, out JsonElement selected)
    {
        selected = default;
        return el.TryGetProperty("pathweftFiles", out files) && files.ValueKind == JsonValueKind.Object
            && files.TryGetProperty("selected", out selected) && selected.ValueKind == JsonValueKind.Array;
    }

    /// The chosen files in a row of the engine; null while they are not known or not chosen. The states are those the service gives (torrent_files.rs).
    static DownloadTorrentFile[] ReadTorrentFiles(JsonElement el, string torrent, string dir)
    {
        if (Str(el, "pathweftChoose") == "true" || !el.TryGetProperty("bittorrent", out var bt) || bt.ValueKind != JsonValueKind.Object
            || !bt.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object || !HasFiles(el, out _, out var selected)) return null;
        string status = Str(el, "status") ?? "", failed = Str(el, "errorMessage") ?? "";
        var files = new List<DownloadTorrentFile>(selected.GetArrayLength());
        foreach (var f in selected.EnumerateArray())
        {
            int index = (int)ParseLong(f, "index");
            if (index < 1) continue;
            string place = (Str(f, "path") ?? "").Replace('/', '\\'), error = Str(f, "error") ?? "";
            long length = ParseLong(f, "length"), done = ParseLong(f, "completedLength");
            bool paused = f.TryGetProperty("paused", out var p) && p.ValueKind == JsonValueKind.True;
            // Its bytes can all be there and not at its place.
            bool delivered = !f.TryGetProperty("delivered", out var d) || d.ValueKind != JsonValueKind.False;
            if (!delivered) done = Math.Min(done, Math.Max(0, length - 1)); // so no sum of them looks finished
            string state = done >= length && delivered ? "complete" : error.Length > 0 || status is "error" or "removed" ? "error" : paused || status == "paused" ? "paused" : status == "active" ? "active" : "waiting";
            if (state == "error" && error.Length == 0) error = failed;
            string name = Str(f, "name") is { Length: > 0 } told ? told.Replace('\\', '/') : InsideTorrent(place, dir, torrent);
            files.Add(new(index, name.Length > 0 ? name : $"File {index}", place, length, done, state, error, Str(f, "priority") ?? "normal"));
        }
        return [.. files];
    }

    static int CountTorrentFiles(JsonElement el) => el.TryGetProperty("pathweftFiles", out var files) && files.ValueKind == JsonValueKind.Object ? (int)ParseLong(files, "count") : 0;

    /// From the place on disk, for a service that does not tell the name.
    static string InsideTorrent(string place, string dir, string torrent)
    {
        string root = WithSeparator((dir ?? "").Replace('/', '\\'));
        string inside = root.Length > 1 && place.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? place[root.Length..] : Path.GetFileName(place);
        string own = torrent + "\\";
        if (own.Length > 1 && inside.StartsWith(own, StringComparison.OrdinalIgnoreCase)) inside = inside[own.Length..];
        return inside.Replace('\\', '/');
    }

    static Dictionary<string, KeptTorrent> ReadKeptTorrents(JsonElement jobs)
    {
        var all = new Dictionary<string, KeptTorrent>(StringComparer.Ordinal);
        if (!jobs.TryGetProperty("torrents", out var torrents) || torrents.ValueKind != JsonValueKind.Object) return all;
        foreach (var t in torrents.EnumerateObject())
        {
            var errors = new Dictionary<int, string>();
            if (t.Value.TryGetProperty("errors", out var said) && said.ValueKind == JsonValueKind.Object)
                foreach (var e in said.EnumerateObject())
                    if (int.TryParse(e.Name, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) errors[n] = e.Value.GetString() ?? "";
            all[t.Name] = new(t.Value.TryGetProperty("cleared", out var cleared) && cleared.ValueKind == JsonValueKind.Array ? [.. cleared.EnumerateArray().Select(n => n.GetInt32())] : [], errors);
        }
        return all;
    }

    /// By the job or download that fetches the file.
    static Dictionary<string, KeptSet> ReadSets(JsonElement jobs)
    {
        var all = new Dictionary<string, KeptSet>(StringComparer.Ordinal);
        if (!jobs.TryGetProperty("torboxSets", out var sets) || sets.ValueKind != JsonValueKind.Object) return all;
        foreach (var s in sets.EnumerateObject())
        {
            var set = new DownloadSet(s.Name, Str(s.Value, "name") ?? "", Str(s.Value, "hash") ?? "");
            if (s.Value.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Object)
                foreach (var f in files.EnumerateObject()) all[f.Name] = new(set, (f.Value.GetString() ?? "").Replace('\\', '/'));
        }
        return all;
    }

    /// The row with what the service keeps of it: files taken off the list, copies that failed, notes about archives, and the TorBox torrent it is of.
    static DownloadItem WithKept(DownloadItem item, JobsRead known)
    {
        if (known.Sets.TryGetValue(item.Gid, out var of)) item = item with { Set = of.Set, SetPath = of.Path };
        if (item.TorrentFiles is not { Length: > 0 } files) return item;
        var kept = known.Torrents.GetValueOrDefault(item.Gid);
        files = [.. files.Where(f => kept?.Cleared.Contains(f.Index) != true).Select(f =>
        {
            if (kept != null && f.Error.Length == 0 && kept.Errors.TryGetValue(f.Index, out string error)) f = f with { Error = error };
            return known.Unpack.TryGetValue(DownloadFileId.Of(item.Gid, f.Index), out string note) ? f with { Unpack = note } : f;
        })];
        // For whoever reads the torrent as one: what went wrong before what went well.
        string[] notes = [.. files.Select(f => f.Unpack).Where(n => !string.IsNullOrEmpty(n))];
        return item with { TorrentFiles = files, Unpack = item.Unpack ?? notes.FirstOrDefault(n => n != "Unpacked") ?? notes.FirstOrDefault() };
    }

    /// tellStatus names the files of a torrent only when they are asked for.
    async Task<DownloadItem> WithTorrentFilesAsync(DownloadItem item, CancellationToken cancel)
    {
        if (item is not { IsTorrent: true, TorrentFiles: null, Chooses: null } || IsJob(item.Gid)) return item;
        string before = LastError;
        var (answer, _) = await TryReadOnceAsync("aria2.tellStatus", [item.Gid, new[] { "gid", "status", "dir", "errorMessage", "bittorrent", "pathweftFiles", "pathweftChoose" }], cancel);
        LastError = before;
        return answer is { ValueKind: JsonValueKind.Object } el ? item with { TorrentFiles = ReadTorrentFiles(el, item.Name, item.Dir), TorrentFileCount = CountTorrentFiles(el) } : item;
    }

    /// TORR-09: finished files of torrents that go on, which are no ended rows. `only`: just these ids.
    async Task<int> ClearFinishedFilesAsync(IEnumerable<DownloadItem> list, ICollection<string> only, List<string> errors, CancellationToken cancel)
    {
        string[] ids = [.. list.Where(i => i.TorrentFileCount > 1 && !HasEnded(i)).SelectMany(i => (i.TorrentFiles ?? []).Where(f => f.State == "complete").Select(f => DownloadFileId.Of(i.Gid, f.Index)))
            .Where(id => only?.Contains(id) != false)];
        if (ids.Length == 0) return 0;
        try
        {
            var (changed, refused, _) = await ChangeFilesAsync(ids, "clear", cancel: cancel);
            errors.AddRange(refused.Values.Distinct());
            return changed.Length;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add(ex.Message); return 0; }
    }

    /// What the list has of these torrents, by their hash: the numbers of the chosen files, or their paths when TorBox fetches them.
    internal async Task<Dictionary<string, HashSet<string>>> TorrentsInListAsync(IEnumerable<string> hashes, CancellationToken cancel = default)
    {
        var wanted = hashes.Where(h => !string.IsNullOrEmpty(h)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var there = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0 || await ListAllPagedAsync(cancel, allowRestart: false) is not { } list) return there;
        foreach (var i in list.Items)
        {
            string hash = i.Set?.Hash ?? i.InfoHash;
            if (string.IsNullOrEmpty(hash) || !wanted.Contains(hash) || i.Status == "removed" || i.Set == null && i.TorrentFiles == null) continue;
            if (!there.TryGetValue(hash, out var files)) there[hash] = files = new(StringComparer.OrdinalIgnoreCase);
            if (i.Set != null) files.Add(i.SetPath);
            else files.UnionWith(i.TorrentFiles.Select(f => DownloadFileId.Of("", f.Index)));
        }
        return there;
    }
}
