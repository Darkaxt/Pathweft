using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

// The Drop bin (1.0.43): files and folders gathered from anywhere while browsing — dragged onto the bin, or
// Ctrl+B on a selection — then copied or moved together into the active pane's folder. Paths only: nothing
// moves until Copy or Move is pressed, and the bin lasts for the session.
// Built for big selections (1.0.64–1.0.65): a HashSet answers "already in?", the list is virtualized (only the rows in
// sight get controls and an icon), it changes in place instead of being rebuilt, the folders it spans are counted as
// paths come and go, and the check for what is still on disk runs off the UI thread.
public partial class MainWindow
{
    readonly ObservableCollection<BinItem> bin = new();
    readonly HashSet<string> inBin = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> binFolders = new(StringComparer.OrdinalIgnoreCase); // folder → how many of the bin's items it holds

    public sealed record BinItem(string Path)
    {
        public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\')) is { Length: > 0 } n ? n : Path;
        public string RemoveName => "Take " + Name + " out of the bin";
        public string Folder => System.IO.Path.GetDirectoryName(Path.TrimEnd('\\')) ?? Path;
        internal ArchiveHitSnapshot ArchiveHit { get; init; }
    }

    void AddToBin(IEnumerable<Entry> entries)
    {
        var selected = entries.ToArray();
        AddToBin(selected.Select(e => e.Path), ArchiveHitSnapshot.Capture(selected));
    }

    void AddToBin(IEnumerable<string> paths, ArchiveHitSnapshot[] hits = null)
    {
        var byPath = hits?.ToLookup(hit => hit.Path, StringComparer.OrdinalIgnoreCase);
        int before = bin.Count;
        BinList.ItemsSource = null; // 20,000 additions as one change for the list, not 20,000
        foreach (var p in paths)
            if (inBin.Add(p))
            {
                var item = new BinItem(p) { ArchiveHit = byPath?[p].FirstOrDefault() };
                bin.Add(item);
                binFolders[item.Folder] = binFolders.GetValueOrDefault(item.Folder) + 1;
            }
        BinList.ItemsSource = bin;
        if (!DropBin.IsVisible) { DropBin.Visibility = Visibility.Visible; Motion.Enter(DropBin, rise: 8); }
        ShowBin();
        Status.Text = bin.Count == before ? "Already in the Drop bin" : $"{bin.Count - before:N0} added to the Drop bin";
    }

    void TakeOut(BinItem item)
    {
        inBin.Remove(item.Path);
        bin.Remove(item);
        if (--binFolders[item.Folder] == 0) binFolders.Remove(item.Folder);
    }

    void EmptyBin() { bin.Clear(); inBin.Clear(); binFolders.Clear(); }

    void ShowBin()
    {
        if (BinList.ItemsSource == null) BinList.ItemsSource = bin;
        BinCount.Text = bin.Count > 0 ? bin.Count.ToString("N0") : "";
        BinActions.Visibility = bin.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowBinTarget();
    }

    // A row's icon, when the row is made (it comes into sight): the shell's icon for that file or folder.
    async void BinIcon_Loaded(object s, RoutedEventArgs e)
    {
        if (s is Border { DataContext: BinItem item, Child: null } b && await Task.Run(() => Directory.Exists(item.Path)) is var folder && b.Child == null)
            b.Child = ShellIcon(item.Path, folder ? "" : "", 16, new(0));
    }

    void BinRemove_Click(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not BinItem item) return;
        TakeOut(item);
        ShowBin();
    }

    /// The summary names the folder the buttons would send everything to: the active pane's, which changes as you browse.
    void ShowBinTarget()
    {
        if (bin.Count == 0) { BinSummary.Text = "Drag files here from any folder, or press Ctrl+B on a selection. Then copy or move them all at once."; return; }
        int folders = binFolders.Count;
        var into = active?.Dir is { Length: > 0 } d ? (Path.GetFileName(d.TrimEnd('\\')) is { Length: > 0 } n ? n : d) : "?";
        BinSummary.Text = $"{bin.Count:N0} item{(bin.Count == 1 ? "" : "s")} from {folders:N0} folder{(folders == 1 ? "" : "s")}  ·  into {into}";
    }

    // Copy, never Move, as the drop's effect: the bin only keeps the paths, and a source told "moved" (Explorer)
    // could delete what it sent.
    void Bin_DragOver(object s, DragEventArgs e)
    {
        e.Effects = ArchiveDragData.HasFiles(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void Bin_Drop(object s, DragEventArgs e)
    {
        if (ArchiveDragData.Files(e.Data) is { Length: > 0 } files) AddToBin(files, ArchiveDragData.Hits(e.Data));
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    void BinButton_Click(object s, RoutedEventArgs e)
    {
        DropBin.Visibility = DropBin.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        if (DropBin.Visibility == Visibility.Visible) Motion.Enter(DropBin, rise: 8);
        ShowBin();
    }

    void BinClear_Click(object s, RoutedEventArgs e) { EmptyBin(); ShowBin(); }
    void BinCopy_Click(object s, RoutedEventArgs e) => SendBin(move: false);
    void BinMove_Click(object s, RoutedEventArgs e) => SendBin(move: true);

    /// Everything still on disk goes to the active pane's folder as one transfer; the bin empties.
    async void SendBin(bool move)
    {
        var picked = bin.ToArray();
        var hits = picked.Select(i => i.ArchiveHit).Where(hit => hit != null).ToArray();
        if (move && hits.Length > 0) { Status.Text = "Copy archive search results, or use Open file location to change them."; return; }
        var into = active.Dir;
        EmptyBin();
        ShowBin();
        DropBin.Visibility = Visibility.Collapsed;
        var there = await Task.Run(() => picked.Where(i => i.ArchiveHit != null || Archive.Exists(i.Path)).Select(i => i.Path).ToList());
        int gone = picked.Length - there.Count;
        if (there.Count > 0 && ArchivePasswords(there)) SubmitWithArchiveHits(there, into, move, hits, ask: false); // the bin says how many from how many folders, and where
        if (gone > 0) Status.Text = $"{gone} item{(gone == 1 ? " was" : "s were")} no longer there and stayed out";
    }
}
