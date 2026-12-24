// AMB-03 to AMB-05 (docs/AMBIENT.md): the light bulb's panel, after OpenRGB-Ambient's intensity mixer (OfficeLightController.h) and tray menu.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

internal sealed class AmbientPanel : Window
{
    const string AllLights = "\0all"; // no light has this id
    internal static readonly int[] PauseMinutes = [1, 5, 15, 30, 60, 180, 360, 720, 1440];

    internal sealed class LevelRow
    {
        internal Grid Root;
        internal TextBlock Name, Value;
        internal Button Mute;
        internal Slider Slider;
        internal int Remembered = 100;
    }

    internal sealed class SwitchRow
    {
        internal DockPanel Root;
        internal TextBlock State;
        internal Button Menu;
    }

    readonly Func<AmbientClient> client;
    readonly Dictionary<string, LevelRow> rows = [];
    readonly Dictionary<string, int> pending = [];
    readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly StackPanel lights = new(), switches = new() { Margin = new(20, 8, 12, 8) };
    readonly ScrollViewer lightsScroll;
    readonly StackPanel body = new();
    readonly TextBlock message = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(20, 4, 20, 12), Visibility = Visibility.Collapsed };
    readonly Button pin;
    bool pinned;
    readonly SwitchRow lightsSwitch, screenSwitch, awakeSwitch;
    string sending, refused, unreachable;
    bool filling, reading;
    int busy, changes; // changes: a state asked for before a change must not be shown after it

    internal FlyoutChrome Chrome { get; }
    internal AmbientState State { get; private set; }
    internal long HiddenAt { get; private set; }
    /// Told every state read, null when the light program is gone.
    internal event Action<AmbientState> Seen;

#if DEBUG
    internal LevelRow RowForVerification(string id) => rows.GetValueOrDefault(id ?? AllLights);
    internal SwitchRow[] SwitchesForVerification => [lightsSwitch, screenSwitch, awakeSwitch];
    internal string MessageForVerification => message.Visibility == Visibility.Visible ? message.Text : null;
    internal bool ControlsShownForVerification => body.Visibility == Visibility.Visible;
    internal Button PinForVerification => pin;
    internal bool PinnedForVerification => pinned;
    internal bool QuietForVerification => busy == 0 && sending == null && pending.Count == 0;
