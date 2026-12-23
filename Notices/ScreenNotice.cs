// KEY-04 (docs/TOOLKIT.md): on-screen notices with FlyoutChrome's glass look, click-through non-activating toolwindow
// styles (WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW), per-monitor pixel placement via SetWindowPos,
// cached settings via FileSystemWatcher, cross-process forwarding from window to helper, lock-key hook source, and
// power adapter / power mode watchers independent of automations.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// WPF/Utils/NotificationsManager.cs, WPF/Windows/Utils/NotificationWindow.xaml.cs.
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileExplorer.StartMenu;
using FileExplorer.Thermals;
using Microsoft.Win32;
using Rectangle = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

namespace FileExplorer.Notices;

internal static class ScreenNotice
{
    internal const int WsExTransparent = 0x00000020, WsExToolWindow = 0x00000080, WsExNoActivate = 0x08000000;
    const int GwlExStyle = -20;
    const uint SwpNoSize = 0x0001, SwpNoActivate = 0x0010, SwpShowWindow = 0x0040;
    static readonly IntPtr HwndTopmost = new(-1);
    const double EdgeMarginDip = 24;

    sealed record ForwardedNotice(string Kind, string Title, string Text, long Seq);

    static readonly object Sync = new();
    static readonly List<Window> Active = [];
    static DispatcherTimer hideTimer;
    static FileSystemWatcher watcher;
    static volatile NoticeData cached = new();
    static bool capsHeld, numHeld;
    static long lastForwardedSeq;
    static System.Windows.Forms.PowerLineStatus? lastPowerLine;
    static CancellationTokenSource laptopPollCts;
    static volatile bool laptopReports;

#if DEBUG
    internal static Action<string, string, string> ShownForVerification;
    internal static bool? FullscreenForVerification;
    internal static bool OffscreenForVerification;
    internal static Window LastWindowForVerification;
    internal static void ReloadForVerification() { cached = NoticeSettings.Read(); }
#endif

