#if DEBUG
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;

namespace FileExplorer;

// docs/DOWNLOADS-TORRENTS.md, TORR-04, TORR-06, TORR-10: what counts, names and acts on downloads takes a torrent as one, as its row does.
internal static partial class DownloadsVerification
{
    static void CheckSetsCounted(Action<bool, string> check)
    {
        var set = new DownloadSet("7", "Box", "ff");
        DownloadItem Fetched(string gid, string path, string status) => TreePlain(gid, "x.bin", 100) with { Status = status, DownloadSpeed = status == "active" ? 1024 : 0, ErrorMessage = status == "error" ? "Refused" : "", Set = set, SetPath = path };
        var failed = new[] { Fetched("0b", "Box/a.bin", "error"), Fetched("0c", "Box/b.bin", "error") };
        var other = TreePlain("p", "first.zip") with { Status = "error", ErrorMessage = "Gone" };
        string line = PerformancePanel.DownloadsLine([.. failed, TreePlain("q", "second.zip")]), waits = PerformancePanel.DownloadsLine([Fetched("0b", "Box/a.bin", "waiting"), Fetched("0c", "Box/b.bin", "waiting")]);
        string[] titles = [DownloadFailureNotices.Title(failed), DownloadFailureNotices.Title([failed[0]]), DownloadFailureNotices.Title([.. failed, other]), DownloadFailureNotices.Title([other])];
        check(line == "1 failed · 1 waiting" && waits == "1 waiting" && titles.SequenceEqual(["2 files of Box failed", "Box\\a.bin failed", "2 downloads failed", "first.zip failed"]),
            $"TORR-10 the card's line and the notice of a failure count a torrent at TorBox once: {line}; {waits}; {string.Join("; ", titles)}");

        var at = DateTimeOffset.UnixEpoch.AddDays(1);
        var told = FinishedDownload.Grouped([new(at, "a.bin", 5, @"D:\Out\Box", "0b") { Set = "torbox:7" }, new(at.AddSeconds(5), "x.zip", 1, @"D:\Out", "h"), new(at.AddSeconds(9), "b.bin", 6, @"D:\Out\Box", "0c") { Set = "torbox:7" }]);
        check(told is [{ Name: "x.zip" }, { Name: "2 files of a torrent", Size: 11 }], "TORR-09, TORR-10 files that TorBox fetched of one torrent are told as one when they finish together: " + string.Join(", ", told.Select(t => t.Name)));
    }

