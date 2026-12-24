#if DEBUG
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

// NET-99 checks for StartupPrograms, VirusTotalRunner and NetworkProtectPage.
internal static class NetworkProtectPageVerification
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    internal static async Task Run(Action<bool, string> check)
    {
        CheckStartupPrograms(check);

        string scratch = Path.Combine(Path.GetTempPath(), "Pathweft.ProtectVerify." + Guid.NewGuid().ToString("N"));
        string filesDir = Path.Combine(scratch, "files");
        string vtProfile = Path.Combine(scratch, "vt");
        Directory.CreateDirectory(filesDir);
        Directory.CreateDirectory(vtProfile);

        var prefs = NetworkPrefs.Shared;
        bool origVt = prefs.VirusTotal;
        string runFile = Path.Combine(Settings.Dir, "virustotal-run.json");
        string origRunFile = File.Exists(runFile) ? File.ReadAllText(runFile) : null;
        if (File.Exists(runFile)) File.Delete(runFile);

        string origTarget = VirusTotalKey.Target;
        string testTarget = $"Pathweft/VirusTotal/Test/{Guid.NewGuid():N}";
        string validKey = new('a', 64);
        VirusTotalKey.Target = testTarget;

        string pipeName = "Pathweft.ProtectVerify." + Guid.NewGuid().ToString("N");
        var fakeService = new FakeOptionsService(pipeName);
        using var stop = new CancellationTokenSource();
        var serving = fakeService.ServeAsync(stop.Token);
        using var netClient = new NetworkClient(pipeName);
        using var vtServer = new FakeVtServer();

        try
        {
            await CheckRunnerAsync(filesDir, vtProfile, validKey, vtServer, check);
            await CheckPageAsync(filesDir, vtProfile, validKey, vtServer, netClient, fakeService, check);
        }
        finally
        {
            stop.Cancel();
            try { await serving.WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { }
            VirusTotalKey.Remove();
            VirusTotalKey.Target = origTarget;
            prefs.VirusTotal = origVt;
            prefs.Save();
            if (origRunFile != null) File.WriteAllText(runFile, origRunFile);
            else if (File.Exists(runFile)) File.Delete(runFile);
            try { Directory.Delete(scratch, recursive: true); } catch (Exception) { }
        }
    }

    static void CheckStartupPrograms(Action<bool, string> check)
    {
        string quoted = StartupPrograms.Program("\"C:\\Program Files\\Example App\\app.exe\" --flag");
        check(string.Equals(quoted, @"C:\Program Files\Example App\app.exe", StringComparison.OrdinalIgnoreCase),
            "StartupPrograms.Program parses quoted path with spaces and arguments");

        string unquoted = StartupPrograms.Program(@"C:\Program Files\Example App\app.exe /silent");
        check(string.Equals(unquoted, @"C:\Program Files\Example App\app.exe", StringComparison.OrdinalIgnoreCase),
            "StartupPrograms.Program parses unquoted path with spaces and arguments");

        string expanded = StartupPrograms.Program(@"%SystemRoot%\System32\cmd.exe /c echo hi");
        string expectedCmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "cmd.exe");
        check(string.Equals(expanded, expectedCmd, StringComparison.OrdinalIgnoreCase),
            "StartupPrograms.Program expands environment variables");

        check(StartupPrograms.Program(@"\\192.0.2.1\share\app.exe") == null,
            "StartupPrograms.Program rejects network UNC paths");
        check(StartupPrograms.Program(@"C:\Program Files\Example App\lib.dll") == null,
            "StartupPrograms.Program ignores .dll files");

        string[] live = StartupPrograms.Files(CancellationToken.None);
        check(live != null && live.All(File.Exists),
            "StartupPrograms.Files returns without error and every returned path exists");
    }

    static async Task CheckRunnerAsync(string filesDir, string vtProfile, string validKey, FakeVtServer server, Action<bool, string> check)
    {
        string cleanFile = WriteFile(filesDir, "clean.exe", "clean-sample");
        string malFile = WriteFile(filesDir, "mal.exe", "mal-sample");
        server.SetResponse(HashOf(cleanFile), 200, ReportJson(0, 0, 60, 10));
        server.SetResponse(HashOf(malFile), 200, ReportJson(4, 0, 56, 10));

        var clock = new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.Zero);
        using var vtClient = new VirusTotalClient(vtProfile, server.BaseAddress, () => clock, (delay, _) => { clock += delay; return Task.CompletedTask; });
        using var runner = new VirusTotalRunner(_ => [cleanFile, malFile], vtClient, () => clock);

        var found = new List<VirusTotalResult>();
        runner.Found += r => found.Add(r);

        // Off = no request.
        VirusTotalKey.Save(validKey);
        NetworkPrefs.Shared.VirusTotal = false;
        NetworkPrefs.Shared.Save();
        int before = server.Requests;
        await runner.CheckAsync(byHand: false).WaitAsync(Timeout);
        check(server.Requests == before, "VirusTotalRunner makes no request while preference is off");

        // On: runs and raises Found once for malicious.
        NetworkPrefs.Shared.VirusTotal = true;
        NetworkPrefs.Shared.Save();
        await runner.CheckAsync(byHand: false).WaitAsync(Timeout);
        check(server.Requests == before + 2 && found.Count == 1 && found[0].Status == VirusTotalStatus.Malicious,
            "VirusTotalRunner checks files when enabled and raises Found once for a malicious file");

        // Second automatic run within 24 hours makes no request.
        clock = clock.AddHours(12);
        int afterFirst = server.Requests;
        await runner.CheckAsync(byHand: false).WaitAsync(Timeout);
        check(server.Requests == afterFirst, "VirusTotalRunner skips automatic run within 24 hours");

        // By hand runs again even within 24 hours, and Found is not raised a second time for the same version.
        await runner.CheckAsync(byHand: true).WaitAsync(Timeout);
        check(found.Count == 1 && runner.LastRun == clock,
            "VirusTotalRunner runs by hand within 24 hours without repeating Found for the same file version");

        // Single flight: two concurrent CheckAsync calls return the same task.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var slowRunner = new VirusTotalRunner(ct =>
        {
            gate.Task.Wait(ct);
            return [cleanFile];
        }, vtClient, () => clock);
        Task t1 = slowRunner.CheckAsync(byHand: true);
        Task t2 = slowRunner.CheckAsync(byHand: true);
        check(ReferenceEquals(t1, t2), "VirusTotalRunner CheckAsync is single-flight");
        gate.SetResult();
        await t1.WaitAsync(Timeout);
    }

    static async Task CheckPageAsync(
        string filesDir,
        string vtProfile,
        string validKey,
        FakeVtServer vtServer,
        NetworkClient netClient,
        FakeOptionsService fakeService,
        Action<bool, string> check)
    {
        string cleanFile = WriteFile(filesDir, "a_clean.exe", "page-clean");
        string notFoundFile = WriteFile(filesDir, "b_unknown.exe", "page-unknown");
        string failedFile = WriteFile(filesDir, "c_failed.exe", "page-failed");
        string suspFile = WriteFile(filesDir, "d_susp.exe", "page-susp");
        string malFile = WriteFile(filesDir, "e_mal.exe", "page-mal");

        vtServer.SetResponse(HashOf(cleanFile), 200, ReportJson(0, 0, 50, 10));
        vtServer.SetResponse(HashOf(notFoundFile), 404, "{}");
        vtServer.SetResponse(HashOf(failedFile), 500, "{}");
        vtServer.SetResponse(HashOf(suspFile), 200, ReportJson(0, 2, 50, 8));
        vtServer.SetResponse(HashOf(malFile), 200, ReportJson(5, 0, 50, 5));

        var clock = new DateTimeOffset(2026, 7, 2, 10, 0, 0, TimeSpan.Zero);
        using var vtClient = new VirusTotalClient(vtProfile, vtServer.BaseAddress, () => clock, (delay, _) => { clock += delay; return Task.CompletedTask; });
        using var runner = new VirusTotalRunner(_ => [cleanFile, notFoundFile, failedFile, suspFile, malFile], vtClient, () => clock);

        VirusTotalKey.Remove();
        var page = new NetworkProtectPage(netClient, runner) { OpenLinkForVerification = _ => { } };
        await page.RefreshAsync().WaitAsync(Timeout);

        // Malformed key is refused before storing.
        page.SaveKeyForVerification("not-a-valid-key");
        check(!VirusTotalKey.Present
            && page.KeyErrorTextForVerification == "That is not a VirusTotal key"
            && page.KeyBoxPasswordForVerification == "",
            "NetworkProtectPage refuses a malformed VirusTotal key and clears the box");

        // Valid key is saved to test target and never shown again.
        page.SaveKeyForVerification(validKey);
        check(VirusTotalKey.Present
            && VirusTotalKey.Read() == validKey
            && page.KeyBoxPasswordForVerification == ""
            && page.KeyStateTextForVerification == "Key saved",
            "NetworkProtectPage saves a valid key to Credential Manager and clears the box");

        // Results are listed worst first.
        NetworkPrefs.Shared.VirusTotal = true;
        NetworkPrefs.Shared.Save();
        await runner.CheckAsync(byHand: true).WaitAsync(Timeout);
        page.RefreshRunnerViewForVerification();
        string[] order = page.ResultFileNamesForVerification;
        check(order.SequenceEqual(["e_mal.exe", "d_susp.exe", "c_failed.exe", "b_unknown.exe", "a_clean.exe"]),
            "NetworkProtectPage lists VirusTotal results worst first");

        // Remove clears the key.
        page.RemoveKeyForVerification();
        check(!VirusTotalKey.Present && page.KeyStateTextForVerification == "No key",
            "NetworkProtectPage Remove deletes the saved VirusTotal key");

        // Rules switch sends 90 then null.
        page.UnusedAllowSwitchForVerification.IsChecked = true;
        page.UnusedAllowSwitchForVerification.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await page.PendingWorkForVerification.WaitAsync(Timeout);
        var setOn = fakeService.Requests.LastOrDefault(r => (string)r["op"] == "options_set");
        check(setOn != null && setOn["unused_allow_days"]?.GetValue<int>() == 90 && page.UnusedAllowSwitchForVerification.IsChecked == true,
            "NetworkProtectPage Rules switch sends unused_allow_days = 90 when turned on");

        page.UnusedAllowSwitchForVerification.IsChecked = false;
        page.UnusedAllowSwitchForVerification.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await page.PendingWorkForVerification.WaitAsync(Timeout);
        var setOff = fakeService.Requests.LastOrDefault(r => (string)r["op"] == "options_set");
        check(setOff != null && setOff.ContainsKey("unused_allow_days") && setOff["unused_allow_days"] == null
            && page.UnusedAllowSwitchForVerification.IsChecked == false,
            "NetworkProtectPage Rules switch sends unused_allow_days = null when turned off");

        // Refused change goes back with its error text.
        fakeService.RefuseNextError = "rules change refused for test";
        page.UnusedAllowSwitchForVerification.IsChecked = true;
        page.UnusedAllowSwitchForVerification.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await page.PendingWorkForVerification.WaitAsync(Timeout);
        check(page.UnusedAllowSwitchForVerification.IsChecked == false
            && page.RulesProblemTextForVerification.Contains("rules change refused for test"),
            "NetworkProtectPage reverts a refused Rules change and shows the service error");

        // Absent service disables only Rules; VirusTotal stays enabled.
        using var absentClient = new NetworkClient("Pathweft.ProtectVerify.Absent." + Guid.NewGuid().ToString("N"));
        var absentPage = new NetworkProtectPage(absentClient, runner) { OpenLinkForVerification = _ => { } };
        await absentPage.RefreshAsync().WaitAsync(Timeout);
        check(!absentPage.UnusedAllowSwitchForVerification.IsEnabled
            && !string.IsNullOrEmpty(absentPage.RulesProblemTextForVerification)
            && absentPage.VirusTotalSwitchForVerification.IsEnabled,
            "NetworkProtectPage disables only Rules when the service is absent");
    }

    static string WriteFile(string dir, string name, string text)
    {
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    static string HashOf(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    static string ReportJson(int malicious, int suspicious, int harmless, int undetected) =>
        JsonSerializer.Serialize(new
        {
            data = new
            {
                attributes = new
                {
                    last_analysis_date = 1700000000L,
                    last_analysis_stats = new { malicious, suspicious, harmless, undetected },
                },
            },
        });

    sealed class FakeVtServer : IDisposable
    {
        readonly HttpListener listener = new();
        readonly Dictionary<string, (int Status, string Body)> responses = new(StringComparer.OrdinalIgnoreCase);
        readonly CancellationTokenSource stop = new();
        readonly Task loop;
        int requests;

        internal string BaseAddress { get; }
        internal int Requests => Volatile.Read(ref requests);

        internal FakeVtServer()
        {
            int port;
            using (var tcp = new TcpListener(IPAddress.Loopback, 0))
            {
                tcp.Start();
                port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            }
            BaseAddress = $"http://127.0.0.1:{port}/";
            listener.Prefixes.Add(BaseAddress);
            listener.Start();
            loop = Task.Run(ServeAsync);
        }

        internal void SetResponse(string sha256, int status, string body) => responses[sha256] = (status, body);

        async Task ServeAsync()
        {
            while (!stop.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync().WaitAsync(stop.Token).ConfigureAwait(false); }
                catch (Exception) { break; }

                Interlocked.Increment(ref requests);
                string path = ctx.Request.Url?.AbsolutePath ?? "";
                string hash = path.StartsWith("/files/", StringComparison.OrdinalIgnoreCase) ? path["/files/".Length..] : "";
                var (status, body) = responses.TryGetValue(hash, out var r) ? r : (404, "{}");

                byte[] bytes = Encoding.UTF8.GetBytes(body);
                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = "application/json";
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                ctx.Response.Close();
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            try { listener.Stop(); listener.Close(); } catch (Exception) { }
            try { loop.Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { }
            stop.Dispose();
        }
    }

    sealed class FakeOptionsService(string pipeName)
    {
        int? unusedAllowDays;
        internal readonly ConcurrentQueue<JsonObject> Requests = new();
        internal string RefuseNextError;

        internal async Task ServeAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                try { await server.WaitForConnectionAsync(token).ConfigureAwait(false); }
                catch (OperationCanceledException) { server.Dispose(); return; }
                _ = Task.Run(async () =>
                {
                    using (server)
                    using (var reader = new StreamReader(server, new UTF8Encoding(false), false, 1 << 16, true))
                    {
                        try
                        {
                            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
                            {
                                var req = JsonNode.Parse(line)!.AsObject();
                                Requests.Enqueue(req);
                                string reply = Handle(req);
                                var bytes = Encoding.UTF8.GetBytes(reply + "\n");
                                await server.WriteAsync(bytes, token).ConfigureAwait(false);
                                await server.FlushAsync(token).ConfigureAwait(false);
                            }
                        }
                        catch (Exception error) when (error is IOException or OperationCanceledException) { }
                    }
                });
            }
        }

        string Handle(JsonObject req)
        {
            string op = (string)req["op"];
            if (op == "options_set")
            {
                if (RefuseNextError is { } err)
                {
                    RefuseNextError = null;
                    return JsonSerializer.Serialize(new { v = 1, ok = false, error = err });
                }
                if (req.ContainsKey("unused_allow_days"))
                    unusedAllowDays = req["unused_allow_days"]?.GetValue<int>();
            }
            return JsonSerializer.Serialize(new
            {
                v = 1,
                ok = true,
                options = new
                {
                    alerts = Array.Empty<string>(),
                    event_log = false,
                    excluded_apps = Array.Empty<long>(),
                    exclude_local = false,
                    unused_allow_days = unusedAllowDays,
                },
                problems = new Dictionary<string, string>(),
            });
        }
    }
}
#endif
