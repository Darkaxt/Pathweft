using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace FileExplorer;

internal enum DownloadRowKind { Download, Torrent, Set, Folder, File }

/// One line of the Downloads list as DownloadTree lays it out. Item is what the line shows; Whole the torrent of the engine it is, or is a part of.
/// Members: the files a line of a torrent's part stands for, or the downloads a TorBox line stands for.
internal sealed record DownloadNode(string Key, DownloadRowKind Kind, DownloadItem Item, DownloadItem Whole = null, DownloadItem[] Members = null, int Depth = 0,
    bool HasChildren = false, bool Open = false, bool Forced = false, string OpenKey = null, string ParentKey = null, string Note = null, int Failed = 0);

/// TORR-04: which lines the list has, without a window.
internal static class DownloadTree
{
    /// A file of a torrent. Download: what acting on it acts on.
    sealed record Leaf(string Path, DownloadItem Item, DownloadItem Download, string Note, bool Bad);

    sealed record Entry(DownloadNode Node, Func<List<Leaf>> Leaves);

    /// open: the OpenKeys of the open lines. sort: a column's name; null is the order of the queue, which only whole downloads have.
    internal static List<DownloadNode> Rows(IEnumerable<DownloadItem> items, ICollection<string> open, string search = "", string sort = null, bool descending = false, Func<DownloadItem, string> note = null)
    {
        note ??= i => i.Unpack;
        search = search?.Trim() ?? "";
        var rows = new List<DownloadNode>();
        foreach (var (node, leavesOf) in Sorted(Entries(items.DistinctBy(i => i.Gid), note), e => e.Node, sort, descending))
        {
            List<Leaf> leaves = null;
            bool forced = false;
            if (search.Length > 0)
            {
                var found = leavesOf?.Invoke().Where(l => Has(l.Path, search)).ToList();
                if (found is { Count: > 0 }) (leaves, forced) = (found, true);
                else if (!Has(node.Item.Name, search)) continue;
            }
            bool shown = leavesOf != null && (forced || open.Contains(node.OpenKey));
            rows.Add(node with { HasChildren = leavesOf != null, Open = shown, Forced = forced });
            if (shown) Children(rows, node, node.Key + "/", node.OpenKey + "/", "", leaves ?? leavesOf(), forced, open, sort, descending);
        }
        return rows;
    }

    static bool Has(string text, string search) => text.Contains(search, StringComparison.CurrentCultureIgnoreCase) || search.Contains('\\') && text.Contains(search.Replace('\\', '/'), StringComparison.CurrentCultureIgnoreCase);

    static IEnumerable<Entry> Entries(IEnumerable<DownloadItem> items, Func<DownloadItem, string> note)
    {
        var all = items.ToArray();
        var sets = all.Where(i => i.Set != null).GroupBy(i => i.Set.Id).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        foreach (var item in all)
        {
            // TORR-10: at the place of its first file.
            if (item.Set != null) { if (sets.Remove(item.Set.Id, out var members)) yield return SetEntry(members, note); }
            else yield return TorrentEntry(item, note);
        }
    }

    static Entry SetEntry(DownloadItem[] members, Func<DownloadItem, string> note)
    {
        var set = members[0].Set;
        string key = "torbox:" + set.Id, name = set.Name.Length > 0 ? set.Name : "Torrent";
        if (members is [var only])
        {
            string path = Inside(only.SetPath, name).Replace('/', '\\');
            return new(new(only.Gid, DownloadRowKind.Download, only with { Name = path.Length == 0 || path == name ? only.Name : name + "\\" + path }, Members: [only], Note: note(only)), null);
        }
        List<Leaf> Leaves() => [.. members.Select(m =>
        {
            string path = Inside(m.SetPath, name);
            if (path.Length == 0) path = m.Name;
            return new Leaf(path, m with { Name = Last(path) }, m, note(m), m.Status == "error");
        })];
        var sum = Sum(key, name, members, members[0].Dir) with { From = DownloadSource.ByTorBox };
        return new(new(key, DownloadRowKind.Set, sum, Members: members, OpenKey: key, Note: NoteOf(sum, members, note), Failed: members.Count(m => m.Status == "error")), Leaves);
    }

