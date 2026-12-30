// AMB-06 to AMB-08 (docs/AMBIENT.md), AMB-52 (docs/AMBILIGHT-PARITY.md, "Drafts"): Settings, Lights, the part of the light program. The
// values of the output and of the warm screen are drafts until Save; switches, night levels and keep awake count at once.
using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FileExplorer.Ambient;

/// Which sections a copy of the rows shows: all in Settings, two on the Day and night tab.
[Flags]
internal enum AmbientParts { Output = 1, Night = 2, Screen = 4, Awake = 8, All = 15 }

internal sealed partial class AmbientSettings : ContentControl
{
    readonly StackPanel[] parts;
    readonly AmbientParts show;
    readonly bool apart;
    internal sealed record Choice(string Id, string Name);

    internal static readonly Choice[] Strategies =
    [
        new("mapped", "Average of the light's own area"), new("fixed", "Band of a fixed depth"), new("adaptive", "Band that fits the picture"),
        new("percentile", "Bright parts"), new("dominant", "Main colour"),
    ];
    internal static readonly Choice[] Standby =
    [
        new("hold", "Keep the last colours"), new("fade", "Fade out"), new("dim", "Dim glow"), new("pulse", "Pulse"),
        new("rotate", "Turning colours"), new("aurora", "Aurora"), new("ember", "Ember"), new("off", "Off"),
    ];
    static readonly Choice[] Modes =
    [
        new("automatic", "While a program fills the screen"), new("indefinite", "Always"), new("expiration", "Until a time or a date…"), new("off", "Off"),
    ];

    readonly StackPanel page = new();
    readonly AmbientDrafts drafts = AmbientDrafts.Shared;
    readonly AmbientDraftBar lightsBar = new(screen: false, asks: true), screenBar = new(screen: true, asks: true);
    readonly WrapPanel notes = new() { Margin = new(0, 6, 0, 6), Visibility = Visibility.Collapsed };
    readonly StackPanel output = new(), night = new(), nightRows = new(), screen = new(), screenOptions = new(), awake = new();
    readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Dictionary<string, DispatcherTimer> later = [];
    readonly HashSet<string> sending = [];
    readonly List<(string Key, Action<AmbientState> Show)> bindings = [];
    readonly Dictionary<string, FrameworkElement> controls = [];
    string[] nightIds = [];
    string problem;
    bool filling, reading, readAgain, asking;
    Task refresh = Task.CompletedTask;
    Thermals.LampDeviceInfo[] lampsOn = [];
    int changes;

    AmbientState read;
    /// As the light program told it, with the drafts over it.
    internal AmbientState State => drafts.Over(read);

#if DEBUG
    internal AmbientDraftBar LightsBarForVerification => lightsBar;
    internal AmbientDraftBar ScreenBarForVerification => screenBar;
    internal T ControlForVerification<T>(string key) where T : FrameworkElement => controls.GetValueOrDefault(key) as T;
    internal string[] NotesForVerification => notes.Children.OfType<FrameworkElement>().Select(n => AutomationProperties.GetName(n) is { Length: > 0 } s ? s : ((n as Border)?.Child as TextBlock)?.Text ?? "").ToArray();
    internal bool QuietForVerification => later.Count == 0 && sending.Count == 0;
#endif

    /// apart: the rows are handed out by Take, and this control holds only what is to be said about them.
    internal AmbientSettings(AmbientParts show = AmbientParts.All, bool apart = false)
    {
        (this.show, this.apart) = (show, apart);
        parts = [.. new[] { (AmbientParts.Output, output), (AmbientParts.Night, night), (AmbientParts.Screen, screen), (AmbientParts.Awake, awake) }.Where(p => show.HasFlag(p.Item1)).Select(p => p.Item2)];
        Focusable = false;
        Content = page;
        AutomationProperties.SetName(this, "Lights that follow the screen");
        SetResourceReference(ForegroundProperty, "Palette.E8EEF6");
        bool all = show == AmbientParts.All;
        BuildOutput(); BuildNight(); BuildScreen(all || apart); BuildAwake();
        page.Children.Add(notes);
        if (!apart) foreach (var part in parts) page.Children.Add(part);
        if (all && !apart) { BuildNetwork(); BuildFiles(); }
        else if (!apart && parts[0].Children[0] is FrameworkElement first) first.Margin = new(0, 0, 0, 6); // nothing stands above it
        Visibility = Visibility.Collapsed;
        poll.Tick += (_, _) =>
        {
            if (Window.GetWindow(this)?.WindowState == WindowState.Minimized) EndTest();
            else if (!reading) _ = RefreshAsync();
        };
        // The parent's visibility: this control hides itself while there is no light program, and still has to look for it.
        Loaded += (_, _) => { Follow(); drafts.Edited -= Edited; drafts.Edited += Edited; };
        Unloaded += (_, _) => { drafts.Edited -= Edited; poll.Stop(); EndTest(); };
    }

