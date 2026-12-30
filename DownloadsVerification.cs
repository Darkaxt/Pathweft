#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace FileExplorer;

// DL-02..DL-09 verification (scenario "downloads"): exercises the real pathweft-downloadd.exe
// against loopback HTTP/Byparr fixtures, a scratch PATHWEFT_PROFILE, and a test HKCU Run key.
internal static partial class DownloadsVerification
{
    internal static async Task<int> Run(string outJsonPath)
    {
        // #217: fail closed unless running against an owned scratch profile with explicit fixture exe.
        string profile = Settings.Profile;
        string exeEnv = Environment.GetEnvironmentVariable("PATHWEFT_DOWNLOADD");
        string marker = string.IsNullOrWhiteSpace(profile) ? null : Path.Combine(profile, ".downloads-scenario-owned");
        if (marker == null || !File.Exists(marker)
            || string.IsNullOrWhiteSpace(exeEnv) || !File.Exists(exeEnv)
            || !Path.GetFileName(exeEnv).Equals("pathweft-downloadd.exe", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }
        // The marker names the run folder; the profile must be inside it (a scratch profile of this run).
        string runDir = File.ReadAllText(marker).Trim();
        string fullProfile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile));
        if (runDir.Length == 0 || !fullProfile.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(runDir)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return 2;
        string ownedBin = Path.Combine(profile, "downloadd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ownedBin);
        string expectedExe = Path.Combine(ownedBin, "pathweft-downloadd.exe");
        File.Copy(exeEnv, expectedExe);
        Environment.SetEnvironmentVariable("PATHWEFT_DOWNLOADD", expectedExe);

        var checks = new List<(string Criterion, bool Passed)>();
        void Check(bool ok, string criterion) => checks.Add((criterion, ok));

        string[] validParts = ["base", "folders", "links", "hosts", "mirrors", "blocked", "details", "atonce", "unpack", "options", "programs", "mega", "tree"];
        HashSet<string> selectedParts = null;
        string partsEnv = Environment.GetEnvironmentVariable("PATHWEFT_DOWNLOADS_PARTS");
        if (!string.IsNullOrWhiteSpace(partsEnv))
        {
            selectedParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unknown = new List<string>();
            foreach (string raw in partsEnv.Split(','))
            {
                string name = raw.Trim();
                if (name.Length == 0 || !validParts.Contains(name, StringComparer.OrdinalIgnoreCase)) unknown.Add(raw);
                else selectedParts.Add(name);
            }
            if (unknown.Count > 0)
            {
                Check(false, $"Unknown PATHWEFT_DOWNLOADS_PARTS: {string.Join(", ", unknown)} (valid: {string.Join(", ", validParts)})");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outJsonPath))!);
                File.WriteAllText(outJsonPath, JsonSerializer.Serialize(new { pid = Environment.ProcessId, result = 1, checks = checks.Select(c => new { criterion = c.Criterion, passed = c.Passed }).ToArray() }, new JsonSerializerOptions { WriteIndented = true }));
                return 1;
            }
        }
        bool Want(string name) => selectedParts == null || selectedParts.Contains(name);

        string testGuid = Guid.NewGuid().ToString("N");
        string testRunKey = $@"Software\Pathweft\Tests\{testGuid}\Run";
        DownloadsClient.RunKeyPath = testRunKey;
        var client = new DownloadsClient(profile);
        McpTools.McpDownloadsClient = client;

        string dlDir = Path.Combine(profile, "dl-out");
        Directory.CreateDirectory(dlDir);

        byte[] fixtureBytes = new byte[128 * 1024];
        new Random(42).NextBytes(fixtureBytes);

        // Before the service first starts: it reads the test routes from its environment.
        using var links = new LinksFixture(profile);
        int fixturePort = FreePort();
        int byparrPort = FreePort();
        int byparrHitsProtected = 0, byparrHitsAlways403 = 0;

        using var fixtureCts = new CancellationTokenSource();
        var fixtureTask = RunFixtureServer(fixturePort, fixtureBytes, fixtureCts.Token);
        var byparrTask = RunFakeByparr(byparrPort, url =>
        {
            if (url.Contains("protected.bin")) Interlocked.Increment(ref byparrHitsProtected);
            if (url.Contains("always403.bin")) Interlocked.Increment(ref byparrHitsAlways403);
        }, fixtureCts.Token);

        try
        {
            var cfg = new DownloadsSettings
            {
                Dir = dlDir,
                MaxConcurrent = 3,
                ConnectionsPerServer = 4,
                MaxDownloadKbps = 0,
                MaxUploadKbps = 0,
                Seeding = "none",
                // The fixtures' torrents exist only here: nothing of them goes to public trackers, DHT or the local network.
                Engine = new(StringComparer.Ordinal) { ["enable-public-trackers"] = "false", ["enable-dht"] = "false", ["enable-dht6"] = "false", ["bt-enable-lpd"] = "false" },
                Byparr = new DownloadsByparrSettings { Enabled = false, Url = $"http://127.0.0.1:{byparrPort}" }
            };

            if (Want("base"))
            {
            // DL-08: while Downloads is off, MCP read tools answer that it is off.
            client.Enabled = false;
            var offList = JsonSerializer.Serialize(await McpTools.Query("downloads_list", JsonDocument.Parse("{}").RootElement, CancellationToken.None));
            Check(offList.Contains("\"enabled\":false"), "DL-08 MCP downloads_list answers off while Downloads is disabled");

            // DL-03: turning Downloads on starts the service and writes the test HKCU Run key.
            client.WriteSettings(cfg);
            bool started = await client.SetEnabledAsync(true);
            var rpc = client.ReadRpcInfo();
            Check(started && rpc != null && client.HasStartupEntry(), "DL-03 enabling Downloads starts service, writes rpc.json and adds test Run entry");

            // DL-02 (#237): listener is bound to loopback only (127.0.0.1, never 0.0.0.0).
            IPEndPoint[] listeners = rpc == null ? [] : IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Where(ep => ep.Port == rpc.Value.Port)
                .ToArray();
            bool loopbackOnly = listeners.Length > 0 && listeners.All(ep => IPAddress.IsLoopback(ep.Address));
            Check(loopbackOnly, "DL-02 RPC listener is bound to loopback only");

            // DL-02: second instance exits with code 2.
            int secondExit = await RunExeAsync("run", "--profile", profile);
            Check(secondExit == 2, $"DL-02 second instance exits with code 2 (got {secondExit})");

            // DL-02 (#237): wrong secret is refused with an auth/RPC error (not a connection error).
            bool wrongRefused = false;
            if (rpc != null)
            {
                // The engine answers a wrong secret with JSON-RPC error 1 "Unauthorized".
                try { await DownloadsClient.CallRawAsync(rpc.Value.Port, "0000000000000000", "aria2.getVersion", Array.Empty<object>()); }
                catch (InvalidOperationException ex) { wrongRefused = ex.Message.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase); }
            }
            Check(wrongRefused, "DL-02 RPC call with wrong secret is refused as Unauthorized");

            // DL-04 (#237): every engine setting reaches aria2.getGlobalOption; the service checks the file every
            // 2 s, so one period plus the call (3 s) is the bound measured here.
            string dir2 = Path.Combine(profile, "dl-out2");
            Directory.CreateDirectory(dir2);
            cfg.Dir = dir2;
            cfg.MaxConcurrent = 4;
            cfg.ConnectionsPerServer = 6;
            cfg.MaxDownloadKbps = 2048;
            cfg.MaxUploadKbps = 512;
            cfg.Seeding = "ratio1";
            var applyClock = Stopwatch.StartNew();
            client.WriteSettings(cfg);
            string missing = "not read";
            bool optsApplied = await WaitUntilAsync(async () =>
            {
                var o = await client.GetGlobalOptionAsync();
                if (o is not { ValueKind: JsonValueKind.Object } obj) return false;
                string Opt(string k) => obj.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                var wrong = new List<string>();
                if (!string.Equals(Path.GetFullPath(Opt("dir") ?? "?"), dir2, StringComparison.OrdinalIgnoreCase)) wrong.Add("dir");
                if (Opt("max-concurrent-downloads") != "4") wrong.Add("max-concurrent-downloads");
                if (Opt("max-connection-per-server") != "6") wrong.Add("max-connection-per-server");
                if (Opt("split") != "6") wrong.Add("split");
                if (!LimitIs(Opt("max-overall-download-limit"), 2048)) wrong.Add("max-overall-download-limit");
                if (!LimitIs(Opt("max-overall-upload-limit"), 512)) wrong.Add("max-overall-upload-limit");
                if (!double.TryParse(Opt("seed-ratio"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ratio) || ratio != 1.0) wrong.Add("seed-ratio");
                // ratio1 = ratio 1.0 with a ten-year seed time (5256000 minutes), not a time limit.
                if (!double.TryParse(Opt("seed-time"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double seedTime) || seedTime != 5256000) wrong.Add("seed-time");
                missing = string.Join(",", wrong);
                return wrong.Count == 0;
            }, TimeSpan.FromSeconds(3));
            optsApplied = optsApplied && applyClock.Elapsed <= TimeSpan.FromSeconds(3);
            Check(optsApplied, $"DL-04 every engine setting in settings.json (folder, downloads, connections, both limits, seeding) reaches aria2.getGlobalOption within 3 s ({applyClock.ElapsedMilliseconds} ms; not applied: {missing})");
            cfg.Dir = dlDir;
            cfg.MaxDownloadKbps = 0;
            cfg.MaxUploadKbps = 0;
            cfg.Seeding = "none";
            client.WriteSettings(cfg);
            await Task.Delay(2500);

            // DL-05 (#237): add URL, download completes and bytes match fixture.
            string fastUrl = $"http://127.0.0.1:{fixturePort}/fast.bin";
            string fastGid = await client.AddUriAsync(fastUrl);
            bool fastDone = fastGid != null && await WaitUntilAsync(async () =>
                (await client.TellStatusAsync(fastGid))?.Status == "complete", TimeSpan.FromSeconds(10));
            string fastPath = Path.Combine(dlDir, "fast.bin");
            bool bytesMatch = fastDone && File.Exists(fastPath) && File.ReadAllBytes(fastPath).SequenceEqual(fixtureBytes);
            Check(bytesMatch, "DL-05 URL download completes with exact fixture bytes");

            // DL-06: Show in Pathweft routing and Open path resolution on the finished download (no process launched).
            var fastItem = fastGid != null ? await client.TellStatusAsync(fastGid) : null;
            string shownDir = null, shownFile = null;
            PerformancePanel.ShowInPathweftForVerification = (d, f) => { shownDir = d; shownFile = f; };
            bool routed = PerformancePanel.RouteShowInPathweft(fastItem?.FirstFile);
            PerformancePanel.ShowInPathweftForVerification = null;
            string openPath = PerformancePanel.ResolveOpenDownloadPath(fastItem);
            Check(routed && string.Equals(shownDir, dlDir, StringComparison.OrdinalIgnoreCase) && string.Equals(shownFile, "fast.bin", StringComparison.OrdinalIgnoreCase)
                && string.Equals(openPath, fastPath, StringComparison.OrdinalIgnoreCase),
                "DL-06 Show in Pathweft hands the folder and file name to the pane router, and Open resolves the finished file path (the pane selection itself is checked in the network scenario, in the real window)");

            // DL-05: add single-file .torrent via AddTorrentFileAsync, verify name & size appear, then remove.
            string torrentPath = Path.Combine(profile, "sample.torrent");
            const string torrentName = "torrent-sample.bin";
            const int torrentSize = 32768;
            WriteSingleFileTorrent(torrentPath, $"http://127.0.0.1:{FreePort()}/announce", torrentName, torrentSize);
            string torrentGid = await client.AddTorrentFileAsync(torrentPath);
            DownloadItem torrentItem = null;
            bool torrentSeen = torrentGid != null && await WaitUntilAsync(async () =>
            {
                torrentItem = await client.TellStatusAsync(torrentGid);
                return torrentItem != null && string.Equals(torrentItem.Name, torrentName, StringComparison.OrdinalIgnoreCase) && torrentItem.TotalLength == torrentSize;
            }, TimeSpan.FromSeconds(6));
            Check(torrentSeen, $"DL-05 .torrent appears with name and size ({torrentItem?.Name}, {torrentItem?.TotalLength})");
            if (torrentGid != null) await client.RemoveAndDeleteAsync(torrentGid, deleteFiles: false);

            // DL-05 & DL-02 (#237): pause slow download with nonzero progress, stop and restart, verify retained progress.
            string slowUrl = $"http://127.0.0.1:{fixturePort}/slow.bin";
            string slowGid = await client.AddUriAsync(slowUrl);
            await WaitUntilAsync(async () => (await client.TellStatusAsync(slowGid))?.CompletedLength > 0, TimeSpan.FromSeconds(5));
            if (slowGid != null) await client.PauseAsync(slowGid);
            DownloadItem pausedItem = null;
            await WaitUntilAsync(async () => (pausedItem = await client.TellStatusAsync(slowGid))?.Status == "paused", TimeSpan.FromSeconds(3));
            long pausedLength = pausedItem?.CompletedLength ?? 0;
            bool stopped = await client.StopAsync();
            bool restarted = stopped && await client.StartAsync();
            var afterRestart = await client.ListAllAsync();
            var restored = afterRestart?.FirstOrDefault(i => i.Gid == slowGid || i.Name.Contains("slow.bin", StringComparison.OrdinalIgnoreCase));
            Check(stopped && restarted && restored != null && restored.Status == "paused" && pausedLength > 0 && restored.CompletedLength >= pausedLength,
                $"DL-02 confirmed stop and restart keeps the paused download and its progress ({pausedLength} -> {restored?.CompletedLength})");

            if (restored != null)
            {
                var limRes = await client.ChangeOptionAsync(restored.Gid, new Dictionary<string, string> { ["max-download-limit"] = "512K" });
                var limBack = await client.GetOptionAsync(restored.Gid);
                bool limEffective = limBack is { ValueKind: JsonValueKind.Object } lb && lb.TryGetProperty("max-download-limit", out var ml) && LimitIs(ml.GetString(), 512);
                var unpRes = await client.UnpauseAsync(restored.Gid);
                bool resumed = unpRes != null && await WaitUntilAsync(async () =>
                    (await client.TellStatusAsync(restored.Gid))?.Status is "active" or "waiting" or "complete", TimeSpan.FromSeconds(3));
                var remRes = await client.RemoveAndDeleteAsync(restored.Gid, deleteFiles: true);
                bool gone = remRes.Removed && await GoneAsync(client, restored.Gid);
                Check(limRes != null && limEffective && resumed && gone,
                    $"DL-05 per-download limit reads back, resume runs again and remove clears the row (limit={limEffective}, resumed={resumed}, removed={gone})");
            }
            else Check(false, "DL-05 per-download limit, resume and remove succeed");

            // DL-05 (#225, #237): RemoveAndDeleteAsync deletes the file (not the test).
            string fast2Gid = await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/fast2.bin");
            await WaitUntilAsync(async () => (await client.TellStatusAsync(fast2Gid))?.Status == "complete", TimeSpan.FromSeconds(10));
            string fast2File = Path.Combine(dlDir, "fast2.bin");
            var delRes = await client.RemoveAndDeleteAsync(fast2Gid, deleteFiles: true);
            var beforeClear = await client.ListAllPagedAsync();
            if (beforeClear is { Complete: true })
                foreach (var item in beforeClear.Items.Where(i => !DownloadsClient.IsJob(i.Gid) && !i.Returning && i.Status is "complete" or "error" or "removed"))
                    await client.RemoveResultAsync(item.Gid);
            var afterPurge = await client.ListAllPagedAsync();
            bool finishedCleared = beforeClear is { Complete: true } && afterPurge is { Complete: true } && !afterPurge.Items.Any(i => i.Status is "complete" or "error" or "removed");
            Check(delRes.Removed && delRes.Failed.Length == 0 && !File.Exists(fast2File) && File.Exists(fastPath) && finishedCleared,
                "DL-05 remove with delete deletes only that download's file, and Clear finished leaves no finished rows");

            // DL-07: Byparr off leaves 403.
            string protUrl = $"http://127.0.0.1:{fixturePort}/protected.bin";
            string protOffGid = await client.AddUriAsync(protUrl);
            bool protOffFailed = protOffGid != null && await WaitUntilAsync(async () =>
                (await client.TellStatusAsync(protOffGid))?.Status == "error", TimeSpan.FromSeconds(8));
            Check(protOffFailed, "DL-07 Byparr off leaves HTTP 403 failed");

            // DL-07 (#237): Byparr on retries once with cookie and succeeds; always-403 tries exactly once and does not loop.
            cfg.Byparr.Enabled = true;
            client.WriteSettings(cfg);
            await Task.Delay(2500);
            string protOnGid = await client.AddUriAsync(protUrl);
            bool protOnDone = protOnGid != null && await WaitUntilAsync(async () =>
            {
                var all = await client.ListAllAsync();
                return all?.Any(i => i.Gid != protOnGid && i.Name.Contains("protected.bin", StringComparison.OrdinalIgnoreCase)
                    && i.Status == "complete" && i.ModuleNote.Contains("Through Byparr", StringComparison.Ordinal)) == true;
            }, TimeSpan.FromSeconds(12));
            bool replaced = protOnDone && await GoneAsync(client, protOnGid);
            Check(protOnDone && replaced && byparrHitsProtected == 1,
                $"DL-07 Byparr retry replaces the failed download once, with the cookie, and the new row says Through Byparr (hits={byparrHitsProtected}, replaced={replaced})");

            string loopUrl = $"http://127.0.0.1:{fixturePort}/always403.bin";
            await client.AddUriAsync(loopUrl);
            await WaitUntilAsync(() => Task.FromResult(Volatile.Read(ref byparrHitsAlways403) >= 1), TimeSpan.FromSeconds(8));
            await Task.Delay(2000);
            var loopList = await client.ListAllPagedAsync();
            var loopRows = loopList?.Items.Where(i => i.Name.Contains("always403.bin", StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
            bool terminal = loopList is { Complete: true } && loopRows.Length == 1 && loopRows[0].Status == "error"
                && loopRows[0].ModuleNote.Contains("retry failed", StringComparison.Ordinal);
            Check(byparrHitsAlways403 == 1 && terminal,
                $"DL-07 a second 403 makes exactly one Byparr attempt, replaces the original once and ends failed with its note (hits={byparrHitsAlways403}, rows={loopRows.Length})");

            // DL-08 (#226, #237): MCP read tools and write tools (decline leaves state unchanged, apply updates state).
            var listRes = JsonSerializer.Serialize(await McpTools.Query("downloads_list", JsonDocument.Parse("{}").RootElement, CancellationToken.None));
            Check(listRes.Contains("\"enabled\":true"), "DL-08 MCP downloads_list reads from running service");

            int countBefore = (await client.ListAllAsync())?.Count ?? -1;
            DownloadChangeWindow.ShownForVerification = _ => Task.CompletedTask;
            var declined = JsonSerializer.Serialize(await McpTools.Query("download_add",
                JsonDocument.Parse(JsonSerializer.Serialize(new { url = fastUrl })).RootElement, CancellationToken.None));
            int countAfterDecline = (await client.ListAllAsync())?.Count ?? -1;
            Check(declined.Contains("\"Declined\"") && countAfterDecline == countBefore, "DL-08 MCP download_add declines without changing anything");

            DownloadChangeWindow.ShownForVerification = w => w.ExpireAndApplyForVerification();
            var expired = JsonSerializer.Serialize(await McpTools.Query("download_add",
                JsonDocument.Parse(JsonSerializer.Serialize(new { url = fastUrl })).RootElement, CancellationToken.None));
            int countAfterExpired = (await client.ListAllAsync())?.Count ?? -1;
            Check(expired.Contains("\"Not applied\"") && expired.Contains("expired") && countAfterExpired == countBefore,
                "DL-08 MCP Apply after the request expired dispatches nothing");

            DownloadChangeWindow.ShownForVerification = w => w.ApplyForVerification();
            var applied = JsonSerializer.Serialize(await McpTools.Query("download_add",
                JsonDocument.Parse(JsonSerializer.Serialize(new { url = fastUrl })).RootElement, CancellationToken.None));
            int countAfterApply = (await client.ListAllAsync())?.Count ?? -1;
            var limApplied = JsonSerializer.Serialize(await McpTools.Query("downloads_set_limits",
                JsonDocument.Parse(JsonSerializer.Serialize(new { max_download_kbps = 0 })).RootElement, CancellationToken.None));
            DownloadChangeWindow.ShownForVerification = null;
            Check(applied.Contains("\"Confirmed\"") && countAfterApply == countBefore + 1 && limApplied.Contains("\"Confirmed\""),
                "DL-08 MCP write tools apply only after Apply and read back confirmed state");

            // DL-08 (#237): the pause, resume and remove reviews act only through Apply and read back their effect.
            string reviewGid = await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/slow.bin", new Dictionary<string, string> { ["out"] = "review.bin" });
            await WaitUntilAsync(async () => (await client.TellStatusAsync(reviewGid))?.Status == "active", TimeSpan.FromSeconds(5));
            async Task<string> Mcp(string tool, object args) => JsonSerializer.Serialize(await McpTools.Query(tool,
                JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement, CancellationToken.None));
            DownloadChangeWindow.ShownForVerification = w => w.ApplyForVerification();
            string pauseAnswer = await Mcp("download_pause", new { id = reviewGid });
            bool pausedOk = pauseAnswer.Contains("\"Confirmed\"") && (await client.TellStatusAsync(reviewGid))?.Status == "paused";
            string resumeAnswer = await Mcp("download_resume", new { id = reviewGid });
            bool resumedOk = resumeAnswer.Contains("\"Confirmed\"") && (await client.TellStatusAsync(reviewGid))?.Status is "active" or "waiting" or "complete";
            DownloadChangeWindow.ShownForVerification = _ => Task.CompletedTask;
            string removeDeclined = await Mcp("download_remove", new { id = reviewGid });
            bool stillThere = removeDeclined.Contains("\"Declined\"") && await PresentAsync(client, reviewGid);
            string statusAnswer = await Mcp("download_status", new { id = reviewGid });
            bool statusOk = statusAnswer.Contains($"\"id\":\"{reviewGid}\"") && statusAnswer.Contains("review.bin");
            DownloadChangeWindow.ShownForVerification = w => w.ApplyForVerification();
            string removeAnswer = await Mcp("download_remove", new { id = reviewGid });
            DownloadChangeWindow.ShownForVerification = null;
            bool removedOk = removeAnswer.Contains("\"Confirmed\"") && await GoneAsync(client, reviewGid);
            Check(pausedOk && resumedOk && stillThere && statusOk && removedOk,
                $"DL-08 MCP pause, resume and remove change the download only after Apply and read back, and download_status reads it (pause={pausedOk}, resume={resumedOk}, decline={stillThere}, status={statusOk}, remove={removedOk})");

            // DL-09 (#237): diagnostics count equals real count, unwritable folder fails one while another continues.
            int actualCount = (await client.ListAllAsync())?.Count ?? -1;
            int diagCount = await client.GetDiagnosticsCountAsync();
            // The diagnostics ZIP writes this value as a number (CoolingView.Recovery.cs, "downloads_count"); building
            // the ZIP needs the hardware service, which the thermals scenario covers, so the value is checked here.
            Check(actualCount >= 0 && diagCount == actualCount, $"DL-09 diagnostics count equals real count ({diagCount} == {actualCount})");

            string blockerFile = Path.Combine(profile, "not-a-dir");
            File.WriteAllText(blockerFile, "x");
            string badGid = await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/bad.bin", new Dictionary<string, string> { ["dir"] = blockerFile });
            string goodGid = await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/good.bin", new Dictionary<string, string> { ["dir"] = dlDir });
            bool goodOk = goodGid != null && await WaitUntilAsync(async () =>
                (await client.TellStatusAsync(goodGid))?.Status == "complete", TimeSpan.FromSeconds(10));
            bool badErr = badGid == null || await WaitUntilAsync(async () =>
                (await client.TellStatusAsync(badGid))?.Status == "error", TimeSpan.FromSeconds(8));
            Check(goodOk && badErr, "DL-09 unwritable folder fails one download while another continues");

            // DL-03 (#217, #237): crash recovery (kill only verified fixture exe pid, stale rpc.json restarts with new pid).
            var beforeKill = client.ReadRpcInfo();
            bool killedOwned = false;
            if (beforeKill is { Pid: > 0 })
            {
                using var p = Process.GetProcessById(beforeKill.Value.Pid);
                string img = p.MainModule?.FileName;
                if (img != null && string.Equals(Path.GetFullPath(img), expectedExe, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill();
                    p.WaitForExit(3000);
                    killedOwned = true;
                }
            }
            var afterKill = await client.GetGlobalStatAsync(allowRestart: true);
            var afterRpc = client.ReadRpcInfo();
            Check(killedOwned && afterKill != null && afterRpc != null && afterRpc.Value.Pid != beforeKill?.Pid,
                "DL-03 stale rpc.json after crash is detected and service restarts with a new PID");

            // DL-03 (#237): installer-style `stop` (no --profile) stops the scenario's own instance.
            int installerStopExit = await RunExeAsync("stop");
            bool stoppedByInstaller = installerStopExit == 0 && !await client.IsAliveAsync();
            Check(stoppedByInstaller, $"DL-03 installer-style stop (no --profile) stops scenario instance (exit={installerStopExit})");

            // Re-start, run DL-10/DL-11/DL-15 checks, and verify off removes Run key.
            await client.StartAsync();
            }
            else
            {
                client.WriteSettings(cfg);
                await client.SetEnabledAsync(true);
            }
            if (Want("folders"))
                await RunFoldersAsync(client, profile, dlDir, fixturePort, fixtureBytes, Check);
            // The Add box and the Settings page need a UI thread: the MCP review's own.
            if (Want("links") || Want("hosts") || Want("mirrors") || Want("blocked") || Want("details") || Want("atonce") || Want("unpack") || Want("options") || Want("tree"))
            await McpReview.Show(async _ =>
            {
                if (Want("links")) { try { await RunLinksAsync(client, links, profile, Path.GetDirectoryName(Path.GetFullPath(outJsonPath)), Check); } catch (Exception ex) { Check(false, "The link checks stopped: " + ex); } }
                if (Want("hosts")) { try { await RunHostsAsync(client, links, profile, Path.GetDirectoryName(Path.GetFullPath(outJsonPath)), Check); } catch (Exception ex) { Check(false, "The file host checks stopped: " + ex); } }
                if (Want("mirrors")) { try { await RunMirrorsAsync(client, links, profile, Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") ?? Path.GetDirectoryName(Path.GetFullPath(outJsonPath)), Check); } catch (Exception ex) { Check(false, "The mirror checks stopped: " + ex); } }
                if (Want("blocked")) { try { await RunBlockedAsync(client, links, profile, Path.GetDirectoryName(Path.GetFullPath(outJsonPath)), Check); } catch (Exception ex) { Check(false, "The Control D checks stopped: " + ex); } }
                if (Want("details")) { try { await RunDetailsAsync(client, profile, dlDir, fixturePort, fixtureBytes, Check); } catch (Exception ex) { Check(false, "The details checks stopped: " + ex); } }
                if (Want("atonce")) { try { await RunAtOnceAsync(client, profile, fixturePort, Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") ?? Path.GetDirectoryName(Path.GetFullPath(outJsonPath)), Check); } catch (Exception ex) { Check(false, "The checks of how many run at once stopped: " + ex); } }
                if (Want("unpack")) { try { await RunUnpackAsync(client, profile, dlDir, fixturePort, Check); } catch (Exception ex) { Check(false, "The unpacking checks stopped: " + ex); } }
                if (Want("tree")) { try { await RunTreeAsync(profile, Check); } catch (Exception ex) { Check(false, "The checks of torrents in the list stopped: " + ex); } }
                if (Want("options")) { try { await RunOptionsAsync(client, profile, Check); } catch (Exception ex) { Check(false, "The option checks stopped: " + ex); } }
                return true;
            }, CancellationToken.None);
            if (Want("programs"))
            {
                try { await RunProgramsAsync(client, links, profile, fixturePort, byparrPort, Check); }
                catch (Exception ex) { Check(false, "The checks of other programs stopped: " + ex); }
                try { await RunProgramFilesAsync(client, links, profile, Check); }
                catch (Exception ex) { Check(false, "The checks of torrents and link lists of other programs stopped: " + ex); }
                try { await RunTorrentFilesAsync(client, profile, Check); }
                catch (Exception ex) { Check(false, "The checks of the files of a torrent for programs and agents stopped: " + ex); }
                try { await RunProgramChangesAsync(client, links, profile, fixturePort, Check); }
                catch (Exception ex) { Check(false, "The checks of changes by other programs stopped: " + ex); }
                try { await RunProgramListAsync(client, links, profile, fixturePort, Check); }
                catch (Exception ex) { Check(false, "The checks of the list and the settings for other programs stopped: " + ex); }
                try { await McpReview.Show(async _ => { await RunFunctionsAsync(client, profile, Check); return true; }, CancellationToken.None); }
                catch (Exception ex) { Check(false, "The comparison of the page with the command stopped: " + ex); }
            }
            if (Want("mega"))
            {
                try { await RunMegaAsync(client, links, profile, Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") is { Length: > 0 } to ? to : Path.GetDirectoryName(Path.GetFullPath(outJsonPath)), Check); }
                catch (Exception ex) { Check(false, "The Mega checks stopped: " + ex); }
            }
            await client.SetEnabledAsync(false);
            Check(!client.HasStartupEntry() && !await client.IsAliveAsync(), "DL-03 disabling Downloads stops service and removes test Run entry");
        }
        finally
        {
            PerformancePanel.ShowInPathweftForVerification = null;
            DownloadChangeWindow.ShownForVerification = null;
            fixtureCts.Cancel();
            await client.StopAsync();
            McpReview.Shutdown();
            try { Registry.CurrentUser.DeleteSubKeyTree($@"Software\Pathweft\Tests\{testGuid}", throwOnMissingSubKey: false); } catch { }
            try { await Task.WhenAll(fixtureTask, byparrTask); } catch { }
        }

        int exit = checks.All(c => c.Passed) ? 0 : 1;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outJsonPath))!);
        var payload = new
        {
            pid = Environment.ProcessId,
            result = exit,
            checks = checks.Select(c => new { criterion = c.Criterion, passed = c.Passed }).ToArray()
        };
        File.WriteAllText(outJsonPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        return exit;
    }

    static void WriteSingleFileTorrent(string path, string announce, string fileName, int length)
    {
        const int pieceLength = 16384;
        byte[] data = new byte[length];
        new Random(7).NextBytes(data);
        using var pieces = new MemoryStream();
        for (int offset = 0; offset < length; offset += pieceLength)
        {
            int count = Math.Min(pieceLength, length - offset);
            byte[] hash = SHA1.HashData(data.AsSpan(offset, count));
            pieces.Write(hash, 0, hash.Length);
        }
        byte[] pieceBytes = pieces.ToArray();
        using var ms = new MemoryStream();
        void Str(string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s);
            byte[] p = Encoding.ASCII.GetBytes($"{b.Length}:");
            ms.Write(p); ms.Write(b);
        }
        void Raw(string s) => ms.Write(Encoding.ASCII.GetBytes(s));
        Raw("d");
        Str("announce"); Str(announce);
        Str("info"); Raw("d");
        Str("length"); Raw($"i{length}e");
        Str("name"); Str(fileName);
        Str("piece length"); Raw($"i{pieceLength}e");
        Str("pieces"); Raw($"{pieceBytes.Length}:"); ms.Write(pieceBytes);
        Raw("ee");
        File.WriteAllBytes(path, ms.ToArray());
    }

    // Gone = the complete list no longer has it (a null status may only be a failed read).
    static async Task<bool> GoneAsync(DownloadsClient client, string gid)
    {
        var list = await client.ListAllPagedAsync();
        return list is { Complete: true } && list.Items.All(i => i.Gid != gid);
    }

    // Present = the complete list has it (a failed read proves nothing).
    static async Task<bool> PresentAsync(DownloadsClient client, string gid)
    {
        var list = await client.ListAllPagedAsync();
        return list is { Complete: true } && list.Items.Any(i => i.Gid == gid);
    }

    // "0", "512K" and the byte count 524288 are the same limit.
    static bool LimitIs(string value, int kbps) =>
        value == $"{kbps}K" || (long.TryParse(value, out long bytes) && bytes == kbps * 1024L);

    static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    static async Task<int> RunExeAsync(params string[] args)
    {
        var psi = new ProcessStartInfo(DownloadsClient.ExecutablePath())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p == null) return -1;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(16));
        await p.WaitForExitAsync(cts.Token);
        return p.ExitCode;
    }

    static async Task<bool> WaitUntilAsync(Func<Task<bool>> cond, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try { if (await cond()) return true; } catch { }
            await Task.Delay(200);
        }
        return false;
    }

    static async Task RunFixtureServer(int port, byte[] data128k, CancellationToken cancel)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        using var reg = cancel.Register(() => { try { listener.Stop(); } catch { } });
        while (!cancel.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(async () =>
            {
                try
                {
                    string path = ctx.Request.Url?.AbsolutePath ?? "/";
                    if (path == "/always403.bin") { ctx.Response.StatusCode = 403; ctx.Response.Close(); return; }
                    if (path == "/protected.bin")
                    {
                        string cookie = ctx.Request.Headers["Cookie"] ?? "";
                        if (!cookie.Contains("cf_clearance=ok123")) { ctx.Response.StatusCode = 403; ctx.Response.Close(); return; }
                    }
                    // Open when it is looked up, behind the bot check when it is downloaded.
                    if ((path is "/guarded.bin" or "/guarded.torrent") && ctx.Request.HttpMethod == "HEAD") { ctx.Response.ContentLength64 = path == "/guarded.bin" ? data128k.Length : linkedTorrent.Length; ctx.Response.Close(); return; }
                    if ((path is "/guarded.bin" or "/guarded.torrent") && !(ctx.Request.Headers["Cookie"] ?? "").Contains("cf_clearance=ok123")) { ctx.Response.StatusCode = 403; ctx.Response.Close(); return; }
                    ctx.Response.AddHeader("Accept-Ranges", "bytes");
                    if (path is "/slow.bin" or "/pane.bin" || path.StartsWith("/atonce/", StringComparison.Ordinal))
                    {
                        long total = data128k.Length * (path == "/pane.bin" ? 12L : path == "/slow.bin" ? 4L : 80L), from = 0;
                        // A resumed download asks for the rest.
                        if (ctx.Request.Headers["Range"] is { } range && range.StartsWith("bytes=", StringComparison.Ordinal)
                            && long.TryParse(range["bytes=".Length..].Split('-')[0], out from) && from > 0 && from < total)
                        {
                            ctx.Response.StatusCode = 206;
                            ctx.Response.AddHeader("Content-Range", $"bytes {from}-{total - 1}/{total}");
                        }
                        else from = 0;
                        ctx.Response.ContentLength64 = total - from;
                        while (from < total && !cancel.IsCancellationRequested)
                        {
                            int count = (int)Math.Min(32 * 1024, total - from);
                            await ctx.Response.OutputStream.WriteAsync(data128k.AsMemory(0, count), cancel);
                            from += count;
                            await Task.Delay(250, cancel);
                        }
                        ctx.Response.Close();
                        return;
                    }
                    // DL-11: a link to a .torrent answers a real one, which the engine would follow.
                    byte[] whole = path.EndsWith(".torrent", StringComparison.Ordinal) && linkedTorrent != null ? linkedTorrent : data128k;
                    ctx.Response.ContentLength64 = whole.Length;
                    await ctx.Response.OutputStream.WriteAsync(whole, cancel);
                    ctx.Response.Close();
                }
                catch { try { ctx.Response.Abort(); } catch { } }
            }, cancel);
        }
    }

    static async Task RunFakeByparr(int port, Action<string> onRequest, CancellationToken cancel)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        using var reg = cancel.Register(() => { try { listener.Stop(); } catch { } });
        while (!cancel.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch { break; }
            try
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                string body = await reader.ReadToEndAsync(cancel);
                string url = "";
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("url", out var u)) url = u.GetString() ?? "";
                }
                catch { }
                onRequest(url);
                string resp = JsonSerializer.Serialize(new
                {
                    status = "ok",
                    message = "Challenge solved",
                    solution = new
                    {
                        url,
                        status = 200,
                        userAgent = "PathweftTest/1.0",
                        cookies = new[] { new { name = "cf_clearance", value = "ok123", domain = "127.0.0.1", path = "/" } }
                    }
                });
                byte[] bytes = Encoding.UTF8.GetBytes(resp);
                ctx.Response.ContentType = "application/json";
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes, cancel);
                ctx.Response.Close();
            }
            catch { try { ctx.Response.Abort(); } catch { } }
        }
    }
}
#endif