    static Entry TorrentEntry(DownloadItem item, Func<DownloadItem, string> note)
    {
        var files = item.TorrentFiles;
        if (files is not { Length: > 0 } || item.TorrentFileCount < 2 && files.Length < 2) return new(new(item.Gid, DownloadRowKind.Download, item, Note: note(item)), null);
        if (files is [var one])
        {
            var file = FileOf(item, one);
            // It stands still by itself while its torrent goes on.
            bool own = item.Status is "active" or "waiting" && file.Status is "paused" or "error";
            var shown = item with
            {
                Name = item.Name + "\\" + Inside(one.Name, item.Name).Replace('/', '\\'), TotalLength = file.TotalLength, CompletedLength = file.CompletedLength, Dir = file.Dir, Files = file.Files,
                Status = own ? file.Status : item.Status, ErrorMessage = own ? file.ErrorMessage : item.ErrorMessage,
            };
            return new(new(item.Gid, DownloadRowKind.Download, shown, item, [file], Note: file.Unpack ?? note(item)), null);
        }
        var sum = item with { TotalLength = files.Sum(f => f.Length), CompletedLength = files.Sum(f => f.Done) };
        List<Leaf> Leaves() => [.. files.Select(f => { var i = FileOf(item, f); return new Leaf(Inside(f.Name, item.Name), i, i, i.Unpack, f.Error.Length > 0); })];
        return new(new(item.Gid, DownloadRowKind.Torrent, sum, item, OpenKey: string.IsNullOrEmpty(item.InfoHash) ? item.Gid : item.InfoHash, Note: note(item),
            Failed: item.Status == "error" ? 0 : files.Count(f => f.Error.Length > 0)), Leaves); // of a failed torrent each has its error
    }

    /// The file as a download, so that whatever shows, opens or sorts one does the same with it. A second copy that failed is a note of a finished file.
    internal static DownloadItem FileOf(DownloadItem torrent, DownloadTorrentFile f) => torrent with
    {
        Gid = DownloadFileId.Of(torrent.Gid, f.Index), Name = Last(f.Name), Status = f.State, TotalLength = f.Length, CompletedLength = f.Done, DownloadSpeed = 0, UploadSpeed = 0, PayloadRateUnknown = true,
        Dir = Path.GetDirectoryName(f.Place) is { Length: > 0 } dir ? dir : torrent.Dir, Files = f.Place.Length > 0 ? [f.Place] : [], FileLengths = [f.Length],
        ErrorCode = "", ErrorMessage = f.State == "error" ? f.Error : "", ModuleNote = null, Blocked = null, FailureEpisode = null, Again = 0, Phase = null, GroupPayloadSpeed = null, Returning = false,
        Unpack = f.State != "error" && f.Error.Length > 0 ? f.Error : f.Unpack, Uploaded = 0, Seeding = false, SelectedFileCount = 1, Chooses = null, TorrentFiles = null, TorrentFileCount = 0,
    };

    static string Last(string path) => path[(path.LastIndexOf('/') + 1)..];

    /// Without the torrent's own folder, which its line stands for.
    static string Inside(string path, string torrent)
    {
        path = (path ?? "").Trim('/');
        return torrent.Length > 0 && path.StartsWith(torrent + "/", StringComparison.OrdinalIgnoreCase) ? path[(torrent.Length + 1)..] : path;
    }

    /// Several as one. What still moves says more than what has ended.
    static DownloadItem Sum(string gid, string name, IReadOnlyList<DownloadItem> of, string dir)
    {
        string status = new[] { "active", "waiting", "paused", "error", "complete" }.FirstOrDefault(s => of.Any(i => i.Status == s)) ?? of[0].Status;
        var such = of.Where(i => i.Status == status).ToArray();
        var shown = such.OrderByDescending(i => i.PayloadSpeed > 0)
            .ThenBy(i => i.HasDeadline ? i.Again : long.MaxValue).First();
        return shown with
        {
            Phase = shown.DisplayPhase, GroupPayloadSpeed = of.Sum(i => i.PayloadSpeed), PayloadRateUnknown = such.All(i => i.PayloadRateUnknown),
            Gid = gid, Name = name, Status = status, TotalLength = of.Sum(i => i.ProgramCandidates == 0 ? i.TotalLength : 0), CompletedLength = of.Sum(i => i.ProgramCandidates == 0 ? i.CompletedLength : 0),
            ProgramCandidates = of.Sum(i => i.ProgramCandidates),
            DownloadSpeed = of.Sum(i => i.DownloadSpeed), UploadSpeed = of.Sum(i => i.UploadSpeed), Dir = dir, Files = [], FileLengths = null, ErrorCode = "", ErrorMessage = "",
            Blocked = status == "error" ? such.FirstOrDefault(i => i.Blocked != null)?.Blocked : null, FailureEpisode = null, Unpack = null, Returning = such.All(i => i.Returning),
            Chooses = of.All(i => i.Chooses != null) ? of[0].Chooses : null, SelectedFileCount = of.Count(i => i.ProgramCandidates == 0), TorrentFiles = null, TorrentFileCount = 0, Set = null, SetPath = null,
        };
    }

    static string NoteOf(DownloadItem sum, IEnumerable<DownloadItem> of, Func<DownloadItem, string> note)
    {
        string[] notes = [.. of.Where(i => i.Status == sum.Status).Select(note).Where(n => !string.IsNullOrEmpty(n))];
        return notes.FirstOrDefault(n => n != "Unpacked") ?? notes.FirstOrDefault();
    }

