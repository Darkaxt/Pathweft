// AMB-39 (docs/AMBILIGHT-PARITY.md): the light map's side column: the lights with their groups, and what is picked.
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientMapTab
{
    readonly StackPanel list = new(), selection = new();
    readonly TextBlock chosen = Words("", 13), counted = Words("", 11.5);
    readonly TextBox groupName = new TextBox { Margin = new(8, 0, 0, 0) }.Styled(true);
    readonly ComboBox oneLed = new() { Margin = new(0, 6, 0, 0) };
    readonly DockPanel nameRow = new() { Margin = new(0, 8, 0, 0) };
    readonly TextBox[] numbers = new TextBox[4];
    Button turn, reverse, along, reset, identify;
    string listed = "", offered = "";
    (int Light, int Group) rangeFrom = (0, -1);
    bool[] there = [];

    // ---- AMB-44: what the Devices tab asks

    (string Light, string Group)? wantedPick; // asked for before the map was read

    int IndexOf(string light) { for (int i = 0; i < map.Lights.Count; i++) if (map.Lights[i].Id == light) return i; return -1; }
    int GroupOf(int light, string group) => group == null ? -1 : Array.FindIndex(map.Lights[light].Groups, g => g.Id == group);

    /// Null: it is not in the map that is shown here, or there is no draft of it.
    internal bool? Enabled(string light, string group)
    {
        if (!map.Changed || IndexOf(light) is not (>= 0 and var at)) return null;
        return group == null ? map.Lights[at].Enabled : GroupOf(at, group) is >= 0 and var part ? map.Lights[at].Groups[part].Enabled : null;
    }

    internal void Enable(string light, string group, bool on)
    {
        if (IndexOf(light) is >= 0 and var at && (group == null || GroupOf(at, group) >= 0)) map.Enable(at, GroupOf(at, group), on);
    }

    internal void Show(string light, string group)
    {
        wantedPick = (light, group);
        PickWanted();
    }

    void PickWanted()
    {
        if (wantedPick is not { } wanted || IndexOf(wanted.Light) is not (>= 0 and var at)) return;
        wantedPick = null;
        map.Pick(at, Math.Max(-1, GroupOf(at, wanted.Group)));
    }

    static string Leds(int count) => count == 1 ? "1 LED" : $"{count} LEDs";

    void BuildSelection()
    {
        chosen.FontWeight = FontWeights.SemiBold;
        counted.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        selection.Children.Add(chosen); selection.Children.Add(counted);

        AutomationProperties.SetName(groupName, "Name of the group");
        groupName.LostKeyboardFocus += (_, _) => Named();
        groupName.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Named(); e.Handled = true; } };
        nameRow.Children.Add(Words("Name", 12)); nameRow.Children.Add(groupName);
        selection.Children.Add(nameRow);

        oneLed.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(oneLed, "One of its LEDs");
        oneLed.SelectionChanged += (_, _) =>
        {
            if (filling || map.One is not { } one || map.Numbers == null || oneLed.SelectedIndex < 0) return;
            if (oneLed.SelectedIndex == 0) { if (map.Led >= 0) map.Pick(one.Light, one.Group); }
            else map.PickLed(one.Light, FirstLed(one) + oneLed.SelectedIndex - 1);
        };
        selection.Children.Add(oneLed);

        var fields = new UniformGrid { Columns = 2, Margin = new(0, 8, 0, 6) };
        string[] names = ["Left", "Top", "Width", "Height"];
        for (int i = 0; i < 4; i++)
        {
            var box = numbers[i] = new TextBox { Width = 58, HorizontalAlignment = HorizontalAlignment.Right }.Styled(true);
            AutomationProperties.SetName(box, names[i] + " in percent of the picture");
            box.LostKeyboardFocus += (_, _) => Typed();
            box.PreviewKeyDown += (_, e) => e.Handled = FieldKey(box, e.Key);
            var row = new DockPanel { Margin = new(i % 2 == 0 ? 0 : 8, 2, 0, 2) };
            SetDock(box, Dock.Right);
            row.Children.Add(box); row.Children.Add(Words(names[i], 12));
            fields.Children.Add(row);
        }
        selection.Children.Add(fields);

        turn = Command("Turn", canvas.TurnPicked, "Turn a quarter to the right"); turn.ToolTip = "Turn a quarter to the right (R)";
        reverse = Command("Reverse", map.Reverse, "Reverse the order of the LEDs");
        along = Command("Place along \u25BE", () => OpenMenu(along, [.. Edges.Select(e => (e.Text, (Action)(() => map.Along(e.Edge, depth))))]), "Place along an edge");
        reset = Command("Reset", map.Reset, "Put the selected lights back where the program has them");
        identify = Command("Identify", () => { if (map.One is { } one) _ = AskAsync(c => c.IdentifyAsync(map.Lights[one.Light].Id)); }, "Light this one up for two seconds");
        identify.ToolTip = "Light this one up for two seconds";
        var commands = new WrapPanel();
        foreach (var button in new[] { turn, reverse, along, reset, identify }) { button.Margin = new(0, 0, 6, 6); commands.Children.Add(button); }
        selection.Children.Add(commands);
    }

    static readonly (string Text, MapEdge Edge)[] Edges = [("Upper edge", MapEdge.Top), ("Right edge", MapEdge.Right), ("Lower edge", MapEdge.Bottom), ("Left edge", MapEdge.Left), ("Columns over the whole height", MapEdge.Columns)];

    static void OpenMenu(Button from, params (string Text, Action Run)[] items)
    {
        var menu = new ContextMenu { PlacementTarget = from, Placement = PlacementMode.Bottom };
        foreach (var (text, run) in items)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    int FirstLed((int Light, int Group) one) => one.Group < 0 ? 0 : map.Lights[one.Light].Groups[one.Group].First;
    int CountLeds((int Light, int Group) one) => one.Group < 0 ? map.Lights[one.Light].Areas.Length : map.Lights[one.Light].Groups[one.Group].Count;

    void Named()
    {
        if (filling || map.One is not { Group: >= 0 } one) return;
        map.Rename(one.Light, one.Group, groupName.Text);
        groupName.Text = map.Lights[one.Light].Groups[one.Group].Name;
    }

    /// Enter takes the number; Up and Down go by half a percent.
    bool FieldKey(TextBox box, Key key)
    {
        if (key == Key.Enter) { Typed(); return true; }
        if (key is not (Key.Up or Key.Down) || !double.TryParse(box.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out double at)) return false;
        box.Text = (at + (key == Key.Up ? 0.5 : -0.5)).ToString("0.##", CultureInfo.CurrentCulture);
        Typed();
        return true;
    }

    void Typed()
    {
        if (filling || map.Box is not { } box) return;
        var all = numbers.Select(n => double.TryParse(n.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out double d) ? d / 100 : double.NaN).ToArray();
        string[] before = Texts(box);
        if (numbers.Select(n => n.Text.Trim()).SequenceEqual(before)) return;
        // a number that was not touched keeps its hidden digits
        double Value(int i, double exact) => numbers[i].Text.Trim() == before[i] ? exact : all[i];
        double left = Value(0, box.Left), top = Value(1, box.Top), width = Value(2, box.Width), height = Value(3, box.Height);
        refused = all.All(double.IsFinite) && map.Place(new(left, top, left + width, top + height)) ? null : "The area has to lie inside the picture: 0 to 100 percent.";
        if (map.Box is { } now) { var texts = Texts(now); for (int i = 0; i < 4; i++) numbers[i].Text = texts[i]; }
        ShowMap();
    }

    static string[] Texts(MapArea box) => [.. new[] { box.Left, box.Top, box.Width, box.Height }.Select(v => (v * 100).ToString("0.##", CultureInfo.CurrentCulture))];

    void ShowSelection()
    {
        // a card with nothing in it is not shown
        selectionCard.Visibility = map.Box != null ? Visibility.Visible : Visibility.Collapsed;
        var texts = map.Box is { } box ? Texts(box) : ["", "", "", ""];
        for (int i = 0; i < 4; i++) if (!numbers[i].IsKeyboardFocused) numbers[i].Text = texts[i];
        reverse.IsEnabled = along.IsEnabled = map.IsOneRow;
        reset.IsEnabled = map.CanReset;
        int leds = map.Areas().Length;
        if (map.One is not { } one)
        {
            (chosen.Text, counted.Text) = (map.Picked.Count == 0 ? "" : $"{map.Picked.Count} selected", Leds(leds));
            nameRow.Visibility = oneLed.Visibility = identify.Visibility = Visibility.Collapsed;
            return;
        }
        var light = map.Lights[one.Light];
        bool away = one.Light < there.Length && !there[one.Light];
        chosen.Text = light.Name;
        counted.Text = (leds > 1 && map.Numbers is { } n ? $"{Leds(leds)}, {n.First + 1} to {n.Last + 1}" : map.Led >= 0 ? $"LED {map.Led + 1}" : Leds(leds)) + (away ? ", not connected" : "");
        identify.Visibility = away ? Visibility.Collapsed : Visibility.Visible;
        nameRow.Visibility = one.Group >= 0 ? Visibility.Visible : Visibility.Collapsed;
        if (one.Group >= 0 && !groupName.IsKeyboardFocused) groupName.Text = light.Groups[one.Group].Name;

        int first = FirstLed(one), count = CountLeds(one);
        oneLed.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        string offer = $"{light.Id}|{first}|{count}";
        if (offer != offered)
        {
            offered = offer;
            oneLed.ItemsSource = Enumerable.Range(first, Math.Max(0, count)).Select(i => i < light.Leds.Length && light.Leds[i] is { Length: > 0 } name ? $"{i + 1}  {name}" : $"{i + 1}").Prepend("All its LEDs").ToArray();
        }
        oneLed.SelectedIndex = map.Led >= 0 ? map.Led - first + 1 : 0;
    }

    void ShowList()
    {
        string now = string.Join("|", map.Lights.Select((l, i) => l.Id + l.Enabled + (i < there.Length && there[i]) + (l.Groups.Length == 1 && map.IsRenamed(i, 0)) + string.Join(",", l.Groups.Select(g => g.Name + g.Enabled)))) + string.Join(",", map.Picked.Order());
        if (now == listed) return;
        listed = now;
        // the keyboard stays on the row it was on
        int at = list.IsKeyboardFocusWithin ? list.Children.Cast<UIElement>().ToList().FindIndex(r => r.IsKeyboardFocusWithin) : -1;
        bool onSwitch = at >= 0 && Keyboard.FocusedElement is CheckBox;
        list.Children.Clear();
        for (int i = 0; i < map.Lights.Count; i++)
        {
            var light = map.Lights[i];
            bool away = i < there.Length && !there[i], one = light.Groups.Length == 1;
            // a light with one group has one row, with the name that was given to it
            string name = one && light.Groups[0].Name is { Length: > 0 } given && map.IsRenamed(i, 0) ? $"{light.Name}: {given}" : light.Name;
            list.Children.Add(Entry(i, -1, name, light.Enabled, away, light.Areas.Length));
            if (light.Groups.Length > 1)
                for (int g = 0; g < light.Groups.Length; g++) list.Children.Add(Entry(i, g, light.Groups[g].Name, light.Groups[g].Enabled, away, light.Groups[g].Count));
        }
        if (at >= 0 && at < list.Children.Count) ((DockPanel)list.Children[at]).Children[onSwitch ? 0 : 1].Focus();
    }

    /// A light, or a group of its LEDs: a switch for Ambilight, and its name, which selects it.
    FrameworkElement Entry(int light, int group, string name, bool on, bool away, int leds)
    {
        var used = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Margin = new(group < 0 ? 0 : 18, 0, 4, 0), ToolTip = on ? "Follows the screen" : "Left alone" };
        AutomationProperties.SetName(used, name + " follows the screen");
        used.Click += (_, _) => map.Enable(light, group, used.IsChecked == true);
        var text = Words(name, 12);
        var count = Words(Leds(leds), 11);
        count.Margin = new(8, 0, 0, 0);
        count.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        SetDock(count, Dock.Right);
        var line = new DockPanel { Children = { count, text } };
        var content = new StackPanel { Children = { line } };
        if (away)
        {
            text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            if (group < 0) { var gone = Words("Not connected", 11); gone.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); content.Children.Add(gone); }
        }
        var pick = new Button { Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 28, Padding = new(8, 4, 8, 4), Tag = map.Picked.Contains((light, group)) ? "on" : null, ToolTip = name };
        pick.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(pick, $"{name}, {Leds(leds)}" + (away ? ", not connected" : ""));
        AutomationProperties.SetItemStatus(pick, pick.Tag != null ? "Selected" : "");
        pick.Click += (_, _) =>
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { map.PickRange(rangeFrom, (light, group)); return; }
            rangeFrom = (light, group);
            map.Pick(light, group, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        };
        SetDock(used, Dock.Left);
        return new DockPanel { Children = { used, pick }, Margin = new(0, 1, 0, 1) };
    }
}
