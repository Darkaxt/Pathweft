#if DEBUG
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace FileExplorer;

// DL-18 to DL-22, DL-26 to DL-28 against the real service: engine options and restart, sign-ins, proxy, session, schedule, folders by type, Try again.
internal static partial class DownloadsVerification
{
    /// A web server that asks for a sign-in, moves on to another host name, and answers 404 until told otherwise.
    sealed class SignInFixture : IDisposable
    {
        internal const string User = "fixture-user", Password = "fixture-pass-239";
        internal readonly int Port = FreePort();
        internal readonly byte[] Data = new byte[512 * 1024];
        internal int Refused, MovedWithSignIn, MovedAsked;
        internal volatile bool Found;
        internal volatile string LastHeader;
        readonly HttpListener listener = new();

        internal SignInFixture()
        {
            new Random(21).NextBytes(Data);
            listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            listener.Prefixes.Add($"http://localhost:{Port}/");
            listener.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    HttpListenerContext c;
                    try { c = await listener.GetContextAsync(); }
                    catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                    _ = Task.Run(async () =>
                    {
                        try { await Answer(c); c.Response.Close(); }
                        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException) { }
                    });
                }
            });
        }

        internal string At(string path) => $"http://127.0.0.1:{Port}{path}";

        async Task Answer(HttpListenerContext c)
        {
            string path = c.Request.Url.AbsolutePath, sent = c.Request.Headers["Authorization"];
            bool signedIn = sent == "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(User + ":" + Password));
            if (path.StartsWith("/private/", StringComparison.Ordinal) && !signedIn)
            {
                Interlocked.Increment(ref Refused);
                c.Response.StatusCode = 401;
                c.Response.AddHeader("WWW-Authenticate", "Basic realm=\"fixture\"");
                return;
            }
            if (path == "/private/moved.bin")
            {
                c.Response.StatusCode = 302;
                c.Response.RedirectLocation = $"http://localhost:{Port}/elsewhere.bin";
                return;
            }
            if (path == "/elsewhere.bin")
            {
                Interlocked.Increment(ref MovedAsked);
                if (sent != null) Interlocked.Increment(ref MovedWithSignIn);
            }
            if (path == "/plain/listed.bin") LastHeader = c.Request.Headers["X-Pathweft-Check"] + "+" + c.Request.Headers["X-Second"];
            if (path == "/later.bin")
            {
                LastHeader = c.Request.Headers["X-Pathweft-Check"];
                if (!Found) { c.Response.StatusCode = 404; return; }
            }
            c.Response.ContentType = "application/octet-stream";
            c.Response.AddHeader("Accept-Ranges", "bytes");
            int from = 0;
            if (c.Request.Headers["Range"] is { } range && range.StartsWith("bytes=", StringComparison.Ordinal) && int.TryParse(range[6..].Split('-')[0], out from) && from > 0 && from < Data.Length)
            {
                c.Response.StatusCode = 206;
                c.Response.AddHeader("Content-Range", $"bytes {from}-{Data.Length - 1}/{Data.Length}");
            }
            else from = 0;
            c.Response.ContentLength64 = Data.Length - from;
            if (c.Request.HttpMethod == "HEAD") return;
            if (path == "/private/slow.bin")
                for (; from < Data.Length; from += 32768) { await c.Response.OutputStream.WriteAsync(Data.AsMemory(from, Math.Min(32768, Data.Length - from))); await Task.Delay(1200); } // 19 s: the service gives a download 3 s to finish before it stops
            else await c.Response.OutputStream.WriteAsync(Data.AsMemory(from));
        }

        public void Dispose() => listener.Close();
    }

    /// The least an HTTP proxy does: asks for its sign-in and answers for the host itself.
    sealed class ProxyFixture : IDisposable
    {
        internal const string User = "proxy-user", Password = "proxy-pass-239";
        internal readonly byte[] Data = new byte[32 * 1024];
        internal readonly System.Collections.Concurrent.ConcurrentQueue<string> Served = new();
        internal int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
        readonly TcpListener listener = new(IPAddress.Loopback, 0);

        internal ProxyFixture()
        {
            new Random(20).NextBytes(Data);
            listener.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync(); }
                    catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { return; }
                    _ = Task.Run(async () =>
                    {
                        using (client)
                            try { await Serve(client.GetStream()); }
                            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
                    });
                }
            });
        }

        async Task Serve(NetworkStream stream)
        {
            var head = new StringBuilder();
            var one = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                if (await stream.ReadAsync(one) == 0) return;
                head.Append((char)one[0]);
            }
            string[] lines = head.ToString().Split("\r\n");
            string[] first = lines[0].Split(' ');
            string sent = lines.FirstOrDefault(l => l.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase))?.Split(':', 2)[1].Trim();
            byte[] body = [];
            string status = "200 OK", extra = "Accept-Ranges: bytes\r\n";
            string range = lines.FirstOrDefault(l => l.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))?[13..];
            if (sent != "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(User + ":" + Password))) { status = "407 Proxy Authentication Required"; extra = "Proxy-Authenticate: Basic realm=\"fixture\"\r\n"; }
            else
            {
                Served.Enqueue(first[0] + " " + first[1]);
                string[] ends = range?.Split('-');
                int from = ends != null && int.TryParse(ends[0], out int a) && a < Data.Length ? a : 0, to = ends is { Length: 2 } && int.TryParse(ends[1], out int b) && b < Data.Length ? b : Data.Length - 1;
                body = Data[from..(to + 1)];
                if (range != null) { status = "206 Partial Content"; extra += $"Content-Range: bytes {from}-{to}/{Data.Length}\r\n"; }
            }
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{extra}Content-Type: application/octet-stream\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
            if (first[0] != "HEAD") await stream.WriteAsync(body);
        }

        public void Dispose() => listener.Stop();
    }

    /// A server that begins an answer and never ends it, on a loopback address the proxy's bypass list does not name.
    sealed class StallFixture : IDisposable
    {
        internal const string Address = "127.0.0.2";
        internal readonly System.Collections.Concurrent.ConcurrentQueue<string> Asked = new();
        internal int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
        readonly TcpListener listener = new(IPAddress.Parse(Address), 0);
        readonly CancellationTokenSource end = new();
        readonly byte[] data;

        internal StallFixture(byte[] data)
        {
            this.data = data;
            listener.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync(); }
                    catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { return; }
                    _ = Task.Run(async () =>
                    {
                        using (client)
                            try { await Serve(client.GetStream()); }
                            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
                    });
                }
            });
        }

        async Task Serve(NetworkStream stream)
        {
            var head = new StringBuilder();
            var one = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                if (await stream.ReadAsync(one) == 0) return;
                head.Append((char)one[0]);
            }
            Asked.Enqueue(head.ToString().Split('\r')[0]);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\nContent-Type: application/octet-stream\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n"));
            if (head.ToString().StartsWith("HEAD", StringComparison.Ordinal)) return;
            await stream.WriteAsync(data.AsMemory(0, 4096));
            await Task.Delay(Timeout.Infinite, end.Token);
        }

        public void Dispose() { end.Cancel(); listener.Stop(); }
    }

    static async Task RunOptionsAsync(DownloadsClient client, string profile, Action<bool, string> check)
    {
        string outDir = Path.Combine(profile, "options-out");
        Directory.CreateDirectory(outDir);
        using var site = new SignInFixture();
        using var proxy = new ProxyFixture();
        var before = client.ReadSettings();
        async Task<string> Global(string name) => await client.GetGlobalOptionAsync() is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) ? v.GetString() : null;
        async Task<DownloadItem> Item(string gid) => (await client.ListAllAsync())?.FirstOrDefault(i => i.Gid == gid);
        async Task<DownloadItem> ByName(string name) => (await client.ListAllAsync())?.FirstOrDefault(i => i.Name == name);
        async Task<string> Add(string url, string name, string dir = null) => await client.AddUriAsync(url, new Dictionary<string, string> { ["dir"] = dir ?? outDir, ["out"] = name });
        bool Is(string name, byte[] data) => File.Exists(Path.Combine(outDir, name)) && !File.Exists(Path.Combine(outDir, name + ".aria2")) && File.ReadAllBytes(Path.Combine(outDir, name)).AsSpan().SequenceEqual(data);
        try
        {
            // --- DL-19: the engine's own list, and what cannot be set ---
            var options = await client.EngineOptionsAsync();
            check(options.Length > 120 && options.All(o => o.Description.Length > 0) && options.Single(o => o.Name == "min-split-size").Default == "20M"
                && !options.Any(o => o.Name.StartsWith("rpc-", StringComparison.Ordinal) || o.Name.StartsWith("on-", StringComparison.Ordinal) || o.Name.EndsWith("-passwd", StringComparison.Ordinal) || o.Name is "dir" or "all-proxy" or "save-session"),
                $"DL-19 the engine lists its options with descriptions, without the ones Pathweft owns ({options.Length})");
            var missing = DownloadsSettingsView.FriendlyEngineOptions.Except(options.Select(o => o.Name)).ToArray();
            check(missing.SequenceEqual(missing.Intersect(["dir", "max-concurrent-downloads", "max-connection-per-server", "max-overall-download-limit", "max-overall-upload-limit", "seed-ratio", "seed-time", "all-proxy", "no-proxy"])),
                "DL-18 every engine option with a row on the page is one the engine knows: " + string.Join(", ", missing));
            var refused = await client.CheckOptionsAsync(new Dictionary<string, string> { ["max-tries"] = "many", ["retry-wait"] = "7", ["on-download-complete"] = "calc.exe" });
            check(refused.ContainsKey("max-tries") && refused.ContainsKey("on-download-complete") && !refused.ContainsKey("retry-wait"), "DL-19 a wrong value and a hook are refused with a message, a right one is not: " + string.Join("; ", refused.Select(r => r.Key + "=" + r.Value)));

            // --- DL-18, DL-19: applied while it runs; what needs a restart is said, kept and then in force ---
            string ports = $"{FreePort()}";
            client.UpdateSettings(s => { s.Engine["max-tries"] = "9"; s.Engine["listen-port"] = ports; s.Engine["on-download-complete"] = "calc.exe"; s.Seeding = "until"; s.SeedRatio = 2.5; s.SeedMinutes = 0; });
            bool live = await WaitUntilAsync(async () => await Global("max-tries") == "9" && await Global("seed-ratio") == "2.5", TimeSpan.FromSeconds(6));
            await Task.Delay(4500); // two more looks of the service: the restart must still be due
            var state = await client.StateAsync();
            check(live && state.Restart.SequenceEqual(["listen-port"]) && state.Refused.ContainsKey("on-download-complete"), $"DL-18, DL-19 a changed option is in force at once, a changed port waits for a restart, a hook from the file is refused (restart: {string.Join(", ", state.Restart)}; refused: {string.Join(", ", state.Refused.Keys)})");
            bool restarted = await client.RestartAsync();
            state = await client.StateAsync();
            check(restarted && state.Restart.Length == 0 && await Global("max-tries") == "9", "DL-18 after Restart nothing is due any more and the options are still in force");
            client.UpdateSettings(s => { foreach (string own in new[] { "max-tries", "listen-port", "on-download-complete" }) s.Engine.Remove(own); s.Seeding = "none"; });
            string standard = options.Single(o => o.Name == "max-tries").Default;
            check(await WaitUntilAsync(async () => await Global("max-tries") == standard, TimeSpan.FromSeconds(6)) && (await client.StateAsync()).Restart.SequenceEqual(["listen-port"]), "DL-19 Reset puts the engine's default back");
            await client.RestartAsync();

            // --- DL-21, DL-22: sign-ins ---
            string unknown = await Add(site.At("/private/without.bin"), "without.bin");
            bool failed = await WaitUntilAsync(async () => (await Item(unknown))?.Status == "error", TimeSpan.FromSeconds(20));
            if (unknown != null) await client.RemoveResultAsync(unknown);
            DownloadSignIns.Save("http://127.0.0.1/some/page", SignInFixture.User, SignInFixture.Password, client);
            check(failed && client.ReadSettings().Sites is [{ Host: "127.0.0.1", User: SignInFixture.User }] && RemoteCredentials.Read(DownloadsSecrets.SiteTarget("127.0.0.1")) == SignInFixture.Password && !File.ReadAllText(client.SettingsPath).Contains(SignInFixture.Password, StringComparison.Ordinal),
                "DL-21 without a sign-in the download fails; saving one keeps the password in Credential Manager only");
            await Task.Delay(2500); // the service takes changed settings within 2 s
            await Add(site.At("/private/file.bin"), "signed.bin");
            bool signedIn = await WaitUntilAsync(() => Task.FromResult(Is("signed.bin", site.Data)), TimeSpan.FromSeconds(30));
            check(signedIn && (await ByName("signed.bin"))?.ModuleNote == "Signed in", "DL-21 a site that asks gets the saved sign-in, and the row says so: " + (await ByName("signed.bin"))?.ModuleNote);
            await Add(site.At("/private/moved.bin"), "moved.bin");
            check(await WaitUntilAsync(() => Task.FromResult(Is("moved.bin", site.Data)), TimeSpan.FromSeconds(30)) && site.MovedAsked > 0 && site.MovedWithSignIn == 0, $"DL-21 a link that moves to another host arrives there without the sign-in (asked {site.MovedAsked} times, {site.MovedWithSignIn} with it)");

            await Add(site.At("/private/slow.bin"), "slow-private.bin");
            bool underWay = await WaitUntilAsync(async () => await ByName("slow-private.bin") is { Status: "active", CompletedLength: > 0 }, TimeSpan.FromSeconds(30));
            await client.StopAsync();
            string session = Path.Combine(client.DownloadsDir, "session.txt");
            string kept = File.Exists(session) ? File.ReadAllText(session) : "";
            bool clean = kept.Contains("slow.bin", StringComparison.Ordinal) && !kept.Contains("passwd", StringComparison.OrdinalIgnoreCase) && !kept.Contains(SignInFixture.Password, StringComparison.Ordinal);
            await client.StartAsync();
            check(underWay && clean && await WaitUntilAsync(() => Task.FromResult(Is("slow-private.bin", site.Data)), TimeSpan.FromSeconds(60)), $"DL-22 the session file holds no password, and the unfinished protected download signs in again after a restart and completes (under way {underWay}, clean {clean}, now {(await ByName("slow-private.bin"))?.Status} {(await ByName("slow-private.bin"))?.ErrorMessage})");

            DownloadSignIns.Save("127.0.0.1", SignInFixture.User, "wrong", client);
            await Task.Delay(2500);
            int asked = site.Refused;
            await Add(site.At("/private/wrong.bin"), "wrong.bin");
            bool said = await WaitUntilAsync(async () => await ByName("wrong.bin") is { Status: "error", ModuleNote: "The site refused the sign-in" }, TimeSpan.FromSeconds(30));
            int tries = site.Refused - asked;
            await Task.Delay(4500);
            check(said && site.Refused - asked == tries, $"DL-21 a wrong password is tried once and said, not again and again ({tries} refusals)");
            DownloadSignIns.Remove("127.0.0.1", client);
            check(client.ReadSettings().Sites.Count == 0 && !DownloadsSecrets.Saved(DownloadsSecrets.SiteTarget("127.0.0.1")), "DL-21 Remove takes the host off the list and the password out of Credential Manager");

            // --- DL-26: Try again keeps the download's own options ---
            string later = await client.AddUriAsync(site.At("/later.bin"), new Dictionary<string, string> { ["dir"] = outDir, ["out"] = "renamed-later.bin", ["header"] = "X-Pathweft-Check: 239", ["max-tries"] = "1" });
            bool notThere = await WaitUntilAsync(async () => (await Item(later))?.Status == "error", TimeSpan.FromSeconds(30));
            site.LastHeader = null;
            site.Found = true;
            string again = notThere ? await client.ResumeAsync(later) : null;
            check(again != null && await WaitUntilAsync(() => Task.FromResult(Is("renamed-later.bin", site.Data)), TimeSpan.FromSeconds(20)) && site.LastHeader == "239" && await Item(later) == null, $"DL-26 Try again adds a failed download once more with its name and headers (header: {site.LastHeader})");

            // --- DL-28: folders by type ---
            string sorted = Path.Combine(profile, "sorted-out");
            client.UpdateSettings(s => { s.Dir = sorted; s.Folders.Enabled = true; s.Folders.Rules = DownloadsSettings.DefaultFolderRules(); });
            await Task.Delay(2500);
            foreach (string name in new[] { "film.mkv", "song.flac", "pack.tar.gz", "strange.qqq" })
            {
                var (id, list) = await DownloadAdds.LookAsync(client, [site.At("/plain/" + name)], null);
                await client.AddResolvedAsync(id, list.Links, name == "song.flac" ? outDir : null, subfolders: false, torBox: false);
            }
            string[] expected = [Path.Combine(sorted, "Video", "film.mkv"), Path.Combine(outDir, "song.flac"), Path.Combine(sorted, "Archives", "pack.tar.gz"), Path.Combine(sorted, "strange.qqq")];
            check(await WaitUntilAsync(() => Task.FromResult(expected.All(File.Exists)), TimeSpan.FromSeconds(20)), "DL-28 files go into the folder of their type; an unknown type stays in the download folder and a named folder wins: missing " + string.Join(", ", expected.Where(f => !File.Exists(f)).Select(Path.GetFileName)));

            // --- DL-27: the second pair of limits ---
            var now = DateTime.Now;
            client.UpdateSettings(s => { s.Dir = before.Dir; s.Folders.Enabled = false; s.MaxDownloadKbps = 4096; s.Schedule = new() { Enabled = true, Days = [1, 2, 3, 4, 5, 6, 7], From = now.AddMinutes(-2).ToString("HH:mm"), To = now.AddMinutes(30).ToString("HH:mm"), MaxDownloadKbps = 777, MaxUploadKbps = 88 }; });
            bool limited = await WaitUntilAsync(async () => LimitIs(await Global("max-overall-download-limit"), 777) && LimitIs(await Global("max-overall-upload-limit"), 88), TimeSpan.FromSeconds(6));
            var scheduled = (await client.StateAsync()).Schedule;
            client.UpdateSettings(s => { s.Schedule.From = now.AddHours(2).ToString("HH:mm"); s.Schedule.To = now.AddHours(3).ToString("HH:mm"); });
            bool back = await WaitUntilAsync(async () => LimitIs(await Global("max-overall-download-limit"), 4096), TimeSpan.FromSeconds(6));
            check(limited && scheduled.On && scheduled.Until == now.AddMinutes(30).ToString("HH:mm") && back && !(await client.StateAsync()).Schedule.On, $"DL-27 the schedule's limits are in force in its hours and the normal ones outside (until {scheduled.Until})");

            // --- DL-20: proxy ---
            // Three downloads that were there before the proxy: one under way, one waiting for its place, one paused.
            client.UpdateSettings(s => s.MaxConcurrent = 1);
            await WaitUntilAsync(async () => await Global("max-concurrent-downloads") == "1", TimeSpan.FromSeconds(6));
            using var stall = new StallFixture(proxy.Data);
            await Add($"http://{StallFixture.Address}:{stall.Port}/running.bin", "running.bin");
            string resting = await client.AddUriAsync("http://files.pathweft.invalid/resting.bin", new Dictionary<string, string> { ["dir"] = outDir, ["out"] = "resting.bin", ["pause"] = "true" });
            await Add($"http://{StallFixture.Address}:{stall.Port}/queued.bin", "queued.bin");
            bool begun = await WaitUntilAsync(async () => await ByName("running.bin") is { Status: "active" } && await ByName("queued.bin") is { Status: "waiting" } && !stall.Asked.IsEmpty, TimeSpan.FromSeconds(20));
            DownloadsSecrets.Save(DownloadsSecrets.ProxyTarget, ProxyFixture.User, ProxyFixture.Password);
            client.UpdateSettings(s => { s.Schedule.Enabled = false; s.MaxDownloadKbps = 0; s.Proxy = new() { Enabled = true, Address = $"http://127.0.0.1:{proxy.Port}", User = ProxyFixture.User, Bypass = ["bypassed.invalid"] }; });
            await WaitUntilAsync(async () => (await Global("all-proxy"))?.Contains(proxy.Port.ToString()) == true, TimeSpan.FromSeconds(6));
            await Add("http://files.pathweft.invalid/through.bin", "through.bin");
            bool through = await WaitUntilAsync(() => Task.FromResult(Is("through.bin", proxy.Data)), TimeSpan.FromSeconds(30));
            var (_, looked) = await DownloadAdds.LookAsync(client, ["http://files.pathweft.invalid/looked.bin"], null);
            await Add("http://bypassed.invalid/direct.bin", "bypassed.bin");
            DownloadItem unreached = null;
            bool direct = await WaitUntilAsync(async () => (unreached = await ByName("bypassed.bin")) is { Status: "waiting", Again: > 0 }, TimeSpan.FromSeconds(60));
            if (direct) await client.RemoveAndDeleteAsync(unreached.Gid, false);
            string shownError = (await ByName("through.bin"))?.ErrorMessage;
            check(through && proxy.Served.Any(l => l.Contains("through.bin")) && looked.Links is [{ State: "online" }] && proxy.Served.Any(l => l.Contains("looked.bin")), $"DL-20 downloads and link checks go through the proxy with its sign-in (download {through} {shownError}, check {looked.Links.FirstOrDefault()?.State} {looked.Links.FirstOrDefault()?.Detail})");
            check(direct && !proxy.Served.Any(l => l.Contains("bypassed")), $"DL-20 a host on the bypass list does not go through the proxy (status={unreached?.Status}, error={unreached?.ErrorMessage}, again={unreached?.Again})");
            bool moved = await WaitUntilAsync(() => Task.FromResult(Is("running.bin", proxy.Data) && Is("queued.bin", proxy.Data)), TimeSpan.FromSeconds(30));
            check(begun && moved && proxy.Served.Any(l => l.Contains("running.bin")), $"DL-20 a download under way takes a proxy that is switched on (begun {begun}, {(await ByName("running.bin"))?.Status} {(await ByName("running.bin"))?.ErrorMessage})");
            check(moved && !stall.Asked.Any(l => l.Contains("queued.bin")), $"DL-20 one that waited never asks directly, also when it gets the place of the one that is changed ({(await ByName("queued.bin"))?.Status}, {stall.Asked.Count} direct requests)");
            bool stillResting = (await Item(resting))?.Status == "paused";
            await client.AddUriAsync(site.At("/plain/listed.bin"), new Dictionary<string, string> { ["dir"] = outDir, ["out"] = "listed.bin", ["pause"] = "true", ["header"] = "X-Pathweft-Check: kept, whole\nX-Second: line" });
            await client.StopAsync();
            string keptEntry = File.ReadAllText(Path.Combine(client.DownloadsDir, "session.txt"));
            await client.StartAsync();
            string restored = (await ByName("resting.bin"))?.Gid;
            if (restored != null) await client.UnpauseAsync(restored);
            check(stillResting && keptEntry.Contains("resting.bin", StringComparison.Ordinal) && !keptEntry.Contains(ProxyFixture.Password, StringComparison.Ordinal) && await WaitUntilAsync(() => Task.FromResult(Is("resting.bin", proxy.Data)), TimeSpan.FromSeconds(30)),
                $"DL-20, DL-22 a paused download stays paused, takes the proxy, and after a restart signs in to it with a password the session file does not hold ({(await ByName("resting.bin"))?.Status} {(await ByName("resting.bin"))?.ErrorMessage})");

            string listed = (await ByName("listed.bin"))?.Gid;
            if (listed != null) await client.UnpauseAsync(listed);
            check(await WaitUntilAsync(() => Task.FromResult(Is("listed.bin", site.Data)), TimeSpan.FromSeconds(30)) && !proxy.Served.Any(l => l.Contains("listed.bin")) && site.LastHeader == "kept, whole+line", $"DL-20, DL-22 a restored download keeps its address and both headers, and still goes around the proxy for a host on the bypass list (headers {site.LastHeader}, {(await ByName("listed.bin"))?.Status} {(await ByName("listed.bin"))?.ErrorMessage})");

            // --- DL-18: a file that cannot be read changes nothing ---
            string good = File.ReadAllText(client.SettingsPath);
            File.WriteAllText(client.SettingsPath, good.Replace("\"max_concurrent\": ", "\"max_concurrent\": \"many\", \"was\": ", StringComparison.Ordinal));
            bool saidSo = await WaitUntilAsync(async () => (await client.StateAsync()).Refused.ContainsKey("settings"), TimeSpan.FromSeconds(6));
            string proxyThen = await Global("all-proxy");
            File.WriteAllText(client.SettingsPath, good);
            bool readAgain = await WaitUntilAsync(async () => !(await client.StateAsync()).Refused.ContainsKey("settings"), TimeSpan.FromSeconds(6));
            check(saidSo && proxyThen?.Contains(proxy.Port.ToString()) == true && readAgain, $"DL-18, DL-20 while the settings file is damaged the settings in force stay, the proxy with them, and the page says so (said {saidSo}, proxy {proxyThen})");
            client.UpdateSettings(s => s.Proxy.Address = "nonsense");
            await WaitUntilAsync(async () => (await Global("all-proxy")) == "http://127.0.0.1:1", TimeSpan.FromSeconds(6));
            var (_, closed) = await DownloadAdds.LookAsync(client, ["http://files.pathweft.invalid/never.bin"], null);
            state = await client.StateAsync();
            check(state.Refused.TryGetValue("proxy", out var why) && closed.Links.All(l => l.State != "online"), "DL-20 a proxy address that cannot be used is said and never means a direct connection: " + why);

            // --- DL-20 to DL-22: no password in any file of the service ---
            client.UpdateSettings(s => s.Proxy = new());
            string everything = string.Concat(Directory.EnumerateFiles(client.DownloadsDir, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).Select(f =>
            {
                using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var r = new StreamReader(s);
                return r.ReadToEnd();
            }));
            string[] secret = [SignInFixture.Password, ProxyFixture.Password, Convert.ToBase64String(Encoding.UTF8.GetBytes(SignInFixture.User + ":" + SignInFixture.Password)), Convert.ToBase64String(Encoding.UTF8.GetBytes(ProxyFixture.User + ":" + ProxyFixture.Password))];
            check(everything.Length > 0 && !secret.Any(p => everything.Contains(p, StringComparison.Ordinal)), "DL-20, DL-21, DL-22 no password is in the settings, session, notes or logs");
        }
        finally
        {
            foreach (string target in new[] { DownloadsSecrets.ProxyTarget, DownloadsSecrets.SiteTarget("127.0.0.1") })
                try { DownloadsSecrets.Remove(target); } catch (System.ComponentModel.Win32Exception) { }
            client.WriteSettings(before);
            // The service reads a changed file within 2 s; until then the unusable proxy above still refuses every link.
            await WaitUntilAsync(async () => !(await client.StateAsync()).Refused.ContainsKey("proxy"), TimeSpan.FromSeconds(6));
        }
    }
}
#endif
