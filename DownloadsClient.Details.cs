using System.Globalization;
using System.IO;
using System.Text.Json;

namespace FileExplorer;

// DL-23, DL-24, DL-25, DL-26: per-download detail records and RPC calls (aria2-rust).
internal sealed record DownloadStatusDetail(
    string Gid, string Name, string Status, string Dir,
    long TotalLength, long CompletedLength, long UploadLength,
    long DownloadSpeed, long UploadSpeed, int Connections,
    string ErrorCode, string ErrorMessage, bool IsTorrent,
    string Bitfield, long PieceLength, int NumPieces, int CompletedPieces,
    string InfoHash, int NumSeeders, bool Seeder, string Comment, string FirstUri,
    string[] AnnounceUrls = null, bool Private = false, string[] WebSeeds = null);

internal sealed record DownloadFileEntry(
    int Index, string Path, long Length, long CompletedLength, bool Selected, string FirstUri)
{
    internal double Progress => Length > 0 ? Math.Clamp(CompletedLength * 100.0 / Length, 0, 100) : 0;
}

internal sealed record DownloadPeerDetail(
    string PeerId, string Ip, int Port, string Client, double? ProgressPercent,
    long DownloadSpeed, long UploadSpeed, string Flags, bool Seeder);

internal sealed record DownloadTrackerDetail(
    string Uri, string Status, string LastAnswer, int? Seeders, int? Leechers, int Tier);

internal sealed record DownloadServerDetail(int FileIndex, string Uri, string CurrentUri, long DownloadSpeed);

