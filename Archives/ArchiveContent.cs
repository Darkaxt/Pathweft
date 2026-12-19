using System.IO;
using System.Collections.Concurrent;
using System.Text.Json;

namespace FileExplorer;

// Preview copies have an observable internal lifetime. Copies handed to other apps (clipboard, drag, opened files) are
// released automatically once they are stale and nothing holds them open (ReleaseStale), or by hand before that.
internal static class ArchiveContent
{
    internal sealed record Record(string Id, string Source, string Purpose, string[] Files, string[] Directories)
    {
        [System.Text.Json.Serialization.JsonIgnore] public string StorageRoot { get; init; }
    }
    internal static string Root => Path.Combine(DataFolder.Bulk, "archive-content");
    internal static string Location(Record record) => Path.Combine(record.StorageRoot ?? Root, record.Id);
    static readonly ConcurrentDictionary<string, byte> activePreviews = new();
    internal sealed class Lease(Record record) : IDisposable
    {
        int disposed;
        internal Record Record => record;
        internal string Directory => Location(record);
        internal string File => Path.Combine(Directory, record.Files.Single());
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            activePreviews.TryRemove(record.Id, out _);
#if DEBUG
            ReleaseThreadForVerification = Environment.CurrentManagedThreadId;
#endif
            Release(record);
        }
    }
#if DEBUG
    internal static int ReleaseThreadForVerification;
#endif
    internal static Lease Extract(string archive, IReadOnlyCollection<string> names, string inner, string purpose, string source = null, CancellationToken token = default)
    {
        string id = Reserve(out string directory);
        try
        {
            Archive.Extract(archive, names, inner, Path.Combine(directory, "data"), token);
            return Seal(id, source ?? archive + (inner == "" ? "" : "\\" + inner.Replace('/', '\\')), purpose);
        }
        catch { Directory.Delete(directory, recursive: true); throw; }
    }
    /// A new working copy whose "data" folder the caller fills (Extract, or a Transfers job), then Seals.
    /// The working copy holding `file` released, if nothing holds it (a stale nested archive).
    internal static void ReleaseQuietly(string file)
    {
        foreach (var record in Retained().Where(r => file.StartsWith(Location(r) + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
            try { Release(record); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    /// At exit: nested archives were written back as they changed, so their copies are not kept.
    internal static void ReleaseNested()
    {
        foreach (var record in Retained().Where(r => r.Purpose == "nested archive").ToList())
            try { Release(record); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    /// Owner, 2026-12-19: copies given to other apps were kept until released by hand and piled up (8 GB in one case).
    /// A copy handed out by the clipboard or a drag goes an hour after it was made, any other copy (an opened file, a
    /// preview or nested archive left by a crash) a day after its last change. Release refuses while a program holds a
    /// file open, and `inUse` covers Pathweft's own editor tabs. Returns how many were released.
    internal static int ReleaseStale(Func<string, bool> inUse, DateTime? now = null)
    {
        int released = 0;
        DateTime at = now ?? DateTime.UtcNow;
        foreach (var record in Retained().ToList())
        {
            if (activePreviews.ContainsKey(record.Id)) continue;
            string directory = Location(record);
            try
            {
                var files = record.Files.Select(f => Path.Combine(directory, f)).Where(System.IO.File.Exists).ToList();
                DateTime last = files.Select(System.IO.File.GetLastWriteTimeUtc).Append(System.IO.File.GetLastWriteTimeUtc(Path.Combine(directory, "lease.json"))).Max();
                TimeSpan keep = record.Purpose is "clipboard export" or "drag export" ? TimeSpan.FromHours(1) : TimeSpan.FromDays(1);
                if (at - last < keep || files.Any(inUse)) continue;
                Release(record);
                released++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return released;
    }
    internal static string Reserve(out string directory)
    {
        string id = Guid.NewGuid().ToString("N"); directory = Path.Combine(Root, id);
        Directory.CreateDirectory(Path.Combine(directory, "data"));
        return id;
    }
    internal static Lease Seal(string id, string source, string purpose)
    {
        string directory = Path.Combine(Root, id);
        var record = new Record(id, source, purpose,
            Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(directory, p)).ToArray(),
            Directory.GetDirectories(directory, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(directory, p)).ToArray());
        System.IO.File.WriteAllText(Path.Combine(directory, "lease.json"), JsonSerializer.Serialize(record));
        if (purpose == "preview") activePreviews.TryAdd(id, 0);
        return new(record);
    }
    internal static Lease Preview(string path, CancellationToken token = default)
    {
        var at = PaneView.ArchiveOf(path) ?? throw new IOException("Not an archive entry.");
        string inner = at.Inner.Contains('/') ? at.Inner[..at.Inner.LastIndexOf('/')] : "";
        return Extract(at.Archive, new[] { Path.GetFileName(path) }, inner, "preview", token: token);
    }
    internal static IEnumerable<Record> Retained()
    {
        foreach (string storage in new[] { Root, Path.Combine(Settings.Dir, "archive-content") }.Distinct(StringComparer.OrdinalIgnoreCase))
        foreach (string directory in Directory.Exists(storage) ? Directory.EnumerateDirectories(storage) : Enumerable.Empty<string>())
        {
            Record record = null;
            try { record = JsonSerializer.Deserialize<Record>(System.IO.File.ReadAllText(Path.Combine(directory, "lease.json"))); }
            catch (Exception ex) when (ex is IOException or JsonException) { }
            if (record != null && record.Id == Path.GetFileName(directory)) yield return record with { StorageRoot = storage };
        }
    }
    internal static void Release(Record record)
    {
        if (record.Id.Length != 32 || !record.Id.All(Uri.IsHexDigit)) throw new IOException("Invalid working-copy identity.");
        if (activePreviews.ContainsKey(record.Id)) throw new IOException("Close the internal preview before releasing this copy.");
        string directory = Location(record);
        if (!Directory.Exists(directory)) return;
        // Prove each known file is currently unlocked before deleting any member.
        // For external consumers this supplements the user's explicit closure action.
        foreach (string name in record.Files)
        {
            string path = Checked(directory, name);
            if (System.IO.File.Exists(path)) using (System.IO.File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
        foreach (string name in record.Files) { string path = Checked(directory, name); if (System.IO.File.Exists(path)) System.IO.File.Delete(path); }
        foreach (string name in record.Directories.OrderByDescending(n => n.Length))
        { string path = Checked(directory, name); if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path); }
        if (Directory.EnumerateFileSystemEntries(directory).Any(p => Path.GetFileName(p) != "lease.json"))
            throw new IOException("Unrecognized working-copy files remain; they were preserved with the ownership record.");
        System.IO.File.Delete(Path.Combine(directory, "lease.json"));
        if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }
    static string Checked(string directory, string name)
    {
        string path = Path.GetFullPath(Path.Combine(directory, name));
        if (!path.StartsWith(directory + "\\", StringComparison.OrdinalIgnoreCase)) throw new IOException("Working-copy path leaves its owner.");
        if ((System.IO.File.Exists(path) || Directory.Exists(path)) && (System.IO.File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Working-copy member was replaced by a link.");
        for (var parent = new DirectoryInfo(Path.GetDirectoryName(path)); parent != null && parent.FullName.StartsWith(directory, StringComparison.OrdinalIgnoreCase); parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Working-copy directory was replaced by a link.");
        return path;
    }
}
