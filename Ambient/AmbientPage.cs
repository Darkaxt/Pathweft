// AMB-02 to AMB-05 (docs/AMBIENT.md): the light bulb's page in the main window, after OpenRGB-Ambient's intensity mixer (OfficeLightController.h) and tray menu.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientPage : Border
{
    const string AllLights = "\0all"; // no light has this id
    internal static readonly int[] PauseMinutes = [1, 5, 15, 30, 60, 180, 360, 720, 1440];
    internal static readonly (string Label, string Name, double Delta)[] ScreenSteps =
        [("Warmer", "temperature_offset", -100), ("Cooler", "temperature_offset", 100), ("Brighter", "brightness_offset", 0.05), ("Dimmer", "brightness_offset", -0.05)];

    internal sealed class LevelRow
    {
        internal Grid Root;
        internal TextBlock Name, Sign, Leds;
        internal CheckBox Follows;
        internal Button Map;
        internal TextBox Value;
        internal Button Mute;
        internal Slider Slider;
        internal int Remembered = 100;
    }

    internal sealed class SwitchRow
    {
        internal DockPanel Root;
        internal TextBlock State;
        internal CheckBox Turn;
        internal Button Menu;
    }

    readonly Func<AmbientClient> client;
    readonly Dictionary<string, LevelRow> rows = [];
    readonly Dictionary<string, (int Level, AmbientEndpoint At)> pending = []; // each for the light program that was shown when it was chosen
    static readonly TimeSpan Usual = TimeSpan.FromSeconds(1), Quick = TimeSpan.FromMilliseconds(100);
    readonly DispatcherTimer poll = new() { Interval = Usual };
    readonly StackPanel switches = new();
    readonly UniformGrid lights = new(), away = new(); // those that are connected, with a slider, and the others
    readonly TextBlock gone = Words("Not connected", 11.5); // over the others
    readonly DockPanel head = new() { MinHeight = 34 };
    readonly AmbientDrafts drafts = AmbientDrafts.Shared;
    readonly AmbientDraftBar bar = new(screen: false, asks: false);
    readonly TextBlock message = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 0), Visibility = Visibility.Collapsed };
    readonly SwitchRow lightsSwitch, screenSwitch, awakeSwitch;
    readonly Button start = new() { Content = AmbientEnd.Start, HorizontalAlignment = HorizontalAlignment.Left, MinHeight = 28, Padding = new(10, 3, 10, 3), Margin = new(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    string sending, refused, unreachable, missing; // missing: why no light program answers
    bool filling, reading, readAgain;
    Task read = Task.CompletedTask;
    int busy, changes; // changes: a state asked for before a change must not be shown after it

    internal AmbientState State { get; private set; }
    /// Room for the window's own buttons, which lie over the page's upper right corner.
    internal double CaptionInset { set => head.Margin = new(0, 0, Math.Max(0, value), 8); }
    /// Told every state read, null when the light program is gone.
    internal event Action<AmbientState> Seen;

#if DEBUG
    internal LevelRow RowForVerification(string id) => rows.GetValueOrDefault(id ?? AllLights);
    internal SwitchRow[] SwitchesForVerification => [lightsSwitch, screenSwitch, awakeSwitch];
    internal AmbientDraftBar BarForVerification => bar;
    internal string MessageForVerification => message.Visibility == Visibility.Visible ? message.Text : null;
    internal Button StartForVerification => start;
    internal bool ControlsShownForVerification => body.Visibility == Visibility.Visible;
    internal bool QuietForVerification => busy == 0 && sending == null && pending.Count == 0;
#endif

    internal AmbientPage(Func<AmbientClient> client, Action openSettings, Action openHelp)
    {
        this.client = client;
        SetResourceReference(StyleProperty, "StatCard");
        Padding = new(16, 12, 16, 14);
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(this, "Lights");

        var settings = new Button { Content = "Settings", VerticalAlignment = VerticalAlignment.Center };
        settings.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(settings, "Open the Lights settings");
        settings.Click += (_, _) => openSettings();
        var help = IconButton("\uE897", "Help about the lights", "What the lights follow, and how the pages work");
        help.Click += (_, _) => openHelp();
        help.Margin = new(6, 0, 0, 0);
        foreach (var button in new[] { help, settings }) { DockPanel.SetDock(button, Dock.Right); head.Children.Add(button); }
        DockPanel.SetDock(bar, Dock.Right);
        head.Children.Add(bar);
        title = Words("Lights", 18);
        title.FontWeight = FontWeights.SemiBold;
        head.Children.Add(title);

        var all = NewRow(AllLights, "All lights");
        lightsSwitch = NewSwitch("Lights", LightsMenu, TurnLights);
        screenSwitch = NewSwitch("Warm screen", ScreenMenu, TurnScreen);
        awakeSwitch = NewSwitch("Keep awake", AwakeMenu);
        var scroll = BuildFront(Card("Brightness", all.Root, lights, gone, away), BuildState());
        message.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        start.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(start, AmbientEnd.Start);
        start.Tag = "on"; // there is nothing else to do then
        start.Click += (_, _) => _ = TurnAsync(true);
        DockPanel.SetDock(head, Dock.Top); DockPanel.SetDock(bar.Reason, Dock.Top);
        Child = new DockPanel { Children = { head, bar.Reason, host } };
        BuildTabs(scroll);
        Loaded += (_, _) => { drafts.Edited -= Drafted; drafts.Edited += Drafted; };
        Unloaded += (_, _) => drafts.Edited -= Drafted;

        poll.Tick += (_, _) => { if (!reading && Window.GetWindow(this)?.WindowState != WindowState.Minimized) _ = RefreshAsync(); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { poll.Start(); _ = RefreshAsync(); }
            else poll.Stop();
        };
    }

    /// known: the last state read, shown until the page has asked itself.
    internal void Open(AmbientState known)
    {
        refused = unreachable = null;
        State = known;
        if (known == null && tab != AmbientTab.Map) Select(AmbientTab.Lights);
        ShowState();
    }

    static Border Card(string heading, params UIElement[] parts)
    {
        var stack = new StackPanel { Children = { HeadingOf(heading) } };
        foreach (var part in parts) stack.Children.Add(part);
        return Card(stack);
    }

    static TextBlock HeadingOf(string text)
    {
        var words = new TextBlock { Text = text };
        words.SetResourceReference(StyleProperty, "AuxiliaryHeading");
        return words;
    }

    static Border Card(UIElement stack)
    {
        var card = new Border { Child = stack, VerticalAlignment = VerticalAlignment.Top };
        card.SetResourceReference(StyleProperty, "AuxiliaryCard");
        return card;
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

    LevelRow NewRow(string id, string name)
    {
        var row = new LevelRow
        {
            Root = new Grid { Margin = new(-6, 4, 0, 4) }, Name = Words(name, 12),
            Value = new TextBox { Width = 54, Margin = new(6, 0, 0, 0), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }.Styled(true),
            Mute = IconButton("\uEA80", "", null),
            Slider = new Slider { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 1, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center },
        };
        foreach (var width in new[] { new GridLength(36), new GridLength(1, GridUnitType.Star), GridLength.Auto }) row.Root.ColumnDefinitions.Add(new() { Width = width });
        row.Root.RowDefinitions.Add(new() { Height = GridLength.Auto }); row.Root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.Name.Margin = new(6, 0, 0, 2);
        row.Sign = Icon("", 13);
        row.Sign.Margin = new(6, 0, 0, 2);
        row.Sign.Visibility = Visibility.Collapsed;
        var named = new DockPanel();
        if (id != AllLights) Following(row, id, named);
        named.Children.Add(row.Sign); named.Children.Add(row.Name);
        row.Slider.Margin = new(4, 0, 4, 0);
        Grid.SetRowSpan(row.Mute, 2); Grid.SetColumn(named, 1); Grid.SetColumn(row.Slider, 1); Grid.SetRow(row.Slider, 1);
        Grid.SetColumn(row.Value, 2); Grid.SetRow(row.Value, 1);
        foreach (var part in new UIElement[] { row.Mute, named, row.Slider, row.Value }) row.Root.Children.Add(part);
        row.Slider.ValueChanged += (_, e) =>
        {
            int level = (int)Math.Round(e.NewValue);
            if (!row.Value.IsKeyboardFocused || !filling) row.Value.Text = level + "%";
            ((TextBlock)row.Mute.Content).Text = level == 0 ? "\uE711" : "\uEA80"; // a cross while it is dark
            row.Mute.ToolTip = level == 0 ? $"Back to {row.Remembered}%" : "Turn to 0";
            if (level > 0) row.Remembered = level;
            if (filling) return;
            pending[id] = (level, State?.At);
            _ = SendLevelsAsync();
        };
        void Typed()
        {
            if (filling) return;
            string text = row.Value.Text.Trim();
            int current = (int)Math.Round(row.Slider.Value);
            if (text != current + "%" && AmbientSettings.Amount(text) is { } typed)
                row.Slider.Value = Math.Clamp(Math.Round(typed), 0, 100);
            row.Value.Text = (int)Math.Round(row.Slider.Value) + "%";
        }
        row.Value.LostKeyboardFocus += (_, _) => Typed();
        row.Value.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Typed(); e.Handled = true; }
            else if (e.Key == Key.Escape) { row.Value.Text = (int)Math.Round(row.Slider.Value) + "%"; e.Handled = true; }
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
        AutomationProperties.SetName(row.Value, name + " level: value");
        AutomationProperties.SetName(row.Mute, name + ": to 0 or back");
        if (row.Map == null) return;
        AutomationProperties.SetName(row.Follows, name + " follows the screen");
        AutomationProperties.SetName(row.Map, name + ": show on the light map");
    }

    SwitchRow NewSwitch(string name, Func<ContextMenu> menu, Action<bool> turn = null)
    {
        var row = new SwitchRow { Root = new DockPanel { Margin = new(0, 1, 0, 1) }, State = Words("", 12), Menu = new Button { Padding = new(8, 4, 8, 4) } };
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
        row.State.SetResourceReference(TextBlock.ForegroundProperty, "Palette.B4BFCE");
        DockPanel.SetDock(row.Menu, Dock.Right); DockPanel.SetDock(caption, Dock.Left);
        row.Root.Children.Add(row.Menu);
        if (turn != null)
        {
            row.Turn = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 4, 0) };
            AutomationProperties.SetName(row.Turn, name);
            row.Turn.Click += (_, _) => turn(row.Turn.IsChecked == true);
            DockPanel.SetDock(row.Turn, Dock.Right);
            row.Root.Children.Add(row.Turn);
        }
        row.Root.Children.Add(caption); row.Root.Children.Add(row.State);
        switches.Children.Add(row.Root);
        return row;
    }

    static void ShowSwitch(SwitchRow row, string say, bool on = false)
    {
        row.State.Text = say;
        row.State.ToolTip = say;
        if (row.Turn == null) return;
        row.Turn.IsChecked = on;
        row.Turn.ToolTip = on ? "Turn off until turned on again" : "Turn on";
    }

    /// The menu's own requests: off is until it is turned on again.
    void TurnLights(bool on)
    {
        if (State is not { } now) return;
        _ = RunAsync(async c =>
        {
            if (!on || now.Screen.Lights.Active) await c.PauseAsync("lighting", on ? "enable" : "forever");
            if (on && !now.Settings.Yes("enabled", true)) await c.SaveOutputAsync("enabled", true);
        }, now.At);
    }

    void TurnScreen(bool on)
    {
        if (State is { } now) _ = RunAsync(c => on ? now.Screen.Managed ? c.PauseAsync("screen", "enable") : AmbientControls.WarmAsync(c) : c.PauseAsync("screen", "forever"), now.At);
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

    /// AMB-48: while it is off, another time can be chosen without turning it on in between.
    void AddPause(ItemsControl menu, string what, AmbientPause pause)
    {
        var at = State.At;
        void Run(Func<AmbientClient, Task> change) => _ = RunAsync(change, at);
        if (pause.Active) { menu.Items.Add(Item("Turn on", () => Run(c => c.PauseAsync(what, "enable")))); menu.Items.Add(new Separator()); }
        menu.Items.Add(Item("Turn off until turned on again", () => Run(c => c.PauseAsync(what, "forever")), pause is { Active: true, Until: null, Sunrise: false }));
        menu.Items.Add(Item("Turn off until sunrise", () => Run(c => c.PauseAsync(what, "sunrise")), pause.Sunrise));
        var spans = Item("Turn off for a time", null);
        foreach (int minutes in PauseMinutes) spans.Items.Add(Item(Span(minutes), () => Run(c => c.PauseAsync(what, "duration", minutes))));
        menu.Items.Add(spans);
    }

    internal ContextMenu LightsMenu()
    {
        var menu = new ContextMenu();
        if (State == null) return menu;
        var at = State.At;
        void Run(Func<AmbientClient, Task> change) => _ = RunAsync(change, at);
        if (!State.Settings.Yes("enabled", true)) menu.Items.Add(Item("Turn on", () => Run(c => c.SaveOutputAsync("enabled", true))));
        else AddPause(menu, "lighting", State.Screen.Lights);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(AmbientEnd.End, () => _ = TurnAsync(false)));
        return menu;
    }

    internal ContextMenu ScreenMenu()
    {
        var menu = new ContextMenu();
        if (State?.Screen is not { } screen) return menu;
        var at = State.At;
        void Run(Func<AmbientClient, Task> change) => _ = RunAsync(change, at);
        if (!screen.Managed) { menu.Items.Add(Item("Use it", () => Run(AmbientControls.WarmAsync))); return menu; }
        AddPause(menu, "screen", screen.Pause);
        menu.Items.Add(new Separator());
        foreach (var (text, name, delta) in ScreenSteps)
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

    /// The pauses alone, for the Day and night tab, where the steps are buttons.
    ContextMenu ScreenPauses()
    {
        var menu = new ContextMenu();
        if (State?.Screen is { Managed: true } screen) AddPause(menu, "screen", screen.Pause);
        return menu;
    }

    internal ContextMenu AwakeMenu()
    {
        var menu = new ContextMenu();
        if (State?.Awake is not { } awake) return menu;
        var at = State.At;
        void Run(Func<AmbientClient, Task> change) => _ = RunAsync(change, at);
        menu.Items.Add(Item("Automatic (a program is maximised or fullscreen)", () => Run(c => c.AwakeAsync("automatic")), awake.Mode == "automatic"));
        if (awake.Intervals.Length > 0)
        {
            var spans = Item("For a time", null, awake.Mode == "interval");
            foreach (var span in awake.Intervals)
                spans.Items.Add(Item(span.Label, () => Run(c => c.AwakeAsync("interval", span.Seconds)), awake.Mode == "interval" && awake.Seconds == span.Seconds));
            menu.Items.Add(spans);
        }
        menu.Items.Add(Item("Until a time or a date\u2026", () => AskAwake(at), awake.Mode == "expiration"));
        menu.Items.Add(Item("Always", () => Run(c => c.AwakeAsync("indefinite")), awake.Mode == "indefinite"));
        menu.Items.Add(Item("Off (Windows' power plan decides)", () => Run(c => c.AwakeAsync("off")), awake.Mode == "off"));
        menu.Items.Add(new Separator());
        var screen = Item("Keep the screen on too", () => Run(c => c.KeepDisplayAsync(!awake.KeepDisplay)), awake.KeepDisplay || awake.Mode == "automatic");
        screen.IsEnabled = awake.Mode is not ("automatic" or "off");
        menu.Items.Add(screen);
        return menu;
    }

    // ---- talking to the light program

    AmbientClient To(AmbientEndpoint at) => at == null ? client() : AmbientClient.For(at);

    /// at: the light program that was shown when it was chosen.
    async Task RunAsync(Func<AmbientClient, Task> change, AmbientEndpoint at)
    {
        busy++; changes++;
        try { await change(To(at)); refused = null; }
        catch (InvalidOperationException error) { refused = error.Message; }
        finally { busy--; changes++; }
        await RefreshAsync();
    }

    /// AMB-53: the end of the lights, and the beginning after it.
    async Task TurnAsync(bool begin)
    {
        busy++; changes++;
        start.IsEnabled = false;
        try { await (begin ? AmbientEnd.StartAsync() : AmbientEnd.EndAsync()); refused = null; }
        catch (InvalidOperationException error) { refused = error.Message; }
        finally { busy--; changes++; start.IsEnabled = true; }
        await RefreshAsync();
    }

    /// One request at a time, each with the newest level of its light.
    async Task SendLevelsAsync()
    {
        if (sending != null) return;
        while (pending.Count > 0)
        {
            var (id, (level, at)) = pending.First();
            pending.Remove(id);
            sending = id; changes++;
            AmbientLevels now = null;
            try { now = await To(at).LevelAsync(id == AllLights ? null : id, level); refused = null; }
            catch (InvalidOperationException error) { refused = error.Message; foreach (string lost in pending.Where(p => p.Value.At == at).Select(p => p.Key).ToArray()) pending.Remove(lost); }
            finally { sending = null; changes++; }
            if (State == null || at != State.At || (now ?? State.Levels) is not { } levels) continue;
            State = State with { Levels = levels };
            ShowState();
        }
        // after a refusal the slider is back at the last known level; the next state says what is true
        await RefreshAsync();
    }

    /// An answer that is on its way may be older than what was just changed: then it is asked for once more, and this ends after that.
    internal Task RefreshAsync()
    {
        if (reading) { readAgain = true; return read; }
        reading = true;
        return read = ReadAsync();
    }

    async Task ReadAsync()
    {
        try { do { readAgain = false; await ReadOnceAsync(); } while (readAgain); }
        finally { reading = false; }
    }

    async Task ReadOnceAsync()
    {
        int asked = changes, saved = drafts.Saves;
        try
        {
            var state = await client().StateAsync();
            if (asked != changes || busy > 0 || sending != null) return;
            State = state; unreachable = missing = null;
            if (state == null) { drafts.Lost(); missing = AmbientPlace.Missing(); }
            else if (saved == drafts.Saves && !drafts.Saving) drafts.Load(state);
        }
        catch (InvalidOperationException error) { unreachable = error.Message; drafts.Lost(); }
        ShowState();
        if (unreachable == null) Seen?.Invoke(State);
    }

    /// The switches and cards show the draft too.
    void Drafted()
    {
        ShowCards();
        ShowFollowing();
        DevicesTab?.Show(State);
    }

    void ShowState()
    {
        body.Visibility = State == null ? Visibility.Collapsed : Visibility.Visible;
        start.Visibility = State == null && AmbientEnd.Is ? Visibility.Visible : Visibility.Collapsed;
        poll.Interval = State?.Screen.Preview == true && tab == AmbientTab.Day ? Quick : Usual; // AMB-57: the numbers run with the day
        if (State != null)
        {
            SetLevel(AllLights, State.Levels.All);
            var ids = State.Levels.Lights.Select(l => l.Id).ToHashSet();
            foreach (string gone in rows.Keys.Where(k => k != AllLights && !ids.Contains(k)).ToArray()) { (rows[gone].Root.Parent as Panel)?.Children.Remove(rows[gone].Root); rows.Remove(gone); }
            foreach (var light in State.Levels.Lights)
            {
                if (!rows.TryGetValue(light.Id, out var row)) row = NewRow(light.Id, light.Name);
                else if (row.Name.Text != light.Name) Named(row, light.Name);
                var (glyph, kind) = AmbientDevicesTab.Sign(light, State.Device(light.Id));
                (row.Sign.Text, row.Sign.ToolTip, row.Sign.Visibility) = (glyph, kind, Visibility.Visible);
                Place(row, light.Online);
                SetLevel(light.Id, light.Level);
            }
            ShowFollowing();
            FitLevels();
            values.Know(State);
            ShowSwitch(lightsSwitch, State.LightsSay, !State.Screen.Lights.Active && State.Settings.Yes("enabled", true));
            ShowSwitch(screenSwitch, State.Screen.Say, State.Screen is { Managed: true, Pause.Active: false });
            ShowSwitch(awakeSwitch, State.AwakeSay);
            ShowDoing();
        }
        // the light program has gone: the first tab says so; a draft of the map stays where it is
        else if (IsVisible && tab != AmbientTab.Lights && !(tab == AmbientTab.Map && drafts.LightsChanged)) Select(AmbientTab.Lights);
        ShowCards();
        DevicesTab?.Show(State);
        DayTab?.Show(State);
        string text = refused ?? unreachable ?? (State == null ? missing ?? AmbientClient.NotRunning : new[] { State.Screen.Error, State.Awake.Error }.FirstOrDefault(e => !string.IsNullOrEmpty(e)));
        message.Text = text ?? "";
        message.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void SetLevel(string id, double level)
    {
        var row = rows[id];
        if (pending.ContainsKey(id) || sending == id || row.Slider.IsMouseCaptureWithin) return;
        filling = true;
        try { row.Slider.Value = level; if (!row.Value.IsKeyboardFocused) row.Value.Text = Math.Round(level) + "%"; }
        finally { filling = false; }
    }
}
