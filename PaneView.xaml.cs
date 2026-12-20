using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace FileExplorer;

public class Entry : INotifyPropertyChanged
{
    public string Name { get; init; }
    public string Path { get; init; }
    public bool IsDir { get; init; }
    // Copy path quotes every path, as Explorer's Copy as path does, so a pasted path with spaces stays one argument.
    internal static string QuotedPaths(IEnumerable<Entry> entries)=>string.Join(Environment.NewLine,entries.Select(entry=>"\""+entry.Path+"\""));
    string message="";
    public string Message { get=>message; set { message=value??"";Changed(nameof(Message));Changed(nameof(Tip)); } }
    DateTime modified;
    public DateTime Modified
    {
        get => modified;
        set { modified = value; Changed(nameof(Modified)); DateChanged(); }
    }
    DateTime newest;
    /// COLS-06 (owner 2026-12-03, "14:12 childs ... 15:48"): a folder's newest change inside it, at any depth, from the
    /// index service with its size; its date, age, date group, Date modified sort and Latest change show it when it is
    /// later than the folder's own date. Modified stays the folder's own date, which caches and Windows key on.
    public DateTime Newest { get => newest; set { if (newest == value) return; newest = value; Changed(nameof(Newest)); DateChanged(); } }
    public DateTime LastChange => IsDir && newest > modified ? newest : modified;
    void DateChanged() { Changed(nameof(LastChange)); Changed(nameof(DateText)); Changed(nameof(FullDate)); Changed(nameof(Age)); Changed(nameof(AgeBrush)); Changed(nameof(AgeTextBrush)); Changed(nameof(Tip)); Changed(nameof(DateGroup)); }
    public bool IsUp => Name == "..";
    // OPUS-03: a member of an expanded folder in the Details listing, and how deep it sits.
    internal Entry NestParent { get; set; }
    internal int NestDepth { get; set; }
    bool nestOpen;
    public bool NestOpen { get => nestOpen; set { nestOpen = value; Changed(nameof(NestOpen)); Changed(nameof(NestGlyph)); } }
    public Thickness NestIndent => new(NestDepth * 16, 0, 0, 0);
    public string NestGlyph => nestOpen ? "\uE70D" : "\uE76C";
    public Visibility NestVisible => IsDir && !IsUp && (Attributes & FileAttributes.ReparsePoint) == 0 ? Visibility.Visible : Visibility.Hidden;

    /// Group by date (Details): Explorer's groups, newest first. ".." heads the list in a group of its own.
    public string DateGroup => IsUp ? "" : DateGroups[DateGroupOf(LastChange, DateTime.Now)];
    internal static readonly string[] DateGroups =
        { "Today", "Yesterday", "Earlier this week", "Last week", "Earlier this month", "Last month", "Earlier this year", "A long time ago" };
    internal static int DateGroupOf(DateTime t, DateTime now)
    {
        var day = now.Date;
        if (t >= day) return 0; // a date in the future counts as today
        if (t >= day.AddDays(-1)) return 1;
        int back = ((int)day.DayOfWeek - (int)System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        var week = day.AddDays(-back);
        if (t >= week) return 2;
        if (t >= week.AddDays(-7)) return 3;
        var month = new DateTime(day.Year, day.Month, 1);
        if (t >= month) return 4;
        if (t >= month.AddMonths(-1)) return 5;
        return t >= new DateTime(day.Year, 1, 1) ? 6 : 7;
    }
    // A folder, or a shortcut to one: where a middle-click opens and a drop on the row lands. The shortcut is
    // read once, the first time it is asked (a drag asks on every move).
    string shortcutFolder;
    public string FolderTarget => IsDir ? Path : !Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || RemoteAddress.IsRemote(Path) ? null
        : (shortcutFolder ??= MainWindow.ShortcutFolder(Path) ?? "") is { Length: > 0 } t ? t : null;
    public string Location { get; init; } = ""; // search results: the folder it was found in, relative to where the search started
    // CONTENT-05: a content search hit's match locations as stored (raw JSON), and how they read.
    internal IReadOnlyList<string> Matches { get; init; }
    internal IReadOnlyList<string> MatchTerms { get; init; }
    // Text locations are chunk starts, so they read "near line 3, 40"; Open at line finds the exact line.
    string MatchText => Matches is not { Count: > 0 } m ? ""
        : m.Select(Search.ContentExtractors.Line).ToList() is var lines && lines.All(l => l != null) ? "near line " + string.Join(", ", lines.Distinct())
        : string.Join(", ", m.Select(Search.ContentExtractors.Describe).Distinct());
    public string Where => (Location == "" ? "" : "   in " + Location) + (MatchText.Length > 0 ? "   · " + MatchText : "");

    long size = -1; // -1 = folder size still computing, -2 = not measured (network shares)
    long lastMeasuredSize=-1;
    public long Size { get => size; set { size = value;if(value>=0)lastMeasuredSize=value; Changed(nameof(Size));Changed(nameof(DisplaySize)); Changed(nameof(SizeText)); Changed(nameof(Tip)); } }
    // Invalidating a measurement must not erase its last presentation. Size
    // remains -1 until a valid replacement arrives; this never revalidates cache.
    public long DisplaySize=>size==-1?lastMeasuredSize:size;
    /// A directory junction or folder symbolic link: its Size and Content are the folder it points to (owner
    /// 2026-12-14: "resolve the content folder and size for the directory junctions ... the size shouldn't compute
    /// upwards"), so it counts nothing towards the folder holding it.
    internal bool IsLinkFolder => IsDir && !IsUp && (Attributes & FileAttributes.ReparsePoint) != 0;
    /// What the row adds to a folder total or a selection of several rows: nothing for a link folder.
    internal long CountedSize => IsLinkFolder ? 0 : Math.Max(0, DisplaySize);
    string linkTarget;bool linkResolved;
    /// The folder whose size and contents the row shows: a link folder's existing target, else the row's own path.
    /// Read once per row (one reparse-point read), from any thread.
    internal string SourcePath
    {
        get
        {
            if(!IsLinkFolder)return Path;
            if(!linkResolved){linkTarget=LinkTarget(Path);linkResolved=true;}
            return linkTarget??Path;
        }
    }
    /// The tooltip line of a link folder whose target was found.
    internal string LinkNote => IsLinkFolder && SourcePath is var target && !string.Equals(target, Path, StringComparison.OrdinalIgnoreCase)
        ? "Link to " + target + ": its size and contents are that folder's, not counted in this folder's total" : null;
    /// The existing folder a link folder points to (following links in turn), or null.
    internal static string LinkTarget(string path)
    {
        try { return Directory.ResolveLinkTarget(path, true) is { Exists: true } t ? t.FullName : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }
    string sizeSource="";
    public string SizeSource{get=>sizeSource;set{sizeSource=value;Changed(nameof(SizeSource));Changed(nameof(Tip));}}
    internal void PreserveSizeDisplay(Entry previous)
    {
        if(IsDir&&size==-1&&lastMeasuredSize<0&&previous.IsDir&&previous.DisplaySize>=0)
            lastMeasuredSize=previous.DisplaySize;
        if(IsDir&&newest==default&&previous.IsDir)newest=previous.newest; // until the new sizes bring it again
    }
    ImageSource thumb;
    public ImageSource Thumb { get => thumb; set { thumb = value; grayThumb = null; Changed(nameof(Thumb)); Changed(nameof(DisplayThumb)); Changed(nameof(NoThumb)); } }
    ImageSource grayThumb, graySmallIcon;
    public ImageSource DisplayThumb => IsReadOnly ? grayThumb ??= ReadOnlyIcons.Gray(thumb) : thumb;
    public ImageSource DisplaySmallIcon => IsReadOnly ? graySmallIcon ??= ReadOnlyIcons.Gray(smallIcon) : smallIcon;
    string readOnlyReason = "";
    public string ReadOnlyReason
    {
        get => readOnlyReason;
        set
        {
            if (readOnlyReason == value) return;
            readOnlyReason = value; grayThumb = graySmallIcon = null;
            foreach (string property in new[] { nameof(ReadOnlyReason), nameof(IsReadOnly), nameof(DisplayThumb), nameof(DisplaySmallIcon), nameof(IconBrush), nameof(Tip), nameof(AccessibleName) }) Changed(property);
        }
    }
    internal bool RestrictionChecked;
    internal FileAttributes Attributes;
    public bool IsReadOnly => readOnlyReason.Length > 0;
    public string AccessibleName => IsReadOnly ? Name + ". " + ReadOnlyReason : Name;
    public bool NoThumb => thumb == null;
    public int ThumbSize; // what it was fetched at, so zooming in knows when a bigger one is needed
    ImageSource smallIcon;
    public ImageSource SmallIcon { get => smallIcon; set { smallIcon = value; graySmallIcon = null; Changed(nameof(SmallIcon)); Changed(nameof(DisplaySmallIcon)); Changed(nameof(NoSmallIcon)); } }
    public bool NoSmallIcon => smallIcon == null;
    ImageSource overlay;
    public ImageSource Overlay { get => overlay; set { if (overlay != value) { overlay = value; Changed(nameof(Overlay)); } } } // sync badge
    bool renaming;
    public bool Renaming { get => renaming; set { renaming = value; Changed(nameof(Renaming)); Changed(nameof(NotRenaming)); } }
    public bool NotRenaming => !renaming;
    bool dimmed;
    public bool Dimmed { get => dimmed; set { dimmed = value; Changed(nameof(Dimmed)); } } // the other rows, while one is being renamed
    bool isCut;
    public bool IsCut { get => isCut; set { if (isCut != value) { isCut = value; Changed(nameof(IsCut)); } } }
    bool dropHover;
    public bool DropHover { get => dropHover; set { if (dropHover != value) { dropHover = value; Changed(nameof(DropHover)); } } } // a drag is over it and would land inside
    uint? crc; // CRC32: stored by an archive, or hashed lazily for a folder's files (null: none/not yet)
    public uint? Crc { get => crc; set { crc = value; Changed(nameof(Crc)); Changed(nameof(CrcText)); } }
    public string CrcText => crc is { } c ? c.ToString("X8") : "";
    // COLS-02 / HASH-01: the extended columns. Dates from the listing; the rest filled in the background
    // (owner, Windows properties, hashes), read by the cells through this indexer ("?key": the Hash offer).
    public DateTime Created { get; set; }
    public DateTime Accessed { get; set; }
    Dictionary<string, string> cells;
    Dictionary<string, IComparable> sorts;
    HashSet<string> offers;
    public object this[string key] => key.StartsWith('?') ? (Offered(key[1..]) ? Visibility.Visible : Visibility.Collapsed) : ColumnCatalog.Text(this, key);
    internal string Cell(string key) => cells?.GetValueOrDefault(key);
    internal bool HasCell(string key) => cells?.ContainsKey(key) == true;
    internal IComparable SortValue(string key) => sorts?.GetValueOrDefault(key);
    internal bool Offered(string key) => offers?.Contains(key) == true;
    internal void SetCell(string key, string text, IComparable sort = null)
    {
        (cells ??= new())[key] = text;
        if (sort != null) (sorts ??= new())[key] = sort;
        Changed("Item[]");
    }
    /// A hash not computed by itself (too big, online-only, on the network): the cell says why and offers Hash.
    internal void Offer(string key, string why)
    {
        bool changed = (offers ??= new()).Add(key);
        if (why != null && Cell("~" + key) != why) { (cells ??= new())["~" + key] = why; changed = true; }
        if (changed) Changed("Item[]");
    }
    internal void Withdraw(string key) { if (offers?.Remove(key) == true) Changed("Item[]"); }
    internal void ClearCells() { if (cells == null && offers == null) return; cells = null; sorts = null; offers = null; Changed("Item[]"); }
    internal void RefreshCells() => Changed("Item[]");
    string version = "";
    public string Version { get => version; set { version = value; Changed(nameof(Version)); } }
    public string Ext => IsDir ? "" : System.IO.Path.GetExtension(Name).TrimStart('.').ToLowerInvariant();
    public string SizeText => IsUp || DisplaySize == -2 ? "" : DisplaySize < 0 ? "…" : (IsLinkFolder ? "→ " : "") + MainWindow.Fmt(DisplaySize);
    public bool IsDrive {get;init;}
    public long DriveTotal {get;init;}
    public long DriveFree {get;init;}
    public string DriveFormat {get;init;}="";
    public string DriveRawFormat {get;init;}="";
    public string DriveConnection {get;init;}="";
    public string DriveLocation {get;init;}="";
    public bool DriveCloudQuota {get;init;}
    public long DriveMountTotal {get;init;}
    public long DriveMountFree {get;init;}
    public bool HasDriveCapacity=>IsDrive&&DriveTotal>0;
    public double DriveUsedPercent=>DrivePresentation.UsedPercent(DriveTotal,DriveFree);
    public int DriveWarning=>DrivePresentation.Warning(DriveTotal,DriveFree);
    public Brush DriveColor=>DrivePresentation.Fill(DriveTotal,DriveFree);
    public string CapacityText=>DrivePresentation.Capacity(DriveTotal,DriveFree,DriveCloudQuota);
    public string TotalText=>HasDriveCapacity?DrivePresentation.Size(DriveTotal,DriveCloudQuota):DriveCloudQuota?"Unavailable":"";
    public string FreeText=>DrivePresentation.FreeText(DriveTotal,DriveFree,DriveCloudQuota);
    bool NoDate => IsUp || Modified == default; // network shares have no date

    public event PropertyChangedEventHandler PropertyChanged;
    protected void Changed(string p) => PropertyChanged?.Invoke(this, new(p));

    // CONTENT-06: the file's state in the content index, when its folder is indexed.
    Search.ContentFile content;
    internal Search.ContentFile Content
    {
        get => content;
        set { if (content == value) return; content = value; Changed(nameof(HasContentBadge)); Changed(nameof(ContentBrush)); Changed(nameof(Tip)); }
    }
    public bool HasContentBadge => content != null && !IsDir;
    public Brush ContentBrush => content?.State switch
    {
        Search.ContentState.Current => Application.Current?.TryFindResource("Accent") as Brush ?? MainWindow.Hex("#4CA6FF"),
        Search.ContentState.Pending or Search.ContentState.Stale => Application.Current?.TryFindResource("TransferWarn") as Brush ?? MainWindow.Hex("#E6BE2A"),
        Search.ContentState.Failed => Application.Current?.TryFindResource("TransferError") as Brush ?? MainWindow.Hex("#EF7777"),
        _ => MainWindow.Hex("#9CA3AF"),
    };

    static readonly Dictionary<string, (string, string)> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = ("", "#EB78B4"), [".jpeg"] = ("", "#EB78B4"), [".png"] = ("", "#EB78B4"),
        [".gif"] = ("", "#EB78B4"), [".webp"] = ("", "#EB78B4"), [".svg"] = ("", "#EB78B4"),
        [".mp4"] = ("", "#EF9348"), [".mkv"] = ("", "#EF9348"), [".avi"] = ("", "#EF9348"), [".mov"] = ("", "#EF9348"),
        [".mp3"] = ("", "#A78DF2"), [".flac"] = ("", "#A78DF2"), [".wav"] = ("", "#A78DF2"),
        [".zip"] = ("", "#E6BE2A"), [".rar"] = ("", "#E6BE2A"), [".7z"] = ("", "#E6BE2A"), [".iso"] = ("", "#E6BE2A"),
        [".exe"] = ("", "#3EC996"), [".msi"] = ("", "#3EC996"), [".bat"] = ("", "#3EC996"), [".ps1"] = ("", "#3EC996"),
        [".cs"] = ("", "#44B8EC"), [".js"] = ("", "#44B8EC"), [".ts"] = ("", "#44B8EC"), [".py"] = ("", "#44B8EC"),
        [".json"] = ("", "#44B8EC"), [".xml"] = ("", "#44B8EC"), [".html"] = ("", "#44B8EC"), [".xaml"] = ("", "#44B8EC"),
        [".pdf"] = ("", "#EF7777"),
    };
    (string icon, string color) Kind => IsUp ? ("", "#9CA3AF") : IsDir ? ("", "#EBCB7A")
        : Kinds.TryGetValue(System.IO.Path.GetExtension(Name), out var k) ? k : ("", "#9CA3AF");
    public string Icon => Kind.icon;
    public string KindColor => Kind.color;
    public Brush IconBrush => MainWindow.Hex(IsReadOnly ? "#C0C4CA" : Kind.color);

    // Recency at a glance, OneCommander-style: hot red for minutes, fading through
    // orange/yellow/teal to neutral grey as the item gets older (log time scale).
    static readonly (double hours, Color c)[] Stops =
    {
        (0, Color.FromRgb(0xF3, 0x57, 0x66)), (1, Color.FromRgb(0xF2, 0x8D, 0x4A)),
        (24, Color.FromRgb(0xF3, 0xCB, 0x4B)), (24 * 7, Color.FromRgb(0x47, 0xD2, 0xC0)),
        (24 * 30, Color.FromRgb(0x61, 0x8D, 0xB2)), (24 * 365, Color.FromRgb(0x4A, 0x4A, 0x4A)),
    };
    Color AgeColor
    {
        get
        {
            double h = Math.Max(0, (DateTime.Now - LastChange).TotalHours), x = Math.Log(h + 1);
            for (int i = 1; i < Stops.Length; i++)
            {
                double a = Math.Log(Stops[i - 1].hours + 1), b = Math.Log(Stops[i].hours + 1);
                if (x > b) continue;
                double t = (x - a) / (b - a);
                Color p = Stops[i - 1].c, q = Stops[i].c;
                return Color.FromRgb((byte)(p.R + (q.R - p.R) * t), (byte)(p.G + (q.G - p.G) * t), (byte)(p.B + (q.B - p.B) * t));
            }
            return Stops[^1].c;
        }
    }
    public Brush AgeBrush { get { if (NoDate) return Brushes.Transparent; if(Appearance.Native)return (Brush)Application.Current.Resources["AgeBackground"]; return AgeBrushes.GetOrAdd(AgeColor, c => { var b = new SolidColorBrush(c); b.Freeze(); return b; }); } }
    static readonly ConcurrentDictionary<Color, Brush> AgeBrushes = new();
    public Brush AgeTextBrush
    {
        get { if(Appearance.Native)return (Brush)Application.Current.Resources["AgeForeground"]; var c = AgeColor; return 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 140 ? MainWindow.Hex("#E6111111") : MainWindow.Hex("#E6FFFFFF"); }
    }
    internal void RefreshAppearance()
    {
        PropertyChanged?.Invoke(this,new(nameof(AgeBrush)));
        PropertyChanged?.Invoke(this,new(nameof(AgeTextBrush)));
    }
    public string Age
    {
        get
        {
            if (NoDate) return "";
            var d = DateTime.Now - LastChange;
            return d.TotalHours < 1 ? $"{Math.Max(0, (int)d.TotalMinutes)}'"
                : d.TotalDays < 1 ? $"{(int)d.TotalHours}h {d.Minutes}'"
                : d.TotalDays < 60 ? $"{(int)d.TotalDays}d"
                : d.TotalDays < 730 ? $"{(int)(d.TotalDays / 30)}mo"
                : $"{(int)(d.TotalDays / 365)}y";
        }
    }
    public string DateText => NoDate ? "" : LastChange.ToString("yyyy-MM-dd  HH:mm");
    public string FullDate => NoDate ? null : LastChange.ToString("dddd, yyyy-MM-dd HH:mm:ss");

    // The hover tooltip, as Explorer's: the whole name (a long one is cut off in the row), then type, size, date.
    public string Tip => IsUp ? null : string.Join("\n", new[]
    {
        Name, Message.Length>0?Message:null, IsReadOnly ? ReadOnlyReason : null, Location != "" ? "In: " + Location : null, MatchText.Length > 0 ? "Content matches: " + MatchText : null, "Type: " + Thumbnails.TypeName(Name, IsDir),
        IsDrive?CapacityText:null,DriveConnection.Length>0?DriveConnection:null,DriveRawFormat.Length>0?"Reported filesystem: "+DriveRawFormat:null,DriveLocation.Length>0?DriveLocation:null,
        IsDrive?DrivePresentation.SpaceSource(DriveConnection,DriveCloudQuota,DriveMountTotal,DriveMountFree):null,
        DisplaySize >= 0 ? "Size: " + MainWindow.Fmt(DisplaySize) : null, SizeSource.Length>0?SizeSource:null, linkResolved?LinkNote:null, NoDate ? null : "Date modified: " + LastChange.ToString("yyyy-MM-dd HH:mm:ss") + (LastChange != Modified ? ", inside (the folder's own date: " + Modified.ToString("yyyy-MM-dd HH:mm:ss") + ")" : ""),
        content != null && !IsDir ? Search.ContentIndexing.Describe(content) : null,
    }.Where(line => line != null));
}

// Names in Explorer's order. Sorting by character code put "_drafts" and "~temp" after every letter
// ('_' comes after 'Z'); the shell's own comparison puts them first, and "file2" before "file10".
public sealed class ExplorerOrder : IComparer<string>
{
    public static readonly ExplorerOrder Instance = new();
    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int StrCmpLogicalW(string a, string b);
    public int Compare(string a, string b) => StrCmpLogicalW(a ?? "", b ?? "");
}

// Folders first, ".." always on top, then by the chosen column. With Settings → Files → "Sort shortcuts to folders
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
        return desc ? -r : r;
    }
}

// While any UI Automation client runs — a password manager, a screen reader, Logitech Options, ShareX,
// ChatGPT's "work with apps" — WPF re-examines the automation tree after every layout, and each row
// exposed ~10 elements (icon, badge, name, the hidden rename box, the date badge…). Measured on a
// machine with such clients: 370 ms of every folder change went there. A row is now one item,
// named after its file, which is also what a screen reader should announce.
public class FileList : ListView
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new ListPeer(this);

    // How far the rows of the inactive pane recede. Per row, not the list's own Opacity: a selected row stays
    // solid (App.xaml), so its name stays white and its fill opaque in the pane that isn't active too.
    public static readonly DependencyProperty RowFadeProperty = DependencyProperty.Register(nameof(RowFade), typeof(double), typeof(FileList), new PropertyMetadata(1.0));
    public double RowFade { get => (double)GetValue(RowFadeProperty); set => SetValue(RowFadeProperty, value); }

    // Esc arrives as the character 27 too, and type-to-find compares names the culture's way, which
    // ignores control characters: every name "started with" it, so Esc jumped to the first row.
    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        if (e.Text.Length == 0 || char.IsControl(e.Text[0])) return;
        if (!IsTextSearchEnabled) { base.OnTextInput(e); return; }
        if (Find(e.Text, e.Timestamp) != null) e.Handled = true;
    }

    // CORE-45 (owner on 1.1.152: "tr" should "jump to "tr" starting files"): letters typed within FindPause of
    // each other extend one name prefix. WPF's own type-to-find reset its prefix on a timer that, after the
    // first jump's selection work had held the UI thread, ran before the next key was read; the pause is now
    // measured between the keys' own timestamps, so a busy UI no longer splits a word into letters.
    internal const int FindPause = 1000;
    string findPrefix = ""; int findAt;
    internal string FindPrefix => findPrefix;

    internal object Find(string text, int timestamp)
    {
        bool goOn = findPrefix.Length > 0 && unchecked(timestamp - findAt) is >= 0 and <= FindPause;
        findPrefix = goOn ? findPrefix + text : text;
        findAt = timestamp;
        var rows = Items.Cast<object>().ToList();
        if (rows.Count == 0) return null;
        // The same letter again ("ttt") steps through the names starting with it, as in File Explorer.
        bool repeat = findPrefix.Length > 1 && findPrefix.All(c => char.ToUpperInvariant(c) == char.ToUpperInvariant(findPrefix[0]));
        string key = repeat ? findPrefix[..1] : findPrefix;
        var current = (Keyboard.FocusedElement as ListViewItem)?.DataContext is { } focused && rows.Contains(focused) ? focused : SelectedItem;
        int at = current == null ? -1 : rows.IndexOf(current);
        // One letter moves past the current row; a longer prefix may stay on it.
        int start = at < 0 ? 0 : key.Length == 1 ? at + 1 : at;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[(start + i) % rows.Count];
            string name = row is Entry entry ? entry.Name : row?.ToString();
            if (name == null || !name.StartsWith(key, StringComparison.CurrentCultureIgnoreCase)) continue;
            SelectedItem = row;
            ScrollIntoView(row);
            Dispatcher.BeginInvoke(() => { if (ItemContainerGenerator.ContainerFromItem(row) is UIElement r) r.Focus(); }, DispatcherPriority.Loaded);
            return row;
        }
        return null;
    }

    class ListPeer(FileList owner) : System.Windows.Automation.Peers.ListViewAutomationPeer(owner)
    {
        protected override System.Windows.Automation.Peers.ItemAutomationPeer CreateItemAutomationPeer(object item) => new RowPeer(item, this);
    }

    class RowPeer(object item, System.Windows.Automation.Peers.SelectorAutomationPeer list) : System.Windows.Automation.Peers.ListBoxItemAutomationPeer(item, list)
    {
        protected override List<System.Windows.Automation.Peers.AutomationPeer> GetChildrenCore() => null;
        protected override string GetNameCore() => Item is Entry e ? e.AccessibleName : base.GetNameCore();
        protected override string GetHelpTextCore() => Item is Entry e ? e.Message : base.GetHelpTextCore();
    }
}

