// AMB-23, AMB-29 (docs/AMBILIGHT.md), AMB-36, AMB-38 (docs/AMBILIGHT-PARITY.md): the longer parts of Settings, Lights: how colours are
// taken and smoothed in detail, levels for programs, programs the warm screen leaves out, shortcuts, keep awake's intervals and network
// lights. The last two are only for Pathweft's own engine: the OpenRGB light program has no commands for them.
using System.Globalization;
using System.IO;
using System.Net;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace FileExplorer.Ambient;

internal sealed partial class AmbientSettings
{
    const string Leaving = "IsApplicationWhitelistEnabled", PathKey = "ExecutableFilePath";
    internal const string Left = "WhitelistedApplications";

    internal static readonly Choice[] Smoothing = [new("time", "Over a set time"), new("ema", "By a share of each picture")];

    internal static readonly (string Key, string Label)[] Shortcuts =
    [
        ("ToggleHotKey", "Warm screen on or off"), ("FocusWindowHotKey", "Show the Lights page"), ("IncreaseTemperatureOffsetHotKey", "Cooler"), ("DecreaseTemperatureOffsetHotKey", "Warmer"),
        ("IncreaseBrightnessOffsetHotKey", "Brighter"), ("DecreaseBrightnessOffsetHotKey", "Dimmer"), ("ResetConfigurationOffsetHotKey", "Back to the schedule"),
    ];

    /// The old panel's ready-made values, over the standard ones.
    static readonly (string Name, (string Key, JsonNode Value)[] Values)[] ReadyMade =
    [
        ("Balanced", Lively(60, 0.35)), ("Cinema", [.. Lively(80, 0.2), ("blur", 2)]), ("Gaming", [.. Lively(40, 0.7), ("fps", 30)]), ("Calm", [.. Lively(255, 0.1), ("blur", 4), ("brightness", 0.6)]), ("Standard", []),
    ];

    static (string, JsonNode)[] Lively(double cut, double share)
        => [("strategy", "adaptive"), ("smoothing_mode", "ema"), ("scene_cut", cut), ("ema_alpha", share), ("black_bar_detect", true), ("saturation", 1.4)];

    static JsonObject Standard() => new()
    {
        ["strategy"] = "mapped", ["depth"] = 10, ["adaptive_min"] = 3, ["adaptive_max"] = 20, ["black_bar_detect"] = false, ["blur"] = 0, ["saturation"] = 1, ["brightness"] = 1, ["min_luminance"] = 0,
        ["ema_alpha"] = 0.35, ["scene_cut"] = 255, ["smoothing_mode"] = "time", ["smoothing_ms"] = 140, ["fps"] = 15, ["standby"] = "hold", ["standby_brightness"] = 0.15,
    };

    readonly StackPanel programs = new(), programRows = new(), left = new(), leftRows = new(), shortcuts = new(), spans = new(), spanRows = new(), network = new(), networkRows = new(), foundRows = new();
    readonly ComboBox program = new();
    readonly Dictionary<string, string> built = []; // what each list shows now
    readonly List<Action<AmbientState>> lists = []; // run before the bindings, because they add and remove some
    string programNow;

#if DEBUG
    internal Func<string, string> AskTextForVerification;
    internal Func<string> AskProgramForVerification;
    internal Panel FoundForVerification => foundRows;
#endif

    static void Shown(FrameworkElement part, bool visible)
    {
        part.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        part.Tag = visible ? null : SettingsWindow.NotHere;
    }

    void Only(FrameworkElement part, Func<AmbientState, bool> when, string key = "")
    {
        Shown(part, false);
        bindings.Add((key, s => Shown(part, when(s))));
    }

    /// AMB-36: what only Pathweft's own engine has. The settings search leaves it out while the other program answers.
    void OwnOnly(FrameworkElement part)
    {
        part.Tag = Thermals.ThermalsSettings.Read().Ambient ? null : SettingsWindow.NotHere;
        bindings.Add(("", s => Shown(part, s.Own)));
    }

    /// A list is built anew only when it would show something else.
    void Rebuild(string name, string shows, Action build)
    {
        if (built.TryGetValue(name, out string before) && before == shows) return;
        built[name] = shows;
        foreach (string key in controls.Keys.Where(k => k.StartsWith(name + ":", StringComparison.Ordinal)).ToArray()) controls.Remove(key);
        bindings.RemoveAll(b => b.Key.StartsWith(name + ":", StringComparison.Ordinal));
        build();
    }

