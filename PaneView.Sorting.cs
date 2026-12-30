using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer;

// Names in Explorer's order. Sorting by character code put "_drafts" and "~temp" after every letter
// ('_' comes after 'Z'); the shell's own comparison puts them first, and "file2" before "file10".
public sealed class ExplorerOrder : IComparer<string>
{
    public static readonly ExplorerOrder Instance = new();
    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int StrCmpLogicalW(string a, string b);
    public int Compare(string a, string b) => StrCmpLogicalW(a ?? "", b ?? "");
}

// Folders first, ".." always on top, then by the chosen column. With Settings → Browsing → "Sort shortcuts to folders
// with the folders", a shortcut that opens a folder counts as one (its target is read once per row, then kept).
class EntrySort(string key, bool desc) : IComparer
{
    readonly bool shortcuts = Settings.ShortcutsWithFolders;
    bool Folder(Entry e) => e.IsDir || shortcuts && e.FolderTarget != null;

    public int Compare(object a, object b)
    {
        var x = (Entry)a; var y = (Entry)b;
        if (x.IsUp != y.IsUp) return x.IsUp ? -1 : 1;
        if (Folder(x) != Folder(y)) return Folder(x) ? -1 : 1;
        int r = key switch
        {
            "Size" => x.DisplaySize.CompareTo(y.DisplaySize),
            "Capacity"=>x.DriveTotal.CompareTo(y.DriveTotal),
            "Free space"=>x.DriveFree.CompareTo(y.DriveFree),
            "Filesystem"=>ExplorerOrder.Instance.Compare(x.DriveFormat,y.DriveFormat),
            "Connection"=>ExplorerOrder.Instance.Compare(x.DriveConnection,y.DriveConnection),
            "Location"=>ExplorerOrder.Instance.Compare(x.DriveLocation is {Length:>0} dl?dl:x.Location,y.DriveLocation is {Length:>0} dr?dr:y.Location) is var l && l != 0 ? l : ExplorerOrder.Instance.Compare(x.Name, y.Name),
            "Message"=>ExplorerOrder.Instance.Compare(x.Message,y.Message),
            "Type" => ExplorerOrder.Instance.Compare(x.Ext, y.Ext) is var t && t != 0 ? t : ExplorerOrder.Instance.Compare(x.Name, y.Name),
            "Modified" => x.LastChange.CompareTo(y.LastChange),
            "Version" => ExplorerOrder.Instance.Compare(x.Version, y.Version) is var v && v != 0 ? v : ExplorerOrder.Instance.Compare(x.Name, y.Name),
            "Name" => ExplorerOrder.Instance.Compare(x.Name, y.Name),
            _ => ColumnCatalog.Compare(x, y, key) is var o && o != 0 ? o : ExplorerOrder.Instance.Compare(x.Name, y.Name),
        };
        if (r != 0) return desc ? -r : r;
        // Equal values: by name, then by path. The view's sort is not stable, so a tie would move rows at every re-order (CORE-48).
        r = ExplorerOrder.Instance.Compare(x.Name, y.Name);
        return r != 0 ? r : string.Compare(x.Path, y.Path, StringComparison.OrdinalIgnoreCase);
    }
}

