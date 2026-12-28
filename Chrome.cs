using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace FileExplorer;

// The window without Windows' title bar (1.0.43): its own minimize / maximize / close at the right end of the
// tab row, the history menu beside them, and the notification-area icon for "close to the notification area".
public partial class MainWindow
{
    const double CaptionWidth = 40 + 3 * 46 + 6; // the four buttons and a little air, kept free in the tab row under them

    void SetUpChrome()
    {
        StateChanged += (_, _) => ApplyWindowState();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd).AddHook(CaptionHook);
            // The frame reaches over the whole window (for the acrylic), and Windows draws its own caption buttons
            // in it, faintly, behind ours. The theme attribute stops that in a normal window; maximized, only a
            // window without the system-menu style is spared. Set once, before the first frame: changing the style
            // later brings them back. The menu itself still opens from a right-click on the tab row
            // (SystemCommands.ShowSystemMenu); Alt+Space no longer does.
            SetWindowLong(hwnd, -16 /* GWL_STYLE */, GetWindowLong(hwnd, -16) & ~0x00080000 /* WS_SYSMENU */);
            var options = new ThemeOptions { Flags = 1 | 2 | 4, Mask = 1 | 2 | 4 }; // NODRAWCAPTION | NODRAWICON | NOSYSMENU
            SetWindowThemeAttribute(hwnd, 1 /* WTA_NONCLIENT */, ref options, (uint)Marshal.SizeOf<ThemeOptions>());
        };
        ApplyWindowState();
        PaneView.Visited += path => Settings.Bump(Settings.RecentFolders, path, Settings.RecentMax);
        PaneView.TabClosed += path => { closedTabs.Remove(path); closedTabs.Insert(0, path); if (closedTabs.Count > 10) closedTabs.RemoveAt(10); };
        Application.Current.SessionEnding += (_, _) => quitting = true; // signing out must not stop at the tray
        ApplyTray();
    }

    void SidebarHeader_SizeChanged(object sender,SizeChangedEventArgs e)
    {
        // Keep the brand and every utility visible at the existing160-DIP
        // minimum sidebar width, including independent sidebar/text scaling.
        if(SidebarHeaderActions==null)return;
        bool narrow=e.NewSize.Width<216;
        Grid.SetRow(SidebarHeaderActions,narrow?1:0);
        Grid.SetColumn(SidebarHeaderActions,narrow?0:1);
        Grid.SetColumnSpan(SidebarHeaderActions,narrow?2:1);
        SidebarHeaderActions.Margin=new Thickness(0,narrow?4:0,0,0);
        foreach(var button in SidebarHeaderActions.Children.OfType<Button>())
            button.Width=Math.Min(28,e.NewSize.Width/4);
    }

    /// A maximized window without a title bar reaches past the screen by its resize border; the margin takes
    /// that back so nothing is cut off. The glyph follows the state, as in Windows' own button.
    void ApplyWindowState()
    {
        bool max = WindowState == WindowState.Maximized;
        Root.Margin = max ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        MaxButton.Content = max ? "" : "";
        MaxButton.ToolTip = max ? "Restore down" : "Maximize";
        System.Windows.Automation.AutomationProperties.SetName(MaxButton, (string)MaxButton.ToolTip);
    }

    /// Which pane's tab row sits under the window's buttons, top right: the right pane, or the left one when it is
    /// alone. That one keeps the room free; the other gets it back. The preview is inside a pane, under its tabs
    /// (PREVIEW-41), so it never reaches the window's top.
    void PlaceCaption()
    {
        var rightmost = Settings.SinglePane ? Left : Right;
        Left.ReserveCaption(rightmost == Left ? CaptionWidth : 0);
        Right.ReserveCaption(rightmost == Right ? CaptionWidth : 0);
    }

    struct ThemeOptions { public uint Flags, Mask; }
    [DllImport("uxtheme.dll")] static extern int SetWindowThemeAttribute(IntPtr hwnd, int attribute, ref ThemeOptions options, uint size);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    const int WM_NCHITTEST = 0x84, WM_NCMOUSELEAVE = 0x2A2, WM_NCLBUTTONDOWN = 0xA1, WM_NCLBUTTONUP = 0xA2, HTCAPTION = 2, HTMAXBUTTON = 9;

    /// The empty part of the tab row and the app's name in the sidebar behave like a title bar: drag moves the
    /// window (Windows does the moving, so Aero Snap and dragging off a maximized window work), double-click
    /// maximizes, right-click opens the window menu.
    long captionDownAt; // the double-click is timed here: the move loop of the first click swallows WPF's own count
    Point captionDownPos;

    internal void CaptionDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            var at = e.GetPosition(this);
            bool second = Environment.TickCount64 - captionDownAt <= PaneView.GetDoubleClickTime()
                          && Math.Abs(at.X - captionDownPos.X) <= SystemParameters.MinimumHorizontalDragDistance
                          && Math.Abs(at.Y - captionDownPos.Y) <= SystemParameters.MinimumVerticalDragDistance;
            captionDownAt = second ? 0 : Environment.TickCount64;
            captionDownPos = at;
            if (second || e.ClickCount == 2) ToggleMaximize();
            else
            {
                ReleaseCapture();
                SendMessage(new WindowInteropHelper(this).Handle, WM_NCLBUTTONDOWN, HTCAPTION, IntPtr.Zero);
            }
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Right)
        {
            var at = PointToScreen(e.GetPosition(this)); // device pixels; the menu wants device-independent ones
            var dpi = VisualTreeHelper.GetDpi(this);
            SystemCommands.ShowSystemMenu(this, new Point(at.X / dpi.DpiScaleX, at.Y / dpi.DpiScaleY));
            e.Handled = true;
        }
    }

    void Caption_MouseDown(object s, MouseButtonEventArgs e) => CaptionDown(e);

    void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Minimize_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize_Click(object s, RoutedEventArgs e) => ToggleMaximize();
    void Close_Click(object s, RoutedEventArgs e) => Close();

    // Windows 11 shows its snap layouts when the pointer rests on a window's maximize button, which it knows by
    // the hit test answering HTMAXBUTTON. Clicks on it then arrive as non-client messages and are handled here.
    IntPtr CaptionHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_NCHITTEST:
                bool over = OverMaxButton(lParam);
                MaxButton.Tag = over ? "hover" : null;
                if (over) { handled = true; return HTMAXBUTTON; }
                break;
            case WM_NCLBUTTONDOWN when wParam == HTMAXBUTTON:
                handled = true;
                break;
            case WM_NCLBUTTONUP when wParam == HTMAXBUTTON:
                handled = true;
                ToggleMaximize();
                break;
            case WM_NCMOUSELEAVE:
                MaxButton.Tag = null;
                break;
        }
        return IntPtr.Zero;
    }

    bool OverMaxButton(IntPtr lParam)
    {
        // a hit test can still arrive while the window closes, after its presentation source is gone: PointToScreen
        // threw there and took the app down (seen in 1.0.50's live test)
        if (!MaxButton.IsVisible || PresentationSource.FromVisual(MaxButton) == null) return false;
        int x = unchecked((short)(long)lParam), y = unchecked((short)((long)lParam >> 16)); // screen pixels
        var topLeft = MaxButton.PointToScreen(new Point(0, 0));
        var bottomRight = MaxButton.PointToScreen(new Point(MaxButton.ActualWidth, MaxButton.ActualHeight));
        return x >= topLeft.X && x < bottomRight.X && y >= topLeft.Y && y < bottomRight.Y;
    }

    // ---- history: recent folders and recently closed tabs, like a browser's ----
    readonly List<string> closedTabs = new(); // this session only, newest first

    void ReopenClosedTab()
    {
        if (closedTabs.Count == 0) { Status.Text = "No closed tab to reopen"; return; }
        var path = closedTabs[0];
        closedTabs.RemoveAt(0);
        active.NewTab();
        active.Navigate(path, record: false);
        active.FocusList();
    }

    void History_Click(object s, RoutedEventArgs e)
    {
        // Issue 112: while a view replaces the files this button is Back to files, never the history menu.
        if (AnalysisVisible) { BackToFiles(); return; }
        // hangs from the button's right edge, as a browser's history menu does: the button is at the window's right
        var menu = new ContextMenu
        {
            PlacementTarget = HistoryButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Custom,
            CustomPopupPlacementCallback = (popup, target, _) => new[] { new System.Windows.Controls.Primitives.CustomPopupPlacement(
                new Point(target.Width - popup.Width, target.Height), System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal) },
        };
        MenuItem Folder(string path, Action open)
        {
            var mi = new MenuItem
            {
                Header = Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path,
                InputGestureText = ParentForMenu(path), // where it is, muted at the right
                ToolTip = path,
                Icon = ShellIcon(path, "", 16, new Thickness(0)),
            };
            mi.Click += (_, _) => open();
            return mi;
        }

        if (closedTabs.Count > 0)
        {
            menu.Items.Add(Item("Reopen closed tab", "", "Ctrl+Shift+T", ReopenClosedTab));
            menu.Items.Add(new MenuItem { Header = "Recently closed tabs", IsEnabled = false });
            foreach (var path in closedTabs.ToList())
                menu.Items.Add(Folder(path, () => { closedTabs.Remove(path); active.NewTab(); active.Navigate(path, record: false); active.FocusList(); }));
            menu.Items.Add(new Separator());
        }
        var recent = Settings.RecentFolders.Where(p => !p.Equals(active.Dir, StringComparison.OrdinalIgnoreCase)).ToList();
        menu.Items.Add(new MenuItem { Header = recent.Count > 0 ? "Recent folders" : "No recent folders yet", IsEnabled = false });
        foreach (var path in recent)
            menu.Items.Add(Folder(path, () => { active.Navigate(path); active.FocusList(); }));
        if (recent.Count > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Clear history", "", "", ClearHistory));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Operation history…", "", "", ShowOperationHistory)); // OPUS-05
        menu.IsOpen = true;
    }
    /// The history menu and Settings > Tags and history: recent folders and closed tabs only (BROWSE-02).
    internal void ClearHistory() { Settings.RecentFolders.Clear(); closedTabs.Clear(); Settings.Save(); }

    /// The folder a path is in, short enough for a menu: past 40 characters, "C:\…\Projects\Site".
    internal static string ParentForMenu(string path)
    {
        var dir = Path.GetDirectoryName(path.TrimEnd('\\')) ?? "";
        var parts = dir.Split('\\');
        return dir.Length <= 40 || parts.Length <= 3 ? dir : $"{parts[0]}\\…\\{parts[^2]}\\{parts[^1]}";
    }

    // ---- reusing a tab: a folder opened from outside switches to the tab that already shows it ----
    /// The pane and tab showing `folder` (the active pane first), or null.
    (PaneView Pane, int Tab)? TabShowing(string folder)
    {
        foreach (var p in new[] { active, Other })
            if (p.Visibility == Visibility.Visible) // the hidden right pane, with one pane, doesn't count
                if (p.FindTab(folder) is >= 0 and var i) return (p, i);
        return null;
    }

    // ---- the startup clock ----
    bool filesTimed;
    void FilesShown()
    {
        if (filesTimed || startHidden || !Left.Listed || !(Settings.SinglePane || Right.Listed)) return;
        filesTimed = true;
        StartupClock.FilesShown();
    }

    // ---- started at sign-in (--tray): drawn once off screen, then hidden, so the first open is as fast as the next ----
    bool startHidden;
    (double Left, double Top, WindowState State) shownAt;

    /// Called before Show(): the window is built and drawn where nobody sees it, without taking focus.
    internal void PrepareHiddenStart()
    {
        startHidden = true;
        shownAt = (((Window)this).Left, Top, WindowState);
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowState = WindowState.Normal;
        ((Window)this).Left = -32000; Top = -32000;
        ShowActivated = false;
        ShowInTaskbar = false;
    }

    void FinishHiddenStart()
    {
        Hide();
        ((Window)this).Left = shownAt.Left; Top = shownAt.Top;
        ShowInTaskbar = true;
        ShowActivated = true; // WPF refuses to show a maximized window that doesn't take focus: the next open threw
        WindowState = shownAt.State;
        startHidden = false;
        filesTimed = true; // issue #18: a sign-in start is not a launch; its clock ran until the window was first used
        RequestStartupAdministrator(prompt: false); // ACCESS-04: an already approved copy starts its session now, silently
    }

    // ---- the notification area: closing hides the window, the next open shows it at once ----
    System.Windows.Forms.NotifyIcon tray;
    bool quitting; // a real exit (Quit, updating, signing out) closes even with "close to the notification area" on

    public void ApplyTray()
    {
        if (Settings.CloseToTray && tray == null)
        {
            var menu = new System.Windows.Forms.ContextMenuStrip { ShowImageMargin = false };
            TrayMenu(menu);
            menu.Opening += (_, e) => { TrayMenu(menu); e.Cancel = false; };
            tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
                Text = "Pathweft",
                ContextMenuStrip = menu,
                Visible = true,
            };
            // TRAY-01: a click opens Quick controls (Pathweft itself when thermals doesn't run), a double click Pathweft.
            tray.MouseClick += (_, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left && !TrayLink.ToggleQuickControls()) ShowFromTray(); };
            tray.MouseDoubleClick += (_, e) =>
            {
                if (e.Button != System.Windows.Forms.MouseButtons.Left) return;
                ShowFromTray();
                if (Thermals.ThermalsSettings.Read().LightsTray) ShowLightsPage(); // AMB-54
            };
            Ambient.AmbientTray.Attach(tray, "Pathweft");
            var shown = TrayLink.AnnounceWindowIcon();
            tray.Disposed += (_, _) => shown.Dispose();
        }
        else if (!Settings.CloseToTray && tray != null)
        {
            tray.Dispose();
            tray = null;
            if (!IsVisible) ShowFromTray(); // never leave a hidden window with no icon to bring it back
        }
    }

    void TrayMenu(System.Windows.Forms.ContextMenuStrip menu)
    {
        menu.Items.Clear();
        menu.Items.Add("Open Pathweft", null, (_, _) => ShowFromTray());
        if (TrayLink.ThermalsRuns)
        {
            menu.Items.Add("Quick controls", null, (_, _) => TrayLink.ToggleQuickControls());
            menu.Items.Add("Thermals", null, (_, _) => { ShowFromTray(); OpenThermals("page"); });
        }
        Ambient.AmbientTray.AddTo(menu, () => { ShowFromTray(); ShowLightsPage(); }); // AMB-54
        Automations.AutomationText.AddTo(menu); // AUTO-07
        menu.Items.Add("Settings", null, (_, _) => { ShowFromTray(); OpenSettings(); });
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Quit());
        TrayLink.Dress(menu);
    }

    void ShowFromTray()
    {
        if (startHidden) return; // still drawing itself off screen, a moment after sign-in
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        active.FocusList();
        RequestStartupAdministrator(); // a sign-in start asks when the window is first shown
    }

    public void Quit()
    {
        quitting = true;
        bool closed = false; EventHandler done = (_, _) => closed = true;
        Closed += done; Close(); Closed -= done;
        // CORE-43: Quit ends the process. A hidden window of its own (Transfers, an editor) would otherwise keep
        // it running with no window and no notification-area icon.
        if (!closed) { quitting = false; return; } // AMB-52: asked about unsaved changes, and not given up
        foreach (var other in Application.Current.Windows.OfType<Window>().Where(w => w != this).ToList()) other.Close();
    }
}

