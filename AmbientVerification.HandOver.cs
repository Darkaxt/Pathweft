#if DEBUG
using System.Text.Json.Nodes;
using FileExplorer.Ambient;
using FileExplorer.Thermals;

namespace FileExplorer;

// AMB-22, AMB-29, AMB-37, AMB-40, AMB-44, AMB-45, AMB-47 (docs/AMBILIGHT-PARITY.md): who has a light on every way to it, whose a test is,
// an engine that is older than this Pathweft, and lights that are dark by themselves, against FakeLightProgram.
public partial class MainWindow
{
    static string AmbientTestMode(FakeLightProgram fake) => fake.Read(s => s["test_mode"])?.ToString();

    Task VerifyAmbientHandOver(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        page.Select(AmbientTab.Devices);
        var tab = page.DevicesForVerification;
        AmbientDevicesTab.LightCard Card(string id) => tab.CardForVerification(id);
        await AmbientSettled(page);
        AmbientTick(Card("l4").Follows); await AmbientPageSaved(page); await AmbientSettled(page);
        tab.NameForVerification = () => "Evening";
        AmbientChoose(AmbientEntry(tab.MenuForVerification(), "Save as\u2026")); await AmbientSettled(page);

        var lamp = new LampDeviceInfo("d1", "Desk mouse", "mouse", 8, true, true, null, 0x046D);
        bool on = true, lets = false;
        var before = new List<string>(); // what the engine had been told when the own effect was switched off
        AmbientOwner.LampsForVerification = () => [lamp with { On = on }];
        AmbientOwner.OffForVerification = _ => { before.Add(string.Join(" ", fake.Requests)); if (lets) on = false; return new(lets, lets ? "applied" : "failed", "It is busy."); };
        const string Asked = """{"command":"hardware","action":"profile_load","name":"Evening","check":true}""", Loaded = """{"command":"hardware","action":"profile_load","name":"Evening"}""";
        async Task<string> Load() { fake.Take(); AmbientChoose(AmbientEntry(tab.MenuForVerification(), "Evening")); await AmbientSettled(page); return string.Join(" ", fake.Take()); }

        string without = await Load();
        check(without == Asked + " " + Loaded && before.Count == 0, "AMB-22 a profile that leaves a light alone leaves Pathweft's own effect on it: " + without);
        fake.Takes = ["l4"];
        string kept = await Load(), why = tab.MessageForVerification;
        check(kept == Asked && on && why?.Contains("did not let go") == true, "AMB-22 AMB-47 a profile is not loaded while Pathweft's own effect keeps a light of it: " + why);

        fake.Take(); AmbientClick(Card("l4").Identify); await AmbientSettled(page);
        check(fake.Take().Length == 0 && tab.MessageForVerification == "Pathweft's own effect has this light.", "AMB-22 AMB-28 a light with Pathweft's own effect is not identified: " + tab.MessageForVerification);
        AmbientClick(tab.AllForVerification); await AmbientSettled(page);
        string all = string.Join(" ", fake.Take());
        check(all == """{"command":"identify_all","except":["l4"]}""", "AMB-22 AMB-28 and is left out when all are: " + all);
        AmbientClick(Card("l1").Identify); await AmbientSettled(page);
        using (var test = new AmbientTest()) await test.CalibrateAsync(AmbientClient.Shared);
        await AmbientUntil(() => AmbientTestMode(fake) == "none");
        using (var test = new AmbientTest()) await test.ShowStandbyAsync(AmbientClient.Shared);
        await AmbientUntil(() => AmbientTestMode(fake) == "none");
        string others = string.Join(" ", fake.Take().Where(r => !r.Contains("stop_test")));
        check(others == """{"command":"identify","device":"l1","except":["l4"]} {"command":"calibrate","numbered":true,"except":["l4"]} {"command":"preview_standby","numbered":true,"except":["l4"]}""", "AMB-22 AMB-50 every test names it, also one of another light, which would darken it: " + others);

        await tab.LookForVerification();
        await AmbientLightWindow(page, Card("l4").Hardware, async window =>
        {
            fake.Take(); await AmbientEffectTab(window);
            check(window.LineForVerification == "Pathweft's own effect has this light." && window.EditorForVerification == null && fake.Take().Length == 0 && !AmbientShown(Card("l4").Effect), "AMB-22 AMB-45 a light with Pathweft's own effect is not asked for its effects in its window either: " + window.LineForVerification);
        });
        // the own effect begins while the window is open
        tab.PickForVerification = (_, _, said) => { on = true; return said == null ? (0, new("pulse", 7, "horizontal", ["FF0000", "00FF00", "0000FF"], false, false, 50)) : null; };
        on = false; await tab.LookForVerification();
        before.Clear(); AmbientClick(Card("l4").Effect); await AmbientSettled(page);
        check(on && !fake.Take().Any(r => r.Contains("\"effect\"")) && tab.MessageForVerification?.Contains("did not let go") == true, "AMB-22 AMB-45 an effect is not sent to a light that Pathweft's own effect keeps");
        lets = true; on = false; await tab.LookForVerification(); before.Clear();
        AmbientClick(Card("l4").Effect); await AmbientSettled(page);
        check(!on && before.Count == 1 && !before[0].Contains("\"effect\"") && fake.Take().Count(r => r.Contains("\"effect\"")) == 1, "AMB-22 AMB-45 and is sent when that one has let go");
        on = true; before.Clear();
        string taken = await Load();
        check(taken == Asked + " " + Loaded && !on && before is [Asked], "AMB-22 AMB-47 the own effect lets go before the profile is loaded");

        // chosen here, not held, and not following: the engine would still write when the lights go dark
        fake.Change(s => s["lights"][3]["effect"] = new JsonObject { ["id"] = "pulse" });
        await AmbientOwner.GiveUpAsync(AmbientClient.Shared, lamp);
        string gone = string.Join(" ", fake.Take());
        await AmbientOwner.GiveUpAsync(AmbientClient.Shared, lamp);
        check(gone == """{"command":"hardware","action":"let_go","device":"l4"}""" && fake.Take().Length == 0, "AMB-22 an effect that was chosen for the light is forgotten when Pathweft's own effects take it, once: " + gone);
    });

    Task VerifyAmbientTests(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        var beat = AmbientTest.Beat;
        AmbientTest.Beat = TimeSpan.FromMilliseconds(50);
        try
        {
            var client = AmbientClient.Shared;
            var early = new AmbientTest();
            fake.Take(); fake.AnswerDelay = 400;
            var begins = early.CalibrateAsync(client);
            await Task.Delay(600); // the state is asked for first
            early.Dispose(); // the view is left before the answer
            await begins;
            fake.AnswerDelay = 0;
            bool ended = await AmbientUntil(() => AmbientTestMode(fake) == "none" && fake.Requests.Any(r => r.Contains("stop_test")));
            string sent = string.Join(" ", fake.Take());
            check(ended && sent == """{"command":"calibrate","numbered":true,"except":[]} {"command":"stop_test","test":1}""", "AMB-40 a test whose view was left before it began ends at once: " + sent);

            AmbientTest first = new(), second = new();
            await first.CalibrateAsync(client); await second.ShowStandbyAsync(client);
            first.Dispose();
            int kept = fake.Kept;
            bool stays = await AmbientUntil(() => fake.Kept > kept + 2) && AmbientTestMode(fake) == "standby";
            second.Dispose();
            check(stays && await AmbientUntil(() => AmbientTestMode(fake) == "none"), "AMB-29 AMB-40 a view that ends its own test leaves another view's alone");
            await Task.Delay(200); kept = fake.Kept;
            await page.RefreshAsync(); await Task.Delay(200);
            check(fake.Kept == kept, "AMB-40 a page that only asks for the state keeps no test");

            using var old = new FakeLightProgram();
            old.MakeOld();
            var other = new AmbientClient(() => old.Endpoint);
            using var hangs = new AmbientTest();
            await hangs.CalibrateAsync(other); await Task.Delay(300);
            bool holds = AmbientTestMode(old) == "calibration" && old.Connected == 1;
            hangs.Dispose();
            check(holds && await AmbientUntil(() => AmbientTestMode(old) == "none" && old.Connected == 0), "AMB-40 the OpenRGB program's test lasts as long as the connection, and ends with the view");
        }
        finally { AmbientTest.Beat = beat; }
    });

    /// An engine from before the parity is still running when this Pathweft is.
    Task VerifyAmbientOlderEngine(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        var tab = page.DevicesForVerification;
        page.Select(AmbientTab.Devices);
        await AmbientSettled(page);
        bool now = AmbientShown(tab.AgainForVerification);
        fake.Change(s =>
        {
            ((JsonObject)s["status"]).Remove("detecting");
            foreach (var light in (JsonArray)s["lights"]) ((JsonObject)light).Remove("can_identify");
        });
        await AmbientSettled(page);
        var (there, away) = (tab.CardForVerification("l1"), tab.CardForVerification("l2"));
        check(now && AmbientShown(there.Identify) && AmbientShown(tab.AllForVerification) && !AmbientShown(away.Identify) && !AmbientShown(tab.AgainForVerification) && !AmbientShown(there.Effect), "AMB-28 an older engine still identifies the lights that follow, and is asked nothing it does not know");
        AmbientTick(there.Follows); await AmbientPageSaved(page); await AmbientSettled(page);
        check(!AmbientShown(there.Identify) && AmbientShown(there.Effect), "AMB-28 and gives a light an effect once it does not follow");
    });

    /// AMB-37 with the engine's own words, and AMB-44: one light alone is dark.
    Task VerifyAmbientOwnDark(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        async Task<string> Picture(string kind, string name, bool levels)
        {
            fake.Change(s =>
            {
                var status = (JsonObject)s["status"];
                (status["mode"], status["source"]) = ("app", new JsonObject { ["kind"] = kind, ["name"] = name });
                (status["fullscreen_active"], status["fullscreen_executable"], status["fullscreen_profile"]) = (kind == "fullscreen", kind == "fullscreen" ? name : null, levels);
            });
            await page.RefreshAsync(); await AmbientDrawn();
            return page.FactsForVerification.FirstOrDefault(f => f.StartsWith("Picture", StringComparison.Ordinal));
        }
        string full = await Picture("fullscreen", "player.exe", true), wide = await Picture("maximized", "editor.exe", false);
        check(full == "Picture: player.exe, fullscreen, with levels of its own" && wide == "Picture: editor.exe, maximised", $"AMB-37 a program that the engine follows is named, with how it is shown: {full}; {wide}");

        page.Select(AmbientTab.Devices);
        var card = page.DevicesForVerification.CardForVerification("l1");
        async Task<string> Says(Action<JsonObject> make) { fake.Change(make); await AmbientSettled(page); return AmbientSays(card); }
        string shows = await Says(s =>
        {
            (s["lights"][0]["effect"], s["layout"][0]["enabled"]) = (new JsonObject { ["id"] = "pulse" }, false);
            foreach (var group in (JsonArray)s["layout"][0]["groups"]) group["enabled"] = false; // those are for the screen's colours
        });
        string level = await Says(s => (s["intensity"]["devices"][0]["value"], s["lights"][0]["dark"]) = (0, true));
        string otherwise = await Says(s => s["intensity"]["devices"][0]["value"] = 50);
        string program = await Says(s => (s["status"]["fullscreen_active"], s["status"]["fullscreen_executable"], s["settings"]["fullscreen_profiles"]["player.exe"]) = (true, "player.exe", new JsonObject { ["l1"] = 0 }));
        check(shows == "Shows its own effect: Pulse" && level == "Dark: its level is 0" && otherwise == "Dark" && program == "Dark: its level for the fullscreen program is 0", $"AMB-44 a light that is dark by itself is not said to show its effect: {shows}; {level}; {otherwise}; {program}");
    });

    /// A draft of the light map is open in front of the OpenRGB program, and a light that shows an effect of its own is to follow the screen.
    Task VerifyAmbientOldDraft(Action<bool, string> check) => WithOldLights(async (fake, page) =>
    {
        page.Select(AmbientTab.Devices);
        var tab = page.DevicesForVerification;
        await AmbientSettled(page);
        tab.PickForVerification = Once(new("1", 4, null, ["FF0000"], false, false, 128));
        AmbientClick(tab.CardForVerification("l1").Effect); await AmbientSettled(page);
        page.Select(AmbientTab.Map);
        var map = page.MapForVerification.MapForVerification;
        await AmbientUntil(() => map.Lights.Count == 4 && AmbientDrafts.Shared.IsOf(fake.Endpoint));
        map.Pick(2); map.Nudge(0, 0.05);
        page.Select(AmbientTab.Devices); await AmbientSettled(page);
        fake.Take();
        AmbientTick(tab.CardForVerification("l1").Follows); await AmbientSettled(page);
        string sent = string.Join(" ", fake.Take());
        check(map.Changed && sent == """{"command":"hardware","action":"ambience","device":"l1","identity":"identity of l1"}""" && tab.MessageForVerification == null && tab.CardForVerification("l1").Follows.IsChecked == true && AmbientSays(tab.CardForVerification("l1")) == "Shows the screen's colours",
            "AMB-36 AMB-44 an effect of a light's own ends at once, also under a draft of the light map, which stays: " + sent + tab.MessageForVerification);
    });
}
#endif
