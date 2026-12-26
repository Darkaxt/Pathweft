// AMB-06 to AMB-08 (docs/AMBIENT.md): Settings, Lights, the part of the light program. Each row reads its value from the
// snapshot and sends only its own change; a row being changed is not overwritten by a state read before.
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
    internal sealed record Choice(string Id, string Name);

    static readonly Choice[] Strategies =
    [
        new("mapped", "Average of the light's own area"), new("fixed", "Band of a fixed depth"), new("adaptive", "Band that fits the picture"),
        new("percentile", "Bright parts"), new("dominant", "Main colour"),
    ];
    static readonly Choice[] Standby =
    [
        new("hold", "Keep the last colours"), new("fade", "Fade out"), new("dim", "Dim glow"), new("pulse", "Pulse"),
        new("rotate", "Turning colours"), new("aurora", "Aurora"), new("ember", "Ember"), new("off", "Off"),
    ];
    static readonly Choice[] Modes =
    [
        new("automatic", "While a program fills the screen"), new("indefinite", "Always"), new("expiration", "Until a time or a date…"), new("off", "Off"),
    ];

    readonly StackPanel page = new();
    readonly WrapPanel notes = new() { Margin = new(0, 6, 0, 6), Visibility = Visibility.Collapsed };
    readonly StackPanel output = new(), night = new(), nightRows = new(), screen = new(), screenOptions = new(), clock = new(), place = new(), awake = new();
    readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Dictionary<string, DispatcherTimer> later = [];
    readonly HashSet<string> sending = [];
    readonly List<(string Key, Action<AmbientState> Show)> bindings = [];
    readonly Dictionary<string, FrameworkElement> controls = [];
    string[] nightIds = [];
    string problem;
    bool filling, reading, asking;
    Thermals.LampDeviceInfo[] lampsOn = [];
    volatile bool wantsPlace; // by place was chosen before there was one
    int changes;

    internal AmbientState State { get; private set; }

#if DEBUG
    internal T ControlForVerification<T>(string key) where T : FrameworkElement => controls.GetValueOrDefault(key) as T;
    internal string[] NotesForVerification => notes.Children.OfType<FrameworkElement>().Select(n => AutomationProperties.GetName(n) is { Length: > 0 } s ? s : ((n as Border)?.Child as TextBlock)?.Text ?? "").ToArray();
    internal bool QuietForVerification => later.Count == 0 && sending.Count == 0;
    internal Func<string, string> AskTimeForVerification;
