// AMB-59, AMB-62 (docs/AMBILIGHT-PARITY.md, "Hardware"): Zones and Driver in the window of a light: its zones with their parts, their sizes
// and the options of its driver, which can be set for a light of the OpenRGB program that is not in the light map.
// After OfficeHardwarePanel.inc of https://github.com/Darkaxt/OpenRGB-Ambient at 2fb7f47.
using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientLightDialog
{
    readonly StackPanel zonesPanel = new(), driverPanel = new();
    readonly TextBlock zonesNot = ShortLine(""), driverNot = ShortLine("");

    /// There is a size or an option to set in it.
    internal static bool Sets(AmbientOldLight light) => light.Zones.Any(z => z.Resizable) || HasOptions(light);

    static bool HasOptions(AmbientOldLight light) => light.Options(-1) != null || light.Zones.Any(z => light.Options(z.Index) != null);

    /// The size of one zone, or the options of the light or a zone. Waits: something was chosen in it and is not set yet.
    sealed record Section(StackPanel View, Func<bool> Waits);
    readonly Dictionary<string, Section> sections = [];

    /// done: the section that was set. What waits in another one stays there.
    void ShowHardware(string done = null)
    {
        var light = work.Light;
        var before = new Dictionary<string, Section>(sections);
        sections.Clear();
        zonesPanel.Children.Clear();
        driverPanel.Children.Clear();
        void Add(Panel to, string id, Section drawn)
        {
            if (id != done && before.TryGetValue(id, out var old) && old.Waits()) drawn = old;
            sections[id] = drawn;
            to.Children.Add(drawn.View);
        }

        List<string[]> lines = [];
        static string Say(long number) => number.ToString(CultureInfo.CurrentCulture);
        foreach (var zone in light?.Zones ?? [])
        {
            lines.Add([zone.Name, zone.Kind, Say(zone.First + 1), Say(zone.Count), zone.Grid]);
            foreach (var part in zone.Parts) lines.Add(["   " + part.Name, "Part", Say(zone.First + part.First + 1), Say(part.Count), ""]);
        }
        if (lines.Count == 0)
            foreach (var group in work.Groups)
            {
                long count = group.Whole("count", 0);
                if (count == 0 && work.Groups.Length == 1 && work.Leds > 0) count = work.Leds;
                lines.Add([group.Text("name") ?? "", "Group", Say(group.Whole("first", 0) + 1), Say(count), ""]);
            }
        zonesPanel.Children.Add(lines.Count > 0 ? PartsTable(lines) : ShortLine("This light has no zones."));
        zonesPanel.Children.Add(zonesNot);
        if (light != null && !work.Mapped)
            foreach (var zone in light.Zones.Where(z => z.Resizable)) Add(zonesPanel, $"size {zone.Index}", Size($"size {zone.Index}", zone));

        driverPanel.Children.Add(driverNot);
        if (light == null || !HasOptions(light)) driverPanel.Children.Add(ShortLine("This driver has no additional options."));
        else if (!work.Mapped)
        {
            if (light.Options(-1) is { } all) Add(driverPanel, "options", Options("options", all, -1, "Driver"));
            foreach (var zone in light.Zones)
                if (light.Options(zone.Index) is { } own) Add(driverPanel, $"options {zone.Index}", Options($"options {zone.Index}", own, zone.Index, zone.Name));
        }
        UpdateHardware();
    }

    /// Whether it can be set now.
    void UpdateHardware()
    {
        string not = work.NoSetting();
        void Say(TextBlock words, bool any, string mapped)
        {
            words.Text = !any ? "" : work.Mapped ? mapped : not ?? "";
            Shown(words, words.Text != "");
        }
        Say(zonesNot, work.Light?.Zones.Any(z => z.Resizable) == true, "Zone sizes are fixed while the light is in the light map.");
        Say(driverNot, work.Light != null && HasOptions(work.Light), "Driver options are fixed while the light is in the light map.");
        foreach (var section in sections.Values) section.View.IsEnabled = not == null;
    }

    static Grid PartsTable(List<string[]> lines)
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

    static TextBlock Heading(string text)
    {
        var words = new TextBlock { Text = text, Margin = new(0, 10, 0, 4) };
        words.SetResourceReference(StyleProperty, "AuxiliaryHeading");
        return words;
    }

    static DockPanel Row(string name, FrameworkElement control)
    {
        var words = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) };
        DockPanel.SetDock(control, Dock.Right);
        return new() { Margin = new(0, 3, 0, 3), Children = { control, words } };
    }

    Section Size(string id, AmbientZone zone)
    {
        var count = new TextBox { Text = zone.Count.ToString(CultureInfo.CurrentCulture), Width = 62, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }.Styled(true);
        AutomationProperties.SetName(count, zone.Name + ": number of LEDs");
        int? Typed() => int.TryParse(count.Text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.CurrentCulture, out int n) ? n : null;
        void Set() => Start(() => SetAsync(id, () => work.ResizeAsync(zone, Typed() ?? throw new InvalidOperationException($"{zone.Name} takes {zone.Least} to {zone.Most} LEDs."))));
        count.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Set(); e.Handled = true; } };
        var set = Command("Set", zone.Name + ": set the number of LEDs", Set);
        set.Margin = new(6, 0, 0, 0);
        var field = AmbientSteps.Beside(count, zone.Name, by => count.Text = Math.Clamp((long)(Typed() ?? zone.Count) + by, zone.Least, zone.Most).ToString(CultureInfo.CurrentCulture));
        field.Children.Add(set);
        return new(new() { Children = { Row($"{zone.Name}: LEDs, {zone.Least} to {zone.Most}", field) } }, () => Typed() != zone.Count);
    }

    Section Options(string id, AmbientOptions options, int zone, string called)
    {
        var view = new StackPanel { Children = { Heading(called) } };
        if (!options.Known) { view.Children.Add(new TextBlock { Text = AmbientOptions.Foreign, TextWrapping = TextWrapping.Wrap }); return new(view, () => false); }
        Dictionary<AmbientOption, string> wrong = []; // what was typed and is no value of its kind
        var shown = options.All.ToDictionary(o => o, o => options.Value(o)?.DeepClone()); // the value each was chosen on; only what is different from it is set
        AmbientOption[] Chosen() => [.. options.All.Where(o => !AmbientOptions.Same(shown[o], options.Value(o)))];
        string group = "";
        foreach (var option in options.All)
        {
            if (option.Group != group) view.Children.Add(Heading(group = option.Group));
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
            view.Children.Add(Row(option.Name, whole));
        }
        var apply = Command("Apply", called + ": apply", () => Start(() => SetAsync(id, async () =>
        {
            if (wrong.Count > 0) throw new InvalidOperationException($"{wrong.First().Key.Name}: \u201C{wrong.First().Value}\u201D is not a number.");
            try { await work.ChangeOptionsAsync(zone, [.. Chosen().Select(o => (o, shown[o]))], options); }
            catch (AmbientChangedException changed)
            {
                // the next Apply means these as they are now, and only these: nothing was said of any other
                foreach (var (key, value) in changed.Options) shown[options.All.First(o => o.Key == key)] = value;
                throw;
            }
        })));
        apply.Tag = "on";
        apply.HorizontalAlignment = HorizontalAlignment.Left;
        apply.Margin = new(0, 6, 0, 4);
        view.Children.Add(apply);
        return new(view, () => wrong.Count > 0 || Chosen().Length > 0);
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
            else if (field.Text.Trim() == "") options.Set(option, null); // a missing one is said when it is needed
            else wrong[option] = field.Text.Trim();
        };
        return field;
    }

    /// What was refused stays to be corrected.
    async Task SetAsync(string id, Func<Task> change)
    {
        string before = work.Light.Identity;
        try
        {
            await change();
            ShowHardware(id);
        }
        catch (AmbientChangedException changed)
        {
            // what was chosen stays, and the next change means the light that is there now
            work.Adopt(changed.Now);
            if (changed.Now.Identity != before) ShowHardware();
            Say(changed.Message + (changed.Again ? " Apply it again if it is still meant." : ""));
        }
        catch (InvalidOperationException error) { Say(error.Message); }
        if (work.Light.Identity != before) (asked, editor, editorHost.Content, parts) = (Asked.No, null, null, []); // its effects are asked for again
        await work.AfterAsync();
    }
}
