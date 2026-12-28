using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace FileExplorer;

// key=value lines in %AppData%\Pathweft\settings.txt, or an explicit isolated profile.
public static class Settings
{
    // PATHWEFT_PROFILE=<folder>: a copy for testing beside the installed one, with its own settings and
    // its own single instance, writing nothing the installed copy or the sister apps read
    public static readonly string Profile = Environment.GetEnvironmentVariable("PATHWEFT_PROFILE") is { Length: > 0 } p ? p : null;
    // Decided at the first call, not when the class loads: an explicit profile wins, and
    // .NET may load this class before that line runs. Every path below the data folder is derived at call time too.
    public static string Dir => dir ??= Profile ?? Portable ?? DataFolder.Current;
    /// A portable copy keeps everything in Data beside the exe, so the folder can travel on a stick (Rico, 1.0.61).
    public static readonly string Portable = Program.PortableDir is { } d ? StartupStorage.ResolvePortableDataDir(d) : null;
    static string dir;
    internal static void ResetCachedDir() => dir = null;
    internal static string FilePath => Path.Combine(Dir, "settings.txt");

    public static int Backdrop = 3;          // 1 solid, 2 mica, 3 acrylic
    public static double Opacity = 70;       // 30–100, floor keeps text readable
    public static string Accent = "#4C8DFF"; // Protagonist Labs blue by default
    public static bool NativeTheme;          // alternate Windows-style appearance; existing profiles keep their theme
    public static string NativeMode = "system";
    public static bool WindowsAccent = true; // used by the Native theme; custom color remains stored independently
    public static double RowPad = 3;         // row height: 1 compact, 3 normal, 6 roomy
    public static bool Animations = true;
    public static bool SmoothScroll;         // the wheel glides the file list instead of jumping
    public static double TextScale = 1;      // the whole window, text included: 1, 1.15, 1.3, 1.5
    public static bool SinglePane;           // the right pane is hidden
    public static bool Preview;              // the preview pane right of the panes (Alt+P)
    public static double PreviewWidth = 380;
    public static double PipWidth, PipHeight; // PREVIEW-47: the picture-in-picture card's size as dragged; 0 = automatic
    public static int Stats = 2;             // the cards below the panes: 2 full, 1 compact (one line each), 0 hidden
    public static double TerminalHeight = 220; // BROWSE-08: the panes' terminal panel
    public static double DownloadsDetailsHeight = 240; // DL-23: the details pane under the downloads list
    public static string AmbientMap = "";    // AMB-40: what the light map shows: lights, colours, grid, snap, steps
    public static double SidebarScale = 1, TabsScale = 1, PathScale = 1, ListScale = 1; // per area, on top of TextScale: 0.8–1.5
    public static HashSet<string> DisabledPreviewModules = new(new[] { "f3d" }, StringComparer.Ordinal);
    public static volatile int PerformanceRetention=7;
    public static string[] CpuProcessColumns, RamProcessColumns; // shown columns per analysis view; null = defaults
    public static bool ItemTips = true;      // hovering a file shows its full name, type, size and date
    public static bool DeleteSound = true;   // Shift+Delete's warning and Windows' delete sound; off = silent
    public static string BackgroundImage = ""; // a picture behind the panes, "" = none
    public static double ImageOpacity = 40;  // how much of it shows, 5–100
    public static double ImageBlur;          // blur radius in px, 0–40
    public static double ImageBrightness;    // −100 (black) … 0 … +100 (white)
    public static double AccentStrength = 1.0; // how opaque the accent tints are, 1 = as designed
    public static bool InternalEditor = true; // Enter on a code/text file opens the F4 editor, not its app
    public static string SwitchKeyFile = "";  // GAME-09a: the user's own Switch key file, for the pictures and titles in those games; none by default
    public static bool Verify;               // xxHash3 after native copying; copied moves always verify before source removal
    public static string WindowsUpdateSource = "wu"; // #48 WU-02: "wu" Windows Update, "mu" Microsoft Update, "offline" Offline scan (WU-08)
    public static bool WindowsUpdateManual;          // #48 WU-09: manual download and install from folder (off)
    public static string WindowsUpdateFolder = "";   // #48 WU-09: the last folder chosen for manual downloads
    public static bool WindowsUpdateSuperseded;      // #48 WU-01: include potentially superseded updates (off)
    public static bool SafeOverwrite;        // TRANSFER-20: a replaced file stays until the new one is complete
    public static bool ParallelCopy = true;  // small files several at once on SSDs and network shares (Ferry.Fast)
    public static bool ShowHidden;
    public static bool ShortcutsWithFolders;     // shortcuts to folders sort among the folders, not the files
    public static string LastSeenVersion = "";   // What's new is shown once per version
    public static bool NativeMenu;          // right-click shows the Windows menu instead of ours
    public static bool TakeWinE;         // with Windows integration on, Win+E opens Pathweft; off = File Explorer
    public static bool CommandLine;      // MOVE-04: Pathweft.exe --laptop and --automation answer on the console; off by default
    public static bool OwnStartMenu;     // Win, Ctrl+Esc and the Start button open Pathweft's Start menu (S6, beside StartAllBack); off = StartAllBack's
    public static bool PreviewLoop;             // the media preview starts each video or song over at its end (its Loop button)
    public static bool CloseToTray;             // closing hides the window to the notification area; the next open is instant
    public static bool CloseEmptyPane;          // closing the second pane's last tab hides that pane (one pane), as Ctrl+P does
    public static string NewPlusFolder = "";    // New from template's folder; "" = NewPlus.DefaultFolder
    public static bool NewPlusHideExtension = true, NewPlusHideDigits = true, NewPlusVariables; // how templates are listed and named
    public static int TipDelay = 1500;          // ms before a tooltip shows; WPF's own wait was 1000 (1.0.51: "a little slower")
    public static bool Autoscroll;              // a middle click on the list's empty space scrolls it by moving the mouse, as in a browser
    public static bool AutoscrollSideways = true; // ... sideways too; off: up and down only
    public static int QuickList;                // which Quick access list the sidebar shows (MainWindow.QuickLists)
    public static bool NetworkAppsPanel;        // NET-63: the Traffic Monitor's apps panel (Filter) is open; closed by default
    public static bool NetworkMapLive = true;   // NET-64: the map's Live Connections switch; on by default
    public static bool ControlD;                // CTRLD-01: the Control D widget, tab and log collection; off by default
    public static string ControlDEndpoint = ""; // CTRLD-01: the main endpoint (its Control D PK)
    public static int ControlDDays = 7;         // CTRLD-03: days of the activity log kept (1, 3, 7, 14 or 30)
    public static bool PackagesFilterPane = false; // MAINT-51, MAINT-64: Windows apps collapsible filter pane, closed until opened
    public static bool PackagesUnknownUpdates;  // MAINT-82: list WinGet updates whose installed version is unknown; off by default
    public static bool PackagesAutoUpdate = true; // MAINT-109: programs update by themselves (issue 125: required, on by default)
    public static HashSet<string> PackagesDisabledManagers = new(StringComparer.OrdinalIgnoreCase); // MAINT-53: disabled package managers
    public static string PackagesViewSorts = ""; // MAINT-51: remembered sort per Windows apps view (Discover/Updates/Installed)
    public static string PerformanceCardOrder = ""; // OSD-04: comma-separated card IDs for the Performance strip
    public static string PerformanceCardHidden = ""; // OSD-04: comma-separated hidden card IDs for the Performance strip

