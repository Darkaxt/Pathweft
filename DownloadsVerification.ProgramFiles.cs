#if DEBUG
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

// docs/DOWNLOADS-PARITY.md, step 2: a made-up program looks at a torrent file and a link list, takes some of their files, and follows them
// over a restart and a repeated request.
internal static partial class DownloadsVerification
{
    /// TORR-10: what a program and an agent are told of the files that TorBox fetches of one torrent, beside another download and a torrent.
    static void CheckSetsTold(Action<bool, string> check)
    {
        var set = new DownloadSet("7", "Box", "ff");
        DownloadItem Fetched(string gid, string path, string status) => TreePlain(gid, "x.bin", 100) with { Status = status, CompletedLength = status == "complete" ? 100 : 0, Set = set, SetPath = path };
        var pack = TreeTorrent("t", "Set", TreeFile(1, "Set/a.bin", 100, 25), TreeFile(2, "Set/b.bin", 100, 0));
        List<DownloadItem> list = [TreePlain("p", "first.zip"), Fetched("job-1", "Box/s/a.bin", "complete"), pack, Fetched("0b", "Box/b.bin", "waiting")];
        static string Told(JsonNode rows, string files) => string.Join(" ", rows.AsArray().Select(r => r["id"] + (r[files] is JsonArray inside ? "(" + string.Join(",", inside.Select(f => f["id"])) + ")" : "")));
        const string wanted = "p torbox:7(job-1,0b) t(t#1,t#2)";
        var program = DownloadProgramsCommand.RowsOf(list, null);
        var agent = JsonSerializer.SerializeToNode(McpTools.DownloadRows(list));
        string page = string.Join(" ", DownloadTree.Rows(list, []).Select(n => n.Key));
        check(Told(program, "torrent_files") == wanted && Told(agent, "files") == wanted && page == "p torbox:7 t" && (string)program[1]["state"] == "waiting" && (long)program[1]["size"] == 200 && (long)agent[1]["done"] == 100
            && (long)program[2]["size"] == pack.TotalLength && string.Join(",", DownloadSets.Expand(list, ["torbox:7", "p"])) == "job-1,0b,p" && Told(DownloadProgramsCommand.RowsOf([.. list.Take(2)], null), "torrent_files") == "p job-1",
            $"TORR-10 a program and an agent are told the rows of the page, with the files of a TorBox torrent under one: {Told(program, "torrent_files")} / {Told(agent, "files")} / {page}");
    }

