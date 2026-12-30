#if DEBUG
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using FileExplorer.Ambient;
using FileExplorer.Thermals;

namespace FileExplorer;

// AMB-30 (docs/AMBIENT.md): the tiles of Quick controls, against FakeLightProgram only.
public partial class MainWindow
{
    async Task VerifyAmbientTiles(Action<bool, string> check)
    {
        AmbientClient.UseForVerification(() => null);
        var controller = new QuickControlsController
        {
            CoolerStatusAsync = _ => Task.FromResult<CoolerInfo>(null), ProtectStatusAsync = _ => Task.FromResult<bool?>(null),
            ControlDHasTokenProvider = () => false, ReadingProvider = () => HardwareReading.Empty, BatteryProvider = () => (null, false),
        };
        QuickControlsConfig.SaveLayout(["pathweft.alerts", "pathweft.readout"], []); // saved before these tiles existed
        var panel = new QuickControlsWindow(null, controller);
        HiddenTrialPresentation.Prepare(panel);
        var patience = QuickControlsController.AmbientPatience;
        try
        {
            QuickControlTile Tile(string id) => panel.VisibleTiles.FirstOrDefault(t => t.Id == id);
            string[] Shown() => panel.VisibleTiles.Select(t => t.Id).Where(id => id.StartsWith("ambient.", StringComparison.Ordinal)).ToArray();
            await panel.RefreshAsync();
            check(Shown().Length == 0, "AMB-30 no light program, no tiles");

            using var fake = new FakeLightProgram();
            AmbientClient.UseForVerification(() => fake.Endpoint);
            QuickControlsController.AmbientPatience = TimeSpan.FromSeconds(5);
            await panel.RefreshAsync();
            var ids = panel.VisibleTiles.Select(t => t.Id).ToList();
            check(Shown().SequenceEqual(["ambient.lights", "ambient.screen", "ambient.awake"]) && ids[0] == "pathweft.alerts" && ids.IndexOf("ambient.lights") > ids.IndexOf("pathweft.readout"),
                "AMB-30 the three tiles come after those of a saved layout: " + string.Join(", ", ids));
            check(Tile("ambient.lights") is { Active: true, Subtitle: "On" } && Tile("ambient.screen") is { Active: true, Subtitle: "5200 K, 95%" } && Tile("ambient.awake") is { Active: true, Subtitle: "Automatic" }
                && fake.Take().Length == 0, "AMB-30 the tiles show the state and looking changes nothing");

            // a click on a tile: one request each way
            async Task<string> Toggle(string id) { fake.Take(); await Tile(id).ToggleAsync(default); await panel.RefreshAsync(); return string.Join(" ", fake.Take()); }
            string off = await Toggle("ambient.lights");
            check(off == """{"command":"screen","action":"pause","target":"lighting","mode":"forever"}""" && Tile("ambient.lights") is { Active: false, Subtitle: "Off" }, "AMB-30 a click turns the lights off: " + off);
            string on = await Toggle("ambient.lights");
            check(on == """{"command":"screen","action":"pause","target":"lighting","mode":"enable"}""" && Tile("ambient.lights").Active, "AMB-30 and on: " + on);
            fake.Change(s => { s["intensity"]["master"] = 0; s["settings"]["enabled"] = false; });
            await panel.RefreshAsync();
            check(Tile("ambient.lights") is { Active: false, Subtitle: "Off in Settings" }, "AMB-30 lights switched off in Settings say so");
            await Toggle("ambient.lights");
            check(Tile("ambient.lights").Active && fake.Read(s => s["intensity"]["master"]).ToJsonString() == "80" && fake.Read(s => s["settings"]["a_later_setting"]["x"]).ToJsonString() == "[1,2.5]",
                "AMB-30 a click lights them again whatever kept them dark, at the level they had");
            await Toggle("ambient.screen");
            check(Tile("ambient.screen") is { Active: false, Subtitle: "Off" }, "AMB-30 a click turns the warm screen off");
            await Toggle("ambient.screen");
            string sleep = await Toggle("ambient.awake");
            check(Tile("ambient.screen").Active && sleep == """{"command":"awake","action":"mode","mode":"off"}""" && Tile("ambient.awake") is { Active: false, Subtitle: "Off" }, "AMB-30 and on; keep awake goes off: " + sleep);
            await Toggle("ambient.awake");
            check(Tile("ambient.awake") is { Active: true, Subtitle: "Automatic" }, "AMB-30 keep awake comes back as automatic");
            fake.Change(s => s["screen"]["managed"] = false);
            await panel.RefreshAsync();
            check(Tile("ambient.screen") is { Active: false, HasChevron: false, Subtitle: "Not used" }, "AMB-30 a warm screen that is not used has no choices");
            await Toggle("ambient.screen");
            check(Tile("ambient.screen") is { Active: true, HasChevron: true }, "AMB-30 a click puts it into use");

            await VerifyAmbientChoices(panel, fake, Tile, check);

            // hidden and ordered like the others
            QuickControlsConfig.SaveLayout(["ambient.awake", "pathweft.alerts"], ["ambient.screen"]);
            await panel.RefreshAsync(); // may be one that ran already and had read the order before
            await panel.RefreshAsync();
            check(panel.VisibleTiles[0].Id == "ambient.awake" && Tile("ambient.screen") == null, "AMB-30 the tiles can be ordered and hidden");

            // a program that does not answer holds up neither the panel nor the other tiles
            QuickControlsController.AmbientPatience = TimeSpan.FromMilliseconds(100);
            AmbientClient.ReplyTimeout = TimeSpan.FromSeconds(2);
            fake.AnswerDelay = 3000;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await panel.RefreshAsync();
            long took = clock.ElapsedMilliseconds;
            check(took < 1500 && Tile("ambient.awake") != null, $"AMB-30 a slow light program does not hold up the panel: {took} ms");
            await AmbientUntil(() => { _ = panel.RefreshAsync(); return Tile("ambient.awake") is { Unavailable: true }; });
            check(Tile("ambient.awake") is { Unavailable: true, UnavailableReason: AmbientClient.NotAnswering } && Tile("pathweft.alerts") is { Unavailable: false }, "AMB-30 a light program that does not answer leaves its tiles unavailable");
            fake.Dispose();
            QuickControlsController.AmbientPatience = TimeSpan.FromSeconds(5);
            await AmbientUntil(() => { _ = panel.RefreshAsync(); return Shown().Length == 0; });
            check(Shown().Length == 0, "AMB-30 the tiles go when the light program ends");
        }
        finally
        {
            QuickControlsController.AmbientPatience = patience;
            ThermalsSettings.Set((QuickControlsConfig.OrderKey, null), (QuickControlsConfig.HiddenKey, null));
            panel.Close();
        }
    }

