using System.IO;
using System.Windows.Controls;
using FileExplorer.Search;

namespace FileExplorer;

// ARCS-06: what can be done with a search result inside an archive. Copies go the way copies out of an open archive
// go; changes need the archive open, where they are asked for and staged.
public partial class MainWindow
{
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
        m.Items.Add(Item("Add to Drop bin", "\uE7B8", "Ctrl+B", () => AddToBin(sel.Select(x => x.Path))));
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