    static void Children(List<DownloadNode> rows, DownloadNode under, string keys, string openKeys, string path, List<Leaf> leaves, bool forced, ICollection<string> open, string sort, bool descending)
    {
        var folders = new Dictionary<string, List<Leaf>>(StringComparer.OrdinalIgnoreCase);
        var files = new List<DownloadNode>();
        foreach (var leaf in leaves)
        {
            int end = leaf.Path.IndexOf('/', path.Length);
            if (end < 0)
            {
                files.Add(new(leaf.Item.Gid, DownloadRowKind.File, leaf.Item, under.Whole, [leaf.Download], under.Depth + 1, ParentKey: under.Key, Note: leaf.Note, Failed: leaf.Bad && leaf.Item.Status != "error" ? 1 : 0));
                continue;
            }
            string name = leaf.Path[path.Length..end];
            if (!folders.TryGetValue(name, out var inside)) folders[name] = inside = [];
            inside.Add(leaf);
        }
        var nodes = folders.Select(f =>
        {
            string own = path + f.Key, place = PlaceOf(f.Value[0], own.Length);
            var items = f.Value.ConvertAll(l => l.Item);
            var sum = Sum(keys + own, f.Key, items, place.Length > 0 ? Path.GetDirectoryName(place) ?? "" : under.Item.Dir) with { Files = place.Length > 0 ? [place] : [] };
            string openKey = openKeys + own;
            return (Node: new DownloadNode(keys + own, DownloadRowKind.Folder, sum, under.Whole, [.. f.Value.Select(l => l.Download)], under.Depth + 1, true, forced || open.Contains(openKey), forced, openKey, under.Key,
                NoteOf(sum, items, i => i.Unpack), f.Value.Count(l => l.Bad)), Leaves: f.Value);
        });
        foreach (var (node, inside) in Sorted(nodes, n => n.Node, sort ?? "Name", descending))
        {
            rows.Add(node);
            if (node.Open) Children(rows, node, keys, openKeys, node.Key[keys.Length..] + "/", inside, forced, open, sort, descending);
        }
        rows.AddRange(Sorted(files, n => n, sort ?? "Name", descending));
    }

    /// Where the folder is on disk: up from one of its files, as far as that file stands below it.
    static string PlaceOf(Leaf leaf, int folder)
    {
        string place = leaf.Item.FirstFile ?? "";
        for (int up = leaf.Path.AsSpan(folder).Count('/'); up > 0 && place.Length > 0; up--) place = Path.GetDirectoryName(place) ?? "";
        return place;
    }

    /// Equal ones by name inside a torrent, and in the order of the queue outside.
    static IEnumerable<T> Sorted<T>(IEnumerable<T> all, Func<T, DownloadNode> of, string by, bool descending)
    {
        if (by == null) return all;
        Func<DownloadNode, double> number = by switch
        {
            "Size" => n => n.Item.TotalLength,
            "Progress" => n => n.Item.Progress,
            "Download" => n => n.Item.PayloadSpeed,
            "Upload" => n => n.Item.UploadSpeed,
            "Time left" => n => DownloadRow.SecondsLeft(n.Item) ?? double.MaxValue,
            _ => null,
        };
        Func<DownloadNode, string> text = by switch
        {
            "Source" => n => n.Item.From?.Text,
            "Folder" => n => n.Item.Dir,
            "Status" => n => DownloadRow.StatusOf(n.Item, n.Note),
            _ => n => n.Item.Name,
        };
        var named = by == "Name" ? all : all.OrderBy(x => of(x).Depth == 0 ? "" : of(x).Item.Name, ExplorerOrder.Instance);
        if (number != null) return descending ? named.OrderByDescending(x => number(of(x))) : named.OrderBy(x => number(of(x)));
        return descending ? named.OrderByDescending(x => text(of(x)), ExplorerOrder.Instance) : named.OrderBy(x => text(of(x)), ExplorerOrder.Instance);
    }

    /// Makes the list these lines and says whether any came, went or moved. The rows that stay are the same objects, so selection and place stay with them.
    internal static bool Arrange(ObservableCollection<DownloadRow> rows, List<DownloadNode> nodes)
    {
        bool trees = nodes.Exists(n => n.HasChildren), changed = false;
        var wanted = nodes.Select(n => n.Key).ToHashSet(StringComparer.Ordinal);
        for (int i = rows.Count - 1; i >= 0; i--)
            if (!wanted.Contains(rows[i].Gid)) { rows.RemoveAt(i); changed = true; }
        var byKey = rows.ToDictionary(r => r.Gid, StringComparer.Ordinal);
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (byKey.TryGetValue(node.Key, out var row))
            {
                row.Update(node, trees);
                if (ReferenceEquals(rows[i], row)) continue;
                int from = i + 1;
                while (!ReferenceEquals(rows[from], row)) from++;
                rows.Move(from, i);
            }
            else
            {
                row = new DownloadRow { Gid = node.Key };
                row.Update(node, trees);
                rows.Insert(i, row);
            }
            changed = true;
        }
        return changed;
    }
}

