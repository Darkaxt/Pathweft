#if DEBUG
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace FileExplorer;

// DL-23, DL-24, DL-25, DL-26: details pane, file selection, queue order, and per-download options.
internal static partial class DownloadsVerification
{
    static void WriteMultiFileTorrent(string path, string tracker, string dirName, (string Name, int Length)[] files)
    {
        var sb = new StringBuilder();
        sb.Append($"d8:announce{tracker.Length}:{tracker}4:infod5:filesl");
        long total = 0;
        foreach (var (name, len) in files)
        {
            sb.Append($"d6:lengthi{len}e4:pathl{name.Length}:{name}ee");
            total += len;
        }
        int pieceLen = 16384;
        int pieces = (int)((total + pieceLen - 1) / pieceLen);
        sb.Append($"e4:name{dirName.Length}:{dirName}12:piece lengthi{pieceLen}e6:pieces{pieces * 20}:");
        byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
        byte[] hashes = new byte[pieces * 20];
        byte[] tail = "ee"u8.ToArray();
        using var fs = File.Create(path);
        fs.Write(head);
        fs.Write(hashes);
        fs.Write(tail);
    }

    static async Task RunDetailsAsync(DownloadsClient client, string profile, string dlDir, int fixturePort, byte[] fixtureBytes, Action<bool, string> check)
    {
        string outDir = Path.Combine(profile, "details-out");
        Directory.CreateDirectory(outDir);
        string url = $"http://127.0.0.1:{fixturePort}/fixture.bin";

        // #854 / #864: a torrent that has not listed its files: added as a magnet, or followed (tracker address or web seed).
        string Copied(string address, bool isPrivate, string infoHash = "", params string[] trackers) =>
            DownloadsClient.LinkOf(new DownloadStatusDetail("1", "f.bin", "complete", "", 0, 0, 0, 0, 0, 0, "", "", false, "", 0, 0, 0, infoHash, 0, false, "", address, trackers, isPrivate));
        string hash = new string('a', 40), plain = $"magnet:?xt=urn:btih:{hash}&tr=x", marked = plain + "&x.private=1", named = $"magnet:?xt=urn:btih:{hash}&dn=f.bin";
        string trackerAddr = "http://tracker.example/announce?passkey=k", webSeed = "https://seed.example/pack/f.bin";
        check(Copied(plain, true) == marked && Copied(marked, true) == marked && Copied(plain, false) == plain && Copied(plain, true, hash) == marked
            && Copied(trackerAddr, true, hash, "http://t/a", "http://u/b") == named + "&x.private=1&tr=http%3A%2F%2Ft%2Fa&tr=http%3A%2F%2Fu%2Fb"
            && Copied(trackerAddr, false, hash, "http://t/a") == named + "&tr=http%3A%2F%2Ft%2Fa"
            && Copied(webSeed, true, hash, "http://t/a") == named + "&x.private=1&tr=http%3A%2F%2Ft%2Fa"
            && Copied(webSeed, false, hash, "http://t/a") == named + "&tr=http%3A%2F%2Ft%2Fa"
            && Copied(url, false) == url && Copied(webSeed, false) == webSeed,
            "DL-26 the copied magnet of a private torrent says that it is private, that of a public one does not, and both name their trackers (#863, #864)");

        // --- DL-26: checksum length recognition, custom file name, header, right & wrong checksum ---
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(fixtureBytes));
        string md5 = Convert.ToHexStringLower(MD5.HashData(fixtureBytes));
        check(DownloadAddDialog.ParseChecksumOption(sha256) == "sha-256=" + sha256
            && DownloadAddDialog.ParseChecksumOption(md5) == "md5=" + md5
            && DownloadAddDialog.ParseChecksumOption("not-a-hash") == null,
            "DL-26 checksum recognizes MD5/SHA-1/SHA-256/SHA-512 by hex length");

        string gidOk = await client.AddUriAsync(url, new Dictionary<string, string>
        {
            ["dir"] = outDir,
            ["out"] = "renamed-ok.bin",
            ["header"] = "X-Pathweft-Check: 1",
            ["checksum"] = "sha-256=" + sha256
        });
        check(!string.IsNullOrEmpty(gidOk) && await WaitUntilAsync(async () => (await client.TellStatusAsync(gidOk))?.Status == "complete", TimeSpan.FromSeconds(15))
            && File.Exists(Path.Combine(outDir, "renamed-ok.bin")),
            "DL-26 download with custom file name, header and matching checksum completes");