public partial class PaneView : UserControl
{
    public static bool ShowHidden;
    static readonly HashSet<string> CutPaths = new(StringComparer.OrdinalIgnoreCase);

    // Marks exactly these paths as cut in every pane; an empty list clears the mark.
    public static void SetCut(IEnumerable<string> paths, params PaneView[] panes)
    {
        CutPaths.Clear();
        CutPaths.UnionWith(paths);
        foreach (var p in panes)
            foreach (var e in p.items) e.IsCut = CutPaths.Contains(e.Path);
    }

    public string Dir => tabs[tab];
    public event Action Activated, StatsChanged;
    internal event Action NavigationChanged;
    string itemsFolder;
    public event Action<string> Error;
    public event Action<Entry> OpenArchived; // Enter on a file inside an archive: MainWindow opens it from a temp copy
    public event Func<string, bool, bool> ArchivePasswordNeeded; // archive, the last password was wrong: true once its password was given
    /// Archive items given to another app (drag out): extracted through a Transfers job, as the clipboard's are.
    internal static Func<IReadOnlyList<string>, string, ArchiveContent.Lease> ExportArchive;
    internal event Action<Entry> InspectRequested;
    public event Action<List<string>, string, bool> FilesDropped; // sources, destination, move
    public event Action RightDragSelected; // a right-button rectangle was let go: the menu for what it selected
    public static event Action<string> Visited;   // every folder a pane shows, for the history menu
    internal event Action<string> FolderVisited;
    string lastVisitedFolder;
    public static event Action<string> TabClosed; // for Reopen closed tab (Ctrl+Shift+T)

    readonly List<string> tabs = new() { "" };
    readonly List<bool> pins = new() { false }; // beside tabs, index for index: a pinned tab cannot be closed
    int tab;
    internal int TabCount => tabs.Count;
    internal int TabIndex => tab;
    readonly Stack<string> back = new(), fwd = new();
    IList<Entry> items = new List<Entry>(); // an ObservableCollection while search results stream in
    ListCollectionView view;
    string sortKey = "Name"; bool sortDesc;
    CancellationTokenSource sizing;
    Task sizingWork=Task.CompletedTask;
    FileSystemWatcher watcher, folderWatcher; // folderWatcher: the shown folder's own entry in its parent (CORE-44)
    DispatcherOperation folderRefresh;