    Button Act(string key, string text, string name, Action run)
    {
        var button = new Button { Content = text, Margin = new(0, 0, 6, 0), Padding = new(10, 4, 10, 4) };
        button.SetResourceReference(StyleProperty, "Tab");
        AutomationProperties.SetName(button, name);
        controls[key] = button;
        button.Click += (_, _) => run();
        return button;
    }

    static TextBlock Says(string text) => new() { Text = text, ToolTip = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };

    /// A line of a list: its text takes what the buttons leave.
    static DockPanel Line(string text, params UIElement[] buttons)
    {
        var line = new DockPanel { Margin = new(0, 2, 0, 4) };
        foreach (var button in buttons.Reverse()) { DockPanel.SetDock(button, Dock.Right); line.Children.Add(button); }
        line.Children.Add(Says(text));
        return line;
    }

    // ---- how colours are taken

    const string Shorter = "In percent of the shorter side of the screen";

    void BuildSampling()
    {
        Range(output, "depth", "Depth of the band", 0.1, 50, 0.1, Tenth, s => Out(s, "depth", 10), v => Out("depth", v), s => s.Settings.Text("strategy") == "fixed", hint: Shorter, with: Strategies[1].Name);
        bool Adaptive(AmbientState s) => s.Settings.Text("strategy") == "adaptive";
        Range(output, "adaptive_min", "Thinnest band", 0.1, 50, 0.1, Tenth, s => Out(s, "adaptive_min", 3), v => Out(o => { o["adaptive_min"] = v; if (o.Number("adaptive_max", 20) < v) o["adaptive_max"] = v; }), Adaptive, hint: Shorter, with: Strategies[2].Name);
        Range(output, "adaptive_max", "Deepest band", 0.1, 50, 0.1, Tenth, s => Out(s, "adaptive_max", 20), v => Out(o => { o["adaptive_max"] = v; if (o.Number("adaptive_min", 3) > v) o["adaptive_min"] = v; }), Adaptive, hint: Shorter, with: Strategies[2].Name);
        BuildIdle();
        Range(output, "blur", "Blur the picture", 0, 10, 0.1, Tenth, s => Out(s, "blur", 0), v => Out("blur", v));
        Range(output, "min_luminance", "Never darker than (of 255)", 0, 255, 1, v => $"{v:0}", s => Out(s, "min_luminance", 0), v => Out("min_luminance", v));
    }

    void BuildSmoothing()
    {
        Pick(output, "smoothing_mode", "How changes are smoothed", Smoothing, s => s.Settings.Text("smoothing_mode"), id => Out("smoothing_mode", id));
        Range(output, "ema_alpha", "Share of the new picture", 5, 100, 1, Percent, s => Out(s, "ema_alpha", 0.35) * 100, v => Out("ema_alpha", Math.Round(v) / 100), Shares, hint: "Less is smoother", with: Smoothing[1].Name);
        Range(output, "scene_cut", "Change at once from a step of", 0, 255, 1, v => v >= 255 ? "Never" : $"{v:0}", s => Out(s, "scene_cut", 255), v => Out("scene_cut", v));
    }

    readonly UniformGrid idle = new() { Columns = 2, Margin = new(0, 0, -16, 0) };

    /// AMB-65: a value that does not count with what is chosen now: gray, without a control, and with what it counts with as its hint.
    void Idle(string key, string label, Func<AmbientState, string> say, Func<AmbientState, bool> when, string hint)
    {
        var (cell, value) = Told(label, hint);
        cell.Margin = new(0, 2, 16, 2);
        idle.Children.Add(cell);
        Shown(cell, false);
        bindings.Add((key, s => { value.Text = say(s); Shown(cell, when(s)); }));
    }

    /// A name and its value to read. The value is named, so that the settings search passes it over.
    static (DockPanel Line, TextBlock Value) Told(string label, string hint)
    {
        var (words, value) = (new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis }, new TextBlock { Name = "Value", Margin = new(8, 0, 0, 0) });
        foreach (var text in new[] { words, value }) { text.FontSize = 11.5; text.ToolTip = hint; text.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); }
        DockPanel.SetDock(value, Dock.Right);
        return (new() { Children = { value, words } }, value);
    }

    /// How the picture is taken: there is one way only, so it is told and not chosen.
    void BuildIdle()
    {
        var (capture, method) = Told("Capture", "Of the one window that is followed, or of the wallpaper. A capture of the whole display would have the floating windows in it");
        (method.Text, capture.Margin) = ("Windows Graphics Capture", new(0, 2, 0, 2));
        var all = new StackPanel { Margin = new(0, 4, 0, 4), Children = { idle, capture } };
        controls["idle"] = all;
        Only(all, _ => true);
        output.Children.Add(all);
    }

