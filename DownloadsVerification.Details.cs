#if DEBUG
using System.IO;
using System.Security.Cryptography;

namespace FileExplorer;

// DL-23, DL-24, DL-25, DL-26: details pane, file selection, queue order, and per-download options.
internal static partial class DownloadsVerification
{
    static async Task RunDetailsAsync(DownloadsClient client, string profile, string dlDir, int fixturePort, byte[] fixtureBytes, Action<bool, string> check)
    {
        string outDir = Path.Combine(profile, "details-out");
        Directory.CreateDirectory(outDir);
        string url = $"http://127.0.0.1:{fixturePort}/fixture.bin";

        // --- DL-26: checksum length recognition ---
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(fixtureBytes));
        string md5 = Convert.ToHexStringLower(MD5.HashData(fixtureBytes));
        check(DownloadAddDialog.ParseChecksumOption(sha256) == "sha-256=" + sha256
            && DownloadAddDialog.ParseChecksumOption(md5) == "md5=" + md5
            && DownloadAddDialog.ParseChecksumOption("not-a-hash") == null,
            "DL-26 checksum recognizes MD5/SHA-1/SHA-256/SHA-512 by hex length");

        // --- DL-26: custom file name, header, right checksum ---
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

        // --- DL-26: wrong checksum fails ---
        string badSha = new string('0', 64);
        string gidBad = await client.AddUriAsync(url, new Dictionary<string, string>
        {
            ["dir"] = outDir,
            ["out"] = "renamed-bad.bin",
            ["checksum"] = "sha-256=" + badSha
        });
        check(!string.IsNullOrEmpty(gidBad) && await WaitUntilAsync(async () => (await client.TellStatusAsync(gidBad))?.Status == "error", TimeSpan.FromSeconds(15)),
            "DL-26 download with wrong checksum fails");

        // --- DL-23: tellStatus details, getFiles, getOption ---
        var detail = await client.GetStatusDetailAsync(gidOk);
        var files = await client.GetFilesAsync(gidOk);
        var opts = await client.GetOptionsAsync(gidOk);
        check(detail != null && detail.Dir.Equals(outDir, StringComparison.OrdinalIgnoreCase) && detail.FirstUri == url
            && files.Length == 1 && files[0].Selected && opts.TryGetValue("out", out string outVal) && outVal == "renamed-ok.bin",
            "DL-23 GetStatusDetailAsync, GetFilesAsync and GetOptionsAsync return the download's values");

        check(DownloadsClient.CountBitfieldBits("f0", 8) == 4 && DownloadsClient.CountBitfieldBits("ff", 5) == 5,
            "DL-23 bitfield piece counter counts set bits up to numPieces");

        // --- DL-25: queue order (changePosition) ---
        var prevSettings = client.ReadSettings();
        await client.ChangeGlobalOptionAsync(new Dictionary<string, string> { ["max-concurrent-downloads"] = "1" });
        string g1 = await client.AddUriAsync(url, new Dictionary<string, string> { ["dir"] = outDir, ["out"] = "q1.bin", ["pause"] = "true" });
        string g2 = await client.AddUriAsync(url, new Dictionary<string, string> { ["dir"] = outDir, ["out"] = "q2.bin", ["pause"] = "true" });
        string g3 = await client.AddUriAsync(url, new Dictionary<string, string> { ["dir"] = outDir, ["out"] = "q3.bin", ["pause"] = "true" });
        int? pos = await client.ChangePositionAsync(g3, 0, "POS_SET");
        check(pos == 0, $"DL-25 changePosition moves a waiting/paused download to the front of the queue (pos={pos})");

        // --- DL-26: ChangeOptionWithRestartAsync keeps paused download paused ---
        bool changed = await client.ChangeOptionWithRestartAsync(g2, new Dictionary<string, string> { ["max-download-limit"] = "256K" }, needsRestart: true);
        var afterOpt = await client.GetOptionsAsync(g2);
        var afterStatus = await client.TellStatusAsync(g2);
        check(changed && afterOpt.TryGetValue("max-download-limit", out string lim) && lim != "0" && afterStatus?.Status == "paused",
            "DL-26 ChangeOptionWithRestartAsync updates option and leaves a paused download paused");

        // Clean up queue test rows and restore global concurrency
        foreach (string g in new[] { g1, g2, g3, gidOk, gidBad })
            if (!string.IsNullOrEmpty(g)) await client.RemoveAndDeleteAsync(g, deleteFiles: false);
        await client.ChangeGlobalOptionAsync(new Dictionary<string, string> { ["max-concurrent-downloads"] = prevSettings.MaxConcurrent.ToString() });
    }
}
#endif
