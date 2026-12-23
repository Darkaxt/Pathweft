// KEY-04 (docs/TOOLKIT.md): on-screen notices with FlyoutChrome's glass look, click-through non-activating toolwindow
// styles (WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW), per-monitor DPI placement, and Caps/Num Lock hook source.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// WPF/Utils/NotificationsManager.cs, WPF/Windows/Utils/NotificationWindow.xaml.cs.
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FileExplorer.StartMenu;
using Rectangle = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

namespace FileExplorer.Notices;

internal static class ScreenNotice
{
    internal const int WsExTransparent = 0x00000020, WsExToolWindow = 0x00000080, WsExNoActivate = 0x08000000;
    const int GwlExStyle = -20;
    const double EdgeMargin = 24;

    static readonly List<Window> Active = [];
    static DispatcherTimer hideTimer;

#if DEBUG
    internal static Action<string, string, string> ShownForVerification;
    internal static bool? FullscreenForVerification;
#endif

    /// The single entry point for KEY-04 on-screen notices.
    internal static void Show(string kind, string title, string text)
    {
        var cfg = NoticeSettings.Read();
        if (!cfg.On || !cfg.IsKindEnabled(kind)) return;
        if (!cfg.ShowOverFullscreen && IsFullscreenActive()) return;

#if DEBUG
        if (ShownForVerification != null)
        {
            ShownForVerification(kind, title, text);
            return;
        }
#endif
        var app = Application.Current;
        if (app == null) return;
        app.Dispatcher.BeginInvoke(() => ShowOnUi(cfg, title, text));
    }

    /// Hook source for Caps Lock (0x14) and Num Lock (0x90) from Agent.cs.
    internal static void OnLockKey(int vk, bool down)
    {
        if (!down) return;
        if (vk == 0x14)
        {
            bool nextOn = (GetKeyState(0x14) & 1) == 0; // state toggles right after the hook returns
            Show("caps_lock", "Caps Lock", nextOn ? "On" : "Off");
        }
        else if (vk == 0x90)
        {
            bool nextOn = (GetKeyState(0x90) & 1) == 0;
            Show("num_lock", "Num Lock", nextOn ? "On" : "Off");
        }
    }

    /// Computes (Left, Top) in DIPs for a notice of (widthDip, heightDip) on a monitor work area in physical pixels at dpiScale.
    internal static (double Left, double Top) ComputePlacement(Rectangle workAreaPx, double dpiScale, double widthDip, double heightDip, NoticePosition position)
    {
        double scale = dpiScale > 0 ? dpiScale : 1.0;
        double left = workAreaPx.Left / scale;
        double top = workAreaPx.Top / scale;
        double width = workAreaPx.Width / scale;
        double height = workAreaPx.Height / scale;

        double x = position switch
        {
            NoticePosition.TopLeft or NoticePosition.CenterLeft or NoticePosition.BottomLeft => left + EdgeMargin,
            NoticePosition.TopRight or NoticePosition.CenterRight or NoticePosition.BottomRight => left + width - widthDip - EdgeMargin,
            _ => left + (width - widthDip) / 2,
        };
        double y = position switch
        {
            NoticePosition.TopLeft or NoticePosition.TopCenter or NoticePosition.TopRight => top + EdgeMargin,
            NoticePosition.BottomLeft or NoticePosition.BottomCenter or NoticePosition.BottomRight => top + height - heightDip - EdgeMargin,
            _ => top + (height - heightDip) / 2,
        };
        return (Math.Round(x, 1), Math.Round(y, 1));
    }

    internal static void CloseAll()
    {
        hideTimer?.Stop();
        foreach (var w in Active)
            try { w.Close(); } catch (Exception) { }
        Active.Clear();
    }

    static void ShowOnUi(NoticeData cfg, string title, string text)
    {
        CloseAll();
        var screens = TargetScreens(cfg.Display);
        var skin = StartMenuSkin.For(StartMenuOptions.Read());
        foreach (var screen in screens)
        {
            var win = CreateWindow(skin, screen, cfg.Position, title, text);
            Active.Add(win);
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

    static Window CreateWindow(StartMenuSkin skin, Screen screen, NoticePosition position, string title, string text)
    {
        var fg = new SolidColorBrush(skin.Dark ? Colors.White : Colors.Black);
        fg.Freeze();
        var muted = new SolidColorBrush(Color.FromArgb(0xC4, fg.Color.R, fg.Color.G, fg.Color.B));
        muted.Freeze();

        var stack = new StackPanel { Margin = new(18, 12, 18, 12) };
        if (!string.IsNullOrEmpty(title))
            stack.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = fg, HorizontalAlignment = HorizontalAlignment.Center });
        if (!string.IsNullOrEmpty(text))
            stack.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = muted, Margin = new(0, 2, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });

        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            ShowActivated = false,
            Focusable = false,
            IsHitTestVisible = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            Background = Brushes.Transparent,
            Content = stack,
        };

        win.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(win).Handle;
            int ex = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, ex | WsExNoActivate | WsExTransparent | WsExToolWindow);
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
                target.BackgroundColor = Colors.Transparent;
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
            skin.ApplyGlass(hwnd);
        };

        win.Loaded += (_, _) =>
        {
            double scale = MonitorDpiScale(screen);
            var (x, y) = ComputePlacement(screen.WorkingArea, scale, win.ActualWidth, win.ActualHeight, position);
            win.Left = x;
            win.Top = y;
        };
        return win;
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
        return SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4;
    }

    [StructLayout(LayoutKind.Sequential)] struct PointStruct { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("user32.dll")] static extern short GetKeyState(int vk);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out PointStruct pt);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(PointStruct pt, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
}
