// AMB-26 (docs/AMBILIGHT.md): the Light map tab of the Lights page: the lights and their groups, the picture with their areas, and
// what can be done with the selected ones. Everything is a draft until Save.
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FileExplorer.Ambient;

internal sealed class AmbientMapTab : DockPanel
{
    const string Elsewhere = "The light map was changed elsewhere. Discard your changes to see it.";
    const string Successor = "Another light program runs now than the one these changes were made for. Discard them to see its map.";

    readonly Func<AmbientClient> client;
    readonly AmbientMap map = new();
    readonly AmbientMapCanvas canvas;
    readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly StackPanel list = new(), selection = new();
    readonly StackPanel drafts = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    readonly TextBlock message = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    readonly TextBlock chosen = Words("", 13);
    readonly TextBox[] numbers = new TextBox[4];
    readonly Button save, discard, undo, redo, turn, reverse, along, reset, grid, snap, fit;
    readonly Button[] shown;
    readonly Border listCard, selectionCard;
    readonly ScrollViewer side;
    string generation = "";
    string listed = "";
    int rangeFrom;
    bool reading, saving, filling;
    int saves; // an answer that was asked for before a save says nothing about what is there after it
    string refused, unreachable, picture;
    bool elsewhere, successor;
    AmbientEndpoint source; // the light program whose map is shown; a draft stays with it until it is saved or discarded