#if DEBUG
    /// The values that are only shown, as they are read.
    internal string[] IdleForVerification => [.. idle.Children.OfType<DockPanel>().Append(((Panel)controls["idle"]).Children[1]).OfType<DockPanel>().Where(l => l.IsVisible).Select(l => $"{((TextBlock)l.Children[1]).Text}: {((TextBlock)l.Children[0]).Text}")];
#endif

    static readonly string[] StandbyKeys = ["standby", "standby_brightness", "effect_center_x", "effect_center_y"];

    static bool Shares(AmbientState s) => s.Settings.Text("smoothing_mode") == "ema";

    void BuildStandby()
    {
        static bool Moves(AmbientState s) => s.Settings.Text("standby") is not ("hold" or "off" or null);
        Range(output, "standby_brightness", "Its brightness", 0, 100, 1, Percent, s => Out(s, "standby_brightness", 0.15) * 100, v => Out("standby_brightness", Math.Round(v) / 100), Moves);
        // AMB-58: the place can be set whichever effect is chosen
        Range(output, "effect_center_x", "Middle of the turning colours, from the left", 0, 100, 0.1, Tenth, s => Out(s, "effect_center_x", 0.5) * 100, v => Out("effect_center_x", Math.Round(v, 1) / 100));
        Range(output, "effect_center_y", "Middle of the turning colours, from the top", 0, 100, 0.1, Tenth, s => Out(s, "effect_center_y", 0.5) * 100, v => Out("effect_center_y", Math.Round(v, 1) / 100));
        var show = Act("standby_preview", "Show it on the lights", "Show the standby effect on the lights", () =>
        {
            if (State is { Testing: "standby" }) { Send("standby_preview", c => c.StopTestAsync()); return; }
            EndTest();
            var mine = test = new();
            Send("standby_preview", mine.ShowStandbyAsync);
        });
        show.HorizontalAlignment = HorizontalAlignment.Left;
        show.Margin = new(0, 2, 0, 6);
        output.Children.Add(show);
        ToolTipService.SetShowOnDisabled(show, true);
        bindings.Add(("", s =>
        {
            show.Content = s.Testing == "standby" ? "Stop showing it" : "Show it on the lights";
            bool saved = StandbyKeys.All(k => JsonNode.DeepEquals(s.Settings.At(k), read.Settings.At(k)));
            show.IsEnabled = saved || s.Testing == "standby";
            show.ToolTip = saved ? null : "The lights show it as it is saved. Save the changes first";
        }));
    }

    AmbientTest test; // these rows' own
    void EndTest() { test?.Dispose(); test = null; }

    void BuildReadyMade()
    {
        var open = Act("ready", "Ready-made values \u25BE", "Ready-made values for colours and smoothing", () => { });
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Margin = new(0, 2, 0, 6);
        var menu = new ContextMenu { PlacementTarget = open, Placement = PlacementMode.Bottom };
        foreach (var (name, _) in ReadyMade)
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => Out(o => { foreach (var (key, value) in ReadyMadeValues(name).ToArray()) o[key] = value?.DeepClone(); });
            menu.Items.Add(item);
        }
        open.ContextMenu = menu;
        open.Click += (_, _) => menu.IsOpen = true;
        output.Children.Add(open);
    }

    internal static IEnumerable<string> ReadyMadeNames => ReadyMade.Select(r => r.Name);

    internal static JsonObject ReadyMadeValues(string name)
    {
        var all = Standard();
        foreach (var (key, value) in ReadyMade.First(r => r.Name == name).Values) all[key] = value.DeepClone();
        if (name == "Standard") all["fullscreen_intensity"] = 50; // the others leave it
        return all;
    }

    // ---- levels in programs

    internal static JsonObject Profiles(JsonObject settings) => settings["fullscreen_profiles"] as JsonObject ?? (JsonObject)(settings["fullscreen_profiles"] = new JsonObject());

    /// How the engine knows a program: its file's name in small letters.
    internal static string ProgramKey(string text)
    {
        string name = Path.GetFileName(text.Trim().Trim('"')).ToLowerInvariant();
        return name.Length > 4 && name.EndsWith(".exe", StringComparison.Ordinal) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ? name : null;
    }

    void BuildPrograms()
    {
        programs.Children.Add(Heading("Levels in fullscreen programs"));
        Sized(program, ListWidthProperty);
        program.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(program, "Program with its own levels");
        controls["program"] = program;
        program.SelectionChanged += (_, _) => { if (!filling && program.SelectedItem is string now) { programNow = now; ShowState(); } };
        var choose = Row("Program", program);
        choose.ToolTip = "Known by its file's name, also after an update. When it leaves fullscreen on the main display, the usual levels are back";
        programs.Children.Add(choose);
        programs.Children.Add(programRows);
        Line(programs, "program_rest", _ => programNow == null ? null : "The level of all lights and that of each light count beside these.");
        var remove = Act("program_remove", "Remove", "Remove the program's levels", () => { string gone = programNow; Out(o => Profiles(o).Remove(gone)); });
        programs.Children.Add(new WrapPanel
        {
            Margin = new(0, 2, 0, 4),
            Children = { Act("program_add", "Add a program\u2026", "Add levels for a program by name", () => AddProgram(Ask("The program's file, like player.exe", ""))), Act("program_browse", "Browse\u2026", "Add levels for a program from its file", () => AddProgram(AskProgram())), remove },
        });
        lists.Add(s =>
        {
            string[] names = [.. (s.Settings.At("fullscreen_profiles") as JsonObject ?? []).Select(p => p.Key).Order(StringComparer.OrdinalIgnoreCase)];
            if (!names.Contains(programNow)) programNow = names.FirstOrDefault();
            Shown(choose, programNow != null);
            Shown(remove, programNow != null);
            if (!program.IsDropDownOpen)
            {
                if (program.ItemsSource is not string[] shown || !shown.SequenceEqual(names)) program.ItemsSource = names;
                program.SelectedItem = programNow;
            }
            Rebuild("program", programNow + "|" + string.Join("|", s.Levels.Lights.Select(l => l.Id + l.Name)), () => BuildProgramRows(s.Levels.Lights));
        });
    }

    void BuildProgramRows(AmbientLight[] lights)
    {
        programRows.Children.Clear();
        if (programNow is not { } name) return;
        foreach (var light in lights)
        {
            string id = light.Id, own = "program:use:" + id, level = "program:level:" + id;
            double? Level(AmbientState s) => s.Settings.At("fullscreen_profiles").At(name).Number(id);
            void Put(JsonObject o, double? value)
            {
                var all = Profiles(o);
                var levels = all[name] as JsonObject ?? (JsonObject)(all[name] = new JsonObject());
                if (value is { } v) levels[id] = v; else levels.Remove(id);
            }
            var line = new DockPanel { Margin = new(0, 2, 0, 0) };
            var (glyph, kind) = AmbientDevicesTab.Sign(light, State?.Device(id));
            var sign = new TextBlock { Text = glyph, ToolTip = kind, FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, Width = 22, VerticalAlignment = VerticalAlignment.Center };
            var common = new TextBlock { VerticalAlignment = VerticalAlignment.Center, ToolTip = "The level in fullscreen programs counts" };
            common.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            controls["program:common:" + id] = common;
            var gone = Gone("program:gone:" + id);
            gone.Margin = new(8, 0, 12, 0);
            DockPanel.SetDock(sign, Dock.Left); DockPanel.SetDock(common, Dock.Right); DockPanel.SetDock(gone, Dock.Right);
            line.Children.Add(sign); line.Children.Add(common); line.Children.Add(gone);
            programRows.Children.Add(line);
            var use = Check(line, own, light.Name, s => Level(s) != null, on => { double start = State.Levels.Fullscreen; Out(o => Put(o, on ? start : null)); });
            AutomationProperties.SetName(controls[own], $"{light.Name}: a level of its own in {name}");
            bindings.Add((own, s => Connected(use, gone, !s.Away(s.Levels.Lights.FirstOrDefault(l => l.Id == id) ?? light))));
            bindings.Add((own, s => { common.Text = Percent(s.Levels.Fullscreen); Shown(common, Level(s) == null); }));
            Range(programRows, level, "Level", 0, 100, 1, Percent, s => Level(s) ?? s.Levels.Fullscreen, v => Out(o => Put(o, v)), s => Level(s) != null);
            AutomationProperties.SetName(controls[level], $"{light.Name}: level in {name}");
        }
    }

    void AddProgram(string text)
    {
        if (text == null) return;
        if (ProgramKey(text) is not { } name) { Problem("A program is named by its file, like player.exe."); return; }
        programNow = name;
        Out(o => { var all = Profiles(o); if (!all.ContainsKey(name)) all[name] = new JsonObject(); });
    }

    // ---- programs the warm screen leaves out

    void BuildLeftOut()
    {
        Check(screenOptions, Leaving, "Pause for chosen programs", s => s.Screen.Settings.Yes(Leaving), on => Warm(j => j[Leaving] = on));
        left.Children.Add(leftRows);
        left.Children.Add(new WrapPanel { Margin = new(0, 2, 0, 6), Children = { Act("left_add", "Add a program\u2026", "Add a program the warm screen pauses for", () => { if (AskProgram() is { } path) LeaveOut(false, path); }),
            Act("left_type", "Edit as text\u2026", "Type, paste or change the paths of the programs the warm screen pauses for", () => { if (AskLines("One path in each line, like C:\\Films\\player.exe", string.Join("\n", LeftOut(State))) is { } paths) LeaveOut(true, paths.Split('\n')); }) } });
        screenOptions.Children.Add(left);
        lists.Add(s =>
        {
            string[] paths = LeftOut(s);
            Rebuild("left", string.Join("|", paths), () =>
            {
                leftRows.Children.Clear();
                foreach (string path in paths)
                {
                    var line = Line(Path.GetFileName(path), Act("left:" + path, "Remove", "No longer pause for " + Path.GetFileName(path), () => Warm(j => j[Left] = Paths(j, path, null))));
                    line.ToolTip = path;
                    leftRows.Children.Add(line);
                }
            });
        });
    }

    internal static JsonArray Paths(JsonObject settings, string without, string with)
    {
        var all = new JsonArray([.. (settings[Left] as JsonArray ?? []).Where(p => !string.Equals(p.Text(PathKey), without, StringComparison.OrdinalIgnoreCase)).Select(p => p.DeepClone())]);
        if (with != null) all.Add((JsonNode)new JsonObject { [PathKey] = with });
        return all;
    }

    internal const int MostLeft = 200;

    internal static string[] LeftOut(AmbientState s) => [.. (s.Screen.Settings.At(Left) as JsonArray ?? []).Select(p => p.Text(PathKey)).Where(p => !string.IsNullOrEmpty(p))];

    /// whole: these are all of them from now on; else they come to those there are.
    void LeaveOut(bool whole, params string[] paths)
    {
        string[] typed = [.. paths.Select(p => p.Trim().Trim('"')).Where(p => p != "")];
        if (typed.FirstOrDefault(p => !Path.IsPathFullyQualified(p) || ProgramKey(p) == null) is { } wrong) { Problem($"\u201C{wrong}\u201D is not the whole path of a program, like C:\\Films\\player.exe. Nothing was changed."); return; }
        // as Windows writes it, or it would never be the path of a program that runs
        string[] all = [.. typed.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)];
        if ((whole ? all : LeftOut(State).Union(all, StringComparer.OrdinalIgnoreCase)).Count() > MostLeft) { Problem($"There can be {MostLeft} programs at most. Nothing was changed."); return; }
        Warm(j =>
        {
            if (whole) j[Left] = new JsonArray([.. (j[Left] as JsonArray ?? []).Where(p => all.Contains(p.Text(PathKey), StringComparer.OrdinalIgnoreCase)).Select(p => p.DeepClone())]);
            foreach (string path in all.Where(p => !whole || !((JsonArray)j[Left]).Any(o => string.Equals(o.Text(PathKey), p, StringComparison.OrdinalIgnoreCase)))) j[Left] = Paths(j, path, path);
        });
    }

    /// What LightBulb has beside its main settings.
    void BuildScreenDetails()
    {
        Range(screenOptions, "lead", "Part of the change by daylight", 0, 100, 1, Percent, s => s.Screen.Settings.Number("ConfigurationTransitionOffset", 0) * 100,
            v => Warm(j => j["ConfigurationTransitionOffset"] = Math.Round(v) / 100));
        Range(screenOptions, "gentle", "Longest smooth change", 0, 60, 1, v => $"{v:0} s", s => TimeSpan.TryParse(s.Screen.Settings.Text("ConfigurationSmoothingMaxDuration"), CultureInfo.InvariantCulture, out var t) ? t.TotalSeconds : 5,
            v => Warm(j => j["ConfigurationSmoothingMaxDuration"] = TimeSpan.FromSeconds(Math.Round(v)).ToString("hh\\:mm\\:ss")), s => s.Screen.Settings.Yes("IsConfigurationSmoothingEnabled"));
        foreach (var (key, label) in new[] { ("IsDefaultToDayConfigurationEnabled", "Day colours while paused"), ("IsGammaPollingEnabled", "Set again when another program changes the screen's colours") })
            Check(screenOptions, key, label, s => s.Screen.Settings.Yes(key), on => Warm(j => j[key] = on));
    }

    // ---- shortcuts

    void BuildShortcuts()
    {
        shortcuts.Children.Add(Heading("Shortcuts for the warm screen"));
        foreach (var (key, label) in Shortcuts)
        {
            var box = new TextBox { Width = 160, IsReadOnly = true, IsReadOnlyCaretVisible = false, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Press the shortcut: a letter, digit, arrow, Space or function key, with or without Ctrl, Alt, Shift and Win. A key alone no longer reaches other programs. Backspace clears it" }.Styled();
            object usual = box.ToolTip;
            Bind(key, box, "Shortcut: " + label, s =>
            {
                bool odd = AmbientShortcut.IsUnread(s.Screen.Settings.At(key));
                box.Text = odd ? "Not usable" : AmbientShortcut.Text(s.Screen.Settings.At(key));
                box.ToolTip = odd ? "The stored shortcut has a key that is not known here. It is kept until you press another one, or Backspace to clear it" : usual;
            });
            box.PreviewKeyDown += (_, e) =>
            {
                e.Handled = true;
                var pressed = e.Key == Key.System ? e.SystemKey : e.Key;
                if (pressed is Key.Tab or Key.Escape) { e.Handled = false; return; }
                if (pressed is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return; // more is to come
                string text = pressed == Key.Back ? "" : AmbientShortcut.Text(Keyboard.Modifiers, KeyInterop.VirtualKeyFromKey(pressed));
                if (text == null) Problem("This key cannot be a shortcut. Choose a letter, digit, arrow, Space or function key.");
                else if (text != box.Text) SetShortcut(key, text);
            };
            shortcuts.Children.Add(Row(label, box));
        }
        var taken = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 4) };
        controls["shortcut_error"] = taken;
        shortcuts.Children.Add(taken);
        bindings.Add(("", s => { taken.Text = AmbientShortcut.Refused(s.Screen.ShortcutError, Shortcuts); Shown(taken, taken.Text.Length > 0); }));
    }

    internal void SetShortcut(string key, string text)
    {
        var taken = Shortcuts.FirstOrDefault(o => text.Length > 0 && o.Key != key && AmbientShortcut.Text(State?.Screen.Settings.At(o.Key)) == text);
        if (taken.Key != null) Problem($"{text} is \u201C{taken.Label}\u201D already.");
        else Warm(j => j[key] = AmbientShortcut.Write(text, State is { Own: false }));
    }

    // ---- keep awake's intervals

    void BuildIntervals()
    {
        spans.Children.Add(new TextBlock { Text = "Times to choose from", Margin = new(0, 6, 0, 2) });
        spans.Children.Add(spanRows);
        spans.Children.Add(new WrapPanel { Margin = new(0, 2, 0, 4), Children = { Act("span_add", "Add a time\u2026", "Add a time to keep awake for", () => AddInterval(Ask("Minutes, or hours:minutes", "90"))) } });
        awake.Children.Add(spans);
        OwnOnly(spans);
        lists.Add(s => Rebuild("span", string.Join("|", s.Awake.Intervals.Select(i => i.Label + i.Seconds)), () =>
        {
            spanRows.Children.Clear();
            foreach (var span in s.Awake.Intervals)
            {
                var remove = Act("span:" + span.Seconds, "Remove", "Remove " + span.Label, () => Intervals(all => [.. all.Where(i => i != span)]));
                remove.IsEnabled = s.Awake.Intervals.Length > 1; // one has to stay
                spanRows.Children.Add(Line(span.Label, remove));
            }
        }));
    }

    void Intervals(Func<AmbientInterval[], AmbientInterval[]> change)
    {
        if (State != null) { var next = change(State.Awake.Intervals); Send("span", c => c.IntervalsAsync(next)); }
    }

    internal static AmbientInterval Interval(string text)
    {
        var parts = text.Trim().Split(':');
        int hours = 0;
        if (parts.Length is < 1 or > 2 || !int.TryParse(parts[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) || parts.Length == 2 && (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hours) || minutes > 59)) return null;
        long all = hours * 60L + minutes;
        if (all is < 1 or > 7 * 24 * 60) return null;
        static string Many(long n, string what) => n == 1 ? "1 " + what : $"{n} {what}s";
        string label = all < 60 ? Many(all, "minute") : all % 60 == 0 ? Many(all / 60, "hour") : Many(all / 60, "hour") + " " + Many(all % 60, "minute");
        return new(label, all * 60);
    }

    void AddInterval(string text)
    {
        if (text == null) return;
        if (Interval(text) is not { } span) { Problem($"\u201C{text}\u201D is not a time from 1 minute to 7 days. Write it as 90 or 1:30."); return; }
        Intervals(all => [.. all.Where(i => i.Seconds != span.Seconds).Append(span).OrderBy(i => i.Seconds)]);
    }

    // ---- network lights

    void BuildNetwork()
    {
        network.Children.Add(Heading("Lights on the network"));
        network.Children.Add(networkRows);
        var find = Act("find", "Find lights", "Find lights on the network", () => { });
        find.Click += async (_, _) => await FindAsync(find);
        var add = Act("add_light", "Add by address \u25BE", "Add a network light by its address", () => { });
        var menu = new ContextMenu { PlacementTarget = add, Placement = PlacementMode.Bottom };
        foreach (string kind in new[] { "govee", "nanoleaf" })
        {
            var item = new MenuItem { Header = AmbientFound.KindName(kind) };
            item.Click += (_, _) => { if (Ask("Address of the light, like 192.168.1.20", "") is { } address) AddLight(kind, address); };
            menu.Items.Add(item);
        }
        add.ContextMenu = menu;
        add.Click += (_, _) => menu.IsOpen = true;
        network.Children.Add(new WrapPanel { Margin = new(0, 2, 0, 4), Children = { find, add } });
        network.Children.Add(foundRows);
        page.Children.Add(network);
        OwnOnly(network);
        lists.Add(s =>
        {
            var mine = (s.Devices ?? []).Where(d => d.Network != null).ToArray();
            string Name(AmbientDevice d) => s.Levels.Lights.FirstOrDefault(l => l.Id == d.Id)?.Name ?? AmbientFound.KindName(d.Network.Kind);
            Rebuild("light", string.Join("|", mine.Select(d => d.Id + Name(d) + d.Network.Address).Concat(s.Unpaired.Select(l => "pair" + l.Id + l.Light.Address))), () =>
            {
                networkRows.Children.Clear();
                foreach (var (id, light) in s.Unpaired) // AMB-64: after a restore on another PC
                {
                    string name = s.Levels.Lights.FirstOrDefault(l => l.Id == id)?.Name ?? AmbientFound.KindName(light.Kind);
                    networkRows.Children.Add(Line($"{name} \u00B7 {light.Address} \u00B7 has to be paired on this PC", Act("light:pair:" + id, "Pair\u2026", "Pair " + name, () => PairLight(id)),
                        Act("light:" + id, "Remove", "Remove " + name, () => Send("light", c => c.RemoveLightAsync(id)))));
                }
                foreach (var light in mine)
                    networkRows.Children.Add(Line($"{Name(light)} \u00B7 {(light.Network.Address.Length > 0 ? light.Network.Address : "not found yet")}", Act("light:" + light.Id, "Remove", "Remove " + Name(light), () => Send("light", c => c.RemoveLightAsync(light.Id)))));
            });
        });
    }

    async Task FindAsync(Button find)
    {
        (find.IsEnabled, find.Content) = (false, "Looking\u2026");
        foundRows.Children.Clear();
        AmbientFound[] found = null;
        var at = State?.At; // they are added to the program that has found them
        try { found = await AmbientClient.For(at).FindLightsAsync(); }
        catch (InvalidOperationException error) { Problem(error.Message); }
        finally { (find.IsEnabled, find.Content) = (true, "Find lights"); }
        if (found == null) return;
        var fresh = found.Where(f => !f.Added).ToArray();
        if (fresh.Length == 0) { foundRows.Children.Add(Says(found.Length == 0 ? "No light answered." : "Every light that answered is added already.")); return; }
        foreach (var light in fresh)
        {
            var add = light.Again is { } id ? Act("found:" + light.Address, "Pair\u2026", "Pair " + light.Say, () => PairLight(id, at))
                : Act("found:" + light.Address, "Add", "Add " + light.Say, () => AddLight(light.Kind, light.Address, at));
            add.IsEnabled = light.Usable;
            if (!light.Usable) add.Content = "Not supported";
            foundRows.Children.Add(Line($"{light.Say} \u00B7 {light.Address}", add));
        }
    }

    void AddLight(string kind, string address, AmbientEndpoint at = null)
    {
        if (!IPAddress.TryParse(address.Trim(), out _)) { Problem($"\u201C{address}\u201D is not an address. Write it as 192.168.1.20."); return; }
        int sections = 0;
        // a strip does not tell how many sections it has
        if (kind == "nanoleaf" && (Ask("How many sections the strip has. Hold its power button until it flashes, then press Add.", "", "Add") is not { } text || !int.TryParse(text, out sections))) return;
        Send("light", async c => { await c.AddLightAsync(kind, address.Trim(), sections); foundRows.Children.Clear(); }, at);
    }

    /// It keeps its place in the light map and its levels.
    void PairLight(string id, AmbientEndpoint at = null)
    {
        if (Sure("Pair the light with this PC?", "Hold its power button until it flashes, then press Pair.", "Pair"))
            Send("light", async c => { await c.PairLightAsync(id); foundRows.Children.Clear(); }, at);
    }

    bool Sure(string question, string detail, string yes)
    {
#if DEBUG
        if (AskTextForVerification != null) return Asking(() => AskTextForVerification(question)) != null;
#endif
        return Asking(() => PromptDialog.Choose(Window.GetWindow(this), question, detail, yes, "Cancel") == 0 ? yes : null) != null;
    }

    // ---- AMB-56: where the light program that answers keeps its files

    readonly StackPanel files = new();
    readonly TextBlock folder = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) };
    (AmbientEndpoint At, bool Own) folderOf;

    /// Pathweft's own, whichever light program runs.
    internal static readonly (string Key, string Label, string Hint)[] Switches =
    [
        (Thermals.ThermalsSettings.LightsLevelsKey, "Quick controls open with the levels of the lights", "Back leads to the tiles, Esc closes them"),
        (Thermals.ThermalsSettings.LightsTrayKey, "A double click on Pathweft's icon opens the Lights page", null),
        (Thermals.ThermalsSettings.LightsWindowKey, "The lights end with Pathweft's window", "Closing the window ends them, also when Pathweft stays in the notification area; opening it starts them"),
    ];

    void BuildFiles()
    {
        files.Children.Add(Heading("Notification area and window"));
        foreach (var (key, label, hint) in Switches) Own(key, label, hint);
        files.Children.Add(Heading("Files of the light program"));
        var line = Line("", Act("folder", "Open", "Open the folder of the settings", () => OpenFolder(null)), Act("folder_log", "Open the logs", "Open the folder of the logs", () => OpenFolder("logs")));
        line.Children.RemoveAt(line.Children.Count - 1);
        line.Children.Add(folder);
        controls["folder_path"] = folder;
        files.Children.Add(line);
        page.Children.Add(files);
        bindings.Add(("", s => _ = ShowFolderAsync(s)));
    }

    /// A setting of Pathweft's own, whichever light program runs.
    void Own(string key, string label, string hint)
    {
        var box = new CheckBox { Content = label, ToolTip = hint, Margin = new(0, 4, 0, 6) };
        Bind(key, box, label, _ =>
        {
            var now = Thermals.ThermalsSettings.Read();
            box.IsChecked = key == Thermals.ThermalsSettings.LightsLevelsKey ? now.LightsLevels : key == Thermals.ThermalsSettings.LightsTrayKey ? now.LightsTray : now.LightsWindow;
        });
        box.Click += (_, _) =>
        {
            try { AmbientPlace.Keep(key, box.IsChecked == true); problem = null; ShowState(); }
            catch (InvalidOperationException error) { Problem(error.Message); } // and the box shows what is stored
        };
        files.Children.Add(box);
    }

    async Task ShowFolderAsync(AmbientState state)
    {
        var now = (state.At, state.Own);
        if (folderOf == now && folder.Text != "") return;
        folderOf = now;
        string path = await AmbientPlace.FolderAsync(state);
        if (folderOf != now) return;
        folder.Text = path ?? "Not known";
        folder.ToolTip = path;
    }

    void OpenFolder(string part)
    {
        if (folder.ToolTip is not string path) return;
        problem = AmbientPlace.Open(part == null ? path : Path.Combine(path, part), part == null ? "The folder is not there." : "There is no log yet.");
        ShowState();
    }

    // ---- questions

    void Problem(string text)
    {
        problem = text;
        ShowState();
        notes.BringIntoView();
    }

    string Ask(string label, string start, string ok = "Add")
    {
#if DEBUG
        if (AskTextForVerification != null) return Asking(() => AskTextForVerification(label));
#endif
        return Asking(() => PromptDialog.Ask(Window.GetWindow(this), "Lights", label, start, ok, true));
    }

    string AskLines(string label, string now)
    {
#if DEBUG
        if (AskTextForVerification != null) return AskTextForVerification(label + "\n" + now);
#endif
        return Asking(() => PromptDialog.Ask(Window.GetWindow(this), "Warm screen", label, now, "Apply", false, multiline: true));
    }

    string AskProgram()
    {
#if DEBUG
        if (AskProgramForVerification != null) return AskProgramForVerification();
#endif
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose a program", Filter = "Programs (*.exe)|*.exe" };
        return Asking(() => dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null);
    }
}
