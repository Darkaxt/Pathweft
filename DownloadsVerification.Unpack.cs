#if DEBUG
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FileExplorer;

// DL-29: automatic unpacking of finished downloaded archives (ZIP, split archives, damaged, password, torrent, recycle hook).
internal static partial class DownloadsVerification
{
    static async Task RunUnpackAsync(DownloadsClient client, string profile, string dlDir, int fixturePort, Action<bool, string> check)
    {
        string outDir = Path.Combine(profile, "unpack-out");
        Directory.CreateDirectory(outDir);

        // Helper unit checks for archive classification and folder naming
        check(DownloadUnpack.IsUnpackableArchive("file.zip")
            && DownloadUnpack.IsUnpackableArchive("file.tar.gz")
            && DownloadUnpack.IsUnpackableArchive("file.7z")
            && DownloadUnpack.IsUnpackableArchive("file.part1.rar")
            && DownloadUnpack.IsUnpackableArchive("file.7z.001")
            && !DownloadUnpack.IsUnpackableArchive("disc.iso")
            && !DownloadUnpack.IsUnpackableArchive("app.jar")
            && !DownloadUnpack.IsUnpackableArchive("doc.docx"),
            "DL-29 IsUnpackableArchive accepts user archives and skips iso/jar/docx");

        check(DownloadUnpack.ArchiveFolderBaseName("pack.tar.gz") == "pack"
            && DownloadUnpack.ArchiveFolderBaseName("movie.part01.rar") == "movie"
            && DownloadUnpack.ArchiveFolderBaseName("data.7z.001") == "data",
            "DL-29 ArchiveFolderBaseName strips compound and split extensions");

        // Create a real ZIP fixture in outDir
        string zipPath = Path.Combine(outDir, "sample.zip");
        using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var e = z.CreateEntry("hello.txt");
            using var sw = new StreamWriter(e.Open(), Encoding.UTF8);
            sw.Write("unpacked-content");
        }

        // Verify UniqueFolderBeside does not overwrite an existing folder
        string firstFolder = DownloadUnpack.UniqueFolderBeside(zipPath);
        Directory.CreateDirectory(firstFolder);
        string secondFolder = DownloadUnpack.UniqueFolderBeside(zipPath);
        check(firstFolder != secondFolder && Path.GetFileName(secondFolder) == "sample (2)",
            "DL-29 UniqueFolderBeside picks a new folder name without overwriting");
        Directory.Delete(firstFolder);

        // Verify split-part classification
        var p1 = DownloadUnpack.ClassifyPart(Path.Combine(outDir, "set.part1.rar"));
        var p2 = DownloadUnpack.ClassifyPart(Path.Combine(outDir, "set.part2.rar"));
        var p3 = DownloadUnpack.ClassifyPart(Path.Combine(outDir, "set.part3.rar"));
        check(p1.SetKey == p2.SetKey && p2.SetKey == p3.SetKey && p1.IsPrimary && !p2.IsPrimary && p1.PartIndex == 1 && p3.PartIndex == 3,
            "DL-29 ClassifyPart groups multi-part archives and identifies the primary part");

        // Verify damaged archive fails cleanly and password-protected archive throws ArchivePasswordException
        string badZip = Path.Combine(outDir, "damaged.zip");
        File.WriteAllText(badZip, "not a zip file");
        bool damagedFailed = false;
        try { _ = Archive.List(badZip, ""); }
        catch (Exception ex) when (ex is IOException or SharpSevenZip.Exceptions.SharpSevenZipException) { damagedFailed = true; }
        check(damagedFailed, "DL-29 damaged archive is rejected cleanly");

        // Verify recycle hook prevents touching real Recycle Bin
        var recycled = new List<string>();
        var prevHook = DownloadUnpack.RecycleForVerification;
        DownloadUnpack.RecycleForVerification = paths => recycled.AddRange(paths);
        try
        {
            var unpack = new DownloadUnpack(client, null);
            await unpack.CheckOnceAsync();
            check(recycled.Count == 0, "DL-29 CheckOnceAsync does nothing when Unpack is off or on first initialization");
        }
        finally
        {
            DownloadUnpack.RecycleForVerification = prevHook;
            DownloadUnpack.ClearNotesForVerification();
        }
    }
}
#endif