    /// A page and a program on a made-up service: a torrent that had ended, and one that TorBox fetches as two downloads.
    static async Task CheckTreeParityAsync(string dir, Action<bool, string> check)
    {
        CheckSetsCounted(check);
        Directory.CreateDirectory(dir);
        const string old = "00000000000000c1", next = "00000000000000c2", slow = "It is off the list, but its drive does not answer, so it was not deleted: X:\\Set\\b.bin";
        var calls = new List<string>();
        string gid = old;
        bool gone = false;
        object[] recoveryJobs = null;
        int localSpeed = 5, localDone = 2, advancingDone = 0, torrentSpeed = 12;
        var client = new DownloadsClient(dir);
        object File(int n, string name, long done, bool delivered, string error) => new { index = n.ToString(), path = "D:/Out/Set/" + name, name, length = "1000", completedLength = done.ToString(), paused = false, priority = "normal", delivered, error };
        // No hash is told, so that the open row is known by its id alone.
        object Torrent() => new
        {
            gid, status = gid == old ? "error" : "active", dir = "D:/Out", bittorrent = new { info = new { name = "Set" } }, totalLength = "3000", completedLength = (2000 + advancingDone).ToString(), downloadSpeed = torrentSpeed.ToString(), errorMessage = gid == old ? "Disk full" : "",
            files = new[] { 1, 2, 3 }.Select(n => new { index = n.ToString(), path = $"D:/Out/Set/{(char)('a' + n - 1)}.bin", length = "1000", completedLength = n < 3 ? "1000" : "0", selected = "true", uris = Array.Empty<object>() }),
            pathweftFiles = new { count = 3, selectedCount = 3, selected = new[] { File(1, "a.bin", 1000, true, null), File(2, "b.bin", 1000, false, gid == old ? "Disk full" : null), File(3, "c.bin", advancingDone, false, null) }.Where((_, n) => !gone || n != 1).ToArray() },
        };
        object Boxed(string id) => new { gid = id, status = "active", dir = "D:/Out", totalLength = "10", completedLength = localDone.ToString(), downloadSpeed = localSpeed.ToString(), pathweftFiles = new { count = 1, selectedCount = 1, first = new { index = "1", path = $"D:/Out/{id}.bin", length = "10", completedLength = "0", uris = Array.Empty<object>() } } };
        client.RpcReadOverrideForVerification = (method, args) => Task.FromResult<JsonElement?>(method switch
        {
            "aria2.getGlobalStat" => Json(new { downloadSpeed = "10", uploadSpeed = "0", numActive = gid == old ? "2" : "3", numWaiting = "0", numStopped = gid == old ? "1" : "0" }),
            "aria2.tellActive" => Json((object[])[Boxed("00000000000000d1"), Boxed("00000000000000d2"), .. gid == old ? [] : new[] { Torrent() }]),
            "aria2.tellStopped" when gid == old => Json(new[] { Torrent() }),
            "aria2.tellStatus" => Json(Torrent()),
            "aria2.getFiles" => Json(new[] { 1, 2, 3 }.Select(n => new { index = n.ToString(), path = $"D:/Out/Set/{(char)('a' + n - 1)}.bin", length = "1000", completedLength = n < 3 ? "1000" : "0", selected = "true", uris = Array.Empty<object>() })),
            _ => Json(Array.Empty<object>()),
        });
        client.RpcWriteOverrideForVerification = (method, args) => { calls.Add(method + " " + (args.Length > 0 ? args[0] : "")); return Task.FromResult<JsonElement?>(Json("OK")); };
        client.ResolverOverrideForVerification = (method, args) =>
        {
            var sent = Json(args ?? new { });
            string Id() => sent.TryGetProperty("ids", out var many) ? string.Join("+", many.EnumerateArray().Select(i => i.GetString())) : sent.TryGetProperty("id", out var one) ? one.GetString() : "";
            switch (method)
            {
                case "pathweft.jobs":
                    return Task.FromResult(Json(new
                    {
                        jobs = recoveryJobs ?? new object[] { new { id = "job-1", name = "a.bin", state = "waiting", size = "5", dir = "D:/Out" }, new { id = "job-2", name = "b.bin", state = "waiting", size = "5", dir = "D:/Out" } },
                        notes = new { }, torrents = new { },
                        torboxSets = new Dictionary<string, object>
                        {
                            ["9"] = new { name = "Waits", hash = "ee", files = new Dictionary<string, string> { ["job-1"] = "a.bin", ["job-2"] = "b.bin" } },
                            ["8"] = new { name = "Runs", hash = "dd", files = new Dictionary<string, string> { ["00000000000000d1"] = "c.bin", ["00000000000000d2"] = "d.bin" } },
                            ["10"] = new { name = "Recovery", hash = "cc", files = new Dictionary<string, string> { ["job-recovery"] = "partial.bin", ["job-recovery-2"] = "second.bin" } },
                        },
                    }));
                case "pathweft.fileChange":
                    calls.Add($"{sent.GetProperty("action").GetString()} {Id()}");
                    if (sent.GetProperty("action").GetString() == "remove") { gone = true; return Task.FromResult(Json(new { changed = Array.Empty<string>(), errors = new Dictionary<string, string> { [Id()] = slow }, moved = new { } })); }
                    gid = next;
                    return Task.FromResult(Json(new { changed = new[] { next + "#2" }, errors = new { }, moved = new Dictionary<string, string> { [old] = next } }));
                case "pathweft.jobPause": calls.Add($"{(sent.GetProperty("paused").GetBoolean() ? "pause" : "resume")} {Id()}"); break;
                case "pathweft.jobRemove": calls.Add("remove " + Id()); return Task.FromResult(Json(new { removed = true }));
                case "pathweft.captchas":
                case "pathweft.speeds": return Task.FromResult(Json(Array.Empty<object>()));
                case "pathweft.resume": calls.Add("resume " + Id()); break;
            }
            return Task.FromResult(Json(new { id = "", errors = Array.Empty<string>(), waiting = 0, left = Array.Empty<string>(), ids = new { }, held = 0 }));
        };
        client.ServiceProcessRunningForVerification = true;
        client.Enabled = true;
        var (panel, window) = DownloadsPageShown(client);
        var previousMcp = McpTools.McpDownloadsClient;
        McpTools.McpDownloadsClient = client;
        try
        {
            panel.CloseDetailsForVerification();
            var card = new PerformancePanel { DownloadsClientInstance = client };
            await card.RefreshDownloadsCardForVerificationAsync();
            await panel.RefreshDownloadsAsync();
            string there = card.DownloadsCardShownForVerification, here = panel.DownloadsCardShownForVerification;
            check(there.StartsWith("1 downloading / ", StringComparison.Ordinal) && here == there, $"TORR-10 the card counts a torrent that TorBox fetches as one, on its page and elsewhere: {there}; {here}");

            var list = panel.DownloadsListForVerification;
            var rows = panel.DownloadsRowsForVerification;
            DownloadRow Row(string id) => rows.FirstOrDefault(r => r.Gid == id);
            void Choose(params string[] ids) { list.SelectedItems.Clear(); foreach (string id in ids) list.SelectedItems.Add(Row(id)); }
            Choose(old);
            panel.TreeKeyForVerification(Key.Right);
            var bad = Row(old + "#2");
            check(Row(old).ProgressText != "100%" && bad is { StatusText: "Error: Disk full", ProgressText: "99.9%" } && PerformancePanel.ResolveOpenDownloadPath(bad.Item) == null && Row(old + "#1").StatusText == "Complete",
                $"TORR-04 a file that is not whole at its place is not finished and has its error, though all its bytes came: {bad?.ProgressText} {bad?.StatusText}; torrent {Row(old)?.ProgressText} {Row(old)?.StatusText}");
            Choose(old + "#2");
            panel.OpenDetailsForVerification();
            await panel.RefreshDownloadDetailsAsync();
            string before = panel.OverviewStateForVerification;
            panel.SelectDetailsTabForVerification(1);
            await panel.RefreshDownloadDetailsAsync();
            string files = string.Join(", ", panel.DetailsFilesForVerification.Select(f => f.ProgressText));
            check(before == "Error" && files == "100%, 99.9% · Error, 0% · Error", $"TORR-04 Details says so too, also its list of files: {before}; {files}");
            panel.SelectDetailsTabForVerification(0);

            // It goes on as another download.
            await panel.ResumeSelectedForVerificationAsync();
            bool same = ReferenceEquals(bad, Row(next + "#2")) && ReferenceEquals(list.SelectedItem, bad) && list.SelectedItems.Count == 1 && Row(next) is { IsOpen: true } && Row(old) == null;
            check(same && panel.DownloadsDetailsVisibleForVerification && panel.OverviewStateForVerification == "Active" && calls.SequenceEqual([$"resume {old}#2"]),
                $"TORR-06 a file that is tried again under a new id stays selected, its torrent open and Details on it: {same}, {panel.OverviewStateForVerification}; {string.Join(", ", calls)}");
            var advancing = Row(next + "#3");
            string stillProgress = bad.ProgressText;
            check(advancing.ProgressText == "0%", "#1035 the second active file starts without payload bytes");
            advancingDone = 500;
            await panel.RefreshDownloadsAsync();
            Choose(next + "#3");
            await panel.RefreshDownloadDetailsAsync();
            var advancingEntry = new Entry { Name = "c.bin" };
            var stillEntry = new Entry { Name = "b.bin" };
            DownloadProgressWatcher.ApplyItemToEntry(advancingEntry, advancing.Item);
            DownloadProgressWatcher.ApplyItemToEntry(stillEntry, bad.Item);
            check(advancing is { StatusText: "Active", ProgressText: "50%", DownSpeedText: "", EtaText: "" }
                && bad is { StatusText: "Active", DownSpeedText: "", EtaText: "" } && bad.ProgressText == stillProgress
                && panel.OverviewStateForVerification == "Active" && advancingEntry.DownloadTip == "Active (50%)"
                && stillEntry.DownloadTip == $"Active ({stillProgress})",
                "#1035 moving and unchanged torrent files have a neutral status in list, details and file pane, not the torrent's rate");
            var named = (await ToolAsync("download_request", new { request = new { request = "details", downloads = new[] { next + "#2", next + "#3" } } })).GetProperty("downloads");
            bool Neutral(JsonElement file) => file.GetProperty("state").GetString() == "active"
                && file.GetProperty("status").GetString() == "Active" && file.GetProperty("speed").GetInt64() == 0
                && file.GetProperty("seconds_left").ValueKind == JsonValueKind.Null;
            var movingDetails = named.EnumerateArray().Single(f => f.GetProperty("id").GetString() == next + "#3");
            var stillDetails = named.EnumerateArray().Single(f => f.GetProperty("id").GetString() == next + "#2");
            check(Neutral(movingDetails) && Neutral(stillDetails) && movingDetails.GetProperty("done").GetInt64() == 500
                && stillDetails.GetProperty("done").GetInt64() == 999,
                "#1035 shared program/MCP named Details reports both files as Active without attributing the parent rate or ETA");
            Choose(next + "#2");
            panel.CloseDetailsForVerification();
            await panel.DownloadsRemoveSelectedAsync(deleteFiles: true, skipConfirm: true);
            check(Row(next + "#2") == null && panel.DownloadsMessageForVerification == slow, "TORR-06 what the service says of a drive that does not answer is shown as it is: " + panel.DownloadsMessageForVerification);

            // TorBox: the page, then a program.
            Choose("torbox:9", "torbox:8");
            int two = panel.SelectedCountForVerification;
            calls.Clear();
            Choose("torbox:9");
            await panel.PauseSelectedForVerificationAsync();
            await panel.ResumeSelectedForVerificationAsync();
            await panel.DownloadsRemoveSelectedAsync(deleteFiles: false, skipConfirm: true);
            string page = string.Join(", ", calls);
            check(two == 2 && page == "pause job-1, pause job-2, resume job-1+job-2, remove job-1, remove job-2", $"TORR-10 pause, resume and remove of a TorBox row on the page are for all its files ({two} rows selected): {page}");
            var me = new ProgramCaller(client, dir);
            try
            {
                me.Rights(r => r with { All = true });
                me.Close();
                calls.Clear();
                var said = new List<string>();
                foreach (string request in new[] { "pause", "resume", "cancel" })
                    if (await me.Ask(request, new() { ["downloads"] = new JsonArray("torbox:9") }) is { Fine: false } wrong) said.Add(request + ": " + wrong.Text);
                string told = string.Join(", ", calls);
                check(said.Count == 0 && told == page, $"TORR-10 --downloads pauses, resumes and cancels a TorBox row by its id: {told} {string.Join(" ", said)}");
            }
            finally { me.Remove(); }

            // #1031/#1033: the same partial file reports a stale remote rate while its phase changes.
            // End the unrelated local-rate sample; the compact card omits paused counts while bytes are arriving elsewhere.
            localSpeed = torrentSpeed = 0;
            calls.Clear();
            const string job = "job-recovery";
            string reason = new string('x', 240) + " remote service is busy";
            static JsonElement ReadRow(JsonElement response, string key, string id) => response.GetProperty(key).EnumerateArray().Single(r => r.GetProperty("id").GetString() == id);
            static bool HasTiming(JsonElement row, string stateKey, string status, string phase, int seconds) =>
                row.GetProperty(stateKey).GetString() == status && row.GetProperty("phase").GetString() == phase
                && row.GetProperty("tries_again_in").GetInt64() == seconds;
            foreach (var (phase, state, again, status, prefix, summary, chooses) in new[]
            {
                ("remote_fetching", "fetching", 0, "active", "Fetching at TorBox", "fetching at TorBox", (string)null),
                ("remote_wait", "fetching", 0, "active", "Waiting at TorBox", "waiting at TorBox", null),
                ("recheck", "fetching", 41, "active", "Recheck in 41s", "Recheck in 41s", null),
                ("recheck", "waiting", 41, "waiting", "Recheck in 41s", "Recheck in 41s", null),
                ("recheck", "fetching", 12, "active", "Recheck in 12s", "Recheck in 12s", null),
                ("recheck", "fetching", 0, "active", "Recheck due", "Recheck due", null),
                ("retry", "waiting", 35, "waiting", "Retry in 35s", "Retry in 35s", null),
                ("retry", "waiting", 9, "waiting", "Retry in 9s", "Retry in 9s", null),
                ("retry", "waiting", 0, "waiting", "Retry due", "Retry due", null),
                ("retry", "paused", 35, "paused", "Paused", "paused", null),
                ("retry", "paused", 35, "paused", DownloadsClient.ProgramChoiceActivity + " · 1 candidate", "waiting for requesting program", "sub-fixture:0"),
            })
            {
                recoveryJobs = [new { id = job, name = "partial.bin", state, phase, again, note = reason, dir, size = 100, done = 42, speed = 512, chooses }];
                await panel.RefreshDownloadsAsync();
                Choose(job);
                panel.OpenDetailsForVerification();
                await panel.RefreshDownloadDetailsAsync();
                var shown = Row(job);
                string overview = panel.OverviewStateForVerification, cardText = panel.DownloadsCardTextForVerification;
                string shownStatus = $"{prefix} ({reason})";
                string expectedOverview = chooses == null ? shownStatus : shownStatus + " · " + DownloadsClient.ProgramChoiceHelp;
                check(shown.Item.Status == status && shown is { DownSpeedText: "", EtaText: "" }
                    && shown.ProgressText == (chooses == null ? "42%" : "—") && shown.Item.CompletedLength == 42
                    && shown.StatusText == shownStatus && overview == expectedOverview && cardText.Contains(summary, StringComparison.Ordinal)
                    && (chooses == null || shown.Item.ProgramCandidates == 1 && !panel.DetailsFilesAvailableForVerification
                        && !cardText.Contains("waiting for file choice", StringComparison.Ordinal))
                    && !cardText.Contains(reason, StringComparison.Ordinal) && !cardText.Contains("/s", StringComparison.Ordinal)
                    && (state != "paused" || !cardText.Contains("Retry", StringComparison.Ordinal) && !cardText.Contains("Recheck", StringComparison.Ordinal)),
                    $"#1031/#1033 {prefix}: list={shown.StatusText}; details={overview}; summary={cardText}; rate={shown.DownSpeedText}; ETA={shown.EtaText}");
                if (phase == "recheck" && state == "fetching" || phase == "retry" && state == "waiting")
                {
                    var directList = ReadRow(await ToolAsync("downloads_list", new { }), "rows", job);
                    var directStatus = await ToolAsync("download_status", new { id = job });
                    var fullList = ReadRow(await ToolAsync("download_request", new { request = new { request = "list" } }), "downloads", job);
                    var fullDetails = ReadRow(await ToolAsync("download_request", new { request = new { request = "details", downloads = new[] { job } } }), "downloads", job);
                    check(HasTiming(directList, "status", status, phase, again) && HasTiming(directStatus, "status", status, phase, again)
                        && HasTiming(fullList, "state", status, phase, again) && HasTiming(fullDetails, "state", status, phase, again)
                        && fullList.GetProperty("status").GetString().StartsWith(prefix, StringComparison.Ordinal)
                        && fullDetails.GetProperty("status").GetString().StartsWith(prefix, StringComparison.Ordinal),
                        $"#1034 {prefix} is exposed by direct MCP tools and full list/details without changing machine state");
                }
            }
            recoveryJobs = [new { id = job, name = "partial.bin", state = "fetching", phase = "recheck", again = 0, note = reason, dir },
                new { id = "job-recovery-2", name = "second.bin", state = "waiting", phase = "retry", again = 24, note = reason, dir }];
            var groupList = ReadRow(await ToolAsync("downloads_list", new { }), "rows", "torbox:10");
            var groupStatus = await ToolAsync("download_status", new { id = "torbox:10" });
            check(HasTiming(groupList, "status", "active", "recheck", 0) && HasTiming(groupStatus, "status", "active", "recheck", 0)
                && HasTiming(ReadRow(groupList, "files", "job-recovery-2"), "state", "waiting", "retry", 24)
                && HasTiming(ReadRow(groupStatus, "torrent_files", "job-recovery-2"), "state", "waiting", "retry", 24),
                "#1034 grouped list and status keep separate member timers while reporting the row's due recheck");
            // The grouped row must not announce a stall or count the remote speed as local traffic.
            await panel.RefreshDownloadsAsync();
            var waiting = Row("torbox:8");
            check(waiting is { StatusText: "Waiting for data", EtaText: "", DownSpeedText: "" } && waiting.Item.Status == "active"
                && panel.DownloadsCardTextForVerification.Contains("waiting for data", StringComparison.Ordinal), "#1031 a zero rate is not a failed or stalled local transfer");
            localSpeed = 4;
            localDone = 3;
            await panel.RefreshDownloadsAsync();
            var receiving = Row("torbox:8");
            check(ReferenceEquals(waiting, receiving) && receiving is { StatusText: "Downloading", ProgressText: "30%", EtaText.Length: > 0, DownSpeedText.Length: > 0 }
                && panel.DownloadsCardTextForVerification.Contains("/s", StringComparison.Ordinal) && calls.Count == 0,
                "#1031 resumed payload changes the existing row and card without a UI retry");
        }
        finally { McpTools.McpDownloadsClient = previousMcp; window.Close(); }
        await CheckMixedDeleteAsync(Path.Combine(dir, "mixed"), check);
    }

