namespace FileExplorer;

// Which tab or folder targets accept a drop of files (audit issues 187, 190).
public partial class PaneView
{
    /// False when `path` goes through an archive inside an archive that has not been opened yet (audit issue 187). A
    /// folder merely named like an archive (reports.zip/) is a folder, as Archive.Resolve treats it (audit issue 190).
    /// The last answer is kept, as DragOver asks again for every mouse move.
    internal static bool DropTargetResolved(string path)
    {
        if (ArchiveOf(path) is not { Inner.Length: > 0 } a) return true;
        if (lastDropTarget is { } last && last.Path == path && Environment.TickCount64 - last.At < 2000) return last.Resolved;
        string shown = path.TrimEnd('\\'), virtualArchive = shown[..^(a.Inner.Length + 1)], real = a.Archive;
        var parts = a.Inner.Split('/', StringSplitOptions.RemoveEmptyEntries);
        bool resolved = true;
        for (int i = 0, start = 0; i < parts.Length && resolved; i++)
        {
            if (!Archive.IsArchiveName(parts[i])) continue;
            if (Archive.NestedCopy(virtualArchive + "\\" + string.Join('\\', parts[..(i + 1)])) is { } copy) { real = copy; start = i + 1; }
            else resolved = !Archive.IsFileEntry(real, string.Join('/', parts[start..(i + 1)]));
        }
        lastDropTarget = (path, Environment.TickCount64, resolved);
        return resolved;
    }
    static (string Path, long At, bool Resolved)? lastDropTarget;
}
