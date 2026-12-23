// Ported from Lenovo Legion Toolkit OsdSettingsWindow.xaml.cs
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileExplorer.Thermals;

namespace FileExplorer.Overlay;

/// OSD-01: Settings, Thermals, On-screen display section: the switch, and while it is on a live preview with the options under it.
/// Uses the same row layout as SettingsThermals.cs; loads available sensors asynchronously off the UI thread.
internal sealed class OsdPage
{
    private readonly StackPanel options = new();
    private readonly Border previewHost = new()
    {
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(12),
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(0, 4, 0, 6),
        Background = new SolidColorBrush(Color.FromRgb(0x11, 0x13, 0x18)),
        BorderThickness = new Thickness(1),
        BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
    };
    private readonly StackPanel previewStack = new();
    private readonly StackPanel itemsPanel = new() { Margin = new Thickness(0, 4, 0, 4) };
    private readonly ComboBox addCombo = new() { Width = 180, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Grid addRow = new() { Margin = new Thickness(0, 2, 0, 6) };
    private readonly TextBlock shortcutNote = new() { FontSize = 11, Margin = new Thickness(0, 0, 0, 4), Visibility = Visibility.Collapsed };
    private HardwareSnapshot snapshot;
    private OsdConfig cfg = OsdSettings.Read();

    internal static UIElement Build(HardwareSnapshot initialSnapshot = null) => new OsdPage { snapshot = initialSnapshot }.Create();

    private StackPanel Create()
    {
        // The switch alone while it is off, as the page's other parts; everything else follows it.
        var root = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
        var enable = new CheckBox { Content = "Show on-screen display", IsChecked = cfg.Enabled, Margin = new Thickness(0, 3, 0, 3) };
        options.Visibility = cfg.Enabled ? Visibility.Visible : Visibility.Collapsed;
        enable.Click += (_, _) =>
        {
            Update(c => c with { Enabled = enable.IsChecked == true }, applyAgent: true);
            options.Visibility = cfg.Enabled ? Visibility.Visible : Visibility.Collapsed;
        };
        previewHost.Child = previewStack;
        shortcutNote.SetResourceReference(TextBlock.ForegroundProperty, "TransferWarn");
        addCombo.SetResourceReference(FrameworkElement.StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(addCombo, "Value to add");

        options.Children.Add(previewHost);
        AddChoices();
        AddShortcut();
        AddColoursAndLimits();
        AddItems();
        RebuildItems();
        RenderPreview();

        // Load real sensor availability off the window's thread when no snapshot was supplied.
        if (snapshot == null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    var snap = await HardwareClient.SnapshotAsync(cts.Token).ConfigureAwait(false);
                    if (snap is { Stale: false })
                        _ = root.Dispatcher.BeginInvoke(() => { snapshot = snap; RebuildItems(); RenderPreview(); });
                }
                catch { }
            });
        }

