#if DEBUG
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

// docs/DOWNLOADS-TORRENTS.md, TORR-01, TORR-02 and TORR-06 for programs and agents: a torrent once in the list, its files by ids of their own.
internal static partial class DownloadsVerification
{
    static async Task RunTorrentFilesAsync(DownloadsClient client, string profile, Action<bool, string> check)
    {
        string outDir = Path.Combine(profile, "torrent-files"), torrent = Path.Combine(profile, "once.torrent");
        Directory.CreateDirectory(outDir);
        // Its tracker never answers, so nothing of it ends by itself.
        WriteMultiFileTorrent(torrent, $"http://127.0.0.1:{FreePort()}/announce", "once", [("a.bin", 16384), ("b.bin", 32768), ("c.bin", 16384)]);
        var me = new ProgramCaller(client, outDir);
        string gid = null;
        string[] before = [.. (await client.ListAllAsync() ?? []).Select(i => i.Gid)];
        try
        {
            me.Rights(r => r with { All = true });
            me.Apply();
            var added = await ToolAsync("download_add", new { torrent, folder = outDir });
            gid = added.GetProperty("after").GetProperty("ids").EnumerateArray().Select(i => i.GetString()).FirstOrDefault();
            check(gid is { Length: > 0 } && added.GetProperty("after").GetProperty("joined").GetArrayLength() == 0, "TORR-01 an agent's first add of a torrent joins nothing: " + added);
            if (gid == null) return;
            await JoinedAsync(client, me, torrent, outDir, gid, check);
            await ReadAsync(me, gid, check);
            await ChangedAsync(me, gid, check);
            await RankedAsync(client, me, torrent, outDir, gid, check);
            await RemovedAsync(client, me, gid, check);
        }
        finally
        {
            me.Remove();
            // Also a second one of the torrent, which a failed check leaves: it would hold a place in the queue of the checks that follow.
            foreach (var left in (await client.ListAllAsync() ?? []).Where(i => !before.Contains(i.Gid)).ToArray()) await client.RemoveAndDeleteAsync(left.Gid, true);
            File.Delete(torrent);
        }
    }

    /// The states of its files in the list, as "1:active,2:paused".
    static async Task<string> FileStatesAsync(ProgramCaller me, string gid) =>
        string.Join(",", ((await me.Ask("list")).List("downloads").FirstOrDefault(r => (string)r["id"] == gid)?["torrent_files"] as JsonArray ?? []).Select(f => ((string)f["id"])!.Split('#')[1] + ":" + (string)f["state"]));

    /// The numbers of its files in the list.
    static async Task<string> FileNumbersAsync(ProgramCaller me, string gid) => string.Join(",", (await FileStatesAsync(me, gid)).Split(',').Select(f => f.Split(':')[0]));

    static async Task JoinedAsync(DownloadsClient client, ProgramCaller me, string torrent, string outDir, string gid, Action<bool, string> check)
    {
        var some = await me.Ask("change", new() { ["downloads"] = new JsonArray(gid), ["files"] = new JsonArray(1, 2) });
        bool two = await WaitUntilAsync(async () => await FileNumbersAsync(me, gid) == "1,2", TimeSpan.FromSeconds(20));
        int before = (await client.ListAllAsync())?.Count ?? -1;
        var more = await ToolAsync("download_add", new { torrent, folder = outDir });
        var joined = more.GetProperty("after").GetProperty("joined").EnumerateArray().ToArray();
        bool three = await WaitUntilAsync(async () => await FileNumbersAsync(me, gid) == "1,2,3", TimeSpan.FromSeconds(20));
        check(some.Fine && two && three && (await client.ListAllAsync())?.Count == before && me.Rows.Contains("1 file added, 2 there before", StringComparison.Ordinal)
            && joined is [{ } j] && j.GetProperty("id").GetString() == gid && j.GetProperty("files_added").GetInt32() == 1 && j.GetProperty("files_there").GetInt32() == 2,
            $"TORR-02 a torrent that is in the list gets the file it lacks, and the review and the answer say so: {some.Text} {me.Rows} {more}");
        var same = await ToolAsync("download_add", new { torrent, folder = outDir });
        check((await client.ListAllAsync())?.Count == before && me.Rows.Contains("nothing new, 3 files there", StringComparison.Ordinal), $"TORR-02 the same torrent once more adds nothing: {me.Rows} {same}");
    }

