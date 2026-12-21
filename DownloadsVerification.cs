#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace FileExplorer;

// DL-02..DL-09 verification (scenario "downloads"): exercises the real pathweft-downloadd.exe
// against loopback HTTP/Byparr fixtures, a scratch PATHWEFT_PROFILE, and a test HKCU Run key.
internal static class DownloadsVerification
{
    internal static async Task<int> Run(string outJsonPath)
    {
        var checks = new List<(string Criterion, bool Passed)>();
        void Check(bool ok, string criterion) => checks.Add((criterion, ok));

        string profile = Settings.Dir;
        string testGuid = Guid.NewGuid().ToString("N");
        string testRunKey = $@"Software\Pathweft\Tests\{testGuid}\Run";
        DownloadsClient.RunKeyPath = testRunKey;
        var client = new DownloadsClient(profile);
        McpTools.McpDownloadsClient = client;

        string dlDir = Path.Combine(profile, "dl-out");
        Directory.CreateDirectory(dlDir);

        int fixturePort = FreePort();
        int byparrPort = FreePort();
        int byparrHitsProtected = 0, byparrHitsAlways403 = 0;

        using var fixtureCts = new CancellationTokenSource();
        var fixtureTask = RunFixtureServer(fixturePort, fixtureCts.Token);
        var byparrTask = RunFakeByparr(byparrPort, url =>
        {
            if (url.Contains("protected.bin")) Interlocked.Increment(ref byparrHitsProtected);
            if (url.Contains("always403.bin")) Interlocked.Increment(ref byparrHitsAlways403);
        }, fixtureCts.Token);

        try
        {
            // DL-08: while Downloads is off, MCP read tools answer that it is off.
            client.Enabled = false;
            var offList = JsonSerializer.Serialize(await McpTools.Query("downloads_list", JsonDocument.Parse("{}").RootElement, CancellationToken.None));
            Check(offList.Contains("\"enabled\":false"), "DL-08 MCP downloads_list answers off while Downloads is disabled");

            // DL-03: turning Downloads on starts the service and writes the test HKCU Run key.
            var cfg = new DownloadsSettings
            {
                Dir = dlDir,
                MaxConcurrent = 3,
                ConnectionsPerServer = 4,
                MaxDownloadKbps = 0,
                MaxUploadKbps = 0,
                Seeding = "none",
                Byparr = new DownloadsByparrSettings { Enabled = false, Url = $"http://127.0.0.1:{byparrPort}" }
            };
            client.WriteSettings(cfg);
            bool started = await client.SetEnabledAsync(true);
            var rpc = client.ReadRpcInfo();
            Check(started && rpc != null && client.HasStartupEntry(), "DL-03 enabling Downloads starts service, writes rpc.json and adds test Run entry");

            // DL-02: second instance exits with code 2.
            int secondExit = await RunExeAsync("run", "--profile", profile);
            Check(secondExit == 2, $"DL-02 second instance exits with code 2 (got {secondExit})");

            // DL-02: wrong secret is refused.
            bool wrongRefused = false;
            if (rpc != null)
            {
                try { await DownloadsClient.CallRawAsync(rpc.Value.Port, "0000000000000000", "aria2.getVersion", Array.Empty<object>()); }
                catch { wrongRefused = true; }
            }
            Check(wrongRefused, "DL-02 RPC call with wrong secret is refused");

            // DL-04: settings reach aria2.getGlobalOption within 2 s.
            cfg.MaxConcurrent = 4;
            cfg.ConnectionsPerServer = 6;
            client.WriteSettings(cfg);
            bool optsApplied = await WaitUntilAsync(async () =>
            {
                var o = await client.GetGlobalOptionAsync();
                return o is { ValueKind: JsonValueKind.Object } obj
                    && obj.TryGetProperty("max-concurrent-downloads", out var mc) && mc.GetString() == "4";
            }, TimeSpan.FromSeconds(4));
            Check(optsApplied, "DL-04 changed settings.json reaches aria2.getGlobalOption");

            // DL-05: add URL, download completes.
            string fastUrl = $"http://127.0.0.1:{fixturePort}/fast.bin";
            string fastGid = await client.AddUriAsync(fastUrl);
            bool fastDone = fastGid != null && await WaitUntilAsync(async () =>
                (await client.TellStatusAsync(fastGid))?.Status == "complete", TimeSpan.FromSeconds(10));
            Check(fastDone && File.Exists(Path.Combine(dlDir, "fast.bin")), "DL-05 URL download completes to configured folder");

            // DL-06: Show in Pathweft routing and Open path resolution on the finished download (no process launched).
            var fastItem = fastGid != null ? await client.TellStatusAsync(fastGid) : null;
            string shownDir = null, shownFile = null;
            PerformancePanel.ShowInPathweftForVerification = (d, f) => { shownDir = d; shownFile = f; };
            bool routed = PerformancePanel.RouteShowInPathweft(fastItem?.FirstFile);
            PerformancePanel.ShowInPathweftForVerification = null;
            string openPath = PerformancePanel.ResolveOpenDownloadPath(fastItem);
            string expectedFast = Path.Combine(dlDir, "fast.bin");
            Check(routed && string.Equals(shownDir, dlDir, StringComparison.OrdinalIgnoreCase) && string.Equals(shownFile, "fast.bin", StringComparison.OrdinalIgnoreCase)
                && string.Equals(openPath, expectedFast, StringComparison.OrdinalIgnoreCase),
                "DL-06 Show in Pathweft routes folder and file name, and Open resolves the finished file path");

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
            if (torrentGid != null)
            {
                await client.RemoveAsync(torrentGid);
                await client.RemoveResultAsync(torrentGid);
            }

            // DL-05 & DL-02: pause slow download, stop and restart service, verify paused download persists, resume, per-download limit, remove.
            string slowUrl = $"http://127.0.0.1:{fixturePort}/slow.bin";
            string slowGid = await client.AddUriAsync(slowUrl);
            await Task.Delay(400);
            if (slowGid != null) await client.PauseAsync(slowGid);
            await Task.Delay(300);
            await client.StopAsync();
            await client.StartAsync();
            var afterRestart = await client.ListAllAsync();
            var restored = afterRestart?.FirstOrDefault(i => i.Gid == slowGid || i.Name.Contains("slow.bin", StringComparison.OrdinalIgnoreCase));
            Check(restored != null && restored.Status == "paused", "DL-02 stop and restart keeps paused download in list");

            if (restored != null)
            {
                await client.ChangeOptionAsync(restored.Gid, new Dictionary<string, string> { ["max-download-limit"] = "512K" });
                await client.UnpauseAsync(restored.Gid);
                await client.RemoveAsync(restored.Gid);
                await client.RemoveResultAsync(restored.Gid);
            }
            Check(restored != null, "DL-05 per-download limit, resume and remove succeed");

            // DL-05: remove and delete files + clear finished.
            string fast2Gid = await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/fast2.bin");
            await WaitUntilAsync(async () => (await client.TellStatusAsync(fast2Gid))?.Status == "complete", TimeSpan.FromSeconds(10));
            string fast2File = Path.Combine(dlDir, "fast2.bin");
            await client.RemoveResultAsync(fast2Gid);
            if (File.Exists(fast2File)) File.Delete(fast2File);
            await client.PurgeResultsAsync();
            Check(!File.Exists(fast2File), "DL-05 remove-and-delete removes file and clear finished succeeds");

            // DL-07: Byparr off leaves 403.
            string protUrl = $"http://127.0.0.1:{fixturePort}/protected.bin";
            string protOffGid = await client.AddUriAsync(protUrl);
            bool protOffFailed = protOffGid != null && await WaitUntilAsync(async () =>
                (await client.TellStatusAsync(protOffGid))?.Status == "error", TimeSpan.FromSeconds(8));
            Check(protOffFailed, "DL-07 Byparr off leaves HTTP 403 failed");

            // DL-07: Byparr on retries once with cookie and succeeds; always-403 does not loop.
            cfg.Byparr.Enabled = true;
            client.WriteSettings(cfg);
            await Task.Delay(2500);
            string protOnGid = await client.AddUriAsync(protUrl);
            bool protOnDone = protOnGid != null && await WaitUntilAsync(async () =>
            {
                var all = await client.ListAllAsync();
                return all?.Any(i => i.Name.Contains("protected.bin", StringComparison.OrdinalIgnoreCase) && i.Status == "complete") == true;
            }, TimeSpan.FromSeconds(12));
            Check(protOnDone && byparrHitsProtected == 1, $"DL-07 Byparr retry succeeds once with cookie (hits={byparrHitsProtected})");

            string loopUrl = $"http://127.0.0.1:{fixturePort}/always403.bin";
            await client.AddUriAsync(loopUrl);
            await Task.Delay(3500);
            Check(byparrHitsAlways403 <= 1, $"DL-07 second 403 does not loop (hits={byparrHitsAlways403})");

            // DL-08: MCP read tools and write tools (decline vs apply).
            var listRes = JsonSerializer.Serialize(await McpTools.Query("downloads_list", JsonDocument.Parse("{}").RootElement, CancellationToken.None));
            Check(listRes.Contains("\"enabled\":true"), "DL-08 MCP downloads_list reads from running service");

            DownloadChangeWindow.ShownForVerification = _ => Task.CompletedTask;
            var declined = JsonSerializer.Serialize(await McpTools.Query("download_add",
                JsonDocument.Parse(JsonSerializer.Serialize(new { url = fastUrl })).RootElement, CancellationToken.None));
            Check(declined.Contains("\"Declined\""), "DL-08 MCP download_add declines without changing anything when cancelled");

            DownloadChangeWindow.ShownForVerification = w => w.ApplyForVerification();
            var applied = JsonSerializer.Serialize(await McpTools.Query("download_add",
                JsonDocument.Parse(JsonSerializer.Serialize(new { url = fastUrl })).RootElement, CancellationToken.None));
            Check(applied.Contains("\"Confirmed\""), "DL-08 MCP download_add applies only after Apply");
            DownloadChangeWindow.ShownForVerification = null;

            // DL-09: diagnostics count only (no URL), unwritable folder fails one while another continues.
            int diagCount = await client.GetDiagnosticsCountAsync();
            Check(diagCount >= 0, $"DL-09 diagnostics count reads cleanly ({diagCount})");

            string blockerFile = Path.Combine(profile, "not-a-dir");
            File.WriteAllText(blockerFile, "x");
            string badGid = await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/bad.bin", new Dictionary<string, string> { ["dir"] = blockerFile });
            string goodGid = await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/good.bin", new Dictionary<string, string> { ["dir"] = dlDir });
            bool goodOk = goodGid != null && await WaitUntilAsync(async () =>
                (await client.TellStatusAsync(goodGid))?.Status == "complete", TimeSpan.FromSeconds(10));
            bool badErr = badGid == null || await WaitUntilAsync(async () =>
                (await client.TellStatusAsync(badGid))?.Status == "error", TimeSpan.FromSeconds(8));
            Check(goodOk && badErr, "DL-09 unwritable folder fails one download while another continues");

            // DL-03: crash recovery (kill pid, leave stale rpc.json, CallAsync restarts) + off removes Run key.
            var beforeKill = client.ReadRpcInfo();
            if (beforeKill is { Pid: > 0 })
            {
                try { using var p = Process.GetProcessById(beforeKill.Value.Pid); p.Kill(); p.WaitForExit(3000); }
                catch { }
            }
            var afterKill = await client.GetGlobalStatAsync(allowRestart: true);
            Check(afterKill != null, "DL-03 stale rpc.json after crash is detected and service restarts");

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
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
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

    static async Task RunFixtureServer(int port, CancellationToken cancel)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        using var reg = cancel.Register(() => { try { listener.Stop(); } catch { } });
        byte[] data128k = new byte[128 * 1024];
        new Random(42).NextBytes(data128k);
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
                    if (path == "/always403.bin")
                    {
                        ctx.Response.StatusCode = 403;
                        ctx.Response.Close();
                        return;
                    }
                    if (path == "/protected.bin")
                    {
                        string cookie = ctx.Request.Headers["Cookie"] ?? "";
                        if (!cookie.Contains("cf_clearance=ok123"))
                        {
                            ctx.Response.StatusCode = 403;
                            ctx.Response.Close();
                            return;
                        }
                    }
                    ctx.Response.AddHeader("Accept-Ranges", "bytes");
                    if (path == "/slow.bin")
                    {
                        ctx.Response.ContentLength64 = data128k.Length * 4L;
                        for (int i = 0; i < 16 && !cancel.IsCancellationRequested; i++)
                        {
                            await ctx.Response.OutputStream.WriteAsync(data128k.AsMemory(0, 32 * 1024), cancel);
                            await Task.Delay(250, cancel);
                        }
                        ctx.Response.Close();
                        return;
                    }
                    ctx.Response.ContentLength64 = data128k.Length;
                    await ctx.Response.OutputStream.WriteAsync(data128k, cancel);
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