internal sealed partial class DownloadsClient
{
    internal async Task<DownloadStatusDetail> GetStatusDetailAsync(string gid, CancellationToken cancel = default)
    {
        if (IsJob(gid))
        {
            var job = (await ReadJobsAsync([], [], cancel)).Jobs.FirstOrDefault(j => j.Gid == gid);
            if (job == null) return null;
            return new DownloadStatusDetail(job.Gid, job.Name, job.Status, job.Dir, job.TotalLength, job.CompletedLength, 0,
                job.DownloadSpeed, job.UploadSpeed, 0, job.ErrorCode, job.ErrorMessage, false, "", 0, 0, 0, "", 0, false, "", "");
        }
        var r = await CallReadAsync("aria2.tellStatus", [gid], cancel);
        if (r is not { ValueKind: JsonValueKind.Object } el) return null;
        var (item, unread) = await GoesOnAsync(ParseItem(el, ReadModules()), cancel);
        if (unread != null) { LastError = unread; return null; }
        string bitfield = Str(el, "bitfield") ?? "";
        long pieceLength = ParseLong(el, "pieceLength");
        int numPieces = (int)ParseLong(el, "numPieces");
        int completedPieces = (int)ParseLong(el, "completedPieces", -1);
        if (completedPieces < 0 && bitfield.Length > 0) completedPieces = CountBitfieldBits(bitfield, numPieces);
        string infoHash = Str(el, "infoHash") ?? "";
        int numSeeders = (int)ParseLong(el, "numSeeders");
        bool seeder = string.Equals(Str(el, "seeder"), "true", StringComparison.OrdinalIgnoreCase);
        string comment = "";
        var trackers = new List<string>();
        if (el.TryGetProperty("bittorrent", out var bt) && bt.ValueKind == JsonValueKind.Object) comment = Str(bt, "comment") ?? "";
        // #863: the torrent's own, also before its files are listed. A service from before that tells them with its files.
        if (!el.TryGetProperty("pathweftTrackers", out var tiers) && bt.ValueKind == JsonValueKind.Object) bt.TryGetProperty("announceList", out tiers);
        if (tiers.ValueKind == JsonValueKind.Array)
            foreach (var tier in tiers.EnumerateArray())
                if (tier.ValueKind == JsonValueKind.Array)
                    foreach (var tr in tier.EnumerateArray())
                        if (tr.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(tr.GetString()))
                            trackers.Add(tr.GetString());
        string[] webSeeds = el.TryGetProperty("pathweftWebSeeds", out var ws) && ws.ValueKind == JsonValueKind.Array
            ? [.. ws.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.String).Select(s => s.GetString()).Where(s => !string.IsNullOrWhiteSpace(s))] : [];
        string firstUri = "";
        if (el.TryGetProperty("files", out var fl) && fl.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in fl.EnumerateArray())
            {
                if (f.TryGetProperty("uris", out var uris) && uris.ValueKind == JsonValueKind.Array && uris.GetArrayLength() > 0)
                {
                    firstUri = Str(uris[0], "uri") ?? "";
                    if (firstUri.Length > 0) break;
                }
            }
        }
        return new DownloadStatusDetail(
            item.Gid, item.Name, item.Status, item.Dir,
            ParseLong(el, "totalLength"), ParseLong(el, "completedLength"), ParseLong(el, "uploadLength"),
            item.DownloadSpeed, item.UploadSpeed, (int)ParseLong(el, "connections"),
            item.ErrorCode, item.ErrorMessage, item.IsTorrent,
            bitfield, pieceLength, numPieces, Math.Max(0, completedPieces),
            infoHash, numSeeders, seeder, comment, firstUri, trackers.ToArray(), Str(el, "pathweftPrivate") == "true", webSeeds);
    }

    internal async Task<DownloadFileEntry[]> GetFilesAsync(string gid, CancellationToken cancel = default)
    {
        if (IsJob(gid)) return [];
        var r = await CallReadAsync("aria2.getFiles", [gid], cancel);
        return r is { ValueKind: JsonValueKind.Array } arr ? ReadFiles(arr) : [];
    }

    // Read the hold and file flags from the same engine snapshot, not the queue's cached row.
    internal async Task<(bool Held, DownloadFileEntry[] Files)?> GetFilesChoiceAsync(string gid)
    {
        if (IsJob(gid)) return (false, []);
        var result = await CallReadAsync("aria2.tellStatus", [gid, new[] { "files", "pathweftChoose" }]);
        if (result is not { ValueKind: JsonValueKind.Object } status) return null;
        return (Str(status, "pathweftChoose") == "true",
            status.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array ? ReadFiles(files) : []);
    }

    static DownloadFileEntry[] ReadFiles(JsonElement arr)
    {
        var list = new List<DownloadFileEntry>();
        foreach (var f in arr.EnumerateArray())
        {
            int idx = (int)ParseLong(f, "index");
            string path = Str(f, "path") ?? "";
            long length = ParseLong(f, "length");
            long done = ParseLong(f, "completedLength");
            bool selected = !f.TryGetProperty("selected", out var sel)
                || (sel.ValueKind == JsonValueKind.True || (sel.ValueKind == JsonValueKind.String && !string.Equals(sel.GetString(), "false", StringComparison.OrdinalIgnoreCase)));
            string firstUri = "";
            if (f.TryGetProperty("uris", out var uris) && uris.ValueKind == JsonValueKind.Array && uris.GetArrayLength() > 0)
                firstUri = Str(uris[0], "uri") ?? "";
            list.Add(new DownloadFileEntry(idx, path, length, done, selected, firstUri));
        }
        return list.ToArray();
    }

    internal async Task<DownloadPeerDetail[]> GetPeerDetailsAsync(string gid, CancellationToken cancel = default)
    {
        if (IsJob(gid)) return [];
        var r = await CallReadAsync("aria2.getPeerDetails", [gid], cancel);
        if (r is not { ValueKind: JsonValueKind.Array } arr) return [];
        var list = new List<DownloadPeerDetail>();
        foreach (var p in arr.EnumerateArray())
        {
            string peerId = Str(p, "peerId") ?? "";
            string ip = Str(p, "ip") ?? "";
            int port = (int)ParseLong(p, "port");
            string client = Str(p, "client") ?? "";
            double? pct = p.TryGetProperty("progressPercent", out var pp) && pp.ValueKind == JsonValueKind.Number && pp.TryGetDouble(out double d) ? d : null;
            bool seeder = p.TryGetProperty("seeder", out var s) && s.ValueKind == JsonValueKind.True;
            long down = ParseLong(p, "downloadSpeed");
            long up = ParseLong(p, "uploadSpeed");
            string flags = "";
            if (p.TryGetProperty("flags", out var fl) && fl.ValueKind == JsonValueKind.Object)
            {
                var f = new List<string>(6);
                if (BoolProp(fl, "amInterested")) f.Add("D");
                if (BoolProp(fl, "peerChoking")) f.Add("d");
                if (BoolProp(fl, "peerInterested")) f.Add("U");
                if (BoolProp(fl, "amChoking")) f.Add("u");
                if (BoolProp(fl, "snubbed")) f.Add("S");
                if (BoolProp(fl, "incoming")) f.Add("I");
                flags = string.Concat(f);
            }
            list.Add(new DownloadPeerDetail(peerId, ip, port, client, pct, down, up, flags, seeder));
        }
        return list.ToArray();
    }

    internal async Task<DownloadTrackerDetail[]> GetTrackersAsync(string gid, CancellationToken cancel = default)
    {
        if (IsJob(gid)) return [];
        var r = await CallReadAsync("aria2.getTrackers", [gid], cancel);
        if (r is not { ValueKind: JsonValueKind.Array } arr) return [];
        var list = new List<DownloadTrackerDetail>();
        foreach (var t in arr.EnumerateArray())
        {
            string uri = Str(t, "uri") ?? "";
            string status = Str(t, "status") ?? "";
            string fail = Str(t, "lastFailureKind");
            long? since = t.TryGetProperty("secondsSinceLastSuccess", out var ss) && ss.ValueKind == JsonValueKind.Number && ss.TryGetInt64(out long sv) ? sv : null;
            string lastAnswer = !string.IsNullOrEmpty(fail) ? fail
                : since is >= 0 ? FormatAgo(since.Value)
                : "";
            int? seeders = t.TryGetProperty("seeders", out var sd) && sd.ValueKind == JsonValueKind.Number && sd.TryGetInt32(out int sdv) ? sdv : null;
            int? leechers = t.TryGetProperty("leechers", out var lc) && lc.ValueKind == JsonValueKind.Number && lc.TryGetInt32(out int lcv) ? lcv : null;
            int tier = (int)ParseLong(t, "tier");
            list.Add(new DownloadTrackerDetail(uri, status, lastAnswer, seeders, leechers, tier));
        }
        return list.ToArray();
    }

    internal async Task<DownloadServerDetail[]> GetServersAsync(string gid, CancellationToken cancel = default)
    {
        if (IsJob(gid)) return [];
        var r = await CallReadAsync("aria2.getServers", [gid], cancel);
        if (r is not { ValueKind: JsonValueKind.Array } arr) return [];
        var list = new List<DownloadServerDetail>();
        foreach (var entry in arr.EnumerateArray())
        {
            int idx = (int)ParseLong(entry, "index");
            if (!entry.TryGetProperty("servers", out var servers) || servers.ValueKind != JsonValueKind.Array) continue;
            foreach (var s in servers.EnumerateArray())
                list.Add(new DownloadServerDetail(idx, Str(s, "uri") ?? "", Str(s, "currentUri") ?? "", ParseLong(s, "downloadSpeed")));
        }
        return list.ToArray();
    }

    internal async Task<Dictionary<string, string>> GetOptionsAsync(string gid, CancellationToken cancel = default)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (IsJob(gid)) return map;
        var r = await CallReadAsync("aria2.getOption", [gid], cancel);
        if (r is not { ValueKind: JsonValueKind.Object } obj) return map;
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
                map[prop.Name] = prop.Value.GetString() ?? "";
            else if (prop.Value.ValueKind == JsonValueKind.Array)
                map[prop.Name] = string.Join("\n", prop.Value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()));
            else
                map[prop.Name] = prop.Value.ToString();
        }
        return map;
    }

    // DL-25: how is "POS_SET", "POS_CUR", or "POS_END".
    internal async Task<int?> ChangePositionAsync(string gid, int pos, string how, CancellationToken cancel = default)
    {
        if (IsJob(gid)) return null;
        var r = await CallWriteAsync("aria2.changePosition", [gid, pos, how], cancel);
        if (r is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out int v)) return v;
        if (r is { ValueKind: JsonValueKind.String } s && int.TryParse(s.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int sv)) return sv;
        return null;
    }

    /// Changes options of a download. With needsRestart a running one takes them with a new start, which the engine makes itself: it keeps its place
    /// among those that run and goes on from what it has (paused from here, the next download would take its place).
    internal async Task<bool> ChangeOptionWithRestartAsync(string gid, Dictionary<string, string> options, bool needsRestart, CancellationToken cancel = default)
    {
        if (IsJob(gid)) return false;
        var wire = BuildWireOptions(options);
        if (needsRestart) wire["pathweft-restart"] = "true";
        bool changed = await CallWriteAsync("aria2.changeOption", [gid, wire], cancel) != null;
        if (changed && needsRestart) DownloadProgressWatcher.NotifyChanged();
        return changed;
    }

    /// DL-24, PROG-19: which files of a download are fetched, by the engine's numbers. The service keeps the submissions that have the download in
    /// step with it. start: it only waited for the choice.
    internal async Task ChooseFilesAsync(string gid, IEnumerable<int> files, bool start, CancellationToken cancel = default, bool? expectedHeld = null)
    {
        await CallLinksAsync("pathweft.chooseFiles", new { id = gid, files = files.Distinct().Order().ToArray(), start, expectedHeld }, true, cancel);
        DownloadProgressWatcher.NotifyChanged();
    }

    /// Takes back a pause of ours. The engine refuses to resume what has not paused yet, so a pause that lands late is waited for:
    /// 10 seconds, or until the download ended. True when it goes on. One that waits for the choice of its files by now stays as it is (#778).
    internal async Task<bool> ResumeAfterOwnPauseAsync(string gid)
    {
        for (int i = 0; i < 40; i++)
        {
            try
            {
                var now = await EngineStatusAsync(gid, CancellationToken.None);
                if (now is { Status: "waiting" or "complete" or "error" or "removed" } || now != null && WaitsForChoice(now)) return false;
                // Until a torrent has stopped, its description can still come.
                if (now is { Status: "paused" } && !(now.Stopping && now.InfoHash is { Length: > 0 })) return !await UnpauseChosenAsync(gid, CancellationToken.None);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or DownloadUncertainOutcomeException) { }
            await Task.Delay(250);
        }
        return false;
    }

    internal async Task TryMoveAsync(string gid, int position)
    {
        try { await ChangePositionAsync(gid, position, "POS_SET", CancellationToken.None); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or DownloadUncertainOutcomeException) { }
    }

    /// Waits until the engine says paused and its connections are ended (resumed earlier, it would go on with the old options); false when the download ended instead or 10 seconds passed.
    internal async Task<bool> WaitPausedAsync(string gid, CancellationToken cancel = default)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var now = await EngineStatusAsync(gid, cancel);
            if (now is { Status: "paused", Stopping: false }) return true;
            if (now == null || now.Status is "complete" or "error" or "removed") return false;
            await Task.Delay(150, cancel);
        }
        return false;
    }

    // aria2-rpc accepts string arrays for multi-value options such as header.
    static Dictionary<string, object> BuildWireOptions(Dictionary<string, string> options)
    {
        var wire = new Dictionary<string, object>(options.Count, StringComparer.Ordinal);
        foreach (var (k, v) in options)
        {
            if (k == "header" && v != null)
            {
                var lines = v.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                wire[k] = lines.Length == 0 ? Array.Empty<string>() : lines;
            }
            else
            {
                wire[k] = v ?? "";
            }
        }
        return wire;
    }

    static bool BoolProp(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && string.Equals(v.GetString(), "true", StringComparison.OrdinalIgnoreCase)));

    static string FormatAgo(long seconds) =>
        seconds < 60 ? $"{seconds}s ago" : seconds < 3600 ? $"{seconds / 60}m ago" : $"{seconds / 3600}h ago";

    internal static int CountBitfieldBits(string hex, int maxPieces)
    {
        int count = 0, bitIndex = 0;
        foreach (char c in hex)
        {
            int nib = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'f' => c - 'a' + 10,
                >= 'A' and <= 'F' => c - 'A' + 10,
                _ => -1
            };
            if (nib < 0) continue;
            for (int b = 3; b >= 0; b--)
            {
                if (maxPieces > 0 && bitIndex >= maxPieces) return count;
                if ((nib & (1 << b)) != 0) count++;
                bitIndex++;
            }
        }
        return count;
    }
}