    async Task VerifyAmbientChoices(QuickControlsWindow panel, FakeLightProgram fake, Func<string, QuickControlTile> tile, Action<bool, string> check)
    {
        QuickControlsConfig.SaveLayout(["ambient.lights", "ambient.screen", "ambient.awake", "pathweft.alerts"], []);
        fake.Change(s => { s["screen"]["temperature_offset"] = 0; s["screen"]["brightness_offset"] = 0; });
        panel.Chrome.WorkForVerification = new(0, 0, 1920, 1032);
        await panel.RefreshAsync();
        panel.Chrome.Show(new(1500, 1036, 220, 40));
        async Task Laid() { await panel.RefreshAsync(); await Dispatcher.InvokeAsync(panel.UpdateLayout, DispatcherPriority.ApplicationIdle); }
        T[] All<T>() where T : DependencyObject => PreviewChildren<T>(panel.Content as DependencyObject).ToArray();
        Button Named(string name) => All<Button>().FirstOrDefault(b => AutomationProperties.GetName(b) == name);
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        void Picture(string name) => LaptopPicture((FrameworkElement)panel.Content, (int)panel.ActualWidth, (int)Math.Ceiling(panel.ActualHeight), name, panel.Chrome.Skin.Tint);
        async Task Open(string label) { Click(Named(label + " choices")); await Laid(); }
        async Task Back() { Click(Named("Back to quick controls")); await Laid(); }
        async Task<string> Pick(string name)
        {
            fake.Take(); Click(Named(name));
            await AmbientUntil(() => !fake.Requests.IsEmpty); await AmbientUntil(() => !panel.BusyForVerification); await Laid();
            return string.Join(" ", fake.Take());
        }
        await Laid();
        check(panel.VisibleTiles.GroupBy(t => t.Glyph).Where(g => g.Any(t => t.Id.StartsWith("ambient.", StringComparison.Ordinal))).All(g => g.Count() == 1), "AMB-30 no other tile has the same icon");
        Picture("quick-ambient");
        check(All<TextBlock>().Any(t => t.IsVisible && t.Text == "On"), "AMB-48 a tile says that it is on, not by its colour alone");

        // the lights: a slider for all and one for each connected light, the newest value only, then the times
        await Open("Ambient lights");
        var sliders = All<Slider>().Where(s => s.IsVisible && AutomationProperties.GetName(s)?.EndsWith(" level", StringComparison.Ordinal) == true).ToArray();
        check(sliders.Select(AutomationProperties.GetName).SequenceEqual(["All lights level", "Desk lamp level", "Keyboard level"]) && sliders[0].Value == 80, "AMB-30 a slider for all lights and for each connected one: " + string.Join(", ", sliders.Select(AutomationProperties.GetName)));
        check(AmbientKindIcons.Picture("keyboard") != null && AmbientKindIcons.Picture("mouse") != null && AmbientKindIcons.Picture("laptop") != null && AmbientKindIcons.Picture("strip") != null && AmbientKindIcons.Picture("light-bars") != null && AmbientKindIcons.Picture("desk-strip") != null && AmbientKindIcons.Picture("lamp") != null, "AMB-30 kind pictures load for the seven kinds");
        check(AmbientKindIcons.Key(new("H8048", "Room bars", true, 100, null) { Kind = "strip" }, null) == "light-bars" && AmbientKindIcons.Key(new("MAGRGB", "Desk edge", true, 100, null) { Kind = "strip" }, null) == "desk-strip", "AMB-30 H8048 and MAGRGB are told apart from plain strip");
        Picture("quick-ambient-lights");
        check(All<TextBlock>().Any(t => t.IsVisible && t.Text == "80%") && All<TextBlock>().Any(t => t.IsVisible && t.Text.StartsWith("Ambient lights: ", StringComparison.Ordinal)), "AMB-48 the levels are in percent, and the heading says how the lights are");
        Click(Named("Keyboard: to 0 or back"));
        bool none = sliders[2].Value == 0;
        await AmbientUntil(() => panel.LevelsSentForVerification);
        Click(Named("Keyboard: to 0 or back"));
        await AmbientUntil(() => panel.LevelsSentForVerification);
        check(none && sliders[2].Value == 70 && fake.Read(s => s["intensity"]["devices"][2]["value"]).ToJsonString() == "70", $"AMB-48 the sign turns a level to 0 and back: {sliders[2].Value}");
        Click(Named("Keep quick controls open"));
        bool pinned = Named("Unpin quick controls") != null;
        Click(Named("Unpin quick controls"));
        check(pinned && Named("Keep quick controls open") != null && Named("Open the page in Pathweft") is { IsVisible: true }, "AMB-48 the panel can be kept open, and leads to the Lights page");
        fake.Take(); fake.AnswerDelay = 60;
        for (int level = 79; level >= 20; level--) sliders[0].Value = level;
        sliders[2].Value = 33;
        await AmbientUntil(() => fake.Read(s => s["intensity"]["master"]).ToJsonString() == "20" && fake.Read(s => s["intensity"]["devices"][2]["value"]).ToJsonString() == "33");
        await AmbientUntil(() => panel.LevelsSentForVerification);
        fake.AnswerDelay = 0;
        var sent = fake.Take();
        check(sent.Length <= 3 && fake.Read(s => s["intensity"]["master"]).ToJsonString() == "20" && fake.Read(s => s["intensity"]["devices"][2]["value"]).ToJsonString() == "33", $"AMB-30 a dragged slider sends only its newest value: {sent.Length} requests");
        fake.Refuse = "no such light";
        sliders[1].Value = 5;
        await AmbientUntil(() => panel.LevelsSentForVerification); await Laid();
        var again = All<Slider>().First(s => AutomationProperties.GetName(s) == "Desk lamp level");
        check(again.Value == 90 && All<TextBlock>().Any(t => t.IsVisible && t.Text == "No such light."), $"AMB-30 a refused level goes back and says why: {again.Value}");
        string hour = await Pick("Off for 1 hour");
        check(hour == """{"command":"screen","action":"pause","target":"lighting","mode":"duration","minutes":60}""" && tile("ambient.lights") is { Active: false } dark && dark.Subtitle.StartsWith("Off until ", StringComparison.Ordinal), "AMB-30 off for an hour, and the tile says until when: " + hour);
        await Pick("Off until sunrise");
        check(tile("ambient.lights").Choices.Single(c => c.Selected).Id == "sunrise", "AMB-30 off until sunrise is marked");
        await Pick("On");
        check(tile("ambient.lights") is { Active: true }, "AMB-30 On ends the pause");
        await Back();

        // the warm screen: steps in a row, the list stays open and where it was
        await Open("Warm screen");
        Picture("quick-ambient-screen");
        check(Named("Back to the schedule") == null, "AMB-30 no way back to the schedule while nothing was changed");
        string steps = await Pick("Warmer") + await Pick("Dimmer");
        check(steps == """{"command":"screen","action":"offset","name":"temperature_offset","delta":-100}{"command":"screen","action":"offset","name":"brightness_offset","delta":-0.05}""" && panel.ActiveChevronTileId == "ambient.screen" && Named("Back to the schedule") != null,
            "AMB-30 steps one after another: " + steps);
        double prevMax = panel.MaxHeight;
        panel.MaxHeight = 320; await Laid();
        var list = (ScrollViewer)panel.BodyForVerification;
        list.ScrollToVerticalOffset(60); await Laid();
        await Pick("Back to the schedule");
        check(Named("Back to the schedule") == null && ((ScrollViewer)panel.BodyForVerification).VerticalOffset == 60, "AMB-30 back to the schedule, and the list stays where it was scrolled to: " + ((ScrollViewer)panel.BodyForVerification).VerticalOffset);
        panel.MaxHeight = prevMax; await Laid();
        await Back();

        // keep awake
        await Open("Keep awake");
        check(Named("End the lights") == null && Named("Keep the screen on too") is { IsEnabled: false } && tile("ambient.awake").Choices.First(c => c.Selected).Id == "automatic", "AMB-30 automatic is marked and decides about the screen itself");
        string span = await Pick("For 2 hours"), kept = await Pick("Keep the screen on too");
        check(span == """{"command":"awake","action":"mode","mode":"interval","seconds":7200}""" && kept == """{"command":"awake","action":"display","enabled":true}""" && tile("ambient.awake").Subtitle.StartsWith("Until ", StringComparison.Ordinal), $"AMB-30 awake for a time with the screen on: {span} {kept}");
        await Laid(); ((ScrollViewer)panel.BodyForVerification).ScrollToEnd(); await Laid();
        Picture("quick-ambient-awake");
        var box = All<TextBox>().Single();
        box.Text = "soon"; fake.Take(); Click(Named("Until: set")); await Laid();
        check(fake.Take().Length == 0 && All<TextBlock>().Any(t => t.IsVisible && t.Text.StartsWith("\u201Csoon\u201D is not a time.", StringComparison.Ordinal)), "AMB-30 words that are no time send nothing and say so");
        void Day(DateTime at) => AmbientClick(panel.WhenForVerification.DaysForVerification(at)[at.Day - 1]);
        Day(DateTime.Today); All<TextBox>().Single().Text = DateTime.Today.ToString("t"); Click(Named("Until: set")); await Laid();
        check(fake.Take().Length == 0 && All<TextBlock>().Any(t => t.IsVisible && t.Text.EndsWith("is over. Choose a later time or another day.", StringComparison.Ordinal)), "AMB-43 a time that has passed today is refused in words");
        var later = DateTime.Today.AddDays(3).AddHours(9.5);
        Day(later); All<TextBox>().Single().Text = later.ToString("t");
        await Pick("Until: set");
        check(tile("ambient.awake") is { Time.Selected: true } && DateTimeOffset.FromUnixTimeMilliseconds(fake.Read(s => s["status"]["awake"]["until_ms"]).GetValue<long>()).LocalDateTime == later, "AMB-43 and a day from the calendar with a time is taken");
        await Pick("Automatic, by maximised programs");
        await Back();

        // another light program takes the place of the one whose choices are open
        await Open("Ambient lights");
        using var next = new FakeLightProgram();
        var stale = tile("ambient.lights").Levels[0];
        var slider = All<Slider>().First(s => AutomationProperties.GetName(s) == "All lights level");
        AmbientClient.UseForVerification(() => next.Endpoint);
        await stale.SetAsync(41);
        check(next.Take().Length == 0 && fake.Read(s => s["intensity"]["master"]).ToJsonString() == "41", "AMB-30 a level goes to the light program it was shown for");
        // a look that had begun before still answers for the program before
        Task<bool> Becomes(Func<bool> so) => UntilTrue(async () => { await Laid(); return so(); }, 5000);
        check(await Becomes(() => panel.ActiveChevronTileId == "ambient.lights" && !All<Slider>().Contains(slider) && All<Slider>().FirstOrDefault(s => AutomationProperties.GetName(s) == "All lights level")?.Value == 80), "AMB-30 and the open choices become those of the program that runs now");
        AmbientClient.UseForVerification(() => null);
        check(await Becomes(() => panel.ActiveChevronTileId == null && panel.BodyForVerification is UniformGrid), "AMB-30 when no light program is left, its open choices close");
        AmbientClient.UseForVerification(() => fake.Endpoint);
        await Laid();

        // the desk: all seven lights connected, then its three
        using var desk = new FakeLightProgram();
        desk.MakeDesk();
        desk.Change(s => { for (int i = 0; i < 7; i++) (s["intensity"]["devices"][i]["online"], s["lights"][i]["online"]) = (true, true); });
        AmbientClient.UseForVerification(() => desk.Endpoint);
        await Laid();
        await Open("Ambient lights");
        string kinds = string.Join(" ", tile("ambient.lights").Levels.Skip(1).Select(l => l.KindKey));
        check(kinds == "mouse strip laptop light-bars keyboard desk-strip lamp", "AMB-48 each light has the picture of its kind: " + kinds);
        var body = (ScrollViewer)panel.BodyForVerification;
        check(All<Slider>().Count(s => s.IsVisible && AutomationProperties.GetName(s)?.EndsWith(" level", StringComparison.Ordinal) == true) == 8 && body.ScrollableHeight <= 1, $"AMB-48 seven lights with their full names are seen without scrolling: {body.ScrollableHeight:0}");
        Picture("quick-ambient-7");
        string[] drawn = [.. All<Image>().Where(i => i.IsVisible && i.ActualWidth == 32).Select(AutomationProperties.GetName)];
        check(drawn.Length == 7, "AMB-48 all seven lights are drawn with a picture, the lamp too: " + string.Join(", ", drawn));
        await Back();
        desk.MakeDesk();
        await Laid();
        await Open("Ambient lights");
        Picture("quick-ambient-3");
        await Back();

        await VerifyAmbientLongNames(panel, desk, Laid, () => Open("Ambient lights"), check);
        Picture("quick-ambient-long");
        await Back();

        await VerifyAmbientOldKinds(tile, Laid, check);
        AmbientClient.UseForVerification(() => fake.Endpoint);
        await Laid();
    }