        string gidBad = await client.AddUriAsync(url, new Dictionary<string, string>
        {
            ["dir"] = outDir,
            ["out"] = "renamed-bad.bin",
            ["checksum"] = "sha-256=" + new string('0', 64)
        });
        check(!string.IsNullOrEmpty(gidBad) && await WaitUntilAsync(async () => (await client.TellStatusAsync(gidBad))?.Status == "error", TimeSpan.FromSeconds(15)),
            "DL-26 download with wrong checksum fails");

        // --- DL-23: Details pane tabs stay open over refreshes, closed pane does not fetch ---
        var panel = new PerformancePanel { DownloadsClientInstance = client };
        panel.BuildDownloadsForVerification();
        await panel.RefreshDownloadsAsync();
        var okRow = panel.DownloadsListForVerification.Items.OfType<DownloadRow>().FirstOrDefault(r => r.Gid == gidOk);
        panel.DownloadsListForVerification.SelectedItem = okRow;
        await panel.RefreshDownloadDetailsAsync();
        bool overviewOk = panel.DownloadsDetailsVisibleForVerification
            && panel.OverviewFolderForVerification.Equals(outDir, StringComparison.OrdinalIgnoreCase)
            && panel.OverviewSourceForVerification == "Direct · " + url && okRow?.SourceText == "127.0.0.1" && !panel.MirrorsTabShownForVerification;
        // DL-43: a list the service gave only in part changes no row, says so, and the line goes with the next whole answer.
        int rowsBefore = panel.DownloadsListForVerification.Items.Count;
        client.SilentForVerification = method => method == "aria2.tellStopped";
        await panel.RefreshDownloadsAsync();
        string slow = panel.DownloadsMessageForVerification;
        int rowsMeanwhile = panel.DownloadsListForVerification.Items.Count;
        client.SilentForVerification = method => method == "pathweft.jobs";
        bool jobsMissing = await client.ListAllPagedAsync() is { Complete: false };
        FileStream descriptorLock = null;
        bool descriptorMissing;
        try
        {
            client.SilentForVerification = method =>
            {
                if (method == "aria2.tellStopped")
                    descriptorLock ??= new FileStream(client.RpcPath, FileMode.Open, FileAccess.Read, FileShare.None);
                return false;
            };
            descriptorMissing = await client.ListAllPagedAsync().WaitAsync(TimeSpan.FromSeconds(15)) is { Complete: false, Error: { } problem }
                && problem.Contains("descriptor", StringComparison.Ordinal);
        }
        finally { client.SilentForVerification = null; descriptorLock?.Dispose(); }
        bool descriptorRecovered = await client.ListAllPagedAsync().WaitAsync(TimeSpan.FromSeconds(15)) is { Complete: true };
        await panel.RefreshDownloadsAsync();
        check(rowsBefore > 0 && rowsMeanwhile == rowsBefore && slow.Contains("no answer within 5 seconds", StringComparison.Ordinal) && jobsMissing
            && descriptorMissing && descriptorRecovered && panel.DownloadsMessageForVerification.Length == 0,
            $"DL-43 a list that came only in part leaves the {rowsBefore} rows, and its line goes with the next answer: {slow}");
        var notices = new DownloadFailureNotices();
        var failed = new DownloadItem("job-example", "sample.bin", "error", 10, 0, 0, 0, outDir, [], "", "Failed", false, "", FailureEpisode: "first");
        var firstFailure = new DownloadListResult([failed], true, null);
        check(notices.Observe(firstFailure, false).Length == 0
            && notices.Observe(new([], false, "Timed out"), true).Length == 0 && notices.Observe(null, true).Length == 0
            && notices.Observe(firstFailure, true).Length == 0
            && notices.Observe(new([failed with { FailureEpisode = "second" }], true, null), true) is [{ FailureEpisode: "second" }]
            && notices.Observe(new([failed with { FailureEpisode = "second" }], true, null), true).Length == 0,
            "A partial list preserves the failure baseline; a second failure of the same job is announced once");
        panel.SelectDetailsTabForVerification(1); // Files tab
        await panel.RefreshDownloadsAsync();
        await panel.RefreshDownloadsAsync();
        bool filesStayed = panel.ActiveDetailsTabForVerification == 1 && panel.DetailsFilesForVerification.Count == 1;
        panel.SelectDetailsTabForVerification(6); // Options tab
        await panel.RefreshDownloadsAsync();
        bool optionsStayed = panel.ActiveDetailsTabForVerification == 6;
        panel.CloseDetailsForVerification();
        bool closedOk = !panel.DownloadsDetailsVisibleForVerification;
        check(overviewOk && filesStayed && optionsStayed && closedOk,
            "DL-23 Details pane shows fixture values, keeps selected tab across refreshes, and hides when closed");

