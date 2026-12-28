// GAME-13 (docs/GAMES-PICTURES.md, "In an archive"): one entry out of a stream its reader counts and may end at any byte.
using System.IO;
using SharpSevenZip;

namespace FileExplorer;

internal static partial class Archive
{
    /// The path only tells the archive's type and password: nothing opens it a second time.
    /// solidToo: false leaves a solid archive alone, which would unpack everything before the entry.
    internal static void CopyFrom(Stream from, string archive, Raw entry, Stream output, bool solidToo)
    {
        if (TarGzip(archive))
        {
            if (!solidToo) return;
            bool copied = false;
            VisitTarGzip(from, (name, dir, _, _, stream) => { if (name == entry.Path && !dir) { stream?.CopyTo(output); copied = true; } }, () => copied);
            return;
        }
        _ = native.Value;
        string password = passwords.GetValueOrDefault(archive, "");
        using var reader = DeclaredZip(archive) ? new SharpSevenZipExtractor(from, password, true, InArchiveFormat.Zip) : new SharpSevenZipExtractor(from, password, true);
        if (!solidToo && reader.IsSolid) return;
        // by path and size: this listing need not number the entries as the tree's did
        foreach (var file in reader.ArchiveFileData)
            if (!file.IsDirectory && (long)file.Size == entry.Size && Clean(file.FileName) == entry.Path) { reader.ExtractFile(file.Index, output); return; }
    }
}
