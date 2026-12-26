#if DEBUG
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FileExplorer.Ambient;
using FileExplorer.Thermals;

namespace FileExplorer;

// AMB-22, AMB-25, AMB-27, AMB-28 (docs/AMBILIGHT.md): the Lights page's tabs, the day, the lights one by one, one writer for each
// light, and the page's look, against FakeLightProgram.
public partial class MainWindow
{
    /// The Lights page over a made-up engine; everything is put back afterwards.
    async Task WithOwnLights(Func<FakeLightProgram, AmbientPage, Task> run)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        AmbientOwner.LampsForVerification = () => [];
        await LookForLightsForVerification();
        if (Mode != SpecialMode.None) await ToggleMode(Mode);
        await ToggleMode(SpecialMode.Lights);
        var page = LightsPageForVerification;
        try { await AmbientUntil(() => page.State is { Own: true }); await run(fake, page); }
        finally
        {
            page.Select(AmbientTab.Lights);
            if (Mode == SpecialMode.Lights) await ToggleMode(SpecialMode.Lights);
            (AmbientOwner.LampsForVerification, AmbientOwner.OffForVerification) = (null, null);
        }
    }

    async Task AmbientDrawn() => await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);

    Task VerifyAmbientTabs(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        var cards = page.CardsForVerification;
        string Says(AmbientTab tab) => cards[(int)tab].Value.Text + "|" + cards[(int)tab].Line.Text;
        await page.RefreshAsync(); await AmbientDrawn();
        check(page.Cards.IsVisible && cards.All(c => c.Root.IsVisible && c.Root.IsEnabled) && Equals(cards[0].Root.Tag, "on"), "AMB-25 four cards under the page are its tabs, and the first is open");
        check(Says(AmbientTab.Lights) == "80%|All lights" && Says(AmbientTab.Map) == "5|lights follow the screen" && Says(AmbientTab.Day) == "5200 K|5200 K, 95%" && Says(AmbientTab.Devices) == "4 of 5|connected",
            "AMB-25 each card says how its part stands: " + string.Join("; ", Enum.GetValues<AmbientTab>().Select(Says)));

        AmbientClick(cards[(int)AmbientTab.Day].Root); await AmbientDrawn();
        var day = page.DayForVerification;
        await day.ReadForVerification();
        var (dial, rows) = (day.DialForVerification, day.RowsForVerification);
        bool filled = await AmbientUntil(() => rows is { IsVisible: true, State: not null });
        await AmbientDrawn();
        check(page.Tab == AmbientTab.Day && day.IsVisible && page.RowForVerification(null).Slider.IsVisible == false && dial.TimeForChecks == 75600 && dial.SaysForChecks.EndsWith("95%; Night", StringComparison.Ordinal), "AMB-27 the day is a ring with the time, the temperature and the level of now: " + dial.SaysForChecks);
        T Get<T>(string key) where T : FrameworkElement => rows.ControlForVerification<T>(key);
        string[] here = ["managed", "DayT", "NightT", "NightB", "transition", "preview", "night:l1", "follow:l3"], elsewhere = ["enabled", "awake", "display"];
        check(filled && here.All(k => Get<FrameworkElement>(k) is { IsVisible: true }) && elsewhere.All(k => Get<FrameworkElement>(k) is not { IsVisible: true }) && Get<FrameworkElement>("ToggleHotKey") == null, "AMB-27 beside it are the warm screen and the night levels, and nothing else of Settings");
        Get<Slider>("NightT").Value = 3300;
        check(await AmbientUntil(() => fake.Read(s => s["screen"]["settings"]["NightConfiguration"]).Number("Temperature") == 3300), "AMB-27 a value is changed here as in Settings");
        AmbientClick(Get<Button>("preview"));
        check(await AmbientUntil(() => Get<Button>("preview").Content as string == "Stop the preview"), "AMB-27 a day can be previewed");
        fake.Change(s => { s["screen"]["managed"] = false; s["screen"]["cycle_state"] = "off"; });
        await day.ReadForVerification(); await page.RefreshAsync();
        check(dial.SaysForChecks.EndsWith("Not used", StringComparison.Ordinal) && Says(AmbientTab.Day) == "Off|Warm screen", "AMB-27 a warm screen that is off is shown as such");
        int asked = fake.Snapshots;
        await ToggleMode(SpecialMode.Lights); await Task.Delay(1500);
        check(fake.Snapshots - asked <= 2 && !page.Cards.IsVisible, $"AMB-25 a closed page asks nothing, whatever tab it had, and takes its cards along: {fake.Snapshots - asked}");

        // AMB-29: the shortcut for the page.
        OpenPath(active, LightsRequest);
        bool opened = await AmbientUntil(() => Mode == SpecialMode.Lights && page.IsVisible);
        OpenPath(active, LightsRequest); await AmbientDrawn(); await Task.Delay(200);
        check(opened && Mode == SpecialMode.Lights, "AMB-29 the shortcut opens the page and does not close it again");
        check(AmbientEngine.ReadThere("1133 mouse\r\n6940 keyboard\n\njunk\nx y\n").SequenceEqual([(1133, "mouse"), (6940, "keyboard")]), "AMB-24 what the engine finds is read, and odd lines are passed over");
    });

    Task VerifyAmbientDevices(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        page.Select(AmbientTab.Devices);
        var tab = page.DevicesForVerification;
        bool hub = false;
        tab.HubForVerification = () => hub;
        AmbientDevicesTab.LightCard Card(string id) => tab.CardForVerification(id);
        static bool Shown(UIElement part) => part.Visibility == Visibility.Visible;
        async Task Settled() { await AmbientUntil(() => tab.QuietForVerification && page.QuietForVerification, 12_000); await page.RefreshAsync(); await AmbientDrawn(); }
        async Task Look() { await AmbientUntil(() => tab.QuietForVerification); await tab.LookForVerification(); }
        bool Follows(int light) => fake.Read(s => s["layout"][light]).Yes("enabled", true);
        await Settled(); await Look();
        check(Card("l1").State.Text == "Shows the screen's colours" && Card("l1").Follows.IsChecked == true && Shown(Card("l1").Identify) && !Shown(Card("l1").Effect) && Card("l2").State.Text == "Not connected" && !Shown(Card("l2").Identify),
            "AMB-28 each light says whether it is there and what it shows");
        fake.Take();
        AmbientClick(Card("l1").Identify); await Settled(); AmbientClick(tab.AllForVerification); await Settled();
        check(string.Join(" ", fake.Take()) == """{"command":"identify","device":"l1"} {"command":"identify_all"}""", "AMB-28 one light or all are identified");

        AmbientTick(Card("l1").Follows); await Settled(); AmbientTick(Card("l2").Follows); await Settled();
        check(!Follows(0) && Card("l1").State.Text == "Shows what is stored in it" && Shown(Card("l1").Effect) && !Shown(Card("l1").Identify), "AMB-28 a light that is left alone offers its own effects");
        check(!Follows(1) && Card("l2").State.Text != "Not connected" && Shown(Card("l2").Effect), "AMB-28 a network light that is left alone was not asked, so it is not called disconnected");

        LightEffectKind[] offered = null;
        tab.PickForVerification = (_, kinds, _) => { offered = kinds; return null; };
        fake.Take(); AmbientClick(Card("l1").Effect); await Settled();
        check(offered is { Length: 2 } && offered[1] is { Name: "Slow wave", Colours: LightColours.Two, Brightness: 3, Speed: true, Random: true, Directions.Length: 2 } && fake.Take().All(r => !r.Contains("\"effect\"")), "AMB-28 the light is asked what it can show; a cancelled choice changes nothing");
        tab.PickForVerification = (_, _, _) => new("slow_wave", 3, "left", ["FF0000", "00FF00"], false, false, 2);
        AmbientClick(Card("l1").Effect); await Settled();
        string sent = fake.Take().Single(r => r.Contains("\"effect\""));
        check(sent == """{"command":"hardware","device":"l1","effect":{"id":"slow_wave","speed":3,"brightness":2,"direction":"left","colours":["FF0000","00FF00"]}}""" && Card("l1").State.Text == "Shows Slow wave" && tab.MessageForVerification == null,
            "AMB-28 a chosen effect is sent once and shown by its name: " + sent);
        fake.EffectError = "the light did not take it";
        AmbientClick(Card("l1").Effect); await Settled();
        check(tab.MessageForVerification == "The light did not take it.", "AMB-28 an effect that was not taken is said: " + tab.MessageForVerification);

        // AMB-22: one writer.
        AmbientTick(Card("l4").Follows); await Settled();
        var lamp = new LampDeviceInfo("d1", "Desk mouse", "mouse", 8, true, true, null, 0x046D);
        bool on = true, lets = false;
        var order = new List<string>();
        AmbientOwner.LampsForVerification = () => [lamp with { On = on }];
        AmbientOwner.OffForVerification = id => { order.Add(id + (Follows(3) ? " late" : " first")); if (lets) on = false; return new(lets, lets ? "applied" : "failed", "It is busy."); };
        await Look();
        check(Card("l4").State.Text == "Shows Pathweft's own effects" && !Shown(Card("l4").Effect), "AMB-22 a light with Pathweft's own effects says so");
        AmbientTick(Card("l4").Follows); await Settled();
        check(!Follows(3) && Card("l4").Follows.IsChecked == false && tab.MessageForVerification?.Contains("did not let go") == true, "AMB-22 when the own effect does not let go, the light does not begin to follow: " + tab.MessageForVerification);
        lets = true;
        AmbientTick(Card("l4").Follows); await Settled();
        check(Follows(3) && order.SequenceEqual(["d1 first", "d1 first"]) && Card("l4").State.Text == "Shows the screen's colours" && tab.MessageForVerification == null, "AMB-22 the own effect lets go before the light follows the screen");
        hub = true; await Look();
        check((Card("l4").Note.Tag as string)?.StartsWith("G HUB", StringComparison.Ordinal) == true && Card("l3").Note.Tag == null, "AMB-22 while G HUB runs the mouse says who changes its colours");
        fake.Change(s => s["lights"][3]["error"] = "the light sleeps"); await Settled();
        check(Card("l4").Note.Tag as string == "The light sleeps.", "AMB-28 a light's fault stands with the light");

        // Neither side begins before the other has let go, which takes longer than the switch.
        var patience = AmbientOwner.Patience;
        try
        {
            int busy = 3;
            AmbientOwner.LampsForVerification = () => [lamp with { On = false, Held = busy-- > 0 }];
            var before = AmbientState.Parse(fake.Read(s => s));
            await AmbientOwner.TakeAsync(before, ["l4"]);
            bool waited = busy < 0;
            AmbientOwner.Patience = TimeSpan.FromMilliseconds(400);
            AmbientOwner.LampsForVerification = () => [lamp with { On = false, Held = true }];
            string held = await AmbientError(() => AmbientOwner.TakeAsync(before, ["l4"]));
            check(waited && held?.Contains("has not let go") == true, "AMB-22 a light is taken only after the last write of Pathweft's own effect has ended: " + held);
            AmbientOwner.LampsForVerification = () => [];
            fake.Lingers = 1000; fake.Take();
            await AmbientClient.Shared.StateAsync();
            held = await AmbientError(() => AmbientOwner.GiveUpAsync(AmbientClient.Shared, lamp));
            check(held?.Contains("have not let go") == true && fake.Take()[^1] == """{"command":"hardware","action":"let_go","device":"l4"}""", "AMB-22 the own effect does not begin while the engine still holds the light: " + held);
            AmbientOwner.Patience = patience;
            fake.Lingers = 3;
            await AmbientClient.Shared.EnableLightAsync("l4", true);
            await AmbientClient.Shared.StateAsync();
            await AmbientOwner.GiveUpAsync(AmbientClient.Shared, lamp);
            check(!fake.Read(s => s["lights"][3]).Yes("held"), "AMB-22 and begins when the engine has let go of it");
            AmbientEngine.ActiveForVerification = () => true;
            check(await AmbientError(() => AmbientOwner.GiveUpAsync(new AmbientClient(() => null), lamp)) == AmbientClient.NotAnswering, "AMB-22 an engine that runs and does not answer may still write, so nothing begins");
        }
        finally { AmbientOwner.Patience = patience; AmbientEngine.ActiveForVerification = null; }
        await AmbientOwner.GiveUpKeyboardAsync(AmbientClient.Shared);
        await Settled();
        check(!Follows(3) && !Follows(4) && Follows(2) && Shown(Card("l5").Keyboard) && !Shown(Card("l5").Effect), "AMB-22 the engine leaves a light when Pathweft's own effects take it, and the laptop's keyboard then offers their editor");
        fake.Take();
        await AmbientOwner.GiveUpKeyboardAsync(AmbientClient.Shared);
        check(fake.Take().Length == 0, "AMB-22 a light that is left alone already is not written again");
    });

    /// Every tab in every theme, wide and narrow; twenty lights and none.
    Task VerifyAmbientLooks(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        var (native, mode, width, height) = (Settings.NativeTheme, Settings.NativeMode, Width, Height);
        var area = (Grid)StatsRow.Parent;
        async Task Picture(string name, bool light = false)
        {
            await AmbientDrawn();
            var whole = (FrameworkElement)Content; // the page with the cards under it, as the window shows them
            LaptopPicture(whole, (int)Math.Ceiling(whole.ActualWidth), (int)Math.Ceiling(whole.ActualHeight), name, light ? Color.FromRgb(0xF3, 0xF3, 0xF3) : null);
        }
        async Task Ready(AmbientTab tab)
        {
            page.Select(tab);
            await AmbientUntil(() => tab switch
            {
                AmbientTab.Map => page.MapForVerification.GenerationForVerification == FakeLightProgram.Generation && page.MapForVerification.MapForVerification.Lights.Count == page.State.Levels.Lights.Length,
                AmbientTab.Day => page.DayForVerification.RowsForVerification.State != null && page.DayForVerification.DialForVerification.TimeForChecks > 0,
                _ => true,
            });
            await AmbientDrawn();
        }
        string Outside()
        {
            var all = page.CardsForVerification.Select(c => (FrameworkElement)c.Root).Append(page);
            return string.Join(", ", all.Where(c => c.TransformToAncestor(area).TransformBounds(new Rect(c.RenderSize)) is var r && (r.Left < -0.5 || r.Right > area.ActualWidth + 0.5 || r.Bottom > area.ActualHeight + 0.5 || r.Width < 1)).Select(System.Windows.Automation.AutomationProperties.GetName));
        }
        try
        {
            foreach (var (theme, now, name) in new[] { (true, "dark", "dark"), (true, "light", "light"), (false, "dark", "original") })
            {
                (Settings.NativeTheme, Settings.NativeMode) = (theme, now);
                ApplyAppearance();
                foreach (int wide in new[] { 1400, 900 })
                {
                    (Width, Height) = (wide, wide == 900 ? 620 : 850);
                    await AmbientDrawn();
                    foreach (var tab in Enum.GetValues<AmbientTab>())
                    {
                        await Ready(tab);
                        string bad = Outside();
                        check(bad == "", $"AMB-25 {tab} fits in {name} at {wide}: {bad}");
                        await Picture($"ambient-tab-{tab}-{name}-{wide}".ToLowerInvariant(), now == "light");
                    }
                }
            }
            (Settings.NativeTheme, Settings.NativeMode, Width, Height) = (native, mode, 1100, 700);
            ApplyAppearance();
            fake.MakeOwn(20);
            await page.RefreshAsync();
            await Ready(AmbientTab.Map); await Picture("ambient-map-20");
            await Ready(AmbientTab.Devices);
            var last = page.DevicesForVerification.CardForVerification("l20").Root;
            last.BringIntoView(); await AmbientDrawn();
            check(last.TransformToAncestor(page).Transform(new Point(0, last.ActualHeight)).Y <= page.ActualHeight, "AMB-28 with twenty lights the page scrolls to the last one");
            await Picture("ambient-devices-20");
            fake.MakeOwn(0);
            await page.RefreshAsync();
            await Ready(AmbientTab.Map);
            check(page.CardsForVerification[(int)AmbientTab.Devices].Value.Text == "0 of 0" && page.MapForVerification.ListForVerification.Children.Count == 0 && page.MapForVerification.MessageForVerification == null && !page.MapForVerification.SideForVerification.IsVisible, "AMB-25 an engine without lights is no fault, and leaves no empty cards");
            await Picture("ambient-map-0");
        }
        finally
        {
            (Settings.NativeTheme, Settings.NativeMode, Width, Height) = (native, mode, width, height);
            ApplyAppearance();
        }
    });
}
#endif
