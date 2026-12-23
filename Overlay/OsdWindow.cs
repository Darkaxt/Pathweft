// Ported from Lenovo Legion Toolkit OsdWindowBase.cs, OsdBarWindow.xaml.cs and OsdPanelWindow.xaml.cs
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using FileExplorer.Thermals;
using Forms = System.Windows.Forms;

namespace FileExplorer.Overlay;

/// OSD-01: topmost layered overlay window that never activates, passes clicks through while locked,
/// keeps its place per display in physical pixels and moves back into view on DPI, display or content size changes.
internal sealed class OsdWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;
    private const int WmMouseActivate = 0x0021;
    private const int WmDpiChanged = 0x02E0;
    private const int MaNoActivate = 3;
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private sealed record RowVisual(string MetricId, TextBlock Label, TextBlock Value);

    private readonly Border chrome;
    private readonly StackPanel content;
    private readonly Action<string, OsdPosition> onMoved;
    private readonly List<RowVisual> rows = [];
    private OsdConfig config = new();
    private string currentDisplay = "";
    private string builtStyle = "";
    private string[] builtItems = [];
    private bool applyingPosition;

#if DEBUG
    internal int ExStyleForVerification { get; private set; }
    internal string[] RenderedTextsForVerification { get; private set; } = [];
    internal int RowVisualCountForVerification => rows.Count;
    internal static (int Left, int Top) ClampPixelsForVerification(int left, int top, int width, int height, int areaLeft, int areaTop, int areaWidth, int areaHeight)
        => ClampPixels(left, top, width, height, areaLeft, areaTop, areaWidth, areaHeight);