public partial class PaneView
{
    void Header_Click(object s, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Column: { } col } || !colKey.TryGetValue(col, out var key)) return;
        SetSort(key, key == sortKey ? !sortDesc : key != "Name"); // size/date: biggest/newest first
    }

    public static readonly string[] SortKeys = { "Name", "Size", "Type", "Modified", "Version" };
    public string SortKey => sortKey;
    public bool SortDescending => sortDesc;

    /// The user's choice: applied, and remembered for this folder (Name ascending is the default, kept as nothing).
    public void SetSort(string key, bool desc)
    {
        if(SpaceAnalyzing)return; // sibling usage order belongs to this temporary view
        if (indexedSearch)
        {
            if (key == "Version") { SearchCoverage.Text = "The index does not hold file versions. Choose Name, Size, Type or Modified."; return; }
            if (key is not ("Name" or "Size" or "Type" or "Modified"))
            {   // The index sorts by what it indexes; any other column sorts the results already shown
                ShowSort(key, desc);
                if (view != null) view.CustomSort = SortFor(key, desc);
                return;
            }
            ShowSort(key, desc);
            Search(searchQuery);
            return;
        }
        if (Dir != "")
        {
            if (RememberSortInProfile(key, desc)) { }
            // BROWSE-16: kept only where it differs from what the folder would take from above
            else if (InheritedSort(Dir) == (key, desc)) Settings.FolderSorts.Remove(Dir);
            else Settings.FolderSorts[Dir] = (key, desc);
        }
        ShowSort(key, desc);
        if (view != null) view.CustomSort = SortFor(key, desc);
        // the selected file stays in sight and keeps the keyboard, wherever the new order put it
        if (List.SelectedItem is { } sel)
            Dispatcher.BeginInvoke(() =>
            {
                List.ScrollIntoView(sel);
                if (List.IsKeyboardFocusWithin) FocusSelectedRow();
            }, DispatcherPriority.Loaded);
    }

    void ShowSort(string key, bool desc)
    {
        sortKey = key; sortDesc = desc;
        ShowSortArrow();
        SortButton.ToolTip=$"Sort: {ColumnCatalog.Header(key)}, {(desc?"descending":"ascending")}";
        System.Windows.Automation.AutomationProperties.SetName(SortButton,$"Sort by {key}, {(desc?"descending":"ascending")}");
    }

    // The column headers are only there in Details, so every mode gets this menu.
    void SortButton_Click(object s, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SortButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var item in SortMenuItems()) menu.Items.Add(item);
        menu.IsOpen = true;
    }

    /// The sort choices, shared by the Sort button and the right-click menu.
    public IEnumerable<object> SortMenuItems()
    {
        foreach (var key in InSearch && !indexedSearch ? SortKeys.Append("Location") : SortKeys)
        {
            var k = key;
            var mi = new MenuItem { Header = key, IsChecked = key == sortKey, FontWeight = key == sortKey ? FontWeights.SemiBold : FontWeights.Normal };
            mi.Click += (_, _) => SetSort(k, k == sortKey ? sortDesc : k != "Name"); // size/date: biggest/newest first
            yield return mi;
        }
        yield return new Separator();
        var reverse = new MenuItem
        {
            Header = sortDesc ? "Ascending" : "Descending",
            Icon = new TextBlock { Text = sortDesc ? "" : "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12 },
        };
        reverse.Click += (_, _) => SetSort(sortKey, !sortDesc);
        yield return reverse;
        yield return new Separator();
        var group = new MenuItem { Header = "Group by date", IsChecked = GroupsByDate, ToolTip = "Today, Yesterday, Last week… in Details, for this folder" };
        group.Click += (_, _) => ToggleDateGroups();
        yield return group;
    }

    // ---- Group by date: per folder, like its sort; shown in Details (in the icon views it waits for Details) ----
    public void ToggleDateGroups()
    {
        if (Dir == "" || Dir == ThisPC) return;
        if (profile != null) { profile.GroupByDate = !profile.GroupByDate; FolderProfiles.Save(notify: false); }
        else if (!Settings.DateGroupFolders.Remove(Dir)) Settings.DateGroupFolders.Add(Dir);
        if (Mode != ViewMode.Details && GroupsByDate) SetView(ViewMode.Details); // groups show only there
        else ApplyGrouping();
        if (List.SelectedItem is { } sel) Dispatcher.BeginInvoke(() => List.ScrollIntoView(sel), DispatcherPriority.Loaded);
    }

    // the view hands the comparer its groups, not their names (a cast to string took 1.0.57's first build down)
    static readonly IComparer DateGroupOrder = Comparer<object>.Create((a, b) => GroupRank(a).CompareTo(GroupRank(b)));
    static int GroupRank(object g) => Array.IndexOf(Entry.DateGroups, (g as CollectionViewGroup)?.Name ?? g); // "" (..) is -1: first

    void ApplyGrouping()
    {
        if (view == null) return;
        bool on = !SpaceAnalyzing&&Mode == ViewMode.Details && GroupsByDate && searchQuery == null;
        if (on == view.GroupDescriptions.Count > 0) return;
        if (on)
        {
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Entry.DateGroup)) { CustomSort = DateGroupOrder });
            view.IsLiveGrouping = true; // a file written now moves to Today
            view.LiveGroupingProperties.Add(nameof(Entry.DateGroup));
        }
        else { view.GroupDescriptions.Clear(); view.IsLiveGrouping = false; view.LiveGroupingProperties.Clear(); }
    }

    // Arrow on the sorted column: ↑ ascending, ↓ descending.
    readonly Dictionary<GridViewColumn, string> colKey = new();

    void ShowSortArrow()
    {
        if (details is not GridView grid) return; // the other views have no headers to mark
        foreach (var c in grid.Columns)
        {
            if (!colKey.TryGetValue(c, out var key)) colKey[c] = key = (string)c.Header;
            // Data, not an element: WPF starts a column drag only when the press comes from the header itself,
            // and an element as the header's content took the press, so columns could not be dragged (COLS-09).
            c.Header = new ColumnHeading(ColumnCatalog.Header(key), key == sortKey ? (sortDesc ? "\uE74B" : "\uE74A") : null);
        }
    }
}
