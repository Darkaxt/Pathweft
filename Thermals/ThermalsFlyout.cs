using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer.Thermals;

/// THERM-06: the taskbar readout's click panel: the Thermals view (current values, the shared time windows over the
/// service's history, the cooler) in a borderless window above the readout; it closes when it loses focus.
/// "Open Thermals page" opens Performance, Thermals in Pathweft's window (spikes and stability events).
internal sealed class ThermalsFlyout : Window
{
    internal long HiddenAt { get; private set; }
    internal ThermalsView View { get; }

    internal ThermalsFlyout(ThermalsHost host)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true;
        Width = 520; Height = 360;
        Title = "Pathweft thermals";
        SetResourceReference(BackgroundProperty, "Palette.1C2029");
        SetResourceReference(BorderBrushProperty, "CardBorder");
        BorderThickness = new Thickness(1);
        View = new ThermalsView(false, host.Stability, () => host.Cooler) { Margin = new Thickness(14, 10, 14, 12) };
        var root = new DockPanel();
        var head = new DockPanel { Margin = new Thickness(14, 10, 14, 0) };
        var open = new Button { Content = "Open Thermals page", Padding = new Thickness(10, 5, 10, 5) };
        open.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(open, "Open the Thermals page in Pathweft");
        open.Click += (_, _) => { Hide(); ThermalsHost.Route(ThermalsHost.PageRequest); };
        DockPanel.SetDock(open, Dock.Right);
        head.Children.Add(open);
        var quick = new Button { Content = "Quick controls", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 0) };
        quick.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(quick, "Open Quick controls");
        quick.Click += (_, _) => { Hide(); QuickControlsWindow.Toggle(host); };
        DockPanel.SetDock(quick, Dock.Right);
        head.Children.Add(quick);
        var title = new TextBlock { Text = "Thermals", FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        head.Children.Add(title);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        root.Children.Add(View);
        Content = root;
        Deactivated += (_, _) => { if (IsVisible) Hide(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) HiddenAt = Environment.TickCount64; };
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Hide(); };
    }

    /// Above the readout (anchor in screen pixels), kept on its screen's work area; centred at the bottom without one.
    internal void ShowNear(System.Drawing.Rectangle anchor)
    {
        var screen = anchor.IsEmpty ? System.Windows.Forms.Screen.PrimaryScreen : System.Windows.Forms.Screen.FromRectangle(anchor);
        var work = screen.WorkingArea;
        Show(); // the size in pixels needs the window's DPI
        var dpi = VisualTreeHelper.GetDpi(this);
        double w = ActualWidth * dpi.DpiScaleX, h = ActualHeight * dpi.DpiScaleY;
        double x = anchor.IsEmpty ? work.Left + (work.Width - w) / 2 : anchor.Left + anchor.Width / 2.0 - w / 2;
        double y = (anchor.IsEmpty ? work.Bottom : Math.Min(anchor.Top, work.Bottom)) - h - 8 * dpi.DpiScaleY;
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h));
        Left = x / dpi.DpiScaleX; Top = y / dpi.DpiScaleY;
        Activate();
    }
}
