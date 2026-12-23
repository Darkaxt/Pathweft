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
/// keeps its place per display and moves back into view when a display is removed or moved.
internal sealed class OsdWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;

    private readonly Border chrome;
    private readonly StackPanel content;
    private readonly Action<string, OsdPosition> onMoved;
    private OsdConfig config = new();
    private string currentDisplay = "";
    private bool applyingPosition;

#if DEBUG
    internal int ExStyleForVerification { get; private set; }
    internal string[] RenderedTextsForVerification { get; private set; } = [];
    internal static (double Left, double Top) ClampRectForVerification(double left, double top, double width, double height, Rect area)
        => Clamp(left, top, width, height, area);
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
        content.Orientation = config.Style == "panel" ? Orientation.Vertical : Orientation.Horizontal;
        byte alpha = (byte)Math.Clamp((int)Math.Round(config.Opacity * 255), 51, 255);
        chrome.Background = new SolidColorBrush(Color.FromArgb(alpha, 17, 19, 24));
        ApplyExStyle();
        EnsureOnScreen();
    }

    internal void UpdateReading(HardwareReading reading, int? coolerPercent, OsdFrameSample frames, bool fahrenheit)
    {
        reading ??= HardwareReading.Empty;
        frames ??= OsdFrameSample.Empty;
        content.Children.Clear();
        var normalBrush = ParseBrush(config.NormalColor, Colors.White);
        var warnBrush = ParseBrush(config.WarnColor, Color.FromRgb(0xF5, 0x9E, 0x0B));
        var hotBrush = ParseBrush(config.HotColor, Color.FromRgb(0xEF, 0x44, 0x44));
        var labelBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
        bool panel = config.Style == "panel";
        var rendered = new List<string>();

        foreach (string id in config.Items)
        {
            var metric = OsdMetrics.ById(id);
            if (metric == null) continue;
            string value = metric.Format(reading, coolerPercent, frames, fahrenheit);
            var level = metric.Level?.Invoke(reading, config) ?? OsdLevel.Normal;
            var valueBrush = level switch { OsdLevel.Hot => hotBrush, OsdLevel.Warn => warnBrush, _ => normalBrush };
            rendered.Add($"{metric.ShortLabel} {value}");

            if (panel)
            {
                var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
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
                    Text = value,
                    Foreground = valueBrush,
                    FontSize = config.FontSize,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(val, 1);
                row.Children.Add(lbl);
                row.Children.Add(val);
                content.Children.Add(row);
            }
            else
            {
                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0) };
                item.Children.Add(new TextBlock
                {
                    Text = metric.ShortLabel + " ",
                    Foreground = labelBrush,
                    FontSize = Math.Max(9, config.FontSize - 2),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 1),
                });
                item.Children.Add(new TextBlock
                {
                    Text = value,
                    Foreground = valueBrush,
                    FontSize = config.FontSize,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Bottom,
                });
                content.Children.Add(item);
            }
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
            var screen = screens.FirstOrDefault(s => s.DeviceName.Equals(currentDisplay, StringComparison.OrdinalIgnoreCase))
                ?? Forms.Screen.PrimaryScreen ?? screens[0];
            currentDisplay = screen.DeviceName;
            var area = WorkAreaDip(screen);
            double w = ActualWidth > 0 ? ActualWidth : 220;
            double h = ActualHeight > 0 ? ActualHeight : 36;
            if (config.Positions.TryGetValue(currentDisplay, out var saved))
            {
                var (x, y) = Clamp(area.Left + saved.X, area.Top + saved.Y, w, h, area);
                Left = x;
                Top = y;
            }
            else
            {
                Left = area.Left + 16;
                Top = area.Top + 16;
            }
        }
        finally { applyingPosition = false; }
    }

    private void SaveCurrentPosition()
    {
        var screen = Forms.Screen.FromPoint(new System.Drawing.Point((int)(Left + ActualWidth / 2), (int)(Top + ActualHeight / 2)));
        currentDisplay = screen.DeviceName;
        var area = WorkAreaDip(screen);
        var pos = new OsdPosition(Math.Round(Left - area.Left, 1), Math.Round(Top - area.Top, 1));
        onMoved?.Invoke(currentDisplay, pos);
    }

    private Rect WorkAreaDip(Forms.Screen screen)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        var wa = screen.WorkingArea;
        return new Rect(wa.Left / sx, wa.Top / sy, wa.Width / sx, wa.Height / sy);
    }

    internal static (double Left, double Top) Clamp(double left, double top, double width, double height, Rect area)
    {
        double maxLeft = Math.Max(area.Left, area.Right - width);
        double maxTop = Math.Max(area.Top, area.Bottom - height);
        return (Math.Clamp(left, area.Left, maxLeft), Math.Clamp(top, area.Top, maxTop));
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
        return IntPtr.Zero;
    }

    private static SolidColorBrush ParseBrush(string hex, Color fallback)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch { return new SolidColorBrush(fallback); }
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
