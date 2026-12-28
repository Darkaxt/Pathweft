// LN-12, LN-14, LN-16 (docs/LENOVO.md), after Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// LenovoLegionToolkit.WPF/Windows/KeyboardBacklight/Spectrum/SpectrumKeyboardBacklightEditEffectWindow.xaml.cs.
// AMB-45 (docs/AMBILIGHT-PARITY.md): as many speeds and colours as a light has, and a colour for each LED.
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer.Thermals;

/// Shared dialog for adding or editing a light effect on a per-key keyboard or Dynamic Lighting device.
internal sealed class LightEffectDialog : Window
{
    readonly LightEffectPart[] parts;
    LightEffectKind[] kinds = [];
    int part;
    readonly ComboBox partCombo = new() { Width = 180 };
    readonly TextBox countText = new TextBox { Width = 46, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }.Styled(true);
    readonly ContentControl ledsHost = new() { Focusable = false };
    readonly ComboBox typeCombo = new() { DisplayMemberPath = "Name", Width = 180 };
    readonly ComboBox speedCombo = new() { DisplayMemberPath = "Name", Width = 180 };
    readonly ComboBox dirCombo = new() { DisplayMemberPath = "Name", Width = 180 };
    readonly CheckBox randomBox = new() { Content = "Random colours", Margin = new(0, 4, 0, 4) };
    readonly CheckBox boostBox = new() { Content = "Stronger colours", Margin = new(0, 4, 0, 4) };
    readonly Grid speedRow, dirRow, coloursRow, countRow, levelRow;
    readonly Slider levelSlider = new() { Minimum = 1, Width = 140, SmallChange = 1, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
    readonly Slider speedSlider = new() { Minimum = 1, Width = 110, SmallChange = 1, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox speedText = new TextBox { Width = 54, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }.Styled(true);
    readonly TextBlock speedMost = new() { MinWidth = 40, Margin = new(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox levelText = new TextBox { Width = 54, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }.Styled(true);
    readonly StackPanel speedPanel;
    LightLedColours leds;
    readonly WrapPanel swatchesPanel = new() { MaxWidth = 292 };
    readonly StackPanel pages = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 6, 0, 0) };
    readonly TextBlock pageText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 8, 0) };
    readonly Button earlier = new() { Content = "\u2039", Width = 24, Height = 24, Padding = new(0) }, later = new() { Content = "\u203A", Width = 24, Height = 24, Padding = new(0) };
    int page;
    readonly StackPanel boostPanel = new() { Margin = new(0, 4, 0, 6) };
    readonly Slider floorSlider, targetSlider, whiteSlider, brightSlider;
    readonly TextBlock floorText = new(), targetText = new(), whiteText = new(), brightText = new();
    readonly List<string> colours = [];
    bool filling, scaling, levelSet;
    double pace = 0.5; // how fast, 0 to 1: kept from one effect to the next, whatever number of speeds each has
    LightEffectChoice result;

    sealed record Item(string Id, string Name);
    static readonly Item[] Speeds = [new("1", "Slow"), new("2", "Medium"), new("3", "Fast")];

    /// lights: the LEDs, for the kinds that give each its own colour.
    internal LightEffectDialog(Window owner, string title, LightEffectKind[] kinds, LightEffectChoice now, LightLeds lights = null) : this(owner, title, [new("", kinds, now, lights)]) { }

    /// said: why the last choice was refused.
    internal LightEffectDialog(Window owner, string title, LightEffectPart[] parts, int first = 0, string said = null)
    {
        this.parts = parts;
        Owner = owner; Title = title; Width = parts.Any(p => p.Kinds.Any(k => k.Leds > 0)) ? 460 : 400; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false; Background = Brushes.Transparent;
        SetResourceReference(ForegroundProperty, "Palette.E8EEF6");
        FontFamily = new("Segoe UI Variable Text, Segoe UI"); FontSize = 12;
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);

