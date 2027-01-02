using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FileExplorer;

// The list of the Downloads page for another program (docs/DOWNLOADS-PARITY.md, PROG-20, PROG-21, PROG-24, PROG-25): what it shows, all of Details, and
// what can be done with a download of it. What is not the program's own is reached with the owner's right for it or after a review (Contract 6).
internal sealed partial class DownloadProgramsCommand
{
    const string AllWhy = "It wants to reach downloads that are not its own.";

    // --- what is shown ---

    /// Contract 8: an address in a name or a message without what may open it: its sign-in, query and fragment.
    static string Public(string text) => text == null ? null : AnyAddress().Replace(text, m =>
    {
        string address = m.Value;
        return address.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? "a magnet link" : Bare(address);
    });

    /// Of an address with `://`.
    static string Bare(string address)
    {
        if (address.IndexOfAny(['?', '#']) is var end and >= 0) address = address[..end];
        int host = address.IndexOf("://", StringComparison.Ordinal) + 3, slash = address.IndexOf('/', host);
        int at = address.LastIndexOf('@', (slash < 0 ? address.Length : slash) - 1);
        return at >= host ? address[..host] + address[(at + 1)..] : address;
    }

    /// Contract 8 for a member that is an address: as Public, and a magnet by its hash and name, as the link of Details, with the mark of a private torrent (#851).
    static string PublicUrl(string url)
    {
        if (url.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            return "magnet:?" + string.Join('&', url["magnet:?".Length..].Split('#')[0].Split('&').Where(p => p.StartsWith("xt=", StringComparison.OrdinalIgnoreCase) || p.StartsWith("dn=", StringComparison.OrdinalIgnoreCase) || p == "x.private=1"));
        return url.Contains("://", StringComparison.Ordinal) ? Bare(url) : url;
    }

    /// Members whose text may quote an address.
    static readonly string[] Telling = ["name", "package", "detail", "note", "error", "message"];

    /// What leaves in a full answer. The addresses that are worked with stay in the service, and `source` names a link.
    static JsonObject Safe(JsonObject answer)
    {
        Clean(answer);
        return answer;

        static void Clean(JsonNode node)
        {
            if (node is JsonArray list) foreach (var one in list) Clean(one);
            if (node is not JsonObject o) return;
            foreach (var (name, value) in o.ToArray())
            {
                if (value is not JsonValue v) Clean(value);
                else if (v.TryGetValue(out string text) && (name == "url" ? PublicUrl(text) : Telling.Contains(name) ? Public(text) : text) is var safe && safe != text) o[name] = safe;
            }
        }
    }

    [GeneratedRegex(@"\b[a-z][a-z0-9+.-]*://[^\s""<>]+|\bmagnet:\?\S+", RegexOptions.IgnoreCase)]
    private static partial Regex AnyAddress();

    /// A row of the page.
    static JsonObject Row(DownloadItem i, string note) => new()
    {
        ["id"] = i.Gid, ["name"] = Public(i.Name), ["state"] = DownloadsClient.WaitsForChoice(i) ? "choose_files" : i.Status, ["status"] = Public(DownloadRow.StatusOf(i, note)), ["folder"] = i.Dir,
        ["size"] = i.TotalLength > 0 ? i.TotalLength : null, ["done"] = i.CompletedLength, ["progress"] = Math.Round(i.Progress, 1), ["speed"] = i.DownloadSpeed, ["upload_speed"] = i.UploadSpeed, ["uploaded"] = i.Uploaded,
        ["seconds_left"] = DownloadRow.SecondsLeft(i) is { } left ? (long)Math.Ceiling(left) : null, ["torrent"] = i.IsTorrent, ["seeding"] = i.Seeding && i.Status == "active",
        ["source"] = i.From?.Site, ["torbox"] = i.From?.TorBox, ["with_account"] = i.WithAccount, ["mirrors"] = i.From is { Mirrors.Length: > 1 } from ? Array(from.Mirrors.Select(m => m.Site)) : null,
        ["file"] = i.FirstFile, ["files"] = i.SelectedFileCount > 0 ? i.SelectedFileCount : i.Files.Length, ["error"] = string.IsNullOrEmpty(i.ErrorMessage) ? null : Public(i.ErrorMessage), ["phase"] = i.DisplayPhase, ["tries_again_in"] = i.TriesAgainIn,
        ["unpack"] = i.Unpack, ["blocked"] = i.Blocked is { } b ? new JsonObject { ["domain"] = b.Domain, ["reason"] = b.Reason, ["malware"] = b.Malware, ["allowed"] = b.Allowed } : null,
        // `files` was a number before a torrent told its files.
        ["torrent_files"] = DownloadFileItems.Listed(i),
    };

    static JsonArray Captchas(IEnumerable<CaptchaAsk> asks) => new([.. asks.Select(a => new JsonObject { ["captcha"] = a.Id, ["kind"] = a.Kind, ["site"] = a.Host, ["file"] = Public(a.File), ["download"] = a.Job })]);

    /// What an answer could not learn (Contract 7).
    sealed class Gaps
    {
        internal readonly List<string> Names = [];
        internal async Task<T> TryAsync<T>(string part, Func<Task<T>> read)
        {
            T got = default;
            try { got = await read(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException) { }
            if (got == null) Names.Add(part);
            return got;
        }
        internal JsonObject Into(JsonObject o)
        {
            (o["complete"], o["missing"]) = (Names.Count == 0, Array(Names));
            return o;
        }
    }

    /// The rows with their notes, and which of Control D's names they stand on.
    async Task<(List<DownloadItem> Items, DownloadsState State)> ReadRowsAsync(Gaps gaps)
    {
        var list = await client.ListAllPagedAsync() ?? throw new IOException(client.LastError ?? "The downloads service did not answer.");
        if (list.Complete) await client.Blocks.LookUpAsync(list.Items); else gaps.Names.Add("downloads");
        var state = await gaps.TryAsync("notes", () => client.StateAsync());
        return (state == null ? list.Items : list.Items.Select(state.WithSelection).ToList(), state);
    }

    static JsonObject Row(DownloadItem i, DownloadsState state) => Row(i, NoteOf(i, state));

    /// PROG-20, PROG-24, PROG-25: the rows of the page behind a submission, and the CAPTCHAs they wait for.
    async Task<JsonObject> WithRowsAsync(JsonObject told)
    {
        var gaps = new Gaps();
        // Asked for by its id: the request may have named it by its key, and the files of an older submission do not name their downloads.
        string submission = (string)told["submission"]!["id"];
        var behind = await gaps.TryAsync("submission_downloads", async () => Taken(await client.ProgramDownloadsAsync(submission, [])).Downloads);
        var ids = (behind ?? []).Select(d => d.Id).ToHashSet();
        var (items, state) = await ReadRowsAsync(gaps);
        told["downloads"] = new JsonArray([.. items.Where(i => ids.Contains(i.Gid)).Select(i => Row(i, state))]);
        if (await gaps.TryAsync("captchas", () => client.CaptchasAsync()) is { } asks) told["captchas"] = Captchas(asks.Where(a => ids.Contains(a.Job)));
        return gaps.Into(told);
    }

    async Task<JsonObject> ListAsync(Request ask, AllowedProgram allowed)
    {
        if (agent || allowed?.Rights.All == true) return await ListNowAsync(ask);
        return await AskedAsync(ask, allowed, "list\n" + ask.Program, "see the list of all downloads", AllWhy, ["Shows it the names, folders, sources and progress of all downloads, this once"], [], null, () => ListNowAsync(ask));
    }

    async Task<JsonObject> ListNowAsync(Request ask)
    {
        var gaps = new Gaps();
        var (items, state) = await ReadRowsAsync(gaps);
        var o = new JsonObject { ["downloads"] = RowsOf(items, state) };
        if (await gaps.TryAsync("totals", () => client.GetGlobalStatAsync()) is { } stat)
            o["totals"] = new JsonObject
            {
                ["active"] = stat.NumActive - Merged(items, "active"), ["waiting"] = stat.NumWaiting - Merged(items, "waiting", "paused"), ["stopped"] = stat.NumStopped - Merged(items, "error", "complete", "removed"), ["speed"] = stat.DownloadSpeed, ["upload_speed"] = stat.UploadSpeed, ["text"] = PerformancePanel.DownloadsLine(items),
                ["schedule"] = Schedule(state),
            };
        if (ask.Since is { } since && await gaps.TryAsync("finished", () => client.FinishedAsync(since)) is { } finished)
            o["finished"] = new JsonArray([.. finished.Select(FinishedRow)]);
        if (await gaps.TryAsync("captchas", () => client.CaptchasAsync()) is { } asks) o["captchas"] = Captchas(asks);
        if (await gaps.TryAsync("browser_links", () => client.PendingAsync()) is { } pending)
            o["browser_links"] = new JsonArray([.. pending.Select(p => new JsonObject { ["session"] = p.Id, ["package"] = p.Package })]);
        return gaps.Into(o);
    }

    /// Name and folder do not always make the path: the only file of a torrent can have another name than the torrent.
    internal static JsonObject FinishedRow(FinishedDownload f) => new() { ["time"] = f.Time.ToUnixTimeSeconds(), ["name"] = Public(f.Name), ["size"] = f.Size, ["folder"] = f.Dir, ["path"] = f.Path ?? Path.Combine(f.Dir, f.Name) };

    static JsonObject Schedule(DownloadsState state) => state == null ? null : new() { ["active"] = state.Schedule.On, ["until"] = state.Schedule.On ? state.Schedule.Until : null };

    // --- details (PROG-20) ---

    async Task<JsonObject> DetailsAsync(Request ask, AllowedProgram allowed)
    {
        var a = Taken(await client.ProgramStatusAsync(ask.Submission));
        Own(a, allowed);
        var ids = Taken(await client.ProgramDownloadsAsync(ask.Submission, ask.Files)).Downloads.Select(d => d.Id).ToHashSet();
        return await DetailsOfAsync(ids);
    }

    async Task<JsonObject> DetailsOfAsync(HashSet<string> ids)
    {
        var gaps = new Gaps();
        var (items, state) = await ReadRowsAsync(gaps);
        var all = new JsonArray();
        foreach (var i in DownloadFileItems.Named(items, ids))
        {
            // Pieces, peers, trackers, options and the like are the whole torrent's.
            if (DownloadFileItems.IsFile(i.Gid)) { all.Add(Row(i, "").Also("torrent_id", DownloadFileItems.GidOf(i.Gid)).Also("priority", DownloadFileItems.PriorityOf(items, i.Gid))); continue; }
            var (row, missing) = await DetailAsync(i, state);
            all.Add(row);
            gaps.Names.AddRange(missing.Select(part => i.Gid + "." + part));
        }
        return gaps.Into(new JsonObject { ["downloads"] = all });
    }

    static readonly string[] DetailParts = ["link", "connections", "pieces", "speeds", "mirror_states", "file_list", "peers", "trackers", "servers", "options"];

#if DEBUG
    /// A part of a row, as `missing` names it, that is not read.
    internal static string LostPartForVerification;
#endif

    /// All tabs of Details, and what of them could not be read. Peers, trackers and servers exist only while it runs.
    async Task<(JsonObject Row, List<string> Missing)> DetailAsync(DownloadItem i, DownloadsState state)
    {
        var o = Row(i, state);
        var gaps = new Gaps();
        bool job = DownloadsClient.IsJob(i.Gid), runs = i.Status == "active" && !job;
        // A reading that failed is not "none" (Contract 7).
        async Task<T> Read<T>(string part, Func<Task<T>> read)
        {
#if DEBUG
            if (LostPartForVerification == i.Gid + "." + part) read = () => Task.FromException<T>(new IOException("Not read, for the checks."));
#endif
            int before = client.FailedReads;
            var got = await gaps.TryAsync(part, read);
            if (got != null && client.FailedReads > before) gaps.Names.Add(part);
            return got;
        }

        var detail = await Read("overview", () => client.GetStatusDetailAsync(i.Gid));
        if (detail != null)
        {
            var (link, why) = DownloadsClient.LinkToGive(detail, i.From);
            (o["link"], o["link_note"]) = (link, why);
            o["connections"] = detail.Connections;
            (o["error_code"], o["comment"]) = (detail.ErrorCode is { Length: > 0 } code ? code : null, detail.Comment is { Length: > 0 } comment ? Public(comment) : null);
            if (detail.NumPieces > 0) o["pieces"] = new JsonObject { ["count"] = detail.NumPieces, ["done"] = detail.CompletedPieces, ["size"] = detail.PieceLength, ["map"] = detail.Bitfield };
            if (i.IsTorrent) (o["info_hash"], o["seeders"]) = (detail.InfoHash, detail.NumSeeders);
        }
        if (await Read("speeds", () => client.SpeedsAsync(i.Gid)) is { } speeds)
            o["speeds"] = new JsonArray([.. speeds.Select(s => new JsonArray(s.Time.ToUnixTimeSeconds(), s.Down, s.Up))]);
        o["mirror_states"] = new JsonArray([.. DownloadMirrorRow.Of(i).Select(m => new JsonObject { ["site"] = m.Site, ["state"] = Public(m.StateText), ["link"] = Public(m.Link) })]);
        if (!job)
            o["file_list"] = new JsonArray([.. (await Read("files", () => client.GetFilesAsync(i.Gid)) ?? []).Select(f => new JsonObject { ["number"] = f.Index, ["path"] = f.Path, ["size"] = f.Length, ["done"] = f.CompletedLength, ["selected"] = f.Selected })]);
        if (runs && i.IsTorrent)
        {
            o["peers"] = new JsonArray([.. (await Read("peers", () => client.GetPeerDetailsAsync(i.Gid)) ?? []).Select(p => new JsonObject
            {
                ["address"] = $"{p.Ip}:{p.Port}", ["client"] = p.Client, ["progress"] = p.ProgressPercent, ["speed"] = p.DownloadSpeed, ["upload_speed"] = p.UploadSpeed, ["flags"] = p.Flags, ["seeder"] = p.Seeder,
            })]);
            o["trackers"] = new JsonArray([.. (await Read("trackers", () => client.GetTrackersAsync(i.Gid)) ?? []).Select(t => new JsonObject
            {
                ["address"] = DownloadsRules.WithoutPasskey(t.Uri), ["status"] = Public(t.Status), ["last_answer"] = Public(t.LastAnswer), ["seeders"] = t.Seeders, ["leechers"] = t.Leechers, ["tier"] = t.Tier,
            })]);
        }
        else if (runs)
            o["servers"] = new JsonArray([.. (await Read("servers", () => client.GetServersAsync(i.Gid)) ?? []).Select(s => new JsonObject { ["file"] = s.FileIndex, ["host"] = Uri.TryCreate(s.CurrentUri is { Length: > 0 } at ? at : s.Uri, UriKind.Absolute, out var u) ? u.Host : null, ["speed"] = s.DownloadSpeed })]);
        if (await Read("options", () => job ? client.JobOptionsAsync(i.Gid) : client.GetOptionsAsync(i.Gid)) is { } options) o["options"] = OptionsNow(options, i.IsTorrent);
        return (gaps.Into(o), gaps.Names);
    }

    /// By the names `change` takes. What may open something is only said to be set.
    static JsonObject OptionsNow(Dictionary<string, string> now, bool torrent)
    {
        string Is(string name) => now.GetValueOrDefault(name) is { Length: > 0 } v ? v : null;
        JsonNode Number(string raw) => raw == null ? null : double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double n) ? n : raw;
        var headers = (Is("header") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var o = new JsonObject
        {
            ["connections"] = Number(Is("max-connection-per-server")), ["download_limit_kb"] = Number(PerformancePanel.BytesLimitToKbpsText(Is("max-download-limit"))), ["upload_limit_kb"] = Number(PerformancePanel.BytesLimitToKbpsText(Is("max-upload-limit"))),
            ["referer"] = Public(Is("referer")), ["user_agent"] = Is("user-agent"), ["cookies_set"] = headers.Any(h => h.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase)),
            ["headers_set"] = Array(headers.Select(h => h.Split(':')[0]).Where(h => !h.Equals("Cookie", StringComparison.OrdinalIgnoreCase))),
        };
        if (torrent) (o["seed_ratio"], o["seed_minutes"], o["max_peers"], o["piece_order"]) = (Number(Is("seed-ratio")), Number(Is("seed-time")), Number(Is("bt-max-peers")), Is("bt-piece-selection-strategy") ?? "default");
        return o;
    }

    // --- downloads of the list, or all of them (PROG-21) ---

    async Task<JsonObject> OnListAsync(Request ask, AllowedProgram allowed)
    {
        if (ask.Kind == "change" && (ask.Plan.Options != null || ask.Queue != null || ask.StartNow || ask.Files.Length > 0) && ask.Downloads.FirstOrDefault(DownloadFileItems.IsFile) is { } part)
            throw new Refusal(Refused, "refused", "whole_torrent", $"Options, the choice of files, the place in the queue and the start at once are the whole torrent's: name {DownloadFileItems.GidOf(part)}.");
        if (ask.Kind == "change" && ask.Files.Length > 0 && ask.Downloads.Any(DownloadSets.IsSet)) throw new Refusal(Refused, "refused", "whole_torrent", "TorBox fetches each of its files as a download of its own: name those by their ids.");
        if (ask.Plan.Options is { } options && await client.CheckOptionsAsync(options, "download") is { Count: > 0 } wrong)
            throw new Refusal(Refused, "refused", "bad_option", string.Join(" ", wrong.Select(w => $"{w.Key}: {w.Value}")));
        if (agent && ask.Kind == "details" || allowed?.Rights.All == true) return await OnListNowAsync(ask);
        // Without the right for the whole list, "all" are the ones that are there now: a later one was in no question and may be the owner's.
        var there = On(ask, await ListForActionAsync(ask));
        HashSet<string> seen = [.. there.Select(i => i.Gid)];
        var beyond = await ReachedAsync(ask, allowed, seen);
        if (allowed != null && beyond.Count == 0) return await OnListNowAsync(ask, seen);
        string heading = ask.Kind == "details" ? "see all about downloads" : ask.Delete ? "delete downloads and their files" : ask.Kind + " downloads";
        string why = ask.Delete && beyond.Count == 1 ? "It deletes files, and that is asked each time." : AllWhy;
        List<string> rows = [];
        if (ask.Queue != null) rows.Add("Place in the queue: " + ask.Queue);
        if (ask.StartNow) rows.Add("Starts at once");
        if (ask.Priority != null) rows.Add("Priority inside the torrent: " + ask.Priority);
        if (ask.Files.Length > 0) rows.Add($"Fetches {ask.Files.Length} of its files");
        if (ask.Plan.Options != null) rows.Add("Changes the options: " + string.Join(", ", ask.Given.Select(o => o.Replace('_', ' '))));
        // What is deleted is named, also the program's own.
        if (ask.Delete) rows.AddRange(there.Select(Named).Except(beyond));
        return await AskedAsync(ask, allowed, "list\n" + ask.Program + "\n" + ask.Kind, heading, why, rows, beyond, () => ReachedAsync(ask, allowed, seen), () => OnListNowAsync(ask, seen));
    }

    static string Named(DownloadItem i) => $"{Public(i.Name)}  ({i.Gid})";

    /// Contract 6, as the review shows it: of these downloads, those that are not the program's own.
    async Task<List<string>> ReachedAsync(Request ask, AllowedProgram allowed, HashSet<string> seen)
    {
        var list = await ListForActionAsync(ask);
        var ids = On(ask, list).Select(i => i.Gid).Where(seen.Contains).ToHashSet();
        HashSet<string> own = allowed == null ? [] : [.. await client.ProgramOwnAsync(allowed.Id)];
        var rows = new List<string>();
        if (ask.Delete) rows.Add("Deletes what was downloaded of these; the files don't go to the Recycle Bin");
        rows.AddRange(DownloadFileItems.Named(list, ids).Where(i => !own.Contains(DownloadFileItems.GidOf(i.Gid))).Select(Named));
        if (ask.Queue != null || ask.StartNow) await PassedAsync(ask, list, ids, own, rows, chosen: ask.Files.Length > 0 ? ids : [], alone: NamesOne(ask));
        return rows;
    }

    async Task<List<DownloadItem>> ListForActionAsync(Request ask)
    {
        var list = await WholeListAsync();
        if (ask.Kind != "resume" || ask.All) return list;
        var known = list.Select(i => i.Gid).ToHashSet(StringComparer.Ordinal);
        var missing = ask.Downloads.Where(id => DownloadsClient.IsJob(id) && !known.Contains(id)).ToHashSet(StringComparer.Ordinal);
        if (missing.Count == 0) return list;
        foreach (var (id, name) in await client.SavedTorBoxHoldsAsync())
            if (missing.Contains(id))
                list.Add(new DownloadItem(id, name, "paused", 0, 0, 0, 0, "", [], null, null, false, null));
        return list;
    }

    static DownloadItem[] On(Request ask, List<DownloadItem> list)
    {
        if (ask.All) return [.. list];
        string[] named = [.. DownloadSets.Expand(list, ask.Downloads)];
        foreach (string id in named)
            if (DownloadFileItems.Find(list, id, out string why) == null) throw new Refusal(Refused, "refused", "unknown_download", why);
        // A file whose torrent is named too goes with that.
        return [.. DownloadFileItems.Named(list, named.Where(id => !DownloadFileItems.IsFile(id) || !named.Contains(DownloadFileItems.GidOf(id))).ToHashSet())];
    }

    // As the page's own buttons decide what they fit.
    internal static bool CanPause(DownloadItem i) => i.Status is "active" or "waiting" && !i.Returning;
    internal static bool CanResume(DownloadItem i) => i.Status is "paused" or "error" || i.Status == "waiting" && (i.Returning || DownloadsClient.IsJob(i.Gid));

    /// `seen`: the downloads the request was looked at with; without it, all that are there.
    async Task<JsonObject> OnListNowAsync(Request ask, HashSet<string> seen = null)
    {
        var items = On(ask, await ListForActionAsync(ask));
        string[] later = seen == null ? [] : [.. items.Where(i => !seen.Contains(i.Gid)).Select(i => i.Gid)];
        if (later.Length > 0) items = [.. items.Where(i => seen.Contains(i.Gid))];
        HashSet<string> ids = [.. items.Select(i => i.Gid)];
        if (ask.Kind == "details") return Later(await DetailsOfAsync(ids));
        JsonArray errors = [], deleted = [], kept = [];
        void Fail(string id, string message) => errors.Add(new JsonObject { ["download"] = id, ["message"] = Public(message) });
        async Task Each(Func<DownloadItem, bool> fits, string not, Func<DownloadItem, Task> act)
        {
            foreach (var i in items)
                if (fits(i)) await TryAsync(i.Gid, () => act(i));
                else if (!ask.All) Fail(i.Gid, not); // with all of them, one that does not fit is left as it is
        }
        async Task<bool> TryAsync(string id, Func<Task> act)
        {
            try { await act(); return true; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { Fail(id, ex.Message); return false; }
        }
        bool alone = !ask.All && items.Length == 1;
        string kind = ask.Kind;
        if (kind != "change" && items.Where(i => DownloadFileItems.IsFile(i.Gid)).ToArray() is { Length: > 0 } files)
        {
            await OnFilesAsync(ask, files, ids, Fail, deleted, kept);
            items = [.. items.Except(files)];
            if (items.Length == 0) kind = null;
        }
        IOException Silent() => new(client.LastError ?? "The downloads service did not answer.");

        switch (kind)
        {
            case "pause" when ask.All && seen == null: if (await client.PauseAllAsync() == null) throw Silent(); break;
            case "resume" when ask.All && seen == null: foreach (string error in await client.ResumeAllAsync()) Fail(null, error); break;
            case "pause": await Each(CanPause, "Only a download that is running or waiting can be paused.", async i => { if (await client.PauseAsync(i.Gid) == null) throw Silent(); }); break;
            case "resume":
                const string notResumed = "Only a paused or failed download can be resumed.";
                // CHO-2: one that is named alone starts, with all of its files.
                if (alone)
                {
                    await Each(CanResume, notResumed, async i => ids.Add(await client.ResumeAsync(i.Gid) ?? i.Gid));
                    break;
                }
                if (!ask.All) foreach (var i in items.Where(i => !CanResume(i))) Fail(i.Gid, notResumed);
                await TryAsync(null, async () =>
                {
                    var told = await client.ResumeManyAsync([.. items.Where(CanResume).Select(i => i.Gid)]);
                    foreach (var (id, error) in told.Errors) Fail(id, error);
                    ids.UnionWith(told.Now.Values);
                    Left(ask, told, Fail);
                });
                break;
            case "cancel":
                // Contract 6: what another submission or the owner uses too keeps its files, with the third right as well.
                HashSet<string> shared = ask.Delete ? [.. await client.ProgramSharedAsync()] : [];
                await Each(_ => true, null, async i =>
                {
                    bool delete = ask.Delete && !shared.Contains(i.Gid);
                    if (ask.Delete && !delete)
                        foreach (string path in i.Files.Select(DownloadsClient.FullOrNull).OfType<string>().SelectMany(f => new[] { f, f + ".aria2" }).Where(System.IO.File.Exists)) kept.Add(new JsonObject { ["path"] = path, ["reason"] = UsedToo });
                    var gone = await client.RemoveAndDeleteAsync(i.Gid, delete);
                    foreach (string path in gone.Deleted) deleted.Add(path);
                    foreach (var (path, reason) in (gone.Kept ?? []).Concat(gone.Failed)) kept.Add(new JsonObject { ["path"] = path, ["reason"] = reason });
                    if (!string.IsNullOrEmpty(gone.Error)) Fail(i.Gid, gone.Error);
                });
                break;
            case "change":
                // Without the choice the rest of the request would be for all of its files (#785).
                if (ask.Files.Length > 0 && !await TryAsync(items[0].Gid, () => ChooseAsync(items[0], ask.Files))) break;
                if (ask.Plan.Options != null) await Each(i => !DownloadRowEnded(i), "It is finished; its options are no longer used.", async i => { if (!await ChangeOneAsync(ask, i.Gid)) throw new IOException(client.LastError ?? "The options could not be changed"); });
                if (ask.Priority != null) await TryAsync(null, () => RankFilesAsync(ask, items, Fail));
                if (ask.Queue != null || ask.StartNow) await PlaceAsync(ask, ask.All ? [.. items.Where(CanStart).Select(i => i.Gid)] : ids, alone: NamesOne(ask) && ask.Files.Length == 0, Fail);
                break;
        }
        DownloadProgressWatcher.NotifyChanged();
        var gaps = new Gaps();
        var (after, state) = await ReadRowsAsync(gaps);
        var o = gaps.Into(new JsonObject { ["downloads"] = new JsonArray([.. DownloadFileItems.Named(after, ids).Select(i => Row(i, state))]), ["errors"] = errors });
        if (ask.Delete) (o["deleted"], o["kept"]) = (deleted, kept);
        return Later(o);

        JsonObject Later(JsonObject told) => later.Length > 0 ? told.Also("arrived_later", Array(later)) : told;

        static bool DownloadRowEnded(DownloadItem i) => i.Status is "complete" or "removed";
    }

    /// Which files of a torrent or a link list are fetched, as Apply in Details does; a magnet that waited for the choice goes on.
    async Task ChooseAsync(DownloadItem i, int[] numbers)
    {
        if (DownloadsClient.IsJob(i.Gid)) throw new InvalidOperationException("Its files are not known yet.");
        var files = await client.GetFilesAsync(i.Gid);
        if (files.Length == 0) throw new IOException(client.LastError ?? "Its files could not be read.");
        if (numbers.Except(files.Select(f => f.Index)).Any()) throw new InvalidOperationException("It has no file of that number.");
        bool held = DownloadsClient.WaitsForChoice(i);
        await client.ChooseFilesAsync(i.Gid, numbers, held, expectedHeld: held);
    }

    // --- the rest of the page ---

    /// REM-6: a list of links as the one a download came from.
    async Task<JsonObject> AgainAsync(Request ask, AllowedProgram allowed)
    {
        var item = DownloadFileItems.Find(await WholeListAsync(), ask.Again, out string gone) ?? throw new Refusal(Refused, "refused", "unknown_download", gone);
        bool own = allowed != null && (allowed.Rights.All || (await client.ProgramOwnAsync(allowed.Id)).Contains(DownloadFileItems.GidOf(ask.Again))), torBox = ask.TorBox == true && allowed?.Rights.TorBox != true;
        if (own && !torBox) return await LookedAsync();
        string why = string.Join(" ", new[] { own ? null : AllWhy, torBox ? TorBoxWhy : null }.OfType<string>());
        return await AskedAsync(ask, allowed, "again\n" + ask.Program + "\n" + ask.Again, "look up the links of a download again", why, [Public(item.Name)], [], null, LookedAsync);

        async Task<JsonObject> LookedAsync()
        {
            string id, folder;
            try { var list = await client.AgainAsync(ask.Again, FetchTorBoxSites(ask.TorBox, allowed), UseTorBox(ask.TorBox, allowed)); (id, folder) = (list.Id, list.Folder); }
            catch (InvalidOperationException ex) { throw new Refusal(Refused, "refused", "no_link", ex.Message); }
            return (await FoundAsync(ask, id)).Also("folder", folder);
        }
    }

    async Task<JsonObject> ClearFinishedAsync(Request ask, AllowedProgram allowed)
    {
        if (allowed?.Rights.All == true) return await ClearAsync();
        var ended = DownloadFileItems.Finished(await WholeListAsync()).ToList();
        return await AskedAsync(ask, allowed, "clear\n" + ask.Program, "take finished downloads off the list", AllWhy, [$"{ended.Count} that finished or failed leave the list; their files stay", .. ended.Take(MaxShownFiles).Select(i => $"{Public(i.Name)}  ({i.Gid})")], [], null, () => ClearAsync([.. ended.Select(i => i.Gid)]));

        // One that finished while the owner was asked was not in the question.
        async Task<JsonObject> ClearAsync(HashSet<string> only = null)
        {
            var (cleared, errors) = await client.ClearFinishedAsync(only);
            return new JsonObject { ["cleared"] = cleared, ["errors"] = new JsonArray([.. errors.Select(e => new JsonObject { ["message"] = Public(e) })]) };
        }
    }

    /// Contract 9: only the requests that were seen, and of these only what nobody has decided meanwhile.
    async Task<JsonObject> DropLinksAsync(Request ask, AllowedProgram allowed)
    {
        if (allowed?.Rights.All == true) return await DropAsync();
        var waiting = (await client.PendingAsync()).Where(p => ask.Sessions.Contains(p.Id)).Select(p => p.Package ?? "Links without a name");
        return await AskedAsync(ask, allowed, "drop\n" + ask.Program, "drop links your browser has sent", AllWhy, [.. waiting], [], null, DropAsync);

        async Task<JsonObject> DropAsync()
        {
            string[] dropped = await client.DropPendingAsync(ask.Sessions);
            return new JsonObject { ["dropped"] = Array(dropped), ["decided_before"] = Array(ask.Sessions.Except(dropped)) };
        }
    }

    /// PROG-24: exactly this one; one that was answered or replaced meanwhile is left alone.
    async Task<JsonObject> CancelCaptchaAsync(Request ask, AllowedProgram allowed)
    {
        var asks = await client.CaptchasAsync() ?? throw new IOException("The waiting CAPTCHAs could not be read; nothing was changed.");
        var it = asks.FirstOrDefault(a => a.Id == ask.Captcha) ?? throw Gone();
        if (allowed != null && (allowed.Rights.All || (await client.ProgramOwnAsync(allowed.Id)).Contains(it.Job))) return await CancelAsync();
        return await AskedAsync(ask, allowed, "captcha\n" + ask.Captcha, "cancel a CAPTCHA", AllWhy, [$"{it.Host}: {Public(it.File)}"], [], null, CancelAsync);

        async Task<JsonObject> CancelAsync() => await client.CancelCaptchaAsync(ask.Captcha) ? new JsonObject { ["cancelled"] = true, ["download"] = it.Job } : throw Gone();
        static Refusal Gone() => new(Refused, "refused", "captcha_gone", "This CAPTCHA no longer waits: it was answered, cancelled or replaced. Nothing was changed.");
    }

    /// PROG-25: the window of Allow in Control D, each time.
    async Task<JsonObject> AllowDomainAsync(Request ask)
    {
        var list = await WholeListAsync();
        await client.Blocks.LookUpAsync(list);
        var stopped = list.Where(i => i.Blocked is { Allowed: false } b && b.Domain.Equals(ask.Domain, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (stopped.Length == 0) throw new Refusal(Refused, "refused", "not_blocked", "No download in the list is stopped by Control D for this name.");
        using var open = OnlyReview(ask, "domain\n" + ask.Domain.ToLowerInvariant(), "A rule in Control D is asked for each time.");
        if (!ControlDApi.HasToken || ControlDChanges.WriteNeeded()) throw new Refusal(Refused, "refused", "no_token", "Pathweft has no Control D token that may write. The owner saves one in Settings, Services, Control D.");
        ControlDReview review;
        try { review = await ControlDChanges.Review(stopped[0].Blocked.Endpoint, stopped[0].Blocked.Domain, CancellationToken.None); }
        catch (ControlDException ex) { throw new Refusal(Refused, "refused", "control_d", ex.Message); }
        if (review.Current is { Do: 2 or 3 }) throw new Refusal(Refused, "refused", "control_d", "This rule spoofs or redirects; Pathweft changes only Block and Allow rules.");
        var (outcome, timedOut) = await McpReview.Show(cancel => ControlDChangeWindow.Ask(null, review, "allow", null, "Asked by a program that calls itself " + ask.Program, cancel), stop);
        if (outcome == null) throw new Refusal(Refused, "declined", null, timedOut ? "No answer within 10 minutes; nothing was changed." : "The owner closed the review; nothing was changed.");
        if (outcome is not { State: "Confirmed", After: { Do: 1, Status: 1 } })
            throw outcome.State == "Not confirmed" ? new Refusal(Uncertain, "uncertain", null, outcome.Detail) : new Refusal(Refused, "refused", "control_d", outcome.Detail);
        return new JsonObject { ["domain"] = review.Host, ["allowed"] = true, ["downloads"] = Array(stopped.Select(i => i.Gid)) }.Also("note", await client.Blocks.AllowAsync(review.Host));
    }

    sealed partial class Request
    {
        internal string[] Downloads = [], Sessions = [];
        internal bool All;
        internal string Again, Captcha, Domain;
        internal DateTimeOffset? Since;
        /// About rows of the list rather than a submission.
        internal bool OnList => All || Downloads.Length > 0;

        void ReadList(JsonElement e)
        {
            string[] Ids(string name) => [.. Items(e, name, 10000, JsonValueKind.String).Select(i => i.GetString()).Distinct()];
            (Downloads, Sessions, All) = (Ids("downloads"), Ids("sessions"), Flag(e, "all"));
            (Again, Captcha, Domain) = (Text(e, "again", 100), Text(e, "captcha", 100), Text(e, "domain", 253)?.Trim().TrimEnd('.'));
            if (All && Downloads.Length > 0) throw new BadRequestException("Give downloads or all.");
            if (e.TryGetProperty("downloads", out _) && Downloads.Length == 0) throw new BadRequestException("downloads is empty; all is a word of its own.");
            if (OnList && Files.Length > 0 && (Kind != "change" || Downloads.Length != 1)) throw new BadRequestException("files goes with a submission, or with one download in change.");
            if (Kind == "drop_links" && Sessions.Length == 0) throw new BadRequestException("sessions is missing.");
            if (Kind == "cancel_captcha" && string.IsNullOrEmpty(Captcha)) throw new BadRequestException("captcha is missing.");
            if (Kind == "allow_domain" && string.IsNullOrEmpty(Domain)) throw new BadRequestException("domain is missing.");
            if (Again == "") throw new BadRequestException("again is empty.");
            if (Again != null && Kind == "find" && Program == null) throw new BadRequestException("again goes with program.name.");
            if (!e.TryGetProperty("since", out var since)) return;
            Since = since.ValueKind == JsonValueKind.Number && since.TryGetInt64(out long at) && at is >= 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(at) : throw new BadRequestException("since must be a time in Unix seconds.");
        }
    }
}