// DL-05, DL-06, DL-23..DL-26, TORR-04: one row in the Network > Downloads list, updated in place by Gid. A file of a torrent has gid#N, a folder and a TorBox torrent a key of their own.
public sealed class DownloadRow : INotifyPropertyChanged
{
    public string Gid { get; internal set; }
    string name, sourceText = "", sourceTip, folder, sizeText, progressText, downSpeedText, upSpeedText, etaText, statusText;
    Thickness indent;
    Visibility arrow = Visibility.Collapsed;
    bool isOpen;
    internal DownloadItem Item { get; private set; }
    /// The line as laid out; null for one that was only given a download.
    internal DownloadNode Node { get; private set; }
    /// The download of the engine it is, or is a part of.
    internal DownloadItem Engine => Node?.Whole ?? Item;
    /// A file or folder of a torrent.
    internal bool IsPart => Node is { Kind: DownloadRowKind.File or DownloadRowKind.Folder, Whole: not null };
    /// The downloads it belongs to: its torrent, or the files that TorBox fetches.
    internal DownloadItem[] Downloads => Node?.Whole is { } whole ? [whole] : Node?.Members ?? [Item];
    /// The one file of its torrent that has a line, and stands still by itself.
    internal bool FileAlone => Node is { Kind: DownloadRowKind.Download, Whole: { } whole } && whole.Status != Item.Status;

    public string Name { get => name; private set => Set(ref name, value, nameof(Name)); }
    public string SourceText { get => sourceText; private set => Set(ref sourceText, value, nameof(SourceText)); }
    public string SourceTip { get => sourceTip; private set => Set(ref sourceTip, value, nameof(SourceTip)); }
    public string Folder { get => folder; private set => Set(ref folder, value, nameof(Folder)); }
    public string SizeText { get => sizeText; private set => Set(ref sizeText, value, nameof(SizeText)); }
    public string ProgressText { get => progressText; private set => Set(ref progressText, value, nameof(ProgressText)); }
    public string DownSpeedText { get => downSpeedText; private set => Set(ref downSpeedText, value, nameof(DownSpeedText)); }
    public string UpSpeedText { get => upSpeedText; private set => Set(ref upSpeedText, value, nameof(UpSpeedText)); }
    public string EtaText { get => etaText; private set => Set(ref etaText, value, nameof(EtaText)); }
    public string StatusText { get => statusText; private set => Set(ref statusText, value, nameof(StatusText)); }
    public Thickness Indent { get => indent; private set { if (indent == value) return; indent = value; Told(nameof(Indent)); } }
    /// Hidden keeps its place, so that names of one level stand in line.
    public Visibility Arrow { get => arrow; private set { if (arrow == value) return; arrow = value; Told(nameof(Arrow)); } }
    public bool IsOpen { get => isOpen; private set { if (isOpen == value) return; isOpen = value; Told(nameof(IsOpen)); Told(nameof(ArrowName)); } }
    public string ArrowName => IsOpen ? "Close" : "Open";

    public event PropertyChangedEventHandler PropertyChanged;

