// AMB-02 to AMB-05 (docs/AMBIENT.md): the light bulb's page in the main window, after OpenRGB-Ambient's intensity mixer (OfficeLightController.h) and tray menu.
using System.Text.Json.Nodes;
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
    internal static int[] PauseMinutes => AmbientMenus.PauseMinutes;
    internal static (string Label, string Name, double Delta)[] ScreenSteps => AmbientMenus.ScreenSteps;

    internal sealed class LevelRow
    {
        internal Grid Root;
        internal TextBlock Name, Sign, Leds, Parts;
        internal CheckBox Follows;
        internal Button Map, Unfold; // Unfold: in the place of Leds where the light has several groups
        internal StackPanel Groups;
        internal bool Open;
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
    readonly AmbientPairs lights = new(), away = new(); // those that are connected, with a slider, and the others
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
            Root = new Grid { Margin = new(-6, 3, 0, 3) }, Name = AmbientSettings.Wrapped(Words(name, 12)),
            Value = new TextBox { Width = 54, Margin = new(6, 0, 0, 0), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }.Styled(true),
            Mute = IconButton("\uEA80", "", null),
            Slider = new Slider { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 1, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center },
        };
        foreach (var width in new[] { new GridLength(36), new GridLength(1, GridUnitType.Star), GridLength.Auto }) row.Root.ColumnDefinitions.Add(new() { Width = width });
        for (int i = 0; i < 3; i++) row.Root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.Name.Margin = new(6, 0, 0, 2);
        row.Sign = Icon("", 13);
        row.Sign.Margin = new(6, 0, 0, 2);
        row.Sign.Visibility = Visibility.Collapsed;
        var named = new DockPanel();
        if (id != AllLights) Following(row, id, named);
        named.Children.Add(row.Sign);
        if (row.Leds == null) named.Children.Add(row.Name);
        else
        {
            row.Name.Margin = new(6, 0, 0, 0);
            named.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { row.Name, row.Leds, row.Unfold } }); // below each other: the name has the room
        }
        row.Slider.Margin = new(4, 0, 4, 0);
        FrameworkElement scale = row.Slider;
        row.Root.Children.Add(row.Mute);
        if (id == AllLights) // its name is short: on one line with the slider
        {
            row.Name.Margin = new(6, 0, 8, 0);
            row.Root.Children.Add(scale = new DockPanel { Children = { named, row.Slider } });
        }
        else
        {
            Grid.SetColumn(named, 1); Grid.SetColumnSpan(named, 2);
            row.Root.Children.Add(named);
            row.Root.Children.Add(scale);
        }
        Grid.SetRowSpan(row.Mute, 2); Grid.SetColumn(scale, 1); Grid.SetRow(scale, 1);
        Grid.SetColumn(row.Value, 2); Grid.SetRow(row.Value, 1);
        row.Root.Children.Add(row.Value);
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
        var row = new SwitchRow { Root = new DockPanel { Margin = new(0, 1, 0, 1) }, State = AmbientSettings.Wrapped(Words("", 12)), Menu = new Button { Padding = new(8, 4, 8, 4) } };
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

    internal static string Span(int minutes) => AmbientMenus.Span(minutes);

    internal ContextMenu LightsMenu()
    {
        var at = State?.At;
        return AmbientMenus.Wpf(AmbientMenus.Lights(State, change => _ = RunAsync(change, at), () => _ = TurnAsync(false)));
    }

    internal ContextMenu ScreenMenu()
    {
        var at = State?.At;
        return AmbientMenus.Wpf(AmbientMenus.Screen(State, change => _ = RunAsync(change, at)));
    }

    /// The pauses alone, for the Day and night tab, where the steps are buttons.
    ContextMenu ScreenPauses()
    {
        var at = State?.At;
        return AmbientMenus.Wpf(AmbientMenus.ScreenPauses(State, change => _ = RunAsync(change, at)));
    }

    internal ContextMenu AwakeMenu()
    {
        var at = State?.At;
        return AmbientMenus.Wpf(AmbientMenus.Awake(State, change => _ = RunAsync(change, at), () => AskAwake(at)));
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
            var map = (State.Layout as JsonArray ?? []).Select(l => l.Text("id")).ToList();
            var (connected, others) = (0, 0);
            foreach (var light in State.Levels.Lights.OrderBy(l => map.IndexOf(l.Id) is >= 0 and var at ? at : int.MaxValue))
            {
                if (!rows.TryGetValue(light.Id, out var row)) row = NewRow(light.Id, light.Name);
                else if (row.Name.Text != light.Name) Named(row, light.Name);
                var (glyph, kind) = AmbientDevicesTab.Sign(light, State.Device(light.Id));
                (row.Sign.Text, row.Sign.ToolTip, row.Sign.Visibility) = (glyph, kind, Visibility.Visible);
                bool there = !State.Away(light);
                Place(row, there, there ? connected++ : others++);
                SetLevel(light.Id, light.Level);
            }
            ShowFollowing();
            gone.Visibility = away.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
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