#endif

    internal AmbientSettings(AmbientParts show = AmbientParts.All)
    {
        parts = [.. new[] { (AmbientParts.Output, output), (AmbientParts.Night, night), (AmbientParts.Screen, screen), (AmbientParts.Awake, awake) }.Where(p => show.HasFlag(p.Item1)).Select(p => p.Item2)];
        Focusable = false;
        Content = page;
        AutomationProperties.SetName(this, "Lights that follow the screen");
        SetResourceReference(ForegroundProperty, "Palette.E8EEF6");
        bool all = show == AmbientParts.All;
        BuildOutput(); BuildNight(); BuildScreen(all); BuildAwake();
        page.Children.Add(notes);
        foreach (var part in parts) page.Children.Add(part);
        if (all) BuildNetwork();
        else if (parts[0].Children[0] is TextBlock first) first.Margin = new(0, 0, 0, 6); // nothing stands above it
        Visibility = Visibility.Collapsed;
        poll.Tick += (_, _) =>
        {
            if (Window.GetWindow(this)?.WindowState == WindowState.Minimized) EndTest();
            _ = RefreshAsync();
        };
        // The parent's visibility: this control hides itself while there is no light program, and still has to look for it.
        Loaded += (_, _) => Follow();
        Unloaded += (_, _) => { poll.Stop(); EndTest(); };
    }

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

    static Grid Row(string label, FrameworkElement control)
    {
        var row = new Grid { Margin = new(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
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

    CheckBox Check(Panel to, string key, string label, Func<AmbientState, bool> read, Func<AmbientClient, bool, Task> write)
    {
        var box = new CheckBox { Content = label, Margin = new(0, 4, 0, 6) };
        Bind(key, box, label, s => box.IsChecked = read(s));
        box.Click += (_, _) => { bool on = box.IsChecked == true; Send(key, c => write(c, on)); };
        to.Children.Add(box);
        return box;
    }

    FrameworkElement Range(Panel to, string key, string label, double low, double high, double step, Func<double, string> say, Func<AmbientState, double> read, Func<AmbientClient, double, Task> write, Func<AmbientState, bool> when = null)
    {
        var slider = new Slider { Minimum = low, Maximum = high, TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = step * 5, Width = 180, VerticalAlignment = VerticalAlignment.Center };
        // AMB-38: the value can be typed too, finer than the slider's steps
        var value = new TextBox { Width = 72, Margin = new(6, 0, 0, 0), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }.Styled(true);
        AutomationProperties.SetName(value, label + ": value");
        controls[key + ".value"] = value;
        Bind(key, slider, label, s => { if (!slider.IsMouseCaptureWithin) { double v = read(s); slider.Value = v; if (!value.IsKeyboardFocused) value.Text = say(v); } });
        slider.ValueChanged += (_, _) =>
        {
            if (filling) return;
            double v = Math.Round(slider.Value, 2);
            value.Text = say(v);
            Later(key, c => write(c, v));
        };
        void Typed()
        {
            string text = value.Text.Trim();
            if (text != say(slider.Value) && (string.Equals(text, say(high), StringComparison.CurrentCultureIgnoreCase) ? high : Amount(text)) is { } typed) slider.Value = Math.Clamp(typed, low, high);
            value.Text = say(slider.Value);
        }
        value.LostKeyboardFocus += (_, _) => Typed();
        value.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Typed(); e.Handled = true; } };
        var row = Row(label, new StackPanel { Orientation = Orientation.Horizontal, Children = { slider, value } });
        to.Children.Add(row);
        if (when != null) bindings.Add((key, s => row.Visibility = when(s) ? Visibility.Visible : Visibility.Collapsed));
        return row;
    }

    FrameworkElement Pick(Panel to, string key, string label, Choice[] choices, Func<AmbientState, string> read, Action<string> chosen)
    {
        var box = new ComboBox { Width = 242, ItemsSource = choices, DisplayMemberPath = nameof(Choice.Name) };
        box.SetResourceReference(StyleProperty, "PreviewClipCombo");
        Bind(key, box, label, s => { if (!box.IsDropDownOpen) box.SelectedItem = choices.FirstOrDefault(c => c.Id == read(s)); });
        box.SelectionChanged += (_, _) => { if (!filling && box.SelectedItem is Choice c) chosen(c.Id); };
        var row = Row(label, box);
        to.Children.Add(row);
        return row;
    }

    /// Written when the field is left or on Enter; a text that is no value goes back to the stored one.
    void Field(Panel to, string key, string label, Func<AmbientState, string> read, Func<string, Func<AmbientClient, Task>> write)
    {
        var box = new TextBox { Width = 90 }.Styled(true);
        Bind(key, box, label, s => { if (!box.IsKeyboardFocused) box.Text = read(s); });
        void Commit()
        {
            if (filling || State == null || box.Text.Trim() == read(State)) return;
            if (write(box.Text.Trim()) is { } change) Send(key, change); else box.Text = read(State);
        }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        to.Children.Add(Row(label, box));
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
        output.Children.Add(Heading("Screen colours on your lights"));
        Check(output, "enabled", "Lights follow the screen", s => s.Settings.Yes("enabled", true), (c, on) => c.SaveOutputAsync("enabled", on));
        Range(output, "fullscreen", "Level in fullscreen programs", 0, 100, 1, Percent, s => s.Levels.Fullscreen, (c, v) => c.FullscreenLevelAsync((int)v));
        Range(output, "saturation", "Colour strength", 0, 250, 5, Percent, s => Out(s, "saturation", 1) * 100, (c, v) => c.SaveOutputAsync("saturation", Math.Round(v) / 100));
        Range(output, "brightness", "Brightness", 0, 200, 5, Percent, s => Out(s, "brightness", 1) * 100, (c, v) => c.SaveOutputAsync("brightness", Math.Round(v) / 100));
        BuildSmoothing();
        Range(output, "smoothing", "Smooth changes", 0, 2000, 20, v => $"{v:0} ms", s => Out(s, "smoothing_ms", 140), (c, v) => c.SaveOutputAsync("smoothing_ms", (int)v), s => !Shares(s));
        Range(output, "fps", "Updates per second", 1, 60, 1, v => $"{v:0}", s => Out(s, "fps", 15), (c, v) => c.SaveOutputAsync("fps", (int)v));
        Pick(output, "strategy", "Colour of a light", Strategies, s => s.Settings.Text("strategy"), id => Send("strategy", c => c.SaveOutputAsync("strategy", id)));
        BuildSampling();
        Pick(output, "standby", "Standby effect", Standby, s => s.Settings.Text("standby"), id => Send("standby", c => c.SaveOutputAsync("standby", id)));
        BuildStandby();
        Check(output, "black_bar_detect", "Leave out black bars around a film", s => s.Settings.Yes("black_bar_detect"), (c, on) => c.SaveOutputAsync("black_bar_detect", on));
        Check(output, "follow_display_brightness", "Dim with the display", s => s.Settings.Yes("follow_display_brightness", true), (c, on) => c.SaveOutputAsync("follow_display_brightness", on));
        BuildReadyMade();
        BuildPrograms();
        output.Children.Add(programs);
    }

    void BuildNight()
    {
        night.Children.Add(Heading("Night levels"));
        night.Children.Add(nightRows);
    }

    void BuildNightRows(AmbientLight[] lights)
    {
        foreach (string id in nightIds) { controls.Remove("night:" + id); controls.Remove("follow:" + id); }
        bindings.RemoveAll(b => b.Key.StartsWith("night:", StringComparison.Ordinal) || b.Key.StartsWith("follow:", StringComparison.Ordinal));
        nightRows.Children.Clear();
        nightIds = lights.Select(l => l.Id).ToArray();
        foreach (var light in lights)
        {
            string id = light.Id;
            AmbientLight Now(AmbientState s) => s.Levels.Lights.FirstOrDefault(l => l.Id == id) ?? light;
            double Shown(AmbientState s) => Now(s).Night ?? s.Screen.Settings.At("NightConfiguration").Number("Brightness", 0.85) * 100;
            var line = new DockPanel { Margin = new(0, 4, 0, 0) };
            nightRows.Children.Add(line);
            var follow = Check(line, "follow:" + id, "Follows the screen", s => Now(s).Night == null, (c, on) => c.NightLevelAsync(id, on ? null : (int)Math.Round(Shown(State))));
            DockPanel.SetDock(follow, Dock.Right);
            line.Children.Add(new TextBlock { Text = light.Name, ToolTip = light.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
            var row = Range(nightRows, "night:" + id, "Level at night", 0, 100, 1, Percent, Shown, (c, v) => c.NightLevelAsync(id, (int)v));
            AutomationProperties.SetName(controls["follow:" + id], light.Name + ": follow the screen at night");
            AutomationProperties.SetName(controls["night:" + id], light.Name + ": level at night");
            bindings.Add(("night:" + id, s => row.Visibility = Now(s).Night == null ? Visibility.Collapsed : Visibility.Visible));
        }
    }

    void BuildScreen(bool all)
    {
        const string byClock = "IsManualSunriseSunsetEnabled";
        static JsonObject Part(JsonObject settings, string name) => settings[name] as JsonObject ?? (JsonObject)(settings[name] = new JsonObject());
        void Tone(string part, string name)
        {
            Range(screenOptions, part + "T", name + " colour temperature", 500, 20000, 50, v => $"{v:0} K", s => s.Screen.Settings.At(part + "Configuration").Number("Temperature", 6600),
                (c, v) => c.SaveScreenAsync(j => Part(j, part + "Configuration")["Temperature"] = v));
            Range(screenOptions, part + "B", name + " brightness", 10, 100, 1, Percent, s => s.Screen.Settings.At(part + "Configuration").Number("Brightness", 1) * 100,
                (c, v) => c.SaveScreenAsync(j => Part(j, part + "Configuration")["Brightness"] = Math.Round(v) / 100));
        }
        void Option(Panel to, string key, string label) => Check(to, key, label, s => s.Screen.Settings.Yes(key), (c, on) => c.SaveScreenAsync(j => j[key] = on));
        void Hour(string key, string label) => Field(clock, key, label, s => TimeSpan.TryParse(s.Screen.Settings.Text(key), CultureInfo.InvariantCulture, out var t) ? t.ToString("hh\\:mm") : "",
            text => AmbientTime.Clock(text) is { } t ? c => c.SaveScreenAsync(j => j[key] = t.ToString("hh\\:mm\\:ss")) : null);
        void Degrees(string key, string label, double limit) => Field(place, key, label, s => s.Screen.Settings.At("Location").Number(key)?.ToString("0.######") ?? "",
            text => double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double d) && Math.Abs(d) <= limit ? c => c.SaveScreenAsync(j =>
            {
                Part(j, "Location")[key] = d;
                if (wantsPlace && HasPlace(j)) j[byClock] = false;
            }) : null);
        static bool HasPlace(JsonObject j) => j.At("Location").Number("Latitude") != null && j.At("Location").Number("Longitude") != null;

        screen.Children.Add(Heading("Warm screen"));
        Check(screen, "managed", "Warm and dim the screen at night", s => s.Screen.Managed, (c, on) => c.ManageScreenAsync(on));
        Tone("Day", "Day"); Tone("Night", "Night");
        // By place needs both numbers: without them the fields are shown first and the last one filled in makes the change.
        Check(screenOptions, byClock, "Sunrise and sunset at fixed times", s => s.Screen.Settings.Yes(byClock, true), (c, on) => c.SaveScreenAsync(j =>
        {
            wantsPlace = !on && !HasPlace(j);
            if (wantsPlace) throw new InvalidOperationException("Enter the latitude and longitude of your place.");
            j[byClock] = on;
        }));
        Hour("ManualSunriseTime", "Sunrise"); Hour("ManualSunsetTime", "Sunset");
        Degrees("Latitude", "Latitude", 90); Degrees("Longitude", "Longitude", 180);
        screenOptions.Children.Add(clock); screenOptions.Children.Add(place);
        Range(screenOptions, "transition", "Length of the change", 0, 180, 1, v => $"{v:0} min", s => TimeSpan.TryParse(s.Screen.Settings.Text("ConfigurationTransitionDuration"), CultureInfo.InvariantCulture, out var t) ? t.TotalMinutes : 40,
            (c, v) => c.SaveScreenAsync(j => j["ConfigurationTransitionDuration"] = TimeSpan.FromMinutes(Math.Round(v)).ToString("hh\\:mm\\:ss")));
        Option(screenOptions, "IsConfigurationSmoothingEnabled", "Smooth changes");
        Option(screenOptions, "IsPauseWhenFullScreenEnabled", "Pause in fullscreen programs");
        if (all) { BuildScreenDetails(); BuildLeftOut(); }
        if (all)
        {
            var preview = new Button { HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 6, 0, 0) };
            preview.SetResourceReference(StyleProperty, "Tab");
            Bind("preview", preview, "Preview of a day on the screen", s => preview.Content = s.Screen.Preview ? "Stop the preview" : "Preview a day");
            preview.Click += (_, _) => Send("preview", c => c.ScreenAsync("preview"));
            screenOptions.Children.Add(preview);
        }
        screen.Children.Add(screenOptions);
        if (all) { BuildShortcuts(); screen.Children.Add(shortcuts); }
        bindings.Add(("", s =>
        {
            screenOptions.Visibility = s.Screen.Managed ? Visibility.Visible : Visibility.Collapsed;
            bool fixedTimes = s.Screen.Settings.Yes(byClock, true);
            if (!fixedTimes) wantsPlace = false;
            clock.Visibility = fixedTimes ? Visibility.Visible : Visibility.Collapsed;
            place.Visibility = !fixedTimes || wantsPlace ? Visibility.Visible : Visibility.Collapsed;
        }));
    }

    void BuildAwake()
    {
        awake.Children.Add(Heading("Keep awake"));
        var state = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        Pick(awake, "awake", "Keep the PC awake", Modes, s => s.Awake.Mode, ChooseAwake);
        var until = Row("Now", state);
        awake.Children.Add(until);
        // when it ends, and what is kept on
        bindings.Add(("", s => { state.Text = s.AwakeSay; until.Visibility = s.Awake.Mode == "off" ? Visibility.Collapsed : Visibility.Visible; }));
        var display = Check(awake, "display", "Keep the screen on too", s => s.Awake.KeepDisplay || s.Awake.Mode == "automatic", (c, on) => c.KeepDisplayAsync(on));
        bindings.Add(("", s => display.IsEnabled = s.Awake.Mode is not ("automatic" or "off")));
        BuildIntervals();
    }

    void ChooseAwake(string mode)
    {
        if (mode != "expiration") { Send("awake", c => c.AwakeAsync(mode)); return; }
        const string label = AmbientTime.Question;
        string start = AmbientTime.Start(DateTime.Now);
        string text;
#if DEBUG
        text = Asking(() => AskTimeForVerification != null ? AskTimeForVerification(label) : PromptDialog.Ask(Window.GetWindow(this), "Keep awake", label, start, "Keep awake", true));
#else
        text = Asking(() => PromptDialog.Ask(Window.GetWindow(this), "Keep awake", label, start, "Keep awake", true));
#endif
        if (text == null) { ShowState(); return; }
        if (AmbientTime.Until(text, DateTime.Now) is not { } until) { problem = AmbientTime.Refused(text); ShowState(); return; }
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
        var at = State?.At;
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        wait.Tick += (_, _) => { wait.Stop(); later.Remove(key); Send(key, change, at); };
        later[key] = wait;
        wait.Start();
    }

    /// at: the light program it was chosen for; null: the one that is shown.
    void Send(string key, Func<AmbientClient, Task> change, AmbientEndpoint at = null) => _ = SendAsync(key, change, at ?? State?.At);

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
        if (State != null || known == null) return;
        State = known;
        ShowState();
    }

    internal async Task RefreshAsync()
    {
        if (reading || asking) return;
        reading = true;
        int asked = changes;
        string unreachable = null;
        try
        {
            var state = await AmbientClient.Shared.StateAsync();
            if (asked != changes) return;
            State = state;
        }
        catch (InvalidOperationException error) { unreachable = error.Message; }
        finally { reading = false; }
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
        Note(problem ?? unreachable, "RiskHigh");
        if (State == null) { network.Visibility = Visibility.Collapsed; return; }
        Note(TwoWriters(), "Palette.E8EEF6");
        if (State.Screen.Lights.Active) Note("Lights: " + State.LightsSay.ToLowerInvariant(), "Accent");
        if (State.Screen.Managed && State.Screen.Pause.Active) Note("Warm screen: " + State.Screen.Say.ToLowerInvariant(), "Accent");
        Note(State.Screen.Error, "Palette.E8EEF6");
        Note(State.Awake.Error, "Palette.E8EEF6");
        filling = true;
        try
        {
            if (!State.Levels.Lights.Select(l => l.Id).SequenceEqual(nightIds)) BuildNightRows(State.Levels.Lights);
            night.Visibility = nightIds.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            foreach (var list in lists) list(State);
            foreach (var (key, show) in bindings) if (!later.ContainsKey(key) && !sending.Contains(key)) show(State);
        }
        finally { filling = false; }
    }
}
