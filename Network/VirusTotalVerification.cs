#if DEBUG
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace FileExplorer;

// NET-99 verification: loopback VirusTotal server covering answers, caching, rate limits, damaged store and key isolation.
internal static class VirusTotalVerification
{
    static readonly TimeSpan StepLimit = TimeSpan.FromSeconds(10);

    internal static async Task RunAsync(string root, Action<bool, string> check)
    {
        Directory.CreateDirectory(root);
        string filesDir = Path.Combine(root, "files");
        string profileDir = Path.Combine(root, "profile");
        Directory.CreateDirectory(filesDir);
        Directory.CreateDirectory(profileDir);

        string originalTarget = VirusTotalKey.Target;
        string testTarget = $"Pathweft/VirusTotal/Test/{Guid.NewGuid():N}";
        string testKey = "vt-test-key-" + Guid.NewGuid().ToString("N");
        VirusTotalKey.Target = testTarget;
        VirusTotalKey.Save(testKey);

        using var server = new FakeServer();
        try
        {
            check(VirusTotalKey.Present && VirusTotalKey.Read() == testKey, "VirusTotal test key saved under test target");

            string cleanFile = WriteFile(filesDir, "clean.bin", "clean-sample");
            string maliciousFile = WriteFile(filesDir, "malicious.bin", "malicious-sample");
            string missingFile = WriteFile(filesDir, "unknown.bin", "unknown-sample");
            string busyFile = WriteFile(filesDir, "busy.bin", "busy-sample");
            string wrongKeyFile = WriteFile(filesDir, "wrongkey.bin", "wrongkey-sample");

            string cleanHash = HashOf(cleanFile);
            string maliciousHash = HashOf(maliciousFile);
            string missingHash = HashOf(missingFile);
            string busyHash = HashOf(busyFile);
            string wrongKeyHash = HashOf(wrongKeyFile);

            server.SetResponse(cleanHash, 200, ReportJson(0, 0, 60, 10, 1700000000));
            server.SetResponse(maliciousHash, 200, ReportJson(3, 1, 60, 6, 1700000100));
            server.SetResponse(missingHash, 404, "{}");
            server.SetResponse(busyHash, 429, "{}");
            server.SetResponse(wrongKeyHash, 401, "{}");

            var clock = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
            var waits = new List<TimeSpan>();
            Task FakeWait(TimeSpan delay, CancellationToken ct)
            {
                waits.Add(delay);
                clock = clock.Add(delay);
                return Task.CompletedTask;
            }

            using (var client = new VirusTotalClient(profileDir, server.BaseAddress, () => clock, FakeWait))
            {
                var clean = await client.CheckAsync(cleanFile).WaitAsync(StepLimit);
                check(clean.Status == VirusTotalStatus.Clean && clean.Engines == 70
                    && clean.Summary == "No engine of 70 finds anything"
                    && clean.Link == $"https://www.virustotal.com/gui/file/{cleanHash}",
                    "Clean file parsed with summary and link");

                var mal = await client.CheckAsync(maliciousFile).WaitAsync(StepLimit);
                check(mal.Status == VirusTotalStatus.Malicious && mal.Malicious == 3 && mal.Engines == 70
                    && mal.Summary == "3 of 70 engines call it malicious",
                    "Malicious file parsed with engine count and summary");

                var notFound = await client.CheckAsync(missingFile).WaitAsync(StepLimit);
                check(notFound.Status == VirusTotalStatus.NotFound
                    && notFound.Summary == "VirusTotal does not know this file",
                    "404 mapped to NotFound");

                var busy = await client.CheckAsync(busyFile).WaitAsync(StepLimit);
                check(busy.Status == VirusTotalStatus.Busy, "429 mapped to Busy");

                // 5th request in the same minute must wait through the fake wait delegate.
                var wrong = await client.CheckAsync(wrongKeyFile).WaitAsync(StepLimit);
                check(wrong.Status == VirusTotalStatus.WrongKey && wrong.Summary == "The key was refused",
                    "401 mapped to WrongKey");
                check(waits.Count == 1 && waits[0] >= TimeSpan.FromSeconds(59),
                    "Fifth request in a minute waited for the 60-second window");

                // Unchanged file is not asked again.
                int before = server.Requests;
                var cachedSame = await client.CheckAsync(cleanFile).WaitAsync(StepLimit);
                check(cachedSame.Status == VirusTotalStatus.Clean && server.Requests == before,
                    "Unchanged file reused from store without a second request");

                // Changed file is asked again.
                File.WriteAllText(cleanFile, "clean-sample-modified");
                File.SetLastWriteTimeUtc(cleanFile, DateTime.UtcNow.AddSeconds(5));
                string changedHash = HashOf(cleanFile);
                server.SetResponse(changedHash, 200, ReportJson(0, 0, 50, 5, 1700000200));
                check(client.Known(cleanFile) == null, "Known returns null after file changes");
                var afterChange = await client.CheckAsync(cleanFile).WaitAsync(StepLimit);
                check(afterChange.Status == VirusTotalStatus.Clean && afterChange.Engines == 55 && server.Requests == before + 1,
                    "Changed file queried again");

                // CheckAllAsync stops early on WrongKey.
                string extraFile = WriteFile(filesDir, "extra.bin", "extra-sample");
                var syncBatch = new List<VirusTotalResult>();
                await client.CheckAllAsync([wrongKeyFile, extraFile], new SyncProgress(syncBatch.Add)).WaitAsync(StepLimit);
                check(syncBatch.Count == 1 && syncBatch[0].Status == VirusTotalStatus.WrongKey,
                    "CheckAllAsync stopped early on WrongKey");
            }

            // New client on the same profile folder still serves unchanged files from the store.
            using (var client2 = new VirusTotalClient(profileDir, server.BaseAddress, () => clock, FakeWait))
            {
                int before = server.Requests;
                var known = client2.Known(maliciousFile);
                var checkedAgain = await client2.CheckAsync(maliciousFile).WaitAsync(StepLimit);
                check(known != null && known.Status == VirusTotalStatus.Malicious
                    && checkedAgain.Status == VirusTotalStatus.Malicious && server.Requests == before,
                    "New client reused cached result from virustotal.json without asking server");
            }

            // 500 a day limit persisted in store.
            string dayProfile = Path.Combine(root, "profile-day");
            Directory.CreateDirectory(dayProfile);
            File.WriteAllText(Path.Combine(dayProfile, "virustotal.json"),
                JsonSerializer.Serialize(new { Day = clock.UtcDateTime.ToString("yyyy-MM-dd"), DayCount = 500, Recent = Array.Empty<long>() }));
            using (var dayClient = new VirusTotalClient(dayProfile, server.BaseAddress, () => clock, FakeWait))
            {
                int before = server.Requests;
                var limited = await dayClient.CheckAsync(busyFile).WaitAsync(StepLimit);
                check(limited.Status == VirusTotalStatus.DayLimit
                    && limited.Summary == "Today's 500 lookups are used up"
                    && server.Requests == before,
                    "500 daily lookups limit returned DayLimit without calling server");
            }

            // An existing store can be read but not replaced while this handle is open.
            string lockedProfile = Path.Combine(root, "profile-locked");
            Directory.CreateDirectory(lockedProfile);
            string lockedStore = Path.Combine(lockedProfile, "virustotal.json");
            File.WriteAllText(lockedStore, "{}");
            using (File.Open(lockedStore, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                int requestsBefore = server.Requests;
                using var first = new VirusTotalClient(lockedProfile, server.BaseAddress, () => clock, FakeWait);
                using var restarted = new VirusTotalClient(lockedProfile, server.BaseAddress, () => clock, FakeWait);
                var initial = await first.CheckAsync(cleanFile).WaitAsync(StepLimit);
                var retry = await restarted.CheckAsync(cleanFile).WaitAsync(StepLimit);
                check(initial.Status == VirusTotalStatus.Failed && retry.Status == VirusTotalStatus.Failed
                    && server.Requests == requestsBefore, "No lookup without a saved quota reservation, even after restart");
            }

            // Damaged store is set aside as virustotal.json.damaged and rebuilt.
            string damagedProfile = Path.Combine(root, "profile-damaged");
            Directory.CreateDirectory(damagedProfile);
            File.WriteAllText(Path.Combine(damagedProfile, "virustotal.json"), "{ not valid json");
            using (var damagedClient = new VirusTotalClient(damagedProfile, server.BaseAddress, () => clock, FakeWait))
            {
                var recovered = await damagedClient.CheckAsync(maliciousFile).WaitAsync(StepLimit);
                check(recovered.Status == VirusTotalStatus.Malicious
                    && File.Exists(Path.Combine(damagedProfile, "virustotal.json.damaged")),
                    "Damaged store set aside as virustotal.json.damaged and started anew");
            }

            // No file under any profile folder contains the API key.
            bool keyLeaked = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Any(f => Shared(f).Contains(testKey, StringComparison.Ordinal));
            // Pathweft keeps some of these files open while the check runs.
            static string Shared(string f) { using var reader = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); return reader.ReadToEnd(); }
            check(!keyLeaked, "No file under the profile folder contains the VirusTotal key");
        }
        finally
        {
            VirusTotalKey.Remove();
            bool removed = !VirusTotalKey.Present;
            VirusTotalKey.Target = originalTarget;
            check(removed, "VirusTotal test key removed at the end");
        }
    }

    static string WriteFile(string dir, string name, string text)
    {
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    static string HashOf(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    static string ReportJson(int malicious, int suspicious, int harmless, int undetected, long date) =>
        JsonSerializer.Serialize(new
        {
            data = new
            {
                attributes = new
                {
                    last_analysis_date = date,
                    last_analysis_stats = new { malicious, suspicious, harmless, undetected },
                },
            },
        });

    sealed class SyncProgress(Action<VirusTotalResult> onReport) : IProgress<VirusTotalResult>
    {
        public void Report(VirusTotalResult value) => onReport(value);
    }

    sealed class FakeServer : IDisposable
    {
        readonly HttpListener listener = new();
        readonly Dictionary<string, (int Status, string Body)> responses = new(StringComparer.OrdinalIgnoreCase);
        readonly CancellationTokenSource stop = new();
        readonly Task loop;
        int requests;

        internal string BaseAddress { get; }
        internal int Requests => Volatile.Read(ref requests);

        internal FakeServer()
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
}
#endif