    static async Task RunProgramFilesAsync(DownloadsClient client, LinksFixture web, string profile, Action<bool, string> check)
    {
        CheckSetsTold(check);
        string staging = Path.Combine(profile, "program-files"), given = Path.Combine(profile, "program-given");
        Directory.CreateDirectory(given);
        var list = new AllowedPrograms(client);
        var command = new DownloadProgramsCommand(client, ("made-up.exe", @"C:\Made up\made-up.exe"));
        async Task<(int Exit, JsonObject Say)> Ask(object request)
        {
            var (exit, text) = await command.AnswerAsync(JsonSerializer.SerializeToUtf8Bytes(request)).WaitAsync(TimeSpan.FromSeconds(60));
            return (exit, JsonNode.Parse(text)!.AsObject());
        }
        string key = null;
        object Who() => key == null ? new { name = "Lister" } : new { name = "Lister", key };
        object Take(string name, string session, params (string Source, int[] Files)[] take) => new { protocol = 1, request = "submit", full = true, program = Who(), key = name, folder = staging, session, take = take.Select(t => new { source = t.Source, files = t.Files }) };
        object Whole(string name, string file) => new { protocol = 1, request = "submit", full = true, program = Who(), key = name, folder = staging, file };
        Task<(int Exit, JsonObject Say)> Find(string file) => Ask(new { protocol = 1, request = "find", full = true, file });
        Task<(int Exit, JsonObject Say)> Status(string id) => Ask(new { protocol = 1, request = "status", full = true, program = Who(), submission = id });
        static string Of(JsonObject say, string name) => say[name]?.ToString();
        static string Id(JsonObject say) => say["submission"]?["id"]?.ToString();
        static JsonArray Files(JsonObject say) => say["submission"]?["files"]?.AsArray() ?? [];
        static string Numbers(JsonObject say) => string.Join(",", Files(say).Select(f => f["file"]?.ToString()));
        async Task<int> Count() => (await client.ListAllAsync())?.Count ?? -1;

        string tracker = $"http://127.0.0.1:{FreePort()}/announce", torrent = Path.Combine(given, "pack.torrent"), second = Path.Combine(given, "second.torrent"), links = Path.Combine(given, "set.meta4");
        WriteMultiFileTorrent(torrent, tracker, "pack", [("a.bin", 16384), ("b.bin", 32768), ("c.bin", 16384)]);
        WriteMultiFileTorrent(second, tracker, "second", [("a.bin", 16384), ("b.bin", 32768)]);
        web.ListTorrent = File.ReadAllBytes(torrent);
        string one = web.At("/programs/plain.bin"), pack = web.At("/lists/pack.torrent");
        File.WriteAllText(links, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <metalink xmlns="urn:ietf:params:xml:ns:metalink">
              <file name="french.bin"><size>{web.Data.Length}</size><language>fr</language><url>{web.At("/programs/french.bin")}</url></file>
              <file name="plain.bin"><size>{web.Data.Length}</size><language>en</language><url>{one}</url></file>
              <file name="a.bin"><size>16384</size><language>en</language><metaurl mediatype="torrent" name="pack/a.bin">{pack}</metaurl></file>
              <file name="b.bin"><size>32768</size><language>en</language><metaurl mediatype="torrent" name="pack/b.bin">{pack}</metaurl></file>
            </metalink>
            """);
        int reviews = 0;
        DownloadChangeWindow shown = null;
        string[] rights = [];
        DownloadChangeWindow.ShownForVerification = w => { (reviews, shown, rights) = (reviews + 1, w, [.. w.RightsForVerification]); return Task.CompletedTask; };
        try
        {
            // --- PROG-14, PROG-27: what is found, and nothing new for a request without the word ---
            var old = await Ask(new { protocol = 1, request = "find", file = torrent });
            var can = await Ask(new { protocol = 1, request = "capabilities" });
            int before = await Count();
            var found = await Find(torrent);
            var link = found.Say["links"]?[0];
            string session = Of(found.Say, "session"), source = link?["source"]?.ToString();
            check(old.Exit == 2 && can.Say["can"]!.AsArray().Any(c => (string)c == "full") && found.Exit == 0 && (string)link?["kind"] == "torrent" && (bool)link["can_take"] && source?.Length == 32
                && string.Join("; ", link["files"]!.AsArray().Select(f => $"{f["number"]} {Path.GetFileName((string)f["path"])} {f["size"]}")) == "1 a.bin 16384; 2 b.bin 32768; 3 c.bin 16384" && await Count() == before,
                "PROG-14, PROG-27 a torrent file is found with its files and their numbers, and an old request does not know the member: " + found.Say.ToJsonString());

            // --- PROG-15, PROG-23: two of the three files, with the owner's word for the upload ---
            var never = await Ask(new { protocol = 1, request = "submit", full = true, program = Who(), key = "t-1", folder = staging, session, take = new[] { new { source, files = new[] { 2 } } }, review = "never" });
            var closed = await Ask(Take("t-1", session, (source, [2])));
            check(Of(never.Say, "state") == "needs_owner" && Of(closed.Say, "state") == "declined" && reviews == 1 && await Count() == before && shown.RowsForVerification.Any(r => r.StartsWith("May upload: ", StringComparison.Ordinal))
                && shown.RowsForVerification.Any(r => r.EndsWith("b.bin", StringComparison.Ordinal)) && !shown.RowsForVerification.Any(r => r.EndsWith("a.bin", StringComparison.Ordinal)) && rights.SequenceEqual(["hidden"]),
                "PROG-15, PROG-23 the review names the chosen file and that it may upload; closed, nothing is added: " + string.Join(" | ", shown?.RowsForVerification ?? []));
            var none = await Ask(Take("t-1", session, (source, [])));
            var wrong = await Ask(Take("t-1", session, (source, [4])));
            check(Of(none.Say, "reason") == "nothing_chosen" && Of(wrong.Say, "reason") == "not_in_list" && reviews == 1, $"PROG-15 no file and a file that is not there are refused before anyone is asked: {none.Say.ToJsonString()} {wrong.Say.ToJsonString()}");
            // #614: that also holds for a torrent behind a link, whose files only opening it tells.
            var away = await Ask(new { protocol = 1, request = "find", full = true, links = new[] { pack } });
            var blind = await Ask(new { protocol = 1, request = "submit", full = true, program = Who(), key = "t-0", folder = staging, torrents = "start", session = Of(away.Say, "session"), take = new[] { new { source = away.Say["links"]?[0]?["source"]?.ToString() } } });
            check(away.Exit == 0 && Of(blind.Say, "reason") == "nothing_chosen" && reviews == 1 && await Count() == before, "PROG-15 a linked torrent that is taken without its files is refused, not fetched whole: " + blind.Say.ToJsonString());
            DownloadChangeWindow.ShownForVerification = w => { reviews++; shown = w; w.AllowForVerification(); return w.ApplyForVerification(); };
            var first = await Ask(Take("t-1", session, (source, [2])));
            key = first.Say["program"]?["key"]?.ToString();
            string gid = (await client.ListAllAsync())?.FirstOrDefault(i => i.Name.Contains("pack", StringComparison.Ordinal))?.Gid;
            var inside = gid == null ? [] : await client.GetFilesAsync(gid);
            check(first.Exit == 0 && key != null && reviews == 2 && list.List() is [{ Rights: { TorBox: false, Upload: false, All: false } }] && Numbers(first.Say) == "2" && string.Join(",", inside.Where(f => f.Selected).Select(f => f.Index)) == "2",
                $"PROG-15, PROG-23 only the chosen file of the torrent is fetched, and allowing the program gives it no right by itself: {string.Join(",", inside.Where(f => f.Selected).Select(f => f.Index))} {first.Say.ToJsonString()}");

            // --- "A repeated key": the session is gone, the service restarted ---
            // Only its own rows: finished ones of the parts before leave the list with a restart.
            async Task<int> Own() => (await client.ListAllAsync())?.Count(i => i.Dir?.TrimEnd('\\').StartsWith(staging, StringComparison.OrdinalIgnoreCase) == true) ?? -1;
            int rows = await Own(), asked = reviews;
            var again = await Ask(Take("t-1", session, (source, [2])));
            await client.StopAsync(); await client.StartAsync();
            var after = await Ask(Take("t-1", session, (source, [2])));
            var other = await Ask(Take("t-1", session, (source, [1])));
            var late = await Ask(Take("t-9", session, (source, [1])));
            int left = await Own();
            check(rows == 1 && Of(again.Say, "repeated") == "true" && Id(again.Say) == Id(first.Say) && after.Exit == 0 && Id(after.Say) == Id(first.Say) && Numbers(after.Say) == "2" && Files(after.Say).All(f => (string)f["state"] is "waiting" or "downloading")
                && Of(other.Say, "reason") == "key_used" && Of(late.Say, "reason") is "session_expired" or "declined" && reviews <= asked + 1 && left == rows,
                $"PROG-15 the same request is the same submission without its session and after a restart, another file under that key is refused, a new one needs a new list: {rows} then {left}, {reviews - asked} reviews; {Of(again.Say, "repeated")}; {Of(other.Say, "reason")}; {after.Say.ToJsonString()} {late.Say.ToJsonString()}");
            bool still = gid != null && (await client.GetFilesAsync(gid)).Where(f => f.Selected).Select(f => f.Index).SequenceEqual([2]);
            check(still, "PROG-15 the choice holds after a restart");

            // --- #636: the same files chosen by the download, in a change of the list and in Details: the submission says what is fetched ---
            async Task<string> Fetched() => string.Join(",", (await client.GetFilesAsync(gid)).Where(f => f.Selected).Select(f => f.Index));
            async Task<string> Open() => string.Join(",", Files((await Status(Id(first.Say))).Say).Where(f => (string)f["state"] != "cancelled").Select(f => (int)f["file"]).Order());
            var by = await Ask(new { protocol = 1, request = "change", full = true, program = Who(), downloads = new[] { gid }, files = new[] { 1, 3 } });
            // A running one stops and starts again for it, by itself.
            async Task<bool> Has(string which) => await WaitUntilAsync(async () => await Fetched() == which && await Open() == which && (await client.ListAllAsync())?.FirstOrDefault(i => i.Gid == gid)?.Status is "active" or "waiting", TimeSpan.FromSeconds(20));
            bool goes = await Has("1,3");
            string listed = $"{await Fetched()} {await Open()}";
            await client.StopAsync(); await client.StartAsync();
            string kept = $"{await Fetched()} {await Open()}";
            // The page needs a UI thread: the MCP review's own.
            string message = (await McpReview.Show(async _ =>
            {
                var panel = new PerformancePanel { DownloadsClientInstance = client };
                panel.BuildDownloadsForVerification();
                await panel.RefreshDownloadsAsync();
                panel.DownloadsListForVerification.SelectedItem = panel.DownloadsListForVerification.Items.OfType<DownloadRow>().FirstOrDefault(r => r.Gid == gid);
                panel.OpenDetailsForVerification();
                panel.SelectDetailsTabForVerification(1);
                await panel.RefreshDownloadDetailsAsync();
                foreach (var f in panel.DetailsFilesForVerification) f.Selected = f.Index is 1 or 2;
                await panel.ApplyDetailsFilesAsync();
                string said = panel.DownloadsMessageForVerification;
                panel.CloseDetailsForVerification();
                return said;
            }, CancellationToken.None)).Result;
            goes &= await Has("1,2");
            string details = $"{await Fetched()} {await Open()}";
            check(by.Exit == 0 && goes && listed == "1,3 1,3" && kept == listed && details == "1,2 1,2",
                $"PROG-15, PROG-19 files chosen by the download's id and in Details are those the submission has open, also after a restart: {listed}; {kept}; {details} {message} {by.Say.ToJsonString()}");

            // --- the file itself ---
            asked = reviews;
            var direct = await Ask(Whole("t-2", second));
            File.Delete(second);
            var gone = await Ask(Whole("t-2", second));
            WriteMultiFileTorrent(second, tracker, "third", [("x.bin", 16384)]);
            var changed = await Ask(Whole("t-2", second));
            check(direct.Exit == 0 && Numbers(direct.Say) == "1,2" && reviews == asked + 1 && Id(gone.Say) == Id(direct.Say) && Of(changed.Say, "reason") == "key_used",
                $"PROG-15 a torrent file without a choice is taken whole; deleted it is still known by its path, and other content under it is another request: {direct.Say.ToJsonString()} {gone.Say.ToJsonString()} {changed.Say.ToJsonString()}");
            string twoId = Id(direct.Say);
            var less = await Ask(new { protocol = 1, request = "cancel", full = true, program = Who(), submission = twoId, files = new[] { 1 } });
            check(less.Exit == 0 && await WaitUntilAsync(async () => Files((await Status(twoId)).Say) is [{ } a, { } b] && (string)a["state"] == "cancelled" && (string)b["state"] is "waiting" or "downloading", TimeSpan.FromSeconds(20)),
                "PROG-07 one file of a torrent is taken out and the other goes on: " + less.Say.ToJsonString());

            // --- a link list: one file in another language, one plain file, two files of one torrent ---
            await client.ChangeGlobalOptionAsync(new() { ["metalink-language"] = "en" });
            var set = await Find(links);
            var lead = set.Say["links"]?[0];
            string from = lead?["source"]?.ToString();
            var numbers = lead?["files"]?.AsArray().ToDictionary(f => Path.GetFileName((string)f["path"]), f => (int)f["number"]) ?? [];
            check(numbers.Count == 3 && !numbers.ContainsKey("french.bin"), "PROG-14 a link list shows the files the engine would take: " + set.Say.ToJsonString());
            asked = reviews;
            var plain = await Ask(Take("m-1", Of(set.Say, "session"), (from, [numbers["plain.bin"]])));
            bool whole = await WaitUntilAsync(async () => (await Status(Id(plain.Say))).Say["submission"]?["state"]?.ToString() == "complete", TimeSpan.FromSeconds(30));
            string there = Files((await Status(Id(plain.Say))).Say).FirstOrDefault()?["path"]?.ToString();
            check(plain.Exit == 0 && reviews == asked && whole && File.Exists(there) && File.ReadAllBytes(there).AsSpan().SequenceEqual(web.Data) && Path.GetFileName(there) == "plain.bin",
                "PROG-15 of a link list the file that was shown is the one on the disk, without a review where nothing uploads: " + plain.Say.ToJsonString());
            DownloadChangeWindow.ShownForVerification = w => { reviews++; shown = w; w.Close(); return Task.CompletedTask; };
            before = await Count();
            set = await Find(links);
            var ask = await Ask(Take("m-2", Of(set.Say, "session"), (from, [numbers["b.bin"]])));
            check(Of(ask.Say, "state") == "declined" && reviews == asked + 1 && await Count() == before && shown.RowsForVerification.Any(r => r.Contains("Why Pathweft asks: A torrent", StringComparison.Ordinal)),
                "PROG-17, PROG-23 a file of a link list that comes only as a torrent waits for the owner's word: " + ask.Say.ToJsonString());
            list.SetRights(list.List()[0].Id, r => r with { Upload = true });
            var may = await Ask(Take("m-2", Of(set.Say, "session"), (from, [numbers["b.bin"]])));
            string mayId = Id(may.Say);
            check(may.Exit == 0 && reviews == asked + 1 && Files(may.Say).Count == 1 && await WaitUntilAsync(async () => Files((await Status(mayId)).Say) is [{ } f] && (string)f["state"] is "waiting" or "downloading", TimeSpan.FromSeconds(20)),
                "PROG-23 with the right to upload it is taken without a review, as one file: " + may.Say.ToJsonString());
            // Its description came and names the file with the torrent's folder in front, as aria2 does.
            // It is the torrent t-1 still runs, whose tracker never answers: it joins that download, and goes on when t-1 is cancelled.
            JsonNode runs = null, holds = null;
            async Task<int> Packs() => (await client.ListAllAsync())?.Count(i => i.Gid == gid || i.Dir?.TrimEnd('\\').StartsWith(staging, StringComparison.OrdinalIgnoreCase) == true && i.Name.Contains("pack", StringComparison.Ordinal)) ?? -1;
            async Task<string> Rows() => $"{await Packs()} rows of it, the running one {gid}, chosen there {string.Join(",", (await client.GetFilesAsync(gid)).Where(f => f.Selected).Select(f => f.Index))}";
            check(await WaitUntilAsync(async () => (string)(runs = Files((await Status(mayId)).Say).FirstOrDefault())?["state"] == "downloading" && (string)runs["download"] == gid
                && (string)(holds = (await Status(Id(first.Say))).Say["submission"])?["state"] == "downloading", TimeSpan.FromSeconds(20)) && await Packs() == 1,
                $"TORR-01, TORR-08 a file of a torrent in a link list joins the running download of that torrent: {await Rows()}; {runs?.ToJsonString()} beside {holds?.ToJsonString()}");
            var free = await Ask(new { protocol = 1, request = "cancel", full = true, program = Who(), submission = Id(first.Say) });
            check(free.Exit == 0 && await Packs() == 1 && (await client.GetFilesAsync(gid)).Any(f => f.Index == 2 && f.Selected) && (string)(runs = Files((await Status(mayId)).Say).FirstOrDefault())?["state"] == "downloading",
                $"TORR-08 the file of the link list goes on when the other submission of that torrent is cancelled: {await Rows()}; {runs?.ToJsonString()} after {free.Say.ToJsonString()}");
            var ended = await Ask(new { protocol = 1, request = "cancel", full = true, program = Who(), submission = mayId });
            check(ended.Exit == 0 && await WaitUntilAsync(async () => (await Status(mayId)).Say["submission"]?["state"]?.ToString() == "cancelled", TimeSpan.FromSeconds(20)), "PROG-07 cancel ends a torrent of a link list: " + ended.Say.ToJsonString());
        }
        finally
        {
            DownloadChangeWindow.ShownForVerification = null;
            await client.ChangeGlobalOptionAsync(new() { ["metalink-language"] = "" });
            foreach (var p in list.List()) list.Remove(p.Id);
            // One that stays would hold the only place of the parts after this one.
            foreach (var i in (await client.ListAllAsync() ?? []).Where(i => i.Dir?.TrimEnd('\\').StartsWith(staging, StringComparison.OrdinalIgnoreCase) == true)) await client.RemoveAndDeleteAsync(i.Gid, true);
        }
    }
}
#endif
