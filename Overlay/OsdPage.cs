// Ported from Lenovo Legion Toolkit OsdSettingsWindow.xaml.cs
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileExplorer.Thermals;

namespace FileExplorer.Overlay;

/// OSD-01: Settings, Thermals, On-screen display section with a live preview beside the options.
internal static class OsdPage
{
    internal static UIElement Build(Action<string, string> saveThermals = null, HardwareReading sample = null)
    {
        var cfg = OsdSettings.Read();
        var root = new Grid { Margin = new Thickness(0, 4, 0, 8) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });

        var options = new StackPanel();
        var previewHost = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12),
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromRgb(0x11, 0x13, 0x18)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
        };
        var previewStack = new StackPanel();
        previewHost.Child = previewStack;
        Grid.SetColumn(previewHost, 2);

        void RenderPreview()
        {
            previewStack.Children.Clear();
            var c = OsdSettings.Read();
            bool panel = c.Style == "panel";
            var itemsPanel = new StackPanel { Orientation = panel ? Orientation.Vertical : Orientation.Horizontal };
            bool fahrenheit = ThermalsSettings.Read().Fahrenheit;
            var demo = sample ?? new HardwareReading(62, 28, 45, 4200, null, 1.18, 58, 66, 64, 140, 9000, 68, 12UL << 30, 32UL << 30, 1_500_000, 320_000, 0, 0, [])
            { GpuClock = 2100, GpuMemLoad = 42, RamTemp = 44, BoardTemp = 38 };
            var demoFrames = new OsdFrameSample(120, 94, 8.3);
            var normal = ParseBrush(c.NormalColor, Colors.White);
            var warn = ParseBrush(c.WarnColor, Color.FromRgb(0xF5, 0x9E, 0x0B));
            var hot = ParseBrush(c.HotColor, Color.FromRgb(0xEF, 0x44, 0x44));
            var lblBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
            byte alpha = (byte)Math.Clamp((int)Math.Round(c.Opacity * 255), 51, 255);
            previewHost.Background = new SolidColorBrush(Color.FromArgb(alpha, 17, 19, 24));
            foreach (string id in c.Items.Take(panel ? 8 : 4))
            {
                var m = OsdMetrics.ById(id);
                if (m == null) continue;
                var val = m.Format(demo, 65, demoFrames, fahrenheit);
                var lvl = m.Level?.Invoke(demo, c) ?? OsdLevel.Normal;
                var brush = lvl switch { OsdLevel.Hot => hot, OsdLevel.Warn => warn, _ => normal };
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, panel ? 0 : 10, 1) };
                sp.Children.Add(new TextBlock { Text = m.ShortLabel + " ", Foreground = lblBrush, FontSize = Math.Max(9, c.FontSize - 2) });
                sp.Children.Add(new TextBlock { Text = val, Foreground = brush, FontSize = c.FontSize, FontWeight = FontWeights.SemiBold });
                itemsPanel.Children.Add(sp);
            }
            previewStack.Children.Add(itemsPanel);
        }

        void Update(Func<OsdConfig, OsdConfig> fn)
        {
            OsdSettings.Update(fn);
            cfg = OsdSettings.Read();
            RenderPreview();
            _ = Agent.ApplyAsync();
        }

        var enable = new CheckBox { Content = "Show on-screen display", IsChecked = cfg.Enabled, Margin = new Thickness(0, 2, 0, 4) };
        enable.Click += (_, _) => Update(c => c with { Enabled = enable.IsChecked == true });
        options.Children.Add(enable);

        var locked = new CheckBox { Content = "Lock position (clicks pass through)", IsChecked = cfg.Locked, Margin = new Thickness(0, 2, 0, 4) };
        locked.Click += (_, _) => Update(c => c with { Locked = locked.IsChecked == true });
        options.Children.Add(locked);

        var gamesOnly = new CheckBox { Content = "Only while a game runs", IsChecked = cfg.OnlyInGames, Margin = new Thickness(0, 2, 0, 6) };
        gamesOnly.Click += (_, _) => Update(c => c with { OnlyInGames = gamesOnly.IsChecked == true });
        options.Children.Add(gamesOnly);

        AddChoice(options, "Layout", [("Bar", "bar"), ("Panel", "panel")], cfg.Style, v => Update(c => c with { Style = v }));
        AddChoice(options, "Text size", Enumerable.Range(10, 15).Select(n => (n + " px", n.ToString(CultureInfo.InvariantCulture))).ToArray(),
            cfg.FontSize.ToString(CultureInfo.InvariantCulture), v => Update(c => c with { FontSize = int.Parse(v, CultureInfo.InvariantCulture) }));
        AddChoice(options, "Opacity", new[] { 40, 60, 75, 85, 95, 100 }.Select(n => (n + "%", (n / 100.0).ToString("0.00", CultureInfo.InvariantCulture))).ToArray(),
            cfg.Opacity.ToString("0.00", CultureInfo.InvariantCulture), v => Update(c => c with { Opacity = double.Parse(v, CultureInfo.InvariantCulture) }));
        AddChoice(options, "Update every", new[] { 500, 1000, 2000, 3000, 5000 }.Select(ms => (ms < 1000 ? "0.5 s" : (ms / 1000) + " s", ms.ToString(CultureInfo.InvariantCulture))).ToArray(),
            cfg.RefreshMs.ToString(CultureInfo.InvariantCulture), v => Update(c => c with { RefreshMs = int.Parse(v, CultureInfo.InvariantCulture) }));

        var shortcutRow = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
        shortcutRow.Children.Add(new TextBlock { Text = "Shortcut", Width = 140, VerticalAlignment = VerticalAlignment.Center });
        var shortcutBox = new TextBox { Text = cfg.Shortcut, Width = 180, HorizontalAlignment = HorizontalAlignment.Left };
        shortcutBox.LostFocus += (_, _) => Update(c => c with { Shortcut = shortcutBox.Text.Trim() });
        shortcutRow.Children.Add(shortcutBox);
        options.Children.Add(shortcutRow);

        var itemsWrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        var available = OsdMetrics.Available(sample);
        foreach (var m in available)
        {
            var box = new CheckBox { Content = m.Name, IsChecked = cfg.Items.Contains(m.Id), Tag = m.Id, Margin = new Thickness(0, 2, 14, 2), MinWidth = 165 };
            box.Click += (_, _) =>
            {
                var chosen = itemsWrap.Children.OfType<CheckBox>().Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToArray();
                if (chosen.Length == 0) { box.IsChecked = true; return; }
                Update(c => c with { Items = chosen });
            };
            itemsWrap.Children.Add(box);
        }
        options.Children.Add(itemsWrap);

        RenderPreview();
        root.Children.Add(options);
        root.Children.Add(previewHost);
        return root;
    }

    private static void AddChoice(Panel parent, string label, (string Label, string Value)[] choices, string current, Action<string> onChange)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 4) };
        row.Children.Add(new TextBlock { Text = label, Width = 140, VerticalAlignment = VerticalAlignment.Center });
        var box = new ComboBox { Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
        int sel = 0;
        for (int i = 0; i < choices.Length; i++)
        {
            box.Items.Add(new ComboBoxItem { Content = choices[i].Label, Tag = choices[i].Value });
            if (choices[i].Value.Equals(current, StringComparison.OrdinalIgnoreCase)) sel = i;
        }
        box.SelectedIndex = sel;
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is ComboBoxItem { Tag: string v }) onChange(v);
        };
        row.Children.Add(box);
        parent.Children.Add(row);
    }

    private static SolidColorBrush ParseBrush(string hex, Color fallback)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch { return new SolidColorBrush(fallback); }
    }
}