    void Told(string prop) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));

    void Set(ref string field, string value, string prop)
    {
        if (string.Equals(field, value, StringComparison.Ordinal)) return;
        field = value;
        Told(prop);
    }

    static string Soon(long seconds) => seconds < 60 ? "under a minute" : seconds <= 90 * 60 ? $"{(seconds + 59) / 60} min" : seconds <= 48 * 3600 ? $"{(seconds + 3599) / 3600} h" : $"{(seconds + 86399) / 86400} days";

    internal void Update(DownloadNode node, bool trees)
    {
        Node = node;
        Indent = new(node.Depth * 16, 0, 0, 0);
        Arrow = node.HasChildren ? Visibility.Visible : trees ? Visibility.Hidden : Visibility.Collapsed;
        IsOpen = node.Open;
        Show(node.Item, node.Note, node.Failed == 0 || node.Kind == DownloadRowKind.File ? "" : node.Failed == 1 ? " · 1 file has an error" : $" · {node.Failed:N0} files have an error");
    }

    internal void Update(DownloadItem item, string extraNote) => Show(item, extraNote, "");

    void Show(DownloadItem item, string extraNote, string failed)
    {
        Item = item;
        string eta = "";
        if (SecondsLeft(item) is { } left)
        {
            var sec = TimeSpan.FromSeconds(left);
            eta = sec.TotalHours >= 1 ? $"{(int)sec.TotalHours}h {sec.Minutes}m" : sec.TotalMinutes >= 1 ? $"{sec.Minutes}m {sec.Seconds}s" : $"{Math.Max(1, sec.Seconds)}s";
        }
        Name = DownloadSource.Shown(item.Name);
        SourceText = item.From?.Text ?? "";
        SourceTip = item.From?.Tip;
        Folder = item.Dir;
        SizeText = item.TotalLength > 0 ? MainWindow.Fmt(item.TotalLength) : "—";
        bool nodeIsCandidate = Node?.Kind is not (DownloadRowKind.Set or DownloadRowKind.Folder);
        if (item.ProgramCandidates > 0 && nodeIsCandidate) SizeText = item.TotalLength > 0 ? SizeText + " (candidate)" : "—";
        ProgressText = item.ProgramCandidates > 0 && (nodeIsCandidate || item.TotalLength == 0) ? "—" : $"{item.Progress:0.#}%";
        DownSpeedText = item.PayloadSpeed > 0 ? MainWindow.Fmt(item.PayloadSpeed) + "/s" : "";
        UpSpeedText = item.IsTorrent && item.UploadSpeed > 0 ? MainWindow.Fmt(item.UploadSpeed) + "/s" : "";
        EtaText = eta;
        StatusText = StatusOf(item, extraNote) + failed;
    }

    internal static double? SecondsLeft(DownloadItem item) =>
        item.PayloadSpeed > 0 && item.TotalLength > item.CompletedLength ? (item.TotalLength - item.CompletedLength) / (double)item.PayloadSpeed : null;

    internal static string ActivityOf(DownloadItem item)
    {
        if (item.DisplayPhase == "remote_missing") return "Saved TorBox download on hold";
        if (item.DisplayPhase == "remote_recovered") return "Found at TorBox; still on hold";
        if (item.AutoTorrentHeld) return item.AutoTorrentSelection;
        if (item.Blocked != null) return item.Blocked.Text;
        if (item.Chooses != null && item.ProgramCandidates > 0 && item.Status == "paused") return DownloadsClient.ProgramChoiceActivity;
        if (item.Chooses != null && item.ProgramCandidates == 0) return "Choose files";
        if (item.HasDeadline)
        {
            string action = item.DisplayPhase == "recheck" ? "Recheck" : "Retry";
            if (item.Again <= 0) return $"{action} due";
            string remaining = item.Again < 60 ? $"{item.Again}s" : Soon(item.Again);
            return $"{action} in {remaining}";
        }
        if (item.Status is "active" or "waiting" or "sending")
        {
            if (item.DisplayPhase == "remote_fetching") return "Fetching at TorBox";
            if (item.DisplayPhase == "remote_wait") return "Waiting at TorBox";
        }
        return item.Status switch
        {
            "active" when item.PayloadSpeed > 0 => "Downloading",
            "active" when item.Seeding => "Seeding",
            "active" when item.PayloadRateUnknown => "Active",
            "active" => "Waiting for data",
            "sending" => "Sending link",
            "waiting" => "Waiting",
            "paused" => "Paused",
            "complete" => "Complete",
            "error" => "Error",
            "removed" => "Removed",
            _ => item.Status ?? ""
        };
    }

    internal static string StatusOf(DownloadItem item, string extraNote, bool showError = true)
    {
        string status = ActivityOf(item);
        if (item.AutoTorrentHeld) return status;
        if (item.ProgramCandidates > 0)
        {
            string candidates = $"{item.ProgramCandidates} candidate{(item.ProgramCandidates == 1 ? "" : "s")}";
            status += item.Chooses != null && item.Status == "paused" ? $" · {candidates}" : $" · {candidates} pending program choice";
        }
        if (item.Blocked != null) return status;
        if (showError && item.Status == "error" && !string.IsNullOrEmpty(item.ErrorMessage)) status += ": " + item.ErrorMessage;
        string note = item.HasDeadline && !string.IsNullOrEmpty(item.ModuleNote) ? item.ModuleNote
            : !string.IsNullOrEmpty(extraNote) ? extraNote : item.ModuleNote;
        if (!item.HasDeadline && item is { Status: "waiting", Again: > 0 } && !string.IsNullOrEmpty(note) && !note.Contains("next try", StringComparison.Ordinal))
            note += ", tries again in " + Soon(item.Again);
        return string.IsNullOrEmpty(note) ? status : string.IsNullOrEmpty(status) ? note : $"{status} ({note})";
    }
}

internal sealed class DownloadsListView : ListView
{
    internal DownloadsListView() => SetResourceReference(StyleProperty, typeof(ListView)); // a style without a key is only for its own type

    /// Selects this row alone. With the keyboard there, Shift goes on from it.
    internal void GoTo(object item, bool focus)
    {
        SelectedItem = item;
        ScrollIntoView(item);
        if (focus) Focus(item);
    }

    internal void Focus(object item)
    {
        UpdateLayout(); // the row may have come with this change
        if (ItemContainerGenerator.ContainerFromItem(item) is not ListViewItem container) return;
        container.Focus();
        AnchorItem = item;
    }
}

