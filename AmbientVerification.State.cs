#if DEBUG
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FileExplorer.Ambient;

namespace FileExplorer;

// AMB-37 to AMB-43 (docs/AMBILIGHT-PARITY.md): how the lights are doing, the day's commands, the light map's tools, and times that are
// typed, against FakeLightProgram.
public partial class MainWindow
{
    static Button AmbientNamed(IEnumerable<Button> among, string text) => among.First(b => b.Content as string == text);

    Task VerifyAmbientDoing(Action<bool, string> check) => WithOldLights(async (fake, page) =>
    {
        async Task Settled() { await AmbientUntil(() => page.QuietForVerification); await page.RefreshAsync(); await AmbientDrawn(); }
        async Task<string> Says(Action<JsonObject> make) { fake.Change(make); await Settled(); return page.DoingForVerification; }
        fake.Change(s =>
        {
            var status = (JsonObject)s["status"];
            (status["mode"], status["output_fps"], status["device_submissions"]) = ("fullscreen", 14.6, 1234);
            (status["fullscreen_active"], status["fullscreen_executable"]) = (true, "player.exe");
            (status["display_brightness_factor"], status["display_brightness_error"]) = (0.4, "");
        });
        await Settled();
        string facts = string.Join("; ", page.FactsForVerification);
        check(page.DoingForVerification == "On" && facts.Contains("Picture: player.exe, fullscreen") && facts.Contains("Updates: " + 14.6.ToString("0.#") + " a second") && facts.Contains("Display: Dims the lights to " + 40.0.ToString("0.0") + "%") && facts.Contains("Program: OpenRGB"), "AMB-37 the card says what the lights do and what they follow: " + facts);
        LaptopPicture(page, (int)Math.Ceiling(page.ActualWidth), (int)Math.Ceiling(page.ActualHeight), "ambient-state");
        check(await Says(s => s["status"]["rest_reason"] = "session-locked") == "Dark: the PC is locked" && await Says(s => { s["status"]["rest_reason"] = ""; s["intensity"]["master"] = 0; }) == "Dark: all lights are at level 0"
            && await Says(s => { s["intensity"]["master"] = 80; s["settings"]["enabled"] = false; }) == "Off in Settings" && await Says(s => s["settings"]["enabled"] = true) == "On", "AMB-37 and why they are dark");

        Button[] commands = page.StateCommandsForVerification;
        async Task<string> Press(string text) { fake.Take(); AmbientClick(AmbientNamed(commands, text)); await Settled(); return string.Join(" ", fake.Take()); }
        string again = await Press("Start again");
        bool quiet = !AmbientNamed(commands, "Stop the test").IsVisible;
        fake.Change(s => s["test_mode"] = "calibration"); await Settled();
        bool offered = AmbientNamed(commands, "Stop the test").IsVisible && page.DoingForVerification == "They show where each LED is";
        string stopped = await Press("Stop the test");
        check(again == """{"command":"recover"}""" && quiet && offered && stopped == """{"command":"stop_test"}""" && page.DoingForVerification == "On", $"AMB-37 the lights are started again, and a test is said and stopped: {again} {stopped}");

        await Press("Details");
        bool open = page.DetailsForVerification.IsVisible && page.DetailsForVerification.Text.Contains("fullscreen_executable: player.exe") && page.DetailsForVerification.Text.Contains("awake.mode: automatic") && AmbientNamed(commands, "Copy").IsVisible;
        await Press("Details");
        check(open && !page.DetailsForVerification.IsVisible && !AmbientNamed(commands, "Copy").IsVisible, "AMB-37 everything the program tells can be looked at, and put away");
        string folder = "none";
        AmbientPlace.OpenForVerification = f => folder = f;
        await Press("Open the log");
        check(await AmbientUntil(() => folder != "none") && (folder == null || Path.GetFileName(folder) == "logs"), "AMB-37 the log's folder is opened");
        AmbientPlace.OpenForVerification = null;

        // AMB-43
        var until = DateTime.Today.AddDays(2).AddHours(18.5);
        AmbientWhen.AskForVerification = _ => until;
        AmbientChoose(AmbientEntry(page.AwakeMenu(), "Until a time or a date\u2026")); await Settled();
        bool dated = page.State.Awake is { Mode: "expiration", Until: { } end } && end == until;
        AmbientWhen.AskForVerification = _ => null; fake.Take();
        AmbientChoose(AmbientEntry(page.AwakeMenu(), "Until a time or a date\u2026")); await Settled();
        check(dated && fake.Take().Length == 0 && page.State.Awake.Until == until, "AMB-43 keep awake until a day and a time; Cancel sends nothing");
        AmbientWhen.AskForVerification = null;
        string retried = AmbientRefusedTime(fake, until.AddDays(1), () => AmbientChoose(AmbientEntry(page.AwakeMenu(), "Until a time or a date\u2026"))); await Settled();
        check(retried == AmbientRetried(until.AddDays(1)) && page.State.Awake.Until == until.AddDays(1), "AMB-55 on the Lights tab a refused time stays in its window with the reason, and can be tried again: " + retried);
        fake.Change(s => s["status"]["awake"]["until_ms"] = new DateTimeOffset(until).ToUnixTimeMilliseconds()); await Settled();
        VerifyAmbientWhenDialog(page.State.Awake, until, check);
        fake.Change(s => s["status"]["awake"]["system_required"] = true); await Settled();
        bool only = page.State.AwakeSay.EndsWith(": the PC stays on", StringComparison.Ordinal);
        fake.Change(s => s["status"]["awake"]["display_required"] = true); await Settled();
        check(only && page.State.AwakeSay.EndsWith(": the PC and the screen stay on", StringComparison.Ordinal), "AMB-43 what is kept on is said: " + page.State.AwakeSay);
    });

