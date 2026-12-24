using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace FileExplorer;

// NET-96: small topmost network graph window that never activates or steals focus,
// drags to move, remembers its place and opacity, and falls back onto an active screen.
internal sealed class NetworkMiniWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WmMouseActivate = 0x0021;
    private const int WmDpiChanged = 0x02E0;
    private const int MaNoActivate = 3;
    private const double BaseWidth = 260;
    private const double BaseHeight = 110;
    private const double MinVisibleWidth = 60;
    private const double MinVisibleHeight = 40;
    private const double ScreenMargin = 16;

    internal static readonly double[] OpacityChoices = [1.0, 0.9, 0.75, 0.6, 0.45, 0.3];

    internal static NetworkMiniWindow Current { get; private set; }
    internal event Action OpenRequested;

    private readonly Border chrome;
    private readonly TextBlock downText;
    private readonly TextBlock upText;
    private readonly PerformanceGraph graph;
    private readonly MenuItem[] opacityItems;
    private (DateTimeOffset Time, double? Value)[] graphBuffer = [];
    private string lastDownText = "";
    private string lastUpText = "";
    private HwndSource hwndSource;
    private bool applyingPosition;
    private bool dragging;
    private readonly System.Windows.Threading.DispatcherTimer menuWatch;
    private bool displaySubscribed;

#if DEBUG
    internal int ExStyleForVerification { get; private set; }
    internal FrameworkElement ContentForVerification => chrome;
    internal PerformanceGraph GraphForVerification => graph;
    internal string RatesTextForVerification => $"{downText.Text} | {upText.Text}";
    internal ContextMenu ContextMenuForVerification => chrome.ContextMenu;
    internal static NetworkMiniWindow RegisterForVerification(Action onOpen = null)
    {
        if (Current != null) return Current;
        var win = new NetworkMiniWindow();
        if (onOpen != null) win.OpenRequested += onOpen;
        Current = win;
        return win;
    }
    internal static void ResetForVerification()
    {
        var win = Current;
        Current = null;
        if (win != null) win.Unsubscribe();
    }
