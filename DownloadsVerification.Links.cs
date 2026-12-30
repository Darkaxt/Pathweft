#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileExplorer;

// DL-13, DL-14, DL-16, DL-17: pages, shares, containers, TorBox and Click'n'Load, all answered from this PC
// (native/pathweft-downloads/src/testing.rs). The TorBox key is a made-up one under a test credential.
internal static partial class DownloadsVerification
{
    const string TestKey = "test-key-0123456789";

    /// The web of these checks: one server that plays every host.
    sealed partial class LinksFixture : IDisposable
    {
        internal readonly int Port = FreePort(), ClickPort = FreePort();
        internal readonly string Credential = "Pathweft/TorBox/Test/" + Guid.NewGuid().ToString("N");
        internal readonly byte[] Data = new byte[96 * 1024];
        readonly HttpListener listener = new();
        readonly string realTarget = TorBoxKey.Target, realSecrets = DownloadsSecrets.TargetPrefix;
        internal readonly string Secrets = "Pathweft/Downloads/Test/" + Guid.NewGuid().ToString("N") + "/";
        internal int FreshPages, DeadPages, ProgramPages, SecondRangeStart = -1, Creates, CacheLookups, Lists, DlcRequests;
        volatile bool expired;
        internal volatile bool Revived;
        internal volatile bool Busy = true; // DL-46: the site answers 503
        internal volatile bool Allowed; // DL-32: the site's own server has an address
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> gates = new();
        internal int Gates(string name) => gates.GetValueOrDefault(name);
        internal int OnceStart = -1; // HOST-13: where the second one-time address was asked to begin
        internal bool KeySeenElsewhere, TorBoxDown, MediaFireOnTorBox;
        internal byte[] ListTorrent = []; // PROG-15: the torrent a link list names
        internal readonly List<string> Created = [];

        /// The names the service counts as having an address, one in a line (DL-32).
        internal static string NamesFile(string profile) => Path.Combine(profile, "names.txt");

        internal LinksFixture(string profile)
        {
            new Random(9).NextBytes(Data);
            listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            listener.Start();
            _ = Task.Run(Serve);
            TorBoxKey.Target = Credential;
            DownloadsSecrets.TargetPrefix = Secrets;
            Environment.SetEnvironmentVariable("PATHWEFT_DOWNLOADS_TEST", JsonSerializer.Serialize(new
            {
                credential = Credential, clicknload = ClickPort, secrets = Secrets, busywait = 5, names = NamesFile(profile),
                routes = new Dictionary<string, int> { ["api.torbox.app"] = Port, ["www.mediafire.com"] = Port, ["service.jdownloader.org"] = Port, [AskingHost] = Port, [OtherHost] = Port, [MegaApi] = Port }
            }));
        }

        internal string At(string path) => $"http://127.0.0.1:{Port}{path}";