    /// #1011: a program cancels its submission with the files; of its torrent one file was there before and stays. The numbers of the
    /// submission are not those of the torrent.
    static async Task CheckMixedDeleteAsync(string dir, Action<bool, string> check)
    {
        Directory.CreateDirectory(dir);
        const string gid = "00000000000000e1";
        string At(string name) => Path.Combine(dir, "Set", name);
        var calls = new List<string>();
        var states = new Dictionary<int, (string State, string Error)> { [1] = ("complete", null), [2] = ("complete", null) };
        var client = new DownloadsClient(dir);
        var me = new ProgramCaller(client, dir);
        object Answer() => new
        {
            submission = new { id = "s1", program = me.Id, name = "Lister", folder = dir, files = states.Select(s => new { number = s.Key, name = s.Key == 1 ? "c.bin" : "a.bin", source = "s", state = s.Value.State, error = s.Value.Error, size = 10, done = 10, path = At(s.Key == 1 ? "c.bin" : "a.bin") }).ToArray() },
            errors = Array.Empty<object>(),
        };
        client.RpcReadOverrideForVerification = (method, args) => Task.FromResult<JsonElement?>(method == "aria2.tellStatus"
            ? Json(new { gid, status = "complete", dir, infoHash = TreeHash, bittorrent = new { info = new { name = "Set" } }, totalLength = "20", completedLength = "20" }) : Json(Array.Empty<object>()));
        client.RpcWriteOverrideForVerification = (method, args) => { calls.Add(method); return Task.FromResult<JsonElement?>(Json("OK")); };
        client.ResolverOverrideForVerification = (method, args) =>
        {
            var sent = Json(args ?? new { });
            switch (method)
            {
                case "pathweft.programDownloads":
                    return Task.FromResult(Json(new { downloads = new[] { new { number = 1, id = gid, whole = true, shared = false, with = Array.Empty<int>(), file = 3 }, new { number = 2, id = gid, whole = true, shared = false, with = Array.Empty<int>(), file = 1 } }, own = new[] { gid }, shared = Array.Empty<string>() }));
                case "pathweft.fileChange":
                    calls.Add("remove " + sent.GetProperty("ids")[0].GetString());
                    return Task.FromResult(Json(new
                    {
                        changed = new[] { gid }, errors = new { }, moved = new { }, deleted = new[] { At("c.bin"), At("c.bin") + ".aria2" }, kept = new[] { new { path = At("a.bin"), reason = "it is not proven to be this download's own file" } },
                        files = new object[] { new { number = 1, deleted = false, path = At("a.bin"), reason = "it is not proven to be this download's own file" }, new { number = 3, deleted = true, path = At("c.bin") } },
                    }));
                case "pathweft.programDeleted":
                    int[] of = [.. sent.GetProperty("files").EnumerateArray().Select(n => n.GetInt32())];
                    bool kept = sent.GetProperty("kept").GetBoolean();
                    calls.Add($"{(kept ? "kept" : "deleted")} {string.Join("+", of)}");
                    if (!kept) foreach (int n in of) states[n] = ("cancelled", "Its files were deleted");
                    break;
                case "pathweft.jobs": return Task.FromResult(Json(new { jobs = Array.Empty<object>(), notes = new { }, torrents = new { } }));
            }
            return Task.FromResult(Json(Answer()));
        };
        client.ServiceProcessRunningForVerification = true;
        client.Enabled = true;
        try
        {
            me.Rights(r => r with { All = true });
            me.Apply();
            var said = await me.Ask("cancel", new() { ["submission"] = "s1", ["delete_files"] = true });
            string told = string.Join(", ", calls), files = string.Join(", ", (said.Say["submission"]?["files"] as JsonArray ?? []).Select(f => $"{f["number"]} {f["state"]} {f["error"]}".TrimEnd()));
            check(said.Fine && told == $"remove {gid}, deleted 1, kept 2" && files == "1 cancelled Its files were deleted, 2 complete" && said.List("deleted").Count == 2 && said.List("kept") is [{ } stays] && (string)stays["path"] == At("a.bin"),
                $"PROG-19 a submission cancelled with its files tells the one that stayed as kept and still complete, and only the other as deleted (#1011): {told}; {files}; {said.Text}");
        }
        finally { me.Remove(); }
    }
}
#endif