    Task VerifyAmbientDay(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        fake.Change(s =>
        {
            var screen = (JsonObject)s["screen"];
            (screen["display_count"], screen["hdr_displays"], screen["hdr_fixed_displays"], screen["gamma_valid"], screen["night_weight"]) = (3, 1, 1, true, 0.4);
        });
        page.Select(AmbientTab.Day);
        var day = page.DayForVerification;
        async Task Settled() { await AmbientUntil(() => page.QuietForVerification); await page.RefreshAsync(); await AmbientDrawn(); }
        await Settled();
        string Clock(string at) => (DateTime.Today + TimeSpan.Parse(at, System.Globalization.CultureInfo.InvariantCulture)).ToString("t");
        check(day.DialForVerification.EdgesForChecks == $"{Clock("07:20")}; {Clock("16:30")}; \uE708", "AMB-42 sunrise and sunset stand at the ring with their times, and the state has a sign: " + day.DialForVerification.EdgesForChecks);
        string facts = string.Join("; ", day.FactsForVerification);
        check(facts.Contains("Night: 40% of the way") && facts.Contains("1 shows HDR and takes the brightness only") && facts.Contains("1 built in follows its own backlight") && facts.Contains("Colours: Set"), "AMB-42 how far the night is, and what the displays can do: " + facts);
        Button Command(string text) => AmbientNamed(day.CommandsForVerification, text);
        async Task<string> Press(string text) { fake.Take(); AmbientClick(Command(text)); await Settled(); return string.Join(" ", fake.Take()); }
        bool plain = !Command("Reset").IsEnabled;
        string warmer = await Press("Warmer"), dimmer = await Press("Dimmer");
        string[] offsets = day.OffsetsForVerification;
        LaptopPicture(page, (int)Math.Ceiling(page.ActualWidth), (int)Math.Ceiling(page.ActualHeight), "ambient-day-offset");
        string reset = await Press("Reset");
        check(plain && warmer.Contains("\"delta\":-100") && dimmer.Contains("\"delta\":-0.05") && offsets.SequenceEqual(["\u2212100 K", "\u22125%"]) && reset.Contains("offset_reset") && day.OffsetsForVerification.SequenceEqual(["0 K", "0%"]),
            $"AMB-42 the screen is changed beside the ring, with the offset in numbers: {string.Join(", ", offsets)}");
        await Press("Preview a day");
        bool runs = Command("Stop") != null && page.State.Screen.Preview;
        await Press("Stop");
        check(runs && !page.State.Screen.Preview, "AMB-42 a day can be previewed and stopped");
        fake.Change(s => { s["screen"]["temperature"] = 6600; s["screen"]["brightness"] = 0.85; }); await Settled();
        check(!day.DialForVerification.SaysForChecks.Contains("6600") && !page.State.Screen.Say.Contains("6600") && page.CardsForVerification[(int)AmbientTab.Day].Value.Text == "85%", "AMB-42 no temperature is named where nothing is warmed: " + day.DialForVerification.SaysForChecks);
        fake.Refuse = "display is busy"; await Press("Warmer");
        check(page.MessageForVerification == "Display is busy." || PreviewChildren<TextBlock>(day).Any(t => t.IsVisible && t.Text == "Display is busy."), "AMB-42 a refusal is said on this tab");
    });

    Task VerifyAmbientMapTools(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        string look = Settings.AmbientMap;
        try
        {
            page.Select(AmbientTab.Map);
            var tab = page.MapForVerification;
            var map = tab.MapForVerification;
            await AmbientUntil(() => map.Lights.Count == 5 && tab.GenerationForVerification == FakeLightProgram.Generation);
            async Task Settled() { await tab.ReadForVerification(); await AmbientDrawn(); }
            JsonNode Out() => fake.Read(s => s["settings"]);
            Button Tool(string text) => AmbientNamed(tab.ToolsForVerification, text);

            var bar = page.BarForVerification;
            map.Pick(0, 1); await AmbientDrawn();
            bool all = tab.CountForVerification.Text == "4 LEDs, 5 to 8" && tab.LedForVerification.Items.Count == 5;
            tab.LedForVerification.SelectedIndex = 2; await AmbientDrawn();
            check(all && map.Led == 5 && tab.CountForVerification.Text == "LED 6", $"AMB-39 one LED is picked from the list: {map.Led}, {tab.CountForVerification.Text}");
            tab.LedForVerification.SelectedIndex = 0; await AmbientDrawn();
            AmbientLeave(tab.NameForVerification, "Back edge"); await AmbientDrawn();
            check(map.Led < 0 && map.Lights[0].Groups[1].Name == "Back edge" && PreviewChildren<TextBlock>(tab.ListForVerification).Any(t => t.Text == "Back edge"), "AMB-39 a group is named in its card");
            LaptopPicture(page, (int)Math.Ceiling(page.ActualWidth), (int)Math.Ceiling(page.ActualHeight), "ambient-map-group");
            AmbientClick(bar.DiscardForVerification); await AmbientDrawn();
            check(!map.Changed && map.CanUndo, "AMB-40 Discard can be undone");

            if (!tab.CanvasForVerification.ShowGrid) AmbientClick(Tool("Grid"));
            bool steps = tab.StepForVerification.IsVisible;
            AmbientLeave(tab.StepForVerification, "2.5"); await AmbientDrawn();
            AmbientClick(Tool("Colours")); await AmbientDrawn();
            var second = new AmbientMapTab(() => AmbientClient.Shared);
            check(steps && Near(map.Grid, 0.025) && !tab.CanvasForVerification.Colours && second.CanvasForVerification is { Colours: false, ShowGrid: true } && Near(second.MapForVerification.Grid, 0.025), "AMB-40 colours, grid and steps are remembered: " + Settings.AmbientMap);

            fake.Take();
            tab.BlurForVerification.Value = 3;
            await Settled();
            check(Near(tab.CanvasForVerification.Reach, 0.03) && Out().Number("blur") != 3 && !map.Changed && bar.IsVisible, "AMB-40 AMB-52 the blur is tried in the picture, and is a draft until it is saved");
            bar.Press();
            check(await AmbientUntil(() => Out().Number("blur") == 3 && !bar.IsVisible), "AMB-40 and Save writes it");
            bool none = Tool("Middle of the turning colours \u25BE").IsVisible && tab.CanvasForVerification.Middle == null;
            AmbientChoose(AmbientEntry(tab.MiddlesForVerification(), "Drag it in the picture")); await Settled();
            bool handle = tab.CanvasForVerification.Middle is { X: 0.5, Y: 0.5 };
            AmbientChoose(AmbientEntry(tab.MiddlesForVerification(), "Top")); await Settled();
            bool top = tab.CanvasForVerification.Middle is { X: 0.5, Y: 0 } && AmbientEntry(tab.MiddlesForVerification(), "Top").IsChecked;
            tab.MiddleForVerification(new(0.25, 0.75)); await Settled();
            bool waits = Out().Number("effect_center_x", 0.5) == 0.5;
            bar.Press();
            check(none && handle && top && waits && await AmbientUntil(() => Out().Number("effect_center_x") == 0.25 && Out().Number("effect_center_y") == 0.75), $"AMB-40 AMB-58 the turning effect's middle is one of five places or dragged, whatever effect is chosen, and is saved with the rest: {none}, {handle}, {top}, {waits}");
            var fields = tab.MiddleFieldsForVerification;
            string Fields() => string.Join(" ", fields.Select(f => f.Text));
            string Percents(double x, double y) => $"{x:0.#}% {y:0.#}%";
            bool shows = fields.All(f => f.IsVisible) && Fields() == Percents(25, 75);
            AmbientLeave(fields[0], $"{37.5:0.0}%"); AmbientLeave(fields[1], $"{68.2:0.0}"); await Settled();
            var placed = AmbientDrafts.Shared.Output.Now;
            bool typed = placed.Number("effect_center_x") == 0.375 && placed.Number("effect_center_y") == 0.682 && Out().Number("effect_center_x") == 0.25 && tab.CanvasForVerification.Middle is { X: 0.375, Y: 0.682 };
            AmbientLeave(fields[0], "left"); AmbientLeave(fields[1], "150"); await Settled();
            bool bounds = Fields() == Percents(37.5, 100);
            tab.MiddleForVerification(new(0.1, 0.2)); await Settled();
            check(shows && typed && bounds && Fields() == Percents(10, 20), $"AMB-40 the middle is typed beside the map to a tenth of a percent, and is the same draft as the handle: {shows}, {typed}, {bounds}, {Fields()}");
            AmbientDraftBar.AskForVerification = _ => true;
            AmbientClick(bar.DiscardForVerification); await Settled();
            int asked = 0;
            AmbientDraftBar.AskForVerification = _ => ++asked > 1;
            tab.BlurForVerification.Value = 5;
            AmbientClick(bar.DiscardForVerification);
            bool keeps = bar.IsVisible;
            AmbientClick(bar.DiscardForVerification); await Settled();
            check(keeps && asked == 2 && !bar.IsVisible && Near(tab.CanvasForVerification.Reach, 0.03), $"AMB-52 what Undo cannot bring back is asked about before it is discarded: {asked}");
            AmbientDraftBar.AskForVerification = null;

            // a test belongs to the tab: it is kept while the tab is there and ends when it is left, although the page goes on asking
            AmbientClick(Tool("Calibrate"));
            bool begun = await AmbientUntil(() => fake.Read(s => s["test_mode"])?.ToString() == "calibration");
            check(begun && await AmbientUntil(() => fake.Kept > 0), "AMB-40 Calibrate asks the lights to show where each LED is, and keeps the test");
            page.Select(AmbientTab.Lights);
            check(await AmbientUntil(() => fake.Read(s => s["test_mode"])?.ToString() == "none", 2000), "AMB-40 the test ends when the tab is left");
            page.Select(AmbientTab.Map); await Settled();

            string opened = null;
            AmbientMapTab.OpenPageForVerification = path => opened = path;
            tab.AnimationsForVerification();
            string beside = opened == null ? "" : Path.GetDirectoryName(opened);
            check(File.Exists(opened) && File.Exists(Path.Combine(beside, "LICENSE")) && !File.ReadAllText(opened).Contains("https://", StringComparison.Ordinal), "AMB-41 the page of moving pictures is there, with its licence, and loads nothing from elsewhere: " + Path.GetFileName(opened));
        }
        finally { AmbientDraftBar.AskForVerification = null; AmbientMapTab.OpenPageForVerification = null; Settings.AmbientMap = look; Settings.Save(); }
    });

    static void VerifyAmbientTimes(Action<bool, string> check)
    {
        check(AmbientTime.Clock("18:30") == TimeSpan.FromHours(18.5) && AmbientTime.Clock("7.05") == new TimeSpan(7, 5, 0) && AmbientTime.Clock("6:30 PM") == TimeSpan.FromHours(18.5) && AmbientTime.Clock("25:00") == null && AmbientTime.Clock("soon") == null && AmbientTime.Clock("") == null,
            "AMB-43 a time is typed as people write it");
        var later = DateTime.Today.AddDays(3).AddHours(9.5);
        var field = new AmbientWhen(later);
        bool kept = field.Read(out string why) == later && why == null && field.DayForVerification.StartsWith(later.ToString("ddd d MMM yyyy"), StringComparison.Ordinal);
        field.TimeForVerification.Text = "soon";
        bool word = field.Read(out why) == null && why.StartsWith("\u201Csoon\u201D is not a time.", StringComparison.Ordinal);
        bool over = new AmbientWhen(DateTime.Today).Read(out why) == null && why.EndsWith("is over. Choose a later time or another day.", StringComparison.Ordinal);
        check(kept && word && over, "AMB-43 AMB-55 the field holds a day with its weekday and a time, and says what is wrong with them: " + why);

        field.TimeForVerification.Text = later.ToString("t"); field.TimeForVerification.CaretIndex = 0; field.StepForVerification(1);
        bool hour = field.Read(out _) == later.AddHours(1);
        field.TimeForVerification.CaretIndex = field.TimeForVerification.Text.Length; field.StepForVerification(-1);
        check(hour && field.Read(out _) == later.AddMinutes(59), "AMB-55 the steps change the hour or the minute, wherever the cursor stands: " + field.TimeForVerification.Text);

        var next = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(1);
        var month = field.DaysForVerification(DateTime.Today);
        bool past = month.Length == DateTime.DaysInMonth(DateTime.Today.Year, DateTime.Today.Month) && month.Select(d => d.IsEnabled).SequenceEqual(Enumerable.Range(1, month.Length).Select(d => d >= DateTime.Today.Day));
        AmbientClick(field.DaysForVerification(next)[9]);
        check(past && field.Read(out _) == next.AddDays(9) + later.AddMinutes(59).TimeOfDay && Equals(field.DaysForVerification(next)[9].Tag, "on"), "AMB-55 a day is chosen in the calendar, never one that is over");
    }

    /// open: asks until when. The light program refuses the time once, then takes it.
    static string AmbientRefusedTime(FakeLightProgram fake, DateTime until, Action open)
    {
        string told = "not asked";
        AmbientWhen.DialogForVerification = async (field, take, said) =>
        {
            int closed = 0;
            Window.GetWindow(field).Closed += (_, _) => closed++;
            AmbientClick(field.DaysForVerification(until)[until.Day - 1]);
            field.TimeForVerification.Text = until.ToString("t");
            fake.Take(); fake.Refuse = "not at this time";
            await take();
            told = $"{said()} closed {closed}, keeps {field.Read(out _):g}, sent {fake.Take().Length}";
            await take();
            told += $"; {said()} closed {closed}, sent {fake.Take().Length}";
        };
        try { open(); }
        finally { AmbientWhen.DialogForVerification = null; }
        return told;
    }

    static string AmbientRetried(DateTime until) => $"Not at this time. closed 0, keeps {until:g}, sent 1;  closed 1, sent 1";

    /// The window that asks: what cannot be is said in it, and it stays until it is right.
    void VerifyAmbientWhenDialog(AmbientAwake awake, DateTime until, Action<bool, string> check)
    {
        string told = null, starts = null;
        bool stayed = false;
        AmbientWhen.DialogForVerification = async (field, take, said) =>
        {
            starts = field.Read(out _)?.ToString("g");
            RenderThemeCaptures((FrameworkElement)Window.GetWindow(field).Content, 380, 170, "ambient-when");
            field.TimeForVerification.Text = "later"; await take();
            told = said();
            stayed = field.IsDescendantOf((DependencyObject)Window.GetWindow(field)?.Content ?? field);
            field.TimeForVerification.Text = until.AddMinutes(30).ToString("t"); await take();
        };
        DateTime? given = null;
        try { check(AmbientWhen.Ask(null, awake, at => { given = at; return Task.CompletedTask; }) && given == until.AddMinutes(30) && starts == until.ToString("g") && told?.Contains("is not a time") == true && stayed, $"AMB-43 AMB-62 the window begins with the end that is set, says what is wrong and can be corrected: {starts}; {told}"); }
        finally { AmbientWhen.DialogForVerification = null; }
    }
}
#endif