    public PaneView()
    {
        InitializeComponent();
        InitializePanePreview(); // PREVIEW-41, CORE-36
        details = List.View;
        SetSort(sortKey, sortDesc);
        Loaded += (_, _) => { ApplyStartView(); FolderProfiles.Changed += ProfilesChanged; FileNotes.Changed += NotesChanged; FileExplorer.Search.ContentIndexing.Changed += ContentIndexChanged; };
        Unloaded += (_, _) => { FolderProfiles.Changed -= ProfilesChanged; FileNotes.Changed -= NotesChanged; FileExplorer.Search.ContentIndexing.Changed -= ContentIndexChanged; };
        List.GotKeyboardFocus += (_, _) => Activated?.Invoke();
        PreviewMouseDown += (_, _) => Activated?.Invoke(); // anywhere in the pane: tabs, path, list
        renameTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime()) };
        renameTimer.Tick += (_, _) => ClickRename();
        List.PreviewKeyDown += (_, _) => { renameTimer.Stop(); renameCandidate = null; }; // typing in between cancels, as in Explorer
        // FindRow, not "OriginalSource is FrameworkElement": a double-click on the name lands on a Run.
        // In the rename box a double-click selects a word, it doesn't open the file.
        List.MouseDoubleClick += (_, e) => { if (!InTextBox(e.OriginalSource) && FindRow(e.OriginalSource as DependencyObject) != null) OpenSelected(); };
        List.SelectionChanged += (_, _) => { if (bulkSelect) return; UpdateFooter(); StatsChanged?.Invoke(); }; // immediate: deferring it measured slower (S25)
        // Ctrl+wheel steps through the view modes, smallest to largest, the way Explorer resizes icons.
        PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true; // otherwise the list scrolls as well
            Zoom(e.Delta > 0 ? 1 : -1);
        };
        // Settings → Smooth scrolling: the wheel glides as far as it would have jumped. Details and the icon views;
        // List scrolls sideways and keeps the plain wheel.
        List.PreviewMouseWheel += (_, e) =>
        {
            if (!Settings.SmoothScroll || e.Handled || Keyboard.Modifiers != ModifierKeys.None || FindScroller(List) is not { ScrollableHeight: > 0 } sv) return;
            e.Handled = true;
            int lines = SystemParameters.WheelScrollLines; // -1: a screen a notch
            Glide(sv, -e.Delta / 120.0 * (lines > 0 ? lines * (Mode == ViewMode.Details ? 16 : 32) : sv.ViewportHeight));
        };
        // During a rectangle the row with the keyboard scrolls away and is recycled; WPF then asked to bring it back into
        // view and the list jumped back to where the drag began, over and over (trace: offset 281 → 69), so the count went
        // 50 → 100 → 50 (Rico, 1.0.61). Nothing is brought into view while a rectangle is drawn.
        // (Caught under the list's ScrollViewer, which acts on it first: ArmMarquee hooks its content presenter.)
        // A row's tooltip only over the row's columns: the empty strip past them in Details is the folder's (Rico, 1.0.61)
        List.AddHandler(ToolTipOpeningEvent, new ToolTipEventHandler((_, e) => { if (FindRow(e.OriginalSource as DependencyObject) != null && RowAt(e.OriginalSource as DependencyObject) == null) e.Handled = true; }));
        // During a rectangle the list holds the mouse, so the wheel lands on the list itself and never reaches its scroller.
        List.MouseWheel += (_, e) =>
        {
            if (e.Handled || !Marqueeing || FindScroller(List) is not { } sv) return;
            int lines = SystemParameters.WheelScrollLines;
            sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta / 120.0 * (lines > 0 ? lines * 16 : sv.ViewportHeight));
            e.Handled = true;
        };
        // Middle click, as in a browser: a folder (or a shortcut to one) opens in a tab behind this one, a tab closes, and
        // on the list's empty space (Settings: Middle-click autoscroll) moving the mouse scrolls the list.
        List.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle) return;
            var at = e.OriginalSource as DependencyObject;
            // Empty space as a left press sees it: in Details a row's other columns and the strip past them count too.
            // FindRow alone took any press on a folder's row for the folder, so autoscroll there opened it (Rico, 1.0.53).
            var row = Settings.Autoscroll ? RowAt(at) : FindRow(at);
            if (row != null && Settings.Autoscroll && Mode == ViewMode.Details && e.GetPosition(List).X + ScrollX > NameColumn.ActualWidth) row = null;
            if (row?.FolderTarget is { } folder) OpenInBackgroundTab(folder);
            else if (!Settings.Autoscroll || row != null || OnChrome(at) || !StartAutoscroll(e.GetPosition(List))) return;
            e.Handled = true;
        };
        // on the pane, so it comes before the list's own handling of the press (selecting, a drag, a rectangle)
        PreviewMouseDown += (_, e) => { if (autoscrolling) { StopAutoscroll(); swallowUp = e.ChangedButton; e.Handled = true; } };
        PreviewMouseUp += (_, e) =>
        {
            if (swallowUp == e.ChangedButton) { swallowUp = null; e.Handled = true; } // the click that ended it does nothing else
            else if (autoscrolling && autoscrollHeld && e.ChangedButton == MouseButton.Middle)
            {
                autoscrollHeld = false;
                if (autoscrollMoved) StopAutoscroll(); // held and moved, as in a browser: letting go ends it
                e.Handled = true;
            }
        };
        List.PreviewKeyDown += (_, e) => { if (autoscrolling) { StopAutoscroll(); if (e.Key == Key.Escape) e.Handled = true; } };
        List.PreviewKeyDown += (_, e) => { if (e.Key is Key.Left or Key.Right && Keyboard.Modifiers == ModifierKeys.None && NestKey(e.Key)) e.Handled = true; };
        LostMouseCapture += (_, _) => StopAutoscroll();
        TabStrip.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || TabIndexAt(e.GetPosition(TabStrip)) is not (>= 0 and var i)) return;
            CloseTab(i);
            e.Handled = true;
        };
        List.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(Header_Click));
        List.AllowDrop = true;
        List.PreviewMouseLeftButtonDown += Drag_Down;
        List.PreviewMouseLeftButtonUp += Drag_Up;
        List.PreviewMouseMove += Drag_Move;
        List.PreviewMouseRightButtonDown += RightDrag_Down;
        List.PreviewMouseRightButtonUp += RightDrag_Up;
        List.DragOver += Drop_Over;
        List.Drop += Drop_Drop;
        List.DragLeave += (_, e) =>
        {
            // DragLeave bubbles up from every row, and rows scrolling away under a resting pointer raise it too: acting
            // on those turned the lit folder off and stopped the edge scroll until the next DragOver, a flicker and a
            // stutter all the way down (1.0.50, seen with a real drag). Only leaving the list itself ends them.
            var at = e.GetPosition(List);
            if (at.X >= 0 && at.Y >= 0 && at.X < List.ActualWidth && at.Y < List.ActualHeight) return;
            ShowDropRow(null);
            ScrollAtEdge(null);
            WheelWhileDragging(null);
        };
        SizeCache.Invalidated += SizeInvalidated;

        // Drags start from the strip, not from a tab button: the strip is rebuilt whenever the tabs
        // change, and a button that disappears mid-press takes the mouse capture with it.
        TabStrip.PreviewMouseLeftButtonDown += (_, e) => { tabDragFrom = e.GetPosition(TabStrip); tabDragIndex = TabIndexAt(tabDragFrom); };
        TabStrip.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || tabDragIndex < 0 || dragTab != null) return;
            var moved = e.GetPosition(TabStrip) - tabDragFrom;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            if (tabDragIndex >= tabs.Count) return;
            dragTab = (this, tabs[tabDragIndex]);
            tabDragIndex = -1;
            var data = new DataObject("PathweftTab", "");
            data.SetData("PathweftFolder", dragTab.Value.Path); // dropped on Quick access, the tab's folder is pinned there
            try { DragDrop.DoDragDrop(TabStrip, data, DragDropEffects.Move | DragDropEffects.Link); }
            finally { dragTab = null; }
        };
        TabStrip.PreviewMouseLeftButtonUp += (_, _) => tabDragIndex = -1;

        // Name fills whatever the other columns leave (shrinks with the pane, absorbs width when you resize
        // another column) until you drag Name's own edge: from then on its width is yours, remembered, and a
        // list wider than the pane scrolls sideways. Double-clicking Name's edge hands it back to the pane.
        List.SizeChanged += (_, _) => { if (Mode == ViewMode.Details) FitName(); };
        var widthProp = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn));
        foreach (var c in ((GridView)List.View).Columns)
        {
            // widths survive restarts (saved with the other settings on exit)
            if (Settings.ColumnWidths.TryGetValue(colKey[c], out var w)) c.Width = w;
            if (c == NameColumn)
                widthProp.AddValueChanged(c, (_, _) => { if (double.IsNaN(c.Width) && !fittingColumns) { Settings.ColumnWidths.Remove("Name"); FitName(); } });
            else
                widthProp.AddValueChanged(c, (_, _) => { SaveWidth(c); if (!ResizingColumn && !fittingColumns) FitName(); });
        }
        // The line where Name ends follows its width, the sideways scroll and the list's height.
        InitializeColumns();
        ((System.ComponentModel.INotifyPropertyChanged)NameColumn).PropertyChanged += (_, e) => { if (e.PropertyName == "ActualWidth") PlaceNameEdge(); };
        List.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, change) =>
        {
            PlaceNameEdge();
            QueueVisibleSearchAssets();
            if (change.VerticalChange != 0 || change.ExtentHeightChange != 0 || change.ViewportHeightChange != 0) QueueHashes(); // HASH-02: the rows now in view go first
            if (Marqueeing) MarqueeMove(Mouse.GetPosition(List)); // a wheel or the edge moved the rows under a rectangle
        }));
        MarqueeLayer.SizeChanged += (_, _) => PlaceNameEdge();
        // While a column's edge is dragged Name stays put and gives the room back on release. Shrunk on
        // every step, it held the dragged edge still under the pointer, and the header (which measures each
        // step from where the drag began) added the whole distance again each time: 40 px of mouse made a
        // column 420 px wider. Name's own edge used to end here too, and FitName took the new width back.
        List.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
            new System.Windows.Controls.Primitives.DragCompletedEventHandler((s, e) =>
            {
                if (Mode != ViewMode.Details) return;
                if (e.OriginalSource is System.Windows.Controls.Primitives.Thumb { TemplatedParent: GridViewColumnHeader { Column: var col } } && col == NameColumn)
                {   // a double-click on the edge also ends a "drag" of 0 px; that one gives Name back to the pane
                    if (e.HorizontalChange != 0) Settings.ColumnWidths["Name"] = NameColumn.Width;
                }
                else FitName();
            }), handledEventsToo: true); // the header marks it handled
    }

    public IEnumerable<Entry> Items => items.Where(e => !e.IsUp);
    // This PC's rows are drive roots: nothing that copies, moves, deletes, renames or drags them may get them, so in
    // This PC the selection is empty to every command (the menu there is Windows' own, MainWindow.ShowMenu).
    public List<Entry> Selected => !InSearch && Dir == ThisPC ? new() : WithoutNested(List.SelectedItems.Cast<Entry>().Where(e => !e.IsUp).ToList());
    public long FolderTotal => SpaceAnalyzing?SpaceSummary.Bytes:Items.Sum(e => e.CountedSize);
    public bool SizesPending => SpaceAnalyzing?space.Nodes[space.Root].State is SpaceState.Pending or SpaceState.Scanning||(space.RefreshRequested&&space.Nodes[space.Root].State==SpaceState.Changed):Items.Any(e => e.Size == -1);

    // Active pane: lighter surface and accent edge. Inactive: darker and slightly faded, so it recedes.
    // The three changes are animated together, or switching panes reads as a flash.
    readonly SolidColorBrush cardFill = new(), cardEdge = new();
    readonly SolidColorBrush glowColor = new();

    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern uint GetDoubleClickTime();

    public void SetActive(bool on)
    {
        if (on && !isActivePane) paneActivatedAt = Environment.TickCount64;
        if (isActivePane != on) QueueHashes(); // the active pane's rows are read before the other pane's
        isActivePane = on;
        if (Card.Background != cardFill) { Card.Background = cardFill; Card.BorderBrush = cardEdge; Glow.BorderBrush = glowColor; }
        var accent = ((SolidColorBrush)Application.Current.Resources["AccentEdge"]).Color;
        Animate(cardFill, Appearance.Native ? Appearance.Light ? Color.FromRgb(249,249,249) : Color.FromRgb(32,32,32) : ((SolidColorBrush)MainWindow.Hex(on ? "#12FFFFFF" : "#0A000000")).Color);
        Animate(cardEdge, on ? accent : Appearance.Resolve("#0FFFFFFF"));
        glowColor.Color = Color.FromRgb(accent.R, accent.G, accent.B); // a discreet glow around the active pane only
        var glowTo = on && !Appearance.Native ? 0.7 : 0;
        if (Motion.On) Glow.BeginAnimation(OpacityProperty, new DoubleAnimation(glowTo, Quick) { EasingFunction = Ease });
        else { Glow.BeginAnimation(OpacityProperty, null); Glow.Opacity = glowTo; }
        var fade = on || Appearance.Native ? 1 : 0.88;
        if (Motion.On) List.BeginAnimation(FileList.RowFadeProperty, new DoubleAnimation(fade, Quick) { EasingFunction = Ease });
        else { List.BeginAnimation(FileList.RowFadeProperty, null); List.RowFade = fade; }
    }

    static void Animate(SolidColorBrush brush, Color to)
    {
        if (Motion.On) brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, Quick) { EasingFunction = Ease });
        else { brush.BeginAnimation(SolidColorBrush.ColorProperty, null); brush.Color = to; }
    }

    // Set at the main window's first frame. Before it, a finished listing waits at Background priority, so the window
    // appears first and the rows after: first frame 5.2 → 3.3 s on a throttled CPU (1.0.44).
    public static bool WindowShown;
    public bool Listed; // its first folder is on screen (the startup clock waits for it)
    int navVersion; // a newer Navigate wins; a slow share must not overwrite the folder you moved on to
    CancellationTokenSource accessReading;
    internal async Task RefreshAccessMode()
    {
        accessReading?.Cancel();prefetching?.Cancel();lock(listCache)listCache.Clear();
        if(space is {} current)
        {
            current.Cancellation.Cancel();await current.Work;current.Cancellation.Dispose();current.Cancellation=new();
            current.Administrator=AdministratorSession.BrowsingFor(current.Root);current.QuietRefresh=false;
            current.ExpandedAfterAccess=current.Nodes.Values.Where(row=>row.Expanded).Select(row=>row.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            current.SelectionAfterAccess=Selected.Select(row=>row.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            lock(current.Mailbox){current.Pending.Clear();current.Seen.Clear();}
            current.Nodes.Clear();
            current.Nodes[current.Root]=new SpaceEntry{Path=current.Root,Name=Path.GetFileName(current.Root),IsDir=true,Size=-1,State=SpaceState.Pending};
            current.Visible.Clear(); // selection notifications must observe the replacement root
            // A privilege change invalidates every old result, including the
            // ordinary listing restored when leaving analysis.
            current.SavedItems=new List<Entry>();current.SavedView=new System.Windows.Data.ListCollectionView((System.Collections.IList)current.SavedItems);
            current.Changed=true;ClearFolderFailure();UpdateSpaceFooter();StatsChanged?.Invoke();
            // CORE-31: the index service measures every folder for both views (it only filters what each may see), so a
            // view switch takes its totals like F5 instead of walking the whole tree on disk.
            current.Work=RunSpaceAsync(current,preferIndex:true);return;
        }
        if(!InSearch&&!IsVirtual(Dir))Navigate(Dir,null,false,true);
    }

    public void Navigate(string dir, string select = null, bool record = true)
        => Navigate(dir,select,record,refresh:false);

    // Only a confirmed missing local descendant can be repaired. Exists hides
    // access errors as false; a failed drive/provider must keep its destination.
    internal static string RecoverMissingFolder(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||path==ThisPC)return path;
        try
        {
            if(IsRemote(path)||ArchiveOf(path)!=null)return path;
            var original=new DirectoryInfo(path);
            _=File.GetAttributes(original.Root.FullName);
            for(var current=original;current!=null;current=current.Parent)
            {
                try
                {
                    return (File.GetAttributes(current.FullName)&FileAttributes.Directory)!=0
                        ? current.FullName : path;
                }
                catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    // The next iteration tests the parent, not a guessed root.
                }
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { }
        return path;
    }

    void Navigate(string dir,string select,bool record,bool refresh)
    {
        if(SpaceAnalyzing){AfterSpace(()=>Navigate(dir,select,record));return;}
        if (dir.Equals(ThisPC, StringComparison.OrdinalIgnoreCase)) { NavigateThisPC(select ?? Dir, record); return; }
        if (RemoteAddress.IsRemote(dir)) { NavigateRemote(dir, select, record); return; } // BROWSE-09
        if (ArchiveOf(dir) is { } inArchive) { NavigateArchive(dir.TrimEnd('\\'), inArchive, select ?? ChildToward(dir, Dir), record); return; }
        select ??= ChildToward(dir, Dir);
        if (IsServer(dir)) { NavigateServer(dir.TrimEnd('\\'), select, record); return; }
        DirectoryInfo di;
        try
        {
            di = new DirectoryInfo(RecoverMissingFolder(dir));
            // Availability/access failures are reported by the background read.
            // Commit tab/header identity first, even for an unavailable drive.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            Error?.Invoke(ex.Message);
            return;
        }

        bool foregroundLoading=loadingListing>=0;
        int v = GoTo(di.FullName, record,preserveAddress:refresh&&di.FullName.Equals(Dir,StringComparison.OrdinalIgnoreCase)&&!InSearch);
        ListingLoading(v,!refresh||foregroundLoading);
        accessReading?.Cancel();accessReading?.Dispose();var access=accessReading=new();var accessToken=access.Token;bool administrator=AdministratorSession.BrowsingFor(di.FullName);
        // Observe before reading or sizing: an installation can finish during either operation.
        if(watcher?.Path!=di.FullName)Watch();

        // Show the folder as we last saw it, immediately; the read below replaces it a moment later.
        // Without this, every tab switch waits on the disk — measured at 1.2 s for a cold folder.
        bool hidden = ShowsHidden;
        var cached = Cached(di.FullName);
        // A refresh of the folder on screen: its rows are the cached ones, and showing them again would
        // rebuild the list, drop the selection and jump the scroll — every 400 ms in a busy folder.
        bool onScreen = cached != null && cached.Items == items;
        if (cached != null && !onScreen) { ShowItems(cached.Items, select, animate: false, concealed: cached.Concealed); StartPasses(); }

        // Reading the folder can block — on a network share for
        // the best part of a second — so they happen off the UI thread and the list is handed over
        // when it's ready. The window never freezes on a folder change.
        Task.Run(async () =>
        {
#if DEBUG
            BeforeListingForVerification?.Invoke(di.FullName);
#endif
            // Always read: a folder's timestamp moves when a child is added, removed or renamed, but not
            // when a file inside is rewritten — a growing download or log kept its old size forever.
            Interlocked.Increment(ref listingReads);
            long stamp;List<Entry> list;Exception error;int concealed;
            try{stamp = Stamp(di.FullName);(list,error,concealed)=await ReadFolderAsync(di,hidden,administrator,accessToken);}
            finally{Interlocked.Decrement(ref listingReads);}

            Dispatcher.BeginInvoke(() =>
            {
                if (v != navVersion||access.IsCancellationRequested) return; // the user has already moved on
                ListingLoaded(v);
                if (error != null)
                {
                    Listed=false;
                    ShowItems(new List<Entry>(), null); // denied is not an empty folder or a cached privileged listing
                    ShowFolderFailure(error);
                    Error?.Invoke(error.Message);
                    StatsChanged?.Invoke();
                    return;
                }
                ClearFolderFailure();
                // Same files as the rows on screen: only sizes and dates are brought up to date, so the
                // scroll position, the selection and the icons stay. Otherwise the list is replaced.
                bool shown = cached != null && cached.Items == items||refresh&&itemsFolder==di.FullName;
                if (shown && Patch(list))
                {
                    concealedCount = concealed;
                    Remember(di.FullName, items as List<Entry>??items.ToList(), stamp, hidden, concealed);
                    if (select != null && items.FirstOrDefault(e => e.Name.Equals(select, StringComparison.OrdinalIgnoreCase)) is { } row)
                    {
                        List.SelectedItem = row;
                        List.ScrollIntoView(row);
                        // a file shown from outside, in the folder already on screen: the keyboard goes to it too
                        if (List.IsKeyboardFocusWithin && renamingEntry == null) Dispatcher.BeginInvoke(FocusSelectedRow, DispatcherPriority.Loaded);
                    }
                }
                else
                {
                    Remember(di.FullName, list, stamp, hidden, concealed);
                    ShowItems(list, select, animate: cached == null, keep: shown, concealed: concealed);
                    StartPasses();
                }
                if (pendingSelect != null) ApplyPendingSelect();
                if (watcher?.Path != di.FullName) Watch();
                Listed = true;
                UpdateFooter();
                StatsChanged?.Invoke();
                RefreshContentStates();
                StartPrefetch();
                // at startup: after the window's first frame
            }, WindowShown ? DispatcherPriority.Normal : DispatcherPriority.Background);
        });
    }

    void StartPasses()
    {
        StartSizing();
        StartVersions();
        StartThumbs();
        StartIcons();
        QueueHashes();
    }

    // ---- the folder cache: what makes tab switching and re-opening a folder instant ----
    sealed class Listing { public List<Entry> Items; public long Stamp; public long UsedAt; public bool Hidden; public bool Administrator; public int Concealed; }

    // Per pane, so a rename in one pane can't dim rows in the other. 200 folders is a few MB.
    readonly Dictionary<string, Listing> listCache = new(StringComparer.OrdinalIgnoreCase);
    const int MaxFolders = 200, MaxEntries = 60_000;

    static long Stamp(string path)
    {
        try { return Directory.GetLastWriteTimeUtc(path).Ticks; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return 0; }
    }

    Listing Cached(string path)
    {
        lock (listCache)
        {
            if (!listCache.TryGetValue(path, out var hit) || hit.Hidden != ShowsHidden||hit.Administrator!=AdministratorSession.Browsing) return null;
            hit.UsedAt = DateTime.UtcNow.Ticks;
            return hit;
        }
    }

    void Remember(string path, List<Entry> list, long stamp, bool hidden, int concealed)
    {
        lock (listCache)
        {
            if (hidden != ShowsHidden) return;
            listCache[path] = new Listing { Items = list, Stamp = stamp, UsedAt = DateTime.UtcNow.Ticks, Hidden = hidden,Administrator=AdministratorSession.Browsing, Concealed = concealed };
            while (listCache.Count > MaxFolders || listCache.Values.Sum(l => l.Items.Count) > MaxEntries)
            {
                var oldest = listCache.OrderBy(kv => kv.Value.UsedAt).First().Key;
                if (oldest.Equals(path, StringComparison.OrdinalIgnoreCase)) break; // never drop what we just read
                listCache.Remove(oldest);
            }
        }
    }

    // `concealed`: the entries the hidden-files setting left out, for the footer.
    static List<Entry> ReadFolder(DirectoryInfo di, bool hidden, out Exception error, out int concealed)
    {
        var list = new List<Entry>();
        error = null; concealed = 0;
        try
        {
            foreach (var fsi in di.EnumerateFileSystemInfos())
            {
                if (!FileVisibility.Visible(fsi.Name, fsi.Attributes, hidden)) { concealed++; continue; }
                bool isDir = fsi is DirectoryInfo;
                var e = new Entry { Name = fsi.Name, Path = fsi.FullName, IsDir = isDir, Modified = fsi.LastWriteTime, Created = fsi.CreationTime, Accessed = fsi.LastAccessTime, IsCut = CutPaths.Contains(fsi.FullName), Attributes = fsi.Attributes, ReadOnlyReason = ReadOnlyIcons.AttributeReason(isDir, fsi.Attributes), RestrictionChecked = isDir || !Archive.IsArchiveName(fsi.FullName) }; // archives still need the icon thread's archive check
                e.Size = isDir ? SizeCache.Peek(fsi.FullName, fsi.LastWriteTimeUtc) : ((FileInfo)fsi).Length; // never waits for the cache
                list.Add(e);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            error = ex;
        }
        return list;
    }
    static async Task<(List<Entry> Items,Exception Error,int Concealed)> ReadFolderAsync(DirectoryInfo folder,bool hidden,bool administrator,CancellationToken cancel)
    {
        if(!administrator){var ordinary=ReadFolder(folder,hidden,out var failure,out int skipped);return(ordinary,failure,skipped);}
        try
        {
            var rows=await MaintenanceClient.ReadFolder(folder.FullName,cancel).ConfigureAwait(false);
            int concealed=rows.Count(row=>!FileVisibility.Visible(row.Name,row.Attributes,hidden));
            return(rows.Where(row=>FileVisibility.Visible(row.Name,row.Attributes,hidden)).Select(row=>new Entry
            {
                Name=row.Name,Path=row.Path,IsDir=(row.Attributes&FileAttributes.Directory)!=0,Attributes=row.Attributes,
                Modified=row.Modified,Size=(row.Attributes&FileAttributes.Directory)!=0?SizeCache.Peek(row.Path,row.Modified.ToUniversalTime()):row.Bytes,
                IsCut=CutPaths.Contains(row.Path),ReadOnlyReason=ReadOnlyIcons.AttributeReason((row.Attributes&FileAttributes.Directory)!=0,row.Attributes)
            }).ToList(),null,concealed);
        }
        catch(OperationCanceledException error)when(cancel.IsCancellationRequested){return(new(),error,0);}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException){return(new(),error,0);}
    }

    /// Reads folders into the cache in the background, so opening one of them costs nothing: the other
    /// tabs first (those are one click away), then the subfolders of the one being shown.
    CancellationTokenSource prefetching;

    void StartPrefetch(IEnumerable<string> extra = null)
    {
        prefetching?.Cancel();
        var cts = prefetching = new CancellationTokenSource();
        var todo = (extra ?? Enumerable.Empty<string>())
            .Concat(tabs.Where(t => t != "" && t != ThisPC && !t.Equals(Dir, StringComparison.OrdinalIgnoreCase)))
            .Concat(items.Where(e => e.IsDir && !e.IsUp).Select(e => e.Path).Take(40))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        bool hidden = ShowsHidden;
        bool administrator=AdministratorSession.Browsing;
        Task.Run(() =>
        {
            foreach (var path in todo)
            {
                if (cts.IsCancellationRequested) return;
                long stamp = Stamp(path);
                if (stamp == 0 || Cached(path) is { } hit && hit.Stamp == stamp) continue; // already fresh
                // Do not issue privileged reads speculatively. The explicit
                // foreground navigation owns each administrator enumeration.
                if(administrator&&!FileExplorer.Search.NetworkDrives.IsNetwork(path))continue;
                var list = ReadFolder(new DirectoryInfo(path), hidden, out var error, out int concealed);
                if (error == null && !cts.IsCancellationRequested) Dispatcher.BeginInvoke(() => {if(!cts.IsCancellationRequested&&AdministratorSession.Browsing==administrator)Remember(path, list, stamp, hidden, concealed);});
            }
        }, cts.Token);
    }

    /// The sidebar's folders are one click away too; MainWindow hands them over once at startup.
    public void PrefetchPaths(IEnumerable<string> paths) => StartPrefetch(paths);

    /// Makes `path` the current tab's folder (history, crumbs, tabs) and leaves any search.
    /// Returns the navigation number that later results must still match.
    string filteredFolder;
    int GoTo(string path, bool record,bool preserveAddress=false)
    {
#if DEBUG
        VerificationQueryEvents?.Add("NAVIGATE " + path + "\n" + Environment.StackTrace);
#endif
        LeaveSearch();
        if(liveFiltering&&!Dir.Equals(path,StringComparison.OrdinalIgnoreCase))StopLiveFilter();
        LeaveRemote(path);
        loadingListing=-1;
        if (!Dir.Equals(path, StringComparison.OrdinalIgnoreCase) || searchQuery != null) StopFolderWatch();
        if (record && tabs[tab] != "" && !tabs[tab].Equals(path, StringComparison.OrdinalIgnoreCase)) { back.Push(tabs[tab]); fwd.Clear(); }
        tabs[tab] = path;
        // BROWSE-15 (owner 2026-12-01: "the forward button shouldn't be enabled when there is nothing to forward to"):
        // Back and Forward are enabled only while there is a folder to go back or forward to, as in Explorer
        BackButton.IsEnabled = back.Count > 0; ForwardButton.IsEnabled = fwd.Count > 0;
        ArchiveRoot = null; // NavigateArchive sets it again right after
        StopHashes(); // the folder's hashes and cells belong to the folder being left
        ReadOnlyWatermark.Visibility = Visibility.Collapsed;
        ClearFolderFailure();
        Visited?.Invoke(path);
        if(terminal!=null)Dispatcher.BeginInvoke(SyncTerminal); // BROWSE-08: after an archive root is known
        if(!string.Equals(lastVisitedFolder,path,StringComparison.OrdinalIgnoreCase))
        {lastVisitedFolder=path;FolderVisited?.Invoke(path);}
        // each folder keeps the order it was last sorted in; the rest take the nearest sorted folder's above them,
        // else by name (BROWSE-16). Set before its rows are shown.
        ApplyProfile(path); // BROWSE-05: before the folder is read (hidden files) and sorted
        var (key, desc) = FolderSort(path);
        if (key != sortKey || desc != sortDesc) ShowSort(key, desc);
        // A reread owns the listing, not the user's address editor. Only actual
        // navigation may replace that text or end its focus/edit lifetime.
        if(!preserveAddress)
        {
            ++resolvingAddress;addressIsResolving=false;
            ++suggestVersion; // explicit navigation supersedes pending address work
            if (searchQuery != null) { searchQuery = null; FilterBox.Text = ""; } // the query would hide most of the new folder
            else if (!path.Equals(filteredFolder, StringComparison.OrdinalIgnoreCase)) FilterBox.Text = "";
            filteredFolder = path;
            BuildCrumbs();
            EndEditPath();
        }
        BuildTabs();
        NavigationChanged?.Invoke();
        return ++navVersion;
    }

    /// `keep`: the same folder, read again — the selection (by name) and the scroll position survive,
    /// unless `select` names a row to show instead (a rename, a new folder).
    /// `concealed`: how many entries of this listing the hidden-files setting left out (the footer says so).
    int concealedCount;
    void ShowItems(IList<Entry> list, string select, bool animate = true, bool keep = false, int concealed = 0)
    {
        concealedCount = concealed;
        bool focused = List.IsKeyboardFocusWithin;
        var scroller = keep ? FindScroller(List) : null;
        double offset = scroller?.VerticalOffset ?? 0, across = scroller?.HorizontalOffset ?? 0;
        var wasSelected = keep ? List.SelectedItems.Cast<Entry>().Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        // where the first selected row sat: if the selection is gone (deleted), the row that moved up into its place
        int firstSelected = keep && view != null && List.SelectedItems.Count > 0 ? List.SelectedItems.Cast<object>().Min(view.IndexOf) : -1;
        var left = items;
        if(itemsFolder==Dir&&!ReferenceEquals(left,list))
        {
            var measured=left.Where(entry=>entry.IsDir&&entry.DisplaySize>=0).ToDictionary(entry=>entry.Path,StringComparer.OrdinalIgnoreCase);
            foreach(var entry in list)if(measured.TryGetValue(entry.Path,out var previous))entry.PreserveSizeDisplay(previous);
        }
        bool wasBulk=bulkSelect;bulkSelect=true;
        try
        {
        items = list;
        itemsFolder=Dir;
        TrackColumns();
        view = new ListCollectionView((IList)items);
        if (!list.Any(e => e.NestDepth > 0)) RestoreNesting();
        using (view.DeferRefresh()) // sort, groups and filter cost one refresh, not one each
        {
            view.CustomSort = indexedSearch ? null : SortFor(sortKey, sortDesc);
            ApplyGrouping();
            ApplyFilter();
        }
        List.ItemsSource = view;
        // The rows just left stay in the folder cache; their thumbnails don't. Kept there, every photo
        // folder ever opened stayed in memory; coming back takes them from the thumbnail cache instead.
        if (left != list) foreach (var e in left) if (e.Thumb != null) { e.Thumb = null; e.ThumbSize = 0; }
        if (keep && select == null)
        {
            SetSelection(e => wasSelected.Contains(e.Path));
            // Deleted (Delete, Shift+Delete → Enter, or from outside): the keyboard carries on from the next row, as in
            // Explorer, not from the first row of the folder
            if (List.SelectedItems.Count == 0 && firstSelected >= 0 && view.Count > 0)
                List.SelectedItem = view.GetItemAt(Math.Min(firstSelected, view.Count - 1));
            // no scroller in a pane never shown (the right one, with one pane): a file changing in its folder crashed the app
            scroller?.ScrollToVerticalOffset(offset);
            scroller?.ScrollToHorizontalOffset(across);
        }
        else
        {
            List.SelectedItem = items.FirstOrDefault(e => e.Name.Equals(select, StringComparison.OrdinalIgnoreCase)) ?? view.Cast<Entry>().FirstOrDefault();
            if (select != null && List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem);
        }
        // the rows the keyboard was on are gone; without this the next arrow key started over at the first row
        if (focused) Dispatcher.BeginInvoke(FocusSelectedRow, DispatcherPriority.Loaded);
        if (animate) FadeInList();
        }
        finally{bulkSelect=wasBulk;}
        if(wasBulk)return;
        UpdateFooter();
        StatsChanged?.Invoke();
    }

    // Start the drag immediately with an immutable selection. Internal drops
    // submit virtual paths to Ferry; external OLE consumers request export data.
    ArchiveContent.Lease dragExport;
    internal DataObject CreateDragData()
    {
        if(ArchiveRoot is null)return new DataObject(DataFormats.FileDrop,Selected.Select(e=>e.Path).ToArray());
        var selected=Selected.Select(e=>(e.Path,e.Name)).ToArray();
        return new DataObject(new ArchiveDragData(selected.Select(e=>e.Path).ToArray(),()=>
        {
            try
            {
                var copy=dragExport=ExportArchive?.Invoke(selected.Select(e=>e.Path).ToArray(),"drag export");
                return copy==null?Array.Empty<string>():selected.Select(e=>System.IO.Path.Combine(copy.Directory,"data",e.Name)).ToArray();
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException)
            {Error?.Invoke("Cannot prepare archive drag: "+error.Message);return Array.Empty<string>();}
        }));
    }
    internal void CompleteDrag(DragDropEffects outcome)
    {
        var copy = dragExport; dragExport = null;
        // None also covers a refused/failed drag. A completed external handoff
        // keeps its copy: OLE acceptance is not the external consumer's exit.
        if (outcome == DragDropEffects.None) copy?.Dispose();
    }

    // ---- after a paste or drop: the new arrivals selected once the folder has been read again ----
    // (also a tab coming back: its selection, the row the keyboard was on, and how far it was scrolled)
    HashSet<string> pendingSelect;
    string pendingCurrent;
    double? pendingOffset;
    bool pendingFocus;
    public void SelectAfterRefresh(IEnumerable<string> names, bool focus)
    {
        pendingSelect = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        pendingCurrent = null; pendingOffset = null;
        pendingFocus = focus;
    }

    internal void SelectFromShell(string name,uint flags)
    {
        // SVSI_DESELECTOTHERS is sent on the first item, then SVSI_SELECT for
        // the remaining items. Preserve that contract even while rows load.
        var names=(flags&4)!=0?new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            :pendingSelect!=null?new HashSet<string>(pendingSelect,StringComparer.OrdinalIgnoreCase)
            :Selected.Select(item=>item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(name!=null){if((flags&1)!=0)names.Add(name);else names.Remove(name);}
        SelectAfterRefresh(names,(flags&0x10)!=0);
        if(string.Equals(itemsFolder,Dir,StringComparison.OrdinalIgnoreCase)&&!InSearch&&view!=null)ApplyPendingSelect();
    }

    void ApplyPendingSelect()
    {
        var (names, current, offset) = (pendingSelect, pendingCurrent, pendingOffset);
        pendingSelect = null; pendingCurrent = null; pendingOffset = null;
        if (names.Count > 0 && !items.Any(e => names.Contains(e.Name))) return; // not here (yet): the selection stays as it was
        SetSelection(e => names.Contains(e.Name)); // including an explicit empty Shell selection
        var first = view.Cast<Entry>().FirstOrDefault(e => current != null ? e.Name.Equals(current, StringComparison.OrdinalIgnoreCase) : names.Contains(e.Name))
                    ?? view.Cast<Entry>().FirstOrDefault(e => names.Contains(e.Name));
        if (first == null && offset == null) return;
        if (offset == null) List.ScrollIntoView(first);
        bool focus = pendingFocus;
        Dispatcher.BeginInvoke(() =>
        {
            if (offset is { } y) FindScroller(List)?.ScrollToVerticalOffset(y);
            if (focus && first != null && List.ItemContainerGenerator.ContainerFromItem(first) is UIElement row) row.Focus();
        }, DispatcherPriority.Loaded);
    }

    // ---- each tab keeps its selection and scroll while another is shown (Rico, 1.0.61); kept for the session ----
    readonly Dictionary<string, (HashSet<string> Selected, string Current, double Offset)> tabMemory = new(StringComparer.OrdinalIgnoreCase);

    void RememberTab()
    {
        if (Dir == "" || view == null || searchQuery != null) return;
        tabMemory[Dir] = (List.SelectedItems.Cast<Entry>().Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase),
                          (Keyboard.FocusedElement as ListViewItem)?.DataContext is Entry { } f ? f.Name : (List.SelectedItem as Entry)?.Name,
                          FindScroller(List)?.VerticalOffset ?? 0);
    }

    void RecallTab(bool focus)
    {
        if (!tabMemory.TryGetValue(Dir, out var m) || m.Selected.Count == 0 && m.Offset == 0) return;
        (pendingSelect, pendingCurrent, pendingOffset, pendingFocus) = (m.Selected, m.Current, m.Offset, focus);
        if (Cached(Dir)?.Items == items) ApplyPendingSelect(); // the cached rows are on screen already; otherwise when the read lands
    }

    void FocusSelectedRow() { if (List.SelectedItem is { } sel && List.ItemContainerGenerator.ContainerFromItem(sel) is UIElement row) row.Focus(); }

    /// Brings the rows on screen up to date with a fresh read of the same folder, in place. False when
    /// files were added, removed or renamed — then the list has to be replaced.
    bool Patch(List<Entry> fresh)
    {
        if (fresh.Count != items.Count) return false;
        var rows = new Dictionary<string, Entry>(items.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var e in items) rows[e.Name] = e;
        foreach (var f in fresh)
            if (!rows.TryGetValue(f.Name, out var e) || e.IsDir != f.IsDir) return false;
        bool resize = false, rethumb = false, reversion = false;
        var reicon = new List<Entry>();
        foreach (var f in fresh)
        {
            var e = rows[f.Name];
            if (e.Attributes != f.Attributes)
            {
                e.Attributes = f.Attributes; e.RestrictionChecked = false;
                e.ReadOnlyReason = f.ReadOnlyReason; reicon.Add(e);
            }
            if (e.ReadOnlyReason != f.ReadOnlyReason && !Archive.IsArchiveName(e.Path)) e.ReadOnlyReason = f.ReadOnlyReason;
            if (e.Created != f.Created || e.Accessed != f.Accessed) { e.Created = f.Created; e.Accessed = f.Accessed; e.RefreshCells(); }
            if (e.Modified != f.Modified)
            {
                e.Modified = f.Modified;
                if (!e.IsDir) e.ClearCells(); // its hashes and properties describe the old content
                if (e.IsDir) { e.Size = f.Size; resize |= f.Size == -1; } // -1: its contents changed, measure again
                else if (e.Thumb != null) { e.Thumb = null; e.ThumbSize = 0; rethumb = true; } // an edited photo
                // an installer still being written when it was first listed had no version or icon yet
                if (!e.IsDir && Versioned.Contains(System.IO.Path.GetExtension(e.Name))) reversion = true;
                if (!e.IsDir && OwnIcon.Contains(System.IO.Path.GetExtension(e.Name))) reicon.Add(e);
                if (!e.IsDir && Archive.IsArchiveName(e.Path)) { e.RestrictionChecked = false; reicon.Add(e); }
            }
            if (!e.IsDir && e.Size != f.Size) e.Size = f.Size;
            // Deep writes do not update this directory's own timestamp. Cache invalidation is
            // independent of Modified; replace its size in the same UI transaction as the totals.
            if(e.IsDir&&e.Size!=f.Size){e.Size=f.Size;resize|=f.Size==-1;}
        }
        // Recorded changes need a pass even when no row's cached size changed: a row whose walk
        // the change interrupted still shows its last total and waits for this one (CORE-28).
        if (resize || changedSizes.Count > 0) StartSizing();
        if (rethumb) StartThumbs();
        if (reversion) StartVersions();
        if (reicon.Count > 0) StartIcons(reicon);
        return true;
    }

    static ScrollViewer FindScroller(DependencyObject d)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var child = VisualTreeHelper.GetChild(d, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScroller(child) is { } found) return found;
        }
        return null;
    }

    // ---- motion: short, and only where something actually changed ----
    static readonly Duration Quick = TimeSpan.FromMilliseconds(140);
    static readonly IEasingFunction Ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };

    /// A folder that was read from disk fades in. A folder served from the cache does not — it is
    /// already on screen and fading it would turn "instant" into "blinking".
    void FadeInList() => Motion.Enter(List, from: 0.45, ms: 140); // begun after the frame that builds the rows, which can be long

    // ---- \\server: its shares, as folders (DirectoryInfo can't open a bare server name) ----
    static bool IsServer(string p) => p.StartsWith(@"\\") && p.Trim('\\').Length > 0 && !p.Trim('\\').Contains('\\');

    /// A share or a mapped network drive: anything asked of it may wait for the network. Telling which
    /// it is doesn't (the drive type comes from the mapping, not from the server).
    public static bool IsRemote(string p)
    {
        if (p.StartsWith(@"\\")) return true;
        try { return new DriveInfo(System.IO.Path.GetPathRoot(p)).DriveType == DriveType.Network; }
        catch (ArgumentException) { return false; }
    }
    static string ServerOf(string unc) => @"\\" + unc.TrimStart('\\').Split('\\')[0];

    void NavigateServer(string server, string select, bool record)
    {
        int v = GoTo(server, record);
        ListingLoading(v,true);
        watcher?.Dispose(); watcher = null;
        sizing?.Cancel();
        Task.Run(() =>
        {
            var shares = NetShares(server);
            Dispatcher.BeginInvoke(() =>
            {
                if (v != navVersion) return;
                ListingLoaded(v);
                if (shares == null) { Error?.Invoke($"Can't list the shares on {server}"); return; }
                ShowItems(shares.Select(s => new Entry { Name = s, Path = $@"{server}\{s}", IsDir = true, Size = -2 }).ToList(), select);
                StartIcons();
            });
        });
    }

    /// This PC (Favorites, and Up from a drive): the drives, as rows. Its path is the shell's parsing name, which every
    /// file call refuses, so nothing can be pasted, dropped or created "in" it.
    public const string ThisPC = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
    public static string NameOf(string path) => path.Equals(ThisPC, StringComparison.OrdinalIgnoreCase) ? "This PC"
        : RemoteAddress.TryParse(path, out var remote) ? (remote.Path == "/" ? remote.Host : RemotePath.Name(remote.Path))
        : System.IO.Path.GetFileName(path.TrimEnd('\\'));

    // ---- inside a ZIP or TAR (1.0.60): its folders as rows; the path goes on past the archive, "C:\a\b.zip\docs" ----
    /// The archive this pane shows, and the folder inside it ('/'-separated, "" = its top); null on a real folder.
    public (string Archive, string Inner)? ArchiveRoot { get; private set; }
    /// The archive as this pane shows it ("C:\a\outer.zip\inner.7z" for a nested one, whose ArchiveRoot is its working copy).
    public string ArchivePath => ArchiveRoot is { } at ? (at.Inner.Length == 0 ? Dir.TrimEnd('\\') : Dir.TrimEnd('\\')[..^(at.Inner.Length + 1)]) : null;

    /// The archive a path runs through, if any. Only paths that name one are looked at on disk.
    public static (string Archive, string Inner)? ArchiveOf(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        path = path.TrimEnd('\\');
        for (var at = path; at != null && at.Length > 3; at = System.IO.Path.GetDirectoryName(at))
        {
            string inner = at.Length == path.Length ? "" : path[(at.Length + 1)..].Replace('\\', '/');
            if (Archive.NestedCopy(at) is { } copy) return (copy, inner); // an archive inside an archive, once opened
            if (Archive.IsArchiveName(at) && File.Exists(at)) return (at, inner);
        }
        return null;
    }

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

    /// This PC and the inside of an archive: shown like folders, but nothing can be copied, moved or created "in" them.
    public static bool IsVirtual(string dir) => dir == ThisPC || RemoteAddress.IsRemote(dir) || ArchiveOf(dir) != null;

    void NavigateArchive(string dir, (string Archive, string Inner) at, string select, bool record)
    {
        int v = GoTo(dir, record);
        ListingLoading(v,true);
        ArchiveRoot = at;
        watcher?.Dispose(); watcher = null;
        sizing?.Cancel();
        string shown = dir.TrimEnd('\\'), virtualArchive = at.Inner.Length == 0 ? shown : shown[..^(at.Inner.Length + 1)];
        var reading = at;
        Task.Run(() =>
        {
            try { reading = Archive.Resolve(at, virtualArchive); return (Archive.List(reading.Archive, reading.Inner), (Exception)null); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) { return (null, ex); }
        }).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (v != navVersion) return;
            ListingLoaded(v);
            var (items, error) = t.IsFaulted ? (null, t.Exception.GetBaseException()) : t.Result; // an unexpected archive failure must not escape on the dispatcher
            // ARCHIVE-15: as 7-Zip and Explorer, the archive whose password failed asks for it on opening (a nested
            // archive's encrypted entry asks for the archive holding it), again after a wrong one
            string locked = error is ArchivePasswordException failed ? failed.Archive
                : error != null && !Archive.HasPassword(reading.Archive) && (Archive.HidesNames(reading.Archive) || Archive.NeedsPassword(reading.Archive, new[] { "" })) ? reading.Archive : null;
            if (locked != null && ArchivePasswordNeeded?.Invoke(locked, error is ArchivePasswordException { Wrong: true }) == true)
            { Navigate(dir, select, record: false); return; }
            if (error != null)
            {
                // not an empty folder: the pane says what stopped the listing and offers to try again
                ShowItems(new List<Entry>(), null);
                ShowArchiveFailure(error, locked != null);
                Listed = true; Error?.Invoke("Archive unavailable · " + error.Message); StatsChanged?.Invoke(); return;
            }
            at = reading; ArchiveRoot = at; // the archive really read (a nested one's working copy)
            string changeReason = Archive.ChangeReason(at.Archive);
            var shownMembers = items.Where(i => FileVisibility.Visible(i.Name, i.Attributes, ShowsHidden)).ToList();
            ShowItems(shownMembers.Select(i => new Entry { Name = i.Name, Path = dir + "\\" + i.Name, IsDir = i.IsDir, Size = i.Size, Modified = i.Modified, Crc = i.Crc,
                ReadOnlyReason = changeReason.Length > 0 ? "Archive contents are read-only: " + changeReason : ReadOnlyIcons.AttributeReason(i.IsDir, i.Attributes), RestrictionChecked = true }).ToList(), select, concealed: items.Count - shownMembers.Count);
            if (pendingSelect != null) ApplyPendingSelect();
            ReadOnlyWatermark.Visibility = changeReason.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            StartIcons();
            Listed = true; StatsChanged?.Invoke();
        }));
    }

    void NavigateThisPC(string from, bool record)
    {
        int v = GoTo(ThisPC, record);
        ListingLoading(v,true);
        watcher?.Dispose(); watcher = null;
        sizing?.Cancel();
        driveListingWork=Task.Run(() => MainWindow.ReadDrives()).ContinueWith(t => Dispatcher.InvokeAsync(() =>
        {
            if (v != navVersion) return;
            ListingLoaded(v);
            var drives = DriveEntries(t.Result);
            ShowItems(drives, drives.FirstOrDefault(e => e.Path.Equals(from, StringComparison.OrdinalIgnoreCase))?.Name);
            StartIcons();
            Listed = true; StatsChanged?.Invoke();
        }).Task).Unwrap();
    }
    internal Task driveListingWork=Task.CompletedTask;
    internal static List<Entry> DriveEntries(IEnumerable<MainWindow.DriveRow> rows)=>rows.Where(d=>d.Available).Select(d=>new Entry{Name=$"{d.Name.TrimEnd('\\')}  {d.Label}",Path=d.Name,IsDir=true,Size=-2,IsDrive=true,DriveTotal=d.Total,DriveFree=d.Free,DriveFormat=d.Format,DriveRawFormat=d.RawFormat,DriveConnection=d.Connection,DriveLocation=d.RemotePath,DriveCloudQuota=d.CloudQuota,DriveMountTotal=d.MountTotal,DriveMountFree=d.MountFree}).ToList();
    internal void RefreshThisPC(IEnumerable<MainWindow.DriveRow> rows)
    {
        if(Dir!=ThisPC||InSearch||!Listed)return;
        var updated=DriveEntries(rows).OrderBy(e=>e.Path,ExplorerOrder.Instance).ToList();
        ShowItems(updated,List.SelectedItem is Entry selected?selected.Name:null,animate:false,keep:true);StartIcons();
    }

    [System.Runtime.InteropServices.DllImport("netapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int NetShareEnum(string server, int level, out IntPtr buf, int prefMax, out int read, out int total, IntPtr resume);
    [System.Runtime.InteropServices.DllImport("netapi32.dll")] static extern int NetApiBufferFree(IntPtr buf);

    /// Disk shares on a server (no admin shares like C$), or null if it can't be reached.
    static List<string> NetShares(string server)
    {
        if (NetShareEnum(server, 1, out var buf, -1, out int read, out _, IntPtr.Zero) != 0) return null;
        try
        {
            var list = new List<string>();
            int size = IntPtr.Size * 3; // SHARE_INFO_1: name, type, remark
            for (int i = 0; i < read; i++)
            {
                var row = buf + i * size;
                var name = System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(row));
                int type = System.Runtime.InteropServices.Marshal.ReadInt32(row + IntPtr.Size);
                if (type == 0 && name != null) list.Add(name); // STYPE_DISKTREE; special shares carry a high bit
            }
            return list;
        }
        finally { NetApiBufferFree(buf); }
    }

    // ---- search in subfolders: Enter in the filter box ----
    string searchQuery; // set while the list shows search results instead of the folder
    bool searching;
    public bool InSearch => searchQuery != null;
    const int MaxResults = 10_000;

    /// What the filter box asks for: words of the name (with * and ?), and terms for the rest —
    /// size:>10MB · size:<1KB · size:10MB-1GB · within:7d (d, w, m, y, or today) · after:2026-10-01 · before:2026-01-01 ·
    /// re:^IMG_\d+ (a regular expression on the name) · content:"some text" (inside files, on Enter only).
    /// Quotes keep spaces in a term. Sizes count in 1000s, like every size in Pathweft.
    internal sealed class SearchQuery
    {
        public string Name = "";
        public System.Text.RegularExpressions.Regex Pattern;
        public string Content;
        public long MinSize = -1, MaxSize = long.MaxValue;
        public DateTime After = DateTime.MinValue, Before = DateTime.MaxValue;
        public string Error; // a term that couldn't be read; the search doesn't run
        public bool FilesOnly => Content != null || MinSize >= 0 || MaxSize != long.MaxValue;

        public static SearchQuery Parse(string text, DateTime now)
        {
            var q = new SearchQuery();
            var words = new List<string>();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"(\w+:)?(""[^""]*""|\S+)"))
            {
                var key = m.Groups[1].Value.ToLowerInvariant().TrimEnd(':');
                var val = m.Groups[2].Value.Trim('"');
                switch (key)
                {
                    case "size" when ReadSizes(val, q): break;
                    case "within" when Ago(val, now) is { } since: q.After = since; break;
                    case "after" when DateTime.TryParse(val, out var a): q.After = a; break;
                    case "before" when DateTime.TryParse(val, out var b): q.Before = b; break;
                    case "content" when val != "": q.Content = val; break;
                    case "re":
                        try { q.Pattern = new(val, System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50)); }
                        catch (ArgumentException) { q.Error = $"\"{val}\" isn't a valid regular expression"; }
                        break;
                    case "size" or "within" or "after" or "before" or "content": q.Error = $"Can't read \"{m.Value}\""; break;
                    default: words.Add(m.Value.Trim('"')); break;
                }
            }
            q.Name = string.Join(" ", words);
            return q;
        }

        static bool ReadSizes(string v, SearchQuery q)
        {
            if (v.Split('-') is [var lo, var hi] && Bytes(lo) is { } l && Bytes(hi) is { } h) { q.MinSize = l; q.MaxSize = h; return true; }
            if (v.StartsWith(">=") && Bytes(v[2..]) is { } least) { q.MinSize = least; return true; }
            if (v.StartsWith("<=") && Bytes(v[2..]) is { } most) { q.MaxSize = most; return true; }
            if (v.StartsWith('>') && Bytes(v[1..]) is { } min) { q.MinSize = min + 1; return true; }
            if (v.StartsWith('<') && Bytes(v[1..]) is { } max) { q.MaxSize = max - 1; return true; }
            if (Bytes(v) is { } at) { q.MinSize = at; return true; } // size:1GB = at least 1 GB
            return false;
        }

        internal static long? Bytes(string v)
        {
            var m = System.Text.RegularExpressions.Regex.Match(v.Trim(), @"^(\d+(?:[.,]\d+)?)\s*(b|kb|k|mb|m|gb|g|tb|t)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            double n = double.Parse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
            double unit = m.Groups[2].Value.ToLowerInvariant() switch { "kb" or "k" => 1e3, "mb" or "m" => 1e6, "gb" or "g" => 1e9, "tb" or "t" => 1e12, _ => 1 };
            return (long)(n * unit);
        }

        static DateTime? Ago(string v, DateTime now)
        {
            if (v.Equals("today", StringComparison.OrdinalIgnoreCase)) return now.Date;
            var m = System.Text.RegularExpressions.Regex.Match(v, @"^(\d+)([dwmy])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            int n = int.Parse(m.Groups[1].Value);
            return m.Groups[2].Value.ToLowerInvariant() switch { "d" => now.AddDays(-n), "w" => now.AddDays(-7 * n), "m" => now.AddMonths(-n), _ => now.AddYears(-n) };
        }

        /// Everything but the contents: what the live filter can check without reading a file.
        public bool MatchesMeta(string name, bool isDir, long size, DateTime modified)
        {
            if (Name != "" && !(Name.IndexOfAny(new[] { '*', '?' }) >= 0 ? System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(Name, name)
                                                                          : name.Contains(Name, StringComparison.OrdinalIgnoreCase))) return false;
            if (Pattern != null)
                try { if (!Pattern.IsMatch(name)) return false; }
                catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return false; }
            if (isDir && FilesOnly) return false; // a folder's size isn't known while searching, and it has no text
            if (!isDir && (size < MinSize || size > MaxSize)) return false;
            return modified >= After && modified < Before;
        }

        /// Files up to 64 MB, read as text (UTF-8, or the encoding their BOM names). Files kept only in the cloud are
        /// skipped rather than downloaded. ponytail: whole-file read; a streaming search would lift the 64 MB ceiling.
        public bool MatchesContent(FileInfo f)
        {
            if (Content == null) return true;
            const FileAttributes InCloud = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;
            if (f.Length > 64_000_000 || (f.Attributes & InCloud) != 0) return false;
            try { return File.ReadAllText(f.FullName).Contains(Content, StringComparison.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    async Task SearchFileSystem(string query)
    {
        if (IsServer(Dir) || IsVirtual(Dir)) { Error?.Invoke("Filesystem search needs a real folder. Search from This PC, or leave this virtual location."); return; }
        var find = SearchQuery.Parse(query, DateTime.Now);
        if (find.Error != null) { Error?.Invoke(find.Error); return; }
        searchQuery = query;
        searching = true;
        SyncTerminal();
        int v = ++navVersion;
        SearchLoading(v);
        sizing?.Cancel();
        StopFolderWatch(); // results span the whole subtree; refresh is explicit
        var results = new System.Collections.ObjectModel.ObservableCollection<Entry>();
        ShowItems(results, null);
        string root = Dir;
        bool hidden = ShowsHidden;
        await Task.Run(() =>
        {
            var batch = new List<Entry>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int found = 0;
            void Flush()
            {
                var b = batch; batch = new();
                Dispatcher.BeginInvoke(() => { if (v != navVersion) return; foreach (var e in b) results.Add(e); UpdateFooter(); });
            }
            try
            {
                foreach (var fsi in FileVisibility.Subtree(root, hidden))
                {
                    if (v != navVersion) return;
                    bool isDir = fsi is DirectoryInfo;
                    if (!find.MatchesMeta(fsi.Name, isDir, isDir ? 0 : ((FileInfo)fsi).Length, fsi.LastWriteTime)
                        || !isDir && !find.MatchesContent((FileInfo)fsi)) continue;
                    var where = System.IO.Path.GetRelativePath(root, System.IO.Path.GetDirectoryName(fsi.FullName));
                    batch.Add(new Entry
                    {
                        Name = fsi.Name, Path = fsi.FullName, IsDir = isDir, Modified = fsi.LastWriteTime, Location = where == "." ? "" : where,
                        Created = fsi.CreationTime, Accessed = fsi.LastAccessTime, Attributes = fsi.Attributes,
                        IsCut = CutPaths.Contains(fsi.FullName), ReadOnlyReason = ReadOnlyIcons.AttributeReason(isDir, fsi.Attributes),
                        Size = isDir ? SizeCache.Get(fsi.FullName, fsi.LastWriteTimeUtc) : ((FileInfo)fsi).Length,
                    });
                    if (++found >= MaxResults) break;
                    if (clock.ElapsedMilliseconds > 150) { Flush(); clock.Restart(); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Dispatcher.BeginInvoke(() => { if (v == navVersion) { searchNotice += " Partial results: " + ex.Message; SearchCoverage.Text = searchNotice; } });
            }
            Flush();
        });
        if (v != navVersion) return;
        SearchLoaded(v);
        searching = false;
        UpdateFooter();
        StartSizing(); StartVersions(); StartIcons(); StartThumbs();
        StatsChanged?.Invoke();
    }

    /// Esc in the filter box: out of search results, or just clear the filter.
    public void ClearFilter()
    {
        if (searchQuery != null) Navigate(Dir, record: false);
        else FilterBox.Clear();
    }

    class Scale(double f) : IValueConverter
    {
        public object Convert(object v, Type t, object p, System.Globalization.CultureInfo c) => (double)v * f;
        public object ConvertBack(object v, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }

    /// `force` re-reads even if the folder's timestamp says nothing changed (F5, Ctrl+R). In Analyze space F5
    /// re-reads the index service's totals and `measure` (Ctrl+R) measures everything on disk (CORE-30).
    public void Refresh(bool force = false, bool measure = false)
    {
        if(SpaceAnalyzing){RefreshSpace(force,measure);return;}
        if (force) lock (listCache) listCache.Remove(Dir); // rebuilt from scratch: folder sizes are measured again
        if (RefreshListing()) return;
        if (searchQuery != null) Search(searchQuery);
        // Without force the rows on screen keep their own selection and scroll; rebuilt, the list is told
        // which row to put the cursor back on.
        else Navigate(Dir, force ? (List.SelectedItem as Entry)?.Name : null, record: false,refresh:true);
    }

    internal void RefreshVisibility()
    {
        prefetching?.Cancel();
        var selected = Selected.Select(e => e.Name).ToArray();
        if (RefreshListing()) return;
        if (searchQuery != null)
        {
            var paths = Selected.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Search(searchQuery);
            int generation = navVersion; var completed = SearchCompletion;
            SearchCompletion = RestoreSelection();
            async Task RestoreSelection()
            {
                await completed;
                if (generation != navVersion) return;
                foreach (var row in Items.Where(e => paths.Contains(e.Path))) List.SelectedItems.Add(row);
            }
        }
        else { Navigate(Dir, selected.FirstOrDefault(), record: false); SelectAfterRefresh(selected, focus: false); }
    }

    // Folder sizes: walk each subfolder in the background, fill cells as they finish.
    void StartSizing()
    {
        var previousCancellation=sizing;sizing?.Cancel();
        if (indexedSearch) return; // indexed metadata only; never crawl result folders
        var cts = sizing = new CancellationTokenSource();
        var changed=changedSizes.ToArray();changedSizes.Clear();settleTimer?.Stop();
        if(SpaceAnalyzing||suspendSizing||IsVirtual(Dir)||IsServer(Dir))return;
        // A hot fallback value can paint immediately, but must not prevent an
        // available indexed total from becoming the preferred source.
        var todo = items.Where(e => e.IsDir && !e.IsUp).ToList();
        if (todo.Count == 0) return;
        bool content=ShownColumns.Contains(ContentKey)&&ColumnKind is not (ColumnCatalog.Drives or ColumnCatalog.Archive);
        var previous=sizingWork;
        sizingWork=SizeRows();
        async Task SizeRows()
        {
            try
            {
                await previous;
                previousCancellation?.Dispose();
                cts.Token.ThrowIfCancellationRequested();
                var indexed=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
                var newest=new Dictionary<string,DateTime>(StringComparer.OrdinalIgnoreCase); // COLS-06
                // COLS-08: the Content column's counts come with the sizes, so a changed folder's counts follow its size
                var counts=new Dictionary<string,FileExplorer.Search.FolderCounts>(StringComparer.OrdinalIgnoreCase);
                // CORE-28: a changed row takes the index service's total too, once the service has read
                // the change journal past the row's newest change (it reads it every 250 ms); asked
                // sooner it could still report the old total. Measuring on disk instead never finished
                // on C:\, where something below Users or ProgramData changes every second.
                long newestChange=changed.Where(c=>todo.Any(e=>c.Key==""||SizeCache.Within(c.Key,e.Path)||SizeCache.Within(e.Path,c.Key))).Select(c=>c.Value).DefaultIfEmpty(long.MinValue).Max();
                if(newestChange!=long.MinValue&&newestChange+(long)IndexCatchUp.TotalMilliseconds-Environment.TickCount64 is var wait and >0)await Task.Delay(TimeSpan.FromMilliseconds(wait),cts.Token);
                // a junction or folder link is sized as the folder it points to (read off the UI thread)
                var sources=await Task.Run(()=>todo.ToDictionary(e=>e,e=>e.SourcePath),cts.Token);
                var candidates=sources.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                // A slow index must not hold the row sizes: after IndexWait the folders are measured.
                if(candidates.Length>0)try{using var indexWait=CancellationTokenSource.CreateLinkedTokenSource(cts.Token);indexWait.CancelAfter(IndexWait);indexed=await FileExplorer.Search.IndexedSearch.FolderSizesAsync(candidates,indexWait.Token,newest,counts);}
                catch(OperationCanceledException)when(!cts.Token.IsCancellationRequested){}
                catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){} // unavailable metadata: actual scoped traversal below
                await Task.Run(()=>Parallel.ForEach(todo,new ParallelOptions{MaxDegreeOfParallelism=2,CancellationToken=cts.Token},e=>
                {
                    using var publication=new SizeCache.Measurement(e.Path);
                    string source=Path.TrimEndingDirectorySeparator(sources[e]);
                    long total;bool fromIndex=indexed.TryGetValue(source,out total);
                    (int Files,int Dirs,int Unreadable,bool Partial)? onDisk=null;
                    try{if(!fromIndex){var directory=new DirectoryInfo(source);total=SizeCache.Get(source,directory.LastWriteTimeUtc);if(total<0){total=Measure(directory,cts.Token);if(content)onDisk=CountTree(source,cts.Token);}}}
                    catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return;}
                    // Await dispatch so the invalidation registration survives until
                    // publication; eviction from the bounded hot cache is irrelevant.
                    Dispatcher.InvokeAsync(()=>
                    {
                        if(cts.IsCancellationRequested||sizing!=cts||!items.Contains(e)||publication.Invalid)return;
                        e.SizeSource=fromIndex?FileExplorer.Search.IndexedSearch.SizeSource:"Filesystem measurement";
                        e.Size=total;if(fromIndex&&newest.TryGetValue(source,out var latest))e.Newest=latest;StatsSoon(sizeArrival:true);
                        if(fromIndex&&content&&counts.TryGetValue(source,out var c))ShowFolder(e,c.Files,c.Dirs,c.HiddenFiles,c.HiddenDirs,0,false);
                        else if(onDisk is (var files,var dirs,var unreadable,var partial))ShowFolder(e,files,dirs,0,0,unreadable,partial);
                    }).Task.GetAwaiter().GetResult();
                }),cts.Token);
            }
            catch(OperationCanceledException)when(cts.IsCancellationRequested){}
        }
    }

    bool suspendSizing;
    internal Task SizingCompletion=>sizingWork;
    internal async Task StopSizingAsync(){sizing?.Cancel();await sizingWork;}

    static readonly EnumerationOptions OneLevel = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    /// A folder's size, walked one level at a time so that every folder on the way is remembered too:
    /// measuring D:\ used to cache D:\ alone, and opening any folder under it walked that whole subtree
    /// again. A remembered subfolder is not walked, so a scan that was cut short (you moved on) picks
    /// up from everything it had finished. A folder changed during its walk is not remembered and its
    /// total is not shown: the change starts the next pass. Walking it again at once never ended on a
    /// folder where something changes every second (CORE-28).
    internal static long Measure(DirectoryInfo dir, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var snapshot=new SizeCache.Measurement(dir.FullName);
        long bytes = 0;
        foreach (var fsi in dir.EnumerateFileSystemInfos("*", OneLevel))
        {
            token.ThrowIfCancellationRequested();
            if (fsi is FileInfo f) { bytes += f.Length; continue; }
            var sub = (DirectoryInfo)fsi;
            long known = SizeCache.Get(sub.FullName, sub.LastWriteTimeUtc);
            bytes += known >= 0 ? known : Measure(sub, token);
        }
        // The timestamp as it is now, after the walk: NTFS keeps a copy of it in the parent's index
        // (what a listing reads), and opening the folder to walk it is what brings that copy up to
        // date. Stored from before the walk, it looked changed at the next visit and was walked again.
        dir.Refresh();
        token.ThrowIfCancellationRequested();
        snapshot.Complete(dir.LastWriteTimeUtc,bytes);
        return bytes;
    }

    // File versions for exe/dll (OneCommander-style column), off the UI thread: network drives can be slow.
    static readonly HashSet<string> Versioned = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".sys", ".ocx", ".msi" };
    void StartVersions()
    {
        if (indexedSearch) return; // Version is not indexed by this SDK
        var todo = items.Where(e => !e.IsDir && Versioned.Contains(System.IO.Path.GetExtension(e.Name))).ToList();
        if (todo.Count == 0) return;
        var token = sizing.Token; // same lifetime as the folder listing
        Task.Run(() =>
        {
            var ui = new UiBatch(Dispatcher); // a few dispatches per folder instead of one per file
            try { Read(); } finally { ui.Flush(); }
            void Read()
            {
            foreach (var e in todo)
            {
                if (token.IsCancellationRequested) return;
                string v;
                try
                {
                    var fvi = System.Diagnostics.FileVersionInfo.GetVersionInfo(e.Path);
                    v = (fvi.FileVersion ?? fvi.ProductVersion ?? "").Split(' ')[0]; // some add " (build info)"
                }
                catch (FileNotFoundException) { continue; }
                if (v != "") ui.Add(() => e.Version = v);
            }
            }
        }, token);
    }

    internal void CloseView()
    {
        // Closing is the end of this view's ownership, including reads already
        // queued on the dispatcher. A hidden/tray window has not closed.
        ++navVersion;++suggestVersion;
        CloseRemote();
        CloseTerminal(); // BROWSE-08: the shell tree ends with the pane
        loadingListing=loadingSearch=-1;addressIsResolving=false;UpdateAddressLoading();
        SizeCache.Invalidated-=SizeInvalidated;
        StopFolderWatch();
        indexedSearch=false;
        StopColumns();
        indexedCancellation?.Cancel();sizing?.Cancel();StopHashes();prefetching?.Cancel();icons?.Cancel();thumbs?.Cancel();
        accessReading?.Cancel();
        renameTimer.Stop();zoomTimer?.Stop();overlayTimer?.Stop();
    }

    void StopFolderWatch()
    {
        folderRefresh?.Abort();folderRefresh=null;settleTimer?.Stop();
        var previous = watcher;
        watcher = null;
        previous?.Dispose();
        folderWatcher?.Dispose();folderWatcher=null;
    }

    void Watch()
    {
        StopFolderWatch();
        try
        {
            var owner = watcher = new FileSystemWatcher(Dir) { IncludeSubdirectories=true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes };
            void Changed(object sender, FileSystemEventArgs args)
            {
                if(watcher!=owner)return;
                // A view containing Pathweft's cache must not start another
                // sizing pass because that pass committed its own measurements.
                if(SizeCache.OwnPersistence(args.FullPath))return;
                // CORE-46 (#40): these run on a thread-pool thread, where an exception ends Pathweft.
                try
                {
                    SizeCache.Invalidate(args.FullPath,args.ChangeType==WatcherChangeTypes.Deleted||args is RenamedEventArgs);
                    if(args is RenamedEventArgs renamed)SizeCache.Invalidate(renamed.OldFullPath,true);
                }
                catch(Exception ex){StartupClock.Note("folder watcher: "+ex.GetType().Name+": "+ex.Message);}
            }
            owner.Created += Changed; owner.Deleted += Changed; owner.Changed += Changed;owner.Renamed+=Changed;
            // Overflow loses the identity of changed descendants. Invalidate this observed
            // subtree, then re-read it; keeping previous totals would assert false precision.
            // A watch on a folder that is deleted ends with an error; re-read so a missing folder shows its parent.
            owner.Error+=(_,_)=>
            {
                if(watcher!=owner)return;
                try{SizeCache.Invalidate(owner.Path,true);}catch(Exception ex){StartupClock.Note("folder watcher: "+ex.GetType().Name+": "+ex.Message);}
                Dispatcher.BeginInvoke(()=>{if(watcher==owner&&!Directory.Exists(Dir))FolderGone(owner,null);});
            };
            owner.EnableRaisingEvents = true;
            WatchFolderEntry(owner);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { watcher = null; } // some drives can't be watched; manual refresh still works
    }

    // CORE-44 (owner on 1.1.152: "the items were moved/deleted and the app didn't realize it"): a watch inside a
    // folder follows the folder when it is moved (to the Recycle Bin, too) and reports nothing, so the shown
    // folder's own name is watched in its parent. Moved away or deleted, the pane shows the nearest folder that
    // still exists (Navigate repairs a missing path); renamed in place, the pane follows the new name.
    void WatchFolderEntry(FileSystemWatcher owner)
    {
        string shown=owner.Path.TrimEnd('\\'),parent=Path.GetDirectoryName(shown);
        if(string.IsNullOrEmpty(parent))return; // a drive root has no entry to lose
        try
        {
            var entry=folderWatcher=new FileSystemWatcher(parent){IncludeSubdirectories=false,NotifyFilter=NotifyFilters.DirectoryName};
            bool Shown(string path)=>string.Equals(path?.TrimEnd('\\'),shown,StringComparison.OrdinalIgnoreCase);
            entry.Deleted+=(_,args)=>{if(Shown(args.FullPath))Dispatcher.BeginInvoke(()=>FolderGone(owner,null));};
            entry.Renamed+=(_,args)=>{if(Shown(args.OldFullPath))Dispatcher.BeginInvoke(()=>FolderGone(owner,args.FullPath));};
            entry.EnableRaisingEvents=true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { folderWatcher=null; }
    }

    void FolderGone(FileSystemWatcher owner,string renamedTo)
    {
        if(watcher!=owner||searchQuery!=null||SpaceAnalyzing)return;
        if(renamedTo!=null&&Directory.Exists(renamedTo))Navigate(renamedTo,null,record:false);
        else Refresh();
    }

    internal static TimeSpan LiveRefresh=TimeSpan.FromSeconds(5),IndexCatchUp=TimeSpan.FromMilliseconds(600);
    int listingReads; // folder reads of this pane still running (CORE-43)
    readonly Dictionary<string,long> changedSizes=new(StringComparer.OrdinalIgnoreCase); // changed path ("" unknown) -> tick of the change
    DispatcherTimer settleTimer;FileSystemWatcher settleOwner;
    void SizeInvalidated(string path)
    {
        long at=Environment.TickCount64;
        Dispatcher.BeginInvoke(() =>
        {
            if(watcher==null||searchQuery!=null||path!=null&&!SizeCache.Within(path,Dir)&&!SizeCache.Within(Dir,path))return;
#if DEBUG
            if(SpaceAnalyzing)SpaceScan.IndexObserved?.Invoke(Dir,"Invalidated: "+path);
#endif
            var owner=watcher;
            if(!SpaceAnalyzing)
            {
                changedSizes[path??""]=at;
                // CORE-43 (supersedes CORE-28's one-second pace): a change made outside Pathweft re-reads the
                // folder at most once per LiveRefresh, with every change since taken together, and never while
                // an earlier read of this pane is still running. F5 and Pathweft's own operations read at once.
                if(settleTimer==null)
                {
                    settleTimer=new(DispatcherPriority.Background,Dispatcher){Interval=LiveRefresh};
                    settleTimer.Tick+=(_,_)=>
                    {
                        if(Volatile.Read(ref listingReads)>0)return; // ticks again: the change is read after the running read
                        settleTimer.Stop();
                        if(watcher!=null&&watcher==settleOwner&&searchQuery==null)Refresh();
                    };
                }
                if(!settleTimer.IsEnabled){settleOwner=owner;settleTimer.Start();}
                return;
            }
            if(folderRefresh is {Status:DispatcherOperationStatus.Pending})return;
            folderRefresh=Dispatcher.BeginInvoke(() =>
            {
                folderRefresh=null;
                if(watcher==owner&&searchQuery==null)Refresh();
            },DispatcherPriority.Background);
        });
    }

    // One footer/summary pass for a burst of changes. Each folder size used to rerun every full-folder
    // aggregate (O(N) per arrival, O(N^2) per listing: WinSxS stalled the UI for 19 s); selection runs
    // after the input that caused it, size arrivals at most every 100 ms.
    System.Windows.Threading.DispatcherOperation statsPass;
    System.Windows.Threading.DispatcherTimer statsTimer;
    void StatsSoon(bool sizeArrival=false)
    {
        if(sizeArrival)
        {
            if(statsTimer==null){statsTimer=new(DispatcherPriority.Normal,Dispatcher){Interval=TimeSpan.FromMilliseconds(100)};statsTimer.Tick+=(_,_)=>{statsTimer.Stop();StatsSoon();};}
            if(!statsTimer.IsEnabled)statsTimer.Start();
            return;
        }
        if(statsPass is {Status:DispatcherOperationStatus.Pending})return;
        statsPass=Dispatcher.BeginInvoke(()=>{statsPass=null;UpdateFooter();StatsChanged?.Invoke();},DispatcherPriority.Background);
    }

    void UpdateFooter()
    {
        EmptyState.Visibility=Visibility.Collapsed;
        if(SpaceAnalyzing){UpdateSpaceFooter();return;}
        if(Dir==ThisPC&&!InSearch)
        {
            int count=Items.Count();Footer.Text=$"{count:N0} location{(count==1?"":"s")}";return;
        }
        if (indexedSearch)
        {
            Footer.Text = $"{items.Count:N0} visible · {indexedOffset:N0} / {indexedTotal:N0} indexed matches checked{(indexedUpdating ? " · index updating" : "")}{(searching ? " · searching…" : "")} · Esc returns";
            return;
        }
        var sel = Selected;
        // A selection's footer needs no folder totals, so the rows are not counted for it.
        if(sel.Count>0)
        {
            // one row selected: its own size (a link folder's is the folder it points to); several: what they add up to
            Footer.Text=$"{sel.Count} selected  ·  {(sel.Any(e=>e.DisplaySize<0)?sel.Count==1?"measuring…":MainWindow.Fmt(sel.Sum(e=>e.CountedSize))+"+":MainWindow.Fmt(sel.Count==1?sel[0].DisplaySize:sel.Sum(e=>e.CountedSize)))}";
            if(items.Any(e=>!e.IsUp&&FileExplorer.Search.IndexedSearch.IsIndexSource(e.SizeSource)))Footer.Text+=" · indexed sizes";
            return;
        }
        int folders=0,files=0,left=0,cached=0;long total=0;bool indexed=false;
        foreach(var e in items)
        {
            if(e.IsUp)continue;
            if(e.IsDir)folders++;else files++;
            long size=e.DisplaySize;
            if(size==-1)left++;else if(e.IsDir&&size>=0)cached++;
            total+=e.CountedSize;
            indexed|=FileExplorer.Search.IndexedSearch.IsIndexSource(e.SizeSource);
        }
        Footer.Text = listMode != null
                ? $"{items.Count:N0} {(FlatView ? "files" : "items")}{(searching ? "  ·  listing…" : FlatView && items.Count >= MaxResults ? $"  ·  stopped at {MaxResults:N0}" : "")}  ·  Esc goes back"
            : searchQuery != null
                ? $"{items.Count} found for “{searchQuery}”{(searching ? "  ·  searching…" : items.Count >= MaxResults ? $"  ·  stopped at {MaxResults}" : "")}  ·  Esc goes back"
            : view?.Filter != null
                ? $"{view.Cast<Entry>().Count(e => !e.IsUp):N0} of {folders + files:N0} match “{FilterBox.Text.Trim()}”"
            : $"{folders} folders  ·  {files} files  ·  {MainWindow.Fmt(total)}{(concealedCount>0&&!ShowsHidden?$"  ·  {concealedCount:N0} hidden":"")}{(left==0?"":cached>0?$"  ·  measuring {left} folders ({cached} cached)":$"  ·  measuring {left} folders")}";
        if(indexed)Footer.Text+=" · indexed sizes";
        bool filtered=view?.Filter!=null;
        if(Listed&&loadingListing<0&&!searching&&FolderFailurePanel.Visibility!=Visibility.Visible
           &&(filtered?!view.Cast<Entry>().Any(e=>!e.IsUp):folders+files==0))
        {
            EmptyState.Text=searchQuery!=null?"No results":filtered?"Nothing matches the filter":"This folder is empty";
            EmptyState.Visibility=Visibility.Visible;
        }
    }

    void BuildCrumbs()
    {
        Crumbs.Children.Clear();
        var parts = new List<(string Name, string Path)>();
        bool remote = RemoteAddress.TryParse(Dir, out var remoteAt);
        if (Dir == ThisPC) parts.Add(("This PC", ThisPC));
        else if (remote) parts.AddRange(RemoteCrumbs(remoteAt));
        else if (!IsServer(Dir))
            for (var d = new DirectoryInfo(Dir); d != null; d = d.Parent)
                parts.Insert(0, (d.Parent != null ? d.Name : d.Name.TrimEnd('\\').Split('\\')[^1], d.FullName)); // "C:", or the share's name
        if (Dir.StartsWith(@"\\")) parts.Insert(0, (ServerOf(Dir), ServerOf(Dir)));
        for (int i = 0; i < parts.Count; i++)
        {
            var path = parts[i].Path;
            var b = new Button { Content = new TextBlock { Text = parts[i].Name }, Style = (Style)FindResource("Ghost") };
            b.Click += (_, _) => { Navigate(path); List.Focus(); };
            b.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { OpenInBackgroundTab(path); e.Handled = true; } };
            Crumbs.Children.Add(b);
            if (remote) continue; // a server's folders are listed by opening them
            // Explorer's chevron: the folders inside this one, to jump sideways without going up first
            var next = i + 1 < parts.Count ? parts[i + 1].Path : null;
            var chevron = new Button
            {
                Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 8, Foreground = MainWindow.Hex("#80FFFFFF") },
                Style = (Style)FindResource("Chevron"), ToolTip = "Folders in " + parts[i].Name,
            };
            System.Windows.Automation.AutomationProperties.SetName(chevron, "Folders in " + parts[i].Name);
            chevron.Click += (_, _) => ShowSubfolders(chevron, path, next);
            Crumbs.Children.Add(chevron);
        }
    }

    async void ShowSubfolders(Button anchor, string folder, string current)
    {
        bool hidden = ShowsHidden;
        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = hidden ? 0 : FileAttributes.Hidden };
        var dirs = await Task.Run(() =>
        {
            try
            {
                if (folder == ThisPC) return DriveInfo.GetDrives().Select(d => d.Name).ToList();
                if (IsServer(folder)) return NetShares(folder)?.Select(s => $@"{folder}\{s}").ToList() ?? new();
                return Directory.EnumerateDirectories(folder, "*", opts).Where(d => FileVisibility.Visible(System.IO.Path.GetFileName(d), 0, hidden)).Take(500).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new List<string>(); }
        });
        if (hidden != ShowsHidden || dirs.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, MaxHeight = 480 };
        foreach (var d in dirs.OrderBy(d => d, ExplorerOrder.Instance))
        {
            var path = d;
            var mi = new MenuItem
            {
                Header = new TextBlock { Text = System.IO.Path.GetFileName(d) is { Length: > 0 } n ? n : d }, // a drive (This PC's) by its root // a string header would eat underscores as access keys
                FontWeight = d.Equals(current, StringComparison.OrdinalIgnoreCase) ? FontWeights.SemiBold : FontWeights.Normal,
            };
            mi.Click += (_, _) => { Navigate(path); List.Focus(); };
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    // Browser-style tabs: folder icon + name + close (x), active one lifted with an accent underline.
    string tabsShown = "";

    void BuildTabs()
    {
        var signature = string.Join("|", tabs) + "@" + tab + "#" + tabs.Count + "^" + string.Join("", pins.Select(p => p ? 1 : 0));
        if (signature == tabsShown) return;
        tabsShown = signature;
        DropOrphanedSpaces();
        TabStrip.Children.Clear();
        for (int i = 0; i < tabs.Count; i++)
        {
            int idx = i;
            var name = NameOf(tabs[i]);
            var close = new Button { Style = (Style)FindResource("TabClose"), ToolTip = "Close tab (Ctrl+W)" };
            System.Windows.Automation.AutomationProperties.SetName(close, "Close tab");
            if (tabs.Count == 1 && closeLast == null || pins[i]) close.Visibility = Visibility.Collapsed; // the last tab can't be closed (unless it closes the pane), nor a pinned one
            close.Click += (_, e) => { CloseTab(idx); e.Handled = true; };
            var row = new DockPanel();
            DockPanel.SetDock(close, Dock.Right);
            row.Children.Add(close);
            if (pins[i])
            {
                var pin = new TextBlock { Text = "\uE718", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 2, 0) };
                DockPanel.SetDock(pin, Dock.Right);
                row.Children.Add(pin);
            }
            row.Children.Add(MainWindow.ShellIcon(tabs[i], "\uE8B7", 16, new(0, 0, 7, 0)));
            row.Children.Add(new TextBlock { Text = name == "" ? tabs[i] : name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Content = row, Style = (Style)FindResource("BrowserTab"), Tag = i == tab ? "on" : null, Uid = i == tab - 1 ? "beforeActive" : "", ToolTip = tabs[i] };
            b.Click += (_, _) => SwitchTab(idx);
            b.ContextMenu = TabMenu(idx);
            TabStrip.Children.Add(b);
        }
        FitTabs();
        Dispatcher.BeginInvoke(UpdateStripShape, DispatcherPriority.Loaded); // after the tabs have their sizes
    }

    // ---- dragging tabs: within a pane to reorder, or across to the other pane ----
    static (PaneView Pane, string Path)? dragTab; // static: the other pane must see what is being dragged
    Point tabDragFrom;
    int tabDragIndex = -1;
    int dropIndex = -1;

    /// Which tab sits under a point in the strip, or -1.
    int TabIndexAt(Point p)
    {
        for (int i = 0; i < TabStrip.Children.Count; i++)
        {
            var tabButton = (FrameworkElement)TabStrip.Children[i];
            var at = tabButton.TranslatePoint(new Point(0, 0), TabStrip);
            if (p.X >= at.X && p.X < at.X + tabButton.ActualWidth && p.Y >= at.Y && p.Y < at.Y + tabButton.ActualHeight) return i;
        }
        return -1;
    }

    /// Where the dragged tab would land: the row under the pointer, then the place in that row.
    int InsertIndexAt(DragEventArgs e)
    {
        var p = e.GetPosition(TabStrip);
        int lastInRow = -1;
        for (int i = 0; i < TabStrip.Children.Count; i++)
        {
            var tabButton = (FrameworkElement)TabStrip.Children[i];
            var at = tabButton.TranslatePoint(new Point(0, 0), TabStrip);
            if (TabStrip.Rows > 1 && (p.Y < at.Y || p.Y >= at.Y + tabButton.ActualHeight)) continue; // another row
            if (p.X < at.X + tabButton.ActualWidth / 2) return i;
            lastInRow = i;
        }
        return lastInRow >= 0 ? lastInRow + 1 : TabStrip.Children.Count;
    }


    void Tabs_DragOver(object s, DragEventArgs e)
    {
        e.Handled = true;
        if (dragTab != null && e.Data.GetDataPresent("PathweftTab")) { e.Effects = DragDropEffects.Move; ShowTabDropLine(InsertIndexAt(e)); return; }
        // Files dropped on a tab go into that tab's folder, as on a folder row (owner, 2026-12-19: a file dropped on a
        // tab was ignored)
        ShowTabDropLine(-1);
        e.Effects = TabIndexAt(e.GetPosition(TabStrip)) is var i and >= 0 && ArchiveDragData.HasFiles(e.Data) ? FileDropEffects(e, tabs[i]) : DragDropEffects.None;
    }

    // DragLeave bubbles from every child, so it only counts when the pointer really left the band.
    void Tabs_DragLeave(object s, DragEventArgs e)
    {
        var p = e.GetPosition(TabBand);
        if (p.X < 0 || p.Y < 0 || p.X > TabBand.ActualWidth || p.Y > TabBand.ActualHeight) ShowTabDropLine(-1);
    }

    void ShowTabDropLine(int index)
    {
        if (index == dropIndex) return; // only on change: setting it every move is what flickers
        dropIndex = index;
        if (index < 0) { TabDropLine.Visibility = Visibility.Collapsed; return; }
        // beside the tab it lands before, or after the last tab of the row it was dropped in
        var before = index < TabStrip.Children.Count ? (FrameworkElement)TabStrip.Children[index] : null;
        var after = index > 0 ? (FrameworkElement)TabStrip.Children[index - 1] : null;
        var row = after != null && (before == null || before.TranslatePoint(new Point(0, 0), TabBand).Y > after.TranslatePoint(new Point(0, 0), TabBand).Y + 1)
            ? after : before;
        if (row == null) return;
        var at = row.TranslatePoint(new Point(0, 0), TabBand);
        double x = row == before ? at.X : at.X + row.ActualWidth;
        Canvas.SetLeft(TabDropLine, x - 1.5);
        Canvas.SetTop(TabDropLine, at.Y + 4);
        TabDropLine.Height = Math.Max(0, row.ActualHeight - 4);
        TabDropLine.Visibility = Visibility.Visible;
    }

    void Tabs_Drop(object s, DragEventArgs e)
    {
        int at = dropIndex;
        ShowTabDropLine(-1);
        if (!(dragTab != null && e.Data.GetDataPresent("PathweftTab")))
        {
            e.Handled = true;
            if (TabIndexAt(e.GetPosition(TabStrip)) is not (var i and >= 0) || ArchiveDragData.Files(e.Data) is not { Length: > 0 } files) { e.Effects = DragDropEffects.None; return; }
            var effects = FileDropEffects(e, tabs[i]);
            if (effects == DragDropEffects.None) { e.Effects = effects; return; }
            FilesDropped?.Invoke(files.ToList(), tabs[i], effects == DragDropEffects.Move);
            e.Effects = DragDropEffects.Copy; // as Drop_Drop: Ferry moves the files itself
            return;
        }
        if (dragTab is not { } drag || at < 0) return;
        e.Handled = true;
        if (drag.Pane == this)
        {
            int from = tabs.IndexOf(drag.Path);
            if (from < 0 || at == from || at == from + 1) return;
            var active = tabs[tab];
            var pinned = pins[from];
            tabs.RemoveAt(from); pins.RemoveAt(from);
            tabs.Insert(at > from ? at - 1 : at, drag.Path); pins.Insert(at > from ? at - 1 : at, pinned);
            tab = tabs.IndexOf(active);
            BuildTabs();
        }
        else
        {
            if (drag.Pane.IsPinned(drag.Path)) return; // a pinned tab stays where it was pinned
            drag.Pane.TakeTabAway(drag.Path);
            ParkSpace();
            pins.Insert(Math.Clamp(at, 0, tabs.Count), false);
            tabs.Insert(Math.Clamp(at, 0, tabs.Count), drag.Path);
            tab = at;
            Navigate(drag.Path, record: false);
            Activated?.Invoke();
        }
        Settings.Save();
    }

    /// Removes a tab that has been dragged to the other pane; a pane always keeps one.
    void TakeTabAway(string path)
    {
        int i = tabs.IndexOf(path);
        if (i < 0) return;
        if (tabs.Count == 1) { tabs[0] = System.IO.Path.GetPathRoot(path) ?? path; Navigate(tabs[0], record: false); return; }
        ParkSpace();
        tabs.RemoveAt(i); pins.RemoveAt(i);
        if (i < tab || tab == tabs.Count) tab--;
        Navigate(Dir, record: false);
        ResumeSpace();
    }

    bool IsPinned(string path) => tabs.IndexOf(path) is >= 0 and var i && pins[i];

    // ---- remembering the open tabs ----
    public IReadOnlyList<string> OpenTabs => tabs;
    public int ActiveTab => tab;
    public List<int> PinnedTabs => Enumerable.Range(0, tabs.Count).Where(i => pins[i]).ToList();

    /// False when no saved destination is present. Missing local descendants
    /// recover in place; offline tabs, their positions and pins are retained.
    public bool Restore(List<string> paths, int active, List<int> pinned = null)
    {
        var usable = paths.Select((p, i) => (p, pin: pinned?.Contains(i) == true))
                          .Where(x => !string.IsNullOrWhiteSpace(x.p))
                          .Select(x => (p: RecoverMissingFolder(x.p), x.pin)).ToList();
        if (usable.Count == 0) return false;
        tabs.Clear(); pins.Clear();
        tabs.AddRange(usable.Select(x => x.p)); pins.AddRange(usable.Select(x => x.pin));
        tab = Math.Clamp(active, 0, tabs.Count - 1);
        Navigate(Dir, record: false);
        return true;
    }

    // Each tab gets up to 170 px; when they don't all fit they shrink evenly, and below 120 px they
    // wrap into more rows instead, which stay put: switching tabs never reorders the rows.
    const double TabMax = 170, TabMin = 120;
    internal void FitTabs()
    {
        double room = TabBand.ActualWidth - 4 /* left edge */ - NewTabBox.ActualWidth - CaptionSpace.Width - 8 /* keep some strip visible */;
        if (room <= 0) return;
        int perRow = Math.Max(1, (int)(room / TabMin));
        if (tabs.Count <= perRow) { TabStrip.Rows = 1; TabStrip.Columns = 0; TabStrip.Width = Math.Min(tabs.Count * TabMax, room); }
        else { TabStrip.Columns = perRow; TabStrip.Rows = (tabs.Count + perRow - 1) / perRow; TabStrip.Width = room; }
        Dispatcher.BeginInvoke(UpdateStripShape, DispatcherPriority.Loaded);
    }
    void TabBand_SizeChanged(object s, SizeChangedEventArgs e) { FitTabs(); UpdateStripShape(); }

    // The strip, minus the active tab. Built by hand rather than stretched, so the corner radii stay
    // round whatever the tab width is.
    const double TabRadius = 8, TabFlare = 8, StripTop = 4;
    void UpdateStripShape()
    {
        double w = TabBand.ActualWidth, h = TabBand.ActualHeight;
        if (w <= 0 || h <= 0) return;
        StripShape.Width = w; StripShape.Height = h;

        var band = new RectangleGeometry(new Rect(0, 0, w, h), 9, 9);
        Geometry shape = band;
        if (tab >= 0 && tab < TabStrip.Children.Count && TabStrip.Children[tab] is FrameworkElement activeTab)
        {
            var at = activeTab.TranslatePoint(new Point(0, 0), TabBand);
            double x = at.X, tw = activeTab.ActualWidth;
            var cut = new StreamGeometry();
            using (var g = cut.Open())
            if (TabStrip.Rows > 1)
            {
                // several rows: the active tab may sit above another row, so it is cut out on its own
                // instead of flaring into the panel below
                double top = at.Y + StripTop, bottom = at.Y + activeTab.ActualHeight;
                g.BeginFigure(new Point(x, bottom), true, true);
                g.LineTo(new Point(x, top + TabRadius), true, true);
                g.ArcTo(new Point(x + TabRadius, top), new Size(TabRadius, TabRadius), 0, false, SweepDirection.Clockwise, true, true);
                g.LineTo(new Point(x + tw - TabRadius, top), true, true);
                g.ArcTo(new Point(x + tw, top + TabRadius), new Size(TabRadius, TabRadius), 0, false, SweepDirection.Clockwise, true, true);
                g.LineTo(new Point(x + tw, bottom), true, true);
            }
            else
            {
                g.BeginFigure(new Point(x - TabFlare, h), true, true);
                g.QuadraticBezierTo(new Point(x, h), new Point(x, h - TabFlare), true, true);           // flare out, bottom left
                g.LineTo(new Point(x, StripTop + TabRadius), true, true);
                g.ArcTo(new Point(x + TabRadius, StripTop), new Size(TabRadius, TabRadius), 0, false, SweepDirection.Clockwise, true, true);
                g.LineTo(new Point(x + tw - TabRadius, StripTop), true, true);
                g.ArcTo(new Point(x + tw, StripTop + TabRadius), new Size(TabRadius, TabRadius), 0, false, SweepDirection.Clockwise, true, true);
                g.LineTo(new Point(x + tw, h - TabFlare), true, true);
                g.QuadraticBezierTo(new Point(x + tw, h), new Point(x + tw + TabFlare, h), true, true); // flare out, bottom right
            }
            cut.Freeze();
            shape = new CombinedGeometry(GeometryCombineMode.Exclude, band, cut);
        }
        shape.Freeze();
        StripShape.Data = shape;
        PlaceNewTab();
    }

    /// TABS-09: + sits right after the last tab, on the last tab's row, also when the tabs wrap into several rows
    /// (it stays docked after the tab grid for layout, so the room it needs is always kept, and is moved onto the row).
    void PlaceNewTab()
    {
        if (TabStrip.Children.Count == 0 || TabStrip.Children[^1] is not FrameworkElement last || last.ActualWidth <= 0) { NewTabBox.RenderTransform = Transform.Identity; return; }
        var at = last.TranslatePoint(new Point(last.ActualWidth, 0), TabBand);
        var home = VisualTreeHelper.GetOffset(NewTabBox);
        NewTabBox.Height = last.ActualHeight; // one row high, the + centred on it
        NewTabBox.RenderTransform = new TranslateTransform(at.X - home.X, at.Y - home.Y);
    }

    public void NewTab() { ParkSpace(); tabs.Insert(tab + 1, Dir); pins.Insert(tab + 1, false); tab++; Navigate(Dir, record: false); }

    /// TABS-08: + and Ctrl+T start a fresh tab at This PC, the drives and folders to go on from.
    public void NewStartTab() { ParkSpace(); tabs.Insert(tab + 1, ThisPC); pins.Insert(tab + 1, false); tab++; Navigate(ThisPC, record: false); List.Focus(); }

    /// TABS-08: Duplicate: a second tab at the same place, next to it and active, unpinned.
    internal void DuplicateTab(int i)
    {
        ParkSpace();
        tabs.Insert(i + 1, tabs[i]); pins.Insert(i + 1, false);
        tab = i + 1;
        Navigate(tabs[tab], record: false);
        List.Focus();
    }

    /// What closing the last tab does instead of nothing: the second pane hides itself (Settings → "Close the second pane
    /// with its last tab"). The tab stays, so the pane comes back as it was. Null: the last tab can't be closed.
    Action closeLast;
    public Action CloseLastTab
    {
        get => closeLast;
        set { closeLast = value; tabsShown = ""; if (Dir != "") BuildTabs(); } // the last tab's close button comes or goes
    }

    public void CloseTab(int i = -1)
    {
        int idx = i < 0 ? tab : i;
        if (pins[idx]) return;
        if (tabs.Count == 1) { closeLast?.Invoke(); return; }
        TabClosed?.Invoke(tabs[idx]);
        ParkSpace(); // closing another tab keeps this one's analysis
        tabs.RemoveAt(idx); pins.RemoveAt(idx);
        if (idx < tab || tab == tabs.Count) tab--;
        Navigate(Dir, record: false);
        List.Focus();
        if (!ResumeSpace()) RecallTab(focus: true);
    }
    public void SwitchTab(int i)
    {
        i = (i + tabs.Count) % tabs.Count;
        if (i == tab && !InSearch) return; // as in Explorer, clicking the tab on screen changes nothing
        ParkSpace(); RememberTab(); tab = i; back.Clear(); fwd.Clear(); Navigate(Dir, record: false); List.Focus();
        if (!ResumeSpace()) RecallTab(focus: true);
    }
    public void NextTab(int step) => SwitchTab(tab + step);

    /// <summary>Going up to a folder that holds the one on screen, by any road (Up, Back, a breadcrumb, a typed
    /// path): the name of the folder just left, so it is selected and a long listing does not start over
    /// from the top. Null when <paramref name="to"/> is not above <paramref name="from"/>.</summary>
    static string ChildToward(string to, string from)
    {
        var above = to.TrimEnd('\\') + "\\";
        if (from == null || !from.StartsWith(above, StringComparison.OrdinalIgnoreCase)) return null;
        var next = from.Substring(above.Length).Split('\\')[0];
        return next.Length > 0 ? next : null;
    }

    public void Back(int steps = 1) => Step(back, fwd, steps);
    public void Forward(int steps = 1) => Step(fwd, back, steps);
    /// Goes steps folders along from, each folder passed over (and this one) moving onto to, as single steps would.
    void Step(Stack<string> from, Stack<string> to, int steps)
    {
        if (steps < 1 || from.Count < steps) return;
        to.Push(Dir);
        for (int i = 1; i < steps; i++) to.Push(from.Pop());
        Navigate(from.Pop(), record: false);
    }
    public void Up()
    {
        if (RemoteAddress.TryParse(Dir, out var remote)) { if (RemoteParent(remote) is { } parent) Navigate(parent, RemotePath.Name(remote.Path)); return; }
        if (IsServer(Dir) || Dir == ThisPC) return;
        var name = System.IO.Path.GetFileName(Dir.TrimEnd('\\'));
        if (Directory.GetParent(Dir) is { } p) Navigate(p.FullName, name);
        else if (Dir.StartsWith(@"\\")) Navigate(ServerOf(Dir), name); // share root → the server's shares
        else Navigate(ThisPC, Dir); // a drive → This PC, with the drive selected
    }

    /// The tab showing `path`, or -1. Opening a folder from outside switches to it instead of adding a duplicate.
    public int FindTab(string path) => tabs.FindIndex(t => t.TrimEnd('\\').Equals(path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
    public void ShowTab(int i, string select = null)
    {
        if (i == tab && SpaceAnalyzing && select == null) return;
        ParkSpace(); RememberTab(); tab = i; back.Clear(); fwd.Clear();
        if (select != null) DiscardParkedSpace(Dir); // an item is to be shown in the folder's listing
        Navigate(Dir, select, record: false);
        if (!ResumeSpace() && select == null) RecallTab(focus: List.IsKeyboardFocusWithin);
    }

    /// Room kept free at the right of the tab row for the window's own buttons, which sit over it.
    /// Part of the tab row, so it still moves the window like the rest of the row's empty space.
    public void ReserveCaption(double width) { CaptionSpace.Width = width; FitTabs(); }

    // The empty part of the tab row moves the window, as a title bar would: the window has no other.
    void TabBand_MouseDown(object s, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == TabBand || e.OriginalSource is Border { Child: null }) (Window.GetWindow(this) as MainWindow)?.CaptionDown(e);
    }

    public void OpenInBackgroundTab(string path) { tabs.Insert(tab + 1, path); pins.Insert(tab + 1, false); BuildTabs(); }

    /// Pinned tabs sit together at the left and have no close button; Ctrl+W and middle-click pass them by.
    public void TogglePin(int i)
    {
        var path = tabs[i]; var active = tabs[tab];
        bool pin = !pins[i];
        tabs.RemoveAt(i); pins.RemoveAt(i);
        int at = pins.Count(p => p); // first place after the pinned group
        tabs.Insert(at, path); pins.Insert(at, pin);
        tab = i == tab ? at : tabs.IndexOf(active);
        BuildTabs();
        Settings.Save();
    }

    ContextMenu TabMenu(int i)
    {
        var menu = new ContextMenu();
        var duplicate = new MenuItem { Header = "Duplicate" };
        duplicate.Click += (_, _) => DuplicateTab(i);
        var pin = new MenuItem { Header = pins[i] ? "Unpin tab" : "Pin tab" };
        pin.Click += (_, _) => TogglePin(i);
        var close = new MenuItem { Header = "Close tab", InputGestureText = "Ctrl+W", IsEnabled = !pins[i] && (tabs.Count > 1 || closeLast != null) };
        close.Click += (_, _) => CloseTab(i);
        var others = new MenuItem { Header = "Close other tabs", IsEnabled = pins.Where((p, j) => j != i && !p).Any() };
        others.Click += (_, _) => CloseOtherTabs(i);
        menu.Items.Add(duplicate); menu.Items.Add(pin); menu.Items.Add(new Separator()); menu.Items.Add(close); menu.Items.Add(others);
        return menu;
    }

    /// Every tab but this one and the pinned ones; this one becomes the active tab.
    void CloseOtherTabs(int keep)
    {
        for (int j = tabs.Count - 1; j >= 0; j--)
            if (j != keep && !pins[j]) { TabClosed?.Invoke(tabs[j]); tabs.RemoveAt(j); pins.RemoveAt(j); if (j < keep) keep--; }
        ParkSpace();
        tab = keep;
        Navigate(Dir, record: false);
        ResumeSpace();
        List.Focus();
    }

    /// Back, Forward and Up open where they would go in a new tab on a middle click, as in a browser.
    void Nav_MiddleClick(object s, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        var target = (string)((FrameworkElement)s).Tag switch
        {
            "back" => back.Count > 0 ? back.Peek() : null,
            "fwd" => fwd.Count > 0 ? fwd.Peek() : null,
            _ => UpTarget(),
        };
        if (target != null) OpenInBackgroundTab(target);
        e.Handled = true;
    }

    /// Right-click on Back or Forward: this tab's earlier (or later) folders, nearest first, as Explorer's. A click
    /// goes there in one step, the folders passed over moving to the other side; a middle click opens it in a new tab.
    void Nav_History(object s, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var button = (FrameworkElement)s;
        bool backward = (string)button.Tag == "back";
        var steps = (backward ? back : fwd).ToList(); // a Stack lists its top, the nearest folder, first
        if (steps.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, MaxHeight = 480 };
        for (int i = 0; i < steps.Count; i++)
        {
            int count = i + 1; string path = steps[i];
            var item = new MenuItem
            {
                Header = new TextBlock { Text = NameOf(path) }, // a TextBlock: a string header would eat underscores as access keys
                InputGestureText = MainWindow.ParentForMenu(path),
                ToolTip = path,
                Icon = MainWindow.ShellIcon(path, "", 16, new Thickness(0)),
            };
            item.Click += (_, _) => { if (backward) Back(count); else Forward(count); FocusKeepingRow(); };
            item.PreviewMouseUp += (_, up) => { if (up.ChangedButton == MouseButton.Middle) { menu.IsOpen = false; OpenInBackgroundTab(path); up.Handled = true; } };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    string UpTarget() =>
        RemoteAddress.TryParse(Dir, out var remote) ? RemoteParent(remote) :
        IsServer(Dir) || Dir == ThisPC ? null : Directory.GetParent(Dir)?.FullName ?? (Dir.StartsWith(@"\\") ? ServerOf(Dir) : ThisPC);

    // ---- selection by pattern (TC's Num+ / Num- / Num*), and "select these" for Compare ----
    bool bulkSelect; // one footer update at the end instead of one per row

    public void SetSelection(Func<Entry, bool> keep)
    {
        bool wasBulk=bulkSelect;bulkSelect = true;
        try
        {
            List.SelectedItems.Clear();
            foreach (Entry e in view) if (!e.IsUp && keep(e)) List.SelectedItems.Add(e);
        }
        finally { bulkSelect = wasBulk; }
        if(wasBulk)return;
        UpdateFooter();
        StatsChanged?.Invoke();
    }

    /// `*.jpg;*.png` style patterns; "*.*" means everything, as in Total Commander. Selecting replaces the
    /// selection (the list always has its first row selected, which would otherwise tag along);
    /// deselecting takes the matches out of what is selected.
    public void SelectMatching(string patterns, bool select)
    {
        var list = patterns.Split(';', ',').Select(p => p.Trim()).Where(p => p != "").Select(p => p == "*.*" ? "*" : p).ToArray();
        bool Match(Entry e) => list.Any(p => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(p, e.Name));
        var was = List.SelectedItems.Cast<Entry>().ToHashSet();
        SetSelection(e => select ? Match(e) : was.Contains(e) && !Match(e));
    }

    public void InvertSelection()
    {
        var was = List.SelectedItems.Cast<Entry>().ToHashSet();
        SetSelection(e => !was.Contains(e));
    }

    // Rename in place (F2), like Explorer: the row's name turns into an edit box.
    public event Action<Entry, string> RenameCommitted;
    Entry renamingEntry;

    public void BeginRename()
    {
        if (ArchiveRoot is { } archive && Archive.ChangeReason(archive.Archive) is { Length: > 0 } reason) { Error?.Invoke(reason); return; }
        if (List.SelectedItem is not Entry e || renamingEntry != null || Dir == ThisPC) return;
        renamingEntry = e;
        List.ScrollIntoView(e); // its row has to exist for the box to appear
        e.Renaming = true;
        foreach (var other in items) other.Dimmed = other != e; // the edited row is the only bright one
    }

    TextBox renameBox;

    // When the row's box appears, not when it is loaded: the box is built with the row, hidden, long before
    // F2, so focusing it on Loaded did nothing and the keys kept going to the list.
    void Rename_Shown(object s, DependencyPropertyChangedEventArgs e)
    {
        var box = (TextBox)s;
        if (!box.IsVisible || box.Tag is not Entry { Renaming: true }) return;
        renameBox = box;
        box.Text = ((Entry)box.Tag).Name; // not what was typed last time: an edit cancelled with Esc stays in the box
        box.Focus();
        var dot = System.IO.Path.GetFileNameWithoutExtension(box.Text).Length;
        box.Select(0, dot > 0 ? dot : box.Text.Length); // keep the extension out of the selection
    }

    void Rename_KeyDown(object s, KeyEventArgs e)
    {
        var box = (TextBox)s;
        if (e.Key == Key.Enter) Finish(box, commit: true);
        else if (e.Key == Key.Escape) Finish(box, commit: false);
        // one line: Up and Down go to its start and end, as in Explorer (PreviewKeyDown: the box itself
        // would take them and do nothing), and never on to the list
        else if (e.Key is Key.Up or Key.PageUp) box.CaretIndex = 0;
        else if (e.Key is Key.Down or Key.PageDown) box.CaretIndex = box.Text.Length;
        else return;
        e.Handled = true;
    }

    /// A click anywhere outside the box ends the rename with the new name, as in Explorer.
    void CommitRename() { if (renamingEntry != null && renameBox != null) Finish(renameBox, commit: true); }

    // Clicking away keeps the new name, as Explorer does. The keyboard stays where it went (the other pane,
    // the sidebar): it is not pulled back to the list.
    void Rename_Done(object s, KeyboardFocusChangedEventArgs e) => Finish((TextBox)s, commit: true, refocus: false);

    void Finish(TextBox box, bool commit, bool refocus = true)
    {
        if (box.Tag is not Entry entry || !entry.Renaming) return;
        entry.Renaming = false;
        renamingEntry = null; renameBox = null;
        foreach (var other in items) other.Dimmed = false;
        // back to the row, not to the list as a whole: from there the next arrow key started over at the top
        if (refocus && (List.ItemContainerGenerator.ContainerFromItem(entry) as UIElement)?.Focus() != true) List.Focus();
        var name = box.Text.Trim();
        if (commit && name != "" && name != entry.Name) RenameCommitted?.Invoke(entry, name);
    }

#if DEBUG
    internal Action<System.Diagnostics.ProcessStartInfo> ExternalOpenForVerification;
#endif
    public async void OpenSelected()
    {
        if (List.SelectedItem is not Entry e) return;
        e.Message="";
        if (indexedSearch && !e.IsUp)
        {
            int generation = navVersion;
            bool available = await Task.Run(() => e.IsDir ? Directory.Exists(e.Path) : File.Exists(e.Path));
            if (generation != navVersion || List.SelectedItem != e) return;
            if (!available)
            {
                searchNotice = "This indexed path is unavailable or was removed. Refresh the search after the location or index updates.";
                SearchCoverage.Text = searchNotice;
                StatsChanged?.Invoke();
                return;
            }
        }
        if (e.IsUp) Up();
        else if (RemoteAddress.IsRemote(e.Path)) { if (e.IsDir) Navigate(e.Path); else OpenRemote(e); } // BROWSE-09
        else if (ArchiveRoot != null) { if (e.IsDir || Archive.IsArchiveName(e.Name)) Navigate(e.Path); else OpenArchived?.Invoke(e); }
        else if (!e.IsDir && Archive.IsArchiveName(e.Path)) Navigate(e.Path); // a ZIP or TAR opens like a folder
        else if (e.FolderTarget is { } folder) Navigate(folder); // a shortcut to a folder opens here, as in Explorer
        // a script is run, like Explorer does; editing it is F4 / Edit in the menu
        else if (!e.IsDir && Window.GetWindow(this) is MainWindow main && main.OpenImageDetached(this, e)) { } // PREVIEW-43: a picture opens in the preview's window
        else if (Settings.InternalEditor && !MainWindow.Runnable.Contains(Path.GetExtension(e.Path)) && EditorWindow.TryOpen(e.Path)) { }
        else
        {
            // A shortcut whose target is gone gets Windows' own answer, as from Explorer: it looks for the target, then
            // says the shortcut no longer works and asks whether to delete it. Without its dialogs Windows gave up
            // silently and the list only said "cancelled" (1.0.39 report); what happens to the shortcut is the user's call.
            bool link = e.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
            // started in its own folder, as from Explorer: scripts rely on relative paths
            try
            {
                var start = new System.Diagnostics.ProcessStartInfo(e.Path)
                {
                    UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(e.Path),
                    ErrorDialog = link, ErrorDialogParentHandle = link ? new System.Windows.Interop.WindowInteropHelper(Window.GetWindow(this)).Handle : IntPtr.Zero,
                };
#if DEBUG
                if (ExternalOpenForVerification != null) ExternalOpenForVerification(start);
                else
#endif
                System.Diagnostics.Process.Start(start);
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // ERROR_CANCELLED: answered in Windows' dialog
            catch (System.ComponentModel.Win32Exception ex) { e.Message="Could not open: "+ex.Message; }
        }
    }

    public void EditPath()
    {
        StopLiveFilter();
        PathBox.Text = Dir==ThisPC ? "This PC" : Dir;
        PathBox.Visibility = Visibility.Visible;
        Crumbs.Visibility = Visibility.Hidden;
        FilterHint.Visibility=Visibility.Collapsed;
        PathBox.Focus(); PathBox.SelectAll();
    }
    TextBox PathBox=>FilterBox;
    void EndEditPath()
    {
        if(liveFiltering){Suggest.IsOpen=false;FilterBox.Visibility=Visibility.Visible;Crumbs.Visibility=Visibility.Hidden;FilterHint.Visibility=FilterBox.Text.Length==0?Visibility.Visible:Visibility.Collapsed;return;}
        Suggest.IsOpen=false;FilterHint.Visibility=Visibility.Collapsed;
        PathBox.Visibility=InSearch?Visibility.Visible:Visibility.Collapsed;
        Crumbs.Visibility=InSearch?Visibility.Hidden:Visibility.Visible;
    }
    void Crumbs_Click(object s, MouseButtonEventArgs e) { if (e.OriginalSource is Border) EditPath(); }
    // middle-click on the empty part of the path: the folder above, in a new tab (a segment opens itself)
    void Crumbs_MiddleClick(object s, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || e.OriginalSource is not Border || UpTarget() is not { } up) return;
        OpenInBackgroundTab(up);
        e.Handled = true;
    }

    /// Settings → Text size per area: the tabs, the path bar and the list, each on top of the window's own size.
    public void ApplyScales()
    {
        static Transform Scale(double s) => s == 1 ? null : new ScaleTransform(s, s);
        TabsArea.LayoutTransform = Scale(Settings.TabsScale);
        PathBar.LayoutTransform = Scale(Settings.PathScale);
        List.LayoutTransform = Scale(Settings.ListScale);
        PlaceNameEdge();
    }
    string TypedPath => Environment.ExpandEnvironmentVariables(PathBox.Text.Trim().Trim('"'));

    // Preview, not KeyDown: the text box itself handles Up/Down (caret) before KeyDown would see them.
    async void PathBox_PreviewKeyDown(object s, KeyEventArgs e)
    {
        if(liveFiltering)
        {
            switch(e.Key)
            {
                case Key.Escape: StopLiveFilter(); FocusList(); break;
                case Key.Enter or Key.Down: FocusList(); break;
                default: return;
            }
            e.Handled=true;return;
        }
        bool open = Suggest.IsOpen && SuggestList.Items.Count > 0;
        switch (e.Key)
        {
            case Key.Down when open: SuggestList.SelectedIndex = Math.Min(SuggestList.SelectedIndex + 1, SuggestList.Items.Count - 1); break;
            case Key.Up when open: SuggestList.SelectedIndex = Math.Max(SuggestList.SelectedIndex - 1, -1); break;
            case Key.Tab when open: CompleteSuggestion(); break;
            case Key.Enter:
                e.Handled=true;
                // BROWSE-01/02: a chosen suggestion switches to its tab, runs its saved search or goes to its folder
                if(open&&SuggestionOf(SuggestList.SelectedItem) is { } pick){ActivateSuggestion(pick);}
                else await SubmitAddressAsync();
                return;
            case Key.Escape when open: Suggest.IsOpen = false; break; // the draft stays
            case Key.Escape: ClearFilter();EndEditPath(); List.Focus(); break;
            default: return;
        }
        e.Handled = true;
    }
    void PathBox_Lost(object s, KeyboardFocusChangedEventArgs e) => EndEditPath();
    int suggestVersion;

    public void FocusFilter()
    {
        StopLiveFilter();
        FilterBox.Visibility=Visibility.Visible;Crumbs.Visibility=Visibility.Hidden;
        FilterBox.Text=searchQuery??"";FilterHint.Text=Dir==ThisPC?"Enter a path or search all files":"Enter a path or search this folder";
        FilterHint.Visibility=FilterBox.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        FilterBox.Focus();FilterBox.SelectAll();
        if(FilterBox.Text.Length==0)PathBox_Changed(FilterBox,null); // an empty field offers the recent folders
    }
    // On the selected row once it is drawn, not on the list: a file handed in from outside (Open path in a search tool,
    // Open-Shell) was selected while the keyboard stayed on the list, so the arrows started elsewhere (Rico, 1.0.53).
    // A folder read from the cache is shown before this runs, and a fresh read that changes nothing only patches it.
    public void FocusList()
    {
        List.Focus();
        Dispatcher.BeginInvoke(() => { if (Keyboard.FocusedElement == List) FocusSelectedRow(); }, DispatcherPriority.Loaded);
    }
    void Filter_Changed(object s, TextChangedEventArgs e)
    {
        FilterHint.Visibility = FilterBox.Visibility==Visibility.Visible&&FilterBox.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        if(liveFiltering){liveFilterText=FilterBox.Text;ApplyFilter();UpdateFooter();return;}
        PathBox_Changed(s,e);
    }
    // BROWSE-10: the address field's temporary live filter. It narrows the rows already listed
    // (hidden-file policy and background rereads keep applying) and never runs the recursive search.
    bool liveFiltering;string liveFilterText="";
    public bool LiveFiltering=>liveFiltering;
    bool CanLiveFilter=>!SpaceAnalyzing&&!InSearch&&Dir!=ThisPC&&Dir!="";
    public void StartLiveFilter()
    {
        if(!CanLiveFilter){Error?.Invoke("The live filter narrows a folder listing. Leave search, This PC or space analysis first.");return;}
        liveFiltering=true;Suggest.IsOpen=false;FilterChip.Visibility=Visibility.Visible;
        FilterBox.Visibility=Visibility.Visible;Crumbs.Visibility=Visibility.Hidden;
        FilterHint.Text="Filter this folder: name, tag:, rating: or comment:";
        if(FilterBox.Text!=liveFilterText)FilterBox.Text=liveFilterText;
        FilterHint.Visibility=FilterBox.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        FilterBox.Focus();FilterBox.SelectAll();
    }
    public void StopLiveFilter()
    {
        if(!liveFiltering)return;
        liveFilterText="";FilterBox.Text="";liveFiltering=false;FilterChip.Visibility=Visibility.Collapsed;
        ApplyFilter();UpdateFooter();EndEditPath();
        // the selection that stayed visible stays selected, and in sight
        if(List.SelectedItem is { } sel)Dispatcher.BeginInvoke(()=>List.ScrollIntoView(sel),DispatcherPriority.Loaded);
    }
    void FilterChip_Close(object s,RoutedEventArgs e){StopLiveFilter();FocusList();}
    void ApplyFilter()
    {
        if (view == null) return;
        var filter = liveFiltering ? LiveFilter.Parse(liveFilterText) : null;
        view.Filter = filter == null ? null : o => o is Entry { IsUp: true } || o is Entry e && filter.Matches(e);
    }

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

    static bool ResizingColumn => Mouse.Captured is System.Windows.Controls.Primitives.Thumb { TemplatedParent: GridViewColumnHeader };

    void FitName()
    {
        if(SpaceAnalyzing){if(spaceNameColumn!=null)spaceNameColumn.Width=Math.Max(170,List.ActualWidth-365);return;}
        // gutter: a strip of empty space kept right of the last column, to click on (see RowAt)
        if (Settings.ColumnWidths.ContainsKey("Name")) return; // dragged by the user: theirs, not the pane's
        const double scrollbar = 14, padding = 14;
        double gutter = 110;
        if(List.View is not GridView current)return;
        var others = current.Columns.Where(c => c != NameColumn).Sum(c => double.IsNaN(c.Width) ? c.ActualWidth : c.Width);
        NameColumn.Width = Math.Max(Dir==ThisPC?260:120, List.ActualWidth - others - scrollbar - padding - gutter);
    }

    // ---- View modes (FilePilot-style): Details, List, and M/L/XL icons with shell thumbnails ----
    public enum ViewMode { Details, List, IconsM, IconsL, IconsXL }
    static readonly (ViewMode mode, string name, string glyph, int size)[] Modes =
    {
        (ViewMode.IconsXL, "Extra large icons", "\uE7F4", 192), (ViewMode.IconsL, "Large icons", "\uE770", 112),
        (ViewMode.IconsM, "Medium icons", "\uE770", 64), (ViewMode.List, "List", "\uEA37", 0), (ViewMode.Details, "Details", "\uE700", 0),
    };
    ViewBase details;
    public ViewMode Mode { get; private set; } = ViewMode.Details;

    /// In Details, a thin line down the list where the Name column ends: right of it, a press on any row starts a
    /// selection rectangle instead of picking up the file (Drag_Down), and the line shows where that begins.
    void PlaceNameEdge()
    {
        bool show = Mode == ViewMode.Details&&!SpaceAnalyzing;
        NameEdge.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        // the same boundary Drag_Down tests, mapped through the list's text-size scale like the marquee
        Canvas.SetLeft(NameEdge, List.TransformToVisual(MarqueeLayer).Transform(new Point(NameColumn.ActualWidth - ScrollX, 0)).X);
        NameEdge.Height = MarqueeLayer.ActualHeight;
    }

    public void SetView(ViewMode mode)
    {
        if(SpaceAnalyzing){AfterSpace(()=>SetView(mode));return;}
        Mode = mode;
        PlaceNameEdge();
        var m = Modes.First(x => x.mode == mode);
        ShowViewChoice();
        RememberMode(mode);
        var sel = List.SelectedItem;
        // Template, item style and panel are three separate changes, and the list would rebuild its
        // containers after each one. Detached from its items it rebuilds once, when they come back.
        var source = List.ItemsSource;
        List.ItemsSource = null;
        ApplyGrouping(); // Details only: the icon views' own panel can't hold groups
        if (mode == ViewMode.Details)
        {
            List.View = details;
            List.ClearValue(ItemsControl.ItemTemplateProperty);
            List.ClearValue(ItemsControl.ItemsPanelProperty);
            List.ClearValue(ItemsControl.ItemContainerStyleProperty);
            ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Auto); // columns wider than the pane scroll sideways
            Dispatcher.BeginInvoke(HideScrollCorner, DispatcherPriority.Loaded); // once the Details template is in
        }
        else
        {
            List.View = null;
            bool list = mode == ViewMode.List;
            List.Tag = (double)m.size;
            List.ItemTemplate = (DataTemplate)FindResource(list ? "ListCell" : "TileCell");
            // No Width on the tiles: the panel arranges each at TileWidth, which less TileItem's 2 px margin is the
            // size + 28 they had, and the size can then change while zooming without the list being rebuilt.
            List.ItemContainerStyle = (Style)FindResource(list ? "ListViewItem.Plain" : "TileItem");
            if (!list) iconSize = iconTarget = m.size;
            // List flows top→bottom then sideways; icons wrap left→right then down. The panel only
            // builds the tiles on screen — a WrapPanel built all 5 000 of them and froze the window.
            var panel = new FrameworkElementFactory(typeof(TileVirtualizer));
            panel.SetValue(TileVirtualizer.OrientationProperty, list ? Orientation.Vertical : Orientation.Horizontal);
            panel.SetValue(TileVirtualizer.TileWidthProperty, list ? 246.0 : m.size + 32.0);
            panel.SetValue(TileVirtualizer.TileHeightProperty, list ? 24.0 : m.size + 62.0);
            List.ItemsPanel = new ItemsPanelTemplate(panel);
            ScrollViewer.SetHorizontalScrollBarVisibility(List, list ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(List, list ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
            StartThumbs();
        }
        if (mode == ViewMode.Details) ScrollViewer.SetVerticalScrollBarVisibility(List, ScrollBarVisibility.Auto);
        List.ItemsSource = source;
        List.SelectedItem = sel;
        if (sel != null) List.ScrollIntoView(sel);
        FadeInList(); // the rows come back in one go; the fade covers the reflow
    }

    // Windows' Details template draws two white 1 px lines in the square where both scroll bars meet: a bright
    // corner mark on a dark list, now that wide columns scroll sideways.
    void HideScrollCorner()
    {
        static void Walk(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is System.Windows.Shapes.Rectangle { Fill: SolidColorBrush { Color: var col } } r && col == Colors.White) r.Fill = Brushes.Transparent;
                else if (c is not ScrollContentPresenter) Walk(c); // not into the rows
            }
        }
        if (FindScroller(List) is { } sv) Walk(sv);
    }

    // Details ← List ← M ← L ← XL: the same five modes as Ctrl+Shift+1…5, from smallest to largest.
    static readonly ViewMode[] ZoomOrder = { ViewMode.Details, ViewMode.List, ViewMode.IconsM, ViewMode.IconsL, ViewMode.IconsXL };

    // 1.0.53: in the icon views Ctrl+wheel resizes the icons in steps of 16 px, from 48 to 256, gliding to each new
    // size at the screen's rate with the tiles resized in place, so every step shows. Below the smallest icons it
    // steps on to List and Details; those changes rebuild the list, so they come one per notch, 160 ms apart,
    // instead of a fast spin adding up and jumping from one end to the other.
    const double IconMin = 48, IconMax = 256, IconStep = 16;
    double iconSize = 64, iconTarget = 64;
    int zoomSteps;
    DispatcherTimer zoomTimer;
    bool zoomGliding;

    public void Zoom(int step)
    {
        if (Mode is ViewMode.IconsM or ViewMode.IconsL or ViewMode.IconsXL && zoomSteps == 0
            && (step > 0 || iconTarget > IconMin))
        {
            iconTarget = Math.Clamp(iconTarget + step * IconStep, IconMin, IconMax);
            if (!zoomGliding) { zoomGliding = true; CompositionTarget.Rendering += Glide; }
            return;
        }
        zoomSteps += step;
        zoomTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        if (zoomTimer.Tag == null)
        {
            zoomTimer.Tag = "hooked";
            zoomTimer.Tick += (_, _) =>
            {
                int one = Math.Sign(zoomSteps);
                zoomSteps -= one;
                int next = Math.Clamp(Array.IndexOf(ZoomOrder, Mode) + one, 0, ZoomOrder.Length - 1);
                if (ZoomOrder[next] != Mode) SetView(ZoomOrder[next]);
                else zoomSteps = 0;
                // once in the icons, the rest of the spin resizes them
                if (zoomSteps != 0 && Mode is ViewMode.IconsM) { int rest = zoomSteps; zoomSteps = 0; Zoom(rest); }
                if (zoomSteps == 0) zoomTimer.Stop();
            };
        }
        if (!zoomTimer.IsEnabled) zoomTimer.Start();
    }

    void Glide(object s, EventArgs e)
    {
        double diff = iconTarget - iconSize;
        iconSize = Math.Abs(diff) < 0.5 ? iconTarget : iconSize + diff * 0.3;
        ApplyIconSize();
        if (iconSize != iconTarget) return;
        CompositionTarget.Rendering -= Glide;
        zoomGliding = false;
        // the nearest of the three icon views, for the View button, the menus and the next start
        var mode = iconSize < 88 ? ViewMode.IconsM : iconSize < 152 ? ViewMode.IconsL : ViewMode.IconsXL;
        if (mode != Mode)
        {
            Mode = mode;
            var m = Modes.First(x => x.mode == mode);
            ShowViewChoice();
            RememberMode(mode);
        }
        StartThumbs(); // a bigger size may want the larger thumbnails; ones already big enough are kept
    }

    void ApplyIconSize()
    {
        List.Tag = iconSize;
        if (FindPanel(List) is { } panel)
        {
            panel.TileWidth = iconSize + 32;
            panel.TileHeight = iconSize + 62;
        }
        static TileVirtualizer FindPanel(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if ((c as TileVirtualizer ?? FindPanel(c)) is { } p) return p;
            }
            return null;
        }
    }

    /// The five view modes, largest first, for the Windows menu's View submenu.
    public List<(string Text, bool On, Action Run)> ViewChoices() => Modes.Select(m => (m.name, m.mode == Mode, (Action)(() => SetView(m.mode)))).ToList();

    void ViewButton_Click(object s, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ViewButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var item in ViewMenuItems()) menu.Items.Add(item);
        menu.IsOpen = true;
    }

    /// The five view modes, largest first, shared by the View button and the right-click menu's View submenu.
    public IEnumerable<Control> ViewMenuItems()
    {
        foreach (var item in ViewModeItems()) yield return item;
        yield return new Separator();
        var filter = new MenuItem { Header = liveFiltering ? "Stop filtering" : "Filter…", InputGestureText = "Ctrl+Shift+F", IsEnabled = liveFiltering || CanLiveFilter,
            Icon = new TextBlock { Text = "\uE71C", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 } };
        filter.Click += (_, _) => { if (liveFiltering) StopLiveFilter(); else StartLiveFilter(); };
        yield return filter;
        yield return FolderViewMenu();
        {
            var nest = new MenuItem { Header = "Expandable folders", IsCheckable = true, IsChecked = nesting, IsEnabled = !SpaceAnalyzing,
                ToolTip = "Details: open a folder's members below its row (Right opens, Left closes)",
                Icon = new TextBlock { Text = "\uE8B7", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 } };
            nest.Click += (_, _) => ToggleNesting();
            yield return nest;
            var flat = new MenuItem { Header = "Flat view", IsCheckable = true, IsChecked = FlatView, IsEnabled = FlatView || !InSearch && Dir != ThisPC && !IsVirtual(Dir),
                ToolTip = "Every file below this folder in one list, with its location",
                Icon = new TextBlock { Text = "\uE8FD", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 } };
            flat.Click += (_, _) => { if (FlatView) ClearFilter(); else ShowFlat(); };
            yield return flat;
        }
        {
            var term = new MenuItem { Header = "Terminal panel", InputGestureText = "Ctrl+Shift+`", IsCheckable = true, IsChecked = TerminalShown,
                Icon = new TextBlock { Text = "\uE756", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 } };
            term.Click += (_, _) => ToggleTerminal();
            yield return term;
        }
    }

    IEnumerable<MenuItem> ViewModeItems()
    {
        int n = 0;
        foreach (var m in Modes)
        {
            var mode = m.mode;
            var mi = new MenuItem
            {
                Header = m.name, InputGestureText = $"Ctrl+Shift+{Modes.Length - n++}",
                Icon = ExplorerIcons.Image(mode.ToString()),
                FontWeight = mode == Mode ? FontWeights.SemiBold : FontWeights.Normal,
            };
            mi.Click += (_, _) => SetView(mode);
            yield return mi;
        }
    }

    public string ViewModeName => Modes.First(x => x.mode == Mode).name;

    void ShowViewChoice()
    {
        ViewIcon.SetResourceReference(Image.SourceProperty,"CommandIcon."+Mode);
        ViewButton.ToolTip=$"View: {ViewModeName} (Ctrl+Shift+1…5)";
        System.Windows.Automation.AutomationProperties.SetName(ViewButton,"View: "+ViewModeName);
    }

    // Real Windows icons for Details/List rows (instead of outline glyphs). Plain files share one icon
    // per extension, so those are looked up once; exe/lnk/ico and folders carry their own.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ImageSource> IconByExt = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> OwnIcon = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".lnk", ".ico", ".url", ".cur", ".ani", ".msc", ".appref-ms" };
    CancellationTokenSource icons;
#if DEBUG
    internal Task IconsCompletionForVerification = Task.CompletedTask;
    internal readonly List<Task> IconTasksForVerification = new();
#endif
    /// stale: rows whose file was rewritten, asked again although they have an icon
    void StartIcons(ICollection<Entry> stale = null)
    {
        icons?.Cancel();
        var cts = icons = new CancellationTokenSource();
        var todo = AssetEntries().Where(e => !e.IsUp).Take(5000).ToList();
        var t = new Thread(() =>
        {
            var ui = new UiBatch(Dispatcher);
            try { Fetch(); } finally { ui.Flush(); }
            void Fetch()
            {
            foreach (var e in todo)
            {
                if (cts.IsCancellationRequested) return;
                if (!e.RestrictionChecked)
                {
                    string reason = ReadOnlyIcons.Reason(e);
                    ui.Add(() => { if (!cts.IsCancellationRequested) { e.ReadOnlyReason = reason; e.RestrictionChecked = true; } });
                }
                if (e.SmallIcon != null && stale?.Contains(e) != true) continue; // kept from the last time this folder was shown
                var ext = System.IO.Path.GetExtension(e.Name);
                bool shared = !e.IsDir && !OwnIcon.Contains(ext);
                // a file's own icon is cached by its timestamp, so a rewritten one isn't served the old answer
                ImageSource img = shared && IconByExt.TryGetValue(ext, out var cached) ? cached : Thumbnails.Get(e.Path, 32, iconOnly: true, stamp: shared ? 0 : e.Modified.Ticks);
                if (img == null) continue;
                if (shared) IconByExt.TryAdd(ext, img);
                ui.Add(() => e.SmallIcon = img);
            }
            ui.Flush();
            FetchOverlays(todo, cts.Token, ui); // after all the icons: badges are per file, so slower
            }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
#if DEBUG
        IconsCompletionForVerification = Task.Run(t.Join);
        IconTasksForVerification.Add(IconsCompletionForVerification);
#endif
    }

    // Sync badges. The shell asks every overlay handler about every file (~4 ms each), so this runs
    // last, on the icon thread, and sets only what changed.
    void FetchOverlays(IEnumerable<Entry> todo, CancellationToken token, UiBatch ui = null)
    {
        var own = ui == null ? ui = new UiBatch(Dispatcher) : null;
        try
        {
            foreach (var e in todo)
            {
                if (token.IsCancellationRequested) return;
                var badge = Thumbnails.Overlay(e.Path);
                if (badge != e.Overlay) ui.Add(() => e.Overlay = badge);
            }
        }
        finally { own?.Flush(); }
    }

    // Results from a pane's icon/thumbnail/overlay thread reach the UI in small batches below input
    // priority, not one dispatcher operation per row at Normal priority (which outranks input).
    internal sealed class UiBatch(Dispatcher dispatcher, int size = 64)
    {
        readonly List<Action> pending = new();
        long last = Environment.TickCount64;
        public void Add(Action a)
        {
            pending.Add(a);
            if (pending.Count >= size || Environment.TickCount64 - last >= 40) Flush();
        }
        public void Flush()
        {
            last = Environment.TickCount64;
            if (pending.Count == 0) return;
            var batch = pending.ToArray(); pending.Clear();
            dispatcher.BeginInvoke(() => { foreach (var a in batch) a(); }, DispatcherPriority.Background);
        }
    }

    // The sync apps tell the shell when a file's status changes (SHChangeNotify); MainWindow passes
    // the path on. A burst during a sync is gathered and re-asked once.
    readonly HashSet<string> overlayQueue = new(StringComparer.OrdinalIgnoreCase);
    DispatcherTimer overlayTimer;

    public void OverlayChanged(string path)
    {
        bool whole = path.Equals(Dir, StringComparison.OrdinalIgnoreCase);
        if (!whole && !items.Any(e => e.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) return;
        overlayQueue.Add(whole ? "*" : path);
        if (overlayTimer == null)
        {
            overlayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            overlayTimer.Tick += (_, _) =>
            {
                overlayTimer.Stop();
                var todo = items.Where(e => overlayQueue.Contains("*") || overlayQueue.Contains(e.Path)).ToList();
                overlayQueue.Clear();
                foreach (var e in todo) Thumbnails.ForgetOverlay(e.Path); // the point of the notice is that it changed
                var token = (icons ??= new()).Token;
                var t = new Thread(() => FetchOverlays(todo, token)) { IsBackground = true };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            };
        }
        overlayTimer.Stop();
        overlayTimer.Start();
    }

    // Thumbnails load on one STA thread (shell thumbnail handlers expect STA), top of the list first.
    CancellationTokenSource thumbs;
    void StartThumbs()
    {
        thumbs?.Cancel();
        if (Mode is ViewMode.Details or ViewMode.List) return;
        var cts = thumbs = new CancellationTokenSource();
        // Two sizes only, not one per mode: zooming between L and XL then costs no new thumbnails, and
        // an image already fetched at a larger size is kept instead of being asked for again.
        int size = iconSize <= 96 ? 128 : 256;
        var todo = AssetEntries().Where(e => !e.IsUp).Take(3000).ToList();
        var t = new Thread(() =>
        {
            var ui = new UiBatch(Dispatcher, 8); // a thumbnail costs more to show than an icon
            try
            {
                foreach (var e in todo)
                {
                    if (cts.IsCancellationRequested) return;
                    if (e.Thumb != null && e.ThumbSize >= size) continue; // the one we have is big enough
                    var img = Thumbnails.Get(e.Path, size, stamp: e.Modified.Ticks);
                    if (img != null) ui.Add(() => { e.ThumbSize = size; e.Thumb = img; });
                }
            }
            finally { ui.Flush(); }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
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

    // ---- Drag & drop: between panes, and to/from Explorer (CF_HDROP). Explorer's rules: Ctrl copies, Shift moves, else same drive moves. ----
    Point dragStart;
    // Where the press was on the screen: a file drag starts only when the pointer itself moves. The preview
    // panel opening for the clicked file resizes the list, which moved the press point relative to the list
    // by more than the drag distance, so a single click started a drag onto the same folder.
    Point dragStartScreen;
    bool dragArmed;
    Entry keepSelection; // click on an already multi-selected row: keep the selection so it can be dragged

    public static Entry FindRow(DependencyObject d)
    {
        // a click on text lands on a Run, which isn't a Visual: step up through the logical tree there
        while (d != null && d is not ListViewItem) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return (d as ListViewItem)?.DataContext as Entry;
    }

    /// The row under a click, or null for empty space. In Details that includes the strip right of the last
    /// column, as in Explorer: a full folder still has somewhere to click (and right-click) for the folder
    /// itself, so a paste or a new folder lands there and not in a subfolder that happened to be selected.
    public Entry RowAt(DependencyObject source)
    {
        var row = FindRow(source);
        return row != null && Mode == ViewMode.Details && Mouse.GetPosition(List).X + ScrollX > ((GridView)List.View).Columns.Sum(c => c.ActualWidth) + 8 ? null : row;
    }

    /// How far the Details columns are scrolled sideways: pointer positions are in the list's own frame.
    double ScrollX => FindScroller(List)?.HorizontalOffset ?? 0;

    static bool InTextBox(object source)
    {
        var d = source as DependencyObject;
        while (d != null && d is not TextBox) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d != null;
    }

    void Drag_Down(object s, MouseButtonEventArgs e)
    {
        // A press inside the rename box belongs to the text, not to a file drag; anywhere else it ends the rename.
        renameTimer.Stop(); renameCandidate = null; // a second press means a double-click (open) or something else
        if (InTextBox(e.OriginalSource)) { dragArmed = false; keepSelection = null; return; }
        CommitRename();
        var row = RowAt(e.OriginalSource as DependencyObject);
        dragArmed = row is { IsUp: false } && e.ClickCount == 1; // the second press of a double-click opens
        dragStart = e.GetPosition(List);
        dragStartScreen = List.PointToScreen(dragStart);
        keepSelection = null; deselectOnUp = null;
        // A press on empty space (not a row, scrollbar or column header) may become a selection rectangle.
        // In Details, so may a press on a row outside its Name column, as in Explorer — a full folder
        // has no empty space. Shift keeps its usual range selection.
        bool otherColumn = row != null && Mode == ViewMode.Details && dragStart.X + ScrollX > NameColumn.ActualWidth && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (otherColumn && e.ClickCount == 2) { List.SelectedItem = row; OpenSelected(); e.Handled = true; return; }
        marqueeArmed = (row == null || otherColumn) && !OnChrome(e.OriginalSource as DependencyObject);
        if (marqueeArmed)
        {
            marqueeRow = otherColumn ? row : null;
            ArmMarquee();
            dragArmed = false;
            FocusKeepingRow();
            e.Handled = true; // selection is ours from here: on release (a click) or while dragging (a rectangle)
            return;
        }
        // A slow second click on the name of the one selected file renames it, as in Explorer: armed here,
        // started after the double-click time on release (a double-click opens instead). Not the click that
        // brought the window or this pane forward, and not a click that selected the row.
        if (row is { IsUp: false } && e.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.None && List.SelectedItems.Count == 1
            && List.SelectedItem == row && isActivePane && Environment.TickCount64 - Math.Max(WindowActivatedAt, paneActivatedAt) > 500)
            renameCandidate = row;
        if (row != null && e.ClickCount == 1 && List.SelectedItems.Count > 1 && List.SelectedItems.Contains(row) && Keyboard.Modifiers == ModifierKeys.None)
        {
            keepSelection = row;
            e.Handled = true;
            List.Focus();
        }
        // Ctrl+press is ours, not the row's. The list dropped a selected row from the selection on the press, so a
        // Ctrl+drag (copy) left without it, or with nothing at all; Explorer drops it on release, if it wasn't a
        // drag. And after the row had handled a Ctrl+press itself, Windows refused the drag that followed ("a drag
        // operation is already in progress"), which crashed 1.0.36.
        if (row is { IsUp: false } && e.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (List.SelectedItems.Contains(row)) deselectOnUp = row;
            else List.SelectedItems.Add(row);
            e.Handled = true;
            if ((List.ItemContainerGenerator.ContainerFromItem(row) as UIElement)?.Focus() != true) List.Focus();
        }
    }

    Entry deselectOnUp;
    Entry renameCandidate;
    public static long WindowActivatedAt; // MainWindow sets it: the click that activates the window doesn't rename
    bool isActivePane; long paneActivatedAt;
    DispatcherTimer renameTimer;

    void ClickRename()
    {
        renameTimer.Stop();
        var row = renameCandidate;
        renameCandidate = null;
        // still the one selected row, still focused (the window wasn't left, no menu opened), not dragged
        if (row != null && renamingEntry == null && List.SelectedItems.Count == 1 && List.SelectedItem == row && List.IsKeyboardFocusWithin)
            BeginRename();
    }

    void Drag_Up(object s, MouseButtonEventArgs e)
    {
        if (keepSelection != null) { List.SelectedItem = keepSelection; keepSelection = null; } // it was a plain click after all
        if (deselectOnUp != null) { List.SelectedItems.Remove(deselectOnUp); deselectOnUp = null; }
        if (renameCandidate != null) renameTimer.Start();
        dragArmed = false;
        if (marqueeArmed)
        {
            if (Marquee.Visibility != Visibility.Visible) // a click, not a drag
            {
                bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
                if (marqueeRow != null && ctrl) { if (List.SelectedItems.Contains(marqueeRow)) List.SelectedItems.Remove(marqueeRow); else List.SelectedItems.Add(marqueeRow); }
                else if (marqueeRow != null) List.SelectedItem = marqueeRow;
                else if (!ctrl) SetSelection(_ => false); // empty space clears the selection, as in Explorer
            }
            marqueeArmed = false;
            Marquee.Visibility = Visibility.Collapsed;
            EdgeScroll(false);
            List.ReleaseMouseCapture();
            UpdateFooter();
            StatsChanged?.Invoke();
        }
    }

    // ---- drag to select: a rectangle from empty space; Ctrl adds to the selection ----
    bool marqueeArmed;
    Entry marqueeRow; // the row pressed outside its Name column, selected if it turns out to be a click
    HashSet<Entry> marqueeBase = new();
    // The rectangle lives in the content, not on the screen: its start is where the press was before any scrolling,
    // and every row seen under it keeps its place there. Before 1.0.54 it was redrawn from the screen alone, so a wheel
    // or a scroll during the drag dropped the rows scrolled away from the selection (Rico, 1.0.53).
    Point marqueeFrom;
    Dictionary<Entry, Rect> marqueeSeen = new();

    Vector ScrollOffset => FindScroller(List) is { } sv ? new Vector(sv.HorizontalOffset, sv.VerticalOffset) : default;

    void ArmMarquee()
    {
        marqueeBase = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? List.SelectedItems.Cast<Entry>().ToHashSet() : new();
        marqueeFrom = dragStart + ScrollOffset;
        marqueeSeen.Clear();
        if (FindScroller(List) is { } sv && sv.Template.FindName("PART_ScrollContentPresenter", sv) is UIElement rows && hookedRows.Add(rows))
            rows.AddHandler(RequestBringIntoViewEvent, new RequestBringIntoViewEventHandler((_, e) => { if (Marqueeing) e.Handled = true; }));
    }
    readonly HashSet<UIElement> hookedRows = new(); // each view mode's scroller, hooked once

    bool Marqueeing => Marquee.Visibility == Visibility.Visible
        && (marqueeArmed && Mouse.LeftButton == MouseButtonState.Pressed || rightArmed && Mouse.RightButton == MouseButtonState.Pressed);

    static bool OnChrome(DependencyObject d)
    {
        while (d != null && d is not ListView)
        {
            if (d is System.Windows.Controls.Primitives.ScrollBar or GridViewColumnHeader) return true;
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    void MarqueeMove(MouseEventArgs e) => MarqueeMove(e.GetPosition(List));

    void MarqueeMove(Point p)
    {
        var offset = ScrollOffset;
        var d = p + offset - marqueeFrom;
        if (Marquee.Visibility != Visibility.Visible)
        {
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            Marquee.Visibility = Visibility.Visible;
            List.CaptureMouse(); // keep getting moves when the pointer leaves the list
        }
        MarqueeEdge(p);
        var area = new Rect(marqueeFrom, p + offset); // in the content
        var rect = new Rect(area.TopLeft - offset, area.Size); // on screen
        // drawn within the rows: not over the column headers above them or the scrollbar below (Rico, 1.0.61)
        rect.Intersect(FindScroller(List)?.Template.FindName("PART_ScrollContentPresenter", FindScroller(List)) is FrameworkElement rows
            ? rows.TransformToAncestor(List).TransformBounds(new Rect(rows.RenderSize)) : new Rect(0, 0, List.ActualWidth, List.ActualHeight));
        if (rect.IsEmpty) return;
        // Drawn in the overlay's coordinates, not the list's: the list has its own size (Settings → Text
        // size → File list), and at 125% the rectangle was drawn at 80% of where the pointer was.
        var drawn = List.TransformToVisual(MarqueeLayer).TransformBounds(rect);
        Canvas.SetLeft(Marquee, drawn.X); Canvas.SetTop(Marquee, drawn.Y);
        Marquee.Width = drawn.Width; Marquee.Height = drawn.Height;

        // Only rows on screen have containers (the list is virtualized): each one seen is remembered where it sits in the
        // content, so it stays in (or out) once scrolled away. Rows never on screen keep their state.
        foreach (Entry item in view)
        {
            if (item.IsUp || List.ItemContainerGenerator.ContainerFromItem(item) is not ListViewItem c || !c.IsVisible) continue;
            var bounds = c.TransformToAncestor(List).TransformBounds(new Rect(c.RenderSize));
            bounds.Offset(offset);
            marqueeSeen[item] = bounds;
        }
        var want = new HashSet<Entry>(marqueeBase);
        foreach (var (item, bounds) in marqueeSeen) if (bounds.IntersectsWith(area)) want.Add(item);
        bulkSelect = true;
        try
        {
            foreach (var x in List.SelectedItems.Cast<Entry>().Where(x => !want.Contains(x)).ToList()) List.SelectedItems.Remove(x);
            var have = List.SelectedItems.Cast<Entry>().ToHashSet();
            foreach (var x in want) if (!have.Contains(x)) List.SelectedItems.Add(x);
        }
        finally { bulkSelect = false; }
        UpdateFooter();
    }

    // ---- right-button rectangle: selects, and letting go opens the menu for the selection, as in many file
    // managers. A right-click that doesn't move is left alone: the row selects itself and the menu opens as always.
    bool rightArmed;

    void RightDrag_Down(object s, MouseButtonEventArgs e)
    {
        rightArmed = !marqueeArmed && !InTextBox(e.OriginalSource) && !OnChrome(e.OriginalSource as DependencyObject);
        if (!rightArmed) return;
        dragStart = e.GetPosition(List);
        ArmMarquee();
    }

    void RightDrag_Up(object s, MouseButtonEventArgs e)
    {
        if (!rightArmed) return;
        rightArmed = false;
        if (Marquee.Visibility != Visibility.Visible) return; // a plain right-click
        Marquee.Visibility = Visibility.Collapsed;
        EdgeScroll(false);
        List.ReleaseMouseCapture();
        UpdateFooter();
        StatsChanged?.Invoke();
        // the usual menu would be for the spot under the pointer (empty space = the folder, clearing the selection)
        e.Handled = true;
        RightDragSelected?.Invoke();
    }

    void Drag_Move(object s, MouseEventArgs e)
    {
        // Handled: the list holds the mouse for the rectangle, and ListBox's own drag-select would otherwise run as well,
        // scrolling and selecting a range from its anchor when the pointer is outside it, so the count jumped back and
        // forth (50 → 100 → 50) and the rows flickered (Rico, 1.0.61)
        if (rightArmed && e.RightButton == MouseButtonState.Pressed) { MarqueeMove(e); e.Handled = Marquee.Visibility == Visibility.Visible; return; }
        if (marqueeArmed && e.LeftButton == MouseButtonState.Pressed) { MarqueeMove(e); e.Handled = Marquee.Visibility == Visibility.Visible; return; }
        if (!dragArmed || renamingEntry != null || e.LeftButton != MouseButtonState.Pressed) return;
        var dpi = VisualTreeHelper.GetDpi(List);
        var d = List.PointToScreen(e.GetPosition(List)) - dragStartScreen;
        if (Math.Abs(d.X) / dpi.DpiScaleX < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) / dpi.DpiScaleY < SystemParameters.MinimumVerticalDragDistance) return;
        dragArmed = false; keepSelection = null; deselectOnUp = null; renameCandidate = null;
        if(Selected.Count==0||IsRemoteFolder)return; // BROWSE-09: remote rows go by Copy/Move to the other pane
        var data=CreateDragData();
        // Windows can refuse to start a drag ("a drag operation is already in progress"): 1.0.36 died of it
        // once in testing. Then there is simply no drag, as if the mouse hadn't moved far enough.
        // out of an archive it is a copy, whatever the drive: the card says Copied, and the ZIP keeps its files
        var outcome = DragDropEffects.None;
        try { outcome = DragDrop.DoDragDrop(List, data, ArchiveRoot != null ? DragDropEffects.Copy : DragDropEffects.Copy | DragDropEffects.Move); }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            _ = ex;
#if DEBUG
            VerificationDragFailure?.Invoke(ex);
#endif
        }
        finally
        {
            try { CompleteDrag(outcome); }
            catch (IOException ex) { Error?.Invoke("Could not release cancelled archive drag: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Error?.Invoke("Could not release cancelled archive drag: " + ex.Message); }
            WheelWhileDragging(null); ScrollAtEdge(null); // however the drag ended
#if DEBUG
            VerificationDragEnded?.Invoke();
#endif
        }
    }

    // Drop on a folder row, or on a shortcut to a folder → into that folder; anywhere else → the folder this pane shows.
    string DropTarget(DragEventArgs e) => FindRow(e.OriginalSource as DependencyObject)?.FolderTarget ?? Dir;

    void Drop_Over(object s, DragEventArgs e)
    {
        // DragOver only: Drop_Drop runs this too, after it has ended both
        if (s == List && e.RoutedEvent == DragOverEvent) { WheelWhileDragging(this); ScrollAtEdge(e); }
        // onto a drive's row it goes into the drive; onto This PC itself, nowhere
        e.Effects = FileDropEffects(e, DropTarget(e));
        // the folder it would go into lights up, in a colour apart from the selection's
        var row = FindRow(e.OriginalSource as DependencyObject);
        ShowDropRow(e.Effects != DragDropEffects.None && row?.FolderTarget != null ? row : null);
        e.Handled = true;
    }

    /// What a drop of files into `into` does: nothing onto This PC itself; into an archive a copy when it can change.
    DragDropEffects FileDropEffects(DragEventArgs e, string into) =>
        into != ThisPC ? ArchiveOf(into) is { } a ? (DropTargetResolved(into) && Archive.CanChange(a.Archive) && ArchiveDragData.HasFiles(e.Data) ? DragDropEffects.Copy : DragDropEffects.None)
            : DropEffects(e, into) : DragDropEffects.None;

    /// What a drop of this drag into `target` would do.
    static DragDropEffects DropEffects(DragEventArgs e, string target)
    {
        var effects = DragDropEffects.None;
        // As in Explorer: Ctrl copies, Shift moves, and without either a drop on the same drive moves and
        // on another drive copies — only as far as the source allows (some offer Copy alone).
        if (ArchiveDragData.Files(e.Data) is { Length: > 0 } files)
        {
            bool sameDrive = string.Equals(System.IO.Path.GetPathRoot(files[0]), System.IO.Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase);
            var want = e.KeyStates.HasFlag(DragDropKeyStates.ControlKey) ? DragDropEffects.Copy
                : e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey) || sameDrive ? DragDropEffects.Move
                : DragDropEffects.Copy;
            effects = e.AllowedEffects.HasFlag(want) ? want : e.AllowedEffects & (DragDropEffects.Copy | DragDropEffects.Move);
            // no dropping a folder onto itself, nor into the folder it's already in — except Ctrl+drop (a copy),
            // which duplicates there as in Explorer ("name - Copy.ext")
            bool duplicate = effects == DragDropEffects.Copy && e.KeyStates.HasFlag(DragDropKeyStates.ControlKey);
            // compared without a trailing separator: a folder target of "E:\a\b\" is the folder of "E:\a\b\f.mp4"
            string into = System.IO.Path.TrimEndingDirectorySeparator(target);
            if (files.Any(f => System.IO.Path.TrimEndingDirectorySeparator(f).Equals(into, StringComparison.OrdinalIgnoreCase)
                            || !duplicate && System.IO.Path.GetDirectoryName(System.IO.Path.TrimEndingDirectorySeparator(f))?.Equals(into, StringComparison.OrdinalIgnoreCase) == true))
                effects = DragDropEffects.None;
        }
        return effects;
    }

    Entry dropRow;
    void ShowDropRow(Entry row)
    {
        if (dropRow == row) return;
        if (dropRow != null) dropRow.DropHover = false;
        dropRow = row;
        if (row != null) row.DropHover = true;
    }

    void Drop_Drop(object s, DragEventArgs e)
    {
        WheelWhileDragging(null);
        ScrollAtEdge(null);
        if (ArchiveDragData.Files(e.Data) is not { Length: > 0 } files) return;
        Drop_Over(s, e);
        ShowDropRow(null);
        if (e.Effects == DragDropEffects.None) return;
        FilesDropped?.Invoke(files.ToList(), DropTarget(e), e.Effects == DragDropEffects.Move);
        // Report Copy back to the source even for a move: Ferry does the move itself, and a source
        // like Explorer that sees Move might delete the originals while Ferry is still copying.
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    // ---- the wheel while a drag is over the list: Windows' drag loop takes the mouse and swallows the wheel (3 notches
    // scrolled 0 rows in 1.0.41), files from Explorer as much as our own. A low-level mouse hook, set only while a drag
    // is over a list and removed when it leaves, drops or ends, hands each notch over the list to its scroller, the way
    // a wheel scrolls it normally (rows in Details, columns in List, tiles in Icons). Wheel turns elsewhere pass by.
    static IntPtr wheelHook;
    static PaneView wheelPane;
    static readonly LowLevelMouseProc WheelProc = OnWheel; // kept alive for as long as Windows may call it

    static void WheelWhileDragging(PaneView pane)
    {
        wheelPane = pane;
        if (pane != null && wheelHook == IntPtr.Zero) wheelHook = SetWindowsHookEx(WH_MOUSE_LL, WheelProc, GetModuleHandle(null), 0);
        else if (pane == null && wheelHook != IntPtr.Zero) { UnhookWindowsHookEx(wheelHook); wheelHook = IntPtr.Zero; }
    }

    static IntPtr OnWheel(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && message == WM_MOUSEWHEEL && wheelPane is { } pane && FindScroller(pane.List) is { } scroller)
        {
            var hook = System.Runtime.InteropServices.Marshal.PtrToStructure<MouseHookData>(data);
            var at = pane.List.PointFromScreen(new Point(hook.X, hook.Y));
            if (at.X >= 0 && at.Y >= 0 && at.X < pane.List.ActualWidth && at.Y < pane.List.ActualHeight)
            {
                scroller.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, (short)(hook.MouseData >> 16)) { RoutedEvent = MouseWheelEvent });
                return 1; // scrolled here, not also by whatever window has the focus
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    // ---- a drag held near the top or bottom of the list scrolls it, faster the closer to the edge, as in Explorer.
    // Windows' drag loop still renders frames, so a step a frame keeps it going while the pointer rests. It moves by the
    // time since the last frame: a 16 ms timer ticked every 16 or 31 ms and scrolled in uneven jerks (35 steps a second). ----
    double edgeSpeed; // pixels a second, negative = up
    bool edging;
    TimeSpan edgeFrame;
    // Windows sends DragOver when the pointer or a key changes, not while the pointer rests, so as the rows scroll
    // under a resting pointer the folder lit as the drop target is picked again each frame from where the pointer
    // was; it used to stay on the row under the pointer when the scrolling began and travel away with it (1.0.48)
    DragEventArgs edgeDrag;
    Point edgeAt;

    void ScrollAtEdge(DragEventArgs e) // null: the drag left the list, dropped or ended
    {
        edgeSpeed = 0;
        edgeDrag = e;
        if (e != null) edgeAt = e.GetPosition(List);
        // measured on the rows' area: the column header above it and the scrollbar below count as the edge too
        if (e != null && FindScroller(List) is { } sv && sv.Template.FindName("PART_ScrollContentPresenter", sv) is FrameworkElement rows)
        {
            double y = e.GetPosition(rows).Y, h = rows.ActualHeight, zone = Math.Min(48, h / 4);
            if (y < zone) edgeSpeed = -1250 * Math.Min(1, (zone - y) / zone);
            else if (y > h - zone) edgeSpeed = 1250 * Math.Min(1, (y - h + zone) / zone);
        }
        EdgeScroll(edgeSpeed != 0);
    }

    // Past the top or bottom of the rows during a rectangle, the list scrolls toward the pointer, faster the further out.
    // ponytail: up and down only; List view (which scrolls sideways) doesn't scroll at its sides.
    void MarqueeEdge(Point p)
    {
        edgeSpeed = 0;
        edgeDrag = null;
        if (FindScroller(List) is { } sv && sv.Template.FindName("PART_ScrollContentPresenter", sv) is FrameworkElement rows)
        {
            double y = List.TranslatePoint(p, rows).Y, h = rows.ActualHeight;
            if (y < 0) edgeSpeed = -Math.Min(2500, 300 + 12 * -y);
            else if (y > h) edgeSpeed = Math.Min(2500, 300 + 12 * (y - h));
        }
        EdgeScroll(edgeSpeed != 0);
    }

    void EdgeScroll(bool on)
    {
        if (on == edging) return;
        edging = on;
        if (on) { edgeFrame = TimeSpan.Zero; CompositionTarget.Rendering += EdgeStep; }
        else CompositionTarget.Rendering -= EdgeStep;
    }

    void EdgeStep(object s, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        double dt = edgeFrame == TimeSpan.Zero ? 1 / 60.0 : (now - edgeFrame).TotalSeconds;
        if (dt <= 0) return; // raised twice for one frame
        edgeFrame = now;
        if (FindScroller(List) is not { } sv) return;
        sv.ScrollToVerticalOffset(sv.VerticalOffset + edgeSpeed * Math.Min(dt, 0.1));
        if (edgeDrag == null) return;
        List.UpdateLayout(); // the rows where this frame draws them (the layout pass this frame would run anyway)
        var row = FindRow(List.InputHitTest(edgeAt) as DependencyObject);
        ShowDropRow(row?.FolderTarget is { } into && DropEffects(edgeDrag, into) != DragDropEffects.None ? row : null);
    }

    // ---- smooth wheel (Settings): each notch moves a target, and the list eases toward it frame by frame ----
    ScrollViewer gliding;
    double glideTo, glideAt; // where the wheel wants the list; where the last frame put it
    TimeSpan glideFrame;

    void Glide(ScrollViewer sv, double by)
    {
        // notches during a glide add to its target, so a fast spin goes further instead of starting over
        if (gliding != sv)
        {
            if (gliding == null) CompositionTarget.Rendering += GlideStep;
            gliding = sv; glideTo = glideAt = sv.VerticalOffset; glideFrame = TimeSpan.Zero;
        }
        glideTo = Math.Clamp(glideTo + by, 0, sv.ScrollableHeight);
    }

    void GlideStep(object s, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        double dt = glideFrame == TimeSpan.Zero ? 1 / 60.0 : (now - glideFrame).TotalSeconds;
        glideFrame = now;
        var sv = gliding;
        // anything else that scrolled it meanwhile (scrollbar, keys, a new folder) wins; so does a target reached
        if (Math.Abs(sv.VerticalOffset - glideAt) > 1 || Math.Abs(glideTo - sv.VerticalOffset) < 0.5)
        {
            CompositionTarget.Rendering -= GlideStep;
            gliding = null;
            return;
        }
        // about 85% of the way in 0.1 s, whatever the screen's refresh rate
        double left = glideTo - sv.VerticalOffset, next = glideTo - left * Math.Exp(-dt / 0.05);
        if (Math.Abs(glideTo - next) < 0.5) next = glideTo;
        sv.ScrollToVerticalOffset(next);
        glideAt = next;
    }

    // ---- middle-click autoscroll (Settings): the list scrolls toward the pointer, faster the further it is from where the
    // click was, every frame, until a click or a key. The pointer is read from Windows each frame: with no button held,
    // the window gets no moves once the pointer is outside it. ----
    bool autoscrolling, autoscrollHeld, autoscrollMoved;
    MouseButton? swallowUp;
    Point autoscrollFrom;
    TimeSpan autoscrollFrame;
    ScrollViewer autoscroller;
    bool autoscrollUpDown, autoscrollSides;
    Window autoscrollWindow;
    const double AutoscrollDeadZone = 12;

    /// False when there is nowhere to scroll.
    bool StartAutoscroll(Point at)
    {
        if (FindScroller(List) is not { } sv) return false;
        autoscrollUpDown = sv.ScrollableHeight > 0;
        autoscrollSides = Settings.AutoscrollSideways && sv.ScrollableWidth > 0;
        if (!autoscrollUpDown && !autoscrollSides) return false;
        autoscroller = sv;
        autoscrolling = autoscrollHeld = true;
        autoscrollMoved = false;
        autoscrollFrom = at;
        autoscrollFrame = TimeSpan.Zero;
        AutoscrollUpDown.Visibility = autoscrollUpDown ? Visibility.Visible : Visibility.Collapsed;
        AutoscrollSides.Visibility = autoscrollSides ? Visibility.Visible : Visibility.Collapsed;
        var mark = List.TransformToVisual(MarqueeLayer).Transform(at);
        Canvas.SetLeft(AutoscrollMark, mark.X - AutoscrollMark.Width / 2);
        Canvas.SetTop(AutoscrollMark, mark.Y - AutoscrollMark.Height / 2);
        AutoscrollMark.Visibility = Visibility.Visible;
        Mouse.OverrideCursor = AutoscrollCursor(0, 0);
        CaptureMouse(); // every click comes to the pane, so one anywhere in the window ends it
        autoscrollWindow = Window.GetWindow(this);
        if (autoscrollWindow != null) autoscrollWindow.Deactivated += AutoscrollDeactivated;
        CompositionTarget.Rendering += AutoscrollStep;
        return true;
    }

    void AutoscrollDeactivated(object s, EventArgs e) => StopAutoscroll();

    void StopAutoscroll()
    {
        if (!autoscrolling) return;
        autoscrolling = autoscrollHeld = false;
        CompositionTarget.Rendering -= AutoscrollStep;
        if (autoscrollWindow != null) autoscrollWindow.Deactivated -= AutoscrollDeactivated;
        autoscrollWindow = null;
        AutoscrollMark.Visibility = Visibility.Collapsed;
        Mouse.OverrideCursor = null;
        if (IsMouseCaptured) ReleaseMouseCapture(); // raises LostMouseCapture, which finds it stopped
    }

    /// Pixels a second for a pointer this far from where the click was: nothing inside the dead zone, then gently
    /// faster, as in a browser (100 px away: about 1,100 px a second).
    internal static double AutoscrollSpeed(double distance)
    {
        double a = Math.Abs(distance) - AutoscrollDeadZone;
        return a <= 0 ? 0 : Math.Sign(distance) * Math.Min(8000, a * 8 + a * a * 0.05);
    }

    void AutoscrollStep(object s, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        double dt = autoscrollFrame == TimeSpan.Zero ? 1 / 60.0 : (now - autoscrollFrame).TotalSeconds;
        if (dt <= 0) return; // raised twice for one frame
        autoscrollFrame = now;
        if (!List.IsVisible || PresentationSource.FromVisual(List) == null) { StopAutoscroll(); return; }
        GetCursorPos(out var cursor);
        var d = List.PointFromScreen(new Point(cursor.X, cursor.Y)) - autoscrollFrom;
        double dx = autoscrollSides ? d.X : 0, dy = autoscrollUpDown ? d.Y : 0;
        if (Math.Abs(dx) > AutoscrollDeadZone || Math.Abs(dy) > AutoscrollDeadZone) autoscrollMoved = true;
        if (AutoscrollCursor(AutoscrollSpeed(dx), AutoscrollSpeed(dy)) is var c && c != Mouse.OverrideCursor) Mouse.OverrideCursor = c; // on change: each set asks the whole window for its cursor again
        dt = Math.Min(dt, 0.1); // a long frame (a folder loading) is not a jump
        var sv = autoscroller;
        if (dy != 0) sv.ScrollToVerticalOffset(Math.Clamp(sv.VerticalOffset + AutoscrollSpeed(dy) * dt, 0, sv.ScrollableHeight));
        if (dx != 0) sv.ScrollToHorizontalOffset(Math.Clamp(sv.HorizontalOffset + AutoscrollSpeed(dx) * dt, 0, sv.ScrollableWidth));
    }

    /// Windows' own autoscroll pointers: which way it is going, or the ways it can go while it rests.
    Cursor AutoscrollCursor(double vx, double vy) => (Math.Sign(vx), Math.Sign(vy)) switch
    {
        (0, 0) => autoscrollUpDown && autoscrollSides ? Cursors.ScrollAll : autoscrollUpDown ? Cursors.ScrollNS : Cursors.ScrollWE,
        (0, < 0) => Cursors.ScrollN, (0, > 0) => Cursors.ScrollS, (< 0, 0) => Cursors.ScrollW, (> 0, 0) => Cursors.ScrollE,
        (< 0, < 0) => Cursors.ScrollNW, (> 0, < 0) => Cursors.ScrollNE, (< 0, > 0) => Cursors.ScrollSW, _ => Cursors.ScrollSE,
    };

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct CursorPoint { public int X, Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetCursorPos(out CursorPoint p);

    const int WH_MOUSE_LL = 14;
    static readonly IntPtr WM_MOUSEWHEEL = 0x020A;
    delegate IntPtr LowLevelMouseProc(int code, IntPtr message, IntPtr data);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct MouseHookData { public int X, Y; public uint MouseData, Flags, Time; public IntPtr Extra; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, LowLevelMouseProc proc, IntPtr module, uint thread);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

    /// A click on empty space clears the selection, not the place: the keyboard stays on the row it was on (now
    /// unselected, as in Explorer), so Up and Down carry on from there. On the list itself, Down left the list.
    void FocusKeepingRow()
    {
        if (Keyboard.FocusedElement is ListViewItem row && ItemsControl.ItemsControlFromItemContainer(row) == List) return;
        if (List.SelectedItem is { } sel && List.ItemContainerGenerator.ContainerFromItem(sel) is UIElement selRow && selRow.Focus()) return;
        List.Focus();
    }
    void NewTab_Click(object s, RoutedEventArgs e) => NewStartTab();
    // The press gave the button the keyboard, and the list only puts it back on a row when it had it (ShowItems):
    // after a click on Back the arrow keys moved between the buttons instead of the files (1.0.47 report).
    // Handed to the list first, the folder that opens puts it on its selected row, as Alt+Left does.
    void Back_Click(object s, RoutedEventArgs e) { FocusKeepingRow(); Back(); }
    void Fwd_Click(object s, RoutedEventArgs e) { FocusKeepingRow(); Forward(); }
    void Up_Click(object s, RoutedEventArgs e) { FocusKeepingRow(); Up(); }
}
