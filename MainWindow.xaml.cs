using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.VisualBasic.FileIO;
using VbFs = Microsoft.VisualBasic.FileIO.FileSystem;
// Text actions use WinForms; transfer formats use the native ownership boundary
// in ArchiveClipboard.cs, with materialized handles and sequence protection.
using Clipboard = System.Windows.Forms.Clipboard;

namespace FileExplorer;

public partial class MainWindow : Window
{
    PaneView active;
    readonly FolderJumpList folderJumpList;
    PaneView Other => active == Left ? Right : Left;
    internal string UpdateInstallationBlocker=>jobs.Any(job=>job.Active)?"Finish or cancel the active transfers before installing the update."
        :EditorWindow.HasOpenWindow?"Close the editor after saving your work, then install the update.":null;

    public MainWindow()
    {
        InitializeComponent();
        InitializePerformance();
        Search.ContentIndexing.Changed += () => Dispatcher.BeginInvoke(UpdateContentCommandState);
        Title = $"Pathweft {Updater.Current}";
        PaneView.ShowHidden = Settings.ShowHidden;
        SidebarColumn.Width = new GridLength(Settings.SidebarWidth);
        SetUpChrome();
        ApplyPanes();
        ApplyStats();
        Activated += (_, _) => PaneView.WindowActivatedAt = Environment.TickCount64; // that click doesn't rename
        // restore size/position only if it's still on a connected screen
        if (Settings.WindowBounds is { } wb && new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight).IntersectsWith(wb))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            ((Window)this).Left = wb.Left; Top = wb.Top; Width = wb.Width; Height = wb.Height;
        }
        if (Settings.Maximized) WindowState = WindowState.Maximized;
        Closing += (_, e) =>
        {
            Settings.WindowBounds = RestoreBounds;
            Settings.Maximized = WindowState == WindowState.Maximized;
            KeepSplit();
            foreach (var p in new[] { Left, Right })
            {
                Settings.Tabs[p.Name] = p.OpenTabs.ToList();
                Settings.ActiveTab[p.Name] = p.ActiveTab;
                Settings.Pins[p.Name] = p.PinnedTabs;
            }
            Settings.Save();
            // with the notification-area icon on, closing only hides: the next open is instant
            if (tray != null && !quitting) { e.Cancel = true; Hide(); }
        };
        Closed += (_, _) =>
        {
            folderJumpList?.Dispose();
            shellFolderViews?.Dispose();
            foreach(var pane in new[]{Left,Right})pane.CloseView();
            tray?.Dispose();
            RemoteTempCopies.Cleanup(); // BROWSE-09
            AdministratorCopies.Cleanup(); // ACCESS-10
        };
        SourceInitialized += (_, _) => { ApplyAcrylic(this); WatchShellChanges();
            // Shell folder views are optional: a missing or mismatched handler DLL (an interrupted
            // Setup) must never stop the window from opening.
            try { shellFolderViews=new(this); } catch(Exception error)when(error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { } };
        InitializePreviews();
        if (Settings.Profile == null) StartUpdateChecks();

        PaneView.ExportArchive = ExportArchiveItems; // drag out of an archive: extracted through Transfers, as Ctrl+C is
        // Archive copies handed to other apps are released once stale and unused: at start, then every hour.
        var archiveSweep = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromHours(1) };
        archiveSweep.Tick += (_, _) => SweepArchiveCopies();
        Loaded += (_, _) => { SweepArchiveCopies(); archiveSweep.Start(); };
        foreach (var p in new[] { Left, Right })
        {
            p.Activated += () => SetActive(p);
            p.SpaceAdmission=()=>Task.WhenAll(Left.StopSizingAsync(),Right.StopSizingAsync());
            p.SpaceModeChanged+=()=>
            {
                bool analyzing=Left.SpaceWorking||Right.SpaceWorking;
                Left.SetSizingSuspended(analyzing);Right.SetSizingSuspended(analyzing);UpdateCommandStates();
            };
            p.StatsChanged += () => { if (p == active) UpdateStats(); if (p == active || !Settings.SinglePane) PreviewFollow(); FilesShown(); }; // PREVIEW-41: each pane's card follows it
            p.NavigationChanged += () => { if(p==active)UpdateCommandStates(); }; // BROWSE-05: a saved view may change hidden files
            p.Error += msg => Status.Text = msg;
            p.FilesDropped += (files, dest, move) => Submit(files, dest, move);
            p.OpenArchived += e => OpenFromArchive(p, e);
            p.ArchivePasswordNeeded += AskArchivePassword;
            p.InspectRequested += entry=>InspectShellClass(p,entry);
            p.RenameCommitted += (entry, name) => RenameCommitted(p, entry, name);
        }

        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var (icon, name, path) in new[] {
            ("", "Home", user),
            ("", "Desktop", Environment.GetFolderPath(Environment.SpecialFolder.Desktop)),
            ("", "Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            ("", "Downloads", DownloadsFolder()),
            ("", "Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            ("", "Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
            ("", "Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)) })
            if (Directory.Exists(path)) Favorites.Children.Add(SideButton(icon, name, path));
        Favorites.Children.Insert(0, SideButton("", "This PC", PaneView.ThisPC)); // the drives, in the pane (Rico, 1.0.53)
        // the shell's parsing name for the Recycle Bin: only used here to fetch its real icon
        Favorites.Children.Add(SideButton("", "Recycle Bin", "::{645FF040-5081-101B-9F08-00AA002F954E}", click: OpenRecycleBin));

        // Windows' own menu on each, as on a drive in Drives (Properties, Empty Recycle Bin, Manage…) (Rico, 1.0.53)
        foreach (var b in Favorites.Children.OfType<Button>())
        {
            var path = b.ToolTip as string == "Recycle Bin" ? "::{645FF040-5081-101B-9F08-00AA002F954E}" : (string)b.ToolTip;
            b.PreviewMouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                ShellMenu.Show(this, path.StartsWith("::") ? path : Path.GetDirectoryName(path) ?? path, new[] { path }, rename: false);
            };
        }

        LoadQuickAccess();
        ApplyAppearance(); // the accent and row height the user picked, before anything is drawn
        Ferry.Finished += JobDone;
        foreach (var p in new[] { Left, Right })
        {
            HookContextMenu(p);
        }

        // the drive rows and the folder tree's drives come after the first frame (RefreshDrives in ContentRendered):
        // building them took 200-270 ms of a throttled start
        driveTimer.Tick += (_, _) => { RefreshDrives(); UpdateStats(); }; // free space changes without us doing anything
        // The sidebar's folders are one click away, so read them into the panes' caches while the user
        // is still looking at the first folder.
        var warmUp = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        warmUp.Tick += (_, _) =>
        {
            warmUp.Stop();
            var paths = pinned.Concat(shownDrives.Select(d => d.Name))
                .Concat(Favorites.Children.OfType<Button>().Select(b => b.ToolTip as string))
                .Where(p => !string.IsNullOrEmpty(p) && !p.StartsWith("::")).ToList(); // This PC isn't a folder on disk
            Left.PrefetchPaths(paths);
            Right.PrefetchPaths(paths);
        };
        warmUp.Start();
        BuildFolderTree();
        BuildSidebar();
        BuildSavedSearches(); SavedSearches.Changed += BuildSavedSearches;
        BuildWorkspaces(); Workspaces.Store.Changed += BuildWorkspaces; // OPUS-01
        InitializeCollections(); // OPUS-04/08
        BuildConnections(); RemoteConnections.Changed += BuildConnections;
        // BROWSE-01/02: the address suggestions read the tabs and Quick access lists held here
        PaneView.AllTabs = () => (Settings.SinglePane ? new[] { Left } : new[] { Left, Right })
            .SelectMany(p => p.OpenTabs.Select((path, i) => (p, i, path)));
        PaneView.PinnedFolders = () => quickLists.SelectMany(l => l.Folders.Select(f => (l.Name, f)));
        PaneView.TabRequested = (pane, i) => { SetActive(pane); pane.ShowTab(i); pane.FocusList(); };
        PaneView.SavedSearchRequested = search => OpenSavedSearch(search);


        active = Left;
        // last session's tabs, then the folder asked for on the command line as a new tab
        foreach (var (p, fallback) in new[] { (Left, user), (Right, Path.GetPathRoot(Environment.SystemDirectory)) })
            if (!Settings.Tabs.TryGetValue(p.Name, out var paths) || !p.Restore(paths, Settings.ActiveTab.TryGetValue(p.Name, out var a) ? a : 0, Settings.Pins.GetValueOrDefault(p.Name)))
                p.Navigate(fallback);
        SetActive(Left); // first: a folder already open in the right pane makes that one active
        ApplyCloseEmptyPane();
        var arg = Program.PathArg(Environment.GetCommandLineArgs().Skip(1));
        if (arg != "") OpenPath(Left, arg);
        folderJumpList=FolderJumpList.Create();
        foreach(var pane in new[]{Left,Right})pane.FolderVisited+=path=>folderJumpList?.Visit(path);
        foreach (var pane in new[] { Left, Right }) { var p = pane; p.FolderVisited += path => FollowLink(p, path); } // OPUS-02
        ApplyPreview();
        Loaded += (_, _) =>
        {
#if DEBUG
            if (HiddenTrialPresentation.Enabled) return;
#endif
            active.FocusList();
        };
        // started from the Win+E agent or a folder double-click: make sure we open in front.
        // After the first paint — on Loaded the window isn't on screen yet and the flip does nothing.
        ContentRendered += (_, _) =>
        {
            PaneView.WindowShown = true;
            StartupClock.WindowShown();
            RefreshDrives();
            driveTimer.Start();
            Dispatcher.BeginInvoke(SizeCache.StartLoading, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            // BROWSE-07: notes follow files renamed or moved while Pathweft was closed (by file ID); the rest are marked stale
            Dispatcher.BeginInvoke(() => { if (FileNotes.Any) _ = Task.Run(FileNotes.Heal); }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Dispatcher.BeginInvoke(Motion.WarmPopups, System.Windows.Threading.DispatcherPriority.ApplicationIdle); // the first menu's stall, paid now
            if (startHidden) { FinishHiddenStart(); return; } // started at sign-in: shown by the notification-area icon later
            // Started by the Win+E agent (--front): Windows' foreground lock keeps a freshly started
            // background-launched window behind the current one.
#if DEBUG
            if (!HiddenTrialPresentation.Enabled)
#endif
            { if (Environment.GetCommandLineArgs().Contains("--front")) TakeForeground(); Topmost = true; Topmost = false; Activate(); active.FocusList(); }
            RequestStartupAdministrator();
        };
    }

    // Acrylic behind the whole window (Branding → Aplicatii, WPF section).
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref Margins m);
    struct Margins { public int L, R, T, B; }
    [DllImport("user32.dll")] static extern uint SendInput(uint count, byte[] inputs, int size);

    // Windows only lets a window it didn't see clicked come to the front if its process has just had
    // input. An empty mouse event is input and does nothing else (PowerToys does the same). The Alt tap
    // used before could reach this window once it was already in front, and the next Space then opened
    // its system menu instead of Quick View.
    void TakeForeground()
    {
        int size = IntPtr.Size == 8 ? 40 : 28; // one INPUT; all zero = a mouse event that moves nothing
        SendInput(1, new byte[size], size);
        SetForegroundWindow(new WindowInteropHelper(this).Handle);
    }
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);

    public static void ApplyAcrylic(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        // Default is opaque black: partial-alpha pixels would be composed over it and look muddy.
        HwndSource.FromHwnd(hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
        var m = new Margins { L = -1, R = -1, T = -1, B = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref m);
        int dark = Appearance.Light ? 0 : 1, backdrop = Appearance.Native ? 1 : Settings.Backdrop;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));     // dark title bar
        DwmSetWindowAttribute(hwnd, 38, ref backdrop, sizeof(int)); // DWMWA_SYSTEMBACKDROP_TYPE: 1 none, 2 mica, 3 acrylic
        w.Activated+=Appearance.FrameActivityChanged;
        w.Deactivated+=Appearance.FrameActivityChanged;
        Appearance.ApplyFrame(w,w.IsActive);
    }

    // Sync apps announce status changes through SHChangeNotify ("this item's icon changed"), which is
    // how Explorer's badges update live. We listen for the same notices and let the panes re-ask.
    const int WM_SHELLNOTIFY = 0x0400 + 0x51; // WM_USER-based, private to this window
    const int SHCNE_ATTRIBUTES = 0x800, SHCNE_UPDATEDIR = 0x1000, SHCNE_UPDATEITEM = 0x2000;

    void WatchShellChanges()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd).AddHook(ShellNotify);
        HwndSource.FromHwnd(hwnd).AddHook(ClipboardRender);
        SHGetSpecialFolderLocation(IntPtr.Zero, 0 /* CSIDL_DESKTOP: everything below it */, out var desktop);
        var entry = new SHChangeNotifyEntry { pidl = desktop, fRecursive = true };
        uint shellNotifyId = SHChangeNotifyRegister(hwnd, 0x1000 | 0x8000 /* SHCNRF_ShellLevel | SHCNRF_NewDelivery */,
            SHCNE_ATTRIBUTES | SHCNE_UPDATEDIR | SHCNE_UPDATEITEM, WM_SHELLNOTIFY, 1, ref entry);
        Marshal.FreeCoTaskMem(desktop); // the registration keeps its own copy of the PIDL
        if (shellNotifyId != 0) Closed += (_, _) => SHChangeNotifyDeregister(shellNotifyId);
    }

    IntPtr ShellNotify(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_SHELLNOTIFY) return IntPtr.Zero;
        handled = true;
        var lk = SHChangeNotification_Lock(wParam, (int)lParam, out var pidls, out _);
        if (lk == IntPtr.Zero) return IntPtr.Zero;
        string path = null;
        var first = Marshal.ReadIntPtr(pidls);
        var sb = new System.Text.StringBuilder(1024);
        if (first != IntPtr.Zero && SHGetPathFromIDListEx(first, sb, sb.Capacity, 0)) path = sb.ToString();
        SHChangeNotification_Unlock(lk);
        if (!string.IsNullOrEmpty(path)) { Left.OverlayChanged(path); Right.OverlayChanged(path); }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)] struct SHChangeNotifyEntry { public IntPtr pidl; [MarshalAs(UnmanagedType.Bool)] public bool fRecursive; }
    [DllImport("shell32.dll")] static extern uint SHChangeNotifyRegister(IntPtr hwnd, int sources, int events, int msg, int count, ref SHChangeNotifyEntry entry);
    [DllImport("shell32.dll")] static extern bool SHChangeNotifyDeregister(uint id);
    [DllImport("shell32.dll")] static extern IntPtr SHChangeNotification_Lock(IntPtr change, int processId, out IntPtr pidls, out int eventId);
    [DllImport("shell32.dll")] static extern bool SHChangeNotification_Unlock(IntPtr lk);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool SHGetPathFromIDListEx(IntPtr pidl, System.Text.StringBuilder path, int cch, int flags);
    [DllImport("shell32.dll")] static extern int SHGetSpecialFolderLocation(IntPtr hwnd, int folder, out IntPtr pidl);

    // Appearance lives in Settings; this applies it to a window.
    /// The background picture, read once per path: the opacity slider re-applies the appearance on
    /// every step. Decoded at most 2560 px wide, enough for a window and far less memory than a photo.
    static string bgPath;
    static ImageSource bgImage;
    static ImageSource BackgroundPicture(string path)
    {
        if (path == bgPath) return bgImage;
        bgPath = path; bgImage = null;
        if (path == "" || !File.Exists(path)) return null;
        try
        {
            var b = new System.Windows.Media.Imaging.BitmapImage();
            b.BeginInit();
            b.UriSource = new Uri(path);
            b.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; // the file is not kept open
            b.DecodePixelWidth = 2560;
            b.EndInit();
            b.Freeze();
            bgImage = b;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException) { } // not a picture after all
        return bgImage;
    }

    public static Brush Tint() => Appearance.WindowBrush();

    public static void SetBackdrop(Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == IntPtr.Zero) return;
        int b = Appearance.Native ? 1 : Settings.Backdrop;
        DwmSetWindowAttribute(h, 38, ref b, sizeof(int));
        int dark = Appearance.Light ? 0 : 1;
        DwmSetWindowAttribute(h, 20, ref dark, sizeof(int));
        Appearance.ApplyFrame(w,w.IsActive);
    }

    public void ApplyAppearance()
    {
        Appearance.Apply();
        Root.Background = Tint();
        SidebarPanel.Background=Appearance.Native?Brushes.Transparent:Hex("#40000000");
        UpdateSidebarFade();
        SetBackdrop(this);
        Application.Current.Resources["ItemTips"] = Settings.ItemTips; // the rows' tooltips (App.xaml)
        if (quick != null) SetBackdrop(quick);
        EditorWindow.AccentChanged();
        ApplyAccent();
        Application.Current.Resources["RowPad"] = new Thickness(4, Settings.RowPad, 4, Settings.RowPad);
        // Scaling the whole window rather than each font: sizes are set in many places, and icons,
        // rows and buttons have to grow with the text or it gets clipped.
        Root.LayoutTransform = Settings.TextScale > 1 ? new ScaleTransform(Settings.TextScale, Settings.TextScale) : null;
        SidebarPanel.LayoutTransform = Settings.SidebarScale != 1 ? new ScaleTransform(Settings.SidebarScale, Settings.SidebarScale) : null;
        Left.ApplyScales(); Right.ApplyScales();
        Left.RefreshAppearance(); Right.RefreshAppearance();
        ApplyPreviewAppearance();
        UpdateCommandStates();
        ApplyArchiveAppearance();
        BgImage.Source = BackgroundPicture(Settings.BackgroundImage);
        BgLayer.Visibility = !Appearance.Native && BgImage.Source != null ? Visibility.Visible : Visibility.Collapsed;
        BgLayer.Opacity = Settings.ImageOpacity / 100;
        // a blur fades towards transparent at the picture's edges, so the picture is made larger by
        // the radius and the overflow clipped
        BgImage.Effect = Settings.ImageBlur > 0 ? new System.Windows.Media.Effects.BlurEffect { Radius = Settings.ImageBlur, KernelType = System.Windows.Media.Effects.KernelType.Gaussian } : null;
        BgImage.Margin = new Thickness(-Settings.ImageBlur);
        BgShade.Fill = Settings.ImageBrightness < 0 ? Brushes.Black : Brushes.White;
        BgShade.Opacity = Math.Abs(Settings.ImageBrightness) / 100;
        // the pane edge is painted by hand, so a new accent has to be painted on by hand
        Left.SetActive(active == Left); Right.SetActive(active == Right);
    }

    /// Replaces the four accent brushes, at their four transparencies. WPF freezes brushes declared in
    /// XAML, so the colour cannot be changed in place — the resource itself is swapped, and everything
    /// that asks for it with a DynamicResource repaints. Selection, bars, the active pane's edge.
    public static void ApplyAccent()
    {
        var c = AccentColor;
        Shade("Accent", 0xFF); Shade("AccentEdge", 0xA6); Shade("AccentSoft", 0x45);
        var (fill, text) = Appearance.Selection(c);
        Put("AccentSelect", fill); Put("AccentSelectText", text);
        void Shade(string key, byte alpha)
        {
            // "Accent" itself is the solid fill for bars and must stay opaque; the tints follow the slider.
            if (key != "Accent") alpha = (byte)Math.Clamp(alpha * Settings.AccentStrength, 12, 255);
            Put(key, Color.FromArgb(alpha, c.R, c.G, c.B));
        }
        static void Put(string key, Color color)
        {
            Appearance.SetBrush(key,color);
        }
    }

    /// The selection fill and the text on it. The fill is the accent tint laid on a dark ground (#181A20) and
    /// opaque: a see-through one took on whatever the glass showed behind it, and over a bright wallpaper the
    /// selected name washed out. The ground was the panes' surface (#2C2E35) until 1.0.38; on it the default
    /// accent gave a mid blue (#3A5990, 6.97:1) on which white still read as grey. The text is white, or black
    /// where black reads better (a light accent at a high strength); one of the two always reaches 4.5:1 (WCAG AA).
    internal static (Color Fill, Color Text) Selection(Color accent, double strength)
    {
        double a = Math.Clamp(0x73 * strength, 12, 255) / 255;
        byte Mix(byte x, byte ground) => (byte)Math.Round(x * a + ground * (1 - a));
        var fill = Color.FromRgb(Mix(accent.R, 0x18), Mix(accent.G, 0x1A), Mix(accent.B, 0x20));
        return (fill, Contrast(Colors.White, fill) >= Contrast(Colors.Black, fill) ? Colors.White : Colors.Black);
    }

    /// WCAG contrast ratio of two opaque colours, 1 to 21.
    internal static double Contrast(Color x, Color y)
    {
        static double Lum(Color c)
        {
            static double Lin(byte v) { var s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        }
        double lx = Lum(x), ly = Lum(y);
        return (Math.Max(lx, ly) + 0.05) / (Math.Min(lx, ly) + 0.05);
    }

    public static Color AccentColor => Appearance.Accent;

    public void RefreshPanes()
    {
        PaneView.ShowHidden = Settings.ShowHidden;
        Left.RefreshVisibility(); Right.RefreshVisibility();
        RefreshFolderTreeVisibility();
        foreach(var card in Cards)if(card.Session.ModuleId=="archive")card.Session.Refresh();
        if(quickPreview?.ModuleId=="archive")quickPreview.Refresh();
    }

    public void ResortPanes() { foreach (var p in new[] { Left, Right }) p.SetSort(p.SortKey, p.SortDescending); }

    // 3 s after launch, then every hour — the app stays open for days.
    readonly System.Windows.Threading.DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromMinutes(60) };
    readonly System.Windows.Threading.DispatcherTimer firstUpdateTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    UpdateDialog updateDialog;

    void StartUpdateChecks()
    {
        firstUpdateTimer.Tick += async (_, _) =>
        {
            firstUpdateTimer.Stop();
            // started hidden at sign-in: What's new and an update offer wait for the window to be opened
            if (!IsVisible || startHidden)
            {
                try{await WhenVisible(updateShutdown.Token);}catch(OperationCanceledException)when(updateShutdown.IsCancellationRequested){return;}
            }
            if(updateChecksStopped)return;
            ShowWhatsNew();
            // UPDATE-04: an update setup was started for and did not install (or installed with a problem) is reported
            // with setup's reason and log. A light update handing over to the full installer (LIGHT-03) is not a failure.
            bool fullUpdate=Environment.GetCommandLineArgs().Contains("--full-update");
            Updater.Outcome outcome=null;
            try{outcome=await Updater.TakeOutcomeAsync(updateShutdown.Token);}
            catch(OperationCanceledException)when(updateShutdown.IsCancellationRequested){return;}
            if(updateChecksStopped)return;
            if(outcome!=null&&!fullUpdate)EnsureUpdateDialog().ShowInstallFailure(outcome);
            // LIGHT-03: reopened by a light update that couldn't be used: continue with the full installer
            if(fullUpdate){fullUpdateRequested=true;await CheckForUpdate(manual:true);}
            else await CheckForUpdate(manual: false);
        };
        firstUpdateTimer.Start();
        updateTimer.Tick += async (_, _) => await CheckForUpdate(manual: false);
        updateTimer.Start();
    }

    async Task WhenVisible(CancellationToken token)
    {
        var shown = new TaskCompletionSource();
        DependencyPropertyChangedEventHandler h = null;
        h = (_, _) => { if (IsVisible) { IsVisibleChanged -= h; shown.TrySetResult(); } };
        IsVisibleChanged += h;
        using var cancellation=token.Register(()=>shown.TrySetCanceled(token));
        try{await shown.Task;}finally{IsVisibleChanged-=h;}
    }

    // First launch after an update: the release notes for the version now running.
    void ShowWhatsNew()
    {
        var current = Updater.Current.ToString();
        if (Settings.LastSeenVersion == current) return;
        bool upgraded = Settings.LastSeenVersion != "";       // empty = fresh install, nothing to show
        Settings.LastSeenVersion = current;
        Settings.Save();
        if (!upgraded) return;
        OpenWhatsNew();
    }

    WhatsNewWindow whatsNewWindow;
    public void OpenWhatsNew()
    {
        if (whatsNewWindow != null) { Bring(whatsNewWindow); return; }
        whatsNewWindow = new WhatsNewWindow(this);
        whatsNewWindow.Closed += (_, _) => whatsNewWindow = null;
        whatsNewWindow.Show();
    }
    void WhatsNew_Click(object s, RoutedEventArgs e) => OpenWhatsNew();

    /// An open Settings, Help, What's new or update offer to the front. Activate alone leaves a window minimized to the taskbar
    /// where it is, so the gear did nothing then (1.0.48 report).
    static void Bring(Window w)
    {
#if DEBUG
        if(HiddenTrialPresentation.SuppressFocus(w))return;
#endif
        if (w.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(w); // as its taskbar button does: maximized again if it was
        w.Activate();
    }

    SettingsWindow settingsWindow;
    void OpenSettings()
    {
        if (settingsWindow != null) { Bring(settingsWindow); return; }
        settingsWindow = new SettingsWindow(this);
        settingsWindow.Closed += (_, _) => settingsWindow = null;
        settingsWindow.Show();
    }
    void Settings_Click(object s, RoutedEventArgs e) => OpenSettings();
    /// THERM-34: the Cooling tab's Cooler settings.
    internal void OpenCoolerSettings()
    {
        OpenSettings();
        settingsWindow?.SelectCooler();
    }
    internal void OpenStorageSettings()
    {
        OpenSettings();
        settingsWindow.SelectStorage();
    }

    HelpWindow helpWindow;
    internal void OpenHelp()
    {
        if (helpWindow != null) { Bring(helpWindow); return; }
        helpWindow = new HelpWindow(this);
        helpWindow.Closed += (_, _) => helpWindow = null;
        helpWindow.Show();
    }
    void Help_Click(object s, RoutedEventArgs e) => OpenHelp();

    // Both entry points share the visible checker and the same in-flight task.
    async void CheckUpdates_Click(object s, RoutedEventArgs e)
    {
        // UPDATE-03: the release behind the dot opens at once; otherwise this is a normal manual check
        // UPDATE-05: and asks again quietly, so a release published since the dot appeared replaces it in the window
        if (availableUpdate is { } found && updateDialog == null) { EnsureUpdateDialog().ShowRelease(found); _ = CheckForUpdate(manual: false); return; }
        UpdateButton.IsEnabled = false;
        try{await CheckForUpdate(manual:true);}
        finally{UpdateButton.IsEnabled=true;}
    }

    // A second launch sent us a folder → new tab in the active pane; a file → its folder, with the file selected
    // and the keyboard on it (PaneView.Navigate selects once the folder is read). Sent nothing (Win+E, Start menu,
    // taskbar) → just bring the existing window to the front, like switching to it.
    public void OpenFromOutside(string path)
    {
#if DEBUG
        if(S8ShellTrial.Enabled&&path=="--s8-close"){Quit();return;}
#endif
        if (startHidden) FinishHiddenStart(); // opened before the sign-in start finished drawing
        // SAB-09: a Start menu result previewed with Space: the preview window alone comes to the front
        if (path != null && path.StartsWith(PreviewRequest, StringComparison.Ordinal)) { PreviewFound(path[PreviewRequest.Length..]); return; }
        if (!IsVisible) Show(); // hidden to the notification area
        if (!string.IsNullOrEmpty(path)) OpenPath(active, path);
#if DEBUG
        if(S8ShellTrial.Enabled){CaptureShellRequest(path);return;}
        if(HiddenTrialPresentation.SuppressFocus(this))return;
#endif
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        // Win+E arrives straight from the agent now, which can't pass on the right to take focus (a
        // process started only to relay it could, at ~175 ms a press).
        TakeForeground();
        // a brief Topmost flip gets the window above others even when Windows refuses a plain Activate
        Topmost = true; Topmost = false;
        Activate();
        active.FocusList();
    }

    /// THERM-06: the taskbar readout's Settings (Settings, Thermals) and "Open Thermals page" (Performance, Thermals).
    async void OpenThermals(string what)
    {
        if (what == "settings") { OpenSettings(); settingsWindow?.SelectThermals(); }
        else if (what == "page")
        {
            if (Mode != SpecialMode.Performance) await ToggleMode(SpecialMode.Performance);
            performance.Select(PerformancePanel.Thermals);
        }
    }

    /// SAB-06: "?search=<text>" opens a new This PC tab searching the index for the text.
    internal const string SearchRequest = "?search=";
    /// SAB-09: the Start menu's See more results with its match toggles on: "?search-match=<flags>;<text>".
    internal const string MatchedSearchRequest = "?search-match=";
    /// SAB-09: Space on a Start menu search result: "?preview=<path>" shows it in Pathweft's preview window.
    internal const string PreviewRequest = "?preview=";
    /// THERM-06: the taskbar readout (Pathweft helper) asks for "?thermals=settings" or "?thermals=page".
    internal const string ThermalsRequest = "?thermals=";
    internal static string SearchRequestFor(string text, FileExplorer.Search.SearchMatchOptions match) =>
        match == FileExplorer.Search.SearchMatchOptions.None ? SearchRequest + text : MatchedSearchRequest + (int)match + ";" + text;

    /// A folder opens as a new tab; a file opens its folder with the file selected — what "show in
    /// folder" asks for (the agent passes those on from Explorer windows other programs open). A folder
    /// already open in a tab, in either pane, is switched to instead of opened twice.
    void OpenPath(PaneView pane, string path)
    {
        // SAB-06 (S6b): the Start menu's Computer and "See more results" ('?' is never in a path)
        if (path == PaneView.ThisPC) { pane.NewStartTab(); SetActive(pane); return; }
        if (path.StartsWith(SearchRequest, StringComparison.Ordinal))
        {
            pane.NewStartTab(); SetActive(pane);
            if (path.Length > SearchRequest.Length) pane.Search(path[SearchRequest.Length..]);
            return;
        }
        if (path.StartsWith(MatchedSearchRequest, StringComparison.Ordinal))
        {
            var rest = path[MatchedSearchRequest.Length..];
            int semi = rest.IndexOf(';');
            if (semi <= 0 || !int.TryParse(rest[..semi], out int flags)) return;
            pane.NewStartTab(); SetActive(pane);
            if (rest.Length > semi + 1) pane.SearchMatching(rest[(semi + 1)..], (FileExplorer.Search.SearchMatchOptions)(flags & 15));
            return;
        }
        if (path.StartsWith(ThermalsRequest, StringComparison.Ordinal))
        {
            var what = path[ThermalsRequest.Length..];
            Dispatcher.BeginInvoke(() => OpenThermals(what), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return;
        }
        // at a first start the window is shown first, so the preview opens over it
        if (path.StartsWith(PreviewRequest, StringComparison.Ordinal))
        {
            var target = path[PreviewRequest.Length..];
            Dispatcher.BeginInvoke(() => PreviewFound(target), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return;
        }
        string folder, select = null;
        try
        {
            if (File.Exists(path)) { folder = Path.GetDirectoryName(Path.GetFullPath(path)); select = Path.GetFileName(path); }
            else if (PaneView.IsRemote(path) || Directory.Exists(path)) folder = Path.GetFullPath(path);
            else { Status.Text="Location unavailable: "+path;return; }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return; }
        if (TabShowing(folder) is var (open, i))
        {
            open.ShowTab(i, select);
            SetActive(open);
            return;
        }
        pane.NewTab();
        pane.Navigate(folder, select);
    }

    /// SAB-09: a file or folder the Start menu's search found, in the preview window (Space or Esc closes it). Owned by
    /// the main window only while that is on screen, so a preview from the menu shows when Pathweft is hidden or minimized.
    void PreviewFound(string target)
    {
        int missing = 0;
        var entry = PaneView.MemberEntry(target, ref missing);
        if (missing > 0) { if (IsVisible) Status.Text = entry.Message + ": " + target; return; }
        InspectShellClass(active, entry, IsVisible && WindowState != WindowState.Minimized ? this : null, standalone: true);
    }

    /// A file found elsewhere in Pathweft (Find duplicates): its folder, with it selected, in the active pane.
    internal void ShowFile(string path)
    {
        OpenPath(active, path);
#if DEBUG
        if (!HiddenTrialPresentation.Enabled)
#endif
        { active.FocusList(); Activate(); }
    }

    /// Find duplicates in this folder (and its subfolders, if asked in the window), in a window of its own.
    void FindDuplicates(params string[] folders) => new DuplicatesWindow(this, folders).Show();

    // An explicit Explorer action bypasses the default folder verb; no watcher takes it over.
    static void OpenInExplorer(string arguments) => Process.Start("explorer.exe", arguments);

    void SidebarSplitter_DragCompleted(object s, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        Settings.SidebarWidth = SidebarColumn.ActualWidth;
        Settings.Save();
    }
    /// The split the user dragged to, read before it is lost: on closing, and before one pane takes it all.
    void KeepSplit()
    {
        if (Settings.SinglePane) return; // one pane fills the row, there is no split to keep
        var cols = PaneGrid.ColumnDefinitions;
        double total = cols[0].ActualWidth + cols[2].ActualWidth;
        if (total > 0) Settings.Split = cols[0].ActualWidth / total; // closed before layout: keep the old value
    }

    /// One pane or two. The right pane keeps its tabs while hidden and comes back where it was.
    void ApplyPanes()
    {
        var cols = PaneGrid.ColumnDefinitions;
        bool one = Settings.SinglePane;
        Right.Visibility = PaneSplitter.Visibility = one ? Visibility.Collapsed : Visibility.Visible;
        cols[1].Width = new GridLength(one ? 0 : 10);
        cols[2].MinWidth = one ? 0 : 250;
        cols[0].Width = new GridLength(one ? 1 : Settings.Split, GridUnitType.Star);
        cols[2].Width = new GridLength(one ? 0 : 1 - Settings.Split, GridUnitType.Star);
        if (one && active == Right) SetActive(Left);
        RefreshPreviewHosts(); // PREVIEW-41: one pane docks its card, two panes show one card each
        UpdateCommandStates();
        PlaceCaption();
    }

    /// <summary>The cards below the panes: full, compact (the figure and its label, nothing else), or hidden.</summary>
    public void ApplyStats()
    {
        bool full = Settings.Stats == 2;
        foreach (var e in new FrameworkElement[] { DriveIcon, FolderIcon, SelIcon, DriveBar, KindBar, StatFolderSub, SelSub })
            e.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
        foreach (var card in StatsRow.Children.OfType<Border>())
            card.Padding = full ? new Thickness(12, 9, 14, 9) : new Thickness(10, 3, 12, 3);
        StatsRow.Margin = new Thickness(0, full ? 10 : 8, 0, 0);
        UpdateStats();
    }

    /// Settings → "Close the second pane with its last tab": closing that tab hides the pane, as Ctrl+P does.
    public void ApplyCloseEmptyPane() => Right.CloseLastTab = Settings.CloseEmptyPane ? () => SetSinglePane(true) : null;

    public void SetSinglePane(bool on)
    {
        if (on == Settings.SinglePane) return;
        KeepSplit();
        Settings.SinglePane = on;
        Settings.Save();
        ApplyPanes();
        if (!on) Motion.Enter(Right); // the second pane fades in; resizing it per frame would relayout both panes every frame
        active?.FocusList();
    }

    void PaneSplitter_Reset(object s, MouseButtonEventArgs e)
    {
        var cols = ((Grid)((GridSplitter)s).Parent).ColumnDefinitions;
        cols[0].Width = cols[2].Width = new GridLength(1, GridUnitType.Star);
    }

    RecycleBinWindow recycleBin;
    void OpenRecycleBin()
    {
        if (recycleBin != null) { recycleBin.Activate(); return; }
        recycleBin = new RecycleBinWindow(this, () => { Left.Refresh(); Right.Refresh(); });
        recycleBin.Closed += (_, _) => recycleBin = null;
        recycleBin.Show();
    }

    Button SideButton(string icon, string text, string path, Action click = null)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(ShellIcon(path, icon, 16, new(0, 0, 10, 0)));
        var label = new StackPanel();
        label.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        var b = new Button { Content = grid, Style = (Style)FindResource("Side"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new(0, 1, 0, 1), ToolTip = click == null ? path : text };
        if (click != null) { b.Click += (_, _) => click(); return b; }
        b.Click += (_, _) => { active.Navigate(path); active.FocusList(); };
        b.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { active.OpenInBackgroundTab(path); e.Handled = true; } };
        return b;
    }

    // Drive rows are rebuilt from figures read off the UI thread: asking a network drive for its size
    // blocks for the best part of a second, and the numbers have to keep up with copies and deletes.
    internal record DriveRow(string Name, string Label, string Format, long Total, long Free, bool Network, string VolumeLabel, DriveType Type, string Connection="", string RemotePath="", string RawFormat="",bool CloudQuota=false,bool CloudReady=false,long MountTotal=0,long MountFree=0,long CloudUsed=-1)
    {
        internal bool Available=>Total>0||CloudReady;
        internal long Used=>CloudUsed>=0?CloudUsed:Total-Free;
    }
    internal static DriveRow WithGoogleQuota(DriveRow row,CloudVolumes.Quota quota)=>row with
    {RawFormat=row.Format,Format="Cloud",Connection="Google Drive",CloudReady=true,CloudQuota=true,MountTotal=row.Total,MountFree=row.Free,Total=quota?.Total??0,Free=quota?.Free??0,CloudUsed=quota?.Used??-1};

    internal static List<DriveRow> ReadDrives()
    {
        var rows = new List<DriveRow>();
        foreach (var d in DriveInfo.GetDrives())
            try
            {
                if (!d.IsReady)continue;
                bool net = d.DriveType == DriveType.Network;
                var remote=net?GetNetworkPath(d.Name)??"":"";
                var label=d.VolumeLabel.Length>0?d.VolumeLabel:net?"Network drive":"Local Disk";
                rows.Add(new(d.Name,label,d.DriveFormat,d.TotalSize,d.AvailableFreeSpace,net,d.VolumeLabel,d.DriveType,net?"Network":"",remote));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // drive went away mid-read
        var mounts=CloudVolumes.GoogleMounts();
        var quotas=mounts.Values.Distinct().ToDictionary(id=>id,CloudVolumes.GoogleQuota);
        var googleRoots=new HashSet<string>(mounts.Keys,StringComparer.OrdinalIgnoreCase);
        rows=rows.Select(row=>mounts.TryGetValue(row.Name,out var id)?WithGoogleQuota(row,quotas[id]):CloudVolumes.Provider(row.Name,row.RemotePath,googleRoots) is {Length:>0} provider?row with{RawFormat=row.Format,Format="Cloud",Connection=provider}:row).ToList();
        var links=DriveConnections.Read(rows.Where(d=>!d.Network&&d.Total>0&&d.Format!="Cloud").Select(d=>d.Name));
        return rows.Select(row=>links.TryGetValue(row.Name,out var link)?row with{Connection=link.Text}:row).ToList();
    }

    List<DriveRow> shownDrives = new();
    Task driveRefreshWork=Task.CompletedTask;

    void RefreshDrives()
    {
        if(!driveRefreshWork.IsCompleted||closingPreviews)return;
        driveRefreshWork=Task.Run(()=>ReadDrives()).ContinueWith(t =>
    {
        if(closingPreviews)return;
        var rows = t.Result.Where(d=>d.Available).ToList();
        Left.RefreshThisPC(t.Result);Right.RefreshThisPC(t.Result);
        if (rows.SequenceEqual(shownDrives)) return; // nothing moved: leave the buttons alone
        bool plugged = !rows.Select(d => (d.Name, d.VolumeLabel)).SequenceEqual(shownDrives.Select(d => (d.Name, d.VolumeLabel)));
        shownDrives = rows;
        Drives.Children.Clear();
        foreach (var d in rows) Drives.Children.Add(DriveButton(d));
        if (plugged) ShowDriveNodes(); // only when drives came or went: rebuilding closes opened branches
        UpdateStats();
    }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // OneCommander-style drive row: "C:  Label        used / total GB" with a usage bar under it.
    Button DriveButton(DriveRow d)
    {
        double used = d.Used, frac = DrivePresentation.UsedPercent(d.Total,d.Free)/100;
        var label = d.RemotePath.Length>0?d.Label+" ("+d.RemotePath+")":d.Label;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition());
        g.RowDefinitions.Add(new RowDefinition());
        var icon = ShellIcon(d.Name, d.Network ? "\uE968" : "\uEDA2", 16, new(0, 0, 8, 0));
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        name.Inlines.Add(new System.Windows.Documents.Run(d.Name.TrimEnd((char)92) + "  ") { FontWeight = FontWeights.SemiBold });
        name.Inlines.Add(new System.Windows.Documents.Run(label) { Foreground = (Brush)FindResource("Muted") });
        var size = new TextBlock { Margin = new(6, 0, 0, 0), Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } };
        size.Text=d.Total<=0?"Quota unavailable":d.CloudQuota?$"{used/1073741824:N0} / {d.Total/1073741824.0:N0} GiB":$"{used/1e9:N0} / {d.Total/1e9:N0} GB";
        var bar = new Grid { Height = 2, Margin = new(0, 4, 0, 1),Visibility=d.Total>0?Visibility.Visible:Visibility.Collapsed };
        bar.Children.Add(new Border { Background = Hex("#1AFFFFFF") });
        var fill = new Border { Background = DrivePresentation.Fill(d.Total,d.Free), HorizontalAlignment = HorizontalAlignment.Left };
        bar.SizeChanged += (_, e) => fill.Width = e.NewSize.Width * frac;
        bar.Children.Add(fill);
        Grid.SetColumn(name, 1); Grid.SetColumn(size, 2);
        Grid.SetRow(bar, 1); Grid.SetColumn(bar, 1); Grid.SetColumnSpan(bar, 2);
        g.Children.Add(icon); g.Children.Add(name); g.Children.Add(size); g.Children.Add(bar);
        var b = new Button { Content = g, Style = (Style)FindResource("Side"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new(0, 1, 0, 1), ToolTip = $"{d.Name}  {d.Format}  ·  {DrivePresentation.Capacity(d.Total,d.Free,d.CloudQuota)}"+(d.Connection.Length>0?" · "+d.Connection:"")+(DrivePresentation.SpaceSource(d.Connection,d.CloudQuota,d.MountTotal,d.MountFree) is { } source?"\n"+source:"") };
        b.Click += (_, _) => { active.Navigate(d.Name); active.FocusList(); };
        b.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { active.OpenInBackgroundTab(d.Name); e.Handled = true; } };
        // Windows' own menu for the drive (Properties, Eject, Format, BitLocker…), hosted as the folders' Windows menu is
        b.MouseRightButtonUp += (_, e) => { e.Handled = true; ShellMenu.Show(this, d.Name, new[] { d.Name }, rename: false); RefreshDrives(); };
        return b;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)] static extern int WNetGetConnection(string local, System.Text.StringBuilder remote, ref int len);
    internal static string GetNetworkPath(string root)
    {
        var sb = new System.Text.StringBuilder(512); int len = sb.Capacity;
        return WNetGetConnection(root.TrimEnd((char)92), sb, ref len) == 0 ? sb.ToString() : null;
    }

    // Quick access: pinned folders, one path per line in quickaccess.txt in the data folder. Since 1.0.51 there can be several
    // lists, OneCommander style, each with a name the user picks: "# name" starts one. A file without such a line (every one
    // before 1.0.51) is one list, "Quick access", and is written back the same way while that is the only list.
    static string QuickFile => Path.Combine(Settings.Dir, "quickaccess.txt");
    internal sealed class QuickList { public string Name; public List<string> Folders = new(); }
    internal const string FirstQuickList = "Quick access";
    List<QuickList> quickLists = new() { new() { Name = FirstQuickList } };
    QuickList CurrentQuickList => quickLists[Math.Clamp(Settings.QuickList, 0, quickLists.Count - 1)];
    List<string> pinned => CurrentQuickList.Folders; // the list the sidebar shows; Ctrl+D pins to it
    string pinDrag;
    Point pinDragFrom;

    internal static List<QuickList> ParseQuickLists(IEnumerable<string> lines)
    {
        var lists = new List<QuickList>();
        foreach (var line in lines.Where(l => l.Trim() != ""))
            if (line.StartsWith("# ") && line[2..].Trim() is { Length: > 0 } name) lists.Add(new QuickList { Name = name });
            else
            {
                if (lists.Count == 0) lists.Add(new QuickList { Name = FirstQuickList });
                lists[^1].Folders.Add(line);
            }
        if (lists.Count == 0) lists.Add(new QuickList { Name = FirstQuickList });
        return lists;
    }

    internal static IEnumerable<string> QuickListLines(List<QuickList> lists) =>
        lists is [{ Name: FirstQuickList } only] ? only.Folders : lists.SelectMany(q => q.Folders.Prepend("# " + q.Name));

    void LoadQuickAccess()
    {
        if (File.Exists(QuickFile)) quickLists = ParseQuickLists(File.ReadAllLines(QuickFile));
        // MENU-05: Pin to Lume is gone; its list (lume.txt, the only ecosystem file Pathweft wrote) is removed once.
        try { File.Delete(Path.Combine(Settings.Dir, "lume.txt")); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        BuildQuickAccess();
    }

    void BuildQuickAccess()
    {
        QuickAccess.Children.Clear();
        foreach (var path in pinned)
        {
            var name = Path.GetFileName(path.TrimEnd('\\'));
            var b = SideButton(PaneView.IsRemote(path) || Directory.Exists(path) ? "\uE718" : "\uE7BA", name == "" ? path : name, path); // pin / warning if gone
            void Move(int by) { int i = pinned.IndexOf(path); if (i + by >= 0 && i + by < pinned.Count) { pinned.RemoveAt(i); pinned.Insert(i + by, path); SaveQuickAccess(); } }
            (string, Action)[] own = { ("Move &up", () => Move(-1)), ("Move &down", () => Move(1)), ("&Remove from Quick access", () => { pinned.Remove(path); SaveQuickAccess(); }) };
            var menu = new ContextMenu();
            foreach (var (text, run) in own) menu.Items.Add(Item(text.Replace("&", "_"), "", "", run));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Properties", "", "", () => Properties(path)));
            b.ContextMenu = menu;
            // Settings → Right-click menu → Windows: Windows' menu for the folder, with these three on top (Rico, 1.0.53)
            b.PreviewMouseRightButtonUp += (_, e) =>
            {
                if (!Settings.NativeMenu || !(PaneView.IsRemote(path) || Directory.Exists(path))) return;
                e.Handled = true;
                ShellMenu.Show(this, Path.GetDirectoryName(path.TrimEnd('\\')) ?? path, new[] { path }, rename: false, top: own);
            };
            // drag to reorder; the sidebar's drop handler places it (SidebarSections.cs)
            b.PreviewMouseLeftButtonDown += (_, e) => { pinDrag = path; pinDragFrom = e.GetPosition(QuickAccess); };
            b.PreviewMouseMove += (_, e) =>
            {
                if (pinDrag != path || e.LeftButton != MouseButtonState.Pressed) return;
                if (Math.Abs((e.GetPosition(QuickAccess) - pinDragFrom).Y) < SystemParameters.MinimumVerticalDragDistance) return;
                pinDrag = null;
                DragDrop.DoDragDrop(b, new DataObject("PathweftPin", path), DragDropEffects.Move);
            };
            QuickAccess.Children.Add(b);
        }
        QuickHint.Visibility = pinned.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void SaveQuickAccess()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(QuickFile));
        Settings.WriteAllLines(QuickFile, QuickListLines(quickLists));
        BuildQuickAccess();
    }

    // ---- the lists themselves: from the button and the right-click on Quick access' header (SidebarSections.cs) ----
    ContextMenu QuickListsMenu()
    {
        var m = new ContextMenu();
        for (int i = 0; i < quickLists.Count; i++)
        {
            int index = i;
            bool shown = quickLists[i] == CurrentQuickList;
            var list = new MenuItem { Header = new TextBlock { Text = quickLists[i].Name }, IsChecked = shown, FontWeight = shown ? FontWeights.SemiBold : FontWeights.Normal, InputGestureText = $"{quickLists[i].Folders.Count}" };
            list.Click += (_, _) => SwitchQuickList(index);
            m.Items.Add(list);
        }
        m.Items.Add(new Separator());
        var current = CurrentQuickList;
        int at = quickLists.IndexOf(current);
        m.Items.Add(Item("New list…", "\uE710", "", () =>
        {
            if (PromptDialog.Ask(this, "New Quick access list", "Name of the list", "New list", "Create") is not { } name) return;
            quickLists.Insert(at + 1, new QuickList { Name = name });
            SwitchQuickList(at + 1);
        }));
        m.Items.Add(Item($"Rename “{current.Name}”…", "\uE8AC", "", () =>
        {
            if (PromptDialog.Ask(this, "Rename list", "Name of the list", current.Name, "Rename", selectAll: true) is not { } name) return;
            current.Name = name;
            SwitchQuickList(at);
        }));
        m.Items.Add(Item("Move list up", "\uE74A", "", () => MoveQuickList(at, at - 1), at > 0));
        m.Items.Add(Item("Move list down", "\uE74B", "", () => MoveQuickList(at, at + 1), at < quickLists.Count - 1));
        m.Items.Add(Item($"Delete “{current.Name}”…", "\uE74D", "", () =>
        {
            if (current.Folders.Count > 0 && PromptDialog.Choose(this, $"Delete the list “{current.Name}”?",
                    $"Its {current.Folders.Count} folder{(current.Folders.Count == 1 ? "" : "s")} leave Quick access; the folders themselves stay where they are.", "Delete", "Cancel") != 0) return;
            quickLists.Remove(current);
            SwitchQuickList(Math.Min(at, quickLists.Count - 1));
        }, quickLists.Count > 1));
        return m;
    }

    void SwitchQuickList(int index)
    {
        Settings.QuickList = index;
        Settings.Save();
        SaveQuickAccess();
        BuildSidebar(); // the section's title is the list's name
    }

    void MoveQuickList(int from, int to)
    {
        var list = quickLists[from];
        quickLists.RemoveAt(from);
        quickLists.Insert(to, list);
        SwitchQuickList(to);
    }

    // Pins the selected folders, or the current folder if no folder is selected.
    void PinSelected()
    {
        var dirs = active.Selected.Where(e => e.IsDir).Select(e => e.Path).DefaultIfEmpty(active.Dir);
        var added = dirs.Where(d => d != PaneView.ThisPC && !pinned.Contains(d, StringComparer.OrdinalIgnoreCase)).ToList(); // This PC is in Favorites
        if (added.Count == 0) { Status.Text = $"Already in {CurrentQuickList.Name}"; return; }
        pinned.AddRange(added);
        SaveQuickAccess();
        Status.Text = $"Pinned {string.Join(", ", added.Select(Path.GetFileName))} to {CurrentQuickList.Name}";
    }

    // Windows' own icon for a path (folder, drive, network drive, special folder), cached per path;
    // the Fluent glyph only if the shell has nothing.
    static readonly Dictionary<string, ImageSource> shellIcons = new(StringComparer.OrdinalIgnoreCase);
    public static FrameworkElement ShellIcon(string path, string fallbackGlyph, double size, Thickness margin)
    {
        var box = new Grid { Width = size, Height = size, Margin = margin, VerticalAlignment = VerticalAlignment.Center };
        var glyph = new TextBlock { Text = fallbackGlyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = Hex("#EBCB7A"), FontSize = size * 0.9, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        box.Children.Add(glyph);

        void Show(ImageSource img)
        {
            if (img == null) return;
            var image = new Image { Source = img, Width = size, Height = size, SnapsToDevicePixels = true };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            box.Children.Add(image);
            glyph.Visibility = Visibility.Collapsed;
        }

        if (shellIcons.TryGetValue(path, out var cached)) { Show(cached); return box; }

        // Asking the shell blocks — on a network path for the best part of a second — so it happens
        // off the UI thread and the glyph stands in until the icon arrives.
        var dispatcher = box.Dispatcher;
        IconQueue.Add(() =>
        {
            var img = Thumbnails.Get(path, 32, iconOnly: true);
            dispatcher.BeginInvoke(() => { shellIcons[path] = img; Show(img); });
        });
        return box;
    }

    // One STA thread for every sidebar and tab icon. A thread each cost the UI thread 259 ms of Thread.Start across
    // ~13 icons at startup on a throttled CPU (1.0.44).
    // ponytail: one thread, so a slow network drive's icon holds up the icons queued after it; a small pool if that shows
    static readonly System.Collections.Concurrent.BlockingCollection<Action> IconQueue = StartIconThread();
    static System.Collections.Concurrent.BlockingCollection<Action> StartIconThread()
    {
        var queue = new System.Collections.Concurrent.BlockingCollection<Action>();
        var thread = new Thread(() => { foreach (var work in queue.GetConsumingEnumerable()) work(); }) { IsBackground = true, Name = "Shell icons" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return queue;
    }

    // Parsed once per colour and frozen: rows ask for their icon and age colours as they are built, and a fresh
    // parse per row was part of drawing the first lists (1.0.44). Frozen brushes are also cheaper to draw.
    public static Brush Hex(string c) => Appearance.Brush(c);

    public static string Fmt(long b)
    {
        string[] u = { "bytes", "KB", "MB", "GB", "TB" };
        double v = b; int i = 0;
        while (v >= 1000 && i < u.Length - 1) { v /= 1000; i++; }
        return i == 0 ? $"{b} bytes" : $"{v:0.#} {u[i]}";
    }

    void SetActive(PaneView p)
    {
        active = p;
        Left.SetActive(p == Left);
        Right.SetActive(p == Right);
        UpdateStats();
        UpdateCommandStates();
        PreviewFollow();
    }

    string publishedFolder, shownDir;
    readonly System.Windows.Threading.DispatcherTimer driveTimer = new() { Interval = TimeSpan.FromSeconds(10) };

    void UpdateStats()
    {
        UpdateSpaceCommandState();
        if (active?.Dir is not { Length: > 0 } dir)
        {
            DriveCard.Visibility=FolderCard.Visibility=SelectionCard.Visibility=Visibility.Collapsed;
            ArrangeStats();return;
        }
        // Only when the folder actually changed: the 10 s refresh would otherwise wipe whatever message
        // the status bar is showing ("Path copied", "Pinned …").
        if (dir != shownDir) { shownDir = dir; Status.Text = dir == PaneView.ThisPC ? "This PC" : dir; }
        bool bareServer = dir.StartsWith(@"\\") && !dir.Trim('\\').Contains('\\') || PaneView.IsVirtual(dir); // not a folder a dialog can open
        if (dir != publishedFolder && !bareServer && Settings.Profile == null && Settings.Portable == null) // a test or portable copy leaves the installed one's folder alone
        {
            // for Ctrl+G in Open/Save dialogs (Agent.cs)
            publishedFolder = dir;
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Agent.StateKey);
            key.SetValue("CurrentFolder", dir);
        }
        bool content=active.InSearch||dir!=PaneView.ThisPC&&!(dir.StartsWith(@"\\")&&!dir.Trim('\\').Contains('\\'));
        // Hidden cards need no folder or selection figures; ApplyStats runs this again when they return.
        if (Settings.Stats != 0) { ShowFolderStats(content); ShowSelectionStats(content); }
        if (bin.Count > 0) ShowBinTarget();

        // The figures come from the drive rows, read off the UI thread every 10 s and after every copy or
        // delete: asking a network drive here cost up to 177 ms, once per folder whose size came in.
        var root = dir.StartsWith(@"\\") ? null : Path.GetPathRoot(dir);
        if (shownDrives.FirstOrDefault(r => r.Name.Equals(root, StringComparison.OrdinalIgnoreCase)) is not {Total:>0} d)
        {
            DriveCard.Visibility = Visibility.Collapsed;
            ArrangeStats();return;
        }
        DriveCard.Visibility = Visibility.Visible;
        double used = d.Total > 0 ? (double)(d.Total - d.Free) / d.Total : 0;
        StatDrive.Text = d.Name.TrimEnd('\\') + (d.VolumeLabel != "" ? "  " + d.VolumeLabel : "");
        StatFs.Text = $"  ·  {d.Format}{(d.Network ? " · network" : "")}";
        StatFree.Text = DrivePresentation.Size(d.Free,d.CloudQuota);
        StatUsed.Text = $"   ·   {DrivePresentation.Size(d.Used,d.CloudQuota)} of {DrivePresentation.Size(d.Total,d.CloudQuota)} used";
        DriveCard.ToolTip=d.CloudQuota?DrivePresentation.CloudSource:d.Connection=="Tresorit"?DrivePresentation.TresoritSource:null;
        DrivePct.Text = $"{used * 100:0}% full";
        DriveBar.ColumnDefinitions[0].Width = new GridLength(used, GridUnitType.Star);
        DriveBar.ColumnDefinitions[1].Width = new GridLength(1 - used, GridUnitType.Star);
        bool full = DrivePresentation.Warning(d.Total,d.Free)==2;
        var colour = DrivePresentation.Fill(d.Total,d.Free);
        DriveFill.Background = DriveIcon.Foreground = colour;
        DrivePct.Foreground = full ? colour : (Brush)FindResource("Muted");
        DriveFill.Effect = full ? FullGlow : null;
        ArrangeStats();
    }

    void ArrangeStats()
    {
        RefreshPerformance();
        bool drive=DriveCard.Visibility==Visibility.Visible,folder=FolderCard.Visibility==Visibility.Visible,selection=SelectionCard.Visibility==Visibility.Visible;
        StatsRow.ColumnDefinitions[0].Width=drive?new GridLength(1.25,GridUnitType.Star):new GridLength(0);
        StatsRow.ColumnDefinitions[1].Width=new GridLength(drive&&(folder||selection)?10:0);
        StatsRow.ColumnDefinitions[2].Width=folder?new GridLength(1,GridUnitType.Star):new GridLength(0);
        StatsRow.ColumnDefinitions[3].Width=new GridLength(folder&&selection?10:0);
        StatsRow.ColumnDefinitions[4].Width=selection?new GridLength(1,GridUnitType.Star):new GridLength(0);
        Motion.SetShown(StatsRow,!maintenanceVisible&&!PerformanceMode&&!NetworkMode&&Settings.Stats!=0&&(drive||folder||selection));
    }

    readonly System.Windows.Media.Effects.DropShadowEffect FullGlow = Frozen(new() { Color = Color.FromRgb(0xF2, 0x40, 0x52), BlurRadius = 6, ShadowDepth = 0, Opacity = 0.5 });
    static System.Windows.Media.Effects.DropShadowEffect Frozen(System.Windows.Media.Effects.DropShadowEffect e) { e.Freeze(); return e; }

    // The folder: its size, what it holds, and a bar of what that is by kind — the same colours as the
    // file icons in the list. Rebuilt only when the mix changes, not at every selection change.
    static readonly Dictionary<string, string> KindNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["#EBCB7A"] = "Folders", ["#EB78B4"] = "Images", ["#EF9348"] = "Video", ["#A78DF2"] = "Audio", ["#E6BE2A"] = "Archives",
        ["#3EC996"] = "Programs", ["#44B8EC"] = "Code", ["#EF7777"] = "PDF", ["#9CA3AF"] = "Other",
    };
    string kindsShown;

    void ShowFolderStats(bool applicable)
    {
        if(!applicable){FolderCard.Visibility=Visibility.Collapsed;return;}
        if(active.SpaceAnalyzing)
        {
            var summary=active.SpaceSummary;FolderCard.Visibility=Visibility.Visible;
            StatFolder.Text=Fmt(summary.Bytes);StatFolderSub.Text=active.SpaceCountsKnown?$"{summary.Folders:N0} folders · {summary.Files:N0} files · {summary.Status}":"Indexed logical total · item counts unavailable";
            KindBar.Children.Clear();KindBar.ColumnDefinitions.Clear();kindsShown=null;return;
        }
        var all = active.Items.ToList();
        FolderCard.Visibility=all.Count>0?Visibility.Visible:Visibility.Collapsed;
        int folders = all.Count(e => e.IsDir);
        bool unknown=all.Any(e=>e.DisplaySize==-1);
        StatFolder.Text = unknown ? active.FolderTotal>0?Fmt(active.FolderTotal)+"+":"measuring…" : Fmt(active.FolderTotal);
        StatFolderSub.Text = $"{folders} folder{(folders == 1 ? "" : "s")} · {all.Count - folders} file{(all.Count - folders == 1 ? "" : "s")}"
                             + (unknown ? " · measuring…" : "");
        var kinds = all.Where(e => e.DisplaySize > 0 && !e.IsLinkFolder).GroupBy(e => e.KindColor).Select(g => (Color: g.Key, Bytes: g.Sum(e => e.DisplaySize)))
                       .OrderByDescending(k => k.Bytes).ToList();
        long total = kinds.Sum(k => k.Bytes);
        var signature = string.Join("|", kinds.Select(k => $"{k.Color}:{k.Bytes * 200 / Math.Max(1, total)}"));
        if (signature == kindsShown) return;
        kindsShown = signature;
        KindBar.Children.Clear();
        KindBar.ColumnDefinitions.Clear();
        foreach (var (color, bytes) in kinds.Where(k => k.Bytes * 100 >= total)) // slivers under 1% would be noise
        {
            KindBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(bytes, GridUnitType.Star) });
            var part = new Border { Background = Hex(color), Margin = new(0, 0, 1, 0) };
            Grid.SetColumn(part, KindBar.ColumnDefinitions.Count - 1);
            KindBar.Children.Add(part);
        }
        KindBar.ToolTip = total == 0 ? null : string.Join("\n", kinds.Select(k =>
            $"{(KindNames.TryGetValue(k.Color, out var n) ? n : "Other")}   {100.0 * k.Bytes / total:0}%   {Fmt(k.Bytes)}"));
    }

    // The selection when there is one; otherwise the most recent change in the folder — what you are
    // usually looking for in Downloads or a project folder.
    void ShowSelectionStats(bool applicable)
    {
        if(!applicable){SelectionCard.Visibility=Visibility.Collapsed;return;}
        var sel = active.Selected;
        if (sel.Count > 0)
        {
            SelectionCard.Visibility=Visibility.Visible;
            // one row: its own size (a link folder's is the folder it points to); several: what they add to this folder
            long bytes = sel.Count == 1 ? Math.Max(0, sel[0].DisplaySize) : sel.Sum(e => e.CountedSize), folder = active.FolderTotal;
            SelIcon.Text = "\uE8B3";
            SelTitle.Text = sel.Count == 1 ? "Selected" : $"{sel.Count} selected";
            SelValue.Text = sel.Any(e => e.DisplaySize == -1) ? (sel.Count == 1 ? "measuring…" : Fmt(bytes) + "+") : Fmt(bytes); // retain the last known number while refreshing
            SelSub.Text = sel.Count == 1 ? sel[0].Name : folder > 0 ? $"{100.0 * bytes / folder:0.#}% of this folder" : "";
            return;
        }
        var newest = active.Items.Where(e => e.Modified != default).MaxBy(e => e.LastChange); // COLS-06: a folder's latest change inside it
        SelectionCard.Visibility=newest!=null?Visibility.Visible:Visibility.Collapsed;
        SelIcon.Text = "\uE823"; // clock
        SelTitle.Text = "Latest change";
        SelValue.Text = newest == null ? "—" : Ago(newest.LastChange);
        SelSub.Text = newest?.Name ?? "";
    }

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        return d.TotalMinutes < 1 ? "just now"
            : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min ago"
            : d.TotalDays < 1 ? $"{(int)d.TotalHours} h ago"
            : d.TotalDays < 2 ? "yesterday"
            : d.TotalDays < 60 ? $"{(int)d.TotalDays} days ago"
            : t.ToString("d MMM yyyy");
    }

    // Copy/move through the Ferry engine; delete still goes to the Recycle Bin via the VB API.
    readonly System.Collections.ObjectModel.ObservableCollection<Job> jobs = new();

    void Transfer(bool move)
    {
        // an archive that can't be changed says why at once, rather than through a failed job
        if (RemoteAddress.IsRemote(active.Dir) || RemoteAddress.IsRemote(Other.Dir)) // BROWSE-09
        {
            if (PaneView.IsVirtual(Other.Dir) && !RemoteAddress.IsRemote(Other.Dir)) { Status.Text = "Open a folder in the other pane to copy there"; return; }
            RemoteTransfer(active.Selected.Where(e => !e.IsUp).Select(e => e.Path).ToList(), Other.Dir, move); return;
        }
        string sourceReason = move && active.ArchiveRoot is { } source ? Archive.ChangeReason(source.Archive) : "";
        string targetReason = PaneView.ArchiveOf(Other.Dir) is { } target ? Archive.ChangeReason(target.Archive) : "";
        if (sourceReason.Length > 0 || targetReason.Length > 0) { Status.Text = sourceReason.Length > 0 ? sourceReason : targetReason; return; }
        SubmitShaped(active, active.Selected, Other.Dir, move);
    }

    /// OPUS-03: items picked from below the folder shown (expanded folders, a flat view, search results) go
    /// either with the folders between (Keep folder structure, relative to the folder shown) or all into the
    /// destination itself (Flatten). The choice is asked each time; each part is an ordinary transfer.
    internal void SubmitShaped(PaneView p, List<Entry> sel, string dest, bool move)
    {
        var paths = sel.Select(e => e.Path).ToList();
        string root = p.Dir.TrimEnd('\\');
        string RelativeParent(string path) => Path.GetRelativePath(root, Path.GetDirectoryName(path.TrimEnd('\\')) ?? root) is var r && r != "." ? r : "";
        bool below = p.ShownCollection == null && !RemoteAddress.IsRemote(dest) && !PaneView.IsVirtual(root) && p.SelectionIsNested(sel)
            && paths.All(s => s.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) && paths.Select(RelativeParent).Any(r => r.Length > 0);
        if (!below) { Submit(paths, dest, move); return; }
        int choice = PromptDialog.Choose(this, $"{(move ? "Move" : "Copy")} {paths.Count:N0} items from folders below {root}?",
            $"Keep folder structure recreates the folders between {root} and each item in {dest}. Flatten puts every item directly in {dest}.",
            "Keep folder structure", "Flatten", "Cancel");
        if (choice == 1) { Submit(paths, dest, move); return; }
        if (choice != 0) return;
        foreach (var group in paths.GroupBy(RelativeParent, StringComparer.OrdinalIgnoreCase))
        {
            var target = group.Key.Length == 0 ? dest : Path.Combine(dest, group.Key);
            try { Directory.CreateDirectory(target); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = $"Couldn't create {target}: {ex.Message}"; return; }
            Submit(group.ToList(), target, move, ask: false);
        }
    }

    /// `ask`: a move that gathers items from several folders into one (search results dropped on the search's own
    /// folder, say) is confirmed first, naming where it all goes. Off where gathering is the point (Drop bin, Undo).
    /// `names`: the exact name each source gets there (Undo, putting back names changed by Keep both). `journal`: Ferry
    /// writes down each arrival as it happens, for Undo after a crash (FileOps.ReadJournal); off for Undo's own moves.
    internal Job Submit(List<string> sources, string dest, bool move, bool ask = true, IReadOnlyDictionary<string, string> names = null, bool journal = true)
    {
        if (closingPreviews || sources.Count == 0 || dest == PaneView.ThisPC) return null;
        if (RemoteAddress.IsRemote(dest) || sources.Any(RemoteAddress.IsRemote)) { RemoteTransfer(sources, dest, move); return null; } // BROWSE-09
        // Moving items into the folder they are already in does nothing, as in Explorer: no transfer and no
        // "already in this folder" failure card (1.1.101 showed one after a click turned into a drag).
        if (move)
        {
            string into = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dest));
            sources = sources.Where(s => !string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(s))), into, StringComparison.OrdinalIgnoreCase)).ToList();
            if (sources.Count == 0) return null;
        }
        if (ask && !ArchivePasswords(sources)) return null;
        if (move && ask && sources.Select(s => Path.GetDirectoryName(s.TrimEnd('\\'))).Distinct(StringComparer.OrdinalIgnoreCase).Count() is var folders and > 1
            && PromptDialog.Choose(this, $"Move {sources.Count:N0} items from {folders:N0} folders into one folder?", "All of them go into " + dest, "Move", "Cancel") != 0) return null;
        Settings.Bump(Settings.RecentDestinations, dest, Settings.DestinationsMax); // for Copy to / Move to
        bool archive = PaneView.ArchiveOf(dest) != null || sources.Any(s => PaneView.ArchiveOf(s) is { Inner.Length: > 0 });
        var released = move ? ReleasePreviews(sources) : null; // PREVIEW-42: a move waits for the previews to let go
        var job = Ferry.Submit(sources, dest, move, archive ? Archive.Transfer : null, archive ? (move ? "Move archive entries" : "Copy archive entries") : null, names, !archive && journal ? Path.Combine(JournalDir, $"{Guid.NewGuid():N}.txt") : null, released);
        if (released != null) _ = job.Completion.ContinueWith(_ => Dispatcher.BeginInvoke(() => EndPreviewHold(sources)), TaskScheduler.Default);
        return TrackSubmittedJob(job);
    }

    Job TrackSubmittedJob(Job job)
    {
        if (job.ArchiveOperation) lastArchiveJob = job;
        job.Seq = ++jobSeq;
        job.Hue = Hex(JobHues[(jobSeq - 1) % JobHues.Length]);
        jobs.Insert(0, job);
        WatchJobs();
        ShowTransfers(activate: false); // the keyboard stays in the list
        return job;
    }

    // ---- the Transfers window: every copy and move, apart from the panes (under them it took the files' room) ----
    // On top the total speed and a chart as wide as the window, each running job a band in its own colour; under it the
    // jobs in three sections, what needs you first, then what runs, then what is done (each card edged in its colour).
    Window transfersWindow;
    readonly HashSet<Job> askedForward = new(); // a job's conflicts bring the window forward once
    TotalChart totalChart;
    TextBlock totalSpeed, totalLegend, totalProcessed;
    FrameworkElement transfersTop;
    System.Windows.Data.ListCollectionView jobView;
    readonly Dictionary<Job, int> shownState = new();
    int jobSeq;
    static readonly string[] JobHues = { "#4C8DFF", "#64C3A3", "#E89A7F", "#E694B0", "#ADA8E6", "#F1C37A" };

    void ShowTransfers(bool activate)
    {
#if DEBUG
        if (HiddenTrialPresentation.Enabled) activate = false;
#endif
        if (transfersWindow == null)
        {
            jobView = new System.Windows.Data.ListCollectionView(jobs);
            jobView.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(Job.StateOrder), System.ComponentModel.ListSortDirection.Ascending));
            jobView.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(Job.Seq), System.ComponentModel.ListSortDirection.Descending));
            var list = new ItemsControl { ItemTemplate = (DataTemplate)FindResource("JobCard"), ItemsSource = jobView };

            totalSpeed = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 12, 0) };
            totalSpeed.ToolTip="Combined transfer throughput";
            totalLegend = new TextBlock { Foreground = (Brush)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 0, 0, 5), TextTrimming = TextTrimming.CharacterEllipsis };
            totalProcessed = new TextBlock { Name="TransferProcessed", Foreground=(Brush)FindResource("Muted"), VerticalAlignment=VerticalAlignment.Center, Margin=new(12,0,0,0) };
            var figures = new Grid();
            figures.ColumnDefinitions.Add(new ColumnDefinition());
            figures.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
            Grid.SetColumn(totalProcessed,1);
            figures.Children.Add(totalSpeed); figures.Children.Add(totalProcessed);
            var top = new StackPanel { Margin = new(0,0,0,8) };
            top.Children.Add(figures); top.Children.Add(totalLegend);
            totalChart = new TotalChart { Height = 110, Margin = new(0,0,0,12) }; // as wide as the window, whatever its size

            var root = new DockPanel { Background = Tint(),Margin=(Thickness)FindResource("AuxiliaryMargin") };
            DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(totalChart, Dock.Top);
            root.Children.Add(top); root.Children.Add(totalChart);
            root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });
            transfersTop = top;
            var w = transfersWindow = new Window
            {
                // as tall as its cards: one copy, one card's height; it grows as more come, up to most of the screen, then scrolls
                // (Rico and the user, 1.0.61: a big empty window around one card looked wrong). Resizing it by hand keeps that size.
                Title = "Transfers — Pathweft", Owner = this, Width = 640, SizeToContent = SizeToContent.Height, MinWidth = 460, MinHeight = 120,
                MaxHeight = SystemParameters.WorkArea.Height * 0.8,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = true, Background = Brushes.Transparent,
                Foreground = Hex("#E8EEF6"), FontFamily = FontFamily, FontSize = 12, Content = root,
            };
            w.SourceInitialized += (_, _) => ApplyAcrylic(w);
            AuxiliaryWindows.Prepare(w,root);