    internal static void Start()
    {
        lock (Sync)
        {
            if (watcher != null) return;
            Directory.CreateDirectory(Settings.Dir);
            watcher = new FileSystemWatcher(Settings.Dir) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime };
            watcher.Changed += OnFileChanged;
            watcher.Created += OnFileChanged;
            watcher.Renamed += OnFileChanged;
            watcher.EnableRaisingEvents = true;
        }
        ReloadSettings();
        lastPowerLine = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    internal static void Stop()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        lock (Sync)
        {
            watcher?.Dispose();
            watcher = null;
            laptopPollCts?.Cancel();
            laptopPollCts?.Dispose();
            laptopPollCts = null;
        }
        CloseAll();
    }

    static void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        if (string.Equals(e.Name, "notices.json", StringComparison.OrdinalIgnoreCase))
            ReloadSettings();
        else if (string.Equals(e.Name, "notice-show.json", StringComparison.OrdinalIgnoreCase))
            ReadForwarded();
    }

    static void ReloadSettings()
    {
        var data = NoticeSettings.Read();
        cached = data;
        if (data.On && Agent.IsRunningHere) Agent.EnsureKeyboardHook();
        SyncLaptopWatcher(data);
        if (Agent.IsRunningHere) Thermals.SpecialKeys.SyncLoop(); // five kinds come from the laptop's keys
    }

    /// A kind that only the laptop's special keys report is on.
    internal static bool WantsKeys => cached is { On: true } data && KeyKinds.Any(data.IsKindEnabled);
    static readonly string[] KeyKinds = ["fn_lock", "camera", "touchpad", "airplane_mode", "keyboard_light"];

    static void SyncLaptopWatcher(NoticeData data)
    {
        bool needLaptop = data.On && (data.IsKindEnabled("power_mode") || data.IsKindEnabled("power_adapter"));
        lock (Sync)
        {
            if (needLaptop && laptopPollCts == null)
            {
                laptopPollCts = new CancellationTokenSource();
                var ct = laptopPollCts.Token;
                _ = Task.Run(() => LaptopNoticeLoopAsync(ct), ct);
            }
            else if (!needLaptop && laptopPollCts != null)
            {
                laptopPollCts.Cancel();
                laptopPollCts.Dispose();
                laptopPollCts = null;
                laptopReports = false;
            }
        }
    }

    static async Task LaptopNoticeLoopAsync(CancellationToken ct)
    {
        string lastMode = null, lastSource = null;
        bool seeded = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var info = await LaptopClient.StatusAsync(ct).ConfigureAwait(false);
                if (info is { Supported: true })
                {
                    string mode = info.Mode;
                    string src = string.Equals(info.Source, "unknown", StringComparison.OrdinalIgnoreCase) ? null : info.Source;
                    if (!seeded)
                    {
                        // First reading after start is never treated as a change.
                        lastMode = mode;
                        lastSource = src;
                        seeded = true;
                        laptopReports = src != null;
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(mode) && !string.Equals(lastMode, mode, StringComparison.OrdinalIgnoreCase))
                        {
                            lastMode = mode;
                            Show("power_mode", "Power mode", LaptopClient.ModeName(mode));
                        }
                        if (!string.IsNullOrEmpty(src) && !string.Equals(lastSource, src, StringComparison.OrdinalIgnoreCase))
                        {
                            lastSource = src;
                            string text = src switch { "adapter" => "Connected", "low_wattage" => "Weak charger connected", "battery" => "On battery", _ => src };
                            Show("power_adapter", "Power adapter", text);
                        }
                    }
                }
                else if (info is { Supported: false, Error: null })
                {
                    return; // Not a supported Lenovo laptop; Windows PowerModeChanged covers adapter notices.
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception) { }
            try { await Task.Delay(5000, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    static void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.StatusChange) return;
        var now = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus;
        if (lastPowerLine == now) return;
        lastPowerLine = now;
        // If laptop polling is active and already handles adapter + weak charger, skip duplicate generic notice.
        if (laptopReports) return;
        if (now is System.Windows.Forms.PowerLineStatus.Online or System.Windows.Forms.PowerLineStatus.Offline)
            Show("power_adapter", "Power adapter", now == System.Windows.Forms.PowerLineStatus.Online ? "Connected" : "On battery");
    }

    static void ReadForwarded()
    {
        try
        {
            string path = NoticeSettings.CrossProcessPath;
            if (!File.Exists(path)) return;
            var msg = JsonSerializer.Deserialize<ForwardedNotice>(File.ReadAllText(path));
            if (msg == null || msg.Seq <= lastForwardedSeq) return;
            lastForwardedSeq = msg.Seq;
            Show(msg.Kind, msg.Title, msg.Text);
        }
        catch (Exception) { }
    }

    /// Whether a notice of this kind is shown now.
    internal static bool Wants(string kind)
    {
        var cfg = watcher != null ? cached : NoticeSettings.Read();
        return cfg.On && cfg.IsKindEnabled(kind) && (cfg.ShowOverFullscreen || !IsFullscreenActive());
    }

    /// The single entry point for KEY-04 on-screen notices.
    /// In the window process, forwards to the running helper via notice-show.json so one process owns replacement
    /// and never duplicates; if the helper is not running, shows directly on the window's dispatcher.
    internal static void Show(string kind, string title, string text)
    {
#if DEBUG
        if (ShownForVerification != null)
        {
            var vcfg = NoticeSettings.Read();
            if (!vcfg.On || !vcfg.IsKindEnabled(kind)) return;
            if (!vcfg.ShowOverFullscreen && IsFullscreenActive()) return;
            ShownForVerification(kind, title, text);
            return;
        }
#endif
        if (!Agent.IsRunningHere && Agent.IsReady)
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                string partial = NoticeSettings.CrossProcessPath + ".new";
                File.WriteAllText(partial, JsonSerializer.Serialize(new ForwardedNotice(kind, title, text, DateTime.UtcNow.Ticks)));
                File.Move(partial, NoticeSettings.CrossProcessPath, overwrite: true);
                return;
            }
            catch (Exception) { }
        }

        var cfg = watcher != null ? cached : NoticeSettings.Read();
        if (!cfg.On || !cfg.IsKindEnabled(kind)) return;
        var app = Application.Current;
        if (app == null) return;
        app.Dispatcher.BeginInvoke(() =>
        {
            if (!cfg.ShowOverFullscreen && IsFullscreenActive()) return;
            ShowOnUi(cfg, title, text);
        });
    }

    /// Fast hook callback from Agent.cs: no file I/O, no SHQueryUserNotificationState, no repeat spam while held.
    /// Reads toggle state on the helper's dispatcher after key-up (GetKeyState on the hook thread does not track global toggle state).
    internal static void OnLockKey(int vk, bool down)
    {
        if (vk == 0x14)
        {
            if (down) { capsHeld = true; return; }
            if (!capsHeld) return;
            capsHeld = false;
            var app = Application.Current;
            app?.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                Show("caps_lock", "Caps Lock", (GetKeyState(0x14) & 1) != 0 ? "On" : "Off"));
        }
        else if (vk == 0x90)
        {
            if (down) { numHeld = true; return; }
            if (!numHeld) return;
            numHeld = false;
            var app = Application.Current;
            app?.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                Show("num_lock", "Num Lock", (GetKeyState(0x90) & 1) != 0 ? "On" : "Off"));
        }
    }

    /// Computes physical pixel placement (X, Y) on a monitor work area in physical pixels at dpiScale,
    /// avoiding WPF cross-monitor DIP scaling bugs.
    internal static (int X, int Y) ComputePlacementPx(Rectangle workAreaPx, double dpiScale, double widthDip, double heightDip, NoticePosition position)
    {
        double scale = dpiScale > 0 ? dpiScale : 1.0;
        int wPx = (int)Math.Round(widthDip * scale);
        int hPx = (int)Math.Round(heightDip * scale);
        int marginPx = (int)Math.Round(EdgeMarginDip * scale);

        int x = position switch
        {
            NoticePosition.TopLeft or NoticePosition.CenterLeft or NoticePosition.BottomLeft => workAreaPx.Left + marginPx,
            NoticePosition.TopRight or NoticePosition.CenterRight or NoticePosition.BottomRight => workAreaPx.Right - wPx - marginPx,
            _ => workAreaPx.Left + (workAreaPx.Width - wPx) / 2,
        };
        int y = position switch
        {
            NoticePosition.TopLeft or NoticePosition.TopCenter or NoticePosition.TopRight => workAreaPx.Top + marginPx,
            NoticePosition.BottomLeft or NoticePosition.BottomCenter or NoticePosition.BottomRight => workAreaPx.Bottom - hPx - marginPx,
            _ => workAreaPx.Top + (workAreaPx.Height - hPx) / 2,
        };
        return (x, y);
    }

    internal static void CloseAll()
    {
        var app = Application.Current;
        if (app != null && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(CloseAll);
            return;
        }
        hideTimer?.Stop();
        foreach (var w in Active)
            try { w.Close(); } catch (Exception) { }
        Active.Clear();
    }

    internal static Window CreateNoticeWindow(StartMenuSkin skin, Screen screen, NoticePosition position, string title, string text)
    {
        var fg = new SolidColorBrush(skin.Dark ? Colors.White : Colors.Black);
        fg.Freeze();
        var muted = new SolidColorBrush(Color.FromArgb(0xC4, fg.Color.R, fg.Color.G, fg.Color.B));
        muted.Freeze();

        var tint = skin.Tint;
        var fill = new SolidColorBrush(Color.FromArgb(0xEE, tint.R, tint.G, tint.B));
        fill.Freeze();
        var edge = new SolidColorBrush(Color.FromArgb(0x30, fg.Color.R, fg.Color.G, fg.Color.B));
        edge.Freeze();

        var stack = new StackPanel { Margin = new(18, 12, 18, 12) };
        if (!string.IsNullOrEmpty(title))
            stack.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = fg, HorizontalAlignment = HorizontalAlignment.Center });
        if (!string.IsNullOrEmpty(text))
            stack.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = muted, Margin = new(0, 2, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });

        var win = new Window
        {
            // Layered: only then does Windows give the clicks to what is below.
            AllowsTransparency = true,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            ShowActivated = false,
            Focusable = false,
            IsHitTestVisible = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            Background = Brushes.Transparent,
            Content = new Border { CornerRadius = new(8), Background = fill, BorderBrush = edge, BorderThickness = new(1), Child = stack },
        };

        win.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(win).Handle;
            int ex = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, ex | WsExNoActivate | WsExTransparent | WsExToolWindow);
        };

        win.Loaded += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(win).Handle;