#endif

    internal NetworkMiniWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;

        double scale = Math.Max(1, Settings.TextScale);
        Width = BaseWidth * scale;
        Height = BaseHeight * scale;
        Opacity = ClampOpacity(NetworkPrefs.Shared.MiniOpacity);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var downPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var downArrow = new TextBlock
        {
            Text = "↓ ",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        downArrow.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        downText = new TextBlock
        {
            Text = "0 B/s",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        downPanel.Children.Add(downArrow);
        downPanel.Children.Add(downText);
        header.Children.Add(downPanel);

        var upPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        var upArrow = new TextBlock
        {
            Text = "↑ ",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        upArrow.SetResourceReference(TextBlock.ForegroundProperty, "TransferWarn");
        upText = new TextBlock
        {
            Text = "0 B/s",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        upPanel.Children.Add(upArrow);
        upPanel.Children.Add(upText);
        Grid.SetColumn(upPanel, 1);
        header.Children.Add(upPanel);

        root.Children.Add(header);

        graph = new PerformanceGraph { Window = PerformanceGraph.CardWindow };
        Grid.SetRow(graph, 1);
        root.Children.Add(graph);

        chrome = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 8),
            BorderThickness = new Thickness(1),
            Child = root,
            LayoutTransform = scale > 1 ? new ScaleTransform(scale, scale) : null,
        };
        chrome.SetResourceReference(Border.BackgroundProperty, "Palette.1C2029");
        chrome.SetResourceReference(Border.BorderBrushProperty, "Palette.2EFFFFFF");
        chrome.SetResourceReference(TextElement.ForegroundProperty, "Palette.E8EEF6");

        var (menu, items) = BuildMenu();
        opacityItems = items;
        chrome.ContextMenu = menu;
        Content = chrome;

        // The window is never active, so Windows does not tell the menu about a click elsewhere: look for one while it is open.
        menuWatch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        menuWatch.Tick += (_, _) =>
        {
            bool pressed = GetAsyncKeyState(0x01) < 0 || GetAsyncKeyState(0x02) < 0;
            if (pressed && !menu.IsMouseOver) menu.IsOpen = false;
        };
        menu.Opened += (_, _) => menuWatch.Start();
        menu.Closed += (_, _) => menuWatch.Stop();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            hwndSource = HwndSource.FromHwnd(hwnd);
            hwndSource?.AddHook(WndProc);
            ApplyExStyle();
            EnsureOnScreen();
            if (!displaySubscribed)
            {
                SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
                displaySubscribed = true;
            }
        };

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            // Another screen's scaling must not send the window back to its old place in the middle of the drag.
            dragging = true;
            try
            {
                DragMove();
                SavePosition();
            }
            catch (InvalidOperationException) { }
            finally { dragging = false; }
            EnsureOnScreen();
        };
    }

    internal static NetworkMiniWindow ShowOnly(Action onOpen = null)
    {
        if (Current != null)
        {
            Current.EnsureOnScreen();
            return Current;
        }
        var win = new NetworkMiniWindow();
        if (onOpen != null) win.OpenRequested += onOpen;
        Current = win;
        NetworkPrefs.Shared.MiniOpen = true;
        NetworkPrefs.Shared.Save(false);
        win.Show();
        return win;
    }

    internal static void Toggle(Action onOpen = null)
    {
        if (Current != null) Current.CloseByUser();
        else ShowOnly(onOpen);
    }

    internal static void CloseForShutdown() => Current?.CloseWithoutSaving();

    internal void CloseByUser()
    {
        NetworkPrefs.Shared.MiniOpen = false;
        NetworkPrefs.Shared.Save(false);
        Close();
    }

    internal void CloseWithoutSaving() => Close();

    internal static double ClampOpacity(double value) => double.IsFinite(value) ? Math.Clamp(value, 0.3, 1.0) : 0.9;

    internal void Update(IReadOnlyList<(DateTimeOffset Time, double In, double Out)> points, double inRate, double outRate)
    {
        string down = FormatRate(inRate);
        if (down != lastDownText) { lastDownText = down; downText.Text = down; }
        string up = FormatRate(outRate);
        if (up != lastUpText) { lastUpText = up; upText.Text = up; }

        int count = points?.Count ?? 0;
        if (graphBuffer.Length != count)
            graphBuffer = count == 0 ? [] : new (DateTimeOffset Time, double? Value)[count];
        for (int i = 0; i < count; i++)
        {
            var p = points[i];
            graphBuffer[i] = (p.Time, Math.Max(0, p.In) + Math.Max(0, p.Out));
        }
        graph.SetHistory(graphBuffer, 0, 12);
    }

    internal static Point Place(double? left, double? top, Size size, Rect[] workAreas, Rect primary)
    {
        if (left is { } lx && top is { } ty && double.IsFinite(lx) && double.IsFinite(ty) && workAreas != null)
        {
            var box = new Rect(lx, ty, Math.Max(1, size.Width), Math.Max(1, size.Height));
            for (int i = 0; i < workAreas.Length; i++)
            {
                var inter = Rect.Intersect(box, workAreas[i]);
                if (!inter.IsEmpty && inter.Width >= MinVisibleWidth && inter.Height >= MinVisibleHeight)
                    return new Point(lx, ty);
            }
        }
        double x = Math.Max(primary.Left, primary.Right - size.Width - ScreenMargin);
        double y = Math.Max(primary.Top, primary.Bottom - size.Height - ScreenMargin);
        return new Point(x, y);
    }

    internal void EnsureOnScreen()
    {
        if (applyingPosition || dragging) return;
        applyingPosition = true;
        try
        {
            var (areas, primary) = WorkAreasDip();
            var size = new Size(ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
            var target = Place(NetworkPrefs.Shared.MiniLeft, NetworkPrefs.Shared.MiniTop, size, areas, primary);
            Left = target.X;
            Top = target.Y;
        }
        finally { applyingPosition = false; }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Unsubscribe();
        if (ReferenceEquals(Current, this)) Current = null;
    }

    private void Unsubscribe()
    {
        menuWatch.Stop();
        if (displaySubscribed)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            displaySubscribed = false;
        }
        hwndSource?.RemoveHook(WndProc);
        hwndSource = null;
    }

    private void OnDisplaySettingsChanged(object sender, EventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(EnsureOnScreen);
    }

    private void SavePosition()
    {
        NetworkPrefs.Shared.MiniLeft = Left;
        NetworkPrefs.Shared.MiniTop = Top;
        NetworkPrefs.Shared.Save(false);
    }

    private (ContextMenu Menu, MenuItem[] OpacityItems) BuildMenu()
    {
        var menu = new ContextMenu();
        var transparency = new MenuItem { Header = "Transparency" };
        var items = new MenuItem[OpacityChoices.Length];
        for (int i = 0; i < OpacityChoices.Length; i++)
        {
            double level = OpacityChoices[i];
            var item = new MenuItem
            {
                Header = $"{(int)Math.Round(level * 100)} %",
                IsCheckable = true,
                Tag = level,
            };
            item.Click += (_, _) => SetOpacity(level);
            transparency.Items.Add(item);
            items[i] = item;
        }
        menu.Items.Add(transparency);

        var open = new MenuItem { Header = "Open Network" };
        open.Click += (_, _) => OpenRequested?.Invoke();
        menu.Items.Add(open);

        menu.Items.Add(new Separator());

        var close = new MenuItem { Header = "Close" };
        close.Click += (_, _) => CloseByUser();
        menu.Items.Add(close);

        menu.Opened += (_, _) => SyncOpacityChecks();
        return (menu, items);
    }

    private void SetOpacity(double value)
    {
        double clamped = ClampOpacity(value);
        Opacity = clamped;
        NetworkPrefs.Shared.MiniOpacity = clamped;
        NetworkPrefs.Shared.Save(false);
        SyncOpacityChecks();
    }

    private void SyncOpacityChecks()
    {
        double current = ClampOpacity(Opacity);
        for (int i = 0; i < opacityItems.Length; i++)
        {
            double level = (double)opacityItems[i].Tag;
            opacityItems[i].IsChecked = Math.Abs(current - level) < 0.01;
        }
    }

    private (Rect[] Areas, Rect Primary) WorkAreasDip()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        var screens = Forms.Screen.AllScreens;
        if (screens.Length == 0)
        {
            var wa = SystemParameters.WorkArea;
            return ([wa], wa);
        }
        var areas = new Rect[screens.Length];
        Rect primary = SystemParameters.WorkArea;
        for (int i = 0; i < screens.Length; i++)
        {
            var r = screens[i].WorkingArea;
            var dip = new Rect(r.Left / sx, r.Top / sy, r.Width / sx, r.Height / sy);
            areas[i] = dip;
            if (screens[i].Primary) primary = dip;
        }
        return (areas, primary);
    }

    private void ApplyExStyle()
    {
        int desired = WsExNoActivate | WsExToolWindow;
#if DEBUG
        ExStyleForVerification = desired;
#endif
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int current = GetWindowLong(hwnd, GwlExStyle);
        int next = (current | WsExNoActivate | WsExToolWindow) & ~WsExTransparent;
        SetWindowLong(hwnd, GwlExStyle, next);
#if DEBUG
        ExStyleForVerification = next;
#endif
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmMouseActivate)
        {
            handled = true;
            return new IntPtr(MaNoActivate);
        }
        if (msg == WmDpiChanged)
            Dispatcher.BeginInvoke(EnsureOnScreen);
        return IntPtr.Zero;
    }

    private static string FormatRate(double bytes) => MainWindow.Fmt((long)Math.Max(0, bytes)) + "/s";

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
