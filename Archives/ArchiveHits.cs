using System.IO;
using System.Windows.Controls;
using FileExplorer.Search;

namespace FileExplorer;

// The snapshot travels with delayed copies, not just with the search pane that made them.
internal sealed record ArchiveHitSnapshot(string Path, string Archive, string Stored, long? Index, bool Folder, long Size,
    DateTime Modified, string Algorithm, string Checksum, long? ArchiveSize = null, DateTime? ArchiveModified = null, bool Unstable = false)
{
    internal static ArchiveHitSnapshot From(Entry e) => e.ArchivedIn is not { } a ? null
        : new(e.Path, a.Path, a.Stored, a.Index, e.IsDir, e.Size, e.Modified, a.Algorithm, a.Checksum, a.ArchiveSize, a.ArchiveModified, a.Unstable);

    internal static ArchiveHitSnapshot[] Capture(IEnumerable<Entry> entries) => entries.Where(e => e.InArchive).Select(From).ToArray();

    internal static IOException Changed() => new("The archive has changed since it was listed. Run the search again.");

    internal static void RequireCurrent(string archive, IEnumerable<ArchiveHitSnapshot> hits)
    {
        var list = hits as IReadOnlyList<ArchiveHitSnapshot> ?? hits.ToArray();
        if (list.Any(h => h.Unstable)) throw Changed(); // the listing may be of no version of the archive at all
        var before = DiskStamp(archive);
        CheckStamp(before, list);
        var listing = ArchiveLister.Read(archive, ArchiveLimits.Default, CancellationToken.None);
        if (listing == null) throw Changed();
        foreach (var hit in list)
        {
            if (hit.Path?.StartsWith(archive + "\\", StringComparison.OrdinalIgnoreCase) != true) throw Changed();
            string inner = hit.Path[(archive.Length + 1)..];
            if (hit.Index is not long index)
            {
                if (hit.Folder && listing.Entries.Any(e => MemberPath(e).StartsWith(inner + "\\", StringComparison.OrdinalIgnoreCase))) continue;
                throw Changed();
            }
            if (index < 0 || index >= listing.Entries.Count) throw Changed();
            var member = listing.Entries[(int)index];
            if (!string.Equals(hit.Stored, member.Stored, StringComparison.Ordinal) || !string.Equals(inner, MemberPath(member), StringComparison.OrdinalIgnoreCase)
                || hit.Folder != member.Folder || !hit.Folder && hit.Size != member.Size) throw Changed();
            if (!string.IsNullOrEmpty(hit.Checksum) && !string.IsNullOrEmpty(member.Checksum)
                && string.Equals(hit.Algorithm, member.Algorithm, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(hit.Checksum, member.Checksum, StringComparison.OrdinalIgnoreCase)) throw Changed();
            }
            else if (hit.Modified != default && member.Modified is long time)
            {
                var actual = DateTime.FromFileTimeUtc(time);
                if (member.Local) actual = DateTime.SpecifyKind(actual, DateTimeKind.Local).ToUniversalTime();
                if ((actual - hit.Modified.ToUniversalTime()).Duration() > TimeSpan.FromSeconds(2)) throw Changed();
            }
        }
        var after = DiskStamp(archive);
        if (after == null || before != after) throw Changed();
    }

    static (long Size, DateTime Modified)? DiskStamp(string archive)
    {
        try
        {
            var info = new FileInfo(archive);
            if (!info.Exists || (info.Attributes & FileAttributes.Directory) != 0) return null;
            return (info.Length, info.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    static void CheckStamp((long Size, DateTime Modified)? disk, IReadOnlyList<ArchiveHitSnapshot> hits)
    {
        foreach (var hit in hits)
        {
            if (hit.ArchiveSize is long expectedSize && (disk is not var (size, _) || size != expectedSize)) throw Changed();
            if (hit.ArchiveModified is DateTime expectedModified && (disk is not var (_, modified) || modified != expectedModified.ToUniversalTime())) throw Changed();
        }
    }

    static string MemberPath(ListedEntry entry) => (entry.Search ?? entry.Stored).Replace('/', '\\').Trim('\\');
}

// ARCS-06: what can be done with a search result inside an archive. Copies go the way copies out of an open archive
// go; changes need the archive open, where they are asked for and staged.
public partial class MainWindow
{
    Job SubmitWithArchiveHits(List<string> paths, string destination, bool move, ArchiveHitSnapshot[] hits, bool ask = true, bool journal = true)
    {
        if (hits is not { Length: > 0 }) return Submit(paths, destination, move, ask, journal: journal);
        if (closingPreviews || paths.Count == 0 || destination == PaneView.ThisPC) return null;
        if (move || RemoteAddress.IsRemote(destination))
        {
            Status.Text = "Copy archive search results to a local folder; use Open file location to change them.";
            return null;
        }
        if (ask && !ArchivePasswords(paths)) return null;
        Settings.Bump(Settings.RecentDestinations, destination, Settings.DestinationsMax);
        return TrackSubmittedJob(Ferry.Submit(paths, destination, false, job => Archive.Transfer(job, hits), "Copy archive entries"));
    }

    /// True when the selection holds something inside an archive: the status line says so and nothing is changed.
    bool RefusedInArchive(IEnumerable<Entry> selection)
    {
        if (selection.FirstOrDefault(e => e.InArchive) is not { } first) return false;
        Status.Text = $"“{first.Name}” lies inside {Path.GetFileName(first.ArchivedIn.Path)}: use Open file location first, then change it there";
        return true;
    }

    /// The right-click menu when the selection holds a result inside an archive, alone or beside ordinary files.
    ContextMenu ArchiveHitMenu(PaneView p, List<Entry> sel)
    {
        var first = sel[0];
        bool one = sel.Count == 1;
        var m = new ContextMenu();
        if (one)
        {
            m.Items.Add(Item("Open", "\uE8E5", "Enter", () => p.OpenSelected()));
            m.Items.Add(Item("Open file location", "\uE838", "", () => p.OpenArchiveLocation(first)));
            m.Items.Add(Item("Show the archive", "\uF012", "", () => { p.Navigate(Path.GetDirectoryName(first.ArchivedIn.Path), Path.GetFileName(first.ArchivedIn.Path)); p.FocusList(); }));
            m.Items.Add(Item("Quick View", "\uE7B3", "Space", QuickView));
            m.Items.Add(new Separator());
        }
        m.Items.Add(Item("Copy", "", "Ctrl+C", () => ClipboardPut(cut: false)));
        m.Items.Add(Item("Copy to other pane", "", "Ctrl+F5", () => Transfer(false), !Settings.SinglePane));
        m.Items.Add(SendTo("Copy to", "\uE8C8", p, sel, move: false));
        m.Items.Add(Item("Add to Drop bin", "\uE7B8", "Ctrl+B", () => AddToBin(sel)));
        m.Items.Add(new Separator());
        var details = Item("Copy details", "\uE8C8", "", () => { });
        details.Items.Add(Item("Copy path", "", "Ctrl+Shift+C", () => PutText(Entry.QuotedPaths(sel), "Path copied")));
        details.Items.Add(Item("Copy name", "", "", () => PutText(string.Join(Environment.NewLine, sel.Select(x => x.Name)), "Name copied")));
        foreach (var detail in CopyDetailItems(p, sel)) details.Items.Add(detail);
        m.Items.Add(details);
        if (one && SameChecksum(first) is { } same)
            m.Items.Add(Item("Find files with the same checksum", "\uE721", "", () => p.ApplySearchRequest(same)));
        return m;
    }

    /// Everything with this checksum and size inside the archives listed; null when the archive stores none.
    internal static PaneSearchRequest SameChecksum(Entry entry) =>
        entry.IsDir || entry.ArchivedIn is not { Checksum.Length: > 0, Algorithm: "crc32" or "blake2sp" } at ? null
            : new(PaneView.ThisPC, $"{at.Algorithm}:{at.Checksum} size:{entry.Size}", 1, "Name", false, SearchMatchOptions.Archives);
}
