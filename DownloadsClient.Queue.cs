using System.Globalization;
using System.IO;
using System.Text.Json;

namespace FileExplorer;

// What the Downloads page and other programs do to the queue and to a download's options (DL-25, DL-26, DL-48, PROG-19): one way for both.
internal sealed partial class DownloadsClient
{
    /// Applied to a running download at once; any other needs it paused for a moment.
    static readonly HashSet<string> LiveDownloadOptions = new(StringComparer.Ordinal) { "max-download-limit", "max-upload-limit", "bt-max-peers" };

    internal Task<bool> ChangeOptionsAsync(string gid, Dictionary<string, string> changed, CancellationToken cancel = default) =>
        ChangeOptionWithRestartAsync(gid, changed, changed.Keys.Any(k => !LiveDownloadOptions.Contains(k)), cancel);

    /// The engine's queue in its order: what waits, and what is paused at its place.
    static List<DownloadItem> QueueOf(IEnumerable<DownloadItem> list) => [.. list.Where(i => i.Status is "waiting" or "paused" && !i.Returning && !IsJob(i.Gid))];

    /// Whether this move would put one of them before a waiting download that is not among `own`.
    internal static bool PassesOthers(IEnumerable<DownloadItem> list, ICollection<string> gids, ICollection<string> own, string where)
    {
        if (where is not ("top" or "up")) return false;
        var queue = QueueOf(list);
        bool Other(DownloadItem i) => i.Status == "waiting" && !own.Contains(i.Gid);
        return queue.Select((i, at) => (i, at)).Where(x => gids.Contains(x.i.Gid)).Any(x => where == "top" ? queue.Take(x.at).Any(Other) : x.at > 0 && Other(queue[x.at - 1]));
    }

    /// DL-25: moves waiting downloads to the "top" or "bottom", one place "up" or "down". Several keep their order among themselves, and one that
    /// is at the end already is not passed by the next.
    internal async Task MoveInQueueAsync(IEnumerable<DownloadItem> list, ICollection<string> gids, string where, CancellationToken cancel = default)
    {
        var queue = QueueOf(list);
        var moving = queue.Select((i, at) => (i.Gid, i.Status, At: at)).Where(x => x.Status == "waiting" && gids.Contains(x.Gid)).ToList();
        // To the front the last goes first, and down as well: each then lands before those that went.
        if (where is "top" or "down") moving.Reverse();
        int stuck = where == "up" ? 0 : queue.Count - 1;
        foreach (var (gid, _, at) in moving)
        {
            if (where is "up" or "down" && at == stuck) { stuck += where == "up" ? 1 : -1; continue; }
            var (pos, how) = where switch { "top" => (0, "POS_SET"), "bottom" => (0, "POS_END"), "up" => (-1, "POS_CUR"), _ => (1, "POS_CUR") };
            await ChangePositionAsync(gid, pos, how, cancel);
        }
    }