    // Started at sign-in, hidden in the notification area (needs CloseToTray). The logon task (installed copy) or the
    // Run value (other copies) is the truth; a test copy (PATHWEFT_PROFILE) never writes either.
    public static bool StartWithWindows { get => StartupTasks.StartWithWindows; set => StartupTasks.StartWithWindows = value; }
    internal static void RemoveOwnedStartup()=>StartupTasks.RemoveOwned();
    public static bool AdminAtStart = true;     // ACCESS-04: an interactive start asks once for the shared administrator session
    public static List<string> RecentFolders = new();      // newest first, for the history menu
    public static List<string> RecentDestinations = new(); // where copies and moves went, newest first, for Copy to / Move to
    public static double SidebarWidth = 270;
    public static List<string> SidebarOrder = new() { "quick", "favorites", "drives" };
    public static readonly HashSet<string> SidebarCollapsed = new();
    public static double Split = 0.5;                                  // left pane share
    public static Rect? WindowBounds;                                  // restore bounds
    public static bool Maximized;
    public static readonly Dictionary<string, double> ColumnWidths = new(); // "Size" → 80
    public static bool FolderCrc;          // CRC32 column in folders: opt-in, hashed lazily in the background
    public static bool ArchiveCrc = true;  // CRC32 column inside archives: stored metadata, shown by default
    // COLS-03: each view kind's chosen columns in order ("folder" → Modified, Size, #SHA-1, System.Author); none: automatic
    public static readonly Dictionary<string, List<string>> ColumnSets = new();
    public static bool HashLowercase;      // HASH-01: hash columns and copies in lower case
    public static int HashCacheMB = 100;   // HASH-04: the hash cache's size limit
    public static int HashLimitMB = 256;   // HASH-03: larger files are hashed only when asked
    public static string CopyDetails = ""; // COPY-02: Copy…'s last choices (CopyDetailsDialog.Serialize)
    public static string Compress = "";    // ARCHIVE-12: Compress…'s last settings (ArchiveOptions.Serialize), never the password
    public static int RenameOptions = 0x2; // TOOLS-01: Rename all's PowerRename options (RenameFlags), every occurrence by default
    public static string ImageResize = ""; // TOOLS-03: Resize images' last settings (ImageResizeDialog.Serialize), never Replace the originals
    public static readonly Dictionary<string, PaneView.ViewMode> Views = new();
    public static readonly Dictionary<string, List<string>> Tabs = new();   // "Left" → folders open in that pane
    public static readonly Dictionary<string, int> ActiveTab = new(); // "Left" → Details
    public static readonly Dictionary<string, List<int>> Pins = new(); // "Left" → indexes of pinned tabs
    public static readonly Dictionary<string, (string Key, bool Desc)> FolderSorts = new(StringComparer.OrdinalIgnoreCase); // folder → its own order; absent = the nearest sorted folder above it, else by name (BROWSE-16)
    public static readonly HashSet<string> DateGroupFolders = new(StringComparer.OrdinalIgnoreCase); // folders shown grouped by date (Details)