    /// The Lights page or this one has changed a draft.
    void Edited() { if (read != null && !filling && poll.IsEnabled) ShowState(); }

    void Follow()
    {
        if (Parent is not FrameworkElement parent) return;
        parent.IsVisibleChanged -= ParentShown;
        parent.IsVisibleChanged += ParentShown;
        ParentShown(parent, default);
    }

    void ParentShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (((FrameworkElement)sender).IsVisible) { poll.Start(); _ = LookAtLampsAsync(); _ = RefreshAsync(); }
        else { poll.Stop(); EndTest(); }
    }

    // ---- the rows

    static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new(0, 14, 0, 6) };

    /// With the place for Save and Discard, so that nothing moves under the hand when a draft begins.
    static StackPanel Heading(string text, AmbientDraftBar bar)
    {
        var words = Heading(text);
        words.Margin = new(0);
        words.VerticalAlignment = VerticalAlignment.Center;
        words.TextTrimming = TextTrimming.CharacterEllipsis;
        DockPanel.SetDock(bar, Dock.Right);
        return new() { Margin = new(0, 8, 0, 4), Children = { new DockPanel { MinHeight = 32, Children = { bar, words } }, bar.Reason } };
    }

    static TextBlock Muted(Panel to)
    {
        var words = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(0, -2, 0, 6) };
        words.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        to.Children.Add(words);
        return words;
    }

    /// A line that is there only while it has something to say.
    void Line(Panel to, string key, Func<AmbientState, string> say)
    {
        var words = Muted(to);
        controls[key] = words;
        Shown(words, false);
        bindings.Add(("", s => { words.Text = say(s) ?? ""; Shown(words, words.Text != ""); }));
    }

    static Grid Row(string label, FrameworkElement control)
    {
        var row = new Grid { Margin = new(0, 2, 0, 4), Background = System.Windows.Media.Brushes.Transparent }; // for its hint
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    void Bind(string key, FrameworkElement control, string name, Action<AmbientState> show)
    {
        AutomationProperties.SetName(control, name);
        controls[key] = control;
        bindings.Add((key, show));
    }

    // ---- into the drafts

    void Out(Action<JsonObject> what) { problem = null; drafts.ChangeOutput(what); }
    void Out(string key, JsonNode value) => Out(all => all[key] = value);
    void Warm(Action<JsonObject> what) { problem = null; drafts.ChangeScreen(what); }

    CheckBox Check(Panel to, string key, string label, Func<AmbientState, bool> read, Action<bool> write)
    {
        var box = new CheckBox { Content = label, Margin = new(0, 4, 0, 6) };
        Bind(key, box, label, s => box.IsChecked = read(s));
        box.Click += (_, _) => write(box.IsChecked == true);
        to.Children.Add(box);
        return box;
    }

    /// live: it counts at once, for the lights that are there; a slider that is held is then sent when it is let go.
    FrameworkElement Range(Panel to, string key, string label, double low, double high, double step, Func<double, string> say, Func<AmbientState, double> read, Action<double> write, Func<AmbientState, bool> when = null,
        string hint = null, Func<AmbientClient, double, Task> live = null)
    {
        var slider = new Slider { Minimum = low, Maximum = high, TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = step * 5, VerticalAlignment = VerticalAlignment.Center };
        Sized(slider, SliderWidthProperty);
        // AMB-38: the value can be typed too, finer than the slider's steps
        var value = new TextBox { Width = 72, Margin = new(6, 0, 0, 0), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }.Styled(true);
        AutomationProperties.SetName(value, label + ": value");
        controls[key + ".value"] = value;
        Bind(key, slider, label, s => { if (!slider.IsMouseCaptureWithin) { double v = read(s); slider.Value = v; if (!value.IsKeyboardFocused) value.Text = say(v); } });
        double? held = null;
        slider.ValueChanged += (_, _) =>
        {
            if (filling) return;
            double v = Math.Round(slider.Value, 2);
            value.Text = say(v);
            if (live == null) write(v);
            else if (slider.IsMouseCaptureWithin) held = v;
            else Later(key, c => live(c, v));
        };
        if (live != null) slider.LostMouseCapture += (_, _) => { if (held is { } v) { held = null; Send(key, c => live(c, v)); } };
        void Typed()
        {
            string text = value.Text.Trim();
            if (text != say(slider.Value) && (string.Equals(text, say(high), StringComparison.CurrentCultureIgnoreCase) ? high : Amount(text)) is { } typed) slider.Value = Math.Clamp(typed, low, high);
            value.Text = say(slider.Value);
        }
        value.LostKeyboardFocus += (_, _) => Typed();
        value.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Typed(); e.Handled = true; } };
        var row = Row(label, new StackPanel { Orientation = Orientation.Horizontal, Children = { slider, AmbientSteps.Beside(value, label, slider, Typed) } });
        row.ToolTip = hint;
        to.Children.Add(row);
        if (when != null) Only(row, when, key);
        return row;
    }

    FrameworkElement Pick(Panel to, string key, string label, Choice[] choices, Func<AmbientState, string> read, Action<string> chosen)
    {
        var box = new ComboBox { ItemsSource = choices, DisplayMemberPath = nameof(Choice.Name) };
        Sized(box, ListWidthProperty);
        box.SetResourceReference(StyleProperty, "PreviewClipCombo");
        Bind(key, box, label, s => { if (!box.IsDropDownOpen) box.SelectedItem = choices.FirstOrDefault(c => c.Id == read(s)); });
        box.SelectionChanged += (_, _) => { if (!filling && box.SelectedItem is Choice c) chosen(c.Id); };
        var row = Row(label, box);
        to.Children.Add(row);
        return row;
    }

    /// Written when the field is left or on Enter; write answers false for a text that is no value, and it goes back to the one before.
    void Field(Panel to, string key, string label, Func<AmbientState, string> read, Func<string, bool> write, Action<TextBox, int> step)
    {
        var box = new TextBox { Width = 90 }.Styled(true);
        Bind(key, box, label, s => { if (!box.IsKeyboardFocused) box.Text = read(s); });
        void Commit()
        {
            if (filling || State == null || box.Text.Trim() == read(State)) return;
            if (!write(box.Text.Trim())) box.Text = read(State);
        }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        to.Children.Add(Row(label, AmbientSteps.Beside(box, label, by => { step(box, by); Commit(); })));
    }

    static string Percent(double v) => $"{v:0}%";
    static string Tenth(double v) => v.ToString("0.#", CultureInfo.CurrentCulture) + "%";

    /// The number in a value as it is shown or typed, like 12.5%; null without one.
    internal static double? Amount(string text)
    {
        var digits = System.Text.RegularExpressions.Regex.Match(text, @"^\d+([.,]\d+)?");
        return digits.Success ? double.Parse(digits.Value.Replace(',', '.'), CultureInfo.InvariantCulture) : null;
    }
    static double Out(AmbientState s, string key, double otherwise) => s.Settings.Number(key, otherwise);

    void BuildOutput()
    {
        output.Children.Add(Heading("Screen colours on your lights", lightsBar));
        Check(output, "enabled", "Lights follow the screen", s => s.Settings.Yes("enabled", true), on => Send("enabled", c => c.SaveOutputAsync("enabled", on)));
        Range(output, "fullscreen", "Level in fullscreen programs", 0, 100, 1, Percent, s => s.Levels.Fullscreen, v => Out("fullscreen_intensity", v), hint: "Counts for a fullscreen program on the main display that has no levels of its own");
        Line(output, "fullscreen_now", s => s.Status is not { Fullscreen: true } now ? null : (now.FullscreenProgram is { Length: > 0 } name ? name : "A program") + (now.FullscreenProfile ? " fills the main display, and its own levels count" : " fills the main display, and this level counts"));
        Range(output, "saturation", "Colour strength", 0, 250, 5, Percent, s => Out(s, "saturation", 1) * 100, v => Out("saturation", Math.Round(v) / 100));
        Range(output, "brightness", "Brightness", 0, 200, 5, Percent, s => Out(s, "brightness", 1) * 100, v => Out("brightness", Math.Round(v) / 100));
        BuildSmoothing();
        Range(output, "smoothing", "Smooth changes", 0, 2000, 20, v => $"{v:0} ms", s => Out(s, "smoothing_ms", 140), v => Out("smoothing_ms", (int)v), s => !Shares(s));
        Range(output, "fps", "Updates per second", 1, 60, 1, v => $"{v:0}", s => Out(s, "fps", 15), v => Out("fps", (int)v));
        Pick(output, "strategy", "Colour of a light", Strategies, s => s.Settings.Text("strategy"), id => Out("strategy", id));
        BuildSampling();
        Pick(output, "standby", "Standby effect", Standby, s => s.Settings.Text("standby"), id => Out("standby", id)).ToolTip = "Shown while there is no picture of the screen, and by \u201CShow it on the lights\u201D";
        BuildStandby();
        Check(output, "black_bar_detect", "Leave out black bars around a film", s => s.Settings.Yes("black_bar_detect"), on => Out("black_bar_detect", on));
        Check(output, "follow_display_brightness", "Dim with the display", s => s.Settings.Yes("follow_display_brightness", true), on => Out("follow_display_brightness", on)).ToolTip
            = "The lights take the dimming of the main display, also when another program dims it. The display itself is never changed";
        Line(output, "display_now", s => s.Settings.Yes("follow_display_brightness", true) ? s.Status?.DisplaySay : null);
        BuildReadyMade();
        BuildPrograms();
        output.Children.Add(programs);
    }

    void BuildNight()
    {
        night.Children.Add(Heading("Night levels"));
        Line(night, "night_needs", s => s.Screen.Managed ? null : "They need the warm screen, which is off. Until it is on, the lights follow the display's brightness.");
        night.Children.Add(nightRows);
    }

    void BuildNightRows(AmbientLight[] lights)
    {
        foreach (string id in nightIds) { controls.Remove("night:" + id); controls.Remove("night:" + id + ".value"); controls.Remove("follow:" + id); }
        bindings.RemoveAll(b => b.Key.StartsWith("night:", StringComparison.Ordinal) || b.Key.StartsWith("follow:", StringComparison.Ordinal));
        nightRows.Children.Clear();
        nightIds = lights.Select(l => l.Id).ToArray();
        foreach (var light in lights)
        {
            string id = light.Id;
            AmbientLight Now(AmbientState s) => s.Levels.Lights.FirstOrDefault(l => l.Id == id) ?? light;
            double Shown(AmbientState s) => Now(s).Night ?? s.Screen.Settings.At("NightConfiguration").Number("Brightness", 0.85) * 100;
            var row = new Grid { Margin = new(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var name = new TextBlock { Text = light.Name, ToolTip = light.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
            var follow = new CheckBox { Content = "Follows screen", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) };
            Bind("follow:" + id, follow, light.Name + ": follow the screen at night", s => follow.IsChecked = Now(s).Night == null);
            follow.Click += (_, _) => { int start = (int)Math.Round(Shown(State)); Send("follow:" + id, c => c.NightLevelAsync(id, follow.IsChecked == true ? null : start)); };
            var slider = new Slider { Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 5, Width = 110, VerticalAlignment = VerticalAlignment.Center };
            var value = new TextBox { Width = 54, Margin = new(6, 0, 0, 0), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }.Styled(true);
            AutomationProperties.SetName(value, light.Name + ": level at night: value");
            controls["night:" + id + ".value"] = value;
            Bind("night:" + id, slider, light.Name + ": level at night", s => { if (!slider.IsMouseCaptureWithin) { double v = Shown(s); slider.Value = v; if (!value.IsKeyboardFocused) value.Text = Percent(v); } });
            double? held = null;
            slider.ValueChanged += (_, _) =>
            {
                if (filling) return;
                double v = Math.Round(slider.Value, 2);
                value.Text = Percent(v);
                if (slider.IsMouseCaptureWithin) held = v;
                else Later("night:" + id, c => c.NightLevelAsync(id, (int)v));
            };
            slider.LostMouseCapture += (_, _) => { if (held is { } v) { held = null; Send("night:" + id, c => c.NightLevelAsync(id, (int)v)); } };
            void Typed()
            {
                string text = value.Text.Trim();
                if (text != Percent(slider.Value) && Amount(text) is { } typed) slider.Value = Math.Clamp(typed, 0, 100);
                value.Text = Percent(slider.Value);
            }
            value.LostKeyboardFocus += (_, _) => Typed();
            value.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Typed(); e.Handled = true; } };
            var levelBox = new StackPanel { Orientation = Orientation.Horizontal, Children = { slider, AmbientSteps.Beside(value, light.Name + ": level at night", slider, Typed) } };
            bindings.Add(("night:" + id, s => levelBox.IsEnabled = Now(s).Night != null));
            Grid.SetColumn(name, 0); Grid.SetColumn(follow, 1); Grid.SetColumn(levelBox, 2);
            row.Children.Add(name); row.Children.Add(follow); row.Children.Add(levelBox);
            nightRows.Children.Add(row);
        }
    }

    void BuildScreen(bool all)
    {
        const string byClock = "IsManualSunriseSunsetEnabled";
        static JsonObject Part(JsonObject settings, string name) => settings[name] as JsonObject ?? (JsonObject)(settings[name] = new JsonObject());
        void Tone(string part, string name)
        {
            Range(screenOptions, part + "T", name + " colour temperature", 500, 20000, 50, v => $"{v:0} K", s => s.Screen.Settings.At(part + "Configuration").Number("Temperature", 6600),
                v => Warm(j => Part(j, part + "Configuration")["Temperature"] = v));
            Range(screenOptions, part + "B", name + " brightness", 10, 100, 1, Percent, s => s.Screen.Settings.At(part + "Configuration").Number("Brightness", 1) * 100,
                v => Warm(j => Part(j, part + "Configuration")["Brightness"] = Math.Round(v) / 100));
        }
        void Option(string key, string label) => Check(screenOptions, key, label, s => s.Screen.Settings.Yes(key), on => Warm(j => j[key] = on));
        void Hour(string key, string label) => Field(screenOptions, key, label, s => TimeSpan.TryParse(s.Screen.Settings.Text(key), CultureInfo.InvariantCulture, out var t) ? t.ToString("hh\\:mm") : "",
            text => { if (AmbientTime.Clock(text) is not { } t) return false; Warm(j => j[key] = t.ToString("hh\\:mm\\:ss")); return true; },
            (box, by) => AmbientWhen.Step(box, by, "HH:mm"));
        void Degrees(string key, string label, double limit) => Field(screenOptions, key, label, s => s.Screen.Settings.At("Location").Number(key)?.ToString("0.######") ?? "", text =>
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double d) || !(Math.Abs(d) <= limit)) return false;
            Warm(j => Part(j, "Location")[key] = d);
            return true;
        }, (box, by) => // about a kilometre
        {
            if (box.Text.Trim() == "") box.Text = "0";
            if (double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double d)) box.Text = Math.Clamp(Math.Round(d + by * 0.01, 6), -limit, limit).ToString("0.######");
        });

        screen.Children.Add(Heading("Warm screen", screenBar));
        Check(screen, "managed", "Warm and dim the screen at night", s => s.Screen.Managed, on => Send("managed", c => c.ManageScreenAsync(on)));
        Line(screen, "imported", s => s.Screen.Imported ? "Taken over from LightBulb. Its own file is as it was" : null);
        // AMB-57: everything can be seen and set while it is off, and both ways of the times whichever counts
        Tone("Day", "Day"); Tone("Night", "Night");
        Option(byClock, "Sunrise and sunset at fixed times");
        Hour("ManualSunriseTime", "Sunrise"); Hour("ManualSunsetTime", "Sunset");
        Degrees("Latitude", "Latitude", 90); Degrees("Longitude", "Longitude", 180);
        Line(screenOptions, "place_now", s => s.Screen.Settings.Yes(byClock, true) ? null : "By the place, in the time zone of this PC");
        Range(screenOptions, "transition", "Length of the change", 0, 180, 1, v => $"{v:0} min", s => TimeSpan.TryParse(s.Screen.Settings.Text("ConfigurationTransitionDuration"), CultureInfo.InvariantCulture, out var t) ? t.TotalMinutes : 40,
            v => Warm(j => j["ConfigurationTransitionDuration"] = TimeSpan.FromMinutes(Math.Round(v)).ToString("hh\\:mm\\:ss")));
        Option("IsConfigurationSmoothingEnabled", "Smooth changes");
        Option("IsPauseWhenFullScreenEnabled", "Pause in fullscreen programs");
        BuildScreenDetails(); BuildLeftOut();
        if (all)
        {
            var preview = new Button { HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 6, 0, 0) };
            preview.SetResourceReference(StyleProperty, "Tab");
            Bind("preview", preview, "Preview of a day on the screen", s => preview.Content = s.Screen.Preview ? "Stop the preview" : "Preview a day");
            preview.Click += (_, _) => Send("preview", c => c.ScreenAsync("preview"));
            screenOptions.Children.Add(preview);
            Only(preview, s => s.Screen.Managed);
        }
        screen.Children.Add(screenOptions);
        BuildShortcuts(); screen.Children.Add(shortcuts);
    }

    void BuildAwake()
    {
        awake.Children.Add(Heading("Keep awake"));
        var state = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        Pick(awake, "awake", "Keep the PC awake", Modes, s => s.Awake.Mode, ChooseAwake);
        var until = Row("Now", state);
        awake.Children.Add(until);
        // when it ends, and what is kept on
        Shown(until, false);
        bindings.Add(("", s => { state.Text = s.AwakeSay; Shown(until, s.Awake.Mode != "off"); }));
        var display = Check(awake, "display", "Keep the screen on too", s => s.Awake.KeepDisplay || s.Awake.Mode == "automatic", on => Send("display", c => c.KeepDisplayAsync(on)));
        bindings.Add(("", s => display.IsEnabled = s.Awake.Mode is not ("automatic" or "off")));
        BuildIntervals();
    }

    void ChooseAwake(string mode)
    {
        if (mode != "expiration") { Send("awake", c => c.AwakeAsync(mode)); return; }
        if (State?.Awake is not { } now) return;
        if (Asking(() => AmbientWhen.Ask(Window.GetWindow(this), now)) is not { } until) { ShowState(); return; }
        Send("awake", c => c.AwakeAsync("expiration", until: new DateTimeOffset(until).ToUnixTimeMilliseconds()));
    }

    // ---- talking to the light program

    /// While a question is open the page goes on showing the light program it was asked about, so that the answer goes to that one.
    T Asking<T>(Func<T> question)
    {
        asking = true; changes++;
        try { return question(); }
        finally { asking = false; }
    }

    /// The change is for the light program that is shown now, also when another one has taken its place by the time it is sent.
    void Later(string key, Func<AmbientClient, Task> change)
    {
        if (later.Remove(key, out var running)) running.Stop();
        var at = read?.At;
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        wait.Tick += (_, _) => { wait.Stop(); later.Remove(key); Send(key, change, at); };
        later[key] = wait;
        wait.Start();
    }

    /// at: the light program it was chosen for; null: the one that is shown.
    void Send(string key, Func<AmbientClient, Task> change, AmbientEndpoint at = null) => _ = SendAsync(key, change, at ?? read?.At);

    async Task SendAsync(string key, Func<AmbientClient, Task> change, AmbientEndpoint at)
    {
        sending.Add(key); changes++;
        try { await change(AmbientClient.For(at)); problem = null; }
        catch (InvalidOperationException error) { problem = error.Message; }
        finally { sending.Remove(key); changes++; }
        await RefreshAsync();
        if (problem != null) notes.BringIntoView();
    }

    /// What was read before the page asked itself.
    internal void Know(AmbientState known)
    {
        if (read != null || known == null) return;
        read = known;
        drafts.Load(known);
        ShowState();
    }

    /// An answer that is on its way may be older than what was just changed: then it is asked for once more, and this ends after that.
    internal Task RefreshAsync()
    {
        if (reading) { readAgain = true; return refresh; }
        if (asking) return Task.CompletedTask;
        reading = true;
        return refresh = ReadAsync();
    }

    async Task ReadAsync()
    {
        try { do { readAgain = false; await ReadOnceAsync(); } while (readAgain && !asking); }
        finally { reading = false; }
    }

    async Task ReadOnceAsync()
    {
        int asked = changes, saves = drafts.Saves;
        string unreachable = null;
        try
        {
            var state = await AmbientClient.Shared.StateAsync();
            if (asked != changes || saves != drafts.Saves) return;
            if (state != null || !drafts.Changed) read = state; // a draft stays in sight without the program
            if (state == null) drafts.Lost(); else drafts.Load(state);
        }
        catch (InvalidOperationException error) { unreachable = error.Message; drafts.Lost(); }
        ShowState(unreachable);
    }

    async Task LookAtLampsAsync() => lampsOn = await AmbientOwner.LampsOnAsync();

    /// AMB-08, AMB-22: the own engine tells which light it is; of the OpenRGB light program's lights that is not known.
    string TwoWriters()
    {
        if (lampsOn.Length == 0) return null;
        if (!State.Own) return "Pathweft's own effects are on too. A light that both set flickers: turn one of the two off for it.";
        string[] both = [.. State.Levels.Lights.Where(l => State.Follows(l.Id) && State.Device(l.Id) is { } d && lampsOn.Any(p => AmbientOwner.Same(p, d))).Select(l => l.Name)];
        return both.Length == 0 ? null : $"Pathweft's own effects set {string.Join(" and ", both)} too, so it flickers: turn one of the two off for it.";
    }

    void ShowState(string unreachable = null)
    {
        var State = this.State; // once: the drafts are laid over it anew each time it is asked for
        Visibility = State != null || unreachable != null ? Visibility.Visible : Visibility.Collapsed;
        foreach (var part in parts) part.Visibility = State == null ? Visibility.Collapsed : Visibility.Visible;
        notes.Children.Clear();
        notes.Visibility = Visibility.Collapsed;
        void Note(string text, string tone)
        {
            if (string.IsNullOrEmpty(text)) return;
            var chip = PerformanceDetailBar.Chip(text, tone);
            ((TextBlock)chip.Child).TextWrapping = TextWrapping.Wrap;
            notes.Children.Add(chip);
            notes.Visibility = Visibility.Visible;
        }
        bool front = apart && !show.HasFlag(AmbientParts.Screen); // the first tab says the rest itself
        Note(problem ?? (front ? null : unreachable), "RiskHigh");
        files.Visibility = State == null ? Visibility.Collapsed : Visibility.Visible;
        if (State == null) { network.Visibility = Visibility.Collapsed; return; }
        Note(TwoWriters(), "Palette.E8EEF6");
        if (!front && State.Screen.Lights.Active) Note("Lights: " + State.LightsSay.ToLowerInvariant(), "Accent");
        if (!front && State.Screen.Managed && State.Screen.Pause.Active) Note("Warm screen: " + State.Screen.Say.ToLowerInvariant(), "Accent");
        foreach (string error in front ? [] : new[] { State.Screen.Error, State.Awake.Error }) Note(error, "Palette.E8EEF6");
        filling = true;
        try
        {
            if (show.HasFlag(AmbientParts.Night) && !State.Levels.Lights.Select(l => l.Id).SequenceEqual(nightIds)) BuildNightRows(State.Levels.Lights);
            night.Visibility = nightIds.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            foreach (var list in lists) list(State);
            foreach (var (key, show) in bindings) if (!later.ContainsKey(key) && !sending.Contains(key)) show(State);
        }
        finally { filling = false; }
    }
}