#if DEBUG
            HiddenTrialPresentation.Prepare(w);
#endif
            // closing only hides it: the jobs go on, and the Transfers button or the next copy brings it back
            w.Closing += (_, e) => { if (!quitting && IsLoaded) { e.Cancel = true; w.Hide(); } };
            w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { w.Hide(); e.Handled = true; } };
            jobs.CollectionChanged += (_, _) =>
            {
                TransfersButton.Visibility = jobs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                TransfersButton.ToolTip=jobs.Count>1?$"Transfers ({jobs.Count})":"Transfers";
                System.Windows.Automation.AutomationProperties.SetName(TransfersButton,(string)TransfersButton.ToolTip);
                UpdateCommandSpacing();
                if (jobs.Count == 0) { w.Hide(); totalChart.Clear(); } // the last one dismissed
            };
            TransfersButton.Visibility = Visibility.Visible;
            UpdateTransfers();
        }
        if (transfersWindow.WindowState == WindowState.Minimized) transfersWindow.WindowState = WindowState.Normal;
        if (!transfersWindow.IsVisible) { transfersWindow.ShowActivated = activate || transfersWindow.WindowState == WindowState.Maximized; transfersWindow.Show(); } // WPF throws showing a maximized window without focus
        else if (activate) transfersWindow.Activate();
    }

    /// Ten times a second: the total and its chart, and each job moved to its section when its state changed.
    void UpdateTransfers()
    {
        if (transfersWindow == null) return;
        var running = jobs.Where(j => j.Copying).ToList();
        if (running.Count > 0) totalChart.Add(Environment.TickCount64, running);
        double total = running.Sum(j => j.Rate);
        // the speed and its chart while something runs (and the chart once it has something to draw); after that just the cards
        bool busy = jobs.Any(j => j.Active);
        transfersTop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        totalChart.Visibility = busy && totalChart.HasData ? Visibility.Visible : Visibility.Collapsed;
        totalSpeed.Text = running.Count > 0 ? $"{Fmt((long)total)}/s" : jobs.Any(j => j.HasConflicts) ? "Review replacements" : jobs.Any(j=>j.Phase==Phase.Scanning)?"Scanning files…":jobs.Any(j => j.Active) ? "Queued" : "Done";
        totalProcessed.Text=Fmt(jobs.Where(j=>j.Active).Sum(j=>j.DoneBytes));
        totalLegend.Visibility=running.Count>1?Visibility.Visible:Visibility.Collapsed;
        totalLegend.Inlines.Clear();
        foreach (var j in running.Count>1?running:new List<Job>())
        {
            if (totalLegend.Inlines.Count > 0) totalLegend.Inlines.Add(new System.Windows.Documents.Run("   "));
            totalLegend.Inlines.Add(new System.Windows.Documents.Run("■ ") { Foreground = j.Hue });
            totalLegend.Inlines.Add(new System.Windows.Documents.Run($"{j.Where} {Fmt((long)j.Rate)}/s"));
        }
        bool moved = false;
        foreach (var j in jobs) if (!shownState.TryGetValue(j, out var was) || was != j.StateOrder) { shownState[j] = j.StateOrder; moved = true; }
        if (moved) jobView.Refresh();
    }

    void Transfers_Click(object s, RoutedEventArgs e) => ShowTransfers(activate: true);

    // The bars move every frame, the figures and the chart ten times a second. A 100 ms timer moved the bars in
    // visible jumps (9 steps a second, up to 390 ms apart while the UI thread was busy).
    bool watchingJobs;
    TimeSpan jobsRefreshed;
    void WatchJobs()
    {
        if (watchingJobs) return;
        watchingJobs = true;
        jobsRefreshed = TimeSpan.Zero;
        CompositionTarget.Rendering += JobFrame;
    }

    void JobFrame(object s, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        bool full = now - jobsRefreshed >= TimeSpan.FromMilliseconds(100);
        if (full) jobsRefreshed = now;
        foreach (var j in jobs) if (full) j.Refresh(); else if (j.Active) j.RefreshBars();
        // a question waits (files already there): the window comes forward with it, once per job
        if (full) foreach (var j in jobs) if (j.HasConflicts && askedForward.Add(j)) ShowTransfers(activate: true);
        if (full) UpdateTransfers();
        if (full && !jobs.Any(j => j.Active)) { CompositionTarget.Rendering -= JobFrame; watchingJobs = false; }
    }

    void JobDone(Job job) => Dispatcher.BeginInvoke(() =>
    {
        job.Refresh();
        UpdateTransfers(); // into Done
        var undoTask = RememberJob(job);
        undoWork.Add(undoTask);
        ObserveUndo(undoTask);
        _ = RecordJob(job, undoTask); // OPUS-05: kept after the card closes
        // what was pasted or dropped is selected where it arrived, the first of it in sight with the keyboard on it,
        // instead of somewhere among the folder's other hundred files (Rico, 1.0.61)
        if (job.Finished)
        {
            var arrived = job.Arrivals ?? (job.Successful ? job.Sources.Select(s => Path.GetFileName(job.Duplicates.GetValueOrDefault(s) ?? s.TrimEnd('\\'))).Where(n => n != "").ToList() : new List<string>());
            foreach (var pane in new[] { Left, Right })
                if (pane.Dir.TrimEnd('\\').Equals(job.Destination.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) pane.SelectAfterRefresh(arrived, focus: pane == active);
        }
        Left.Refresh(); Right.Refresh();
        RefreshDrives(); UpdateStats(); // a finished copy or move changes what's free
        // Completion owns dismissal, after Undo and arrival selection. Explicit
        // clean cancellation dismisses only after the worker actually finishes.
        if(job.Successful||job.DismissWhenCancelled&&job.Phase==Phase.Cancelled&&!job.HasTransferErrors)DismissJob(job);
    });

    async void ObserveUndo(Task task)
    {
        try { await task; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { Status.Text = "Undo history unavailable: " + error.Message; }
        finally { undoWork.Remove(task); }
    }

    void ConflictTable_SizeChanged(object sender,SizeChangedEventArgs args)
    {
        var list=(ListView)sender;
        if(list.View is GridView grid)grid.Columns[0].Width=Math.Max(100,list.ActualWidth-324);
    }

    static Job JobOf(object sender) => (Job)((FrameworkElement)sender).DataContext;
    void JobPause_Click(object s, RoutedEventArgs e) { var j = JobOf(s); if (j.Paused) j.Resume(); else j.Pause(); }
    void JobCancel_Click(object s, RoutedEventArgs e){var job=JobOf(s);job.DismissWhenCancelled=true;job.Cancel();}
    void JobDismiss_Click(object s, RoutedEventArgs e) => DismissJob(JobOf(s));
    void DismissJob(Job job)
    {
        jobs.Remove(job);askedForward.Remove(job);shownState.Remove(job);jobUndo.Remove(job);
        if(watchingJobs&&!jobs.Any(item=>item.Active))
        {
            CompositionTarget.Rendering-=JobFrame;watchingJobs=false;
        }
    }
    void JobResolve_Click(object s, RoutedEventArgs e) => JobOf(s).Resolve(Enum.Parse<Choice>((string)((Button)s).CommandParameter));

    // Clipboard in Explorer's own format (CF_HDROP + Preferred DropEffect), so copy/paste works both ways.
    Task clipboardOperation = Task.CompletedTask;
    const string ArchiveClipboardFormat = "Pathweft.ArchiveSelection.v1";
#if DEBUG
    uint lastOwnedClipboardSequence;
    string s4ClipboardFixtureRoot;
#endif
    sealed record ArchiveClipboard(string Token, string[] Paths, bool Move);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    void ClipboardPut(bool cut) => clipboardOperation = PutClipboard(cut);
    async Task PutClipboard(bool cut)
    {
        try
        {
        var pane = active;
        var sel = pane.Selected;
        if (sel.Count == 0) return;
        if (pane.IsRemoteFolder) { Status.Text = "Remote items are not files on this PC: use Copy to other pane (F5) or Move (F6)"; return; }
        uint expectedSequence = GetClipboardSequenceNumber();
        string[] files = null; byte[] archiveSelection = null;
        var at = pane.ArchiveRoot;
        if (at != null)
        {
            if (cut && !Archive.CanChange(at.Value.Archive)) { Status.Text = "This archive is read-only; use Copy."; return; }
            if (!ArchivePasswords(sel.Select(e => e.Path))) return; // asked now: other apps' paste can't show it
            archiveSelection = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new ArchiveClipboard(Guid.NewGuid().ToString("N"), sel.Select(e => e.Path).ToArray(), cut));
        }
        else
        {
            files = sel.Select(x => x.Path).ToArray();
        }
        // Published at once, as in Explorer: Pathweft panes paste archive items straight from the
        // archive, and other apps get the files only when they ask for them (RenderArchiveFiles);
        // both extract through a Transfers job.
        bool delayFiles = at != null && !cut;
        uint ownedSequence = WriteTransferClipboard(files, archiveSelection, cut, expectedSequence, delayFiles);
        pendingArchiveExport = delayFiles ? (sel.Select(e => e.Path).ToList(), ownedSequence) : null;
#if DEBUG
        lastOwnedClipboardSequence = ownedSequence;
#endif
        // FilePilot/Explorer-style: a cut item's icon stays dimmed until it's pasted or something else is cut/copied
        PaneView.SetCut(cut ? sel.Select(x => x.Path) : Array.Empty<string>(), Left, Right);
        Status.Text = $"{(cut ? "Cut" : "Copied")} {sel.Count} item(s)" + (cut && at != null ? " · paste into a Pathweft pane" : "");
        await Task.CompletedTask;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException or InvalidOperationException or NotSupportedException)
        { Status.Text = "Clipboard copy failed: " + ex.Message; }
    }

    /// Into the folder shown, or into `folder` (right-click → Paste on a folder or a shortcut to one, as in Explorer).
    void ClipboardPaste(string folder = null)
    {
        List<string> files; bool move; uint sequence;
        if (HasArchiveClipboard())
        {
            ArchiveClipboard selection;
            try { selection = ReadArchiveClipboard(out sequence); }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException) { Status.Text = "Invalid or unavailable archive clipboard data: " + ex.Message; return; }
            if (selection?.Paths is not { Length: > 0 }) return;
            files = selection.Paths.ToList(); move = selection.Move;
        }
        else
        {
            try { (files, move) = ReadFileClipboard(out sequence); }
            catch (IOException ex) { Status.Text = ex.Message; return; }
            if (files.Count == 0) return;
        }
        var into = folder ?? active.Dir;
#if DEBUG
        if (s4ClipboardFixtureRoot != null && files.Any(path => !Path.GetFullPath(path).StartsWith(s4ClipboardFixtureRoot + "\\", StringComparison.OrdinalIgnoreCase)))
        { Status.Text = "Verification paste refused unrelated clipboard contents; current clipboard preserved."; return; }
#endif
        var job = Submit(files, into, move);
        if (move && job != null) clipboardOperation = CompleteCut(job, sequence);
    }
    async Task CompleteCut(Job job, uint sequence)
    {
        await job.Completion;
        if (job.Successful && sequence == GetClipboardSequenceNumber())
        {
            try
            {
                if (!ClearTransferClipboard(sequence, out uint clearedSequence)) return;
                PaneView.SetCut(Array.Empty<string>(), Left, Right);
#if DEBUG
                lastOwnedClipboardSequence = clearedSequence;
#endif
            }
            catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.ExternalException) { Status.Text = "Move finished, but the clipboard could not be cleared: " + ex.Message; }
        }
    }

    // Shift+Delete skips the Recycle Bin. Always asked first: the shell only confirms when the user has
    // switched its delete confirmation on (off by default), and this one can't be taken back.
    void Delete(bool permanent = false)
    {
        if (active.ArchiveRoot != null) { DeleteFromArchive(active); return; } // out of the ZIP: asked there, never to the Recycle Bin
        if (active.IsRemoteFolder) { active.RemoteDelete(); return; } // BROWSE-09: permanent, and said so
        var sel = active.Selected;
        if (sel.Count == 0) return;
        var paths = sel.Select(e => e.Path).ToList();
        if (paths.GroupBy(p => Path.GetPathRoot(p), StringComparer.OrdinalIgnoreCase).Where(g => CloudVolumes.OnTresorit(g.Key)).SelectMany(g => g).ToList() is { Count: > 0 } tresorit)
        {
            if (!DeleteOnTresorit(tresorit)) return;
            paths = paths.Except(tresorit).ToList(); // search results can mix drives
            if (paths.Count == 0) return;
        }
        if (permanent && !AskPermanent(this, paths, "They will not go to the Recycle Bin.")) return;
        if (permanent) Recycle(paths, UIOption.AllDialogs, permanent: true);
        else RecycleUndoably(paths, UIOption.AllDialogs);
    }

    // Shift+Delete, Enter deletes, as in Explorer: Yes is the default button, and the shell is not
    // asked to confirm a second time what was just confirmed here. With the sound off (Settings →
    // Files) the question is Pathweft's own dialog, which is silent, not a box that plays a warning.
    static bool AskPermanent(Window owner, List<string> paths, string detail) =>
        AskDelete(owner, $"Permanently delete {ItemsNamed(paths)}?", detail, "Delete permanently");
    static bool AskDelete(Window owner, string question, string detail, string caption) => Settings.DeleteSound
        ? MessageBox.Show(owner, question + "\n\n" + detail, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes) == MessageBoxResult.Yes
        : PromptDialog.Choose(owner, question, detail, "Delete", "Cancel") == 0;
    static string ItemsNamed(List<string> paths) => paths.Count == 1 ? $"“{Path.GetFileName(paths[0].TrimEnd('\\'))}”" : $"these {paths.Count:N0} items";

    // Tresorit Drive (TRES-06/07). Windows calls every delete there permanent, but a file or folder inside a tresor goes
    // to Tresorit's deleted files, and a tresor itself (a folder on the drive) only its Owner may delete, for every
    // member and for good. Which role the user has nothing on the drive says, so the question says both.
    bool DeleteOnTresorit(List<string> paths)
    {
        var tresors = paths.Where(CloudVolumes.AtTop).ToList();
        var children = paths.Except(tresors).ToList();
        var detail = new List<string>();
        if (tresors.Count > 0) detail.Add((tresors.Count == 1 ? "This is a tresor." : $"{tresors.Count:N0} of these are tresors.")
            + " Only a tresor’s Owner can delete it, and it is then deleted for every member and can’t be restored. If you aren’t its Owner, you can leave it in the Tresorit app instead.");
        if (children.Count > 0) detail.Add((tresors.Count > 0 ? "The other items go" : children.Count == 1 ? "It goes" : "They go")
            + " to Tresorit’s deleted files; you can restore them in the Tresorit app (Show deleted).");
        var question = tresors.Count == paths.Count ? $"Delete {(tresors.Count == 1 ? "the tresor " + ItemsNamed(tresors) : $"these {tresors.Count:N0} tresors")}?" : $"Delete {ItemsNamed(paths)}?";
        if (!AskDelete(this, question, string.Join("\n\n", detail), "Delete")) return false;
        if (children.Count > 0) Recycle(children, UIOption.AllDialogs, permanent: true);
        if (tresors.Count > 0) DeleteTresors(tresors);
        return true;
    }

    // A tresor is deleted as one item, by the drive, or not at all: walking it first, as a permanent delete does, would
    // delete everything in it for every member even when Tresorit then refuses the tresor itself. Its ReadOnly attribute
    // is Tresorit's and is left alone.
    void DeleteTresors(List<string> tresors)
    {
        Task.Run(() => tresors.Select(path =>
        {
            var name = $"“{Path.GetFileName(path.TrimEnd('\\'))}”";
            try { Directory.Delete(path); return null; }
            catch (UnauthorizedAccessException) { return $"{name} wasn’t deleted: {CloudVolumes.TresorOwnerOnly}"; }
            catch (IOException ex) when (ex.HResult == unchecked((int)0x80070091)) // ERROR_DIR_NOT_EMPTY
            { return $"{name} wasn’t deleted, and nothing in it was: Tresorit Drive didn’t delete the tresor as a whole. Its Owner can delete it in the Tresorit app."; }
            catch (IOException ex) { return $"{name} wasn’t deleted: {ex.Message}"; }
        }).Where(error => error != null).ToList()).ContinueWith(t =>
        {
            if (t.Result.Count > 0) MessageBox.Show(this, string.Join("\n\n", t.Result), "Delete");
            Left.Refresh(); Right.Refresh(); RefreshDrives(); UpdateStats();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// The drive's Recycle Bin is switched off in Windows, so a delete there is for good. The shell doesn't say so unless its
    /// own delete confirmation is on (off by default). Only what is known: a subst drive or a network share has no such
    /// setting, and the shell warns about those itself.
    // ponytail: asks about the path's drive, so a volume mounted in a folder counts as the drive above it.
    internal static bool BinIsOff(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        var name = new System.Text.StringBuilder(64);
        var mount = new System.Text.StringBuilder(32768);
        if (!GetVolumePathName(path, mount, mount.Capacity) || !GetVolumeNameForVolumeMountPoint(mount.ToString(), name, 64)) return false;
        var volume = name.ToString().Replace(@"\\?\Volume", "").TrimEnd('\\'); // \\?\Volume{guid}\ -> {guid}
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + volume);
        return key?.GetValue("NukeOnDelete") is 1;
    }

    /// To the Recycle Bin, and what went there is one Undo entry: Ctrl+Z brings that batch back. Right after the delete,
    /// off the UI thread, each path is matched to the item it became in the bin (its $R file), so Undo restores exactly
    /// that one and never a later deletion from the same place. An item Windows deleted for good (too big for the bin) has none.
    internal void RecycleUndoably(List<string> paths, UIOption ui, Action done = null)
    {
        var off = paths.GroupBy(p => Path.GetPathRoot(p), StringComparer.OrdinalIgnoreCase).Where(g => BinIsOff(g.First())).SelectMany(g => g).ToList();
        if (off.Count > 0 && !AskPermanent(Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? this, off,
                "The Recycle Bin is turned off on this drive, so this can't be undone."
                + (off.Count < paths.Count ? $" The other {paths.Count - off.Count:N0} go to the Recycle Bin." : ""))) return;
        var when = DateTime.Now.AddSeconds(-2); // the $I record's clock and ours may differ a little
        var recorded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        undoWork.Add(recorded.Task);
        Recycle(paths, ui, done: async () =>
        {
            try
            {
                var found = await Task.Run(() => RecycleBinWindow.Find(paths.Where(p => !Exists(p)), when)); // all, or as many as went before a Cancel
                if (found.Count > 0)
                    Remember($"delete of {(found.Count == 1 ? Path.GetFileName(found.Keys.First().TrimEnd('\\')) : $"{found.Count:N0} items")}",
                             found.Select(f => new UndoStep("restore", f.Key, f.Value)), when);
            }
            finally { undoWork.Remove(recorded.Task); recorded.TrySetResult(); done?.Invoke(); }
        });
    }

    /// A permanent delete without the shell, which plays Windows' "Empty Recycle Bin" sound for one.
    /// Walked by hand: read-only items are cleared first (the shell deletes them, .NET refuses), and a
    /// junction is removed, never followed — .NET's own recursive delete fails on one without admin rights.
    internal static void DeleteQuietly(string path, Action<string> deleting = null)
    {
        deleting?.Invoke(path);
        var attributes = File.GetAttributes(path); // a folder's too
        if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        if (!attributes.HasFlag(FileAttributes.Directory)) { File.Delete(path); return; }
        if (!attributes.HasFlag(FileAttributes.ReparsePoint))
            foreach (var child in Directory.GetFileSystemEntries(path, "*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
                DeleteQuietly(child, deleting);
        Directory.Delete(path);
    }

    // Shift+Delete with the sound off: deleted by hand as above, in Windows' own progress window (silent,
    // with the item being deleted and Cancel), as the shell shows for every other delete.
    static void DeleteWithProgress(IntPtr owner, List<string> paths)
    {
        var dialog = (IProgressDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("F8383852-FCD3-11d1-A6B9-006097DF5BD4")));
        dialog.SetTitle("Deleting");
        dialog.StartProgressDialog(owner, null, PROGDLG_NOTIME | PROGDLG_MARQUEEPROGRESS, IntPtr.Zero);
        int done = 0;
        long shown = 0;
        try
        {
            foreach (var p in paths)
                DeleteQuietly(p, item =>
                {
                    done++;
                    if (Environment.TickCount64 - shown < 100) return; // each call waits on the dialog's thread: ten a second
                    shown = Environment.TickCount64;
                    if (dialog.HasUserCancelled()) throw new OperationCanceledException();
                    dialog.SetLine(1, item, true, IntPtr.Zero);
                    dialog.SetLine(2, $"{done:N0} items deleted", false, IntPtr.Zero);
                });
        }
        finally { dialog.StopProgressDialog(); Marshal.ReleaseComObject(dialog); }
    }

    // Shift+Delete with the sound on: the shell's delete with its progress window and error prompts, but not
    // its own confirmation (FOF_NOCONFIRMATION) — Pathweft has just asked. Without FOF_ALLOWUNDO it's permanent.
    internal static string ShellDelete(IntPtr owner, List<string> paths, ushort flags)
    {
        var op = new SHFILEOPSTRUCT { hwnd = owner, wFunc = FO_DELETE, pFrom = string.Join("\0", paths) + "\0", fFlags = flags };
        int r = SHFileOperation(ref op);
        return r is 0 or ERROR_CANCELLED || op.fAnyOperationsAborted ? null : $"Not everything could be deleted (error {r}).";
    }

    const uint FO_DELETE = 3, PROGDLG_NOTIME = 0x4, PROGDLG_MARQUEEPROGRESS = 0x20;
    const int ERROR_CANCELLED = 1223;
    const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_WANTNUKEWARNING = 0x4000;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT { public IntPtr hwnd; public uint wFunc; public string pFrom, pTo; public ushort fFlags; public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, System.Text.StringBuilder name, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool GetVolumePathName(string path, System.Text.StringBuilder mountPoint, int size);

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("EBBC7C04-315E-11d2-B62F-006097DF5BD4")]
    interface IProgressDialog // only up to SetLine, in vtable order
    {
        void StartProgressDialog(IntPtr parent, [MarshalAs(UnmanagedType.IUnknown)] object modeless, uint flags, IntPtr reserved);
        void StopProgressDialog();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetAnimation(IntPtr instance, ushort id);
        [PreserveSig] bool HasUserCancelled();
        void SetProgress(uint completed, uint total);
        void SetProgress64(ulong completed, ulong total);
        void SetLine(uint line, [MarshalAs(UnmanagedType.LPWStr)] string text, bool compactPath, IntPtr reserved);
    }

    /// Deletes through the shell, to the Recycle Bin unless `permanent`. Also used by Undo, quietly. `done` runs on this
    /// thread when it has finished (Find duplicates takes the files that went out of its list).
#if DEBUG
    internal Action<IReadOnlyList<string>,string> RecycleFinishedForVerification;
#endif
    internal void Recycle(List<string> paths, UIOption ui, bool permanent = false, Action done = null)
    {
        if (paths.Count == 0) return;
        var owner = new WindowInteropHelper(this).Handle;
        var released = ReleasePreviews(paths); // PREVIEW-42: the delete waits for the previews to let go
        // The Windows delete/recycle dialog runs its own loop on the calling thread and doesn't return
        // until it's done, so it gets a thread of its own (STA, as the shell dialog needs); the window
        // stays responsive and refreshes when the delete finishes. The watcher shows progress meanwhile.
        var t = new Thread(() =>
        {
            string error = null;
            released?.Wait();
            try
            {
                if (permanent && Settings.DeleteSound) error = ShellDelete(owner, paths, FOF_NOCONFIRMATION);
                else if (permanent) DeleteWithProgress(owner, paths);
                else if (paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList() is { Count: > 0 } there) // gone already: nothing to do
                    error = ShellDelete(owner, there, (ushort)(FOF_ALLOWUNDO | FOF_WANTNUKEWARNING | (ui == UIOption.AllDialogs ? 0 : FOF_SILENT | FOF_NOCONFIRMATION)));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { error = ex.Message; }
            Dispatcher.BeginInvoke(() =>
            {
                if (released != null) EndPreviewHold(paths);
                if (error != null) ShowFailure(error, paths, "Delete"); // TOOLS-02: a file in use offers What's using it?
                Left.SpaceRemoved(paths); Right.SpaceRemoved(paths); // a space analysis drops what was deleted at once
                Left.Refresh(); Right.Refresh();
                RefreshDrives(); UpdateStats();
                done?.Invoke();
#if DEBUG
                RecycleFinishedForVerification?.Invoke(paths,error);
#endif
            });
        }) { IsBackground = false }; // finishing a delete beats closing fast
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    // Num+ / Num-: select or deselect by pattern, pre-filled with the selected file's extension.
    void SelectByPattern(bool select)
    {
        var ext = active.List.SelectedItem is Entry { IsDir: false } cur ? Path.GetExtension(cur.Name) : "";
        var pattern = PromptDialog.Ask(this, select ? "Select" : "Deselect", "Files matching (several: *.jpg;*.png)", ext == "" ? "*.*" : "*" + ext, select ? "Select" : "Deselect", selectAll: true);
        if (pattern != null) active.SelectMatching(pattern, select);
    }

    void MkDir()
    {
        if (active.ArchiveRoot != null) { ArchiveNewFolder(active); return; }
        if (active.IsRemoteFolder) { active.RemoteNewFolder(); return; }
        if (PaneView.IsVirtual(active.Dir)) return; // This PC holds drives, an archive its own entries
        string name;
        // with folder templates (New+), the New file window lists them under a plain folder; else just the name
        if (Templates().Where(t => t.Template.IsFolder).ToList() is { Count: > 0 } folders)
        {
            var choice = NewFileDialog.Ask(this, folders, folder: true);
            if (choice == null) return;
            if (choice.ChosenTemplate is { } template) { _ = CreateFromTemplate(template); return; }
            name = choice.Result;
        }
        else name = PromptDialog.Ask(this, "New folder", "Folder name", "New folder", "Create");
        if (name == null) return;
        var path = Path.Combine(active.Dir, name);
        bool existed = Directory.Exists(path);
        if (Run(() => Directory.CreateDirectory(path)) && !existed)
            Remember($"new folder {name}", new UndoStep("rmdir", path)); // only while still empty
        active.Navigate(active.Dir, name, record: false);
    }

    // BROWSE-11: New > Link… (and Create link… on an item): a symbolic link, hard link or junction in this folder.
    void NewLink(string suggestedTarget = null)
    {
        if (active.ArchiveRoot != null || active.InSearch || PaneView.IsVirtual(active.Dir) || RemoteAddress.IsRemote(active.Dir)) { Status.Text = "Links can only be made in a local folder"; return; }
        if (LinkDialog.Ask(this, active.Dir, suggestedTarget) is not { } made) return;
        Remember($"new link {Path.GetFileName(made)}", Made(made));
        active.Navigate(active.Dir, Path.GetFileName(made), record: false);
    }

    // Ctrl+N: pick a type (Explorer's own New list), then the name.
    void NewFile()
    {
        if (active.ArchiveRoot != null) { ArchiveNewFile(active); return; }
        if (PaneView.IsVirtual(active.Dir)) return;
        var dialog = NewFileDialog.Ask(this, Templates());
        if (dialog == null) return;
        if (dialog.ChosenTemplate is { } template) { _ = CreateFromTemplate(template); return; }
        string created = null;
        Run(() => created = dialog.Create(active.Dir));
        if (created == null) return;
        var path = Path.Combine(active.Dir, created);
        Remember($"new file {created}", Made(path));
        active.Navigate(active.Dir, created, record: false);
    }

    void EditSelected()
    {
        if (active.ArchiveRoot != null)
        {
            var files = active.Selected.Where(x => !x.IsDir && !x.IsUp).ToList();
            if (files.Count == 1) archiveOpenCompletion = OpenArchiveEntry(active, files[0], editor: true);
            else if (files.Count > 1) ArchiveEdit(active, files);
            return;
        }
        foreach (var e in active.Selected.Where(x => !x.IsDir && !x.IsUp).Take(10)) EditorWindow.Open(e.Path);
    }

    void Rename()
    {
        if (active.ArchiveRoot != null && active.Selected.Count > 1) { ArchiveRenameMany(active); return; }
        if (active.IsRemoteFolder && active.Selected.Count > 1) { Status.Text = "Rename remote items one at a time"; return; }
        if (active.Selected.Count > 1) RenameMany(); else active.BeginRename();
    }

    async void RenameCommitted(PaneView pane, Entry entry, string name)
    {
        if (RemoteAddress.IsRemote(entry.Path)) { pane.RemoteRename(entry, name); return; }
        if (pane.ArchiveRoot is { } location)
        {
            SubmitArchiveEdit(new[] { entry.Path }, pane.Dir, "Rename archive entry", job => { Archive.Rename(location.Archive, location.Inner, entry.Name, name, job); job.Arrivals = new() { name }; });
            return;
        }
        var renamed = Path.Combine(Path.GetDirectoryName(entry.Path), name);
        var released = ReleasePreviews(new[] { entry.Path }); // PREVIEW-42
        if (released != null) await released;
        bool done = Run(() =>
            {
                try { RenamePath(entry.Path, name); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && CloudVolumes.IsTresor(entry.Path))
                { throw new IOException(CloudVolumes.TresorOwnerOnly + "\n\n" + ex.Message, ex); } // TRES-06
            });
        if (released != null) EndPreviewHold(new[] { entry.Path });
        if (done) Remember($"rename to {name}", new UndoStep("rename", renamed, entry.Name, Ferry.Stamp(renamed)));
        if (pane.InSearch) pane.Refresh();
        else pane.Navigate(pane.Dir, name, record: false);
    }

    /// Runs a file operation, shows its error if it fails, refreshes both panes. True when it worked.
    bool Run(Action a)
    {
        bool ok = false;
        try { a(); ok = true; }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { MessageBox.Show(this, ex.Message, "Error"); }
        Left.Refresh(); Right.Refresh();
        RefreshDrives();
        return ok;
    }

    void OpenTerminal()
    {
        try { Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{active.Dir}\"") { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) // Windows Terminal not installed
        { Process.Start(new ProcessStartInfo("powershell.exe") { WorkingDirectory = active.Dir, UseShellExecute = true }); }
    }

    void ToggleHidden()
    {
        // BROWSE-05: a folder with a saved view keeps its own hidden-files choice
        if (active.ToggleProfileHidden()) { UpdateCommandStates(); Status.Text = (active.ShowsHidden ? "Showing" : "Hiding") + " hidden and dot-prefixed files in this folder's saved view"; return; }
        Settings.ShowHidden = !Settings.ShowHidden;
        Settings.Save();
        UpdateCommandStates();
        RefreshPanes();
        Status.Text = active.ShowsHidden ? "Showing hidden and dot-prefixed files" : "Hiding hidden and dot-prefixed files";
    }

    internal bool HandleHiddenShortcut(Key key, ModifierKeys modifiers, bool repeat, object source)
    {
        if (key != Key.H || modifiers != ModifierKeys.Control) return false;
        if (source is TextBox text && text.Name is not ("FilterBox" or "PathBox")) return false;
        if (!repeat) ToggleHidden();
        return true;
    }

    void SwapPanes()
    {
        string l = Left.Dir, r = Right.Dir;
        Left.Navigate(r); Right.Navigate(l);
    }

    // Mouse side buttons: back / forward in the pane under the pointer.
    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2)) return;
        DependencyObject d = e.OriginalSource as DependencyObject;
        while (d != null && d is not PaneView) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        var pane = d as PaneView ?? active;
        if (e.ChangedButton == MouseButton.XButton1) pane.Back(); else pane.Forward();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if(!e.Handled&&e.Key==Key.Escape&&maintenanceVisible&&maintenance?.Expanded==true){BackToFiles();e.Handled=true;}
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if(AnalysisVisible)
        {
            // Audit issue 117: in an expanded Maintenance category Escape first closes its details (the table's own
            // key handler), then goes back (OnKeyDown, once nothing inside took it).
            if(e.Key==Key.Escape&&!(maintenanceVisible&&maintenance?.Expanded==true)){BackToFiles();e.Handled=true;}
            else base.OnPreviewKeyDown(e);
            return;
        }
        // BROWSE-08: Ctrl+Shift+` shows or hides the active pane's terminal; while it has the keyboard, every other key is the shell's
        if ((e.Key == Key.System ? e.SystemKey : e.Key) == Key.Oem3 && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { active.ToggleTerminal(); e.Handled = true; return; }
        if (e.OriginalSource is DependencyObject source && PaneView.InTerminal(source)) { base.OnPreviewKeyDown(e); return; }
        // PREVIEW-52: Enter, Ctrl+C and the menu keys in a folder preview act on its rows, not on the pane's selection
        if (e.OriginalSource is DependencyObject folderPreviewSource && global::FileExplorer.Preview.ArchiveTree.OwnsKey(folderPreviewSource, e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) { base.OnPreviewKeyDown(e); return; }
        if (HandleHiddenShortcut(e.Key, e.KeyboardDevice.Modifiers, e.IsRepeat, e.OriginalSource)) { e.Handled = true; return; }
        // Scope selection owns its Enter/arrows/Escape; global file commands
        // must not open a selected file while this control has the keyboard.
        if (e.OriginalSource is ComboBox or ComboBoxItem) { base.OnPreviewKeyDown(e); return; }
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // BROWSE-10: Ctrl+Shift+F filters the folder on screen (Ctrl+F stays the recursive search)
        if(ctrl&&shift&&key==Key.F){if(active.LiveFiltering)active.StopLiveFilter();else active.StartLiveFilter();e.Handled=true;return;}
        if(ctrl&&key is Key.L or Key.F){if(key==Key.L)active.EditPath();else active.FocusFilter();e.Handled=true;return;}

        if (e.OriginalSource is TextBox)
        {
            // tab shortcuts work from the filter/path box too
            if (ctrl && key is Key.W or Key.T) { if (key == Key.W) active.CloseTab(); else active.NewStartTab(); e.Handled = true; return; }
            // Filter box only: arrows/Enter/Esc hand control back to the list. The path and rename
            // boxes handle their own Enter/Esc.
            if (e.OriginalSource is not TextBox { Name: "FilterBox" } filter) return;
            // The unified address field owns Enter, path suggestions and Escape.
            return;
        }

        switch (key)
        {
            case Key.Tab when ctrl: active.NextTab(shift ? -1 : 1); break;
            case Key.Tab: if (!Settings.SinglePane) Other.FocusList(); break;
            case Key.P when ctrl: SetSinglePane(!Settings.SinglePane); break;
            case Key.P when alt: TogglePreview(); break;
            case Key.F1: OpenHelp(); break;
            case Key.T when ctrl && shift: ReopenClosedTab(); break;
            case Key.T when ctrl: active.NewStartTab(); break;
            case Key.B when ctrl: if (active.Selected.Count > 0) AddToBin(active.Selected.Select(x => x.Path)); break;
            case Key.W when ctrl: active.CloseTab(); break;
            case Key.L when ctrl: active.EditPath(); break;
            case Key.F when ctrl: active.FocusFilter(); break;
            case Key.U when ctrl: SwapPanes(); break;
            case >= Key.D1 and <= Key.D5 when ctrl && shift:
                active.SetView(new[] { PaneView.ViewMode.Details, PaneView.ViewMode.List, PaneView.ViewMode.IconsM, PaneView.ViewMode.IconsL, PaneView.ViewMode.IconsXL }[key - Key.D1]); break;
            case Key.D when ctrl: PinSelected(); break;
            case Key.Enter when alt && active.ArchiveRoot != null: ArchiveProperties(active); break;
            case Key.Enter when alt: Properties(active.Selected is { Count: > 0 } sel ? sel.Select(x => x.Path).ToList() : new List<string> { active.Dir }); break;
            case Key.OemComma when ctrl: OpenSettings(); break;
            case Key.C when ctrl && !shift: ClipboardPut(cut: false); break;
            case Key.X when ctrl: ClipboardPut(cut: true); break;
            case Key.V when ctrl: ClipboardPaste(); break;
            // F5 refreshes, as in other file managers; Ctrl+F5 copies to the other pane (below)
            case Key.R when ctrl: SizeCache.Clear(); active.Refresh(force: true, measure: true); break;
            case Key.F5 when !ctrl: SizeCache.Clear(); active.Refresh(force: true); break;
            case Key.C when ctrl && shift:
                PutText(Entry.QuotedPaths(active.Selected), "Path copied"); break;
            case Key.Oem3 when ctrl && !shift: OpenTerminal(); break;
            case Key.Left when alt: active.Back(); break;
            case Key.Right when alt: active.Forward(); break;
            case Key.Up when alt: case Key.Back: active.Up(); break;
            case Key.Space: QuickView(); break;
            case Key.Enter: case Key.F3: active.OpenSelected(); break;
            case Key.F2 when shift: ComparePanes(); break;
            case Key.F2: Rename(); break;
            case Key.F4 when !alt: EditSelected(); break; // Alt+F4 closes the window, it doesn't open the editor
            case Key.Z when ctrl: Undo(); break;
            // Ctrl+F5/F6 copy into the other pane, so with one pane they bring it back first instead of
            // copying somewhere the user cannot see (F5 alone was taken above)
            case Key.F5 or Key.F6 when Settings.SinglePane: SetSinglePane(false); break;
            case Key.F5: Transfer(false); break;
            case Key.F6: Transfer(true); break;
            case Key.F7: MkDir(); break;
            case Key.N when ctrl && shift: MkDir(); break;
            case Key.N when ctrl: NewFile(); break;
            case Key.Delete when shift: case Key.F8 when shift: Delete(permanent: true); break;
            case Key.F8: case Key.Delete: Delete(); break;
            case Key.Escape when active.InSearch: active.ClearFilter(); break;
            case Key.Add: SelectByPattern(true); break;
            case Key.Subtract: SelectByPattern(false); break;
            case Key.Multiply: active.InvertSelection(); break;
            default: return;
        }
        e.Handled = true;
    }

    void Open_Click(object s, RoutedEventArgs e) => active.OpenSelected();
    void Copy_Click(object s, RoutedEventArgs e) => Transfer(false);
    void Move_Click(object s, RoutedEventArgs e) => Transfer(true);
    void MkDir_Click(object s, RoutedEventArgs e) => MkDir();
    void NewFile_Click(object s, RoutedEventArgs e) => NewFile();
    void Delete_Click(object s, RoutedEventArgs e) => Delete();
    void Rename_Click(object s, RoutedEventArgs e) => Rename();
    void Terminal_Click(object s, RoutedEventArgs e) => OpenTerminal();
    void Hidden_Click(object s, RoutedEventArgs e) => ToggleHidden();
    void Panes_Click(object s, RoutedEventArgs e) { SetSinglePane(!Settings.SinglePane); active.FocusList(); }
}