    // Every setting as it comes, in the file's own form, taken before Load from the initial values above (it must stay
    // the last field: fields are set in the order they're written). Reset reads them back through the same parser.
    static readonly string[] Defaults = Lines().ToArray();

    public const int RecentMax = 25, DestinationsMax = 8;

    /// Puts `path` first in a most-recent-first list, once, and cuts the list to `max`.
    public static void Bump(List<string> list, string path, int max)
    {
        list.RemoveAll(x => x.Equals(path, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, path);
        if (list.Count > max) list.RemoveRange(max, list.Count - max);
    }

    public static void Load()
    {
        if (File.Exists(FilePath)) Apply(StartupStorage.ReadSettingsLines(FilePath));
    }

    /// One value as it was last saved, by whichever Pathweft; null when there is none.
    internal static string Saved(string key) => !File.Exists(FilePath) ? null
        : StartupStorage.ReadSettingsLines(FilePath).LastOrDefault(l => l.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..];

    /// Settings → Reset to defaults: these keys back to how Pathweft comes. Not saved here.
    public static void Reset(IEnumerable<string> keys)
    {
        var set = keys.ToHashSet();
        Apply(Defaults.Where(l => set.Contains(l.Split('=', 2)[0])));
    }

    /// The keys a fresh copy writes (the selftest checks that every setting can be reset).
    internal static IEnumerable<string> DefaultKeys => Defaults.Where(l => l != "").Select(l => l.Split('=', 2)[0]);

    static void Apply(IEnumerable<string> lines)
    {
        foreach (var kv in lines.Select(l => l.Split('=', 2)).Where(a => a.Length == 2))
        {
            var v = kv[1].Trim();
            switch (kv[0].Trim())
            {
                case "backdrop" when int.TryParse(v, out var b) && b is >= 1 and <= 3: Backdrop = b; break;
                case "opacity" when double.TryParse(v, CultureInfo.InvariantCulture, out var o) && double.IsFinite(o): Opacity = Math.Clamp(o, 30, 100); break;
                case "accent" when System.Text.RegularExpressions.Regex.IsMatch(v, "^#[0-9a-fA-F]{6}$"): Accent = v; break;
                case "theme.native": NativeTheme = v == "1"; break;
                case "theme.mode" when v is "system" or "light" or "dark": NativeMode = v; break;
                case "theme.windowsaccent": WindowsAccent = v == "1"; break;
                case "rowpad" when double.TryParse(v, CultureInfo.InvariantCulture, out var rp) && double.IsFinite(rp): RowPad = Math.Clamp(rp, 0, 10); break;
                case "animations": Animations = v == "1"; break;
                case "smoothscroll": SmoothScroll = v == "1"; break;
                case "textscale" when double.TryParse(v, CultureInfo.InvariantCulture, out var ts) && double.IsFinite(ts): TextScale = Math.Clamp(ts, 1, 1.6); break;
                case "singlepane": SinglePane = v == "1"; break;
                case "preview": Preview = v == "1"; break;
                case "pipwidth" when double.TryParse(v, CultureInfo.InvariantCulture, out var pipw) && double.IsFinite(pipw): PipWidth = pipw <= 0 ? 0 : Math.Clamp(pipw, PaneView.PipMinWidth, 4000); break;
                case "pipheight" when double.TryParse(v, CultureInfo.InvariantCulture, out var piph) && double.IsFinite(piph): PipHeight = piph <= 0 ? 0 : Math.Clamp(piph, PaneView.PipMinHeight, 4000); break;
                case "previewwidth" when double.TryParse(v, CultureInfo.InvariantCulture, out var pw) && double.IsFinite(pw): PreviewWidth = Math.Clamp(pw, 200, 1600); break;
                case "stats" when int.TryParse(v, out var st) && st is >= 0 and <= 2: Stats = st; break;
                case "performance.days" when int.TryParse(v,out var days)&&days is 1 or 7 or 30: PerformanceRetention=days; break;
                case "performance.columns.cpu": CpuProcessColumns = v.Split(',', StringSplitOptions.RemoveEmptyEntries); break;
                case "performance.columns.ram": RamProcessColumns = v.Split(',', StringSplitOptions.RemoveEmptyEntries); break;
                case "scale.sidebar" when double.TryParse(v, CultureInfo.InvariantCulture, out var s1) && double.IsFinite(s1): SidebarScale = Math.Clamp(s1, 0.8, 1.5); break;
                case "scale.tabs" when double.TryParse(v, CultureInfo.InvariantCulture, out var s2) && double.IsFinite(s2): TabsScale = Math.Clamp(s2, 0.8, 1.5); break;
                case "scale.path" when double.TryParse(v, CultureInfo.InvariantCulture, out var s3) && double.IsFinite(s3): PathScale = Math.Clamp(s3, 0.8, 1.5); break;
                case "terminal.height" when double.TryParse(v, CultureInfo.InvariantCulture, out var th) && double.IsFinite(th): TerminalHeight = Math.Clamp(th, 120, 2000); break;
                case "downloads.detailsheight" when double.TryParse(v, CultureInfo.InvariantCulture, out var dh) && double.IsFinite(dh): DownloadsDetailsHeight = Math.Clamp(dh, 120, 600); break;
                case "ambient.map": AmbientMap = v; break;
                case "scale.list" when double.TryParse(v, CultureInfo.InvariantCulture, out var s4) && double.IsFinite(s4): ListScale = Math.Clamp(s4, 0.8, 1.5); break;
                case "preview.modules.disabled": DisabledPreviewModules = new(v.Split(',', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal); break;
                case "itemtips": ItemTips = v == "1"; break;
                case "deletesound": DeleteSound = v == "1"; break;
                case "bgimage": BackgroundImage = v; break;
                case "bgblur" when double.TryParse(v, CultureInfo.InvariantCulture, out var bb) && double.IsFinite(bb): ImageBlur = Math.Clamp(bb, 0, 40); break;
                case "bgbright" when double.TryParse(v, CultureInfo.InvariantCulture, out var bl) && double.IsFinite(bl): ImageBrightness = Math.Clamp(bl, -100, 100); break;
                case "bgopacity" when double.TryParse(v, CultureInfo.InvariantCulture, out var bo) && double.IsFinite(bo): ImageOpacity = Math.Clamp(bo, 5, 100); break;
                case "accentstrength" when double.TryParse(v, CultureInfo.InvariantCulture, out var ast) && double.IsFinite(ast): AccentStrength = Math.Clamp(ast, 0.3, 2.5); break;
                case "verify": Verify = v == "1"; break;
                case "safeoverwrite": SafeOverwrite = v == "1"; break;
                case "parallel": ParallelCopy = v != "0"; break;
                case "wu.source": WindowsUpdateSource = v is "mu" or "offline" ? v : "wu"; break;
                case "wu.manual": WindowsUpdateManual = v == "1"; break;
                case "wu.folder": WindowsUpdateFolder = v; break;
                case "wu.superseded": WindowsUpdateSuperseded = v == "1"; break;
                case "internaleditor": InternalEditor = v == "1"; break;
                case "hidden": ShowHidden = v == "1"; break;
                case "shortcutfolders": ShortcutsWithFolders = v == "1"; break;
                case "nativemenu": NativeMenu = v == "1"; break;
                case "wine": TakeWinE = v != "0"; break;
                case "commandline": CommandLine = v == "1"; break;
                case "startmenu": OwnStartMenu = v == "1"; break;
                case "lastseen": LastSeenVersion = v; break;
                case "tray": CloseToTray = v == "1"; break;
                case "previewloop": PreviewLoop = v == "1"; break;
                case "networkappspanel": NetworkAppsPanel = v == "1"; break;
                case "networkmaplive": NetworkMapLive = v != "0"; break;
                case "packages.filterpane": PackagesFilterPane = v != "0"; break;
                case "packages.unknownupdates": PackagesUnknownUpdates = v == "1"; break;
                case "packages.autoupdate": PackagesAutoUpdate = v != "0"; break;
                case "packages.disabled": PackagesDisabledManagers = new(v.Split(',', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase); break;
                case "packages.sort": PackagesViewSorts = v; break;
                case "performance.cards.order": PerformanceCardOrder = v; break;
                case "performance.cards.hidden": PerformanceCardHidden = v; break;
                case "adminatstart": AdminAtStart = v != "0"; break;
                case "closeemptypane": CloseEmptyPane = v == "1"; break;
                case "controld": ControlD = v == "1"; break;
                case "controld.endpoint": ControlDEndpoint = v; break;
                case "controld.days": ControlDDays = int.TryParse(v, out var cdDays) && cdDays is 1 or 3 or 7 or 14 or 30 ? cdDays : 7; break;
                case "newplus.folder": NewPlusFolder = v; break;
                case "newplus.hideext": NewPlusHideExtension = v != "0"; break;
                case "newplus.hidedigits": NewPlusHideDigits = v != "0"; break;
                case "newplus.variables": NewPlusVariables = v == "1"; break;
                case "tipdelay" when int.TryParse(v, out var td): TipDelay = Math.Clamp(td, 0, 3000); break;
                case "autoscroll": Autoscroll = v == "1"; break;
                case "crcfolders": FolderCrc = v == "1"; break;
                case "crcarchives": ArchiveCrc = v != "0"; break;
                case var k when k.StartsWith("columns.") && k.Length > 8: ColumnSets[k[8..]] = v.Split('|').Where(x => x != "").Distinct().ToList(); break;
                case "hashlower": HashLowercase = v == "1"; break;
                case "hashcache" when int.TryParse(v, out var hc): HashCacheMB = Math.Clamp(hc, 1, 4096); break;
                case "hashlimit" when int.TryParse(v, out var hl): HashLimitMB = Math.Clamp(hl, 1, 1 << 20); break;
                case "switchkeys": SwitchKeyFile = v; break;
                case "copydetails": CopyDetails = v; break;
                case "compress": Compress = v; break;
                case "imageresize": ImageResize = v; break;
                case "renameoptions" when int.TryParse(v, out var ro): RenameOptions = ro; break;
                case "autoscrollx": AutoscrollSideways = v != "0"; break;
                case "quicklist" when int.TryParse(v, out var ql) && ql >= 0: QuickList = ql; break;
                // paths can't hold |, so it separates them
                case "recent": RecentFolders = v.Split('|').Where(x => x != "").Take(RecentMax).ToList(); break;
                case "destinations": RecentDestinations = v.Split('|').Where(x => x != "").Take(DestinationsMax).ToList(); break;
                case "split" when double.TryParse(v, CultureInfo.InvariantCulture, out var sp) && double.IsFinite(sp): Split = Math.Clamp(sp, 0.15, 0.85); break;
                case "maximized": Maximized = v == "1"; break;
                case "window": try { var r = Rect.Parse(v); if (!r.IsEmpty) WindowBounds = r; } catch (FormatException) { } break; // hand-edited file
                case var k when k.StartsWith("tabs.") && v != "": Tabs[k[5..]] = v.Split('|').Where(x => x != "").ToList(); break;
                case var k when k.StartsWith("activetab.") && int.TryParse(v, out var ai): ActiveTab[k[10..]] = ai; break;
                case var k when k.StartsWith("pins."): Pins[k[5..]] = v.Split(',').Select(x => int.TryParse(x, out var n) ? n : -1).Where(n => n >= 0).ToList(); break;
                case var k when k.StartsWith("view.") && Enum.TryParse<PaneView.ViewMode>(v, out var vm): Views[k[5..]] = vm; break;
                case var k when k.StartsWith("col.") && double.TryParse(v, CultureInfo.InvariantCulture, out var cw) && double.IsFinite(cw): ColumnWidths[k[4..]] = Math.Clamp(cw, k == "col.Name" ? 30 : 0, 4000); break; // a column squeezed shut stays shut (Rico, 1.0.53)
                // sort=Modified|1|D:\Photos — the path last: it may hold anything but |
                case "sort" when v.Split('|', 3) is [var sk, var sd, var sp] && PaneView.SortKeys.Contains(sk) && sp != "": FolderSorts[sp] = (sk, sd == "1"); break;
                case "groupdate" when v != "": DateGroupFolders.Add(v); break;
                case "sidebarorder" when v != "": SidebarOrder = v.Split(',').Where(x => x != "").ToList(); break;
                case "sidebarcollapsed": SidebarCollapsed.Clear(); SidebarCollapsed.UnionWith(v.Split(',').Where(x => x != "")); break;
                case "sidebar" when double.TryParse(v, CultureInfo.InvariantCulture, out var w) && double.IsFinite(w): SidebarWidth = Math.Clamp(w, 160, 600); break;
            }
        }
    }

    /// Written beside the real file, then moved over it: a shutdown in the middle of a plain write left
    /// an empty file behind (the folder-size cache was found at 0 bytes) and everything in it was lost.
    public static void WriteAllLines(string path, IEnumerable<string> lines)
    {
        var tmp = path + ".tmp";
        File.WriteAllLines(tmp, lines);
        File.Move(tmp, path, overwrite: true);
    }

    public static void Save()
    {
        Directory.CreateDirectory(Dir);
        WriteAllLines(FilePath, Lines());
    }

    static IEnumerable<string> Lines() => new[]
        {
            $"backdrop={Backdrop}",
            $"opacity={Opacity.ToString(CultureInfo.InvariantCulture)}",
            $"accent={Accent}",
            $"theme.native={(NativeTheme ? 1 : 0)}",
            $"theme.mode={NativeMode}",
            $"theme.windowsaccent={(WindowsAccent ? 1 : 0)}",
            $"rowpad={RowPad.ToString(CultureInfo.InvariantCulture)}",
            $"animations={(Animations ? 1 : 0)}",
            $"smoothscroll={(SmoothScroll ? 1 : 0)}",
            $"textscale={TextScale.ToString(CultureInfo.InvariantCulture)}",
            $"singlepane={(SinglePane ? 1 : 0)}",
            $"preview={(Preview ? 1 : 0)}",
            $"previewwidth={PreviewWidth.ToString(CultureInfo.InvariantCulture)}",
            $"pipwidth={PipWidth.ToString(CultureInfo.InvariantCulture)}",
            $"pipheight={PipHeight.ToString(CultureInfo.InvariantCulture)}",
            $"stats={Stats}",
            $"performance.days={PerformanceRetention}",
            $"scale.sidebar={SidebarScale.ToString(CultureInfo.InvariantCulture)}",
            $"scale.tabs={TabsScale.ToString(CultureInfo.InvariantCulture)}",
            $"scale.path={PathScale.ToString(CultureInfo.InvariantCulture)}",
            $"scale.list={ListScale.ToString(CultureInfo.InvariantCulture)}",
            $"terminal.height={TerminalHeight.ToString(CultureInfo.InvariantCulture)}",
            $"downloads.detailsheight={DownloadsDetailsHeight.ToString(CultureInfo.InvariantCulture)}",
            $"ambient.map={AmbientMap}",
            $"preview.modules.disabled={string.Join(",", DisabledPreviewModules.OrderBy(id => id, StringComparer.Ordinal))}",
            $"itemtips={(ItemTips ? 1 : 0)}",
            $"deletesound={(DeleteSound ? 1 : 0)}",
            $"bgimage={BackgroundImage}",
            $"bgopacity={ImageOpacity.ToString(CultureInfo.InvariantCulture)}",
            $"bgblur={ImageBlur.ToString(CultureInfo.InvariantCulture)}",
            $"bgbright={ImageBrightness.ToString(CultureInfo.InvariantCulture)}",
            $"accentstrength={AccentStrength.ToString(CultureInfo.InvariantCulture)}",
            $"verify={(Verify ? 1 : 0)}",
            $"safeoverwrite={(SafeOverwrite ? 1 : 0)}",
            $"parallel={(ParallelCopy ? 1 : 0)}",
            $"wu.source={WindowsUpdateSource}",
            $"wu.superseded={(WindowsUpdateSuperseded ? 1 : 0)}",
            $"wu.manual={(WindowsUpdateManual ? 1 : 0)}",
            $"wu.folder={WindowsUpdateFolder}",
            $"internaleditor={(InternalEditor ? 1 : 0)}",
            $"hidden={(ShowHidden ? 1 : 0)}",
            $"shortcutfolders={(ShortcutsWithFolders ? 1 : 0)}",
            $"nativemenu={(NativeMenu ? 1 : 0)}",
            $"wine={(TakeWinE ? 1 : 0)}",
            $"commandline={(CommandLine ? 1 : 0)}",
            $"startmenu={(OwnStartMenu ? 1 : 0)}",
            $"lastseen={LastSeenVersion}",
            $"tray={(CloseToTray ? 1 : 0)}",
            $"previewloop={(PreviewLoop ? 1 : 0)}",
            $"networkappspanel={(NetworkAppsPanel ? 1 : 0)}",
            $"networkmaplive={(NetworkMapLive ? 1 : 0)}",
            $"packages.filterpane={(PackagesFilterPane ? 1 : 0)}",
            $"packages.unknownupdates={(PackagesUnknownUpdates ? 1 : 0)}",
            $"packages.autoupdate={(PackagesAutoUpdate ? 1 : 0)}",
            $"packages.disabled={string.Join(",", PackagesDisabledManagers.OrderBy(id => id, StringComparer.OrdinalIgnoreCase))}",
            $"packages.sort={PackagesViewSorts}",
            $"performance.cards.order={PerformanceCardOrder}",
            $"performance.cards.hidden={PerformanceCardHidden}",
            $"adminatstart={(AdminAtStart ? 1 : 0)}",
            $"closeemptypane={(CloseEmptyPane ? 1 : 0)}",
            $"controld={(ControlD ? 1 : 0)}",
            $"controld.endpoint={ControlDEndpoint}",
            $"controld.days={ControlDDays}",
            $"newplus.folder={NewPlusFolder}",
            $"newplus.hideext={(NewPlusHideExtension ? 1 : 0)}",
            $"newplus.hidedigits={(NewPlusHideDigits ? 1 : 0)}",
            $"newplus.variables={(NewPlusVariables ? 1 : 0)}",
            $"tipdelay={TipDelay}",
            $"autoscroll={(Autoscroll ? 1 : 0)}",
            $"crcfolders={(FolderCrc ? 1 : 0)}",
            $"crcarchives={(ArchiveCrc ? 1 : 0)}",
            $"hashlower={(HashLowercase ? 1 : 0)}",
            $"hashcache={HashCacheMB}",
            $"hashlimit={HashLimitMB}",
            $"switchkeys={SwitchKeyFile}",
            $"copydetails={CopyDetails}",
            $"compress={Compress}",
            $"imageresize={ImageResize}",
            $"renameoptions={RenameOptions}",
            $"autoscrollx={(AutoscrollSideways ? 1 : 0)}",
            $"quicklist={QuickList}",
            $"recent={string.Join("|", RecentFolders)}",
            $"destinations={string.Join("|", RecentDestinations)}",
            $"sidebar={SidebarWidth.ToString(CultureInfo.InvariantCulture)}",
            $"sidebarorder={string.Join(",", SidebarOrder)}",
            $"sidebarcollapsed={string.Join(",", SidebarCollapsed)}",
            $"split={Split.ToString(CultureInfo.InvariantCulture)}",
            $"maximized={(Maximized ? 1 : 0)}",
            WindowBounds is { } r ? $"window={r.ToString(CultureInfo.InvariantCulture)}" : "",
        }.Concat(ColumnWidths.Select(c => $"col.{c.Key}={c.Value.ToString(CultureInfo.InvariantCulture)}"))
         .Concat(ColumnSets.Select(c => $"columns.{c.Key}={string.Join("|", c.Value)}"))
         .Concat(Views.Select(v => $"view.{v.Key}={v.Value}"))
         .Concat(Tabs.Select(t => $"tabs.{t.Key}={string.Join("|", t.Value)}"))
         .Concat(ActiveTab.Select(a => $"activetab.{a.Key}={a.Value}"))
         .Concat(Pins.Select(p => $"pins.{p.Key}={string.Join(",", p.Value)}"))
         .Concat(FolderSorts.Select(s => $"sort={s.Value.Key}|{(s.Value.Desc ? 1 : 0)}|{s.Key}"))
         .Concat(DateGroupFolders.Select(f => $"groupdate={f}"))
         .Concat(new[] { ("cpu", CpuProcessColumns), ("ram", RamProcessColumns) }.Where(c => c.Item2 != null).Select(c => $"performance.columns.{c.Item1}={string.Join(",", c.Item2)}"));

    // Explicit per-user launch-boundary integration. The two settings are independent.
    public static bool IsDefaultFileManager => WindowsIntegration.Enabled;
    public static void SetDefaultFileManager(bool on) => WindowsIntegration.SetEnabled(on);
    public static void SetWinE(bool on)
    {
        Agent.ApplyAsync(Environment.ProcessPath).GetAwaiter().GetResult();
    }

}

// Pathweft never discovers or migrates an upstream application's profile.
static class DataFolder
{
    internal static readonly string New = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pathweft");
    internal static string LocationFile => Path.Combine(New, "location.txt");
    internal static string Current => StartupStorage.ReadLocationPointer(LocationFile, New);
    // Small settings stay in Roaming. Bulk/cache data must never silently spill
    // onto the system volume. Explicit test/portable profiles remain self-contained.
    static string bulk;
    internal static void ResetCachedBulk() => bulk = null;
    internal static string Bulk => bulk ??= ResolveBulk(Settings.Dir, Settings.Profile != null || Settings.Portable != null);
    internal static string ResolveAndProvision(Func<string> chooseFolder)
        => bulk ??= ResolveBulk(Settings.Dir, Settings.Profile != null || Settings.Portable != null, chooseFolder);
    internal static string ResolveBulk(string settings, bool isolated, Func<string> chooseFolder = null)
    {
        if (isolated) return Path.Combine(settings, "Runtime");
        string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
        string legacy = Path.Combine(@"D:\AppData\Pathweft", sid);
        var drives = DriveInfo.GetDrives().Select(d =>
        {
            try { return new DataDriveCandidate(d.Name, d.DriveType, d.IsReady); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { return new DataDriveCandidate(d.Name, DriveType.Unknown, false); }
        });
        return StartupStorage.SelectAndProvisionBulk(
            settings,
            Path.GetPathRoot(Environment.SystemDirectory),
            SystemFallback,
            sid,
            drives,
            StartupStorage.TryProvisionTemp,
            chooseFolder,
            legacy);
    }
    // Only for a PC whose sole local drive is the Windows drive.
    internal static string SystemFallback => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pathweft");
    internal static string DefaultBulk(string systemRoot, IEnumerable<DriveInfo> drives)
    {
        string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
        foreach (var drive in drives.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (drive.DriveType == DriveType.Fixed && drive.IsReady && !drive.Name.Equals(systemRoot, StringComparison.OrdinalIgnoreCase))
                    return Path.Combine(drive.Name, "AppData", "Pathweft", sid);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return SystemFallback;
    }
    internal static string Cache => Path.Combine(Bulk, "Cache");
    internal static string WebView2 => Path.Combine(Bulk, "WebView2");
}
