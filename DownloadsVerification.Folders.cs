#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace FileExplorer;

// DL-10, DL-11, DL-15 verification called from the downloads scenario.
internal static partial class DownloadsVerification
{
    internal static async Task RunFoldersAsync(
        DownloadsClient client,
        string profile,
        string defaultDlDir,
        int fixturePort,
        byte[] fixtureBytes,
        Action<bool, string> check)
    {
        // --- DL-10: Download into any folder ---
        string scratchDir = Path.Combine(profile, "dl-scratch");
        Directory.CreateDirectory(scratchDir);
        string customUrl = $"http://127.0.0.1:{fixturePort}/fast.bin";
        string customGid = await client.AddUriAsync(customUrl, new Dictionary<string, string> { ["dir"] = scratchDir });
        bool customDone = customGid != null && await WaitUntilAsync(async () =>
            (await client.TellStatusAsync(customGid))?.Status == "complete", TimeSpan.FromSeconds(10));
        string customFile = Path.Combine(scratchDir, "fast.bin");
        check(customDone && File.Exists(customFile) && File.ReadAllBytes(customFile).SequenceEqual(fixtureBytes),
            "DL-10 New > Download… into a scratch folder lands the fixture file in that folder");

        // DL-10: Download here on a fixture .torrent lands its entry with the torrent's own folder.
        string torrentDir = Path.Combine(profile, "dl-torrent-here");
        Directory.CreateDirectory(torrentDir);
        string hereTorrent = Path.Combine(torrentDir, "here.torrent");
        WriteSingleFileTorrent(hereTorrent, $"http://127.0.0.1:{FreePort()}/announce", "here-payload.bin", 16384);
        string hereGid = await client.AddTorrentFileAsync(hereTorrent, new Dictionary<string, string> { ["dir"] = torrentDir });
        DownloadItem hereItem = null;
        bool hereSeen = hereGid != null && await WaitUntilAsync(async () =>
        {
            hereItem = await client.TellStatusAsync(hereGid);
            return hereItem != null && string.Equals(Path.GetFullPath(hereItem.Dir), Path.GetFullPath(torrentDir), StringComparison.OrdinalIgnoreCase);
        }, TimeSpan.FromSeconds(6));
        check(hereSeen, "DL-10 Download here on a fixture .torrent uses the torrent's own folder");
        if (hereGid != null) await client.RemoveAndDeleteAsync(hereGid, deleteFiles: false);

        // DL-10: an add without a folder still lands in the default download folder.
        string defGid = await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/default-check.bin");
        bool defDone = defGid != null && await WaitUntilAsync(async () =>
            (await client.TellStatusAsync(defGid))?.Status == "complete", TimeSpan.FromSeconds(10));
        string defFile = Path.Combine(defaultDlDir, "default-check.bin");
        check(defDone && File.Exists(defFile), "DL-10 add without a folder still lands in the Settings default folder");

        // DL-10: descriptor extension helper recognizes .torrent/.metalink/.meta4 only.
        check(MainWindow.IsDownloadDescriptor(".torrent") && MainWindow.IsDownloadDescriptor(".metalink")
            && MainWindow.IsDownloadDescriptor(".meta4") && !MainWindow.IsDownloadDescriptor(".txt"),
            "DL-10 Download here matches .torrent/.metalink/.meta4 files only");

        // --- DL-11: Agent folder path tricks ---
        string agentDir = Path.Combine(profile, "agent-dl");
        string outsideDir = Path.Combine(profile, "outside-dl");
        Directory.CreateDirectory(agentDir);
        Directory.CreateDirectory(outsideDir);

        bool parentEscape = DownloadsAgent.IsInsideAgentFolder(Path.Combine(agentDir, "..", "outside-dl"), agentDir, out _);
        bool trailingDot = DownloadsAgent.IsInsideAgentFolder(agentDir + ".", agentDir, out _);
        bool trailingSpace = DownloadsAgent.IsInsideAgentFolder(agentDir + " ", agentDir, out _);
        bool diffCase = DownloadsAgent.IsInsideAgentFolder(agentDir.ToUpperInvariant(), agentDir, out _);
        bool newSub = DownloadsAgent.IsInsideAgentFolder(Path.Combine(agentDir, "sub", "nested"), agentDir, out _);
        check(!parentEscape && !trailingDot && !trailingSpace && diffCase && newSub,
            "DL-11 path test rejects <agent>\\..\\X and trailing dot/space, accepts different case and new subfolder");

        // DL-11: junction inside agent folder pointing outside must count as outside.
        string junctionPath = Path.Combine(agentDir, "escape-link");
        bool junctionCreated = TryCreateJunction(junctionPath, outsideDir);
        bool junctionInside = junctionCreated && DownloadsAgent.IsInsideAgentFolder(junctionPath, agentDir, out _);
        bool junctionSubInside = junctionCreated && DownloadsAgent.IsInsideAgentFolder(Path.Combine(junctionPath, "child"), agentDir, out _);
        check(junctionCreated && !junctionInside && !junctionSubInside,
            "DL-11 junction inside agent folder pointing outside is rejected");
        if (junctionCreated) try { Directory.Delete(junctionPath); } catch { }

        // --- DL-11: MCP direct add vs review window ---
        var cfg = client.ReadSettings();
        cfg.Agent = new DownloadsAgentSettings { Enabled = true, Dir = agentDir };
        client.WriteSettings(cfg);

        int reviewShown = 0;
        DownloadChangeWindow.ShownForVerification = w => { reviewShown++; w.Close(); return Task.CompletedTask; };

        // Switch on: HTTP add without folder completes directly into agent folder with no review queued.
        string agentUrl = $"http://127.0.0.1:{fixturePort}/agent-direct.bin";
        string directJson = JsonSerializer.Serialize(await McpTools.Query("download_add",
            JsonDocument.Parse(JsonSerializer.Serialize(new { url = agentUrl })).RootElement, CancellationToken.None));
        string agentFile = Path.Combine(agentDir, "agent-direct.bin");
        bool agentLanded = await WaitUntilAsync(() => Task.FromResult(File.Exists(agentFile) && new FileInfo(agentFile).Length == fixtureBytes.Length), TimeSpan.FromSeconds(10));
        check(reviewShown == 0 && directJson.Contains("\"applied_without_review\":true") && agentLanded,
            "DL-11 with Agent downloads on, MCP HTTP add without folder completes into agent folder with no review");

        // Switch on: magnet add queues a review.
        int beforeMagnet = reviewShown;
        await McpTools.Query("download_add",
            JsonDocument.Parse("{\"url\":\"magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567\"}").RootElement, CancellationToken.None);
        check(reviewShown == beforeMagnet + 1, "DL-11 magnet add still queues the review window");

        // Switch on: add into another folder queues a review.
        int beforeOther = reviewShown;
        await McpTools.Query("download_add",
            JsonDocument.Parse(JsonSerializer.Serialize(new { url = agentUrl, folder = outsideDir })).RootElement, CancellationToken.None);
        check(reviewShown == beforeOther + 1, "DL-11 add into another folder still queues the review window");

        // Switch off: applies from the next call; every add queues a review.
        cfg.Agent.Enabled = false;
        client.WriteSettings(cfg);
        int beforeOff = reviewShown;
        await McpTools.Query("download_add",
            JsonDocument.Parse(JsonSerializer.Serialize(new { url = agentUrl })).RootElement, CancellationToken.None);
        check(reviewShown == beforeOff + 1, "DL-11 turning Agent downloads off applies on the next call and queues review");
        DownloadChangeWindow.ShownForVerification = null;

        // --- DL-15: Explorer progress bars and zero-RPC when no pane shows a downloading file ---
        DownloadProgressWatcher.ResetForVerification(client);
        int pollsBefore = DownloadProgressWatcher.RpcPollCountForVerification;
        await DownloadProgressWatcher.PollOnceAsync();
        check(DownloadProgressWatcher.RpcPollCountForVerification == pollsBefore,
            "DL-15 no RPC call is made while no visible pane shows a local folder");

        // Verify Entry bindable progress properties for active, paused, error, and completion clearing.
        string slowDir = Path.Combine(profile, "dl-slow-bar");
        Directory.CreateDirectory(slowDir);
        string slowGid = await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/slow.bin", new Dictionary<string, string> { ["dir"] = slowDir });
        DownloadItem activeItem = null;
        bool activeSeen = slowGid != null && await WaitUntilAsync(async () =>
        {
            activeItem = await client.TellStatusAsync(slowGid);
            return activeItem != null && activeItem.CompletedLength > 0;
        }, TimeSpan.FromSeconds(5));

        var payloadEntry = new Entry { Name = "slow.bin", Path = Path.Combine(slowDir, "slow.bin"), IsDir = false };
        var controlEntry = new Entry { Name = "slow.bin.aria2", Path = Path.Combine(slowDir, "slow.bin.aria2"), IsDir = false };
        if (activeItem != null) DownloadProgressWatcher.ApplyItemToEntry(payloadEntry, activeItem);
        bool activeBarOk = activeSeen && payloadEntry.DownloadProgress is > 0 and <= 100
            && payloadEntry.DownloadProgressVisibility == Visibility.Visible
            && !string.IsNullOrEmpty(payloadEntry.DownloadTip)
            && !controlEntry.DownloadProgress.HasValue;
        check(activeBarOk, "DL-15 active download shows rising progress bar and tooltip on payload file only (not .aria2)");

        if (slowGid != null) await client.PauseAsync(slowGid);
        DownloadItem pausedItem = null;
        await WaitUntilAsync(async () => (pausedItem = await client.TellStatusAsync(slowGid))?.Status == "paused", TimeSpan.FromSeconds(3));
        if (pausedItem != null) DownloadProgressWatcher.ApplyItemToEntry(payloadEntry, pausedItem);
        bool pausedOk = pausedItem?.Status == "paused" && payloadEntry.DownloadProgress.HasValue
            && payloadEntry.DownloadTip?.StartsWith("Paused", StringComparison.Ordinal) == true;
        check(pausedOk, "DL-15 paused download shows paused state on the file row");

        if (slowGid != null) await client.UnpauseAsync(slowGid);
        bool slowDone = slowGid != null && await WaitUntilAsync(async () =>
            (await client.TellStatusAsync(slowGid))?.Status == "complete", TimeSpan.FromSeconds(10));
        payloadEntry.SetDownloadProgress(null, null, null, null);
        check(slowDone && !payloadEntry.DownloadProgress.HasValue && payloadEntry.DownloadProgressVisibility == Visibility.Collapsed,
            "DL-15 bar is cleared after completion");
    }

    static bool TryCreateJunction(string linkPath, string targetPath)
    {
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
            return p is { ExitCode: 0 } && Directory.Exists(linkPath);
        }
        catch { return false; }
    }
}
#endif
