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
    internal FlyoutChrome Chrome { get; }

    internal ThermalsFlyout(ThermalsHost host)
    {
        Chrome = new FlyoutChrome(this);
        Width = 560; Height = 450;
        Title = "Pathweft thermals";
        View = new ThermalsView(false, host.Stability, () => host.Cooler) { Margin = new Thickness(12, 10, 12, 10) };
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
        var inset = new Border { Child = View, CornerRadius = new CornerRadius(8), Margin = new Thickness(12, 10, 12, 12) };
        inset.SetResourceReference(Border.BackgroundProperty, "Flyout.Inset");
        root.Children.Add(inset);
        Content = root;
        Deactivated += (_, _) => { if (IsVisible) Hide(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) HiddenAt = Environment.TickCount64; };
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Hide(); };
    }
}