#endif

    internal OsdWindow(Action<string, OsdPosition> onMoved = null)
    {
        this.onMoved = onMoved;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;

        content = new StackPanel { Orientation = Orientation.Horizontal };
        chrome = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6),
            Background = new SolidColorBrush(Color.FromArgb(217, 17, 19, 24)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = content,
        };
        Content = chrome;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
            ApplyExStyle();
            EnsureOnScreen();
        };

        SizeChanged += (_, _) =>
        {
            if (IsLoaded && !applyingPosition) ClampCurrentWindowPixels();
        };

        MouseLeftButtonDown += (_, e) =>
        {
            if (config.Locked || e.ChangedButton != MouseButton.Left) return;
            try
            {
                DragMove();
                SaveCurrentPosition();
            }
            catch (InvalidOperationException) { }
        };
    }

    internal void ApplyConfig(OsdConfig cfg)
    {
        config = (cfg ?? new OsdConfig()).Normalize();
        if (!string.IsNullOrWhiteSpace(config.LastDisplay))
            currentDisplay = config.LastDisplay;
        content.Orientation = config.Style == "panel" ? Orientation.Vertical : Orientation.Horizontal;
        byte alpha = (byte)Math.Clamp((int)Math.Round(config.Opacity * 255), 51, 255);
        chrome.Background = new SolidColorBrush(Color.FromArgb(alpha, 17, 19, 24));
        EnsureRowsBuilt();
        ApplyExStyle();
        EnsureOnScreen();
    }

    internal void EnsureTopmost()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoActivate | SwpNoMove | SwpNoSize);
    }

    private void EnsureRowsBuilt()
    {
        if (builtStyle == config.Style && builtItems.SequenceEqual(config.Items)) return;
        builtStyle = config.Style;
        builtItems = [.. config.Items];
        content.Children.Clear();
        rows.Clear();
        var labelBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
        bool panel = config.Style == "panel";

        foreach (string id in config.Items)
        {
            var metric = OsdMetrics.ById(id);
            if (metric == null) continue;
            if (panel)
            {
                var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var lbl = new TextBlock
                {
                    Text = metric.ShortLabel,
                    Foreground = labelBrush,
                    FontSize = Math.Max(9, config.FontSize - 2),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 12, 0),
                };
                var val = new TextBlock
                {
                    Text = "--",
                    FontSize = config.FontSize,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(val, 1);
                grid.Children.Add(lbl);
                grid.Children.Add(val);
                content.Children.Add(grid);
                rows.Add(new RowVisual(id, lbl, val));
            }
            else
            {
                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0) };
                var lbl = new TextBlock
                {
                    Text = metric.ShortLabel + " ",
                    Foreground = labelBrush,
                    FontSize = Math.Max(9, config.FontSize - 2),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 1),
                };
                var val = new TextBlock
                {
                    Text = "--",
                    FontSize = config.FontSize,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Bottom,
                };
                item.Children.Add(lbl);
                item.Children.Add(val);
                content.Children.Add(item);
                rows.Add(new RowVisual(id, lbl, val));
            }
        }
    }

    internal void UpdateReading(HardwareReading reading, int? coolerPercent, OsdFrameSample frames, bool fahrenheit)
    {
        reading ??= HardwareReading.Empty;
        frames ??= OsdFrameSample.Empty;
        EnsureRowsBuilt();
        var normalBrush = ParseBrush(config.NormalColor, Colors.White);
        var warnBrush = ParseBrush(config.WarnColor, Color.FromRgb(0xF5, 0x9E, 0x0B));
        var hotBrush = ParseBrush(config.HotColor, Color.FromRgb(0xEF, 0x44, 0x44));
        var rendered = new List<string>(rows.Count);
        double labelSize = Math.Max(9, config.FontSize - 2);

        foreach (var row in rows)
        {
            var metric = OsdMetrics.ById(row.MetricId);
            if (metric == null) continue;
            string value = metric.Format(reading, coolerPercent, frames, fahrenheit);
            var level = metric.Level?.Invoke(reading, config) ?? OsdLevel.Normal;
            row.Label.FontSize = labelSize;
            row.Value.FontSize = config.FontSize;
            row.Value.Text = value;
            row.Value.Foreground = level switch { OsdLevel.Hot => hotBrush, OsdLevel.Warn => warnBrush, _ => normalBrush };
            rendered.Add($"{metric.ShortLabel} {value}");
        }
#if DEBUG
        RenderedTextsForVerification = rendered.ToArray();
#endif
    }

    internal void EnsureOnScreen()
    {
        if (applyingPosition) return;
        applyingPosition = true;
        try
        {
            var screens = Forms.Screen.AllScreens;
            if (screens.Length == 0) return;
            // The display it was put on, also after that display was away for a while.
            string wanted = string.IsNullOrWhiteSpace(config.LastDisplay) ? currentDisplay : config.LastDisplay;
            var screen = screens.FirstOrDefault(s => s.DeviceName.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                ?? Forms.Screen.PrimaryScreen ?? screens[0];
            currentDisplay = screen.DeviceName;
            var wa = screen.WorkingArea;
            var (w, h) = WindowPixelSize();
            int targetX = config.Positions.TryGetValue(currentDisplay, out var saved) ? wa.Left + saved.X : wa.Left + 16;
            int targetY = saved != null ? wa.Top + saved.Y : wa.Top + 16;
            var (x, y) = ClampPixels(targetX, targetY, w, h, wa.Left, wa.Top, wa.Width, wa.Height);
            MoveWindowPixels(x, y);
        }
        finally { applyingPosition = false; }
    }

    private void ClampCurrentWindowPixels()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect)) return;
        int w = Math.Max(1, rect.Right - rect.Left);
        int h = Math.Max(1, rect.Bottom - rect.Top);
        var screen = Forms.Screen.FromPoint(new System.Drawing.Point(rect.Left + w / 2, rect.Top + h / 2));
        var wa = screen.WorkingArea;
        var (x, y) = ClampPixels(rect.Left, rect.Top, w, h, wa.Left, wa.Top, wa.Width, wa.Height);
        if (x != rect.Left || y != rect.Top)
        {
            applyingPosition = true;
            try { MoveWindowPixels(x, y); }
            finally { applyingPosition = false; }
        }
    }

    private void SaveCurrentPosition()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect)) return;
        int w = Math.Max(1, rect.Right - rect.Left);
        int h = Math.Max(1, rect.Bottom - rect.Top);
        var screen = Forms.Screen.FromPoint(new System.Drawing.Point(rect.Left + w / 2, rect.Top + h / 2));
        currentDisplay = screen.DeviceName;
        var wa = screen.WorkingArea;
        var (cx, cy) = ClampPixels(rect.Left, rect.Top, w, h, wa.Left, wa.Top, wa.Width, wa.Height);
        onMoved?.Invoke(currentDisplay, new OsdPosition(cx - wa.Left, cy - wa.Top));
    }

    private (int Width, int Height) WindowPixelSize()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var rect) && rect.Right > rect.Left && rect.Bottom > rect.Top)
            return (rect.Right - rect.Left, rect.Bottom - rect.Top);
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        return ((int)Math.Ceiling((ActualWidth > 0 ? ActualWidth : 220) * sx), (int)Math.Ceiling((ActualHeight > 0 ? ActualHeight : 36) * sy));
    }

    private void MoveWindowPixels(int x, int y)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SwpNoActivate | SwpNoSize | SwpNoZOrder);
    }

    internal static (int Left, int Top) ClampPixels(int left, int top, int width, int height, int areaLeft, int areaTop, int areaWidth, int areaHeight)
    {
        int maxLeft = Math.Max(areaLeft, areaLeft + areaWidth - width);
        int maxTop = Math.Max(areaTop, areaTop + areaHeight - height);
        return (Math.Clamp(left, areaLeft, maxLeft), Math.Clamp(top, areaTop, maxTop));
    }

    private void ApplyExStyle()
    {
        int desired = WsExNoActivate | WsExToolWindow | WsExLayered | (config.Locked ? WsExTransparent : 0);
#if DEBUG
        ExStyleForVerification = desired;
#endif
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int current = GetWindowLong(hwnd, GwlExStyle);
        int next = (current | WsExNoActivate | WsExToolWindow | WsExLayered) & ~WsExTransparent;
        if (config.Locked) next |= WsExTransparent;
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

    private static SolidColorBrush ParseBrush(string hex, Color fallback)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch { return new SolidColorBrush(fallback); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
}
