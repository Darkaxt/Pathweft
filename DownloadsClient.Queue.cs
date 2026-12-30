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

    /// DL-25: moves waiting downloads to the "top" or "bottom", one place "up" or "down". The engine moves them as one: they keep their order,
    /// and one that is at the end already is not passed by the next. What did not move, or is not known to have, comes back.
    internal async Task<List<(string Gid, string Error)>> MoveInQueueAsync(IEnumerable<DownloadItem> list, ICollection<string> gids, string where, CancellationToken cancel = default)
    {
        string[] moving = [.. QueueOf(list).Where(i => i.Status == "waiting" && gids.Contains(i.Gid)).Select(i => i.Gid)];
        if (moving.Length == 0) return [];
        var (pos, how) = where switch { "top" => (0, "POS_SET"), "bottom" => (0, "POS_END"), "up" => (-1, "POS_CUR"), _ => (1, "POS_CUR") };
        List<(string, string)> All(string error) => [.. moving.Select(gid => (gid, error))];
        try
        {
            if (await CallWriteAsync("aria2.changePosition", [moving, pos, how], cancel) is not { ValueKind: JsonValueKind.Number } n) return All(LastError ?? "The downloads service did not answer.");
            if (n.TryGetInt32(out int count) && count >= moving.Length) return [];
            // One that has started meanwhile needs no place; another that is not there any more did not get one.
            if (await ListAllPagedAsync(cancel) is not { Complete: true } now) return All("It is not known whether it was moved; look at the queue.");
            return [.. moving.Where(gid => now.Items.FirstOrDefault(i => i.Gid == gid) is not { Status: "active" or "waiting" or "paused" }).Select(gid => (gid, "It no longer waits."))];
        }
        catch (DownloadUncertainOutcomeException ex)
        {
            // A step cannot be told from none; the ends of the queue can.
            if (where is "top" or "bottom" && !cancel.IsCancellationRequested && await ListAllPagedAsync(cancel) is { Complete: true } now)
            {
                string[] queue = [.. QueueOf(now.Items).Select(i => i.Gid)];
                if ((where == "top" ? queue.Take(moving.Length) : queue.TakeLast(moving.Length)).SequenceEqual(moving)) return [];
            }
            return All(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { return All(ex.Message); }
    }

    internal static bool HasEnded(DownloadItem i) => i.Status is "complete" or "removed" or "error" && !i.Returning && !IsJob(i.Gid);

    /// DL-25: takes what has ended off the list, or `only` these of it; the files stay. A list that is only half read clears nothing.
    internal async Task<(int Cleared, List<string> Errors)> ClearFinishedAsync(ICollection<string> only = null, CancellationToken cancel = default)
    {
        var list = await ListAllPagedAsync(cancel);
        if (list is not { Complete: true })
        {
            string why = list?.Error ?? LastError;
            throw new IOException(string.IsNullOrEmpty(why) ? "Could not read the downloads list; nothing was cleared." : $"Could not read the downloads list ({why}); nothing was cleared.");
        }
        int cleared = 0;
        var errors = new List<string>();
        foreach (var item in list.Items.Where(i => HasEnded(i) && only?.Contains(i.Gid) != false))
        {
            try
            {
                if (await RemoveResultAsync(item.Gid, cancel) == null) errors.Add(LastError ?? "The downloads service did not answer.");
                else cleared++;
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("No such", StringComparison.OrdinalIgnoreCase)) { } // gone already
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add($"{item.Name}: {ex.Message}"); }
        }
        cleared += await ClearFinishedFilesAsync(list.Items, only, errors, cancel);
        return (cleared, errors);
    }

    /// DL-26: what Copy link and Add again use, for the owner alone: a torrent's magnet with its trackers and web seeds, else the address it is loaded from.
    internal static string LinkOf(DownloadStatusDetail detail)
    {
        bool magnet = detail?.FirstUri?.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) == true;
        // #854: of a torrent that has not started only the hash is known. Its address is a tracker's, or the magnet it was added with, which
        // names the trackers but may not say that the torrent is private.
        if (detail is not { InfoHash.Length: > 0 } || (!detail.IsTorrent && magnet))
        {
            if (detail?.FirstUri is not { Length: > 0 } address) return null;
            if (!magnet) return address;
            string[] parts = address[8..].Split('&');
            if (detail.Private && !parts.Contains(PrivateMark)) address += "&" + PrivateMark;
            var named = parts.Where(p => p.StartsWith("ws=", StringComparison.OrdinalIgnoreCase)).Select(p => Uri.UnescapeDataString(p[3..].Replace('+', ' ')));
            return address + SeedsOf((detail.WebSeeds ?? []).Except(named));
        }
        return MagnetOf(detail) + string.Concat((detail.AnnounceUrls ?? []).Select(t => "&tr=" + Uri.EscapeDataString(t))) + SeedsOf(detail.WebSeeds ?? []);
    }

    /// #864: with them the torrent goes on without peers, also when its description is lost.
    static string SeedsOf(IEnumerable<string> seeds) => string.Concat(seeds.Select(s => "&ws=" + Uri.EscapeDataString(s)));

    /// #841: a private torrent's magnet says so, and the service then asks nobody but its own trackers for peers.
    static string MagnetOf(DownloadStatusDetail detail) =>
        "magnet:?xt=urn:btih:" + detail.InfoHash + (string.IsNullOrEmpty(detail.Name) ? "" : "&dn=" + Uri.EscapeDataString(detail.Name)) + (detail.Private ? "&" + PrivateMark : "");

    const string PrivateMark = "x.private=1";

    /// Contract 8 of docs/DOWNLOADS-PARITY.md, for a program: the page a download came from, without what opens it, or a magnet of hash and name.
    internal static (string Link, string Why) LinkToGive(DownloadStatusDetail detail, DownloadSource from)
    {
        if (detail is { InfoHash.Length: > 0 }) return (MagnetOf(detail), null);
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

    /// Plans which running downloads must wait when starting `targets` by number. More may run than the number allows, as after the change from
    /// by speed: then the first target displaces those too, or it would get no place (#786). At most `places` targets start.
    internal static List<(DownloadItem Target, List<DownloadItem> Displace, bool CanStart)> PlanStartByNumber(IEnumerable<DownloadItem> targets, IEnumerable<DownloadItem> list, int places)
    {
        var targetList = targets.ToList();
        var targetIds = targetList.Select(i => i.Gid).ToHashSet(StringComparer.Ordinal);
        var active = list.Where(i => i.Status == "active" && !IsJob(i.Gid)).ToList();
        var displaceable = active.Where(i => !targetIds.Contains(i.Gid)).ToList();
        // The last started make room first.
        displaceable.Reverse();
        var plan = new List<(DownloadItem, List<DownloadItem>, bool)>(targetList.Count);
        int displaced = 0;
        for (int i = 0; i < targetList.Count; i++)
        {
            int needed = Math.Max(0, active.Count + i + 1 - places);
            bool canStart = i < places && needed <= displaceable.Count;
            plan.Add((targetList[i], canStart ? displaceable[displaced..needed] : [], canStart));
            if (canStart) displaced = needed;
        }
        return plan;
    }

    /// DL-25, DL-48: starts these at once. By number, if all places are taken, the last started downloads are paused and resumed at once, so they wait
    /// at position 1; by speed the service gives one more start without pausing another. What went wrong comes back, by its id.
    /// alone: the user or a program named this one row and no other. Only then one that was seen waiting for a choice of its files starts, whole (CHO-2).
    internal async Task<List<(string Gid, string Error)>> StartNowAsync(IEnumerable<DownloadItem> targets, IEnumerable<DownloadItem> list, bool alone = false)
    {
        var targetList = targets.ToList();
        var errors = new List<(string, string)>();
        int? places = null;
        Queue<(List<DownloadItem> Displace, bool CanStart)> room = null;
        // One that cannot be started does not keep the others from it.
        for (int i = 0; i < targetList.Count; i++)
        {
            var one = targetList[i];
            bool whole = alone && WaitsForChoice(one);
            if (!whole && WaitsForChoice(one))
            {
                errors.Add((one.Gid, ChooseFirst));
                continue;
            }
            try
            {
                // The service knows which of the two is in force; it may change between two of them.
                var (started, left) = await ForceStartAsync(one.Gid, whole);
                if (left) errors.Add((one.Gid, ChooseFirst));
                if (started || left) continue;
                places ??= await PlacesByNumberAsync();
                if (places is not int most)
                {
                    string why = LastError ?? "Could not read how many downloads may run at once; nothing was changed.";
                    errors.AddRange(targetList.Skip(i).Select(t => (t.Gid, why)));
                    break;
                }
                // Who gets a place and who makes room is known before anything changes; one without a place stays as it is (#786).
                room ??= new(PlanStartByNumber(targetList.Skip(i).Where(t => whole || !WaitsForChoice(t)), list, most).Select(s => (s.Displace, s.CanStart)));
                var place = room.Peek();
                if (!place.CanStart)
                {
                    errors.Add((one.Gid, $"Only {most} {(most == 1 ? "download" : "downloads")} may run at once; it cannot start now."));
                    continue;
                }
                room.Dequeue();
                // Left as it was, it takes no place: the next one gets it.
                if (await StartByNumberAsync(one, place.Displace, whole, errors))
                {
                    errors.Add((one.Gid, ChooseFirst));
                    room = new(room.Prepend(place));
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add((one.Gid, ex.Message)); }
        }
        DownloadProgressWatcher.NotifyChanged();
        return errors;
    }

    /// True when its files are still to be chosen: then it was left as it was, and nothing makes room for it.
    async Task<bool> StartByNumberAsync(DownloadItem one, List<DownloadItem> displace, bool whole, List<(string Gid, string Error)> errors)
    {
        // Also one that was seen waiting for its turn: its files may have come since (#766).
        if (!whole)
        {
            if (await UnpauseChosenAsync(one.Gid)) return true;
        }
        // Pressed twice, it runs already.
        else if ((await TellStatusAsync(one.Gid))?.Status == "paused" && await UnpauseAsync(one.Gid) == null)
            throw new InvalidOperationException(LastError ?? "The downloads service did not answer.");
        string refused = null;
        try { if (await ChangePositionAsync(one.Gid, 0, "POS_SET") == null) refused = LastError ?? "The downloads service did not answer."; }
        catch (InvalidOperationException ex) { refused = ex.Message; }
        // One that was still stopping runs on at once and has no place in the queue (#479).
        if (refused != null && (await TellStatusAsync(one.Gid))?.Status == "active") return false;
        // By speed since then: it has its start, and no other is paused for it (#478).
        var (started, left) = await ForceStartAsync(one.Gid);
        if (started || left) return left;
        if (refused != null) throw new InvalidOperationException(refused);
        foreach (var other in displace)
        {
            (bool settled, left) = await MakeRoomAsync(one, other, errors);
            if (settled) return left;
        }
        return false;
    }

    /// Pauses one that runs, so that `one` gets its place. Settled: `one` has its start, waits for a choice of its files, or can get no place;
    /// then no other is paused for it.
    async Task<(bool Settled, bool Left)> MakeRoomAsync(DownloadItem one, DownloadItem displace, List<(string Gid, string Error)> errors)
    {
        bool started = false, left = false;
        bool pauseSent = true; // also when the answer is lost
        string noPlace = null;
        try
        {
            pauseSent = await PauseAsync(displace.Gid, lasting: false) != null;
            if (!pauseSent) noPlace = LastError ?? "The downloads service did not answer.";
            // Only a paused one can go back to the queue; it then waits behind the one started here.
            if (pauseSent) await WaitPausedAsync(displace.Gid);
        }
        catch (InvalidOperationException ex)
        {
            // Refused: that is no pause of ours, and there is nothing to take back (#778). One that no longer runs has made room all the same.
            pauseSent = false;
            if (await StatusIfReadAsync(displace.Gid) is null or { Status: "active" }) noPlace = ex.Message;
        }
        finally
        {
            if (pauseSent) await GoesOnAfterOwnPauseAsync(displace, await ResumeAfterOwnPauseAsync(displace.Gid), errors);
            // The rule may have changed during the pause: then the chosen one needs a start of its own too.
            try
            {
                (started, left) = await ForceStartAsync(one.Gid);
                if (!started && !left && noPlace != null && (await TellStatusAsync(one.Gid))?.Status != "active")
                    errors.Add((one.Gid, $"It waits first in the queue: {displace.Name} could not be paused to make room ({noPlace})"));
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                errors.Add((one.Gid, ex.Message));
                noPlace ??= ex.Message;
            }
        }
        return (started || left || noPlace != null, left);
    }

    async Task<DownloadItem> StatusIfReadAsync(string gid)
    {
        try { return await EngineStatusAsync(gid); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { return null; }
    }

    // By speed nothing that ran may stay behind: when the rule changed meanwhile it gets its start back (#478).
    async Task GoesOnAfterOwnPauseAsync(DownloadItem one, bool resumed, List<(string Gid, string Error)> errors)
    {
        if (!resumed)
        {
            // Not known to be resumed: it may wait all the same when only the answer was lost.
            var now = await StatusIfReadAsync(one.Gid);
            // Its files came meanwhile: now it waits for the choice, and its row says so (#778).
            if (now is { Status: "active", Stopping: false } or { Status: "complete" or "error" or "removed" } || now != null && WaitsForChoice(now)) return;
            if (now?.Status != "waiting")
            {
                errors.Add((one.Gid, "It was paused to make room and may still be paused; press Resume."));
                return;
            }
        }
        bool started = false, left = false;
        try { (started, left) = await ForceStartAsync(one.Gid); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add((one.Gid, ex.Message)); }
        if (!started && !left) await TryMoveAsync(one.Gid, 1);
    }
}
