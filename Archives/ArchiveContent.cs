using System.IO;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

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
        foreach (var record in Retained().Where(r => r.Purpose != UnsavedNested && file.StartsWith(Location(r) + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
            try { Release(record); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    /// At exit: nested archives were written back as they changed, so their copies are not kept.
    internal static void ReleaseNested()
    {
        foreach (var record in Retained().Where(r => r.Purpose == "nested archive").ToList())
            try { Release(record); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    /// The purpose given to a nested archive's copy whose change could not be written back into its outer archive: it
    /// then holds the only copy of that change, so neither the exit cleanup nor the sweep removes it (audit issue 178).
    internal const string UnsavedNested = "nested archive, not written back";
    /// Owner, 2026-12-19: copies given to other apps were kept until released by hand and piled up (8 GB in one case).
    /// Only copies handed to other apps expire: one made for the clipboard or a drag an hour after it was made, an opened
    /// file a day after its last change. Previews, nested archives and unsaved nested edits are never swept (audit issue
    /// 178). Release takes every file exclusively and deletes it through that handle, and the age and `inUse` (Pathweft's
    /// editor tabs) are checked again while the files are held (audit issue 176). Returns how many were released.
    internal static int ReleaseStale(Func<string, bool> inUse, DateTime? now = null)
    {
        int released = 0;
        DateTime at = now ?? DateTime.UtcNow;
        foreach (var record in Retained().ToList())
        {
            if (activePreviews.ContainsKey(record.Id) || record.Purpose is not ("clipboard export" or "drag export" or "opened file")) continue;
            TimeSpan keep = record.Purpose == "opened file" ? TimeSpan.FromDays(1) : TimeSpan.FromHours(1);
            string directory = Location(record);
            bool Stale()
            {
                var files = record.Files.Select(f => Path.Combine(directory, f)).Where(System.IO.File.Exists).ToList();
                DateTime last = files.Select(System.IO.File.GetLastWriteTimeUtc).Append(System.IO.File.GetLastWriteTimeUtc(Path.Combine(directory, "lease.json"))).Max();
                return at - last >= keep && !files.Any(inUse);
            }
            try { if (Stale() && Release(record, Stale)) released++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return released;
    }
    /// Marks the working copy holding `file` as an unsaved nested edit (its write-back failed), so it is kept.
    internal static void MarkUnsaved(string file)
    {
        foreach (var record in Retained().Where(r => file.StartsWith(Location(r) + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
            try { System.IO.File.WriteAllText(Path.Combine(Location(record), "lease.json"), JsonSerializer.Serialize(record with { Purpose = UnsavedNested })); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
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
    /// The working copies on record. A storage root or copy folder that is a link, and a record that is incomplete or
    /// names another folder, are skipped and left as they are (audit issues 177, 179).
    internal static IEnumerable<Record> Retained()
    {
        foreach (string storage in new[] { Root, Path.Combine(Settings.Dir, "archive-content") }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(storage) || Linked(storage)) continue;
            foreach (string directory in Directory.EnumerateDirectories(storage))
            {
                Record record = null;
                try { if (!Linked(directory)) record = JsonSerializer.Deserialize<Record>(System.IO.File.ReadAllText(Path.Combine(directory, "lease.json"))); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
                if (record is { Id: { } id, Files: { } files, Directories: { } directories } && id == Path.GetFileName(directory)
                    && files.All(f => !string.IsNullOrEmpty(f)) && directories.All(d => !string.IsNullOrEmpty(d)))
                    yield return record with { StorageRoot = storage };
            }
        }
    }
    static bool Linked(string path) => (System.IO.File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    internal static void Release(Record record) => Release(record, null);
    /// Takes every file of the copy exclusively (no other program can open it from then on), checks `still` while they are
    /// held, and deletes each through its own handle, so nothing opened after the check is deleted under it (audit issue
    /// 176). False when `still` said no; an IOException names a file in use.
    static bool Release(Record record, Func<bool> still)
    {
        if (record.Id is not { Length: 32 } || !record.Id.All(Uri.IsHexDigit) || record.Files == null || record.Directories == null) throw new IOException("Invalid working-copy identity.");
        if (activePreviews.ContainsKey(record.Id)) throw new IOException("Close the internal preview before releasing this copy.");
        string root = record.StorageRoot ?? Root, directory = Location(record);
        if (!Directory.Exists(directory)) return true;
        if (Linked(root) || Linked(directory) || !string.Equals(Path.GetDirectoryName(directory), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase))
            throw new IOException("The working-copy storage is a link or outside its folder; it was left as it is.");
        var held = new List<SafeFileHandle>();
        try
        {
            foreach (string name in record.Files)
            {
                string path = Checked(directory, name);
                if (!System.IO.File.Exists(path)) continue;
                var handle = CreateFileW(path, Delete | ReadAttributes, 0, IntPtr.Zero, 3, OpenReparsePoint, IntPtr.Zero);
                if (handle.IsInvalid) { handle.Dispose(); throw new IOException("A program is still using " + Path.GetFileName(path) + "; the copy was kept."); }
                held.Add(handle);
            }
            if (still != null && !still()) return false;
            foreach (var handle in held)
            {
                byte delete = 1;
                if (!SetFileInformationByHandle(handle, 4 /* FileDispositionInfo */, ref delete, 1)) throw new IOException("A working-copy file could not be deleted.", Marshal.GetHRForLastWin32Error());
            }
        }
        finally { foreach (var handle in held) handle.Dispose(); }
        foreach (string name in record.Directories.OrderByDescending(n => n.Length))
        { string path = Checked(directory, name); if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path); }
        if (Directory.EnumerateFileSystemEntries(directory).Any(p => Path.GetFileName(p) != "lease.json"))
            throw new IOException("Unrecognized working-copy files remain; they were preserved with the ownership record.");
        System.IO.File.Delete(Path.Combine(directory, "lease.json"));
        if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        return true;
    }
    const uint Delete = 0x00010000, ReadAttributes = 0x80, OpenReparsePoint = 0x00200000;
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref byte information, uint size);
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