#if DEBUG
            if (OffscreenForVerification)
            {
                SetWindowPos(hwnd, HwndTopmost, -32000, -32000, 0, 0, SwpNoSize | SwpNoActivate);
                return;
            }
#endif
            double scale = MonitorDpiScale(screen);
            var (x, y) = ComputePlacementPx(screen.WorkingArea, scale, win.ActualWidth, win.ActualHeight, position);
            SetWindowPos(hwnd, HwndTopmost, x, y, 0, 0, SwpNoSize | SwpNoActivate | SwpShowWindow);
        };
        return win;
    }

    static void ShowOnUi(NoticeData cfg, string title, string text)
    {
        CloseAll();
        var screens = TargetScreens(cfg.Display);
        var skin = StartMenuSkin.For(StartMenuOptions.Read());
        foreach (var screen in screens)
        {
            var win = CreateNoticeWindow(skin, screen, cfg.Position, title, text);
            Active.Add(win);
#if DEBUG
            LastWindowForVerification = win;
#endif
            win.Show();
        }
        hideTimer ??= new DispatcherTimer();
        hideTimer.Stop();
        hideTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(cfg.DurationSeconds, 1, 10));
        hideTimer.Tick -= OnHideTick;
        hideTimer.Tick += OnHideTick;
        hideTimer.Start();
    }

    static void OnHideTick(object sender, EventArgs e) => CloseAll();

    static Screen[] TargetScreens(NoticeDisplay display)
    {
        if (display == NoticeDisplay.All) return Screen.AllScreens;
        if (display == NoticeDisplay.Pointer && GetCursorPos(out var pt))
            return [Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y))];
        return [Screen.PrimaryScreen ?? Screen.AllScreens[0]];
    }

    static double MonitorDpiScale(Screen screen)
    {
        var pt = new PointStruct { X = screen.Bounds.Left + 1, Y = screen.Bounds.Top + 1 };
        IntPtr mon = MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
        if (mon != IntPtr.Zero && GetDpiForMonitor(mon, 0, out uint dx, out _) == 0 && dx > 0)
            return dx / 96.0;
        return 1.0;
    }

    static bool IsFullscreenActive()
    {
#if DEBUG
        if (FullscreenForVerification is { } fake) return fake;
#endif
        if (SHQueryUserNotificationState(out int state) != 0) return false;
        if (state is 3 or 4) return true; // QUNS_RUNNING_D3D_FULL_SCREEN, QUNS_PRESENTATION_MODE
        if (state == 2) return Automations.ProcessEventSource.IsForegroundFullScreen(); // QUNS_BUSY: exclude maximised borderless unless covering monitor
        return false;
    }

    [StructLayout(LayoutKind.Sequential)] struct PointStruct { public int X, Y; }

    [DllImport("user32.dll")] static extern short GetKeyState(int vk);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out PointStruct pt);
    [DllImport("user32.dll")] internal static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(PointStruct pt, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
}