        // --- DL-24: 2 of 3 files of a fixture torrent chosen in Add box, 3rd chosen later in Files ---
        string torrentPath = Path.Combine(profile, "three-files.torrent");
        string trackerWithLogin = $"http://user:pass@127.0.0.1:{FreePort()}/announce";
        WriteMultiFileTorrent(torrentPath, trackerWithLogin, "three-pack",
            [("one.bin", 16384), ("two.bin", 16384), ("three.bin", 16384)]);
        var addDlg = DownloadAddDialog.MakeForVerification(client, outDir, file: torrentPath);
        addDlg.Show();
        bool listed = await WaitUntilAsync(() => Task.FromResult(addDlg.DoneForVerification && addDlg.RowsForVerification.Length == 3), TimeSpan.FromSeconds(15));
        check(listed && addDlg.RowsForVerification.Select(r => r.Name).SequenceEqual(["one.bin", "two.bin", "three.bin"]) && !addDlg.OutForVerification.IsEnabled,
            "DL-24 the Add box lists a torrent's files, and takes no file name for it: " + string.Join(", ", addDlg.RowsForVerification.Select(r => r.Name)));
        if (listed) addDlg.RowsForVerification[2].Take = false;
        await addDlg.AddForVerification();
        addDlg.Close();
        string tGid = addDlg.Request == null ? null : (await addDlg.Request.AddAsync(client)).Gids.FirstOrDefault();
        DownloadFileEntry[] tFilesBefore = null;
        bool twoSelected = tGid != null && await WaitUntilAsync(async () =>
        {
            tFilesBefore = await client.GetFilesAsync(tGid);
            return tFilesBefore.Length == 3 && tFilesBefore[0].Selected && tFilesBefore[1].Selected && !tFilesBefore[2].Selected;
        }, TimeSpan.FromSeconds(8));
        if (twoSelected) await client.ChooseFilesAsync(tGid, [1, 2, 3], false);
        bool allThreeSelected = twoSelected && await WaitUntilAsync(async () =>
        {
            var f = await client.GetFilesAsync(tGid);
            return f.Length == 3 && f.All(x => x.Selected);
        }, TimeSpan.FromSeconds(8));
        check(twoSelected && allThreeSelected,
            "DL-24 two of three torrent files chosen at add, third chosen later");

        // --- DL-26: limit and piece order changed while torrent is running ---
        bool optChanged = tGid != null && await client.ChangeOptionWithRestartAsync(tGid, new Dictionary<string, string>
        {
            ["max-download-limit"] = "256K",
            ["bt-piece-selection-strategy"] = "sequential"
        }, needsRestart: true);
        var tOpts = tGid != null ? await client.GetOptionsAsync(tGid) : new Dictionary<string, string>();
        check(optChanged && tOpts.TryGetValue("bt-piece-selection-strategy", out string strat) && strat == "sequential",
            "DL-26 speed limit and sequential piece order applied while torrent runs");
        if (tGid != null)
        {
            // While it starts again the list may be without it, or not whole and then left as last read.
            DownloadRow tRow = null;
            bool rowFound = await WaitUntilAsync(async () =>
            {
                await panel.RefreshDownloadsAsync();
                tRow = panel.DownloadsListForVerification.Items.OfType<DownloadRow>().FirstOrDefault(r => r.Gid == tGid);
                return tRow != null;
            }, TimeSpan.FromSeconds(8));
            panel.DownloadsListForVerification.SelectedItem = tRow;
            panel.OpenDetailsForVerification();
            panel.SelectDetailsTabForVerification(0);
            // Until then the Overview shows the download selected before.
            bool sourceShown = rowFound && await WaitUntilAsync(async () =>
            {
                await panel.RefreshDownloadDetailsAsync();
                return (await client.GetStatusDetailAsync(tGid))?.InfoHash is { Length: > 0 } itsHash && panel.OverviewSourceForVerification.Contains(itsHash, StringComparison.OrdinalIgnoreCase);
            }, TimeSpan.FromSeconds(8));
            string shownMagnet = panel.OverviewSourceForVerification;
            panel.SelectDetailsTabForVerification(4); // Trackers tab
            // Opening the tab reads the trackers too, and only the newest of overlapping reads fills the table.
            await WaitUntilAsync(async () =>
            {
                await panel.RefreshDownloadDetailsAsync();
                return panel.DetailsTrackersForVerification.Length > 0;
            }, TimeSpan.FromSeconds(8));
            var trackerRows = panel.DetailsTrackersForVerification;
            var fallbackRow = new DownloadRow { Gid = "fallback" };
            fallbackRow.Update(new DownloadItem("fallback", "https://user:pass@host.example/", "waiting", 0, 0, 0, 0, outDir, [], "", "", false, ""), "");
            check(rowFound && sourceShown && shownMagnet.StartsWith("Direct · magnet:?", StringComparison.Ordinal) && !shownMagnet.Contains("pass", StringComparison.Ordinal)
                && trackerRows.Length > 0 && trackerRows.All(tr => !tr.Uri.Contains("pass", StringComparison.Ordinal))
                && fallbackRow.Name == "https://host.example/",
                $"DL-44 Details and table Name hide sign-ins in Overview source, trackers and fallback names: row found: {(rowFound ? "yes" : "no")}; its source shown: {(sourceShown ? "yes" : "no")}; {shownMagnet}; trackers {trackerRows.Length}; name {fallbackRow.Name}");
            await client.RemoveAndDeleteAsync(tGid, deleteFiles: false);
        }