    /// The OpenRGB program calls them all strips, and a laptop a keyboard.
    static async Task VerifyAmbientOldKinds(Func<string, QuickControlTile> tile, Func<Task> laid, Action<bool, string> check)
    {
        using var older = new FakeLightProgram();
        older.Change(s =>
        {
            var lights = (JsonArray)s["intensity"]["devices"];
            foreach (var (at, id, name) in new[] { (0, "net-h8048-1", "Shelf"), (1, "a2", "Shelf H8048"), (2, "net-magrgb-1", "Wall") })
                (lights[at]["id"], lights[at]["name"], lights[at]["kind"], lights[at]["online"]) = (id, name, "strip", true);
            lights.Add((JsonNode)new JsonObject { ["id"] = "a4", ["name"] = "Wall MAGRGB", ["online"] = true, ["value"] = 50, ["kind"] = "strip" });
            lights.Add((JsonNode)new JsonObject { ["id"] = "a5", ["name"] = "Wall", ["online"] = true, ["value"] = 50, ["kind"] = "strip" });
            foreach (var (id, name, kind) in new[] { ("Legion", "Keys", "keyboard"), ("a7", "Lenovo Legion 7", "keyboard"), ("a8", "Office keys", "keyboard"), ("a9", "Lenovo Legion mouse", "mouse") })
                lights.Add((JsonNode)new JsonObject { ["id"] = id, ["name"] = name, ["online"] = true, ["value"] = 50, ["kind"] = kind });
        });
        AmbientClient.UseForVerification(() => older.Endpoint);
        await laid();
        string kinds = string.Join(" ", tile("ambient.lights").Levels.Skip(1).Select(l => l.KindKey));
        check(kinds == "light-bars light-bars desk-strip desk-strip strip laptop laptop keyboard mouse", "AMB-30 AMB-48 light bars, a desk strip and a laptop are known by the id or the name the OpenRGB program gives them, and other keyboards stay keyboards: " + kinds);
    }