    static async Task ReadAsync(ProgramCaller me, string gid, Action<bool, string> check)
    {
        // The fields as 1.1.297 gave them: `files` is a number in the program's list and paths in download_status.
        var list = await me.Ask("list");
        var rows = list.List("downloads").Where(r => (string)r["id"] == gid).ToArray();
        var files = rows.FirstOrDefault()?["torrent_files"] as JsonArray ?? [];
        check(rows.Length == 1 && (int)rows[0]["files"] == 3 && rows[0]["name"] != null && rows[0]["state"] != null && rows[0]["folder"] != null && files.Count == 3
            && files.All(f => f["name"] != null && f["folder"] != null && f["size"] != null && f["done"] != null && f["state"] != null) && (long)files[1]!["size"] == 32768,
            "TORR-01, TORR-06 the list has the torrent once with its files, and the fields an older program reads: " + rows.FirstOrDefault()?.ToJsonString());
        var tool = (await ToolAsync("downloads_list", new { })).GetProperty("rows").EnumerateArray().Where(r => r.GetProperty("id").GetString() == gid).ToArray();
        check(tool.Length == 1 && tool[0].GetProperty("size").GetInt64() == 65536 && tool[0].GetProperty("files").EnumerateArray().Select(f => f.GetProperty("id").GetString()).SequenceEqual([$"{gid}#1", $"{gid}#2", $"{gid}#3"]),
            "TORR-01 downloads_list has it once with the ids of its files: " + string.Join(" ", tool));
        var all = await ToolAsync("download_status", new { id = gid });
        var one = await ToolAsync("download_status", new { id = gid + "#2" });
        check(all.GetProperty("files").EnumerateArray().Count(f => f.ValueKind == JsonValueKind.String) == 3 && all.GetProperty("torrent_files").GetArrayLength() == 3
            && one.GetProperty("id").GetString() == gid + "#2" && one.GetProperty("size").GetInt64() == 32768 && one.GetProperty("files").EnumerateArray().Single().GetString()!.EndsWith("b.bin", StringComparison.Ordinal),
            $"TORR-06 download_status reads the whole torrent or one file: {all} {one}");
        var details = await me.Ask("details", new() { ["downloads"] = new JsonArray(gid + "#2") });
        var whole = await me.Ask("details", new() { ["downloads"] = new JsonArray(gid) });
        check(details.Fine && details.List("downloads") is [{ } d] && (string)d["id"] == gid + "#2" && (string)d["torrent_id"] == gid && whole.Fine && whole.List("downloads") is [{ } w] && w["file_list"] is JsonArray { Count: 3 },
            $"TORR-06 details of a file and of the whole torrent: {details.Text} {Limit(whole.Text, 600)}");

        // A number that is not there: the answer says which files there are.
        static bool Names(string text) => text != null && text.Contains("no chosen file 9", StringComparison.Ordinal) && text.Contains("1 (", StringComparison.Ordinal) && text.Contains("c.bin", StringComparison.Ordinal);
        var unknown = await me.Ask("pause", new() { ["downloads"] = new JsonArray(gid + "#9") });
        check(unknown.Of("reason") == "unknown_download" && Names(unknown.Of("message")), "TORR-06 an unknown file number is refused and the files are named: " + unknown.Text);
        foreach (string name in new[] { "download_status", "download_pause", "download_resume", "download_remove" })
        {
            string said = await RefusedAsync(name, new { id = gid + "#9" });
            check(Names(said), $"TORR-06 {name} names the files that are there: {said}");
        }
        var change = await me.Ask("change", new() { ["downloads"] = new JsonArray(gid + "#1"), ["queue"] = "top" });
        string limit = await RefusedAsync("downloads_set_limits", new { id = gid + "#1", max_download_kbps = 5 });
        check(change.Of("reason") == "whole_torrent" && change.Of("message")!.Contains(gid, StringComparison.Ordinal) && limit?.Contains(gid, StringComparison.Ordinal) == true, $"TORR-06 what belongs to the whole torrent is refused for a file: {change.Text} {limit}");
    }