        async Task Serve()
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await listener.GetContextAsync(); }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                _ = Task.Run(async () =>
                {
                    try { await Answer(c); c.Response.Close(); }
                    catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException) { try { c.Response.Abort(); } catch (ObjectDisposedException) { } }
                });
            }
        }

        static async Task Send(HttpListenerContext c, string text, int status = 200, string kind = null)
        {
            byte[] b = Encoding.UTF8.GetBytes(text);
            c.Response.StatusCode = status;
            c.Response.ContentType = kind ?? (text.StartsWith('{') ? "application/json" : "text/html");
            c.Response.ContentLength64 = b.Length;
            if (c.Request.HttpMethod != "HEAD") await c.Response.OutputStream.WriteAsync(b);
        }

        async Task SendFile(HttpListenerContext c, int cutAt = int.MaxValue)
        {
            int from = 0;
            c.Response.AddHeader("Accept-Ranges", "bytes");
            c.Response.ContentType = "application/octet-stream";
            if (c.Request.Headers["Range"] is { } range && range.StartsWith("bytes=", StringComparison.Ordinal) && int.TryParse(range[6..].Split('-')[0], out from) && from > 0)
            {
                c.Response.StatusCode = 206;
                c.Response.AddHeader("Content-Range", $"bytes {from}-{Data.Length - 1}/{Data.Length}");
            }
            c.Response.ContentLength64 = Data.Length - from;
            if (c.Request.HttpMethod == "HEAD") return;
            int until = Math.Min(Data.Length, cutAt);
            for (int at = from; at < until; at += 8192)
            {
                await c.Response.OutputStream.WriteAsync(Data.AsMemory(at, Math.Min(8192, until - at)));
                await c.Response.OutputStream.FlushAsync();
                if (cutAt < Data.Length) await Task.Delay(120);
            }
            if (until < Data.Length) throw new IOException("the link stops working here");
        }

        async Task Answer(HttpListenerContext c)
        {
            string host = c.Request.Headers["X-Pathweft-Host"] ?? "", path = c.Request.Url!.AbsolutePath;
            string body = c.Request.HasEntityBody ? await new StreamReader(c.Request.InputStream, Encoding.Latin1).ReadToEndAsync() : "";
            string everything = c.Request.RawUrl + body + string.Concat(c.Request.Headers.AllKeys.Select(k => c.Request.Headers[k]));
            if (host != "api.torbox.app" && everything.Contains(TestKey, StringComparison.Ordinal)) KeySeenElsewhere = true;
            switch (host)
            {
                case "api.torbox.app": await TorBox(c, path, body); return;
                case "service.jdownloader.org":
                    DlcRequests++;
                    await Send(c, $"<rc>{Convert.ToBase64String(Ecb(Convert.FromHexString("447e787351e60e2c6a96b3964be0c9bd"), Encoding.ASCII.GetBytes(Convert.ToBase64String(DlcKey))))}</rc>");
                    return;
                case "www.mediafire.com": await MediaFire(c, path); return;
                case MegaApi: await Mega(c, path, body); return;
                case AskingHost:
                    if (path == "/picture.png") { byte[] png = Convert.FromBase64String(AskedPicture); c.Response.ContentType = "image/png"; c.Response.ContentLength64 = png.Length; await c.Response.OutputStream.WriteAsync(png); }
                    else if (path == "/answer") await Send(c, body == "text=AB12" ? At("/files/asked.bin") : "wrong", body == "text=AB12" ? 200 : 403, "text/plain");
                    else if (path is "/once" or "/named") await Send(c, At($"{path}/{gates.AddOrUpdate(path, 1, (_, n) => n + 1)}/f"), kind: "text/plain");
                    else if (path.StartsWith("/gate/", StringComparison.Ordinal))
                    {
                        string name = path["/gate/".Length..]; gates.AddOrUpdate(name, 1, (_, n) => n + 1);
                        await Send(c, name == "ads" && Allowed ? At("/files/ads.bin") : $"https://{name}.{BlockedNames}/{name}.bin", kind: "text/plain");
                    }
                    else await Send(c, "<p>Not found</p>", 404);
                    return;
            }
            string page = path switch
            {
                "/share/" => "<html><head><title>Index of /share</title></head><body><a href=\"?C=N\">Name</a><a href=\"../\">Parent Directory</a><a href=\"a.bin\">a.bin</a><a href=\"gone.bin\">gone.bin</a><a href=\"sub/\">sub/</a></body></html>",
                "/empty.html" => "<html><head><title>Nothing here</title></head><body><p>Text only.</p></body></html>",
                "/share/sub/" => "<html><head><title>Index of /share/sub</title></head><body><a href=\"../\">Parent Directory</a><a href=\"b.bin\">b.bin</a></body></html>",
                "/post.html" => "<html><head><title>Fixture post</title></head><body><a href=\"/about.html\">About</a><a href=\"/files/one.zip\">One</a><a href=\"https://www.mediafire.com/file/freshkey/fresh.bin/file\">Mirror</a></body></html>",
                "/page-magnet" => $"<html><body><a href=\"magnet:?xt=urn:btih:{MagnetHash}&amp;dn=FromPage\">Magnet</a></body></html>",
                _ => null
            };
            if (page != null) await Send(c, page);
            else if (path.StartsWith("/mega/", StringComparison.Ordinal)) await MegaContent(c);
            else if (path.Contains("gone", StringComparison.Ordinal)) await Send(c, "<p>Not found</p>", 404);
            else if (path.StartsWith("/once/", StringComparison.Ordinal) || path.StartsWith("/named/", StringComparison.Ordinal))
            {
                // One request of any kind, then the address is used up, as 1Fichier's are. The first of /once is cut off on the way.
                if (gates.AddOrUpdate(path, 1, (_, n) => n + 1) > 1) { await Send(c, "used up", 410); return; }
                if (path == "/once/2/f" && c.Request.Headers["Range"] is { } from && int.TryParse(from["bytes=".Length..].Split('-')[0], out int start)) OnceStart = start;
                if (path.StartsWith("/named/", StringComparison.Ordinal)) c.Response.AddHeader("Content-Disposition", "attachment; filename=\"from-answer.bin\"");
                await SendFile(c, path == "/once/1/f" ? 40 * 1024 : int.MaxValue);
            }
            else if (path == "/busy/busy.bin" && Busy) { gates.AddOrUpdate("busy", 1, (_, n) => n + 1); await Send(c, "come back later", 503); }
            else if (path == "/busy/busy.bin") await SendFile(c, int.MaxValue);
            else if (path.StartsWith("/half/", StringComparison.Ordinal)) { c.Response.ContentType = "application/octet-stream"; c.Response.ContentLength64 = Data.Length / 2; if (c.Request.HttpMethod != "HEAD") await c.Response.OutputStream.WriteAsync(Data.AsMemory(0, Data.Length / 2)); }
            else if (path == "/lists/pack.torrent") { c.Response.ContentType = "application/x-bittorrent"; c.Response.ContentLength64 = ListTorrent.Length; if (c.Request.HttpMethod != "HEAD") await c.Response.OutputStream.WriteAsync(ListTorrent); }
            else if (path == "/challenge.html") await Send(c, "<p>Just a moment</p>", 403);
            else if (path == "/expire/1/fresh.bin") 
            {
                // It works until a download was cut off in the middle, however often it was asked for before.
                if (expired) await Send(c, "expired", 403);
                else try { await SendFile(c, 40 * 1024); } catch (IOException) { expired = true; throw; }
            }
            else if (path == "/expire/2/fresh.bin") { if (c.Request.Headers["Range"] is { } r && r.StartsWith("bytes=", StringComparison.Ordinal) && int.TryParse(r[6..].Split('-')[0], out int at)) SecondRangeStart = Math.Max(SecondRangeStart, at); await SendFile(c); }
            else if (path.StartsWith("/dead/", StringComparison.Ordinal) || path == "/renewed/1/fresh.bin") await Send(c, "expired", 403);
            else await SendFile(c);
        }

        async Task MediaFire(HttpListenerContext c, string path)
        {
            if (path.EndsWith("/file/get_info.php", StringComparison.Ordinal))
            {
                string key = c.Request.QueryString["quick_key"];
                await Send(c, JsonSerializer.Serialize(new { response = new { result = "Success", file_info = new { quickkey = key, filename = key == "deadkey" ? "dead.bin" : "fresh.bin", size = Data.Length.ToString(), privacy = "public" } } }));
                return;
            }
            if (path.Contains("programkey", StringComparison.Ordinal))
            {
                // Its first address no longer works, the next one does.
                await Send(c, $"<html><a class=\"input\" href=\"{At($"/renewed/{Interlocked.Increment(ref ProgramPages)}/fresh.bin")}\" id=\"downloadButton\">Download</a></html>");
                return;
            }
            bool dead = path.Contains("deadkey", StringComparison.Ordinal);
            int n = dead ? Interlocked.Increment(ref DeadPages) : Interlocked.Increment(ref FreshPages);
            await Send(c, $"<html><a class=\"input\" href=\"{At(dead ? Revived ? "/alive/dead.bin" : $"/dead/{n}/dead.bin" : $"/expire/{Math.Min(n, 2)}/fresh.bin")}\" id=\"downloadButton\">Download</a></html>");
        }

        async Task TorBox(HttpListenerContext c, string path, string body)
        {
            if (TorBoxDown) throw new IOException("TorBox is down");
            bool allowed = c.Request.Headers["Authorization"] == "Bearer " + TestKey || path.EndsWith("/requestdl", StringComparison.Ordinal) && c.Request.QueryString["token"] == TestKey;
            if (!allowed) { await Send(c, "{\"success\":false,\"error\":\"BAD_TOKEN\",\"detail\":\"The provided token is invalid.\",\"data\":null}", 401); return; }
            object data;
            string[] created;
            lock (Created) created = [.. Created];
            switch (path["/v1/api".Length..])
            {
                case "/user/me": data = new { plan = 2 }; break;
                case "/webdl/hosters": data = new object[] { new { name = "Fixture host", domains = MediaFireOnTorBox ? new[] { "rapid-fixture.example", "www.mediafire.com" } : new[] { "rapid-fixture.example" }, status = true, type = "hoster", note = "Links requiring login will not work.", daily_link_limit = 50, daily_link_used = 2, daily_bandwidth_limit = 1L << 40, daily_bandwidth_used = 0 },
                    new { name = "Closed host", domains = new[] { "closed-fixture.example" }, status = false, type = "hoster", note = (string)null, daily_link_limit = 0, daily_link_used = 0 },
                    new { name = "Busy host", domains = new[] { "busy-fixture.example" }, status = true, type = "hoster", daily_link_limit = 10, daily_link_used = 12 },
                    new { name = "Video site", domains = new[] { "video-fixture.example" }, status = true, type = "stream", daily_link_limit = 0, daily_link_used = 0 } }; break;
                case "/torrents/checkcached": Interlocked.Increment(ref CacheLookups); data = new Dictionary<string, object> { [MagnetHash] = new { name = "Fixture film" } }; break;
                case "/queued/getqueued": data = Array.Empty<object>(); break;
                case "/torrents/createtorrent":
                    Interlocked.Increment(ref Creates);
                    lock (Created) Created.Add("torrent");
                    data = new { torrent_id = 71, hash = MagnetHash };
                    break;
                case "/webdl/createwebdownload":
                    Interlocked.Increment(ref Creates);
                    lock (Created) Created.Add("web");
                    data = new { webdownload_id = 72, hash = "abcd" };
                    break;
                case "/torrents/mylist":
                    // First still fetching, then ready.
                    bool ready = Interlocked.Increment(ref Lists) > 3;
                    data = !created.Contains("torrent") ? [] : new object[] { new { id = 71, hash = MagnetHash, name = "Fixture film", size = Data.Length * 2, progress = ready ? 1.0 : 0.5, download_speed = 1000, download_state = ready ? "completed" : "downloading", download_present = ready, download_finished = ready,
                        files = ready ? new[] { new { id = 0, name = "Fixture film/film.bin", short_name = "film.bin", size = Data.Length }, new { id = 1, name = "Fixture film/extras/notes.bin", short_name = "notes.bin", size = Data.Length } } : null } };
                    break;
                case "/webdl/mylist":
                    data = !created.Contains("web") ? [] : new object[] { new { id = 72, hash = "abcd", original_url = "https://rapid-fixture.example/file/9/hosted.bin", name = "hosted.bin", size = Data.Length, progress = 1.0, download_state = "cached", cached = true, download_present = true, download_finished = true, files = new[] { new { id = 0, name = "hosted.bin", short_name = "hosted.bin", size = Data.Length } } } };
                    break;
                case "/torrents/requestdl" or "/webdl/requestdl": data = At($"/cdn/{c.Request.QueryString["torrent_id"] ?? c.Request.QueryString["web_id"]}-{c.Request.QueryString["file_id"]}.bin"); break;
                default: await Send(c, "{\"success\":false,\"error\":\"ENDPOINT_NOT_FOUND\",\"detail\":\"" + path + "\"}", 404); return;
            }
            await Send(c, JsonSerializer.Serialize(new { success = true, error = (string)null, detail = "", data }));
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("PATHWEFT_DOWNLOADS_TEST", null);
            try { RemoteCredentials.Delete(Credential); } catch (System.ComponentModel.Win32Exception) { }
            TorBoxKey.Target = realTarget;
            DownloadsSecrets.TargetPrefix = realSecrets;
            listener.Close();
        }
    }

    const string MagnetHash = "00112233445566778899aabbccddeeff00112233";
    static readonly byte[] DlcKey = "fedcba9876543210"u8.ToArray();

    static byte[] Zeroed(byte[] b) { Array.Resize(ref b, (b.Length + 15) / 16 * 16); return b; }
    static byte[] Ecb(byte[] key, byte[] data) { using var aes = Aes.Create(); aes.Key = key; return aes.EncryptEcb(Zeroed(data), PaddingMode.None); }
    static byte[] Cbc(byte[] key, byte[] data) { using var aes = Aes.Create(); aes.Key = key; return aes.EncryptCbc(Zeroed(data), key, PaddingMode.None); }

    static string MakeDlc(string package, params string[] links)
    {
        static string B(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
        string xml = $"<dlc><content><package name=\"{B(package)}\">{string.Concat(links.Select(l => $"<file><url>{B(l)}</url></file>"))}</package></content></dlc>";
        return Convert.ToBase64String(Cbc(DlcKey, Encoding.ASCII.GetBytes(B(xml)))) + new string('K', 88);
    }

    static async Task<JsonElement> ToolAsync(string tool, object args) =>
        JsonDocument.Parse(JsonSerializer.Serialize(await McpTools.Query(tool, JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement, CancellationToken.None))).RootElement;

    /// DL-34: Resume and Resume all on a failed download, and what a restart of the service gives it.
    static async Task ResumeFailedAsync(DownloadsClient client, LinksFixture web, Func<bool> whole, Action<bool, string> check)
    {
        var panel = new PerformancePanel { DownloadsClientInstance = client };
        panel.BuildDownloadsForVerification();
        async Task<bool> FailedAfter(int pages)
        {
            bool failed = await WaitUntilAsync(async () => web.DeadPages == pages && ((await client.ListAllAsync()) ?? []).Any(i => i.Name == "dead.bin" && i.Status == "error" && !DownloadsClient.IsJob(i.Gid)), TimeSpan.FromSeconds(30));
            await Task.Delay(3000);
            return failed && web.DeadPages == pages;
        }
        async Task<string> Press(string name)
        {
            await panel.RefreshDownloadsAsync();
            var list = panel.DownloadsListForVerification;
            list.SelectedItem = list.Items.OfType<DownloadRow>().FirstOrDefault(r => r.Item.Name == name);
            return list.SelectedItem == null ? name + " is not in the list" : await panel.ResumeForVerification(all: false);
        }
        string done = await Press("fresh.bin"), said = await Press("dead.bin");
        check(done == "Only a paused or failed download can be resumed." && string.IsNullOrEmpty(said) && await FailedAfter(3),
            $"DL-34 Resume on a failed download asks its page for a new address once and shows no engine text (asked {web.DeadPages} times; \"{done}\", \"{said}\")");
        bool restarted = await client.StopAsync() && await client.StartAsync();
        check(restarted && await FailedAfter(4), $"DL-34 after a restart of the service it is asked for once more by itself, not in a loop (asked {web.DeadPages} times)");
        web.Revived = true;
        await panel.RefreshDownloadsAsync();
        said = await panel.ResumeForVerification(all: true);
        check(string.IsNullOrEmpty(said) && await WaitUntilAsync(() => Task.FromResult(whole()), TimeSpan.FromSeconds(30)), $"DL-34 Resume all starts failed downloads too, and the file arrives whole: {said}");
    }

    static string Shape(IEnumerable<ResolvedLink> links) => string.Join("; ", links.Select(l => $"{l.Package}|{l.ShownName}|{l.State}|{l.Size}"));

    static async Task RunLinksAsync(DownloadsClient client, LinksFixture web, string profile, string pictures, Action<bool, string> check)
    {
        string outDir = Path.Combine(profile, "links-out");
        Directory.CreateDirectory(outDir);
        int size = web.Data.Length;
        async Task<(string Id, ResolvedList List)> Look(string text, string file = null) => await DownloadAdds.LookAsync(client, [text], file);
        bool Whole(string path) => File.Exists(path) && !File.Exists(path + ".aria2") && File.ReadAllBytes(path).AsSpan().SequenceEqual(web.Data);
        async Task<DownloadItem[]> Rows() => [.. (await client.ListAllAsync()) ?? []];

        // --- DL-13: what links lead to ---
        var (shareId, share) = await Look(web.At("/share/"));
        check(Shape(share.Links) == $"share|a.bin|online|{size}; share|gone.bin|offline|; share|sub\\b.bin|online|{size}" && share.Links.Count(l => l.Wanted) == 2,
            "DL-13 a folder page lists its files with sizes, its subfolder, and a dead link as gone: " + Shape(share.Links));

        var added = await client.AddResolvedAsync(shareId, share.Links.Where(l => l.Wanted).ToArray(), outDir, subfolders: true, torBox: false);
        check(added.Gids.Count == 2 && await WaitUntilAsync(() => Task.FromResult(Whole(Path.Combine(outDir, "share", "a.bin")) && Whole(Path.Combine(outDir, "share", "sub", "b.bin"))), TimeSpan.FromSeconds(15)),
            "DL-13 the chosen files land in a folder for the package, subfolders kept");

        string dlc = Path.Combine(profile, "set.dlc");
        File.WriteAllText(dlc, MakeDlc("Fixture set", web.At("/files/one.zip"), web.At("/files/two.zip")));
        var (_, container) = await Look("", dlc);
        check(container.Links.Length == 2 && container.Links.All(l => l.Package == "Fixture set" && l.State == "offline" && l.Detail.Contains("local network")) && web.DlcRequests == 1,
            "DL-13 a DLC gives its package and links, and a link in it to this PC is listed but not opened: " + Shape(container.Links));

        var tool = await ToolAsync("find_download_links", new { text = web.At("/post.html") + " " + web.At("/plain/direct.bin") });
        var files = tool.GetProperty("packages").EnumerateArray().SelectMany(p => p.GetProperty("files").EnumerateArray().Select(f => (Package: p.GetProperty("name").GetString(), Name: f.GetProperty("name").GetString(), Host: f.GetProperty("host").GetString()))).ToArray();
        check(files.Length == 3 && files.Contains(("Fixture post", "one.zip", "127.0.0.1")) && files.Contains(("Fixture post", "fresh.bin", "MediaFire")) && files.Contains((null, "direct.bin", "127.0.0.1")),
            $"DL-13 find_download_links lists a page's files, a host's file and a plain link, and adds nothing: {string.Join("; ", files)}");

        // --- DL-13: the Add box ---
        var dialog = DownloadAddDialog.MakeForVerification(client, outDir);
        dialog.Show();
        dialog.LinksForVerification.Text = web.At("/share/") + "\n" + web.At("/post.html") + "\nmagnet:?xt=urn:btih:" + MagnetHash + "&dn=Fixture+film";
        bool looked = await WaitUntilAsync(() => Task.FromResult(dialog.DoneForVerification && dialog.RowsForVerification.Length == 6), TimeSpan.FromSeconds(20));
        await Picture(dialog, Path.Combine(pictures, "downloads-add-box.png"));
        var boxRows = dialog.RowsForVerification;
        check(looked && boxRows.Single(r => r.Name == "gone.bin") is { Take: false } && boxRows.Count(r => r.Take) == 5 && dialog.SummaryForVerification.StartsWith("5 files chosen", StringComparison.Ordinal) && dialog.SubfoldersForVerification.Visibility == Visibility.Visible
            && dialog.TorBoxForVerification.Visibility == Visibility.Collapsed && dialog.PasswordRowForVerification == Visibility.Collapsed,
            $"DL-13 the Add box shows the files as they are typed, a dead one not taken, and only the choices that apply: {dialog.SummaryForVerification}");
        foreach (var r in boxRows) r.Take = r.Name == "one.zip";
        await dialog.AddForVerification();
        check(dialog.Request is { Links.Length: 1 } one && one.Links[0].Name == "one.zip" && one.Folder == outDir, "DL-13 Add takes only the files left checked");
        dialog.Close();
        var boxAdded = await dialog.Request.AddAsync(client);
        check(boxAdded.Gids.Count == 1 && await WaitUntilAsync(() => Task.FromResult(Whole(Path.Combine(outDir, "one.zip"))), TimeSpan.FromSeconds(15)), "DL-13 and it lands in the chosen folder");

        // --- HOST-17: what is no file cannot be chosen, and one whose list comes later says when to look again ---
        long later = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
        ResolvedLink Share(int n, string name, string detail, long? at = null) => new(n, null, name, "", null, "unknown", "Mega", "https://mega.nz/folder/" + n, detail, "no", false, "host", NoFile: true, RetryAt: at);
        ResolvedLink folderLater = Share(0, "Shared", "The transfer limit is reached", later), keyless = Share(1, "Other", "The Mega link has no key. The link needs its password: the key, which is the part after #");
        ResolvedLink real = new(2, null, "real.bin", "", 5, "online", "Mega", "https://mega.nz/file/2", null, "no", false, "host"), silent = new(3, null, "page.bin", "", null, "unknown", "a.example", "https://a.example/page.bin", "The site answered HTTP 503", "no", false, "file", NoFile: true);
        var shares = DownloadAddDialog.MakeForVerification(client, outDir);
        shares.LinksForVerification.Text = "https://mega.nz/folder/0";
        shares.ShowForVerification(new(true, 4, 4, null, [folderLater, keyless, real, silent]));
        var shareRows = shares.RowsForVerification;
        bool first = shareRows.Select(r => r.Take).SequenceEqual([false, false, true, true]) && shareRows[0].StateText.Contains("look again after", StringComparison.Ordinal) && shares.PasswordRowForVerification == Visibility.Visible;
        shares.AllForVerification = false;
        shares.AllForVerification = true;
        bool allTaken = shareRows.Select(r => r.Take).SequenceEqual([false, false, true, true]) && shares.AllForVerification == true;
        shareRows[2].Take = false;
        shares.ShowForVerification(new(true, 4, 4, null, [folderLater with { NoFile = false, RetryAt = null, State = "online", Detail = null }, keyless, real, silent]));
        check(first && allTaken && shares.RowsForVerification.Select(r => r.Take).SequenceEqual([true, false, false, true]),
            $"HOST-17 the Add box does not offer a share without files as a file, says when to look again, and takes its files then: {string.Join("; ", shareRows.Select(r => r.Take + " " + r.StateText))}");
        shares.Close();
        // A list a page sent: the box has no links to look at again, so it does not offer that and keeps the list.
        var sent = DownloadAddDialog.MakeForVerification(client, outDir);
        sent.ShowForVerification(new(true, 3, 3, null, [folderLater, keyless, real]));
        var sentRows = sent.RowsForVerification;
        check(sent.PasswordRowForVerification == Visibility.Collapsed && sentRows.Select(r => r.Take).SequenceEqual([false, false, true]) && sentRows[0].StateText.Contains("send the link again after", StringComparison.Ordinal) && sentRows[1].StateText.Contains("by itself", StringComparison.Ordinal),
            $"HOST-17 a list from a page keeps its files and says what to do about the rest: {string.Join("; ", sentRows.Select(r => r.Take + " " + r.StateText))}");
        sent.Close();

        // --- DL-16: links that expire ---
        var (freshId, fresh) = await Look("https://www.mediafire.com/file/freshkey/fresh.bin/file https://www.mediafire.com/file/deadkey/dead.bin/file");
        await client.AddResolvedAsync(freshId, fresh.Links, outDir, subfolders: false, torBox: false);
        bool resumed = await WaitUntilAsync(() => Task.FromResult(Whole(Path.Combine(outDir, "fresh.bin"))), TimeSpan.FromSeconds(60));
        bool noted = (await Rows()).Any(i => i.Name == "fresh.bin" && i.Status == "complete" && i.ModuleNote == "Fresh link");
        check(resumed && noted && web.FreshPages == 2 && web.SecondRangeStart > 0,
            $"DL-16 a link that stops working is asked for again once and the file goes on where it was (asked {web.FreshPages} times, went on at {web.SecondRangeStart})");
        bool gaveUp = await WaitUntilAsync(async () => web.DeadPages == 2 && (await Rows()).Any(i => i.Name == "dead.bin" && i.Status == "error"), TimeSpan.FromSeconds(30));
        await Task.Delay(5000);
        check(gaveUp && web.DeadPages == 2, $"DL-16 a link that stays dead is asked for again once, not in a loop (asked {web.DeadPages} times)");
        await ResumeFailedAsync(client, web, () => Whole(Path.Combine(outDir, "dead.bin")), check);

        // --- DL-46: a busy site ---
        // Every list from the add to the arrival, not only those that are waited for.
        var seen = new List<string>();
        using var watched = new CancellationTokenSource();
        async Task WatchAsync()
        {
            while (!watched.IsCancellationRequested)
            {
                var all = await client.ListAllPagedAsync();
                if (all is { Complete: true }) seen.Add(string.Join("+", all.Items.Where(i => i.Name == "busy.bin").Select(i => i.Status)));
                await Task.Delay(60);
            }
        }
        var watch = WatchAsync();
        await client.AddUriAsync(web.At("/busy/busy.bin"), new Dictionary<string, string> { ["dir"] = outDir, ["max-tries"] = "1" });
        DownloadItem[] BusyRows(DownloadItem[] all) => [.. all.Where(i => i.Name == "busy.bin")];
        var line = new DownloadRow();
        bool waits = await WaitUntilAsync(async () =>
        {
            if (BusyRows(await Rows()) is not [{ Status: "waiting", Again: > 0 } one]) return false;
            line.Update(one, null);
            return true;
        }, TimeSpan.FromSeconds(30));
        bool askedAgain = await WaitUntilAsync(() => Task.FromResult(web.Gates("busy") >= 2), TimeSpan.FromSeconds(30));
        web.Busy = false;
        bool came = await WaitUntilAsync(() => Task.FromResult(Whole(Path.Combine(outDir, "busy.bin"))), TimeSpan.FromSeconds(40));
        bool single = await WaitUntilAsync(async () => BusyRows(await Rows()) is [{ Status: "complete" }], TimeSpan.FromSeconds(10));
        watched.Cancel();
        await watch;
        check(seen.Count > 20 && seen.All(s => !s.Contains('+') && s != "error"), $"DL-46 no list on the way shows it as failed or twice ({seen.Count} lists: {string.Join(", ", seen.Distinct())})");
        check(waits && askedAgain && came && single && line.StatusText.StartsWith("Waiting (", StringComparison.Ordinal) && line.StatusText.Contains("busy (503), tries again in ", StringComparison.Ordinal),
            $"DL-46 a site that is busy is asked again by itself and the file arrives in one row, without a click: \"{line.StatusText}\", {web.Gates("busy")} refusals (waits {waits}, again {askedAgain}, arrived {came}, one row {single})");

        // A sign-in typed into the link is kept nowhere, so nobody asks again, Byparr's retry of a busy site included.
        bool wasByparr = client.ReadSettings().Byparr.Enabled;
        if (!wasByparr) { client.UpdateSettings(s => s.Byparr.Enabled = true); await Task.Delay(2500); }
        string Kept(string name)
        {
            string file = Path.Combine(Path.GetDirectoryName(client.SettingsPath), name);
            if (!File.Exists(file)) return "";
            using var text = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return text.ReadToEnd();
        }
        try
        {
            web.Busy = true;
            await client.AddUriAsync(web.At("/busy/busy.bin").Replace("://", "://me:it's-typed@", StringComparison.Ordinal), new Dictionary<string, string> { ["dir"] = outDir, ["out"] = "signed.bin", ["max-tries"] = "1" });
            bool ended = await WaitUntilAsync(async () => (await Rows()).Any(i => i.Name == "signed.bin" && i.Status == "error"), TimeSpan.FromSeconds(20));
            int asked = web.Gates("busy");
            await Task.Delay(9000); // longer than the wait before a second try
            check(ended && web.Gates("busy") == asked && (await Rows()).Count(i => i.Name == "signed.bin" && i.Status == "error") == 1, $"DL-46 a busy link with a typed sign-in stays failed and is not asked again by itself ({ended}, {web.Gates("busy") - asked} more requests)");
            string[] holding = [.. new[] { "session.txt", "links.json", "modules.json" }.Where(f => Kept(f).Contains("typed", StringComparison.Ordinal))];
            string[] logs = [.. new[] { "", ".1", ".2", ".3", ".4" }.Select(n => Kept(Path.Combine("logs", "service.log" + n)))];
            check(logs[0].Length > 0 && !logs.Any(l => l.Contains("s-typed", StringComparison.Ordinal)), $"DL-46 the service's log does not hold the typed sign-in ({logs.Sum(l => l.Length)} characters read)");
            check(holding.Length == 0, "DL-46 the typed sign-in is in none of the service's files: " + string.Join(", ", holding));
            web.Busy = false;
        }
        finally
        {
            if (!wasByparr) { client.UpdateSettings(s => s.Byparr.Enabled = false); await Task.Delay(2500); }
        }

        // One that reaches the engine after its lists were read and before the service's is in the list all the same.
        string between = null;
        var (betweenId, betweenLinks) = await Look(web.At("/files/between.bin") + "\n" + web.At("/files/between.bin?mirror=2"));
        client.SilentForVerification = method =>
        {
            if (method == "pathweft.jobs" && between == null)
            {
                between = "";
                between = Task.Run(() => client.AddResolvedAsync(betweenId, betweenLinks.Links, outDir, subfolders: false, torBox: false)).GetAwaiter().GetResult().Gids.FirstOrDefault();
            }
            return false;
        };
        DownloadListResult meanwhile;
        try { meanwhile = await client.ListAllPagedAsync(); } finally { client.SilentForVerification = null; }
        check(!string.IsNullOrEmpty(between) && meanwhile is { Complete: true } && meanwhile.Items.Count(i => i.Gid == between) == 1, "DL-46 a download handed over between the two reads of the list is in it once");

        // #468: a failed handover lookup makes the whole list incomplete.
        string between2 = null;
        bool handedOver = false;
        var (betweenId2, betweenLinks2) = await Look(web.At("/files/between2.bin") + "\n" + web.At("/files/between2.bin?mirror=2"));
        client.SilentForVerification = method =>
        {
            if (method == "pathweft.jobs" && between2 == null)
            {
                between2 = "";
                between2 = Task.Run(() => client.AddResolvedAsync(betweenId2, betweenLinks2.Links, outDir, subfolders: false, torBox: false)).GetAwaiter().GetResult().Gids.FirstOrDefault();
                // Until the engine has it: only then is it missing from the lists read before.
                handedOver = Task.Run(() => WaitUntilAsync(async () => ((await client.ListAllAsync()) ?? []).Any(i => i.Name == "between2.bin" && !DownloadsClient.IsJob(i.Gid)), TimeSpan.FromSeconds(20))).GetAwaiter().GetResult();
            }
            return method == "aria2.tellStatus";
        };
        DownloadListResult unreadHandover;
        try { unreadHandover = await client.ListAllPagedAsync(); } finally { client.SilentForVerification = null; }
        check(!string.IsNullOrEmpty(between2) && handedOver && unreadHandover is { Complete: false, Error.Length: > 0 }, $"DL-43 a failed handover lookup marks the list incomplete (handed over {handedOver}, {unreadHandover?.Complete}, {unreadHandover?.Error})");

        // DL-47: what the service did not say is not called direct.
        client.SilentForVerification = method => method == "pathweft.jobs";
        DownloadSource untold;
        try { untold = (await client.ListAllPagedAsync()).Items.First(i => i.Name == "busy.bin").From; } finally { client.SilentForVerification = null; }
        var torrentSource = DownloadSource.Torrent with { TorBox = false };
        check(untold is { TorBox: null, Tip: "127.0.0.1" } && !untold.Line("").StartsWith("Direct", StringComparison.Ordinal) && torrentSource.Tip == "Directly, as a torrent" && torrentSource.Line("magnet:?xt=urn:btih:00").StartsWith("Direct · ", StringComparison.Ordinal),
            $"DL-47 without the service's answer only the site is named, and a torrent of the engine's own is direct: {untold}; {torrentSource.Tip}");

        // --- DL-14: TorBox ---
        var saved = client.ReadSettings();
        DownloadsLinksPanel panel = null;
        panel = new(() => client, () => { var s = client.ReadSettings(); panel.Write(s); client.WriteSettings(s); });
        panel.Show(saved);
        check(!saved.TorBox.Enabled && !saved.ClickNLoad.Enabled && panel.TorBoxForVerification.IsChecked == false && !panel.DetailsShownForVerification, "DL-14, DL-17 TorBox and Click'n'Load are off by default, with nothing of TorBox shown");
        panel.ClickTorBoxForVerification();
        await panel.SaveKeyForVerification("wrong-key");
        string[] refused = panel.ChipsForVerification;
        await panel.SaveKeyForVerification(TestKey);
        string[] accepted = panel.ChipsForVerification;
        check(panel.DetailsShownForVerification && client.ReadSettings().TorBox is { Enabled: true, Use: "both" } && refused.Contains("TorBox: The provided token is invalid.") && accepted.SequenceEqual(["Key saved", "Pro plan"]) && panel.KeyBoxEmptyForVerification && RemoteCredentials.Read(web.Credential) == TestKey,
            $"DL-14 a rejected key shows TorBox's message, a good one its plan, and the box is cleared: {string.Join(", ", refused)}; {string.Join(", ", accepted)}");
        await Task.Delay(2500); // the service takes changed settings within 2 s
        string[] siteRows = panel.SiteRowsForVerification;
        check(siteRows.SequenceEqual(["Busy host | Works | 0 of 10 |  | True", $"Fixture host | Links requiring login will not work. | 48 of 50 | {DrivePresentation.Size(1L << 40)} of {DrivePresentation.Size(1L << 40)} | False", "Video site | Works, video or music |  |  | False", "Closed host | Switched off by TorBox |  |  | False"])
            && panel.SitesForVerification is { Visibility: Visibility.Visible, MaxHeight: 260 }, "DL-33 the table shows TorBox's sites with its notes and what is left of today: " + string.Join("; ", siteRows));
        var window = new Window { Content = new System.Windows.Controls.Grid { Background = MainWindow.Tint(), Children = { panel } }, Width = 640, Height = 420, Left = -4000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        await Picture(window, Path.Combine(pictures, "downloads-torbox-sites.png"));
        var sitesDrawn = Drawn(panel.SitesForVerification).ToArray();
        check(sitesDrawn.Contains("Fixture host") && sitesDrawn.Contains("48 of 50"), "DL-33 and the table is drawn: " + string.Join(", ", sitesDrawn));
        ((System.Windows.Controls.Grid)window.Content).Children.Clear();
        window.Close();

        string magnet = "magnet:?xt=urn:btih:" + MagnetHash + "&dn=Fixture+film", hosted = "https://rapid-fixture.example/file/9/hosted.bin";
        var (torId, tor) = await Look(magnet + " " + hosted);
        check(tor.Links.Length == 2 && tor.Links[0] is { TorBox: "cached", Name: "Fixture film" } && tor.Links[1] is { TorBox: "yes", Name: "hosted.bin" }, "DL-14 a magnet TorBox has already and a link of one of its hosts are marked: " + string.Join(", ", tor.Links.Select(l => l.Name + "=" + l.TorBox)));
        await client.AddResolvedAsync(torId, tor.Links, outDir, subfolders: false, torBox: true);
        bool showed = await WaitUntilAsync(async () => (await Rows()).Any(i => DownloadsClient.IsJob(i.Gid) && i.Status == "active" && i.ModuleNote.StartsWith("Through TorBox", StringComparison.Ordinal) && i.Progress is > 49 and < 51), TimeSpan.FromSeconds(20));
        var hostedBefore = (await Rows()).FirstOrDefault(i => i.Name == "hosted.bin")?.From;
        // The service stops while TorBox is still fetching: the job goes on, and is not sent twice.
        await client.StopAsync();
        await client.StartAsync();
        string film = Path.Combine(outDir, "Fixture film", "film.bin"), notes = Path.Combine(outDir, "Fixture film", "extras", "notes.bin"), hostedFile = Path.Combine(outDir, "hosted.bin");
        bool landed = await WaitUntilAsync(() => Task.FromResult(Whole(film) && Whole(notes) && Whole(hostedFile)), TimeSpan.FromSeconds(60));
        var after = await Rows();
        check(showed && landed && web.Creates == 2 && after.Any(i => i.Name == "film.bin" && i.ModuleNote == "Through TorBox") && !after.Any(i => DownloadsClient.IsJob(i.Gid)),
            $"DL-14 a magnet and a hoster link complete through TorBox into their folders, also over a restart of the service (progress shown {showed}, landed {landed}, sent {web.Creates})");

        DownloadSource Of(string name) => after.FirstOrDefault(i => i.Name == name)?.From;
        var hostedFrom = Of("hosted.bin") ?? hostedBefore;
        check(hostedFrom is { TorBox: true, Text: "TorBox", Tip: "Through TorBox" } through && through.Line("").StartsWith("Through TorBox", StringComparison.Ordinal)
            && Of("film.bin") is { TorBox: true } && line.Item.From is { TorBox: false, Text: "127.0.0.1", Tip: "Directly from 127.0.0.1" } direct && direct.Line("").StartsWith("Direct · http://127.0.0.1", StringComparison.Ordinal),
            $"DL-47 a download says whether TorBox fetches it or it comes directly: {hostedFrom}; {Of("film.bin")}; {line.Item.From}");

        await Look("https://rapid-fixture.example/file/11/x.bin"); // after its restart the service asks for the host list again
        web.TorBoxDown = true;
        var (downId, down) = await Look("https://rapid-fixture.example/file/10/other.bin");
        // Its host list is remembered from before, so the add starts at TorBox and finds it unreachable.
        if (down.Links.Length == 1 && down.Links[0].TorBox == "yes") await client.AddResolvedAsync(downId, down.Links, outDir, false, true);
        bool said = await WaitUntilAsync(async () => (await Rows()).Any(i => i.Name == "other.bin" && i.Status == "error" && i.ErrorMessage.Contains("could not be reached")), TimeSpan.FromSeconds(25));
        if ((await Rows()).FirstOrDefault(i => i.Name == "other.bin") is { } failedJob) await client.RemoveAndDeleteAsync(failedJob.Gid, false);
        check(said && !(await Rows()).Any(i => i.Name == "other.bin"), "DL-14 with TorBox unreachable the row says so, and Remove takes it off");
        web.TorBoxDown = false;

        string leaked = string.Join(", ", Directory.EnumerateFiles(client.DownloadsDir, "*", SearchOption.AllDirectories).Where(f => ReadShared(f).Contains(TestKey, StringComparison.Ordinal)).Select(Path.GetFileName));
        check(leaked.Length == 0 && !web.KeySeenElsewhere, "DL-14 the key is in no file of the service and went to no other site" + (leaked.Length > 0 ? ": " + leaked : ""));

        // --- DL-17: Click'n'Load ---
        using var browser = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        string click = $"http://127.0.0.1:{web.ClickPort}";
        bool closed = await Refused(browser, click);
        var cfg = client.ReadSettings();
        cfg.ClickNLoad.Enabled = true;
        cfg.TorBox.Enabled = false;
        client.WriteSettings(cfg);
        bool open = await WaitUntilAsync(async () => (await browser.GetStringAsync(click + "/jdcheck.js")).Contains("jdownloader=true"), TimeSpan.FromSeconds(8));
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, client.GrabEventName);
        int before = (await Rows()).Length;
        var plain = await browser.PostAsync(click + "/flash/add", new FormUrlEncodedContent(new Dictionary<string, string> { ["urls"] = "https://www.mediafire.com/file/freshkey/fresh.bin/file", ["package"] = "From a page", ["source"] = "https://site.example/x" }));
        bool signalled = await Task.Run(() => signal.WaitOne(5000));
        byte[] key = "0123456789abcdef"u8.ToArray();
        string crypted = Convert.ToBase64String(Cbc(key, Encoding.ASCII.GetBytes("https://www.mediafire.com/file/deadkey/dead.bin/file\r\n" + web.At("/files/one.zip"))));
        var secret = await browser.PostAsync(click + "/flash/addcrypted2", new FormUrlEncodedContent(new Dictionary<string, string> { ["crypted"] = crypted, ["jk"] = $"function f(){{ return '{Convert.ToHexString(key)}'; }}" }));
        var foreign = new HttpRequestMessage(HttpMethod.Post, click + "/flash/add") { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["urls"] = "https://a.example/x.zip" }) };
        foreign.Headers.Host = "site.example";
        var rebound = await browser.SendAsync(foreign);
        var pending = await client.PendingAsync();
        check(closed && open && signalled && (await plain.Content.ReadAsStringAsync()).StartsWith("success", StringComparison.Ordinal) && (await secret.Content.ReadAsStringAsync()).StartsWith("success", StringComparison.Ordinal) && rebound.StatusCode == HttpStatusCode.Forbidden && pending.Length == 2,
            $"DL-17 off, the port is closed; on, a plain and an encrypted request are taken and Pathweft is told, one through a foreign name is refused (closed {closed}, open {open}, told {signalled}, waiting {pending.Length})");
        if (pending.Length == 2)
        {
            var one1 = DownloadAddDialog.MakeForVerification(client, outDir, pending[0].Id);
            var two = DownloadAddDialog.MakeForVerification(client, outDir, pending[1].Id);
            bool shown = await WaitUntilAsync(() => Task.FromResult(one1.DoneForVerification && two.DoneForVerification), TimeSpan.FromSeconds(15));
            check(shown && one1.RowsForVerification is [{ Package: "From a page", Name: "fresh.bin", Take: true }] && two.RowsForVerification is [{ Name: "dead.bin" }, { Name: "one.zip", Take: false }] && (await Rows()).Length == before && (await client.PendingAsync()).Length == 2,
                "DL-17 each opens the Add box with its links and package name, a link to this PC is not taken, and nothing is added before Add");
            one1.Close();
            two.Close();
            check(await WaitUntilAsync(async () => (await client.PendingAsync()).Length == 0, TimeSpan.FromSeconds(5)), "DL-17 a closed box has decided about its links; they wait no more");
        }
        cfg.ClickNLoad.Enabled = false;
        client.WriteSettings(cfg);
        bool shut = await WaitUntilAsync(() => Refused(browser, click), TimeSpan.FromSeconds(8));
        bool late;
        try { late = (await browser.PostAsync(click + "/flash/add", new FormUrlEncodedContent(new Dictionary<string, string> { ["urls"] = "https://a.example/x.zip" }))).IsSuccessStatusCode; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { late = false; }
        check(shut && !late && (await client.PendingAsync()).Length == 0, "DL-17 turned off, the port closes again, and a connection the browser kept open is refused or closed");

        panel.RemoveKey();
        check(RemoteCredentials.Read(web.Credential) is null or "", "DL-14 Remove deletes the key from Credential Manager");
    }

    static async Task<bool> Refused(HttpClient browser, string address)
    {
        // Its own connection: one a browser kept open is not a port that is open.
        using var fresh = new HttpClient { Timeout = browser.Timeout };
        try { using var r = await fresh.GetAsync(address + "/jdcheck.js"); return false; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return true; }
    }

    static string ReadShared(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(s, Encoding.Latin1).ReadToEnd();
    }

    static async Task Picture(Window window, string path)
    {
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var content = (FrameworkElement)window.Content;
        var dpi = VisualTreeHelper.GetDpi(content);
        var image = new RenderTargetBitmap((int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        image.Render(content);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
        using var file = File.Create(path);
        png.Save(file);
    }
}
#endif
