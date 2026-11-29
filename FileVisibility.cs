using System.IO;
using System.IO.Enumeration;

namespace FileExplorer;

internal static class FileVisibility
{
    internal static bool Visible(ReadOnlySpan<char> name, FileAttributes attributes, bool showHidden) =>
        showHidden || (attributes & FileAttributes.Hidden) == 0 &&
        (name.IsEmpty || name[0] != '.' || name.SequenceEqual(".") || name.SequenceEqual(".."));

    // Prune hidden directories before descending, rather than walking their
    // contents and merely filtering the returned filenames.
    internal static IEnumerable<FileSystemInfo> Subtree(string root, bool showHidden)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var entries = new FileSystemEnumerable<FileSystemInfo>(root, (ref FileSystemEntry entry) => entry.ToFileSystemInfo(), options);
        entries.ShouldIncludePredicate = (ref FileSystemEntry entry) => Visible(entry.FileName, entry.Attributes, showHidden);
        entries.ShouldRecursePredicate = (ref FileSystemEntry entry) => Visible(entry.FileName, entry.Attributes, showHidden);
        return entries;
    }

    internal enum OnDisk { Present, Missing, Unknown }

    /// SEARCH-11: whether an indexed path exists for this user. Not found counts as missing only while its drive or
    /// share answers; an offline share, a refused folder or any other error leaves it unknown (kept, as before).
    internal static OnDisk Probe(string path, out FileAttributes attributes)
    {
        attributes = 0;
        try { attributes = File.GetAttributes(path); return OnDisk.Present; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            try { return Path.GetPathRoot(path) is { Length: > 0 } root && Directory.Exists(root) ? OnDisk.Missing : OnDisk.Unknown; }
            catch (Exception rootError) when (rootError is IOException or UnauthorizedAccessException or ArgumentException) { return OnDisk.Unknown; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return OnDisk.Unknown; }
    }

    /// SEARCH-11 (owner, 2026-11-29: "Pathweft itself could ping each result to validate that it at least exist on each
    /// search"): each path probed in this user's session, several at once since each probe over a network waits for
    /// the server. The index can be behind the disk, and a network share's folders whose names differ only in case
    /// open differently for the index service and for this user.
    internal static OnDisk[] ProbeAll(IReadOnlyList<string> paths, CancellationToken token, FileAttributes[] attributes = null)
    {
        var states = new OnDisk[paths.Count];
        Parallel.For(0, paths.Count, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token }, i =>
        {
            states[i] = Probe(paths[i], out var a);
            if (attributes != null) attributes[i] = a;
        });
        return states;
    }

    /// The pane's indexed hits to show: those not missing on disk and, unless hidden items are shown, not hidden
    /// themselves or below a hidden folder up to `root`. `missing` counts the hits found gone.
    internal static bool[] HitsShown(IReadOnlyList<string> paths, bool showHidden, string root, IDictionary<string, bool> parents, out int missing, CancellationToken token = default)
    {
        var attributes = new FileAttributes[paths.Count];
        var states = ProbeAll(paths, token, attributes);
        var shown = new bool[paths.Count];
        missing = 0;
        for (int i = 0; i < paths.Count; i++)
        {
            if (states[i] == OnDisk.Missing) { missing++; continue; }
            shown[i] = showHidden || PathVisible(paths[i], attributes[i], root, parents, token);
        }
        return shown;
    }

    /// One path, reading its attributes here (an unreadable path is judged by its name, as an offline indexed hit is).
    internal static bool PathVisible(string path, string root, IDictionary<string, bool> parents, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Probe(path, out var attributes);
        return PathVisible(path, attributes, root, parents, token);
    }

    static bool PathVisible(string path, FileAttributes attributes, string root, IDictionary<string, bool> parents, CancellationToken token)
    {
        bool Check(string item)
        {
            token.ThrowIfCancellationRequested();
            try { return Visible(Path.GetFileName(item), File.GetAttributes(item), false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return Visible(Path.GetFileName(item), 0, false); } // preserve indexed offline/unknown results
        }
        if (!Visible(Path.GetFileName(path), attributes, false)) return false;
        string parent = Path.GetDirectoryName(path);
        while (parent != null && !parent.Equals(root?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase) && Path.GetPathRoot(parent) != parent)
        {
            token.ThrowIfCancellationRequested();
            if (!parents.TryGetValue(parent, out bool visible)) parents[parent] = visible = Check(parent);
            if (!visible) return false;
            parent = Path.GetDirectoryName(parent);
        }
        return true;
    }
}