    static async Task<string> RefusedAsync(string tool, object args)
    {
        try { return "it was not refused: " + await ToolAsync(tool, args); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { return ex.Message; }
    }

    static async Task ChangedAsync(ProgramCaller me, string gid, Action<bool, string> check)
    {
        async Task<bool> Are(Func<string, bool> two, Func<string, bool> others) => await WaitUntilAsync(async () =>
            (await FileStatesAsync(me, gid)).Split(',').Select(f => f.Split(':')).ToArray() is { Length: 3 } all && all.All(x => x[0] == "2" ? two(x[1]) : others(x[1])), TimeSpan.FromSeconds(20));
        static bool Paused(string state) => state == "paused";
        static bool Goes(string state) => state is "active" or "waiting";

        int was = me.Reviews;
        var pause = await ToolAsync("download_pause", new { id = gid + "#2" });
        bool paused = await Are(Paused, Goes);
        var resume = await ToolAsync("download_resume", new { id = gid + "#2" });
        bool resumed = await Are(Goes, Goes);
        check(paused && resumed && me.Reviews == was + 2 && me.Rows.Contains(gid + "#2", StringComparison.Ordinal), $"TORR-06 an agent pauses and resumes one file after Apply, and the others go on: {pause} {resume} {await FileStatesAsync(me, gid)}");
        var file = await me.Ask("pause", new() { ["downloads"] = new JsonArray(gid + "#2") });
        paused = await Are(Paused, Goes);
        var back = await me.Ask("resume", new() { ["downloads"] = new JsonArray(gid + "#2") });
        resumed = await Are(Goes, Goes);
        check(file.Fine && paused && back.Fine && resumed && file.List("downloads") is [{ } row] && (string)row["id"] == gid + "#2", $"TORR-06 --downloads pauses and resumes one file: {file.Text} {back.Text}");

        async Task<bool> Whole(string state) => await WaitUntilAsync(async () => (await me.Ask("list")).List("downloads").FirstOrDefault(r => (string)r["id"] == gid)?["state"]?.ToString() is { } s && (state == "paused" ? s == state : s != "paused"), TimeSpan.FromSeconds(20));
        var stop = await me.Ask("pause", new() { ["downloads"] = new JsonArray(gid) });
        bool stopped = await Whole("paused");
        var go = await me.Ask("resume", new() { ["downloads"] = new JsonArray(gid) });
        bool goes = await Whole("active");
        var stopTool = await ToolAsync("download_pause", new { id = gid });
        stopped &= await Whole("paused");
        var goTool = await ToolAsync("download_resume", new { id = gid });
        goes &= await Whole("active");
        check(stop.Fine && go.Fine && stopped && goes, $"TORR-06 the plain id pauses and resumes the whole torrent: {stop.Text} {go.Text} {stopTool} {goTool}");
    }

    static async Task RankedAsync(DownloadsClient client, ProgramCaller me, string torrent, string outDir, string gid, Action<bool, string> check)
    {
        static string Ranks(IEnumerable<JsonNode> files) => string.Join(",", files.Select(f => (string)f["priority"]));
        var submitted = await me.Ask("submit", new() { ["key"] = "ranks", ["folder"] = outDir, ["file"] = torrent });
        string id = (string)submitted.Say["submission"]?["id"];
        async Task<string> Its() => Ranks((await me.Ask("status", new() { ["submission"] = id })).Say["submission"]?["files"] as JsonArray ?? []);
        async Task<string> Listed() => Ranks((await me.Ask("list")).List("downloads").FirstOrDefault(r => (string)r["id"] == gid)?["torrent_files"] as JsonArray ?? []);
        bool joined = await WaitUntilAsync(async () => await Its() == "normal,normal,normal", TimeSpan.FromSeconds(20));
        var high = await me.Ask("change", new() { ["submission"] = id, ["files"] = new JsonArray(2), ["priority"] = "high" });
        bool ranked = await WaitUntilAsync(async () => await Its() == "normal,high,normal" && await Listed() == "normal,high,normal", TimeSpan.FromSeconds(20));
        check(submitted.Fine && joined && high.Fine && ranked, $"TORR-06, PROG-19 a program sets the priority of one file of its submission: {submitted.Text} {high.Text} {await Listed()}");
        // The last one who sets it counts.
        var low = await me.Ask("change", new() { ["downloads"] = new JsonArray(gid + "#2"), ["priority"] = "low" });
        ranked = await WaitUntilAsync(async () => await Its() == "normal,low,normal", TimeSpan.FromSeconds(20));
        var details = await me.Ask("details", new() { ["downloads"] = new JsonArray(gid + "#2") });
        check(low.Fine && ranked && details.List("downloads") is [{ } d] && (string)d["priority"] == "low", $"TORR-06, PROG-21 the priority by the id of a file: {low.Text} {details.Text}");

        string alone = await client.AddUriAsync($"http://127.0.0.1:{FreePort()}/alone.bin", new() { ["dir"] = outDir, ["pause"] = "true" });
        var none = await me.Ask("change", new() { ["downloads"] = new JsonArray(alone), ["priority"] = "high" });
        var wrong = await me.Ask("change", new() { ["submission"] = id, ["priority"] = "highest" });
        await client.RemoveAndDeleteAsync(alone, true);
        check(none.List("errors") is [{ } e] && ((string)e["message"])!.Contains("inside a torrent", StringComparison.Ordinal) && wrong.Exit == 2, $"TORR-06 a download of its own has no such priority, and another word is refused: {none.Text} {wrong.Text}");
        var cancel = await me.Ask("cancel", new() { ["submission"] = id });
        check(cancel.Fine && await FileNumbersAsync(me, gid) == "1,2,3", "TORR-08 the end of the submission leaves the files the owner has: " + cancel.Text);
    }

    static async Task RemovedAsync(DownloadsClient client, ProgramCaller me, string gid, Action<bool, string> check)
    {
        me.Close();
        int was = me.Reviews;
        var declined = await ToolAsync("download_remove", new { id = gid + "#3" });
        bool stays = await FileNumbersAsync(me, gid) == "1,2,3";
        me.Apply();
        var removed = await ToolAsync("download_remove", new { id = gid + "#3" });
        check(declined.GetProperty("state").GetString() == "Declined" && stays && me.Reviews == was + 2 && await WaitUntilAsync(async () => await FileNumbersAsync(me, gid) == "1,2", TimeSpan.FromSeconds(20)),
            $"TORR-06 an agent removes one file only after Apply: {declined} {removed}");
        var cancel = await me.Ask("cancel", new() { ["downloads"] = new JsonArray(gid + "#2") });
        check(cancel.Fine && await WaitUntilAsync(async () => await FileNumbersAsync(me, gid) == "1", TimeSpan.FromSeconds(20)), "TORR-06 --downloads cancels one file and the torrent goes on: " + cancel.Text);
        var end = await me.Ask("cancel", new() { ["downloads"] = new JsonArray(gid) });
        check(end.Fine && await GoneAsync(client, gid), "TORR-06 the plain id cancels the whole torrent: " + end.Text);
    }
}
#endif