    /// Two names that differ only at their end, and a light of which nothing tells the kind.
    async Task VerifyAmbientLongNames(QuickControlsWindow panel, FakeLightProgram desk, Func<Task> laid, Func<Task> open, Action<bool, string> check)
    {
        const string Long = "Wireless mechanical keyboard with programmable backlight \u2014 ";
        desk.Change(s =>
        {
            foreach (var (at, name) in new[] { (0, Long + "left"), (2, Long + "right"), (4, "Corner") }) s["intensity"]["devices"][at]["name"] = name;
        });
        await laid();
        await open();
        // as high as the whole text needs at this width, and nothing of it cut off
        bool Whole(string text)
        {
            if (PreviewChildren<TextBlock>(panel.Content as DependencyObject).FirstOrDefault(t => t.IsVisible && t.Text == text) is not { } shown) return false;
            var whole = new TextBlock { Text = text, FontSize = shown.FontSize, FontFamily = shown.FontFamily, TextWrapping = TextWrapping.Wrap };
            whole.Measure(new(shown.ActualWidth, double.PositiveInfinity));
            return shown.ActualHeight >= whole.DesiredSize.Height - 0.5 && System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(shown) == null;
        }
        check(Whole(Long + "left") && Whole(Long + "right") && Whole("Corner"), "AMB-48 two long names that differ only at their end are both shown whole");
        var unknown = new AmbientLight("x1", "Corner", true, 100, null);
        check(AmbientKindIcons.Key(unknown, null) == "other" && AmbientKindIcons.Picture("other") == null && AmbientKindIcons.Key(unknown with { Name = "Corner bulb" }, null) == "lamp" && AmbientKindIcons.Key(unknown with { Kind = "lamp" }, null) == "lamp",
            "AMB-48 a light of which nothing tells the kind keeps the sign, and one that is told or named to be a lamp has its picture");
    }
}
#endif
