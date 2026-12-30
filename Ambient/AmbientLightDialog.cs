// AMB-44, AMB-45, AMB-59 (docs/AMBILIGHT-PARITY.md): one dialog for a light with Device, Effect, Zones and Driver tabs.
// After OfficeControl.cpp hardwareDialog and OfficeHardwarePanel.inc of https://github.com/Darkaxt/OpenRGB-Ambient at 61e5113.
using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

internal sealed class AmbientLightDialog : Window
{
    static readonly string[] TabNames = ["Device", "Effect", "Zones", "Driver"];

    readonly AmbientClient client;
    readonly bool mapped;
    readonly JsonNode[] groups;
    readonly int totalLeds;
    readonly Button[] tabButtons = new Button[4];
    readonly UIElement[] tabViews = new UIElement[4];
    readonly StackPanel zonesPanel = new(), driverPanel = new();
    readonly TextBlock said = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    readonly Button cancelBtn, applyBtn;
    readonly LightEffectEditor editor;
    AmbientOldLight old;
    LightEffectChoice effectResult;
    int activeTab;
    bool busy;

    internal AmbientLightDialog(
        Window owner,
        string title,
        (string Label, string Value)[] facts,
        LightEffectPart[] effectParts,
        int firstEffectPart,
        string effectSaid,
        AmbientClient client,
        AmbientOldLight old,
        JsonNode[] groups,
        bool mapped,
        int initialTab = 0,
        int totalLeds = 0)
    {
        (this.client, this.old, this.groups, this.mapped, this.totalLeds) = (client, old, groups ?? [], mapped, totalLeds);
        Owner = owner;
        Title = title;
        Width = 500;
        Height = 520;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brushes.Transparent;
        SetResourceReference(ForegroundProperty, "Palette.E8EEF6");
        said.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        FontFamily = new("Segoe UI Variable Text, Segoe UI");
        FontSize = 12;
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);

        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 12) };
        for (int i = 0; i < TabNames.Length; i++)
        {
            int idx = i;
            var btn = new Button { Content = TabNames[i], MinHeight = 28, Padding = new(12, 4, 12, 4), Margin = new(0, 0, 6, 0) };
            btn.SetResourceReference(StyleProperty, "AuxiliaryAction");
            AutomationProperties.SetName(btn, TabNames[i]);
            btn.Click += (_, _) => SelectTab(idx);
            tabButtons[i] = btn;
            tabs.Children.Add(btn);
        }

        tabViews[0] = BuildDeviceTab(facts ?? []);
        if (effectParts is { Length: > 0 })
        {
            editor = new LightEffectEditor(this, effectParts, firstEffectPart, effectSaid);
            tabViews[1] = editor;
        }
        else tabViews[1] = ShortLine("This light has no effects to choose here.");
        tabViews[2] = zonesPanel;
        tabViews[3] = driverPanel;
        RebuildHardwareTabs();

        var host = new Grid();
        foreach (var view in tabViews) host.Children.Add(view);
        var scroll = new ScrollViewer { Content = host, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

        cancelBtn = new Button { Content = "Cancel", IsCancel = true };
        applyBtn = new Button { Content = "Apply", IsDefault = true, Tag = "on", Margin = new(8, 0, 0, 0) };
        foreach (var b in new[] { cancelBtn, applyBtn }) b.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(cancelBtn, "Cancel");
        AutomationProperties.SetName(applyBtn, "Apply");
        applyBtn.Click += (_, _) => { if (editor != null) { effectResult = editor.BuildResult(); DialogResult = true; } };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0), Children = { cancelBtn, applyBtn } };

        var all = new DockPanel { Margin = (Thickness)Application.Current.FindResource("AuxiliaryMargin") };
        DockPanel.SetDock(tabs, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(said, Dock.Bottom);
        all.Children.Add(tabs);
        all.Children.Add(footer);
        all.Children.Add(said);
        all.Children.Add(scroll);

        var root = new Grid { Background = MainWindow.Tint(), Children = { all } };
        Content = root;
        AuxiliaryWindows.Prepare(this, root);
        SelectTab(Math.Clamp(initialTab, 0, TabNames.Length - 1));
    }

    internal (int Part, LightEffectChoice Choice)? ChosenEffect => DialogResult == true && editor != null && effectResult != null ? (editor.SelectedPart, effectResult) : null;

    internal void SelectTab(int index)
    {
        activeTab = index;
        for (int i = 0; i < TabNames.Length; i++)
        {
            tabButtons[i].Tag = i == index ? "on" : null;
            tabViews[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        }
        bool showApply = index == 1 && editor != null;
        applyBtn.Visibility = showApply ? Visibility.Visible : Visibility.Collapsed;
        cancelBtn.Content = showApply ? "Cancel" : "Close";
        AutomationProperties.SetName(cancelBtn, showApply ? "Cancel" : "Close");
    }

    static TextBlock ShortLine(string text)
    {
        var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 4) };
        line.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return line;
    }

    static FrameworkElement BuildDeviceTab((string Label, string Value)[] facts)
    {
        if (facts.Length == 0) return ShortLine("This light does not report device details.");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < facts.Length; i++)
        {
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var label = new TextBlock { Text = facts[i].Label, FontSize = 11.5, Margin = new(0, 3, 14, 3) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var value = new TextBox { Text = facts[i].Value, FontSize = 11.5, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent, BorderThickness = new(0), Padding = new(0), Margin = new(0, 3, 0, 3) };
            value.SetResourceReference(Control.ForegroundProperty, "Palette.E8EEF6");
            AutomationProperties.SetName(value, facts[i].Label);
            Grid.SetRow(label, i); Grid.SetRow(value, i); Grid.SetColumn(value, 1);
            grid.Children.Add(label); grid.Children.Add(value);
        }
        return grid;
    }

    void RebuildHardwareTabs()
    {
        zonesPanel.Children.Clear();
        driverPanel.Children.Clear();

        List<string[]> lines = [];
        foreach (var zone in old?.Zones ?? [])
        {
            lines.Add([zone.Name, zone.Kind, (zone.First + 1).ToString(CultureInfo.CurrentCulture), zone.Count.ToString(CultureInfo.CurrentCulture), zone.Grid]);
            foreach (var part in zone.Parts)
                lines.Add(["   " + part.Name, "Part", (zone.First + part.First + 1).ToString(CultureInfo.CurrentCulture), part.Count.ToString(CultureInfo.CurrentCulture), ""]);
        }
        if (lines.Count == 0)
            foreach (var group in groups)
            {
                long count = group.Whole("count", 0);
                if (count == 0 && groups.Length == 1 && totalLeds > 0) count = totalLeds;
                lines.Add([group.Text("name") ?? "", "Group", (group.Whole("first", 0) + 1).ToString(CultureInfo.CurrentCulture), count.ToString(CultureInfo.CurrentCulture), ""]);
            }

        if (lines.Count > 0) zonesPanel.Children.Add(BuildPartsTable(lines));
        if (old != null)
        {
            var resizable = old.Zones.Where(z => z.Resizable).ToArray();
            if (resizable.Length > 0)
            {
                if (mapped) zonesPanel.Children.Add(ShortLine("Zone sizes are fixed while the light is in the light map."));
                else foreach (var zone in resizable) zonesPanel.Children.Add(BuildResizeRow(zone));
            }
        }
        if (zonesPanel.Children.Count == 0) zonesPanel.Children.Add(ShortLine("This light has no zones."));

        if (old != null)
        {
            bool hasDriver = old.Options(-1) != null || old.Zones.Any(z => old.Options(z.Index) != null);
            if (hasDriver && mapped) driverPanel.Children.Add(ShortLine("Driver options are fixed while the light is in the light map."));
            else if (hasDriver)
            {
                if (old.Options(-1) is { } all) driverPanel.Children.Add(BuildOptions(all, -1, "Driver"));
                foreach (var zone in old.Zones)
                    if (old.Options(zone.Index) is { } own) driverPanel.Children.Add(BuildOptions(own, zone.Index, zone.Name));
            }
        }
        if (driverPanel.Children.Count == 0) driverPanel.Children.Add(ShortLine("This driver has no additional options."));
    }

    static Grid BuildPartsTable(List<string[]> lines)
    {
        var table = new Grid { Margin = new(0, 0, 0, 8) };
        lines.Insert(0, ["Name", "Kind", "First LED", "LEDs", lines.Any(l => l[4] != "") ? "Size" : ""]);
        for (int c = 0; c < 5; c++) table.ColumnDefinitions.Add(new() { Width = c == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        for (int r = 0; r < lines.Count; r++)
        {
            table.RowDefinitions.Add(new() { Height = GridLength.Auto });
            for (int c = 0; c < 5; c++)
            {
                var cell = new TextBlock { Text = lines[r][c], FontSize = 11.5, Margin = new(c == 0 ? 0 : 12, 2, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = c is 2 or 3 ? TextAlignment.Right : TextAlignment.Left };
                cell.SetResourceReference(TextBlock.ForegroundProperty, r == 0 ? "Muted" : "Palette.E8EEF6");
                Grid.SetRow(cell, r); Grid.SetColumn(cell, c);
                table.Children.Add(cell);
            }
        }
        return table;
    }

    DockPanel BuildResizeRow(AmbientZone zone)
    {
        var count = new TextBox { Text = zone.Count.ToString(CultureInfo.CurrentCulture), Width = 62, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }.Styled(true);
        AutomationProperties.SetName(count, zone.Name + ": number of LEDs");
        int? Typed() => int.TryParse(count.Text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.CurrentCulture, out int n) ? n : null;
        void Set() => _ = RunHardwareAsync(() => client.ResizeAsync(old, zone, Typed() ?? throw new InvalidOperationException($"{zone.Name} takes {zone.Least} to {zone.Most} LEDs.")));
        count.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Set(); e.Handled = true; } };
        var set = new Button { Content = "Set", MinHeight = 28, Padding = new(10, 3, 10, 3), Margin = new(6, 0, 0, 0) };
        set.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(set, zone.Name + ": set the number of LEDs");
        set.Click += (_, _) => Set();
        var field = AmbientSteps.Beside(count, zone.Name, by => count.Text = Math.Clamp((long)(Typed() ?? zone.Count) + by, zone.Least, zone.Most).ToString(CultureInfo.CurrentCulture));
        field.Children.Add(set);
        var words = new TextBlock { Text = $"{zone.Name}: LEDs, {zone.Least} to {zone.Most}", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) };
        DockPanel.SetDock(field, Dock.Right);
        return new() { Margin = new(0, 4, 0, 4), Children = { field, words } };
    }

    StackPanel BuildOptions(AmbientOptions options, int zone, string called)
    {
        var heading = new TextBlock { Text = called, Margin = new(0, 4, 0, 4) };
        heading.SetResourceReference(StyleProperty, "AuxiliaryHeading");
        var view = new StackPanel { Children = { heading } };
        if (!options.Known) { view.Children.Add(ShortLine(AmbientOptions.Foreign)); return view; }
        Dictionary<AmbientOption, string> wrong = [];
        var shown = options.All.ToDictionary(o => o, o => options.Value(o)?.DeepClone());
        AmbientOption[] Chosen() => [.. options.All.Where(o => !AmbientOptions.Same(shown[o], options.Value(o)))];
        string group = "";
        foreach (var option in options.All)
        {
            if (option.Group != group)
            {
                var sub = new TextBlock { Text = group = option.Group, Margin = new(0, 8, 0, 4) };
                sub.SetResourceReference(StyleProperty, "AuxiliaryHeading");
                view.Children.Add(sub);
            }
            var control = OptionControl(options, option, wrong);
            AutomationProperties.SetName(control, option.Name);
            FrameworkElement whole = control;
            if (option.Kind is AmbientOptionKind.Whole or AmbientOptionKind.Number)
            {
                var field = (TextBox)control;
                double step = option.Kind == AmbientOptionKind.Whole ? 1 : 0.1;
                whole = AmbientSteps.Beside(field, option.Name, by =>
                {
                    double at = AmbientOptions.Typed(option, field.Text) is { } n ? double.Parse(n.ToJsonString(), CultureInfo.InvariantCulture) : option.Least > int.MinValue ? option.Least : 0;
                    field.Text = Math.Clamp(Math.Round(at + by * step, 6), option.Least, option.Most).ToString(CultureInfo.CurrentCulture);
                });
            }
            var label = new TextBlock { Text = option.Name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) };
            DockPanel.SetDock(whole, Dock.Right);
            view.Children.Add(new DockPanel { Margin = new(0, 3, 0, 3), Children = { whole, label } });
        }
        var apply = new Button { Content = "Apply", MinHeight = 28, Padding = new(10, 3, 10, 3), Tag = "on", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 6, 0, 4) };
        apply.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(apply, called + ": apply");
        apply.Click += (_, _) => _ = RunHardwareAsync(async () =>
        {
            if (wrong.Count > 0) throw new InvalidOperationException($"{wrong.First().Key.Name}: \u201C{wrong.First().Value}\u201D is not a number.");
            try { await client.ChangeOptionsAsync(old, zone, [.. Chosen().Select(o => (o, shown[o]))], options); }
            catch (AmbientChangedException changed)
            {
                foreach (var (key, value) in changed.Options) shown[options.All.First(o => o.Key == key)] = value;
                throw;
            }
        });
        view.Children.Add(apply);
        return view;
    }

    static FrameworkElement OptionControl(AmbientOptions options, AmbientOption option, Dictionary<AmbientOption, string> wrong)
    {
        var now = options.Value(option);
        switch (option.Kind)
        {
            case AmbientOptionKind.Choice:
                var choices = option.Choices;
                var box = new ComboBox { Width = 180, ItemsSource = choices.Select(AmbientOption.Say).ToArray(), SelectedIndex = Array.FindIndex(choices, c => JsonNode.DeepEquals(c, now)) };
                box.SetResourceReference(StyleProperty, "PreviewClipCombo");
                box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) options.Set(option, choices[box.SelectedIndex]); };
                return box;
            case AmbientOptionKind.Switch:
                var on = new CheckBox { IsChecked = now is JsonValue v && v.TryGetValue(out bool b) && b };
                on.Click += (_, _) => options.Set(option, JsonValue.Create(on.IsChecked == true));
                return on;
            case AmbientOptionKind.List:
                return new TextBlock { Text = AmbientOption.Say(now) is { Length: > 0 } list ? list : "None", TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200, ToolTip = "Set in the maker's own program" };
            case AmbientOptionKind.Text when option.Hidden:
                var secret = new PasswordBox { Width = 180, Password = AmbientOption.Say(now) };
                secret.SetResourceReference(StyleProperty, "SettingsSecret");
                secret.PasswordChanged += (_, _) => options.Set(option, JsonValue.Create(secret.Password));
                return secret;
        }
        bool number = option.Kind != AmbientOptionKind.Text;
        var field = new TextBox { Width = number ? 90 : 180, VerticalAlignment = VerticalAlignment.Center, TextAlignment = number ? TextAlignment.Right : TextAlignment.Left }.Styled(true);
        field.Text = number && option.Kind == AmbientOptionKind.Number && double.TryParse(AmbientOption.Say(now), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d.ToString(CultureInfo.CurrentCulture) : AmbientOption.Say(now);
        field.TextChanged += (_, _) =>
        {
            wrong.Remove(option);
            if (AmbientOptions.Typed(option, field.Text) is { } value) options.Set(option, value);
            else if (field.Text.Trim() == "") options.Set(option, null);
            else wrong[option] = field.Text.Trim();
        };
        return field;
    }

    async Task RunHardwareAsync(Func<Task> change)
    {
        if (busy || client == null || old == null) return;
        busy = true;
        string why = null;
        try
        {
            await change();
            if ((await client.HardwareAsync())?.Others.FirstOrDefault(l => l.Id == old.Id) is { } now) { old = now; RebuildHardwareTabs(); }
            else why = "The light is not connected any more.";
        }
        catch (AmbientChangedException changed)
        {
            old = changed.Now;
            why = changed.Message + (changed.Again ? " Apply it again if it is still meant." : "");
        }
        catch (InvalidOperationException error) { why = error.Message; }
        finally { busy = false; }
        (said.Text, said.Visibility) = (why ?? "", why == null ? Visibility.Collapsed : Visibility.Visible);
    }

#if DEBUG
    internal int ActiveTabForVerification => activeTab;
    internal Button[] TabButtonsForVerification => tabButtons;
    internal LightEffectEditor EditorForVerification => editor;
    internal Panel ZonesForVerification => zonesPanel;
    internal Panel DriverForVerification => driverPanel;
    internal string SaidForVerification => said.Visibility == Visibility.Visible ? said.Text : null;
#endif
}