    /// DL-25: takes what has ended off the list; the files stay. A list that is only half read clears nothing.
    internal async Task<(int Cleared, List<string> Errors)> ClearFinishedAsync(CancellationToken cancel = default)
    {
        var list = await ListAllPagedAsync(cancel);
        if (list is not { Complete: true })
        {
            string why = list?.Error ?? LastError;
            throw new IOException(string.IsNullOrEmpty(why) ? "Could not read the downloads list; nothing was cleared." : $"Could not read the downloads list ({why}); nothing was cleared.");
        }
        int cleared = 0;
        var errors = new List<string>();
        foreach (var item in list.Items.Where(i => i.Status is "complete" or "removed" or "error" && !i.Returning && !IsJob(i.Gid)))
        {
            try
            {
                if (await RemoveResultAsync(item.Gid, cancel) == null) errors.Add(LastError ?? "The downloads service did not answer.");
                else cleared++;
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("No such", StringComparison.OrdinalIgnoreCase)) { } // gone already
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add($"{item.Name}: {ex.Message}"); }
        }
        return (cleared, errors);
    }

    /// DL-26: what Copy link and Add again use, for the owner alone: a torrent's magnet with its trackers, else the address it is loaded from.
    internal static string LinkOf(DownloadStatusDetail detail)
    {
        if (detail is not { IsTorrent: true, InfoHash.Length: > 0 }) return detail?.FirstUri is { Length: > 0 } address ? address : null;
        return MagnetOf(detail) + string.Concat((detail.AnnounceUrls ?? []).Select(t => "&tr=" + Uri.EscapeDataString(t)));
    }

    static string MagnetOf(DownloadStatusDetail detail) =>
        "magnet:?xt=urn:btih:" + detail.InfoHash + (string.IsNullOrEmpty(detail.Name) ? "" : "&dn=" + Uri.EscapeDataString(detail.Name));

    /// Contract 8 of docs/DOWNLOADS-PARITY.md, for a program: the page a download came from, without what opens it, or a magnet of hash and name.
    internal static (string Link, string Why) LinkToGive(DownloadStatusDetail detail, DownloadSource from)
    {
        if (detail is { IsTorrent: true, InfoHash.Length: > 0 }) return (MagnetOf(detail), null);
        if (from is not { Link.Length: > 0 }) return (null, "Pathweft does not know the page it came from.");
        // A query may hold a signature or a sign-in; which one is not known, so none is given.
        return !Uri.TryCreate(from.Link, UriKind.Absolute, out var u) || u.Query.Length > 1 ? (null, "Its address may hold what opens the file; `find` with `again` looks it up once more.")
            : (u.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped), null);
    }

    /// How many may run at once by number; null when the engine does not say.
    internal async Task<int?> PlacesByNumberAsync() =>
        await GetGlobalOptionAsync() is { ValueKind: JsonValueKind.Object } o
            && o.TryGetProperty("max-concurrent-downloads", out var n) && int.TryParse(n.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int places)
            ? places == 0 ? int.MaxValue : places : null;

    /// DL-25, DL-48: starts these at once. By number, if all places are taken, the last started download is paused and resumed at once, so it waits
    /// at position 1; by speed the service gives one more start without pausing another. What went wrong comes back, by its id.
    internal async Task<List<(string Gid, string Error)>> StartNowAsync(IEnumerable<DownloadItem> targets, IEnumerable<DownloadItem> list)
    {
        var active = list.Where(i => i.Status == "active" && !IsJob(i.Gid)).ToList();
        var errors = new List<(string, string)>();
        int? places = null;
        // One that cannot be started does not keep the others from it.
        foreach (var one in targets)
        {
            try
            {
                // The service knows which of the two is in force; it may change between two of them.
                if (await ForceStartAsync(one.Gid)) continue;
                places ??= await PlacesByNumberAsync();
                if (places is not int most)
                {
                    errors.Add((one.Gid, LastError ?? "Could not read how many downloads may run at once; nothing was changed."));
                    break;
                }
                await StartByNumberAsync(one, active, most, errors);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add((one.Gid, ex.Message)); }
        }
        DownloadProgressWatcher.NotifyChanged();
        return errors;
    }

    async Task StartByNumberAsync(DownloadItem one, List<DownloadItem> active, int places, List<(string Gid, string Error)> errors)
    {
        // As it is now: the service may have let go of it already.
        if (one.Status == "paused" && (await TellStatusAsync(one.Gid))?.Status == "paused" && await UnpauseAsync(one.Gid) == null)
            throw new InvalidOperationException(LastError ?? "The downloads service did not answer.");
        string refused = null;
        try { if (await ChangePositionAsync(one.Gid, 0, "POS_SET") == null) refused = LastError ?? "The downloads service did not answer."; }
        catch (InvalidOperationException ex) { refused = ex.Message; }
        // One that was still stopping runs on at once and has no place in the queue (#479).
        if (refused != null && (await TellStatusAsync(one.Gid))?.Status == "active") return;
        // By speed since then: it has its start, and no other is paused for it (#478).
        if (await ForceStartAsync(one.Gid)) return;
        if (refused != null) throw new InvalidOperationException(refused);
        if (active.Count < places || active.Count == 0) return;
        var last = active[^1];
        active.RemoveAt(active.Count - 1);
        bool pauseSent = true; // also when the answer is lost
        try
        {
            pauseSent = await PauseAsync(last.Gid) != null;
            // Only a paused one can go back to the queue; it then waits behind the one started here.
            if (pauseSent) await WaitPausedAsync(last.Gid);
        }
        finally
        {
            if (pauseSent) await GoesOnAfterOwnPauseAsync(last, await ResumeAfterOwnPauseAsync(last.Gid), errors);
            // The rule may have changed during the pause: then the chosen one needs a start of its own too.
            try { await ForceStartAsync(one.Gid); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add((one.Gid, ex.Message)); }
        }
    }

    // By speed nothing that ran may stay behind: when the rule changed meanwhile it gets its start back (#478).
    async Task GoesOnAfterOwnPauseAsync(DownloadItem one, bool resumed, List<(string Gid, string Error)> errors)
    {
        if (!resumed)
        {
            // Not known to be resumed: it may wait all the same when only the answer was lost.
            DownloadItem now = null;
            try { now = await EngineStatusAsync(one.Gid); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
            if (now is { Status: "active", Stopping: false } or { Status: "complete" or "error" or "removed" }) return;
            if (now?.Status != "waiting")
            {
                errors.Add((one.Gid, "It was paused to make room and may still be paused; press Resume."));
                return;
            }
        }
        bool started = false;
        try { started = await ForceStartAsync(one.Gid); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add((one.Gid, ex.Message)); }
        if (!started) await TryMoveAsync(one.Gid, 1);
    }
}