/// How long the last starts took, from launching the process to the window's first frame and to the files in its
/// panes, with whether the PC was on battery. Shown in Settings → About and kept in startup.log (the last 30), so a
/// slow start on another PC can be read there instead of guessed.
static class StartupClock
{
    static string Log => System.IO.Path.Combine(Settings.Dir, "startup.log");
    static double windowMs;

    public static void WindowShown() => windowMs = Since();

    static double Since() => (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;

    public static void FilesShown()
    {
        var line = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{DateTime.Now:yyyy-MM-dd HH:mm}  window {windowMs:0} ms  files {Since():0} ms  {(SystemParameters.PowerLineStatus == PowerLineStatus.Offline ? "on battery" : "plugged in")}  {Updater.Current}");
        Append(line);
    }

    /// CORE-46: something that went wrong without stopping Pathweft (the folder size cache kept in memory, a folder
    /// watcher failure), kept in startup.log among the starts. Each message is written once per run.
    static readonly HashSet<string> noted = new();
    internal const string NoteMark = "  note: ";
    internal static void Note(string message)
    {
        lock (noted) if (!noted.Add(message)) return;
        Append(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm}{NoteMark}{message}"));
    }

    static readonly object writing = new();
    static void Append(string line)
    {
        Task.Run(() =>
        {
            try
            {
                lock (writing)
                {
                    var lines = File.Exists(Log) ? File.ReadAllLines(Log).TakeLast(29).ToList() : new List<string>();
                    lines.Add(line);
                    Directory.CreateDirectory(Settings.Dir);
                    Settings.WriteAllLines(Log, lines);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // only a record
        });
    }

    /// The last start, for About: from the log, so a start hidden at sign-in (not timed) shows the one before.
    public static string Last
    {
        get
        {
            try { return File.Exists(Log) && File.ReadLines(Log).LastOrDefault(l => l.Length > 0 && !l.Contains(NoteMark)) is { } l ? "Last start: " + l : ""; }
            catch (IOException) { return ""; }
        }
    }
}