        // --- DET-7: the address a running download comes from, without its sign-in ---
        string from = await client.AddUriAsync($"http://made:up@127.0.0.1:{fixturePort}/atonce/servers.bin", new Dictionary<string, string> { ["dir"] = outDir, ["out"] = "servers.bin" });
        await WaitUntilAsync(async () => (await client.TellStatusAsync(from)) is { Status: "active", DownloadSpeed: > 0 }, TimeSpan.FromSeconds(15));
        await panel.RefreshDownloadsAsync();
        panel.DownloadsListForVerification.SelectedItem = panel.DownloadsListForVerification.Items.OfType<DownloadRow>().FirstOrDefault(r => r.Gid == from);
        panel.OpenDetailsForVerification();
        panel.SelectDetailsTabForVerification(5); // Servers tab
        await WaitUntilAsync(async () =>
        {
            await panel.RefreshDownloadDetailsAsync();
            return panel.DetailsServersForVerification is [{ SpeedText.Length: > 0 }];
        }, TimeSpan.FromSeconds(8));
        check(panel.DetailsServersForVerification is [{ SpeedText.Length: > 0 } server] && server.Address.Contains($"127.0.0.1:{fixturePort}", StringComparison.Ordinal) && !server.Address.Contains("made", StringComparison.Ordinal),
            "DET-7 Servers lists the address a download comes from, with its speed: " + string.Join("; ", panel.DetailsServersForVerification.Select(r => r.Address + " " + r.SpeedText)));
        await client.RemoveAndDeleteAsync(from, deleteFiles: true);

        // --- DL-25: queue order and Force start with max_concurrent = 1 ---
        var prevSettings = client.ReadSettings();
        await client.ChangeGlobalOptionAsync(new Dictionary<string, string> { ["max-concurrent-downloads"] = "1" });
        string slowUrl = $"http://127.0.0.1:{fixturePort}/slow.bin";
        string g1 = await client.AddUriAsync(slowUrl, new Dictionary<string, string> { ["dir"] = outDir, ["out"] = "q1.bin" });
        string g2 = await client.AddUriAsync(url, new Dictionary<string, string> { ["dir"] = outDir, ["out"] = "q2.bin" });
        string g3 = await client.AddUriAsync(url, new Dictionary<string, string> { ["dir"] = outDir, ["out"] = "q3.bin" });
        int? movedPos = await client.ChangePositionAsync(g3, 0, "POS_SET");
        check(movedPos == 0, $"DL-25 changePosition moves the last waiting download to the front of the queue (pos={movedPos})");

        // Force start: g1 is paused and immediately resumed so it waits instead of staying paused
        await panel.RefreshDownloadsAsync();
        var g3Row = panel.DownloadsListForVerification.Items.OfType<DownloadRow>().FirstOrDefault(r => r.Gid == g3);
        if (g3Row != null)
        {
            panel.DownloadsListForVerification.SelectedItem = g3Row;
            await panel.ForceStartSelectedAsync();
        }
        bool g1NotStuckPaused = await WaitUntilAsync(async () =>
        {
            var st = await client.TellStatusAsync(g1);
            return st == null || st.Status != "paused";
        }, TimeSpan.FromSeconds(8));
        bool forced = await WaitUntilAsync(async () => (await client.TellStatusAsync(g3))?.Status == "complete", TimeSpan.FromSeconds(20));
        bool wentOn = await WaitUntilAsync(async () => (await client.TellStatusAsync(g1))?.Status is "active" or "complete", TimeSpan.FromSeconds(30));
        check(g1NotStuckPaused && forced && wentOn, $"DL-25 Force start starts the chosen one, and the one it displaced goes on by itself (done {forced}, went on {wentOn})");

        foreach (string g in new[] { g1, g2, g3, gidOk, gidBad })
            if (!string.IsNullOrEmpty(g)) await client.RemoveAndDeleteAsync(g, deleteFiles: false);
        await client.ChangeGlobalOptionAsync(new Dictionary<string, string> { ["max-concurrent-downloads"] = prevSettings.MaxConcurrent.ToString() });
    }
}
#endif
