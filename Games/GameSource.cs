// GAME-12b (docs/GAMES-PICTURES.md, "Which files"): where a file really is decides what may be read of it and what may be kept.
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FileExplorer.Games;

internal enum GameOrigin
{
    InArchive, Server,
    /// A mounted vault, and a file of which nobody says where it is: not even a list reads there.
    Vault,
    /// Tresorit's drive, and a drive that does not say what it is.
    Private,
    /// Reading it may download it.
    Online, Local,
}

internal static class GameSource
{
#if DEBUG
    /// Null: asked as usual.
    internal static Func<string, GameOrigin?> ForVerification;
#endif
    /// original: the file the user sees, never the copy a preview reads. Opens no file; may wait for a network drive.
    internal static GameOrigin Of(string original, FileAttributes attributes)
    {
#if DEBUG
        if (ForVerification?.Invoke(original) is { } told) return told;
#endif
        if (RemoteAddress.IsRemote(original)) return GameOrigin.Server;
        // a disc image is an archive too: only the folder it is in counts
        if (!Path.IsPathFullyQualified(original) || PaneView.ArchiveOf(Path.GetDirectoryName(original)) != null) return GameOrigin.InArchive;
        string system = FileSystem(original);
        if (system == "VaultDrive") return GameOrigin.Vault;
        // no file is without attributes: the caller did not know them
        if (attributes == 0)
            try { attributes = File.GetAttributes(original); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return GameOrigin.Vault; } // nobody says that it is here
        // a placeholder is one wherever it lies; on such a drive nothing may be kept either
        if (system == null || CloudVolumes.OnTresorit(original)) return HashCache.IsPlaceholder(attributes) ? GameOrigin.Vault : GameOrigin.Private;
        return CloudVolumes.OnlineOnly(original, attributes) ? GameOrigin.Online : GameOrigin.Local;
    }

    /// The file as its row knows it, or, for a hit of the index, which tells no attributes, as it is now. Null: gone.
    internal static (FileAttributes Attributes, DateTime Modified, long Size)? Known(Entry entry)
    {
        if (entry.Attributes != 0) return (entry.Attributes, entry.Modified, entry.Size);
        var now = new FileInfo(entry.Path);
        return now.Exists ? (now.Attributes, now.LastWriteTime, now.Length) : null;
    }

    internal static bool ListsRead(this GameOrigin origin) => origin is GameOrigin.Local or GameOrigin.Private;
    internal static bool Keeps(this GameOrigin origin) => origin is GameOrigin.Local or GameOrigin.Online;

    /// Asked each time: a letter can belong to another drive a moment later.
    static string FileSystem(string path)
    {
        string root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root)) return null;
        var name = new StringBuilder(64);
        return GetVolumeInformationW(root.EndsWith('\\') ? root : root + "\\", null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, name, name.Capacity) ? name.ToString() : null;
    }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool GetVolumeInformationW(string root, StringBuilder label, int labelSize, IntPtr serial, IntPtr longest, IntPtr flags, StringBuilder system, int systemSize);
}

/// A file beside a sheet as it was when it was asked for; Size -1: it was not there.
internal sealed record TrackStamp(string Name, long Size, long Ticks)
{
    internal static TrackStamp Of(FileInfo file) => file.Exists ? new(file.Name, file.Length, file.LastWriteTimeUtc.Ticks) : new(file.Name, -1, 0);
    /// From the folder's own data; no track is opened.
    internal static bool AllHold(IReadOnlyList<TrackStamp> tracks, string sheet)
    {
        foreach (var track in tracks) if (Of(new FileInfo(Path.Combine(Path.GetDirectoryName(sheet), track.Name))) != track) return false;
        return true;
    }
}

/// The files a sheet leads to. Each is asked about by itself: a sheet does not download the disc beside it (CORE-51).
/// expected: a track that must be there; when it is not, nothing was learned of the sheet.
internal sealed class SheetTracks(Func<FileInfo, bool> may, Func<FileInfo, bool> expected = null)
{
    /// For a list: only where lists read, whatever the sheet's own place is.
    internal static SheetTracks Listed() => new(file => GameSource.Of(file.FullName, file.Attributes).ListsRead());
    /// For a sheet the user chose: every track that is here. On a private drive a placeholder is not told apart as Online, so that is asked too.
    internal static SheetTracks Chosen() => new(file => !HashCache.IsPlaceholder(file.Attributes) && GameSource.Of(file.FullName, file.Attributes) != GameOrigin.Online);

    /// Every file the sheet names.
    internal List<TrackStamp> Asked { get; } = [];
    /// One may not be read: what was found then is no lasting answer.
    internal bool Refused { get; private set; }
    /// The file a sheet names, as it is now. A name with a path in it is not followed.
    internal FileInfo Note(string sheet, string name)
    {
        if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name)) return null;
        var file = new FileInfo(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(sheet)), name));
        var stamp = TrackStamp.Of(file);
        if (!Asked.Contains(stamp)) Asked.Add(stamp);
        return file;
    }
    /// The path of a track that may be opened, or null.
    internal string Open(string sheet, string name)
    {
        if (Note(sheet, name) is not { } file) return null;
        if (!file.Exists) { Refused |= expected?.Invoke(file) == true; return null; }
        if (may(file)) return file.FullName;
        Refused = true;
        return null;
    }
}