        var root = new Grid { Background = MainWindow.Tint() };
        var panel = new StackPanel { Margin = (Thickness)Application.Current.FindResource("AuxiliaryMargin") };
        root.Children.Add(panel); Content = root;
        AuxiliaryWindows.Prepare(this, root);

        typeCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        speedCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        dirCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(typeCombo, "Effect type");
        AutomationProperties.SetName(speedCombo, "Effect speed");
        AutomationProperties.SetName(dirCombo, "Effect direction");
        AutomationProperties.SetName(randomBox, "Random colours");
        AutomationProperties.SetName(boostBox, "Stronger colours");

        foreach (var s in Speeds) speedCombo.Items.Add(s);

        if (said != null) panel.Children.Add(new TextBlock { Text = said, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) });
        partCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(partCombo, "Part of the light");
        partCombo.ItemsSource = parts.Select(p => p.Name).ToArray();
        if (parts.Length > 1) panel.Children.Add(Row("For", partCombo));
        panel.Children.Add(Row("Effect", typeCombo));
        speedMost.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        speedPanel = new() { Orientation = Orientation.Horizontal, Children = { speedSlider, Typed(speedText, "Effect speed", speedSlider), speedMost } };
        AutomationProperties.SetName(speedSlider, "Effect speed");
        speedRow = Row("Speed", new StackPanel { Children = { speedCombo, speedPanel } }); panel.Children.Add(speedRow);
        dirRow = Row("Direction", dirCombo); panel.Children.Add(dirRow);
        panel.Children.Add(randomBox);
        foreach (var (turn, name, by) in new[] { (earlier, "Colours before these", -1), (later, "Colours after these", 1) })
        {
            turn.SetResourceReference(StyleProperty, "AuxiliaryAction");
            AutomationProperties.SetName(turn, name);
            turn.Click += (_, _) => { page += by; RebuildSwatches(CurrentKind()); };
        }
        foreach (UIElement one in new UIElement[] { earlier, pageText, later }) pages.Children.Add(one);
        var swatches = new ScrollViewer { Content = swatchesPanel, MaxHeight = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        coloursRow = Row("Colours", new StackPanel { Children = { swatches, pages } }); panel.Children.Add(coloursRow);
        AutomationProperties.SetName(countText, "Number of colours");
        countText.LostKeyboardFocus += (_, _) => TakeCount();
        countText.KeyDown += (_, e) => { if (e.Key == Key.Enter) { TakeCount(); e.Handled = true; } };
        countRow = Row("Number of colours", Ambient.AmbientSteps.Beside(countText, "Number of colours", by => Count(Shown() + by))); panel.Children.Add(countRow);
        panel.Children.Add(ledsHost);
        levelRow = Row("Brightness", new StackPanel { Orientation = Orientation.Horizontal, Children = { levelSlider, Typed(levelText, "Effect brightness", levelSlider) } }); panel.Children.Add(levelRow);
        AutomationProperties.SetName(levelSlider, "Effect brightness");
        panel.Children.Add(boostBox);

        var set = ThermalsSettings.Read();
        floorSlider = BoostSlider("Floor", 0, 255, set.BoostFloor, floorText);
        targetSlider = BoostSlider("Target", 0, 255, set.BoostTarget, targetText);
        whiteSlider = BoostSlider("White threshold", 0, 255, set.BoostWhite, whiteText);
        brightSlider = BoostSlider("Brightness", 0, 100, set.BoostBright, brightText);
        var restore = new Button { Content = "Restore defaults", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 6, 0, 0) };
        restore.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(restore, "Restore defaults");
        restore.Click += (_, _) => { floorSlider.Value = 20; targetSlider.Value = 80; whiteSlider.Value = 224; brightSlider.Value = 50; };
        boostPanel.Children.Add(restore);
        panel.Children.Add(boostPanel);

        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var ok = new Button { Content = "Apply", IsDefault = true, Tag = "on", Margin = new(8, 0, 0, 0) };
        foreach (var b in new[] { cancel, ok }) b.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(cancel, "Cancel");
        AutomationProperties.SetName(ok, "Apply");
        ok.Click += (_, _) => { BuildResult(); DialogResult = true; }; // what was typed and not entered counts too
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0), Children = { cancel, ok } });

        typeCombo.SelectionChanged += (_, _) => { if (!filling) RefreshVisibility(); };
        speedCombo.SelectionChanged += (_, _) => { if (!scaling && speedCombo.SelectedIndex >= 0) pace = speedCombo.SelectedIndex / 2.0; };
        speedSlider.ValueChanged += (_, _) => { if (!scaling) pace = Share(speedSlider); ShowNumbers(); };
        levelSlider.ValueChanged += (_, _) => ShowNumbers();
        randomBox.Click += (_, _) => RefreshVisibility();
        boostBox.Click += (_, _) => RefreshVisibility();

        partCombo.SelectedIndex = part = Math.Clamp(first, 0, parts.Length - 1);
        partCombo.SelectionChanged += (_, _) => { if (partCombo.SelectedIndex >= 0) { part = partCombo.SelectedIndex; Fill(); } };
        Fill();
    }

    /// The effects of the part that is chosen.
    void Fill()
    {
        var of = parts[part];
        kinds = of.Kinds;
        filling = true;
        try { typeCombo.Items.Clear(); foreach (var k in kinds) typeCombo.Items.Add(new Item(k.Id, k.Name)); }
        finally { filling = false; }
        ledsHost.Content = leds = kinds.Any(k => k.Leds > 0) ? new(of.Leds, kinds.Max(k => k.Leds), of.Now?.Leds ?? of.Leds?.Now, PickColour) : null;
        levelSet = false;
        Load(of.Now);
    }

    /// A slider's number, to be typed too.
    static StackPanel Typed(TextBox field, string name, Slider slider)
    {
        void Take()
        {
            if (int.TryParse(field.Text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.CurrentCulture, out int typed)) slider.Value = Math.Clamp(typed, slider.Minimum, slider.Maximum);
            field.Text = slider.Value.ToString("0", CultureInfo.CurrentCulture);
        }
        AutomationProperties.SetName(field, name + ": value");
        field.LostKeyboardFocus += (_, _) => Take();
        field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Take(); e.Handled = true; } };
        field.Tag = (Action)Take;
        var beside = Ambient.AmbientSteps.Beside(field, name, slider, Take);
        beside.Margin = new(8, 0, 0, 0);
        return beside;
    }

    int Shown() => Math.Min(colours.Count, CurrentKind().MostColours);

    void TakeCount()
    {
        if (int.TryParse(countText.Text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.CurrentCulture, out int typed)) Count(typed);
        else countText.Text = Shown().ToString(CultureInfo.CurrentCulture);
    }

    void Count(int wanted)
    {
        var k = CurrentKind();
        wanted = Math.Clamp(wanted, k.LeastColours, k.MostColours);
        if (wanted < colours.Count) colours.RemoveRange(wanted, colours.Count - wanted);
        while (colours.Count < wanted) colours.Add("FFFFFF");
        RebuildSwatches(k);
    }

    Slider BoostSlider(string label, int min, int max, int value, TextBlock valueText)
    {
        var head = new Grid { Margin = new(0, 4, 0, 2) };
        head.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = label });
        valueText.Text = value.ToString(CultureInfo.InvariantCulture);
        Grid.SetColumn(valueText, 1); head.Children.Add(valueText);
        var s = new Slider { Minimum = min, Maximum = max, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true };
        AutomationProperties.SetName(s, label);
        s.ValueChanged += (_, _) => valueText.Text = ((int)s.Value).ToString(CultureInfo.InvariantCulture);
        boostPanel.Children.Add(head);
        boostPanel.Children.Add(s);
        return s;
    }

    static Grid Row(string label, FrameworkElement control)
    {
        var g = new Grid { Margin = new(0, 3, 0, 5) };
        g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
        Grid.SetColumn(control, 1); g.Children.Add(control);
        return g;
    }

    LightEffectKind CurrentKind() =>
        typeCombo.SelectedItem is Item it ? kinds.FirstOrDefault(k => k.Id == it.Id) ?? kinds[0] : kinds[0];

    void Load(LightEffectChoice now)
    {
        filling = true;
        try
        {
            var kind = now != null ? kinds.FirstOrDefault(k => k.Id == now.Type) ?? kinds[0] : kinds[0];
            typeCombo.SelectedItem = typeCombo.Items.Cast<Item>().FirstOrDefault(i => i.Id == kind.Id) ?? typeCombo.Items[0];
            int steps = kind.Steps > 0 ? kind.Steps : 3;
            pace = now == null || steps == 1 ? 0.5 : Math.Clamp((now.Speed - 1.0) / (steps - 1), 0, 1);
            randomBox.IsChecked = now?.Random == true;
            boostBox.IsChecked = now?.Boost == true;
            colours.Clear();
            if (now?.Colours is { Length: > 0 }) colours.AddRange(now.Colours.Take(Math.Max(8, kinds.Max(k => k.MostColours))));
            else if (now is not { Random: false } || now.Type != kind.Id || kind is not { MostColours: > 0, LeastColours: 0 }) colours.Add("FFFFFF"); // none was chosen there
            RefreshVisibility(now?.Direction);
            // 0 is a level only where the kind begins there; elsewhere it says that none was chosen
            if (now != null && (now.Brightness > 0 || kind is { Brightness: > 0, Dimmest: <= 0 } && kind.Id == now.Type)) levelSlider.Value = Math.Clamp(now.Brightness, levelSlider.Minimum, levelSlider.Maximum);
        }
        finally { filling = false; }
    }

    void RefreshVisibility(string selectDir = null)
    {
        var k = CurrentKind();
        speedRow.Visibility = k.Steps > 1 ? Visibility.Visible : Visibility.Collapsed;
        speedCombo.Visibility = k.Steps == 3 ? Visibility.Visible : Visibility.Collapsed;
        speedPanel.Visibility = k.Steps == 3 ? Visibility.Collapsed : Visibility.Visible;
        scaling = true;
        try
        {
            speedCombo.SelectedIndex = (int)Math.Round(pace * 2);
            if (k.Steps > 1) Scale(speedSlider, 1, k.Steps, pace);
        }
        finally { scaling = false; }
        bool hasDir = k.Directions is { Length: > 0 };
        dirRow.Visibility = hasDir ? Visibility.Visible : Visibility.Collapsed;
        if (hasDir)
        {
            string prev = selectDir ?? (dirCombo.SelectedItem as Item)?.Id;
            dirCombo.Items.Clear();
            foreach (var (id, name) in k.Directions) dirCombo.Items.Add(new Item(id, name));
            dirCombo.SelectedItem = dirCombo.Items.Cast<Item>().FirstOrDefault(i => i.Id == prev) ?? dirCombo.Items.Cast<Item>().FirstOrDefault(i => i.Id == "right") ?? dirCombo.Items[0];
        }
        randomBox.Visibility = k.Random ? Visibility.Visible : Visibility.Collapsed;
        bool showColours = k.Colours != LightColours.None && !(k.Random && randomBox.IsChecked == true);
        coloursRow.Visibility = showColours ? Visibility.Visible : Visibility.Collapsed;
        countRow.Visibility = showColours && k is { Colours: LightColours.Several, Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (showColours) RebuildSwatches(k);
        if (leds != null) leds.Visibility = k.Leds > 0 ? Visibility.Visible : Visibility.Collapsed;
        levelRow.Visibility = k.Brightness > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (k.Brightness > 0 && (!levelSet || levelSlider.Maximum != k.Brightness || levelSlider.Minimum != k.Dimmest))
        {
            // another scale: the same share of it, the full level at first
            Scale(levelSlider, k.Dimmest, k.Brightness, levelSet && levelSlider.IsLoaded ? Share(levelSlider) : 1);
            levelSet = true;
        }
        ShowNumbers();
        boostBox.Visibility = k.Boost ? Visibility.Visible : Visibility.Collapsed;
        boostPanel.Visibility = k.Boost && boostBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    static double Share(Slider of) => of.Maximum > of.Minimum ? (of.Value - of.Minimum) / (of.Maximum - of.Minimum) : 1;

    static void Scale(Slider of, int least, int most, double share)
    {
        (of.Minimum, of.Maximum, of.LargeChange) = (least, most, Math.Max(1, (most - least) / 10));
        of.Value = least + Math.Round(share * (most - least));
    }

    void ShowNumbers()
    {
        speedText.Text = speedSlider.Value.ToString("0", CultureInfo.CurrentCulture);
        speedMost.Text = $"of {speedSlider.Maximum:0}";
        levelText.Text = levelSlider.Value.ToString("0", CultureInfo.CurrentCulture);
    }

    /// RRGGBB, or null when it was cancelled.
    string PickColour(string now)
    {
#if DEBUG
        if (ColourForVerification != null) return ColourForVerification(now);
#endif
        string picked = ColourPickerDialog.Choose(this, LightStripPreview.Hex(now));
        return picked == "accent" && TryFindResource("Accent") is SolidColorBrush a ? $"{a.Color.R:X2}{a.Color.G:X2}{a.Color.B:X2}" : picked;
    }

    const int MostDrawn = 200; // at a time

    void RebuildSwatches(LightEffectKind takes)
    {
        bool multi = takes.Colours == LightColours.Several;
        swatchesPanel.Children.Clear();
        while (colours.Count < takes.LeastColours) colours.Add("FFFFFF");
        int count = Math.Min(colours.Count, takes.MostColours);
        countText.Text = count.ToString(CultureInfo.CurrentCulture);
        page = Math.Clamp(page, 0, Math.Max(0, count - 1) / MostDrawn);
        int first = page * MostDrawn, end = Math.Min(count, first + MostDrawn);
        pages.Visibility = count > MostDrawn ? Visibility.Visible : Visibility.Collapsed;
        pageText.Text = $"{first + 1} to {end} of {count}";
        (earlier.IsEnabled, later.IsEnabled) = (first > 0, end < count);
        for (int i = first; i < end; i++)
        {
            int idx = i;
            var b = new Button { Width = 26, Height = 24, Margin = new(0, 0, 4, 2), Background = new SolidColorBrush(LightStripPreview.Hex(colours[idx])) };
            AutomationProperties.SetName(b, $"Colour {idx + 1}");
            b.Click += (_, _) =>
            {
                if (PickColour(colours[idx]) is not { } picked) return;
                colours[idx] = picked;
                b.Background = new SolidColorBrush(LightStripPreview.Hex(picked));
            };
            swatchesPanel.Children.Add(b);
        }
        if (multi && count < takes.MostColours)
        {
            var add = new Button { Content = "+", Width = 24, Height = 24, Margin = new(2, 0, 0, 0), Padding = new(0) };
            add.SetResourceReference(StyleProperty, "AuxiliaryAction");
            AutomationProperties.SetName(add, "Add colour");
            add.Click += (_, _) => { colours.Add("FFFFFF"); page = int.MaxValue; RebuildSwatches(takes); }; // where the new one is
            swatchesPanel.Children.Add(add);
        }
        if (multi && count > takes.LeastColours)
        {
            var rem = new Button { Content = "-", Width = 24, Height = 24, Margin = new(4, 0, 0, 0), Padding = new(0) };
            rem.SetResourceReference(StyleProperty, "AuxiliaryAction");
            AutomationProperties.SetName(rem, "Remove colour");
            rem.Click += (_, _) => { colours.RemoveRange(count - 1, colours.Count - count + 1); page = int.MaxValue; RebuildSwatches(takes); };
            swatchesPanel.Children.Add(rem);
        }
    }

    void BuildResult()
    {
        foreach (var field in new[] { speedText, levelText }) if (field.IsVisible) ((Action)field.Tag)();
        if (countText.IsVisible) TakeCount();
        var k = CurrentKind();
        int speed = k.Steps switch { 0 => 0, 1 => 1, 3 => speedCombo.SelectedIndex + 1, _ => (int)speedSlider.Value };
        string dir = k.Directions is { Length: > 0 } && dirCombo.SelectedItem is Item d ? d.Id : null;
        bool rand = k.Random && randomBox.IsChecked == true;
        string[] cols = rand ? [] : [.. colours.Take(k.MostColours)];
        bool boost = k.Boost && boostBox.IsChecked == true;
        if (boost)
        {
            string Of(Slider s) => ((int)s.Value).ToString(CultureInfo.InvariantCulture);
            ThermalsSettings.Set((ThermalsSettings.BoostFloorKey, Of(floorSlider)), (ThermalsSettings.BoostTargetKey, Of(targetSlider)), (ThermalsSettings.BoostWhiteKey, Of(whiteSlider)), (ThermalsSettings.BoostBrightKey, Of(brightSlider)));
        }
        result = new(k.Id, speed, dir, cols, rand, boost, k.Brightness > 0 ? (int)levelSlider.Value : 0, k.Leds > 0 ? [.. leds.Colours.Take(k.Leds)] : null);
    }

    internal static LightEffectChoice Choose(Window owner, string title, LightEffectKind[] kinds, LightEffectChoice now, LightLeds lights = null)
    {
        var d = new LightEffectDialog(owner, title, kinds, now, lights);
        return d.ShowDialog() == true ? d.result : null;
    }

    /// Which part it was chosen for, and what.
    internal static (int Part, LightEffectChoice Choice)? Choose(Window owner, string title, LightEffectPart[] parts, int first, string said)
    {
        var d = new LightEffectDialog(owner, title, parts, first, said);
        return d.ShowDialog() == true ? (d.part, d.result) : null;
    }

#if DEBUG
    internal void SelectTypeForVerification(string id)
    {
        typeCombo.SelectedItem = typeCombo.Items.Cast<Item>().FirstOrDefault(i => i.Id == id);
    }
    internal Func<string, string> ColourForVerification;
    internal ComboBox PartsForVerification => partCombo;
    internal TextBox CountForVerification => countRow.Visibility == Visibility.Visible ? countText : null;
    internal (TextBox Speed, TextBox Level) TypedForVerification => (speedText, levelText);
    internal LightLedColours LedsForVerification => leds;
    /// Null while the speeds are words.
    internal Slider SpeedForVerification => speedRow.Visibility == Visibility.Visible && speedPanel.Visibility == Visibility.Visible ? speedSlider : null;
    internal Slider LevelSliderForVerification => levelSlider;
    internal bool LevelForVerification => levelRow.Visibility == Visibility.Visible;
    internal int SwatchesForVerification => swatchesPanel.Children.Count;
    internal Button SwatchForVerification(int number) => swatchesPanel.Children.OfType<Button>().FirstOrDefault(b => AutomationProperties.GetName(b) == $"Colour {number}");
    internal (Button Earlier, Button Later, string Says) PagesForVerification => pages.Visibility == Visibility.Visible ? (earlier, later, pageText.Text) : default;
    internal LightEffectChoice ResultForVerification() { BuildResult(); return result; }
    internal (bool Speed, bool Direction, bool Colours, bool Random, bool Boost) VisibleForVerification =>
        (speedRow.Visibility == Visibility.Visible, dirRow.Visibility == Visibility.Visible, coloursRow.Visibility == Visibility.Visible,
         randomBox.Visibility == Visibility.Visible, boostBox.Visibility == Visibility.Visible);
#endif
}