    internal AmbientMapTab(Func<AmbientClient> client)
    {
        this.client = client;
        canvas = new(map);
        AutomationProperties.SetName(this, "Light map");
        message.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        chosen.FontWeight = FontWeights.SemiBold;

        save = Command("Save", () => _ = SaveAsync(), "Save the light map");
        discard = Command("Discard", () => { refused = null; map.Discard(); _ = ReadAsync(); }, "Discard the changes to the light map");
        drafts.Children.Add(discard); drafts.Children.Add(save);

        shown = [Shown("Selected lights", MapShown.Picked), Shown("Selected groups", MapShown.Groups), Shown("All", MapShown.All)];
        grid = Command("Grid", () => canvas.ShowGrid = !canvas.ShowGrid, "Show a grid");
        snap = Command("Snap", () => map.Snap = !map.Snap, "Move in steps of one percent");
        fit = Command("Whole picture", canvas.Fit, "Show the whole picture");
        undo = Command("Undo", map.Undo, "Undo"); undo.ToolTip = "Undo (Ctrl+Z)";
        redo = Command("Redo", map.Redo, "Redo"); redo.ToolTip = "Redo (Ctrl+Y)";
        var tools = new WrapPanel { Margin = new(0, 0, 0, 8) };
        foreach (var button in shown.Concat([grid, snap, undo, redo, fit])) { button.Margin = new(0, 0, 6, 6); tools.Children.Add(button); }

        turn = Command("Turn", canvas.TurnPicked, "Turn a quarter to the right"); turn.ToolTip = "Turn a quarter to the right (R)";
        reverse = Command("Reverse", map.Reverse, "Reverse the order of the LEDs");
        along = Command("Place along \u25BE", OpenEdges, "Place along an edge");
        reset = Command("As at first", map.Reset, "Put the selected lights back where the program had them");
        BuildSelection();

        (listCard, selectionCard) = (Card(list), Card(selection));
        side = new()
        {
            Width = 252, Margin = new(12, 0, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
            Content = new StackPanel { Children = { listCard, selectionCard } },
        };
        SetDock(message, Dock.Bottom);
        SetDock(side, Dock.Right);
        var left = new DockPanel();
        SetDock(tools, Dock.Top);
        left.Children.Add(tools); left.Children.Add(canvas);
        Children.Add(message); Children.Add(side); Children.Add(left);

        map.Edited += ShowMap;
        canvas.TurnRefused += () => { refused = "Turned, it would not fit into the picture. Make it smaller first."; ShowMessage(); };
        foreach (var button in new[] { grid, snap }) button.Click += (_, _) => ShowMap();
        poll.Tick += (_, _) => { if (Window.GetWindow(this)?.WindowState != WindowState.Minimized) _ = ReadAsync(); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { poll.Start(); _ = ReadAsync(); }
            else { poll.Stop(); canvas.Release(cancel: true); }
        };
        ShowMap();
    }

    /// Save and Discard, for the page's heading; there only while there is a draft.
    internal FrameworkElement Drafts => drafts;
    internal bool Changed => map.Changed;
    internal event Action DraftChanged;
    bool wasChanged;

#if DEBUG
    internal AmbientMap MapForVerification => map;
    internal AmbientMapCanvas CanvasForVerification => canvas;
    internal string MessageForVerification => message.Visibility == Visibility.Visible ? message.Text : null;
    internal Panel ListForVerification => list;
    internal FrameworkElement SideForVerification => side;
    internal FrameworkElement SelectionForVerification => selectionCard;
    internal Button SaveForVerification => save;
    internal Button DiscardForVerification => discard;
    internal TextBox[] NumbersForVerification => numbers;
    internal string GenerationForVerification => generation;
    internal Task ReadForVerification() => ReadAsync();
#endif

    // ---- parts

    static TextBlock Words(string text, double size)
    {
        var words = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        words.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        return words;
    }

    static Border Card(UIElement part)
    {
        var card = new Border { Child = part, Padding = new(10), Margin = new(0, 0, 0, 10) };
        card.SetResourceReference(StyleProperty, "AuxiliaryCard");
        return card;
    }

    static Button Command(string text, Action run, string name)
    {
        var button = new Button { Content = text, MinHeight = 28, Padding = new(10, 3, 10, 3), Margin = new(6, 0, 0, 0) };
        button.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => run();
        return button;
    }

    Button Shown(string text, MapShown what) => Command(text, () => { canvas.Shown = what; ShowMap(); }, "Show: " + text);

    void BuildSelection()
    {
        selection.Children.Add(chosen);
        var fields = new UniformGrid { Columns = 2, Margin = new(0, 6, 0, 6) };
        string[] names = ["Left", "Top", "Width", "Height"];
        for (int i = 0; i < 4; i++)
        {
            var box = numbers[i] = new TextBox { Width = 58, HorizontalAlignment = HorizontalAlignment.Right }.Styled(true);
            AutomationProperties.SetName(box, names[i] + " in percent of the picture");
            box.LostKeyboardFocus += (_, _) => Typed();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Typed(); e.Handled = true; } };
            var label = Words(names[i], 12);
            var row = new DockPanel { Margin = new(i % 2 == 0 ? 0 : 8, 2, 0, 2) };
            SetDock(box, Dock.Right);
            row.Children.Add(box); row.Children.Add(label);
            fields.Children.Add(row);
        }
        selection.Children.Add(fields);
        var commands = new WrapPanel();
        foreach (var button in new[] { turn, reverse, along, reset }) { button.Margin = new(0, 0, 6, 6); commands.Children.Add(button); }
        selection.Children.Add(commands);
    }

    void OpenEdges()
    {
        var menu = new ContextMenu { PlacementTarget = along, Placement = PlacementMode.Bottom };
        foreach (var (text, edge) in new[] { ("Upper edge", MapEdge.Top), ("Right edge", MapEdge.Right), ("Lower edge", MapEdge.Bottom), ("Left edge", MapEdge.Left), ("Columns over the whole height", MapEdge.Columns) })
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => map.Along(edge, depth);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// As deep as the engine looks into the picture for a strip at its edge.
    double depth = 0.1;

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
        ShowMap();
    }

    static string[] Texts(MapArea box) => [.. new[] { box.Left, box.Top, box.Width, box.Height }.Select(v => (v * 100).ToString("0.#", CultureInfo.CurrentCulture))];

    // ---- showing

    void ShowMap()
    {
        filling = true;
        try
        {
            string now = string.Join("|", map.Lights.Select((l, i) => l.Id + l.Enabled + (i < there.Length && there[i]) + string.Join(",", l.Groups.Select(g => g.Name + g.Enabled)))) + string.Join(",", map.Picked.Order()) + map.Led;
            if (now != listed) { listed = now; BuildList(); }
            // a card with nothing in it is not shown
            side.Visibility = map.Lights.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            selectionCard.Visibility = map.Box != null ? Visibility.Visible : Visibility.Collapsed;
            var texts = map.Box is { } box ? Texts(box) : ["", "", "", ""];
            for (int i = 0; i < 4; i++) if (!numbers[i].IsKeyboardFocused) numbers[i].Text = texts[i];
        }
        finally { filling = false; }
        chosen.Text = Chosen();
        reverse.IsEnabled = along.IsEnabled = map.IsOneRow;
        undo.IsEnabled = map.CanUndo; redo.IsEnabled = map.CanRedo;
        grid.Tag = canvas.ShowGrid ? "on" : null; snap.Tag = map.Snap ? "on" : null;
        for (int i = 0; i < shown.Length; i++) shown[i].Tag = canvas.Shown == (MapShown)i ? "on" : null;
        drafts.Visibility = map.Changed ? Visibility.Visible : Visibility.Collapsed;
        save.IsEnabled = !saving && !elsewhere;
        discard.IsEnabled = !saving;
        if (wasChanged != map.Changed) { wasChanged = map.Changed; DraftChanged?.Invoke(); }
        ShowMessage();
    }

    string Chosen()
    {
        if (map.Picked.Count == 0) return "";
        var first = map.Picked.First();
        var light = map.Lights[first.Light];
        if (map.Led >= 0) return map.Led < light.Leds.Length ? $"{light.Name}: {light.Leds[map.Led]}" : $"{light.Name}: LED {map.Led + 1}";
        int leds = map.Areas().Length;
        string many = leds == 1 ? "1 LED" : $"{leds} LEDs";
        return map.Picked.Count > 1 ? $"{map.Picked.Count} selected, {many}" : (first.Group < 0 ? light.Name : light.Groups[first.Group].Name) + ", " + many;
    }

    void ShowMessage()
    {
        string text = refused ?? unreachable ?? (successor ? Successor : elsewhere ? Elsewhere : null) ?? picture;
        message.Text = text ?? "";
        message.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    bool[] there = [];

    void BuildList()
    {
        list.Children.Clear();
        for (int i = 0; i < map.Lights.Count; i++)
        {
            var light = map.Lights[i];
            bool away = i < there.Length && !there[i];
            list.Children.Add(Entry(i, -1, light.Name, light.Enabled, away));
            if (light.Groups.Length > 1)
                for (int g = 0; g < light.Groups.Length; g++) list.Children.Add(Entry(i, g, light.Groups[g].Name, light.Groups[g].Enabled, away));
        }
    }

    /// A light, or a group of its LEDs: a switch for Ambilight, and its name, which selects it.
    FrameworkElement Entry(int light, int group, string name, bool on, bool away)
    {
        var used = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Margin = new(group < 0 ? 0 : 18, 0, 4, 0), ToolTip = on ? "Follows the screen" : "Left alone" };
        AutomationProperties.SetName(used, name + " follows the screen");
        used.Click += (_, _) => map.Enable(light, group, used.IsChecked == true);
        var text = Words(name, 12);
        if (away) text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var pick = new Button { Content = text, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new(8, 4, 8, 4), Tag = map.Picked.Contains((light, group)) ? "on" : null, ToolTip = away ? name + " (not connected)" : name };
        pick.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(pick, name + (away ? ", not connected" : ""));
        pick.Click += (_, _) =>
        {
            if (group < 0 && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { map.PickRange(rangeFrom, light); return; }
            rangeFrom = light;
            map.Pick(light, group, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        };
        if (group >= 0) pick.ContextMenu = NameMenu(light, group, name);
        SetDock(used, Dock.Left);
        return new DockPanel { Children = { used, pick }, Margin = new(0, 1, 0, 1) };
    }

    ContextMenu NameMenu(int light, int group, string name)
    {
        var rename = new MenuItem { Header = "Rename\u2026" };
        rename.Click += (_, _) => { if (PromptDialog.Ask(Window.GetWindow(this), "Rename the group", "Name", name, "Rename", true) is { } next) map.Rename(light, group, next); };
        return new ContextMenu { Items = { rename } };
    }

    // ---- talking to the engine

    /// The state and the picture, when it is another one than the last.
    async Task ReadAsync()
    {
        if (reading || saving) return;
        reading = true;
        try
        {
            int asked = saves;
            var (root, at) = await client().LookAsync(new() { ["command"] = "snapshot", ["preview"] = true, ["preview_generation"] = generation });
            if (asked != saves) return;
            unreachable = root == null ? "The light program is not running." : null;
            if (root != null) Show(root, at);
        }
        catch (InvalidOperationException error) { unreachable = error.Message; }
        finally { reading = false; }
        ShowMap();
    }

    void Show(JsonNode root, AmbientEndpoint at)
    {
        there = [.. (root.At("online") as JsonArray ?? []).Select(o => o is JsonValue v && v.TryGetValue(out bool b) && b)];
        try
        {
            // an equal map of another program says neither that the draft is its own nor that a save has arrived
            successor = map.Changed && source != null && at != source;
            if (!successor)
            {
                elsewhere = !map.Load(root);
                if (!elsewhere) source = at;
            }
            depth = Math.Clamp(root.At("settings").Number("depth", 10) / 100, 0.01, 0.5);
            var colours = (root.At("colors") as JsonArray ?? []).Select(l => ((JsonArray)l).Select(c => Color.FromRgb((byte)c[0], (byte)c[1], (byte)c[2])).ToArray()).ToArray();
            var used = (root.At("effective_regions") as JsonArray ?? []).Select(l => ((JsonArray)l).Select(r => new MapArea((double)r[0], (double)r[1], (double)r[2], (double)r[3])).ToArray()).ToArray();
            canvas.SetLive(colours, used, there);
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException or ArgumentOutOfRangeException or InvalidCastException or NullReferenceException)
        {
            unreachable = "The light map could not be read.";
            return;
        }
        picture = root.Text("preview_error") is { Length: > 0 } why ? char.ToUpper(why[0], CultureInfo.CurrentCulture) + why[1..] + "." : null;
        if (root.Text("preview_png") is { Length: > 0 } png && Decode(png) is { } image) canvas.SetPicture(image);
        if (root.Text("preview_generation") is { Length: > 0 } next) generation = next;
        else canvas.SetPicture(null);
    }

    static BitmapSource Decode(string base64)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(Convert.FromBase64String(base64));
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is FormatException or NotSupportedException or IOException or ArgumentException) { return null; }
    }

    async Task SaveAsync()
    {
        if (saving || !map.Changed) return;
        saving = true; refused = null; saves++;
        ShowMap();
        try { map.Accept(await (source == null ? client() : AmbientClient.For(source)).SaveMapAsync(map.Base, map.Send())); }
        catch (InvalidOperationException error) { refused = error.Message; }
        finally { saving = false; saves++; }
        ShowMap();
        await ReadAsync();
    }
}