        root.Children.Add(enable);
        root.Children.Add(options);
        return root;
    }

    private void AddChoices()
    {
        // Switches
        var locked = new CheckBox { Content = "Lock position (clicks pass through)", IsChecked = cfg.Locked, Margin = new Thickness(0, 3, 0, 3) };
        locked.Click += (_, _) => Update(c => c with { Locked = locked.IsChecked == true });
        options.Children.Add(locked);

        var gamesOnly = new CheckBox { Content = "Only while a game runs", IsChecked = cfg.OnlyInGames, Margin = new Thickness(0, 3, 0, 6) };
        gamesOnly.Click += (_, _) => Update(c => c with { OnlyInGames = gamesOnly.IsChecked == true });
        options.Children.Add(gamesOnly);

        // Choices using SettingsThermals row grid layout (label left, 160 px control right)
        ChoiceRow(options, "Layout", [("Bar", "bar"), ("Panel", "panel")], cfg.Style, v => Update(c => c with { Style = v }));
        ChoiceRow(options, "Text size", Enumerable.Range(10, 15).Select(n => (n + " px", n.ToString(CultureInfo.InvariantCulture))).ToArray(),
            cfg.FontSize.ToString(CultureInfo.InvariantCulture), v => Update(c => c with { FontSize = int.Parse(v, CultureInfo.InvariantCulture) }));
        ChoiceRow(options, "Opacity", new[] { 40, 60, 75, 85, 95, 100 }.Select(n => (n + "%", (n / 100.0).ToString("0.00", CultureInfo.InvariantCulture))).ToArray(),
            cfg.Opacity.ToString("0.00", CultureInfo.InvariantCulture), v => Update(c => c with { Opacity = double.Parse(v, CultureInfo.InvariantCulture) }));
        ChoiceRow(options, "Update every", new[] { 500, 1000, 2000, 3000, 5000 }.Select(ms => (ms < 1000 ? "0.5 s" : (ms / 1000) + " s", ms.ToString(CultureInfo.InvariantCulture))).ToArray(),
            cfg.RefreshMs.ToString(CultureInfo.InvariantCulture), v => Update(c => c with { RefreshMs = int.Parse(v, CultureInfo.InvariantCulture) }));
    }

    private void AddShortcut()
    {
        // Shortcut capture row (SettingsThermals.ThermalsShortcut pattern)
        var shortcutRow = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        shortcutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        shortcutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        shortcutRow.Children.Add(new TextBlock { Text = "Show or hide shortcut", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var shortcutBox = new TextBox
        {
            Text = cfg.Shortcut,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "Press the shortcut: Ctrl, Alt or Win with a key. Backspace clears it.",
        };
        shortcutBox.Styled();
        AutomationProperties.SetName(shortcutBox, "Show or hide shortcut");
        shortcutBox.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab) { e.Handled = false; return; }
            string text = key == Key.Back ? ""
                : CoolerHotkeys.Format(Keyboard.Modifiers.HasFlag(ModifierKeys.Control),
                    Keyboard.Modifiers.HasFlag(ModifierKeys.Alt), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift),
                    Keyboard.Modifiers.HasFlag(ModifierKeys.Windows), (System.Windows.Forms.Keys)KeyInterop.VirtualKeyFromKey(key));
            if (text == null || text == shortcutBox.Text) return;
            bool free = text.Length == 0 || OsdHost.ShortcutFree(text);
            shortcutNote.Text = free ? "" : $"{text} is already in use; pick another shortcut.";
            shortcutNote.Visibility = free ? Visibility.Collapsed : Visibility.Visible;
            if (!free) return;
            shortcutBox.Text = text;
            Update(c => c with { Shortcut = text });
        };
        Grid.SetColumn(shortcutBox, 1);
        shortcutRow.Children.Add(shortcutBox);
        options.Children.Add(shortcutRow);
        options.Children.Add(shortcutNote);
    }

    private void AddColoursAndLimits()
    {
        // Colours (ColourPickerDialog) and warm/hot limits
        ColourRow(options, "Normal colour", () => OsdSettings.Read().NormalColor, hex => Update(c => c with { NormalColor = hex }));
        ColourRow(options, "Warm colour", () => OsdSettings.Read().WarnColor, hex => Update(c => c with { WarnColor = hex }));
        ColourRow(options, "Hot colour", () => OsdSettings.Read().HotColor, hex => Update(c => c with { HotColor = hex }));

        var temps = Enumerable.Range(40, 71).Select(n => (n + " °C", n.ToString(CultureInfo.InvariantCulture))).ToArray();
        ChoiceRow(options, "CPU warm from", temps, cfg.CpuWarn.ToString(CultureInfo.InvariantCulture), v => Update(c => c with { CpuWarn = int.Parse(v, CultureInfo.InvariantCulture) }));
        ChoiceRow(options, "CPU hot from", temps, cfg.CpuHot.ToString(CultureInfo.InvariantCulture), v => Update(c => c with { CpuHot = int.Parse(v, CultureInfo.InvariantCulture) }));
        ChoiceRow(options, "GPU warm from", temps, cfg.GpuWarn.ToString(CultureInfo.InvariantCulture), v => Update(c => c with { GpuWarn = int.Parse(v, CultureInfo.InvariantCulture) }));
        ChoiceRow(options, "GPU hot from", temps, cfg.GpuHot.ToString(CultureInfo.InvariantCulture), v => Update(c => c with { GpuHot = int.Parse(v, CultureInfo.InvariantCulture) }));
    }

    private void AddItems()
    {
        // Ordered values list + Add row
        options.Children.Add(new TextBlock { Text = "Values and order", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 4) });
        options.Children.Add(itemsPanel);

        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        addRow.Children.Add(addCombo);
        var addBtn = new Button { Content = "Add", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0) };
        addBtn.SetResourceReference(FrameworkElement.StyleProperty, "Ghost");
        addBtn.Click += (_, _) =>
        {
            if (addCombo.SelectedItem is not ComboBoxItem { Tag: string id }) return;
            var list = OsdSettings.Read().Items.ToList();
            if (!list.Contains(id)) list.Add(id);
            Update(c => c with { Items = list.ToArray() });
            RebuildItems();
        };
        Grid.SetColumn(addBtn, 1);
        addRow.Children.Add(addBtn);
        options.Children.Add(addRow);
    }

    private string ActiveGpuTooltip()
    {
        var r = snapshot?.Reading;
        if (r == null || r.Gpus.Length <= 1 || string.IsNullOrWhiteSpace(r.Gpu)) return null;
        var card = r.Gpus.FirstOrDefault(g => g.Key.Equals(r.Gpu, StringComparison.OrdinalIgnoreCase));
        return card != null && !string.IsNullOrWhiteSpace(card.Name) ? "Card: " + card.Name : null;
    }

    private void RenderPreview()
    {
        previewStack.Children.Clear();
        var c = OsdSettings.Read();
        bool panel = c.Style == "panel";
        Panel stack = panel ? new StackPanel() : new WrapPanel();
        bool fahrenheit = ThermalsSettings.Read().Fahrenheit;
        var demo = snapshot?.Reading is { } real && !ReferenceEquals(real, HardwareReading.Empty)
            ? real
            : new HardwareReading(62, 28, 45, 4200, null, 1.18, 58, 66, 64, 140, 9000, 68, 12UL << 30, 32UL << 30, 1_500_000, 320_000, 0, 0, [])
            { GpuClock = 2100, GpuMemLoad = 42, RamTemp = 44, BoardTemp = 38 };
        var demoFrames = new OsdFrameSample(120, 94, 8.3);
        var normal = ParseBrush(c.NormalColor, Colors.White);
        var warn = ParseBrush(c.WarnColor, Color.FromRgb(0xF5, 0x9E, 0x0B));
        var hot = ParseBrush(c.HotColor, Color.FromRgb(0xEF, 0x44, 0x44));
        var lblBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
        byte alpha = (byte)Math.Clamp((int)Math.Round(c.Opacity * 255), 51, 255);
        previewHost.Background = new SolidColorBrush(Color.FromArgb(alpha, 17, 19, 24));
        foreach (string id in c.Items)
        {
            var m = OsdMetrics.ById(id);
            if (m == null) continue;
            string val = m.Format(demo, snapshot?.Cooler?.Percent ?? 65, demoFrames, fahrenheit);
            var lvl = m.Level?.Invoke(demo, c) ?? OsdLevel.Normal;
            var brush = lvl switch { OsdLevel.Hot => hot, OsdLevel.Warn => warn, _ => normal };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, panel ? 0 : 10, 1) };
            sp.Children.Add(new TextBlock { Text = m.ShortLabel + " ", Foreground = lblBrush, FontSize = Math.Max(9, c.FontSize - 2) });
            sp.Children.Add(new TextBlock { Text = val, Foreground = brush, FontSize = c.FontSize, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(sp);
        }
        previewStack.Children.Add(stack);
    }

    private void Update(Func<OsdConfig, OsdConfig> fn, bool applyAgent = false)
    {
        OsdSettings.Update(fn);
        cfg = OsdSettings.Read();
        RenderPreview();
        if (applyAgent) _ = Agent.ApplyAsync(Environment.ProcessPath);
    }

    private void RebuildItems()
    {
        itemsPanel.Children.Clear();
        var c = OsdSettings.Read();
        bool hasCooler = snapshot?.Cooler is { State: CoolerState.Connected };
        var available = snapshot != null
            ? OsdMetrics.Available(snapshot.Reading, hasCooler, includeAllWhenUnknown: false)
            : OsdMetrics.All;
        string gpuTip = ActiveGpuTooltip();

        for (int i = 0; i < c.Items.Length; i++)
        {
            int at = i;
            string id = c.Items[i];
            var m = OsdMetrics.ById(id);
            if (m == null) continue;
            itemsPanel.Children.Add(ItemRow(c, at, m, gpuTip));
        }

        addCombo.Items.Clear();
        foreach (var m in available)
        {
            if (c.Items.Contains(m.Id)) continue;
            var item = new ComboBoxItem { Content = m.Name, Tag = m.Id };
            if (m.Group == "Graphics" && gpuTip != null) item.ToolTip = gpuTip;
            addCombo.Items.Add(item);
        }
        addCombo.SelectedIndex = addCombo.Items.Count > 0 ? 0 : -1;
        addRow.Visibility = addCombo.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Grid ItemRow(OsdConfig c, int at, OsdMetric m, string gpuTip)
    {
        var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBlock { Text = m.Name, VerticalAlignment = VerticalAlignment.Center };
        if (m.Group == "Graphics" && gpuTip != null) name.ToolTip = gpuTip;
        row.Children.Add(name);

        Button IconBtn(int col, string glyph, string tip, bool enabled, Action click)
        {
            var b = new Button
            {
                Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11 },
                ToolTip = tip,
                IsEnabled = enabled,
                Padding = new Thickness(6, 3, 6, 3),
                Margin = new Thickness(2, 0, 0, 0),
            };
            b.SetResourceReference(FrameworkElement.StyleProperty, "Ghost");
            AutomationProperties.SetName(b, tip + " " + m.Name);
            b.Click += (_, _) => click();
            Grid.SetColumn(b, col);
            return b;
        }

        row.Children.Add(IconBtn(1, "\uE74A", "Move up", at > 0, () =>
        {
            var list = c.Items.ToList();
            (list[at - 1], list[at]) = (list[at], list[at - 1]);
            Update(x => x with { Items = list.ToArray() });
            RebuildItems();
        }));
        row.Children.Add(IconBtn(2, "\uE74B", "Move down", at < c.Items.Length - 1, () =>
        {
            var list = c.Items.ToList();
            (list[at + 1], list[at]) = (list[at], list[at + 1]);
            Update(x => x with { Items = list.ToArray() });
            RebuildItems();
        }));
        row.Children.Add(IconBtn(3, "\uE711", "Remove", c.Items.Length > 1, () =>
        {
            var list = c.Items.ToList();
            list.RemoveAt(at);
            Update(x => x with { Items = list.ToArray() });
            RebuildItems();
        }));
        return row;
    }

    private static void ChoiceRow(Panel parent, string label, (string Label, string Value)[] choices, string current, Action<string> onChange)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var box = new ComboBox();
        box.SetResourceReference(FrameworkElement.StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(box, label);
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
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        parent.Children.Add(row);
    }

    private static void ColourRow(Panel parent, string label, Func<string> getHex, Action<string> onChange)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });

        var swatch = new Border
        {
            Width = 22,
            Height = 16,
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(0, 0, 8, 0),
            Background = ParseBrush(getHex(), Colors.White),
        };
        var hexLabel = new TextBlock { Text = getHex(), VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(swatch);
        content.Children.Add(hexLabel);

        var btn = new Button { Content = content, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 4, 8, 4) };
        btn.SetResourceReference(FrameworkElement.StyleProperty, "Ghost");
        AutomationProperties.SetName(btn, label);
        btn.Click += (_, _) =>
        {
            var initial = ParseBrush(getHex(), Colors.White).Color;
            string picked = ColourPickerDialog.Choose(Window.GetWindow(btn), initial);
            if (string.IsNullOrEmpty(picked)) return;
            string hex = picked == "accent" ? AccentHex() : (picked.StartsWith('#') ? picked : "#" + picked);
            swatch.Background = ParseBrush(hex, Colors.White);
            hexLabel.Text = hex;
            onChange(hex);
        };
        Grid.SetColumn(btn, 1);
        row.Children.Add(btn);
        parent.Children.Add(row);
    }

    private static string AccentHex() =>
        Application.Current?.TryFindResource("Accent") is SolidColorBrush { Color: var c } ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : "#3B82F6";

    private static SolidColorBrush ParseBrush(string hex, Color fallback)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch { return new SolidColorBrush(fallback); }
    }
}
