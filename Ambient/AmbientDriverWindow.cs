// AMB-59 (docs/AMBILIGHT-PARITY.md, "Hardware"): the sizes of a light's zones and its driver's options, for a light of the OpenRGB
// program that is not in the light map. After OfficeHardwarePanel.inc of https://github.com/Darkaxt/OpenRGB-Ambient at 2fb7f47.
using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace FileExplorer.Ambient;

internal sealed class AmbientDriverWindow : Window
{
    readonly AmbientClient client;
    readonly StackPanel parts = new();
    readonly TextBlock said = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    AmbientOldLight light;
    bool busy;

    /// There is something to set in it.
    internal static bool Has(AmbientOldLight light) => light.Zones.Any(z => z.Resizable || AmbientOptions.Read(z.Schema, z.Configuration) != null) || AmbientOptions.Read(light.Schema, light.Configuration) != null;

    internal AmbientDriverWindow(Window owner, AmbientClient client, AmbientOldLight light, string name)
    {
        (this.client, this.light) = (client, light);
        (Owner, Title, Width, SizeToContent, MaxHeight, ResizeMode, ShowInTaskbar) = (owner, name, 440, SizeToContent.Height, 720, ResizeMode.NoResize, false);
        WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Background = System.Windows.Media.Brushes.Transparent;
        SetResourceReference(ForegroundProperty, "Palette.E8EEF6");
        said.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        FontFamily = new("Segoe UI Variable Text, Segoe UI"); FontSize = 12;
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);
        var close = Command("Close", "Close", () => { });
        close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new(0, 14, 0, 0);
        var all = new DockPanel { Margin = (Thickness)Application.Current.FindResource("AuxiliaryMargin") };
        DockPanel.SetDock(close, Dock.Bottom); DockPanel.SetDock(said, Dock.Bottom);
        all.Children.Add(close); all.Children.Add(said);
        all.Children.Add(new ScrollViewer { Content = parts, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
        var root = new Grid { Background = MainWindow.Tint(), Children = { all } };
        Content = root;
        AuxiliaryWindows.Prepare(this, root);
        Show(light);
    }

#if DEBUG
    internal Panel PartsForVerification => parts;
    internal string SaidForVerification => said.Visibility == Visibility.Visible ? said.Text : null;
    internal bool BusyForVerification => busy;
#endif

    static Button Command(string text, string name, Action run)
    {
        var button = new Button { Content = text, MinHeight = 28, Padding = new(10, 3, 10, 3) };
        button.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => run();
        return button;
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

    /// The size of one zone, or the options of the light or a zone. Waits: something was chosen in it and is not set yet.
    sealed record Section(StackPanel View, Func<bool> Waits);
    readonly Dictionary<string, Section> sections = [];

    /// done: the section that was set. What waits in another one stays there.
    void Show(AmbientOldLight now, string done = null)
    {
        light = now;
        var before = new Dictionary<string, Section>(sections);
        sections.Clear();
        parts.Children.Clear();
        void Add(string id, Section drawn)
        {
            if (id != done && before.TryGetValue(id, out var old) && old.Waits()) drawn = old;
            sections[id] = drawn;
            parts.Children.Add(drawn.View);
        }
        foreach (var zone in light.Zones.Where(z => z.Resizable)) Add($"size {zone.Index}", Size($"size {zone.Index}", zone));
        if (light.Options(-1) is { } all) Add("options", Options("options", all, -1, "Driver"));
        foreach (var zone in light.Zones)
            if (light.Options(zone.Index) is { } own) Add($"options {zone.Index}", Options($"options {zone.Index}", own, zone.Index, zone.Name));
        if (parts.Children.Count == 0) parts.Children.Add(new TextBlock { Text = "Its driver has nothing to set.", TextWrapping = TextWrapping.Wrap });
    }

    Section Size(string id, AmbientZone zone)
    {
        var count = new TextBox { Text = zone.Count.ToString(CultureInfo.CurrentCulture), Width = 62, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }.Styled(true);
        AutomationProperties.SetName(count, zone.Name + ": number of LEDs");
        int? Typed() => int.TryParse(count.Text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.CurrentCulture, out int n) ? n : null;
        void Set() => _ = RunAsync(id, () => client.ResizeAsync(light, zone, Typed() ?? throw new InvalidOperationException($"{zone.Name} takes {zone.Least} to {zone.Most} LEDs.")));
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
            var control = Control(options, option, wrong);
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
        var apply = Command("Apply", called + ": apply", () => _ = RunAsync(id, async () =>
        {
            if (wrong.Count > 0) throw new InvalidOperationException($"{wrong.First().Key.Name}: \u201C{wrong.First().Value}\u201D is not a number.");
            try { await client.ChangeOptionsAsync(light, zone, [.. Chosen().Select(o => (o, shown[o]))], options); }
            catch (AmbientChangedException changed)
            {
                // the next Apply means these as they are now, and only these: nothing was said of any other
                foreach (var (key, value) in changed.Options) shown[options.All.First(o => o.Key == key)] = value;
                throw;
            }
        }));
        apply.Tag = "on";
        apply.HorizontalAlignment = HorizontalAlignment.Left;
        apply.Margin = new(0, 6, 0, 4);
        view.Children.Add(apply);
        return new(view, () => wrong.Count > 0 || Chosen().Length > 0);
    }

    static FrameworkElement Control(AmbientOptions options, AmbientOption option, Dictionary<AmbientOption, string> wrong)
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

    /// The light is read again after a change: another size makes it another light for the program. What was refused stays to be corrected.
    async Task RunAsync(string id, Func<Task> change)
    {
        if (busy) return;
        busy = true;
        string why = null;
        try
        {
            await change();
            if ((await client.HardwareAsync())?.Others.FirstOrDefault(l => l.Id == light.Id) is { } now) Show(now, id);
            else why = "The light is not connected any more.";
        }
        catch (AmbientChangedException changed)
        {
            // what was chosen stays, and the next change means the light that is there now
            light = changed.Now;
            why = changed.Message + (changed.Again ? " Apply it again if it is still meant." : "");
        }
        catch (InvalidOperationException error) { why = error.Message; }
        finally { busy = false; }
        (said.Text, said.Visibility) = (why ?? "", why == null ? Visibility.Collapsed : Visibility.Visible);
    }
}
