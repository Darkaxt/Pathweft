#if DEBUG
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FileExplorer.Ambient;
using FileExplorer.Thermals;

namespace FileExplorer;

// AMB-10, AMB-22 to AMB-24, AMB-29 (docs/AMBILIGHT.md): what Settings, Lights has for Pathweft's own engine, against FakeLightProgram.
public partial class MainWindow
{
    /// Settings, Lights with one of its rows after the other.
    sealed class AmbientRows(SettingsWindow window, FakeLightProgram fake)
    {
        internal readonly SettingsWindow Window = window;
        internal readonly FakeLightProgram Fake = fake;
        internal AmbientSettings Page => Window.AmbientForVerification;
        internal T Get<T>(string key) where T : FrameworkElement => Page.ControlForVerification<T>(key);
        internal bool Shown(string key) => Get<FrameworkElement>(key) is { IsVisible: true };
        internal async Task Settled()
        {
            await AmbientUntil(() => Page.QuietForVerification);
            await Page.RefreshAsync();
            await Window.Dispatcher.InvokeAsync(Window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        }
        /// With Save, when what was done is a draft.
        internal async Task Kept() { await AmbientSaved(Page); await Settled(); }
        internal async Task Click(string key) { AmbientClick(Get<Button>(key)); await Kept(); }
        internal async Task Tick(string key) { AmbientTick(Get<CheckBox>(key)); await Kept(); }
        internal async Task Slide(string key, double to) { Get<Slider>(key).Value = to; await Kept(); }
        internal void Pick(string key, string id) { var box = Get<ComboBox>(key); box.SelectedItem = box.Items.OfType<AmbientSettings.Choice>().First(c => c.Id == id); }
        internal async Task Choose(string key, string id) { Pick(key, id); await Kept(); }
        internal async Task FromMenu(string key, string item) { AmbientItem(Get<Button>(key).ContextMenu, item).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await Kept(); }
        internal JsonNode Out => Fake.Read(s => s["settings"]);
        internal JsonNode Warm => Fake.Read(s => s["screen"]["settings"]);
        internal bool Says(string words) => Page.NotesForVerification.Any(n => n.Contains(words, StringComparison.OrdinalIgnoreCase));
    }

