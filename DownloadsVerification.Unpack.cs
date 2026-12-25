#if DEBUG
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;

namespace FileExplorer;

// DL-29: automatic unpacking of finished downloaded archives (ZIP, split 3-part, damaged, password, torrent, recycle hook, off/on).
internal static partial class DownloadsVerification
{
    static async Task RunUnpackAsync(DownloadsClient client, string profile, string dlDir, int fixturePort, Action<bool, string> check)
    {
        string outDir = Path.Combine(profile, "unpack-out");
        string srcDir = Path.Combine(profile, "unpack-src");
        Directory.CreateDirectory(outDir);
        Directory.CreateDirectory(srcDir);

        // Unit checks: extensions and numeric splits
        check(DownloadUnpack.IsUnpackableArchive("file.zip")
            && DownloadUnpack.IsUnpackableArchive("file.tar.gz")
            && DownloadUnpack.IsUnpackableArchive("file.7z.001")
            && !DownloadUnpack.IsUnpackableArchive("backup.123")
            && !DownloadUnpack.IsUnpackableArchive("disc.iso")
            && !DownloadUnpack.IsUnpackableArchive("app.jar")
            && !DownloadUnpack.IsUnpackableArchive("doc.docx"),
            "DL-29 IsUnpackableArchive accepts user archives and rejects backup.123/iso/jar/docx");

        // Prepare fixture archives to serve over loopback
        string sampleZip = Path.Combine(srcDir, "sample.zip");
        using (var z = ZipFile.Open(sampleZip, ZipArchiveMode.Create))
        {
            using var sw = new StreamWriter(z.CreateEntry("hello.txt").Open(), Encoding.UTF8);
            sw.Write("unpacked-content");
        }
        byte[] sampleBytes = File.ReadAllBytes(sampleZip);

        string payloadTxt = Path.Combine(srcDir, "locked.txt");
        File.WriteAllText(payloadTxt, "secret-content");
        string lockedZip = Path.Combine(srcDir, "locked.zip");
        Archive.Create(lockedZip, new() { ["locked.txt"] = payloadTxt }, null, new ArchiveOptions { Format = "zip", Password = "pw-239", ZipCrypto = true });
        byte[] lockedBytes = File.ReadAllBytes(lockedZip);

        byte[] damagedBytes = Encoding.UTF8.GetBytes("not a valid zip archive");

        // 3-part split zip (.zip.001, .zip.002, .zip.003)
        int partLen = Math.Max(1, sampleBytes.Length / 3);
        byte[] p1 = sampleBytes[..partLen];
        byte[] p2 = sampleBytes[partLen..(partLen * 2)];
        byte[] p3 = sampleBytes[(partLen * 2)..];

        int port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                byte[] data = ctx.Request.Url!.AbsolutePath switch
                {
                    "/pre.zip" or "/sample.zip" or "/while-off.zip" => sampleBytes,
                    "/locked.zip" => lockedBytes,
                    "/damaged.zip" => damagedBytes,
                    "/split.zip.001" => p1,
                    "/split.zip.002" => p2,
                    "/split.zip.003" => p3,
                    _ => []
                };
                try
                {
                    ctx.Response.ContentLength64 = data.Length;
                    if (ctx.Request.HttpMethod != "HEAD") await ctx.Response.OutputStream.WriteAsync(data);
                    ctx.Response.Close();
                }
                catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException) { }
            }
        });

        var prevSettings = client.ReadSettings();
        var recycled = new List<string>();
        var prevHook = DownloadUnpack.RecycleForVerification;
        DownloadUnpack.RecycleForVerification = paths => recycled.AddRange(paths);
        DownloadUnpack.ClearNotesForVerification();

        var addedGids = new List<string>();
        async Task<string> DownloadComplete(string file)
        {
            string gid = await client.AddUriAsync($"http://127.0.0.1:{port}/{file}", new Dictionary<string, string> { ["dir"] = outDir, ["out"] = file });
            if (gid != null) addedGids.Add(gid);
            await WaitUntilAsync(async () => (await client.TellStatusAsync(gid))?.Status == "complete", TimeSpan.FromSeconds(10));
            return gid;
        }

        try
        {
            // 1. Download finished BEFORE Unpack is enabled -> must not be touched
            await DownloadComplete("pre.zip");
            var cfg = client.ReadSettings();
            cfg.Unpack.Enabled = true;
            cfg.Unpack.Recycle = true;
            client.WriteSettings(cfg);

            var unpack = new DownloadUnpack(client, null);
            await unpack.CheckOnceAsync(); // initializes state with pre.zip
            check(!Directory.Exists(Path.Combine(outDir, "pre")),
                "DL-29 download finished before Unpack was enabled is not touched");

            // 2. Normal ZIP -> unpacked into new folder and recycled via hook
            string gSample = await DownloadComplete("sample.zip");
            await unpack.CheckOnceAsync();
            check(File.Exists(Path.Combine(outDir, "sample", "hello.txt"))
                && DownloadUnpack.NoteFor(gSample) == "Unpacked"
                && recycled.Any(p => p.EndsWith("sample.zip", StringComparison.OrdinalIgnoreCase)),
                "DL-29 ZIP unpacks into new folder beside archive and recycles when Recycle is on");

            // 3. Three-part archive arriving in wrong order (.003, .001, then .002)
            string gP3 = await DownloadComplete("split.zip.003");
            await unpack.CheckOnceAsync();
            bool missingBefore = DownloadUnpack.NoteFor(gP3) == "Parts missing";
            string gP1 = await DownloadComplete("split.zip.001");
            await unpack.CheckOnceAsync();
            bool stillMissing = DownloadUnpack.NoteFor(gP1) == "Parts missing";
            string gP2 = await DownloadComplete("split.zip.002");
            await unpack.CheckOnceAsync();
            check(missingBefore && stillMissing && File.Exists(Path.Combine(outDir, "split", "hello.txt")),
                "DL-29 three-part archive arriving in wrong order reports Parts missing until complete, then unpacks");

            // 4. Damaged archive -> fails cleanly and removes created folder
            string gDamaged = await DownloadComplete("damaged.zip");
            await unpack.CheckOnceAsync();
            check(!Directory.Exists(Path.Combine(outDir, "damaged")) && DownloadUnpack.NoteFor(gDamaged) is { Length: > 0 } and not "Unpacked",
                "DL-29 damaged archive removes half-unpacked folder and records error");

            // 5. Password-protected archive -> leaves archive untouched, says "Needs a password"
            string gLocked = await DownloadComplete("locked.zip");
            await unpack.CheckOnceAsync();
            check(!Directory.Exists(Path.Combine(outDir, "locked")) && File.Exists(Path.Combine(outDir, "locked.zip"))
                && DownloadUnpack.NoteFor(gLocked) == "Needs a password",
                "DL-29 password-protected archive is left alone and reports Needs a password");

            // 6. Restart (new DownloadUnpack over same profile) does not unpack again
            int recycledCount = recycled.Count;
            var unpack2 = new DownloadUnpack(client, null);
            await unpack2.CheckOnceAsync();
            check(recycled.Count == recycledCount && !Directory.Exists(Path.Combine(outDir, "sample (2)")),
                "DL-29 restart does not unpack already-handled archives again");
            client.SilentForVerification = method => method == "aria2.tellStopped";
            await unpack2.CheckOnceAsync();
            client.SilentForVerification = null;
            await unpack2.CheckOnceAsync();
            check(recycled.Count == recycledCount && !Directory.Exists(Path.Combine(outDir, "sample (2)")),
                "DL-43 after a list that came only in part nothing is unpacked again");

            // 7. Off -> finish new archive -> On again -> not touched
            cfg.Unpack.Enabled = false;
            client.WriteSettings(cfg);
            await unpack2.CheckOnceAsync(); // resets Initialized
            await DownloadComplete("while-off.zip");
            cfg.Unpack.Enabled = true;
            client.WriteSettings(cfg);
            await unpack2.CheckOnceAsync(); // re-initializes with while-off.zip
            check(!Directory.Exists(Path.Combine(outDir, "while-off")),
                "DL-29 archive finished while Unpack was off is not touched when turned back on");
        }
        finally
        {
            listener.Close();
            DownloadUnpack.RecycleForVerification = prevHook;
            DownloadUnpack.ClearNotesForVerification();
            client.WriteSettings(prevSettings);
            foreach (string g in addedGids)
                if (!string.IsNullOrEmpty(g)) await client.RemoveAndDeleteAsync(g, deleteFiles: false);
        }
    }
}
#endif