// TORR-04, TORR-05: the list as a tree, its search and its order.
internal sealed partial class PerformancePanel
{
    readonly HashSet<string> downloadsOpen = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<GridViewColumn, string> downloadsColumns = [];
    readonly TextBox downloadsSearch = new() { Tag = "Search downloads", Width = 230, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) };
    /// The list as last read, also what the search hides.
    IReadOnlyList<DownloadItem> downloadsItems = [];
    Dictionary<string, string> downloadsNotes;
    string downloadsSort;
    bool downloadsSortDown;

    static DataTemplate DownloadNameCell() => (DataTemplate)XamlReader.Parse("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <DockPanel Margin="{Binding Indent}">
            <Button DockPanel.Dock="Left" Style="{x:Null}" Focusable="False" VerticalAlignment="Center" Visibility="{Binding Arrow}" AutomationProperties.Name="{Binding ArrowName}">
              <Button.Template>
                <ControlTemplate TargetType="Button">
                  <Border Background="Transparent" Width="16" Height="16">
                    <Path x:Name="Mark" Data="M0,0 L0,6 L6,0 z" Fill="{DynamicResource Muted}" HorizontalAlignment="Center" VerticalAlignment="Center" RenderTransformOrigin="0.5,0.5">
                      <Path.RenderTransform><RotateTransform Angle="135"/></Path.RenderTransform>
                    </Path>
                  </Border>
                  <ControlTemplate.Triggers>
                    <DataTrigger Binding="{Binding IsOpen}" Value="True">
                      <Setter TargetName="Mark" Property="RenderTransform"><Setter.Value><RotateTransform Angle="180"/></Setter.Value></Setter>
                    </DataTrigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Button.Template>
            </Button>
            <TextBlock Text="{Binding Name}" ToolTip="{Binding Name}" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
          </DockPanel>
        </DataTemplate>
        """);

    void BuildDownloadsTree(GridView view)
    {
        foreach (var column in view.Columns) downloadsColumns[column] = (string)column.Header;
        downloadsList.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is GridViewColumnHeader { Column: { } column }) SortDownloads(downloadsColumns[column]);
            else if (e.OriginalSource is Button { DataContext: DownloadRow row }) ToggleDownload(row);
        }));
        downloadsSearch.Does("window:search_files").SetResourceReference(StyleProperty, "PerformanceFilter");
        AutomationProperties.SetName(downloadsSearch, "Search downloads");
        downloadsSearch.TextChanged += (_, _) => ShowDownloadRows();
        downloadsSearch.KeyDown += (_, e) => { if (e.Key == Key.Escape && downloadsSearch.Text.Length > 0) { downloadsSearch.Text = ""; e.Handled = true; } };
    }

    /// The other way round the second time, and the third time the order of the queue.
    void SortDownloads(string column)
    {
        if (downloadsSort != column) (downloadsSort, downloadsSortDown) = (column, false);
        else if (!downloadsSortDown) downloadsSortDown = true;
        else (downloadsSort, downloadsSortDown) = (null, false);
        foreach (var (shown, name) in downloadsColumns) shown.Header = name == downloadsSort ? name + (downloadsSortDown ? " ⌄" : " ⌃") : name;
        ShowDownloadRows();
    }

    string DownloadNote(DownloadItem item) => !string.IsNullOrEmpty(item.Unpack) ? item.Unpack : downloadsNotes?.GetValueOrDefault(item.Gid);

    /// Lays the list out again as last read. What is selected, has the keyboard and stands at the top stays, as far as it is still there.
    void ShowDownloadRows()
    {
        var nodes = DownloadTree.Rows(downloadsItems, downloadsOpen, downloadsSearch.Text, downloadsSort, downloadsSortDown, DownloadNote);
        var focused = FocusedDownload();
        var scroll = DownloadsScroll();
        int top = scroll == null ? 0 : (int)scroll.VerticalOffset;
        DownloadRow[] from = top > 0 && top < downloadsRows.Count ? [.. downloadsRows.Skip(top)] : [];
        if (!DownloadTree.Arrange(downloadsRows, nodes)) return;
        if (from.Length > 0)
        {
            var stay = downloadsRows.ToHashSet();
            // At the very top the list stays there, and new downloads come into view.
            if (from.FirstOrDefault(stay.Contains) is { } first && downloadsRows.IndexOf(first) is var at && at != top) scroll.ScrollToVerticalOffset(at);
        }
        if (focused != null && !ReferenceEquals(FocusedDownload(), focused))
        {
            if (downloadsRows.Contains(focused)) downloadsList.Focus((object)focused);
            else if (downloadsList.SelectedItem is { } selectedRow) downloadsList.Focus(selectedRow);
            else downloadsList.Focus();
        }
    }

    DownloadRow FocusedDownload() => Keyboard.FocusedElement is ListViewItem { DataContext: DownloadRow row } && downloadsList.IsKeyboardFocusWithin ? row : null;

    ScrollViewer DownloadsScroll()
    {
        DependencyObject at = downloadsList;
        while (at is not ScrollViewer && at != null && VisualTreeHelper.GetChildrenCount(at) > 0) at = VisualTreeHelper.GetChild(at, 0);
        return at as ScrollViewer;
    }

    void ToggleDownload(DownloadRow row)
    {
        if (row.Node is not { HasChildren: true, Forced: false } node) return;
        if (!node.Open) downloadsOpen.Add(node.OpenKey);
        else
        {
            downloadsOpen.Remove(node.OpenKey);
            // Its files go from the list: what was chosen or had the keyboard among them is now their torrent or folder.
            var under = downloadsRows.SkipWhile(r => !ReferenceEquals(r, row)).Skip(1).TakeWhile(r => r.Node?.Depth > node.Depth).ToHashSet();
            var focused = FocusedDownload();
            if (SelectedDownloadRows().Any(under.Contains) && !downloadsList.SelectedItems.Contains(row)) downloadsList.SelectedItems.Add(row);
            if (focused != null && under.Contains(focused)) downloadsList.Focus((object)row);
        }
        ShowDownloadRows();
    }

    /// As in the folder tree: Right opens or goes to the first below, Left closes or goes to the one above.
    bool TreeKey(Key key, DownloadRow row)
    {
        if (row?.Node is not { } node || key is not (Key.Left or Key.Right)) return false;
        if (key == Key.Right)
        {
            if (!node.HasChildren) return false;
            if (!node.Open) ToggleDownload(row);
            else downloadsList.GoTo(downloadsRows[downloadsRows.IndexOf(row) + 1], focus: true);
            return true;
        }
        if (node is { HasChildren: true, Open: true, Forced: false }) ToggleDownload(row);
        else if (downloadsRows.FirstOrDefault(r => r.Gid == node.ParentKey) is { } parent) downloadsList.GoTo(parent, focus: true);
        else return false;
        return true;
    }

    /// What is selected, each once: whole downloads, and files of torrents that are not selected themselves.
    /// lines: a torrent's only line is its file when that one stands still by itself.
    (DownloadItem[] Whole, DownloadItem[] Files) SelectedTargets(bool lines = false)
    {
        var rows = SelectedDownloadRows();
        bool Part(DownloadRow r) => r.IsPart || lines && r.FileAlone;
        var whole = rows.Where(r => !Part(r)).SelectMany(r => r.Downloads).DistinctBy(i => i.Gid).ToArray();
        var taken = whole.Select(i => i.Gid).ToHashSet(StringComparer.Ordinal);
        return (whole, [.. rows.Where(r => Part(r) && !taken.Contains(r.Engine.Gid)).SelectMany(r => r.Node.Members).DistinctBy(i => i.Gid)]);
    }

    /// For what only a whole download has: a file stands for its torrent.
    DownloadItem[] SelectedWhole() => [.. SelectedDownloadRows().SelectMany(r => r.Downloads).DistinctBy(i => i.Gid)];

    /// pathweft.fileChange for all of them at once; what it refused, each with its file.
    async Task ChangeSelectedFilesAsync(DownloadItem[] files, string action, List<string> errors, bool delete = false, string priority = null)
    {
        if (files.Length == 0) return;
        try
        {
            string[] selected = [.. SelectedDownloadRows().Select(r => r.Gid)];
            var (_, refused, moved) = await DownloadsClientInstance.ChangeFilesAsync([.. files.Select(f => f.Gid)], action, delete, priority);
            if (moved.Count > 0) FollowMoved(moved, selected);
            errors.AddRange(refused.Select(e => files.Length > 1 && files.FirstOrDefault(f => f.Gid == e.Key)?.Name is { } name ? name + ": " + e.Value : e.Value));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add(ex.Message); }
    }

    /// A torrent that had ended goes on under another id. Its lines take that, so what is selected, open and shown in Details stays.
    void FollowMoved(Dictionary<string, string> moved, string[] selected)
    {
        string Now(string key)
        {
            int end = key?.IndexOfAny(['#', '/']) ?? -1;
            return key != null && moved.TryGetValue(end < 0 ? key : key[..end], out string to) ? to + (end < 0 ? "" : key[end..]) : key;
        }
        var there = downloadsRows.Select(r => r.Gid).ToHashSet(StringComparer.Ordinal);
        foreach (var row in downloadsRows)
            if (Now(row.Gid) is var now && there.Add(now)) row.Gid = now;
        foreach (string key in downloadsOpen.Where(k => Now(k) != k).ToArray()) { downloadsOpen.Remove(key); downloadsOpen.Add(Now(key)); }
        (detailsSelectedGid, detailsFilesGid, detailsOptionsGid) = (Now(detailsSelectedGid), Now(detailsFilesGid), Now(detailsOptionsGid));
        // The list was read again before the answer came: the new lines are there already.
        if (downloadsList.SelectedItems.Count > 0) return;
        var wanted = selected.Select(Now).ToHashSet(StringComparer.Ordinal);
        foreach (var row in downloadsRows.Where(r => wanted.Contains(r.Gid))) downloadsList.SelectedItems.Add(row);
    }

    async Task ClearSelectedFilesAsync()
    {
        var errors = new List<string>();
        await ChangeSelectedFilesAsync([.. SelectedTargets().Files.Where(f => f.Status == "complete")], "clear", errors);
        if (errors.Count > 0) ShowDownloadsMessage(string.Join("\n", errors));
        await RefreshDownloadsAsync();
    }

    async Task SetSelectedPriorityAsync(string priority)
    {
        var errors = new List<string>();
        await ChangeSelectedFilesAsync(SelectedTargets().Files, "priority", errors, priority: priority);
        if (errors.Count > 0) ShowDownloadsMessage(string.Join("\n", errors));
        await RefreshDownloadsAsync();
    }

    /// The priority all of these files have; null when they differ.
    static string PriorityOf(IEnumerable<DownloadRow> rows)
    {
        string[] all = [.. rows.Where(r => r.IsPart).SelectMany(r => r.Node.Members.Select(m => DownloadFileId.TryParse(m.Gid, out _, out int n) ? r.Engine.TorrentFiles.FirstOrDefault(f => f.Index == n)?.Priority : null)).Distinct()];
        return all is [var one] ? one : null;
    }

    /// Off the list, with their data when deleteFiles. A file that another download has too stays on the disk, as when a whole download is removed.
    async Task RemoveFilesAsync(DownloadItem[] files, bool deleteFiles, List<string> errors)
    {
        var shared = new HashSet<string>(StringComparer.Ordinal);
        if (deleteFiles && files.Length > 0)
        {
            var owners = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var i in downloadsItems)
                foreach (string f in i.Files)
                    if (DownloadsClient.FullOrNull(f) is { } full) (owners.TryGetValue(full, out var by) ? by : owners[full] = []).Add(i.Gid);
            foreach (var f in files)
                if (DownloadFileId.TryParse(f.Gid, out string own, out _) && DownloadsClient.FullOrNull(f.FirstFile) is { } full && owners.TryGetValue(full, out var by) && by.Any(g => g != own))
                    shared.Add(f.Gid);
        }
        await ChangeSelectedFilesAsync([.. files.Where(f => !shared.Contains(f.Gid))], "remove", errors, deleteFiles);
        var kept = files.Where(f => shared.Contains(f.Gid)).ToArray();
        await ChangeSelectedFilesAsync(kept, "remove", errors);
        errors.AddRange(kept.Select(f => f.Name + ": the file was kept, another download has it too."));
    }

    /// The link of a torrent for just the files of this row; the Add box ticks those.
    static string LinkFor(DownloadRow row, string link) =>
        link?.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) == true && row.Node is { Whole: not null, Members: { } files }
            ? DownloadFileId.Name(link, files.Select(f => DownloadFileId.TryParse(f.Gid, out _, out int n) ? n : 0).Where(n => n > 0)) : link;

    /// TORR-02: after an add, a torrent that was there already is shown and selected, and the line says what was added to it.
    async Task ShowAddedDownloadsAsync(DownloadAddResult result, bool named = true)
    {
        ShowAddResultMessage(result, named);
        await RefreshDownloadsAsync();
        string[] joined = [.. (result.Torrents ?? []).Where(t => t.Joined).Select(t => t.Gid)];
        if (joined.Length == 0) return;
        DownloadRow[] Rows() => [.. downloadsRows.Where(r => joined.Contains(r.Gid))];
        if (downloadsSearch.Text.Length > 0 && Rows().Length < joined.Length) downloadsSearch.Text = "";
        var rows = Rows();
        if (rows.Length > 0) downloadsList.GoTo(rows[0], focus: false);
        foreach (var row in rows.Skip(1)) downloadsList.SelectedItems.Add(row);
        string said = DownloadJoin.Said(result.Torrents, gid => downloadsItems.FirstOrDefault(i => i.Gid == gid)?.Name is { Length: > 0 } name ? $"\"{name}\"" : "The torrent");
        ShowDownloadsMessage(AddResultText(result, named) is { } first ? first + " " + said : said);
    }

    /// Marks what a menu line does as the torrent's while a file is selected.
    static void NameWhole(Dictionary<MenuItem, string> lines, bool part)
    {
        foreach (var (line, header) in lines)
        {
            string[] halves = header.Split('\t');
            line.Header = part ? halves[0] + " of the whole torrent" + (halves.Length > 1 ? "\t" + halves[1] : "") : header;
        }
    }

#if DEBUG
    internal TextBox DownloadsSearchForVerification => downloadsSearch;
    internal bool TreeKeyForVerification(Key key) => TreeKey(key, downloadsList.SelectedItem as DownloadRow);
    internal void SortDownloadsForVerification(string column) => SortDownloads(column);
    internal string[] DownloadColumnsForVerification => [.. downloadsColumns.Keys.Select(c => (string)c.Header)];
    internal Task ShowAddedForVerificationAsync(DownloadAddResult result) => ShowAddedDownloadsAsync(result);
    internal Task ClearSelectedFilesForVerificationAsync() => ClearSelectedFilesAsync();
    internal double DownloadsScrollForVerification { get => DownloadsScroll()?.VerticalOffset ?? -1; set { DownloadsScroll()?.ScrollToVerticalOffset(value); downloadsList.UpdateLayout(); } }
#endif
}