    async Task VerifyAmbientLists(Action<bool, string> check)
    {
        AmbientDrafts.RenewForVerification();
        SettingsWindow.ResetLightsCacheForVerification();
        using var fake = new FakeLightProgram();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        AmbientOwner.LampsForVerification = () => [new("d1", "Mouse", "mouse", 8, true, true, null, 0x046D)];
        var settings = new SettingsWindow(this);
        HiddenTrialPresentation.Prepare(settings);
        var rows = new AmbientRows(settings, fake);
        try
        {
            settings.Show(); await settings.LightsOfferForVerification; settings.Body.Visibility = Visibility.Visible;
            settings.SelectLights();
            await AmbientUntil(() => rows.Page is { IsVisible: true, State: not null });
            await rows.Settled();
            string[] added = ["ready", "blur", "min_luminance", "smoothing_mode", "scene_cut", "program_add", "left_add", "ToggleHotKey", "span_add", "lead", "gentle", "IsGammaPollingEnabled", "find", "add_light"];
            string[] ownOnly = ["span_add", "find", "add_light"];
            var early = added.Where(k => rows.Shown(k) == ownOnly.Contains(k)).ToArray();
            check(early.Length == 0 && rows.Shown("smoothing"), "AMB-36 with the OpenRGB light program everything is offered but the lights on the network and the times to choose from, which it does not have: " + string.Join(", ", early));
            async Task<bool> Found(string words)
            {
                settings.SettingsSearchBox.Text = words;
                await Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle); await Task.Delay(300);
                return settings.SearchResultsForVerification.Any(h => h.Page == SettingsWindow.SettingsPage.Lights);
            }
            check(await Found("Shortcuts for the warm screen") && !await Found("Lights on the network") && !await Found("Times to choose from"), "AMB-36 Settings search finds what is there and nothing that is not");
            settings.SettingsSearchBox.Text = "";
            string stored = rows.Warm.At("ToggleHotKey").ToJsonString();
            rows.Page.SetShortcut("ToggleHotKey", "Win+Shift+F2"); await rows.Kept();
            bool meta = rows.Warm.Text("ToggleHotKey") == "Meta+Shift+F2" && rows.Get<TextBox>("ToggleHotKey").Text == "Shift+Win+F2" || rows.Get<TextBox>("ToggleHotKey").Text == "Win+Shift+F2";
            rows.Page.SetShortcut("ToggleHotKey", ""); await rows.Kept();
            check(meta && rows.Warm.Text("ToggleHotKey") == "", "AMB-36 a shortcut is written as the OpenRGB light program reads it");
            fake.Change(s => { s["screen"]["settings"]["ToggleHotKey"] = JsonNode.Parse(stored); s["screen"]["hotkey_error"] = "ToggleHotKey is used by another program"; });
            await rows.Settled();
            check(rows.Page.ControlForVerification<TextBlock>("shortcut_error") is { IsVisible: true, Text: var why } && why.Contains("used by another program") && !why.Contains("ToggleHotKey"), "AMB-42 a shortcut that Windows does not give is named in words");
            fake.Change(s => s["screen"]["hotkey_error"] = "");
            fake.MakeOwn();
            await rows.Settled(); await rows.Settled();
            check(!AmbientDrafts.Shared.Changed, "AMB-52 what the light program has is no draft");
            var missing = added.Where(k => !rows.Shown(k)).ToArray();
            check(missing.Length == 0, "AMB-29 Pathweft's own engine has them all: missing " + string.Join(", ", missing));
            check(rows.Says("set Desk mouse too"), "AMB-22 a light that both sides set is named: " + string.Join("; ", rows.Page.NotesForVerification));
            double edge = added.Max(k => { var c = rows.Get<FrameworkElement>(k); return c.TransformToAncestor(rows.Page).Transform(new Point(c.ActualWidth, 0)).X; });
            check(edge <= rows.Page.ActualWidth + 0.5, $"AMB-29 nothing runs past the edge of the page: {edge:0} of {rows.Page.ActualWidth:0}");
            WholePagePicture(settings, "settings-ambient-own");

            await VerifyAmbientSampling(rows, check);
            await VerifyAmbientPrograms(rows, check);
            await VerifyAmbientOverlap(rows, check);
            await VerifyAmbientWarmDetails(rows, check);
            await VerifyAmbientSpans(rows, check);
            await VerifyAmbientNetwork(rows, check);
            await VerifyAmbientOwnSettings(rows, check);

            foreach (string words in new[] { "Shortcuts for the warm screen", "Lights on the network", "Levels in fullscreen programs", "Times to choose from", "Ready-made values" })
            {
                settings.SettingsSearchBox.Text = words;
                await Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle);
                check(await AmbientUntil(() => settings.SearchResultsForVerification.Any(h => h.Page == SettingsWindow.SettingsPage.Lights)), "AMB-29 Settings search finds: " + words);
            }
            settings.SettingsSearchBox.Text = "";
        }
        finally { AmbientOwner.LampsForVerification = null; settings.Close(); AmbientDrafts.RenewForVerification(); }
    }

    /// AMB-51, AMB-53, AMB-54, AMB-56: what Pathweft itself keeps, and where the light program keeps its files.
    static async Task VerifyAmbientOwnSettings(AmbientRows rows, Action<bool, string> check)
    {
        static bool[] Kept() { var now = ThermalsSettings.Read(); return [now.LightsLevels, now.LightsTray, now.LightsWindow]; }
        string[] keys = [ThermalsSettings.LightsLevelsKey, ThermalsSettings.LightsTrayKey, ThermalsSettings.LightsWindowKey];
        try
        {
            bool off = Kept().All(k => !k) && keys.All(k => rows.Get<CheckBox>(k) is { IsVisible: true, IsChecked: false });
            rows.Fake.Take();
            var on = new List<string>();
            foreach (string key in keys) { await rows.Tick(key); on.Add(string.Concat(Kept().Select(k => k ? "1" : "0"))); }
            check(off && on.SequenceEqual(["100", "110", "111"]) && rows.Fake.Take().Length == 0, "AMB-54 the three choices for the notification area and the window are off at first, each by itself, and are Pathweft's own: " + string.Join(" ", on));
        }
        finally { foreach (string key in keys) ThermalsSettings.Set(key, false); }
        var opened = new List<string>();
        AmbientPlace.OpenForVerification = opened.Add;
        try
        {
            await AmbientUntil(() => rows.Get<TextBlock>("folder_path").Text == AmbientEngine.Folder);
            await rows.Click("folder"); await rows.Click("folder_log");
            check(rows.Get<TextBlock>("folder_path").Text == AmbientEngine.Folder && opened.SequenceEqual([AmbientEngine.Folder, System.IO.Path.Combine(AmbientEngine.Folder, "logs")]), "AMB-56 the folder of the settings and that of the logs are named and opened");
        }
        finally { AmbientPlace.OpenForVerification = null; }
    }

    static async Task VerifyAmbientSampling(AmbientRows rows, Action<bool, string> check)
    {
        bool none = !rows.Shown("depth") && !rows.Shown("adaptive_min");
        check(rows.Page.IdleForVerification.SequenceEqual(AmbientIdleTimed), "AMB-65 Settings tells the values that do not count now too: " + string.Join("; ", rows.Page.IdleForVerification));
        await rows.Choose("strategy", "fixed"); await rows.Slide("depth", 22);
        bool band = rows.Shown("depth") && !rows.Shown("adaptive_min") && rows.Out.Number("depth") == 22;
        await rows.Choose("strategy", "adaptive"); await rows.Slide("adaptive_min", 25);
        bool pushed = rows.Out.Number("adaptive_min") == 25 && rows.Out.Number("adaptive_max") == 25;
        await rows.Slide("adaptive_max", 10);
        check(none && band && pushed && rows.Out.Number("adaptive_min") == 10 && rows.Out.Number("adaptive_max") == 10, "AMB-29 a band has its depth only where it is used, and its two ends never cross");
        await rows.Slide("depth", 22); await rows.Choose("strategy", "fixed");
        AmbientLeave(rows.Get<TextBox>("depth.value"), "0.3"); await rows.Kept();
        bool typed = rows.Out.Number("depth") == 0.3;
        AmbientLeave(rows.Get<TextBox>("depth.value"), "900"); await rows.Kept();
        check(typed && rows.Out.Number("depth") == 50, "AMB-38 a value can be typed, down to a tenth, and stays in its range");
        await rows.Choose("strategy", "adaptive");
        await rows.Slide("blur", 2.5); await rows.Slide("min_luminance", 20); await rows.Slide("scene_cut", 100);
        check(rows.Out.Number("blur") == 2.5 && rows.Out.Number("min_luminance") == 20 && rows.Out.Number("scene_cut") == 100, "AMB-29 blur, the darkest level and the step for a sudden change are written");
        bool time = rows.Shown("smoothing") && !rows.Shown("ema_alpha");
        await rows.Choose("smoothing_mode", "ema"); await rows.Slide("ema_alpha", 40);
        check(time && !rows.Shown("smoothing") && rows.Out.Number("ema_alpha") == 0.4 && rows.Out.Text("smoothing_mode") == "ema", "AMB-29 each way of smoothing has its own value");

        bool hidden = !rows.Shown("standby_brightness") && rows.Shown("effect_center_x") && rows.Get<Button>("standby_preview") is { IsVisible: true, IsEnabled: true };
        rows.Pick("standby", "rotate"); await rows.Settled();
        hidden &= !rows.Get<Button>("standby_preview").IsEnabled;
        await rows.Kept(); await rows.Slide("standby_brightness", 30); await rows.Slide("effect_center_x", 25); await rows.Slide("effect_center_y", 75);
        bool written = rows.Out.Number("standby_brightness") == 0.3 && rows.Out.Number("effect_center_x") == 0.25 && rows.Out.Number("effect_center_y") == 0.75;
        await rows.Click("standby_preview");
        bool shows = rows.Fake.Read(s => s).Text("test_mode") == "standby" && rows.Get<Button>("standby_preview").Content as string == "Stop showing it";
        await rows.Click("standby_preview");
        check(hidden && written && shows && rows.Fake.Read(s => s).Text("test_mode") == "none", "AMB-29 AMB-58 an effect that moves has its brightness, its middle can always be set, and it can be shown on the lights once it is saved, and stopped");

        var before = (JsonObject)rows.Out;
        AmbientItem(rows.Get<Button>("ready").ContextMenu, "Cinema").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await rows.Settled();
        check(JsonNode.DeepEquals(before, rows.Out) && rows.Get<Slider>("blur").Value == 2, "AMB-52 ready-made values are a draft too");
        await rows.Kept();
        var (now, wanted) = ((JsonObject)rows.Out, AmbientSettings.ReadyMadeValues("Cinema"));
        bool same = wanted.All(p => p.Value.ToJsonString() == now[p.Key]?.ToJsonString());
        bool rest = before.Where(p => !wanted.ContainsKey(p.Key)).All(p => JsonNode.DeepEquals(p.Value, now[p.Key]));
        check(same && rest && now.Text("strategy") == "adaptive" && now.Number("blur") == 2 && now.At("fullscreen_profiles").At("player.exe") != null, "AMB-29 ready-made values replace colours and smoothing, and nothing else");
        await rows.FromMenu("ready", "Standard");
        check(rows.Out.Text("strategy") == "mapped" && rows.Out.Number("blur") == 0 && rows.Out.Number("fullscreen_intensity") == 50 && rows.Fake.Read(s => s["intensity"]).Number("fullscreen") == 50, "AMB-29 the standard values lead back");
    }

    static async Task VerifyAmbientPrograms(AmbientRows rows, Action<bool, string> check)
    {
        JsonNode Levels(string program) => rows.Out.At("fullscreen_profiles").At(program);
        bool read = rows.Get<ComboBox>("program").SelectedItem as string == "player.exe" && rows.Get<CheckBox>("program:use:l1").IsChecked == true && rows.Get<Slider>("program:level:l1").Value == 40 && !rows.Shown("program:level:l3");
        await rows.Slide("program:level:l1", 55); await rows.Tick("program:use:l3");
        double common = rows.Fake.Read(s => s["intensity"]).Number("fullscreen") ?? -1; // a level of its own begins with it
        bool changed = Levels("player.exe").Number("l1") == 55 && Levels("player.exe").Number("l3") == common && rows.Shown("program:level:l3");
        await rows.Tick("program:use:l1");
        check(read && changed && Levels("player.exe").At("l1") == null, "AMB-29 a program has a level for each light, or the common one: " + $"{read} {changed} {Levels("player.exe")?.ToJsonString()}, common {common}");
        rows.Page.AskTextForVerification = _ => "\"C:\\Games\\Big Game.EXE\"";
        await rows.Click("program_add");
        bool more = Levels("big game.exe") is JsonObject { Count: 0 } && rows.Get<ComboBox>("program").SelectedItem as string == "big game.exe";
        rows.Page.AskTextForVerification = _ => "notepad";
        await rows.Click("program_add");
        bool refused = rows.Says("named by its file") && ((JsonObject)rows.Out.At("fullscreen_profiles")).Count == 2;
        rows.Page.AskProgramForVerification = () => null;
        rows.Fake.Take(); await rows.Click("program_browse");
        bool cancelled = rows.Fake.Take().Length == 0;
        await rows.Click("program_remove");
        check(more && refused && cancelled && Levels("big game.exe") == null && rows.Get<ComboBox>("program").SelectedItem as string == "player.exe", "AMB-29 a program is added by its file's name and removed; anything else is refused in words");
        check(AmbientSettings.ProgramKey(" Player.EXE ") == "player.exe" && AmbientSettings.ProgramKey(".exe") == null && AmbientSettings.ProgramKey("") == null, "AMB-29 programs are known by their file's name in small letters");
    }

    /// Asked for while an older answer is still on its way.
    static async Task VerifyAmbientOverlap(AmbientRows rows, Action<bool, string> check)
    {
        double fps = rows.Out.Number("fps", 15);
        TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        (rows.Fake.Holding, rows.Fake.Hold) = (false, hold);
        var first = rows.Page.RefreshAsync();
        bool held = await AmbientUntil(() => rows.Fake.Holding);
        rows.Fake.Change(s => s["settings"]["fps"] = 31);
        var second = rows.Page.RefreshAsync();
        rows.Fake.Hold = null; hold.SetResult();
        await first; await second;
        double shown = rows.Page.State.Settings.Number("fps", 0);
        rows.Fake.Change(s => s["settings"]["fps"] = fps);
        await rows.Settled();
        check(held && shown == 31, $"AMB-52 what is asked for while an older answer is on its way is what is there now: {shown}");
    }

    static async Task VerifyAmbientWarmDetails(AmbientRows rows, Action<bool, string> check)
    {
        int Left() => ((JsonArray)rows.Warm.At("WhitelistedApplications")).Count;
        rows.Page.AskProgramForVerification = () => "C:/Games/other.exe"; await rows.Click("left_add");
        rows.Page.AskProgramForVerification = () => "c:/games/OTHER.exe"; await rows.Click("left_add");
        bool once = Left() == 2;
        await rows.Click("left:C:/Films/player.exe");
        bool removed = Left() == 1 && rows.Warm.At("WhitelistedApplications")[0].Text("ExecutableFilePath") == "c:\\games\\OTHER.exe";
        await rows.Tick("IsApplicationWhitelistEnabled");
        check(once && removed && rows.Shown("left_add") && !rows.Warm.Yes("IsApplicationWhitelistEnabled"), "AMB-29 AMB-57 programs the warm screen pauses for are listed once and removed, and can be set while the switch is off");
        string offered = null;
        rows.Page.AskTextForVerification = said => { offered = said; return "\"D:/A/one.exe\"\nD:\\A\\two.exe\n\nd:\\a\\ONE.exe"; }; await rows.Click("left_type");
        bool pasted = Left() == 2 && offered.EndsWith("\nc:\\games\\OTHER.exe", StringComparison.Ordinal) && rows.Warm.At("WhitelistedApplications")[0].Text("ExecutableFilePath") == "D:\\A\\one.exe";
        rows.Page.AskTextForVerification = _ => "D:\\A\\three.exe\nfour.exe"; await rows.Click("left_type");
        check(pasted && Left() == 2 && rows.Says("four.exe\u201D is not the whole path"), "AMB-57 the paths can be changed as text, several at once, and are kept as Windows writes them; with a wrong one among them nothing is changed, and it is named: " + offered);
        rows.Page.AskTextForVerification = null;
        await rows.Slide("lead", 50); await rows.Slide("gentle", 10); await rows.Tick("IsGammaPollingEnabled"); await rows.Tick("IsDefaultToDayConfigurationEnabled");
        check(rows.Warm.Number("ConfigurationTransitionOffset") == 0.5 && rows.Warm.Text("ConfigurationSmoothingMaxDuration") == "00:00:10" && rows.Warm.Yes("IsGammaPollingEnabled") && rows.Warm.Yes("IsDefaultToDayConfigurationEnabled"), "AMB-29 the details of the warm screen are written");

        rows.Fake.Change(s => { s["screen"]["settings"]["DecreaseBrightnessOffsetHotKey"] = new JsonObject { ["Key"] = "Pause", ["Modifiers"] = 2 }; s["screen"]["imported"] = true; });
        await rows.Settled();
        var odd = rows.Get<TextBox>("DecreaseBrightnessOffsetHotKey");
        bool kept = odd.Text == "Not usable" && odd.ToolTip is string tip && tip.Contains("kept until") && rows.Shown("imported");
        rows.Page.SetShortcut("DecreaseBrightnessOffsetHotKey", ""); await rows.Kept();
        check(kept && odd.Text == "" && rows.Warm.At("DecreaseBrightnessOffsetHotKey") == null, "AMB-51 a stored shortcut with an unknown key is said and can be cleared, and so is where the settings came from");
        check(AmbientShortcut.Text(new JsonObject { ["Key"] = "KeyB", ["Modifiers"] = "Control, Shift" }) == "Ctrl+Shift+B" && AmbientShortcut.Text(new JsonObject { ["Key"] = "F13" }) == "F13" && AmbientShortcut.Text(new JsonObject { ["Key"] = "ArrowUp", ["Modifiers"] = 1 }) == "Alt+Up"
            && !AmbientShortcut.IsUnread(new JsonObject { ["Key"] = 0 }) && !AmbientShortcut.IsUnread(null) && AmbientShortcut.IsUnread(new JsonObject { ["Key"] = 5 }), "AMB-51 LightBulb's shortcuts are read with names as with numbers");

        async Task Steps(string key, bool more) { AmbientSteps.ArrowsForVerification(rows.Get<TextBox>(key))[more ? 0 : 1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await rows.Kept(); }
        rows.Get<TextBox>("ManualSunriseTime").CaretIndex = 5; await Steps("ManualSunriseTime", true);
        bool minute = rows.Warm.Text("ManualSunriseTime") == "07:21:00";
        rows.Get<TextBox>("ManualSunriseTime").CaretIndex = 0; await Steps("ManualSunriseTime", false);
        await Steps("Latitude", true);
        check(minute && rows.Warm.Text("ManualSunriseTime") == "06:21:00" && rows.Warm.At("Location").Number("Latitude") == 0.01, "AMB-55 the times and the place have arrows too: " + rows.Warm.Text("ManualSunriseTime"));

        string Key(string key) => rows.Get<TextBox>(key).Text;
        bool older = Key("ToggleHotKey") == "Ctrl+Alt+A" && Key("FocusWindowHotKey") == "";
        rows.Page.SetShortcut("FocusWindowHotKey", "Ctrl+Alt+L"); await rows.Kept();
        bool set = Key("FocusWindowHotKey") == "Ctrl+Alt+L" && rows.Warm.Text("FocusWindowHotKey") == "Ctrl+Alt+L";
        rows.Page.SetShortcut("IncreaseTemperatureOffsetHotKey", "Ctrl+Alt+L");
        bool taken = rows.Says("Show the Lights page"); await rows.Settled();
        rows.Page.SetShortcut("ToggleHotKey", ""); await rows.Kept();
        check(older && set && taken && rows.Warm.Text("IncreaseTemperatureOffsetHotKey") == null && Key("ToggleHotKey") == "" && rows.Warm.At("ToggleHotKey") == null, "AMB-29 shortcuts are shown in words, set, cleared, and not given twice");
        check(AmbientShortcut.Text(ModifierKeys.Control | ModifierKeys.Shift, 'K') == "Ctrl+Shift+K" && AmbientShortcut.Text(ModifierKeys.Windows, 0x70) == "Win+F1" && AmbientShortcut.Text(ModifierKeys.None, 0x70) == "F1"
            && AmbientShortcut.Text(ModifierKeys.Shift, 'K') == "Shift+K" && AmbientShortcut.Text(ModifierKeys.Control, 0x11) == null, "AMB-29 AMB-42 any key is a shortcut, alone or with others; Ctrl, Alt, Shift and Win by themselves are none");
        check(AmbientShortcut.Text(ModifierKeys.None, 0x7C) == "F13" && AmbientShortcut.Text(ModifierKeys.None, 0x87) == "F24" && AmbientShortcut.Text(ModifierKeys.Shift, 0x70) == "Shift+F1" && AmbientShortcut.Text(ModifierKeys.Shift, 0x25) == "Shift+Left"
            && AmbientShortcut.Text(ModifierKeys.None, 0x25) == "Left", "AMB-42 F13 to F24 and the arrow keys are shortcuts, alone and with Shift");
    }

    static async Task VerifyAmbientSpans(AmbientRows rows, Action<bool, string> check)
    {
        string Spans() => string.Join(", ", rows.Page.State.Awake.Intervals.Select(i => i.Label + "=" + i.Seconds));
        rows.Page.AskTextForVerification = _ => "1:30"; await rows.Click("span_add");
        bool sorted = Spans() == "30 minutes=1800, 1 hour 30 minutes=5400, 2 hours=7200";
        await rows.Click("span_add");
        bool once = rows.Page.State.Awake.Intervals.Length == 3;
        rows.Page.AskTextForVerification = _ => "soon"; await rows.Click("span_add");
        bool refused = rows.Says("is not a time");
        await rows.Click("span:1800"); await rows.Click("span:5400");
        check(sorted && once && refused && Spans() == "2 hours=7200" && !rows.Get<Button>("span:7200").IsEnabled, "AMB-29 keep awake's times are added in order, removed, and one stays: " + Spans());
        check(AmbientSettings.Interval("90") == AmbientSettings.Interval("1:30") && AmbientSettings.Interval("1") is { Label: "1 minute", Seconds: 60 } && AmbientSettings.Interval("0") == null && AmbientSettings.Interval("1:75") == null
            && AmbientSettings.Interval("10081") == null && AmbientSettings.Interval("-5") == null && AmbientSettings.Interval("") == null, "AMB-29 a time is minutes, or hours and minutes, up to seven days");
    }

    static async Task VerifyAmbientNetwork(AmbientRows rows, Action<bool, string> check)
    {
        static JsonNode Found(string kind, string address, string model, bool usable, bool added) => new JsonObject { ["kind"] = kind, ["address"] = address, ["model"] = model, ["usable"] = usable, ["added"] = added };
        async Task Find() { AmbientClick(rows.Get<Button>("find")); await AmbientUntil(() => rows.Get<Button>("find").IsEnabled); await rows.Settled(); }
        check(rows.Shown("light:l1") && rows.Shown("light:l2") && rows.Get<Button>("light:l3") == null, "AMB-23 the lights on the network are listed");
        rows.Fake.Take();
        await Find();
        bool nobody = rows.Page.FoundForVerification.Children.Count == 1 && rows.Fake.Take().SequenceEqual(["""{"command":"network","action":"find"}"""]);
        rows.Fake.Found = [Found("govee", "192.0.2.20", "H0001", true, false), Found("govee", "192.0.2.21", "H0002", false, false), Found("nanoleaf", "192.0.2.8", "NL00", true, true)];
        await Find();
        bool two = rows.Page.FoundForVerification.Children.Count == 2 && !rows.Get<Button>("found:192.0.2.21").IsEnabled;
        rows.Fake.Take(); await rows.Click("found:192.0.2.20");
        check(nobody && two && rows.Fake.Take().Single() == """{"command":"network","action":"add","kind":"govee","address":"192.0.2.20"}""" && rows.Page.FoundForVerification.Children.Count == 0, "AMB-23 lights are looked for only when asked, and a new one is added with a click");

        rows.Page.AskTextForVerification = label => label.Contains("sections") ? "12" : " 192.0.2.30 ";
        await rows.FromMenu("add_light", "Nanoleaf");
        bool strip = rows.Fake.Take().Single() == """{"command":"network","action":"add","kind":"nanoleaf","address":"192.0.2.30","sections":12}""";
        rows.Page.AskTextForVerification = _ => "desk"; await rows.FromMenu("add_light", "Govee");
        bool wrong = rows.Says("is not an address") && rows.Fake.Take().Length == 0;
        rows.Page.AskTextForVerification = _ => "192.0.2.99"; await rows.FromMenu("add_light", "Govee");
        check(strip && wrong && rows.Says("No light answers at this address"), "AMB-23 a light is added by its address, a strip with its number of sections; what is wrong is said");
        rows.Fake.Take(); await rows.Click("light:l2"); await rows.Settled();
        check(rows.Fake.Take().Single() == """{"command":"network","action":"remove","device":"l2"}""" && rows.Get<Button>("light:l2") == null && rows.Shown("light:l1"), "AMB-23 and it is removed again");

        // AMB-64: from the settings of another PC, whose keys are not here
        rows.Fake.Change(s => s["unpaired"] = new JsonArray(new JsonObject { ["id"] = "nanoleaf-9", ["kind"] = "nanoleaf", ["address"] = "192.0.2.9", ["model"] = "NL00", ["sections"] = 30 }));
        rows.Fake.Found = [new JsonObject { ["kind"] = "nanoleaf", ["address"] = "192.0.2.19", ["model"] = "NL00", ["usable"] = true, ["added"] = false, ["again"] = "nanoleaf-9", ["sections"] = 30 }];
        await rows.Settled();
        bool waits = rows.Shown("light:pair:nanoleaf-9") && rows.Shown("light:nanoleaf-9");
        await Find(); // it has another address by now
        rows.Fake.Take();
        rows.Page.AskTextForVerification = _ => null; await rows.Click("found:192.0.2.19");
        bool kept = rows.Fake.Take().Length == 0;
        string moved = null;
        rows.Page.AskTextForVerification = q => { moved = q; return ""; }; await rows.Click("light:pair:nanoleaf-9"); await rows.Settled();
        string[] paired = rows.Fake.Take();
        check(waits && kept && moved.StartsWith("Pair the light") && paired is [var looked, var one] && looked.Contains("find") && one == """{"command":"network","action":"add","kind":"nanoleaf","address":"192.0.2.19","sections":30,"device":"nanoleaf-9"}""" && rows.Get<Button>("light:pair:nanoleaf-9") == null,
            "AMB-64 a light whose key is not on this PC is paired in its place, at the address it has by now, with its sections, once that was agreed to: " + $"{waits} {kept} {moved} {string.Join(" ", paired)}");
    }

    async Task VerifyAmbientSwitch(Action<bool, string> check)
    {
        SettingsWindow.ResetLightsCacheForVerification();
        AmbientClient.UseForVerification(null);
        (bool, (int, string)[])? there = (false, []);
        AmbientEngine.ThereForVerification = () => there;
        bool on = true, lets = false;
        var states = new List<bool>();
        AmbientOwner.LampsForVerification = () => [new("d1", "Mouse", "mouse", 8, on, true, null, 0x046D), new("d2", "Other", "keyboard", 8, true, true, null, 0x1111)];
        AmbientOwner.OffForVerification = id => { states.Add(ThermalsSettings.Read().Ambient); if (lets) on = false; return new(lets && id == "d1", "failed", "It is busy."); };
        async Task<SettingsWindow> Open()
        {
            var window = new SettingsWindow(this);
            HiddenTrialPresentation.Prepare(window);
            window.Show(); await window.LightsOfferForVerification; window.Body.Visibility = Visibility.Visible;
            return window;
        }
        SettingsWindow settings = null;
        try
        {
            settings = await Open();
            check(!settings.LightsListedForVerification && !settings.AmbientSwitchForVerification.Offered, "AMB-24 on a PC without a light the engine knows nothing is offered");
            settings.Close();
            there = (true, [(0x046D, "mouse")]);
            settings = await Open();
            settings.SelectLights();
            var part = settings.AmbientSwitchForVerification;
            await Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(settings.LightsListedForVerification && part is { IsVisible: true, Offered: true } && part.BoxForVerification.IsChecked == false && settings.LightsHost.Visibility == Visibility.Collapsed, "AMB-10 where such a light is, the engine can be switched on, and it is off at first");
            WholePagePicture(settings, "settings-ambient-switch");
            AmbientTick(part.BoxForVerification);
            check(await AmbientUntil(() => part.SaidForVerification != null && part.BoxForVerification.IsEnabled) && part.BoxForVerification.IsChecked == false && !ThermalsSettings.Read().Ambient, "AMB-22 the engine is not switched on while Pathweft's own effect does not let go: " + part.SaidForVerification);
            var known = there; there = null;
            AmbientTick(part.BoxForVerification);
            check(await AmbientUntil(() => part.SaidForVerification?.Contains("did not say") == true && part.BoxForVerification.IsEnabled) && !ThermalsSettings.Read().Ambient, "AMB-22 when the engine cannot say which lights it would take, it is not switched on");
            there = known;
            lets = true;
            AmbientTick(part.BoxForVerification);
            bool begun = await AmbientUntil(() => ThermalsSettings.Read().Ambient && part.BoxForVerification.IsEnabled);
            check(begun && part.SaidForVerification == null && states.SequenceEqual([false, false]), "AMB-22 the own effects of the lights that will follow let go before the engine is switched on, the others stay");
            AmbientTick(part.BoxForVerification);
            check(await AmbientUntil(() => !ThermalsSettings.Read().Ambient && part.BoxForVerification.IsEnabled) && states.Count == 2, "AMB-10 and it is switched off again");
            await settings.LightsOfferForVerification;
            using var fake = new FakeLightProgram();
            await part.OfferAsync(AmbientState.Parse(fake.Read(s => s)));
            check(!part.Offered, "AMB-32 it is not offered while the OpenRGB light program drives the lights");
        }
        finally
        {
            settings?.Close();
            ThermalsSettings.Set(ThermalsSettings.AmbientKey, false);
            AmbientEngine.ThereForVerification = null;
            (AmbientOwner.LampsForVerification, AmbientOwner.OffForVerification) = (null, null);
            SettingsWindow.ResetLightsCacheForVerification();
        }
    }
}
#endif