#endif

    internal AmbientPanel(Func<AmbientClient> client, Action openSettings)
    {
        this.client = client;
        Chrome = new FlyoutChrome(this);
        Width = 380;
        SizeToContent = SizeToContent.Height;
        Title = "Pathweft lights";

        var head = new DockPanel { Margin = new(20, 10, 10, 0) };
        pin = IconButton("\uE718", "Keep the lights panel open", "Keep open");
        pin.Click += (_, _) => Pin(!pinned);
        DockPanel.SetDock(pin, Dock.Right);
        head.Children.Add(pin);
        var settings = IconButton("\uE713", "Open the Lights settings", "Settings, Lights");
        settings.Click += (_, _) => { if (!pinned) Hide(); openSettings(); };
        DockPanel.SetDock(settings, Dock.Right);
        head.Children.Add(settings);
        head.Children.Add(Words("Lights", 15));

        var all = NewRow(AllLights, "All lights");
        all.Root.Margin = new(12, 6, 20, 6);
        lightsScroll = new ScrollViewer { Content = lights, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        lightsSwitch = NewSwitch("Lights", LightsMenu);
        screenSwitch = NewSwitch("Warm screen", ScreenMenu);
        awakeSwitch = NewSwitch("Keep awake", AwakeMenu);
        foreach (var part in new UIElement[] { all.Root, Line(lightsScroll), Line(switches) }) body.Children.Add(part);
        message.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        Content = new StackPanel { Children = { head, body, message } };

        poll.Tick += (_, _) => _ = RefreshAsync();
        Deactivated += (_, _) => { if (IsVisible && !pinned) Hide(); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { poll.Start(); _ = RefreshAsync(); }
            else { poll.Stop(); HiddenAt = Environment.TickCount64; }
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Hide(); e.Handled = true; } };
    }

    /// known: the last state read, shown until the panel has asked itself.
    internal void ShowAt(System.Drawing.Rectangle at, AmbientState known)
    {
        refused = unreachable = null;
        State = known;
        ShowState();
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        double room = System.Windows.Forms.Screen.FromRectangle(at).WorkingArea.Height / scale;
        lightsScroll.MaxHeight = Math.Max(120, Math.Min(480, room - 330));
        Chrome.Show(at);
    }

    void Pin(bool on)
    {
        pinned = on;
        var icon = (TextBlock)pin.Content;
        icon.Text = on ? "\uE77A" : "\uE718";
        icon.SetResourceReference(TextBlock.ForegroundProperty, on ? "Accent" : "Palette.E8EEF6");
        pin.ToolTip = on ? "Close with the next click elsewhere" : "Keep open";
        AutomationProperties.SetName(pin, on ? "Let the lights panel close" : "Keep the lights panel open");
    }

    static TextBlock Icon(string glyph, double size)
    {
        var icon = Words(glyph, size);
        icon.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        return icon;
    }

    static TextBlock Words(string text, double size)
    {
        var words = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        words.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        return words;
    }

    static Button IconButton(string glyph, string name, string tip)
    {
        var button = new Button { Content = Icon(glyph, 15), Width = 32, Height = 32, Padding = new(0), ToolTip = tip };
        button.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(button, name);
        return button;
    }

    static Border Line(UIElement child)
    {
        var line = new Border { BorderThickness = new(0, 1, 0, 0), Child = child };
        line.SetResourceReference(Border.BorderBrushProperty, "Flyout.Line");
        return line;
    }

    LevelRow NewRow(string id, string name)
    {
        var row = new LevelRow
        {
            Root = new Grid { Margin = new(12, 4, 20, 4) }, Name = Words(name, 12), Value = Words("", 12), Mute = IconButton("\uEA80", "", null),
            Slider = new Slider { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 1, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center },
        };
        foreach (var width in new[] { new GridLength(36), new GridLength(1, GridUnitType.Star), new GridLength(40) }) row.Root.ColumnDefinitions.Add(new() { Width = width });
        row.Root.RowDefinitions.Add(new() { Height = GridLength.Auto }); row.Root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.Name.Margin = new(6, 0, 0, 2);
        row.Slider.Margin = new(4, 0, 4, 0);
        row.Value.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetRowSpan(row.Mute, 2); Grid.SetColumn(row.Name, 1); Grid.SetColumn(row.Slider, 1); Grid.SetRow(row.Slider, 1);
        Grid.SetColumn(row.Value, 2); Grid.SetRow(row.Value, 1);
        foreach (var part in new UIElement[] { row.Mute, row.Name, row.Slider, row.Value }) row.Root.Children.Add(part);
        row.Slider.ValueChanged += (_, e) =>
        {
            int level = (int)Math.Round(e.NewValue);
            row.Value.Text = level.ToString();
            ((TextBlock)row.Mute.Content).Opacity = level == 0 ? 0.35 : 1;
            row.Mute.ToolTip = level == 0 ? $"Back to {row.Remembered}" : "Turn to 0";
            if (level > 0) row.Remembered = level;
            if (filling) return;
            pending[id] = level;
            _ = SendLevelsAsync();
        };
        row.Slider.PreviewMouseWheel += (_, e) => { row.Slider.Value += e.Delta > 0 ? 2 : -2; e.Handled = true; };
        row.Mute.Click += (_, _) => row.Slider.Value = row.Slider.Value > 0 ? 0 : row.Remembered;
        rows[id] = row;
        Named(row, name);
        return row;
    }

    static void Named(LevelRow row, string name)
    {
        row.Name.Text = name;
        row.Name.ToolTip = name;
        AutomationProperties.SetName(row.Slider, name + " level");
        AutomationProperties.SetName(row.Mute, name + ": to 0 or back");
    }

    SwitchRow NewSwitch(string name, Func<ContextMenu> menu)
    {
        var row = new SwitchRow { Root = new DockPanel { Margin = new(0, 3, 0, 3) }, State = Words("", 12), Menu = new Button { Padding = new(10, 4, 10, 4) } };
        row.Menu.Content = "Change \u25BE";
        row.Menu.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(row.Menu, name + ": change");
        row.Menu.Click += (_, _) =>
        {
            var open = menu();
            open.PlacementTarget = row.Menu;
            open.Placement = PlacementMode.Bottom;
            open.IsOpen = true;
        };
        var caption = Words(name, 12);
        caption.Width = 96;
        row.State.SetResourceReference(TextBlock.ForegroundProperty, "Palette.A8B4C4");
        DockPanel.SetDock(row.Menu, Dock.Right); DockPanel.SetDock(caption, Dock.Left);
        row.Root.Children.Add(row.Menu); row.Root.Children.Add(caption); row.Root.Children.Add(row.State);
        switches.Children.Add(row.Root);
        return row;
    }

    // ---- menus

    static MenuItem Item(string text, Action click, bool? marked = null)
    {
        var item = new MenuItem { Header = text.Replace("_", "__"), IsCheckable = false, IsChecked = marked == true };
        if (click != null) item.Click += (_, _) => click();
        return item;
    }

    internal static string Span(int minutes) => minutes switch
    {
        1 => "For 1 minute", < 60 => $"For {minutes} minutes", 60 => "For 1 hour", < 1440 => $"For {minutes / 60} hours", _ => "For a day",
    };

    void AddPause(ItemsControl menu, string what, bool off, string on)
    {
        if (off) { menu.Items.Add(Item(on, () => Run(c => c.PauseAsync(what, "enable")))); return; }
        menu.Items.Add(Item("Turn off until turned on again", () => Run(c => c.PauseAsync(what, "forever"))));
        menu.Items.Add(Item("Turn off until sunrise", () => Run(c => c.PauseAsync(what, "sunrise"))));
        var spans = Item("Turn off for a time", null);
        foreach (int minutes in PauseMinutes) spans.Items.Add(Item(Span(minutes), () => Run(c => c.PauseAsync(what, "duration", minutes))));
        menu.Items.Add(spans);
    }

    internal ContextMenu LightsMenu()
    {
        var menu = new ContextMenu();
        if (State == null) return menu;
        if (!State.Settings.Yes("enabled", true)) menu.Items.Add(Item("Turn on", () => Run(c => c.SaveOutputAsync("enabled", true))));
        else AddPause(menu, "lighting", State.Screen.Lights.Active, "Turn on");
        return menu;
    }

    internal ContextMenu ScreenMenu()
    {
        var menu = new ContextMenu();
        if (State?.Screen is not { } screen) return menu;
        if (!screen.Managed) { menu.Items.Add(Item("Use it", () => Run(c => c.ManageScreenAsync(true)))); return menu; }
        AddPause(menu, "screen", screen.Pause.Active, "Turn on");
        menu.Items.Add(new Separator());
        foreach (var (text, name, delta) in new[] { ("Warmer", "temperature_offset", -100.0), ("Cooler", "temperature_offset", 100.0), ("Brighter", "brightness_offset", 0.05), ("Dimmer", "brightness_offset", -0.05) })
        {
            var item = Item(text, () => Run(c => c.OffsetAsync(name, delta)));
            item.StaysOpenOnClick = true; // several steps in a row
            menu.Items.Add(item);
        }
        var back = Item("Back to the schedule", () => Run(c => c.ScreenAsync("offset_reset")));
        back.IsEnabled = screen.Adjusted;
        menu.Items.Add(back);
        return menu;
    }

    internal ContextMenu AwakeMenu()
    {
        var menu = new ContextMenu();
        if (State?.Awake is not { } awake) return menu;
        menu.Items.Add(Item("Automatic (a program is maximised or fullscreen)", () => Run(c => c.AwakeAsync("automatic")), awake.Mode == "automatic"));
        if (awake.Intervals.Length > 0)
        {
            var spans = Item("For a time", null, awake.Mode == "interval");
            foreach (var span in awake.Intervals)
                spans.Items.Add(Item(span.Label, () => Run(c => c.AwakeAsync("interval", span.Seconds)), awake.Mode == "interval" && awake.Seconds == span.Seconds));
            menu.Items.Add(spans);
        }
        menu.Items.Add(Item("Always", () => Run(c => c.AwakeAsync("indefinite")), awake.Mode == "indefinite"));
        menu.Items.Add(Item("Off (Windows' power plan decides)", () => Run(c => c.AwakeAsync("off")), awake.Mode == "off"));
        menu.Items.Add(new Separator());
        var screen = Item("Keep the screen on too", () => Run(c => c.KeepDisplayAsync(!awake.KeepDisplay)), awake.KeepDisplay || awake.Mode == "automatic");
        screen.IsEnabled = awake.Mode is not ("automatic" or "off");
        menu.Items.Add(screen);
        return menu;
    }

    // ---- talking to the light program

    void Run(Func<AmbientClient, Task> change) => _ = RunAsync(change);

    internal async Task RunAsync(Func<AmbientClient, Task> change)
    {
        busy++; changes++;
        try { await change(client()); refused = null; }
        catch (InvalidOperationException error) { refused = error.Message; }
        finally { busy--; changes++; }
        await RefreshAsync();
    }

    /// One request at a time, each with the newest level of its light.
    async Task SendLevelsAsync()
    {
        if (sending != null) return;
        while (pending.Count > 0)
        {
            var (id, level) = pending.First();
            pending.Remove(id);
            sending = id; changes++;
            AmbientLevels now = null;
            try { now = await client().LevelAsync(id == AllLights ? null : id, level); refused = null; }
            catch (InvalidOperationException error) { refused = error.Message; pending.Clear(); }
            finally { sending = null; changes++; }
            if (State == null || (now ?? State.Levels) is not { } levels) continue;
            State = State with { Levels = levels };
            ShowState();
        }
        // after a refusal the slider is back at the last known level; the next state says what is true
        await RefreshAsync();
    }

    internal async Task RefreshAsync()
    {
        if (reading) return;
        reading = true;
        int asked = changes;
        try
        {
            var state = await client().StateAsync();
            if (asked != changes || busy > 0 || sending != null) return;
            State = state; unreachable = null;
        }
        catch (InvalidOperationException error) { unreachable = error.Message; }
        finally { reading = false; }
        ShowState();
        if (unreachable == null) Seen?.Invoke(State);
    }

    void ShowState()
    {
        body.Visibility = State == null ? Visibility.Collapsed : Visibility.Visible;
        if (State != null)
        {
            SetLevel(AllLights, State.Levels.All);
            var ids = State.Levels.Lights.Select(l => l.Id).ToHashSet();
            foreach (string gone in rows.Keys.Where(k => k != AllLights && !ids.Contains(k)).ToArray()) { lights.Children.Remove(rows[gone].Root); rows.Remove(gone); }
            foreach (var light in State.Levels.Lights)
            {
                if (!rows.TryGetValue(light.Id, out var row)) lights.Children.Add((row = NewRow(light.Id, light.Name)).Root);
                else if (row.Name.Text != light.Name) Named(row, light.Name);
                row.Root.Visibility = light.Online ? Visibility.Visible : Visibility.Collapsed;
                SetLevel(light.Id, light.Level);
            }
            ((UIElement)lightsScroll.Parent).Visibility = State.Levels.Lights.Any(l => l.Online) ? Visibility.Visible : Visibility.Collapsed;
            lightsSwitch.State.Text = State.LightsSay;
            screenSwitch.State.Text = State.Screen.Say;
            awakeSwitch.State.Text = State.Awake.Say;
        }
        string text = refused ?? unreachable ?? (State == null ? "The light program is not running." : new[] { State.Screen.Error, State.Awake.Error }.FirstOrDefault(e => !string.IsNullOrEmpty(e)));
        message.Text = text ?? "";
        message.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void SetLevel(string id, double level)
    {
        var row = rows[id];
        if (pending.ContainsKey(id) || sending == id || row.Slider.IsMouseCaptureWithin) return;
        filling = true;
        try { row.Slider.Value = level; row.Value.Text = Math.Round(level).ToString(); }
        finally { filling = false; }
    }
}
