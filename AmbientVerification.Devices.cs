#if DEBUG
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using FileExplorer.Ambient;
using FileExplorer.Thermals;

namespace FileExplorer;

// AMB-22, AMB-28 (docs/AMBILIGHT.md), AMB-36, AMB-44, AMB-45, AMB-47 (docs/AMBILIGHT-PARITY.md): the Devices tab with Pathweft's own engine
// and with the OpenRGB program, one writer for each light, and the effect dialog, against FakeLightProgram.
public partial class MainWindow
{
    static bool AmbientShown(UIElement part) => part.Visibility == Visibility.Visible;
    /// What a card says after the number of LEDs.
    static string AmbientSays(AmbientDevicesTab.LightCard card) => card.State.Text[(card.State.Text.IndexOf('\u00B7') + 1)..].Trim();

    async Task AmbientSettled(AmbientPage page)
    {
        var tab = page.DevicesForVerification;
        await AmbientUntil(() => tab.QuietForVerification && page.QuietForVerification, 12_000);
        await page.RefreshAsync();
        await AmbientUntil(() => tab.QuietForVerification);
        await AmbientDrawn();
    }

    /// Null: the menu has no such entry.
    static MenuItem AmbientEntry(ItemsControl menu, string header) => menu.Items.OfType<MenuItem>().FirstOrDefault(i => (string)i.Header == header);
    /// Chooses this effect for the whole light; Cancel when it is asked again because the light refused it.
    static Func<string, LightEffectPart[], string, (int Part, LightEffectChoice Choice)?> Once(LightEffectChoice choice) => (_, _, said) => said == null ? (0, choice) : null;

    /// Save on the page, as with the mouse, and the end of it.
    async Task<bool> AmbientPageSaved(AmbientPage page)
    {
        await AmbientDrawn();
        bool pressed = page.BarForVerification.Press();
        await AmbientUntil(() => !AmbientDrafts.Shared.Saving);
        return pressed;
    }

    static CheckBox AmbientGroup(AmbientDevicesTab.LightCard card, int group) => (CheckBox)((Panel)card.Groups.Children[group]).Children[0];

    static void AmbientChoose(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    /// The Lights page over a made-up OpenRGB program; everything is put back afterwards.
    async Task WithOldLights(Func<FakeLightProgram, AmbientPage, Task> run)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOld();
        AmbientDrafts.RenewForVerification();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        await LookForLightsForVerification();
        if (Mode != SpecialMode.None) await ToggleMode(Mode);
        await ToggleMode(SpecialMode.Lights);
        var page = LightsPageForVerification;
        try { await AmbientUntil(() => page.State is { Own: false }); await run(fake, page); }
        finally
        {
            AmbientDrafts.RenewForVerification();
            page.Select(AmbientTab.Lights);
            if (Mode == SpecialMode.Lights) await ToggleMode(SpecialMode.Lights);
        }
    }

    Task VerifyAmbientDevices(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        page.Select(AmbientTab.Devices);
        var tab = page.DevicesForVerification;
        bool hub = false;
        tab.HubForVerification = () => hub;
        AmbientDevicesTab.LightCard Card(string id) => tab.CardForVerification(id);
        string Says(string id) => AmbientSays(Card(id));
        async Task Settled() { await AmbientUntil(() => tab.QuietForVerification && page.QuietForVerification, 12_000); await page.RefreshAsync(); await AmbientDrawn(); }
        async Task Save() { await AmbientPageSaved(page); await Settled(); }
        async Task Look() { await AmbientUntil(() => tab.QuietForVerification); await tab.LookForVerification(); }
        bool Follows(int light) => fake.Read(s => s["layout"][light]).Yes("enabled", true);
        await Settled(); await Look();
        check(Card("l1").State.Text == "8 LEDs \u00B7 Shows the screen's colours" && Card("l1").Follows.IsChecked == true && AmbientShown(Card("l1").Identify) && AmbientShown(Card("l1").Effect) && Card("l2").State.Text == "8 LEDs \u00B7 Not connected" && !AmbientShown(Card("l2").Identify) && !AmbientShown(Card("l2").Effect),
            "AMB-28 each light says whether it is there and what it shows");
        fake.Take();
        AmbientClick(Card("l1").Identify); await Settled(); AmbientClick(tab.AllForVerification); await Settled();
        check(string.Join(" ", fake.Take()) == """{"command":"identify","device":"l1","except":[]} {"command":"identify_all","except":[]}""", "AMB-28 one light or all are identified");

        AmbientTick(Card("l1").Follows); await Settled(); AmbientTick(Card("l2").Follows); await Settled();
        check(Follows(0) && Card("l1").Follows.IsChecked == false && Card("l1").State.Text.EndsWith("Not saved yet", StringComparison.Ordinal) && fake.Take().Length == 0, "AMB-52 a switch waits for Save, and the light says so: " + Card("l1").State.Text);
        await Save();
        check(!Follows(0) && Says("l1") == "Shows what is stored in it" && AmbientShown(Card("l1").Effect) && AmbientShown(Card("l1").Identify), "AMB-28 AMB-44 a light that is left alone offers its own effects, and is identified all the same");
        check(!Follows(1) && Says("l2") != "Not connected" && AmbientShown(Card("l2").Effect), "AMB-28 a network light that is left alone was not asked, so it is not called disconnected");

        LightEffectKind[] offered = null;
        tab.PickForVerification = (_, parts, _) => { offered = parts.Single().Kinds; return null; };
        fake.Take(); AmbientClick(Card("l1").Effect); await Settled();
        check(offered is { Length: 4 } && offered[1] is { Name: "Slow wave", Colours: LightColours.Exactly, Count: 2, Brightness: 3, Speed: true, Random: true, Directions.Length: 2 } && fake.Take().All(r => !r.Contains("\"effect\"")), "AMB-28 the light is asked what it can show; a cancelled choice changes nothing");
        tab.PickForVerification = Once(new("slow_wave", 3, "left", ["FF0000", "00FF00"], false, false, 2));
        AmbientClick(Card("l1").Effect); await Settled();
        string sent = fake.Take().Single(r => r.Contains("\"effect\""));
        check(sent == """{"command":"hardware","device":"l1","effect":{"id":"slow_wave","speed":3,"brightness":2,"direction":"left","colours":["FF0000","00FF00"]},"identity":"identity of l1"}""" && Says("l1") == "Shows its own effect: Slow wave" && tab.MessageForVerification == null,
            "AMB-28 a chosen effect is sent once and shown by its name: " + sent);
        fake.EffectError = "the light did not take it";
        var tried = new List<(string Said, string Now)>();
        tab.PickForVerification = (_, parts, said) => { tried.Add((said, parts[0].Now?.Type)); return tried.Count < 2 ? (0, new("slow_wave", 1, "left", ["FF0000", "00FF00"], false, false, 2)) : null; };
        AmbientClick(Card("l1").Effect); await Settled();
        check(tried.Count == 2 && tried[1] == ("The light did not take it.", "slow_wave") && tab.MessageForVerification == "The light did not take it.", "AMB-28 AMB-62 an effect that was not taken is said, and the choice comes back to be tried again: " + tab.MessageForVerification);
        fake.EffectError = null;
        tried.Clear(); fake.Take();
        tab.PickForVerification = (_, _, said) =>
        {
            tried.Add((said, ""));
            if (tried.Count == 1) fake.Change(s => s["lights"][0]["identity"] = "another one");
            return tried.Count < 3 ? (0, new("slow_wave", 1, "left", ["FF0000", "00FF00"], false, false, 2)) : null;
        };
        AmbientClick(Card("l1").Effect); await Settled();
        check(tried.Count == 2 && tried[1].Said?.StartsWith("Another light is there now", StringComparison.Ordinal) == true && fake.Take().Count(r => r.Contains("\"effect\"")) == 1 && tab.MessageForVerification == null, "AMB-62 a light that was exchanged while its effects were looked at is said, and gets the effect only when it is applied again: " + string.Join("; ", tried.Select(t => t.Said)));

        // AMB-22: one writer.
        AmbientTick(Card("l4").Follows); await Save();
        var lamp = new LampDeviceInfo("d1", "Desk mouse", "mouse", 8, true, true, null, 0x046D);
        bool on = true, lets = false;
        var order = new List<string>();
        AmbientOwner.LampsForVerification = () => [lamp with { On = on }];
        AmbientOwner.OffForVerification = id => { order.Add(id + (Follows(3) ? " late" : " first")); if (lets) on = false; return new(lets, lets ? "applied" : "failed", "It is busy."); };
        await Look();
        check(Says("l4") == "Shows Pathweft's own effects" && !AmbientShown(Card("l4").Effect), "AMB-22 a light with Pathweft's own effects says so");
        AmbientTick(Card("l4").Follows); await Save();
        var bar = page.BarForVerification;
        check(!Follows(3) && Card("l4").Follows.IsChecked == true && bar.ReasonForVerification?.Contains("did not let go") == true, "AMB-22 when the own effect does not let go, the light does not begin to follow, and the change stays to be saved again: " + bar.ReasonForVerification);
        lets = true;
        await Save();
        check(Follows(3) && order.SequenceEqual(["d1 first", "d1 first"]) && Says("l4") == "Shows the screen's colours" && bar.ReasonForVerification == null, "AMB-22 the own effect lets go before the light follows the screen");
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
        check(!Follows(3) && !Follows(4) && Follows(2) && AmbientShown(Card("l5").Keyboard) && !AmbientShown(Card("l5").Effect), "AMB-22 the engine leaves a light when Pathweft's own effects take it, and the laptop's keyboard then offers their editor");
        fake.Take();
        await AmbientOwner.GiveUpKeyboardAsync(AmbientClient.Shared);
        check(fake.Take().Length == 0, "AMB-22 a light that is left alone already is not written again");
    });

    /// What came with the parity: groups, details, dark lights, a draft of the map, effects while following, profiles and looking again.
    Task VerifyAmbientDeviceParity(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        page.Select(AmbientTab.Devices);
        var tab = page.DevicesForVerification;
        AmbientDevicesTab.LightCard Card(string id) => tab.CardForVerification(id);
        Task Settled() => AmbientSettled(page);
        JsonNode Stored(int light) => fake.Read(s => s["layout"][light]);
        await Settled();
        var (here, away) = tab.PanelsForVerification;
        check(tab.TotalsForVerification == "5 lights, 35 LEDs" && here.Children.Count == 4 && away.Children.Count == 1 && away.Children[0] == Card("l2").Root && here.ItemWidth >= 300 && here.ActualWidth <= here.ItemWidth * 4 + 1,
            $"AMB-44 the lights that are there come first, the others after them, and at most four stand side by side: {tab.TotalsForVerification}, {here.Children.Count}, {away.Children.Count}, {here.ItemWidth}");
        string[] signs = [.. new[] { "l1", "l3", "l4", "l5" }.Select(id => Card(id).Sign.ToolTip as string)];
        check(signs.SequenceEqual(["Lamp", "Keyboard", "Mouse", "Keyboard"]), "AMB-44 a sign says what kind of light it is, also in words: " + string.Join(", ", signs));

        string[] Facts(string id) => [.. Card(id).Facts.Children.OfType<TextBox>().Select(b => b.Text)];
        string[] Parts(string id) => [.. Card(id).Parts.Children.OfType<TextBlock>().Select(b => b.Text)];
        AmbientClick(Card("l1").Details);
        check(AmbientShown(Card("l1").Facts) && Facts("l1").SequenceEqual(["A maker", "H0000", "Lamp by its network control", "1.02", "Network, 192.0.2.7", "2"]) && Card("l1").Facts.Children.OfType<TextBox>().All(b => b.IsReadOnly) && Facts("l3").SequenceEqual(["2"]) && !AmbientShown(Card("l3").Facts),
            "AMB-44 what a light says of itself opens in its card, without what it does not say: " + string.Join("; ", Facts("l1")));
        check(AmbientShown(Card("l1").Parts) && Parts("l1").Take(5).SequenceEqual(["Name", "Kind", "First LED", "LEDs", ""]) && Parts("l1").Skip(6).Take(3).SequenceEqual(["Group", "1", "4"]) && Parts("l1").Skip(11).Take(3).SequenceEqual(["Group", "5", "4"]), "AMB-59 and its groups with their LEDs: " + string.Join("; ", Parts("l1")));
        AmbientClick(Card("l1").Details);

        fake.Take();
        async Task Save() { await AmbientPageSaved(page); await Settled(); }
        AmbientTick(AmbientGroup(Card("l1"), 1)); await Save();
        check(fake.Take().Length == 1 && !Stored(0)["groups"][1].Yes("enabled", true) && Stored(0)["groups"][0].Yes("enabled", true) && Stored(0).Yes("enabled") && Card("l4").Groups.Children.Count == 1, "AMB-44 AMB-59 each group has a switch of its own, also the only one");
        AmbientTick(AmbientGroup(Card("l1"), 0)); await Save();
        check(AmbientSays(Card("l1")) == "Dark: its groups are switched off", "AMB-44 a light without a group that follows is dark: " + AmbientSays(Card("l1")));
        foreach (int group in new[] { 0, 1 }) AmbientTick(AmbientGroup(Card("l1"), group));
        await Save();
        AmbientClick((Button)((Panel)Card("l1").Groups.Children[1]).Children[1]); await AmbientDrawn();
        check(page.Tab == AmbientTab.Map && page.MapForVerification.MapForVerification.Picked.SetEquals([(0, 1)]), "AMB-59 a group leads to its place on the map");
        page.Select(AmbientTab.Devices); await Settled();

        async Task<bool> Dark(string why, Action<JsonObject> make, Action<JsonObject> back)
        {
            fake.Change(make); await Settled();
            string[] said = [.. new[] { "l1", "l3", "l4", "l5" }.Select(id => AmbientSays(Card(id)))];
            fake.Change(back); await Settled();
            return said.All(s => s == "Dark: " + why);
        }
        check(await Dark("the PC is locked", s => s["status"]["rest_reason"] = "session-locked", s => s["status"]["rest_reason"] = "") && await Dark("all lights are at level 0", s => s["intensity"]["master"] = 0, s => s["intensity"]["master"] = 80)
            && await Dark("the lights are off", s => s["screen"]["lighting_disabled"] = true, s => s["screen"]["lighting_disabled"] = false) && await Dark("the lights are off in Settings", s => s["settings"]["enabled"] = false, s => s["settings"]["enabled"] = true)
            && AmbientSays(Card("l1")) == "Shows the screen's colours", "AMB-44 lights that are dark are never said to show the screen, and the reason is said");

        // AMB-45: an effect while the light follows the screen, in one step.
        LightLeds shown = null;
        tab.PickForVerification = (_, parts, said) => { shown = parts[0].Leds; return said == null ? (0, new("pulse", 7, "up_left", ["FF0000", "00FF00", "0000FF"], false, false, 50)) : null; };
        fake.Take(); AmbientClick(Card("l1").Effect); await Settled();
        var sent = fake.Take();
        check(sent.Count(r => r.Contains("\"effect\"")) == 1 && sent.All(r => r.StartsWith("{\"command\":\"hardware\",\"device\":\"l1\"", StringComparison.Ordinal)) && sent.Single(r => r.Contains("\"effect\"")).EndsWith("""{"id":"pulse","speed":7,"brightness":50,"direction":"up_left","colours":["FF0000","00FF00","0000FF"]},"identity":"identity of l1"}""", StringComparison.Ordinal)
            && !Stored(0).Yes("enabled") && Card("l1").Follows.IsChecked == false && AmbientSays(Card("l1")) == "Shows its own effect: Pulse", "AMB-45 an effect chosen for a light that follows the screen ends the following, in one step: " + string.Join(" ", sent));
        check(shown is { Spots.Length: 8, Names.Length: 8 } && shown.Spots[7] is { Id: 7, X: 140 }, "AMB-45 the dialog knows the light's LEDs from the light map");
        check(await Dark1("l1"), "AMB-44 a light with an effect of its own is dark with the others");
        async Task<bool> Dark1(string id)
        {
            fake.Change(s => s["status"]["rest_reason"] = "display-asleep"); await Settled();
            string said = AmbientSays(Card(id));
            fake.Change(s => s["status"]["rest_reason"] = ""); await Settled();
            return said == "Dark: the display is off" && AmbientSays(Card(id)) == "Shows its own effect: Pulse";
        }
        string[] each = [.. Enumerable.Repeat("102030", 8)];
        tab.PickForVerification = Once(new("leds", 0, null, [], false, false, 100, each));
        AmbientClick(Card("l1").Effect); await Settled();
        var written = JsonNode.Parse(fake.Take().Single(r => r.Contains("\"effect\"")))["effect"];
        check(written.Text("id") == "leds" && ((JsonArray)written["leds"]).Select(c => (string)c).SequenceEqual(each) && AmbientSays(Card("l1")) == "Shows its own effect: A colour for each LED", "AMB-45 each LED can have a colour of its own: " + written.ToJsonString());

        // AMB-47, and the search.
        tab.NameForVerification = () => "Evening";
        AmbientChoose(AmbientEntry(tab.MenuForVerification(), "Save as\u2026")); await Settled();
        var menu = tab.MenuForVerification();
        AmbientChoose(AmbientEntry(menu, "Evening")); await Settled();
        AmbientChoose(AmbientEntry(AmbientEntry(menu, "Remove"), "Evening")); await Settled();
        check(string.Join(" ", fake.Take()) == """{"command":"hardware","action":"profile_save","name":"Evening","replace":false} {"command":"hardware","action":"profile_load","name":"Evening","check":true} {"command":"hardware","action":"profile_load","name":"Evening"} {"command":"hardware","action":"profile_remove","name":"Evening"}"""
            && AmbientEntry(tab.MenuForVerification(), "Remove") == null && tab.MessageForVerification == null, "AMB-47 a profile is saved, loaded and removed by its name: " + tab.MessageForVerification);
        await VerifyAmbientProfileNames(fake, tab, Settled, set => fake.Change(s => s["effect_profiles"] = new JsonArray([.. set.Select(n => (JsonNode)n)])), check);
        AmbientClick(tab.AgainForVerification); await Settled();
        bool looks = tab.AgainForVerification.Content as string == "Looking, 40%" && !tab.AgainForVerification.IsEnabled;
        fake.Change(s => s["status"]["detecting"] = false); await Settled();
        check(looks && fake.Take() is ["""{"command":"hardware","action":"rescan"}"""] && tab.AgainForVerification.Content as string == "Look again" && tab.AgainForVerification.IsEnabled, "AMB-44 lights are looked for again, and it says how far that is");
    });

    /// AMB-62: the list of profiles changes while a name is being chosen.
    static async Task VerifyAmbientProfileNames(FakeLightProgram fake, AmbientDevicesTab tab, Func<Task> settled, Action<string[]> have, Action<bool, string> check)
    {
        async Task<(string Said, string Sent)> Save(string name, string[] known, string[] then)
        {
            have(known); await settled();
            var menu = tab.MenuForVerification();
            have(then);
            tab.NameForVerification = () => name;
            fake.Take();
            AmbientChoose(AmbientEntry(menu, "Save as\u2026")); await settled();
            return (tab.MessageForVerification, string.Join(" ", fake.Take().Select(r => JsonNode.Parse(r).Text("name"))));
        }
        var made = await Save("Dusk", ["Dawn"], ["Dawn", "Dusk"]);
        var gone = await Save("Dawn", ["Dawn"], []);
        var over = await Save("Dawn", ["Dawn"], ["Dawn"]);
        var small = await Save("dawn", ["Dawn"], ["Dawn"]);
        bool own = fake.Read(s => s["lights"]) != null;
        check(made == ("There is a profile Dusk already. Nothing was saved.", "") && gone == ("The profile Dawn is not there any more. Nothing was saved.", "") && over == (null, "Dawn") && small == (null, own ? "dawn" : "Dawn"),
            $"AMB-62 a profile that came or went meanwhile is neither replaced nor made again on the page: {made} {gone} {over} {small}");
        have([]); await settled();
    }

    /// Review focus: a draft of the light map is open and a light is switched on the Devices tab.
    Task VerifyAmbientDeviceDraft(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        page.Select(AmbientTab.Map);
        var map = page.MapForVerification.MapForVerification;
        await AmbientUntil(() => map.Lights.Count == 5 && AmbientDrafts.Shared.IsOf(fake.Endpoint));
        map.Pick(3); map.Nudge(0, 0.05);
        double top = map.Lights[3].Areas[0].Top;
        page.Select(AmbientTab.Devices);
        var tab = page.DevicesForVerification;
        AmbientDevicesTab.LightCard Card(string id) => tab.CardForVerification(id);
        await AmbientSettled(page);
        fake.Take();
        AmbientTick(Card("l3").Follows); await AmbientSettled(page);
        AmbientTick(AmbientGroup(Card("l1"), 1)); await AmbientSettled(page);
        check(fake.Take().Length == 0 && map.Changed && !map.Lights[2].Enabled && !map.Lights[0].Groups[1].Enabled && map.Lights[0].Enabled && Near(map.Lights[3].Areas[0].Top, top) && Card("l3").Follows.IsChecked == false && Card("l3").State.Text.EndsWith("Not saved yet", StringComparison.Ordinal),
            "AMB-44 with a draft of the light map a switch joins it, and nothing is written yet: " + Card("l3").State.Text);
        tab.PickForVerification = Once(new("pulse", 7, "horizontal", ["FF0000", "00FF00", "0000FF"], false, false, 50));
        AmbientClick(Card("l1").Effect); await AmbientSettled(page);
        check(fake.Take().Length == 0 && tab.MessageForVerification?.Contains("not saved") == true && map.Changed, "AMB-45 an effect that would change the map under the draft is not begun, and the draft stays: " + tab.MessageForVerification);
        AmbientClick(Card("l3").Map); await AmbientDrawn();
        check(page.Tab == AmbientTab.Map && map.Picked.SetEquals([(2, -1)]), "AMB-44 a light is shown on the map, picked there");
        await AmbientPageSaved(page);
        await AmbientUntil(() => !map.Changed);
        var stored = fake.Read(s => s["layout"]);
        check(!stored[2].Yes("enabled", true) && !stored[0]["groups"][1].Yes("enabled", true) && Near((double)stored[3]["regions"][0][1], top), "AMB-44 the draft is saved with what was moved and with what was switched: " + map.Changed + page.BarForVerification.ReasonForVerification + stored[2]["enabled"] + stored[0]["groups"] + stored[3]["regions"][0] + top);
    });

    /// The OpenRGB program's modes as effects, and a choice as the mode it takes.
    async Task VerifyAmbientOldModes(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOld();
        var client = new AmbientClient(() => fake.Endpoint);
        var hardware = await client.HardwareAsync();
        check(hardware.Lights.Select(l => l.Id).SequenceEqual(["l1", "l3", "l4"]) && hardware.Profiles.SequenceEqual(["Evening"]) && hardware.Lights[1].Matrix && hardware.Lights[2].Kinds.Length == 0, "AMB-36 only the lights of the light map are taken from the program's hardware");
        var lamp = hardware.Lights[0];
        LightEffectKind Kind(string id) => lamp.Kinds.FirstOrDefault(k => k.Id == id);
        check(string.Join("|", lamp.Kinds.Select(k => k.Id + " " + k.Name)) == "0:leds A colour for each LED|1 Breathing|2 Wave|3 Static|3:leds Static, a colour for each LED", "AMB-36 each mode is an effect, and one that also colours each LED is two: " + string.Join("|", lamp.Kinds.Select(k => k.Id + " " + k.Name)));
        check(Kind("1") is { Steps: 10, Colours: LightColours.Several, LeastColours: 1, MostColours: 4, Random: true, Brightness: 255, Dimmest: 0, Directions: null, Leds: 0 }
              && Kind("2") is { Steps: 19001, Colours: LightColours.None, Random: false, Brightness: 0, Directions.Length: 8 } && Kind("3") is { Steps: 0, Colours: LightColours.Exactly, MostColours: 2, Brightness: 100 } && Kind("0:leds") is { Leds: 8, Colours: LightColours.None },
            "AMB-36 AMB-45 speeds, colours, brightness, directions and LEDs are those of the light");

        JsonObject Mode(LightEffectChoice choice) => lamp.Write(choice);
        long Of(LightEffectChoice choice, string key) => Mode(choice).Whole(key, -1);
        LightEffectChoice wave = new("2", 1, "up_left", [], false, false), breathing = new("1", 10, null, ["FF8000", "0000FF"], false, false, 200);
        check(Of(wave, "speed") == 20000 && Of(wave with { Speed = 19001 }, "speed") == 1000 && Of(wave with { Speed = 2 }, "speed") == 19999 && Of(wave, "direction") == 6 && Of(wave with { Direction = "vertical" }, "direction") == 5 && Of(wave, "color_mode") == 3,
            "AMB-36 a light that counts its speed as a time is slowest at its lower end, and directions and random colours are written as it numbers them");
        check(Of(breathing, "speed") == 9 && Of(breathing, "brightness") == 200 && Of(breathing, "color_mode") == 2 && Mode(breathing)["colors"].ToJsonString() == "[33023,16711680]" && Of(breathing with { Random = true }, "color_mode") == 3 && Mode(breathing).Text("name") == "Breathing",
            "AMB-36 a palette is written with red in the lowest byte: " + Mode(breathing).ToJsonString());
        check(Of(new("3", 0, null, ["FFFFFF", "000000"], false, false, 100), "brightness") == 0 && Of(new("3", 0, null, ["FFFFFF", "000000"], false, false, 30), "brightness") == 70, "AMB-36 more is brighter also where the light counts the other way");
        var each = Mode(new("0:leds", 0, null, [], false, false, 0, [.. Enumerable.Repeat("010203", 8)]));
        check(each.Whole("color_mode", 0) == 1 && each["led_colors"] is JsonArray { Count: 8 } leds && (long)leds[0] == 0x030201 && lamp.LedColours[0] == "FF0000", "AMB-45 a colour for each LED is written for each");

        await client.ShowOldAsync(lamp, breathing);
        var after = (await client.HardwareAsync()).Lights[0];
        check(after is { Own: true, ShownName: "Breathing", Now: { Type: "1", Speed: 10, Brightness: 200, Random: false } } && after.Now.Colours.SequenceEqual(breathing.Colours) && after.Keepable != null && lamp is { Now: null, Keepable: null }, "AMB-36 the dialog begins with what the light shows: " + after.Now);
        await client.ShowOldAsync(lamp, new("0:leds", 0, null, [], false, false, 0, [.. Enumerable.Repeat("010203", 8)]));
        after = (await client.HardwareAsync()).Lights[0];
        check(after.Now is { Type: "0:leds" } && after.Now.Leds.SequenceEqual(Enumerable.Repeat("010203", 8)) && after.Keepable == null, "AMB-45 and with the colour each LED has");
        // the program's own check admits no value where the lower end is the higher number; its panel was refused as well
        check(await AmbientError(() => client.ShowOldAsync(lamp, wave)) is { } refused && refused.StartsWith("Speed is outside", StringComparison.Ordinal), "AMB-36 what the program refuses is said in its words");
    }

    Task VerifyAmbientOldDevices(Action<bool, string> check) => WithOldLights(async (fake, page) =>
    {
        page.Select(AmbientTab.Devices);
        var tab = page.DevicesForVerification;
        AmbientDevicesTab.LightCard Card(string id) => tab.CardForVerification(id);
        Task Settled() => AmbientSettled(page);
        await Settled();
        check(tab.TotalsForVerification == "4 lights, 32 LEDs, and 1 not in the light map" && AmbientSays(Card("l1")) == "Shows the screen's colours" && AmbientSays(Card("l2")) == "Not connected" && AmbientShown(Card("l1").Effect) && AmbientShown(Card("l1").Identify) && Card("native-1") == null && Card("\0native-1") is { Mapped: false },
            "AMB-36 the lights of the OpenRGB program have the same cards: " + tab.TotalsForVerification);
        check(!AmbientShown(Card("l4").Effect) && !AmbientShown(Card("l2").Effect) && !AmbientShown(Card("l2").Identify) && !AmbientShown(Card("l1").Keep) && !AmbientShown(Card("l1").Keyboard), "AMB-36 a light is offered nothing it cannot do");
        string[] facts = [.. Card("l1").Facts.Children.OfType<TextBox>().Select(b => b.Text)];
        check(facts.SequenceEqual(["A maker", "Model of l1", "2.1", "HID: made up", "2", "1"]) && Card("l3").Sign.ToolTip as string == "Keyboard" && Card("l4").Sign.ToolTip as string == "Light strip", "AMB-44 its details come from the program's hardware: " + string.Join("; ", facts));
        string Signed(string kind, AmbientOldLight old = null) => AmbientDevicesTab.Sign(AmbientLevels.Parse(new JsonObject { ["devices"] = new JsonArray(new JsonObject { ["id"] = "x", ["name"] = "X 1", ["kind"] = kind }) }).Lights[0] with { Leds = old == null ? null : new(old.Matrix, old.LedNames.Length, old.Kind) }, null).Kind;
        var keys = (await AmbientClient.Shared.HardwareAsync()).Lights[1];
        string[] signs = [Signed("keyboard"), Signed("mouse"), Signed("strip"), Signed("lamp"), Signed("", keys with { Kind = "strip" }), Signed(null, keys), Signed(null, keys with { LedNames = new string[104] })];
        check(keys.Matrix && signs.SequenceEqual(["Keyboard", "Mouse", "Light strip", "Lamp", "Light strip", "Mouse", "Keyboard"]), "AMB-44 the sign is what the program tells, else what the LEDs say: " + string.Join(", ", signs));
        int looks = fake.HardwareLooks, asked = fake.Snapshots;
        await Task.Delay(2500);
        check(fake.HardwareLooks - looks <= 1 && fake.Snapshots > asked, $"AMB-36 the large answer is not asked for every second: {fake.HardwareLooks - looks} of {fake.Snapshots - asked}");

        fake.Take();
        tab.PickForVerification = Once(new("1", 4, null, ["FF0000"], false, false, 128));
        AmbientClick(Card("l1").Effect); await Settled();
        var sent = fake.Take();
        var request = sent.Length == 1 ? JsonNode.Parse(sent[0]) : null;
        check(request.Text("action") == "mode" && request.Text("device") == "l1" && request.Text("identity") == "identity of l1" && request.At("mode").Whole("speed", -1) == 3 && request.At("mode").Whole("index", -1) == 1 && AmbientSays(Card("l1")) == "Shows its own effect: Breathing"
              && Card("l1").Follows.IsChecked == false && AmbientShown(Card("l1").Keep), "AMB-36 a mode is chosen as an effect, and the light says that it shows it: " + string.Join(" ", sent));
        AmbientClick(Card("l1").Keep); await Settled();
        AmbientTick(Card("l1").Follows); await Settled();
        check(string.Join(" ", fake.Take()) == """{"command":"hardware","action":"save_mode","device":"l1","identity":"identity of l1","mode":1,"name":"Breathing"} {"command":"hardware","action":"ambience","device":"l1","identity":"identity of l1"}"""
            && AmbientSays(Card("l1")) == "Shows the screen's colours" && Card("l1").Follows.IsChecked == true, "AMB-36 the effect is kept in the light only when it is told to, and the switch gives the light back to the screen");

        async Task Save() { await AmbientPageSaved(page); await Settled(); }
        AmbientTick(Card("l1").Follows); await Save();
        bool off = !fake.Read(s => s["layout"][0]).Yes("enabled", true) && AmbientSays(Card("l1")) == "Dark: it does not follow the screen";
        AmbientTick(Card("l1").Follows); await Save();
        AmbientTick(AmbientGroup(Card("l1"), 1)); await Save();
        var saves = fake.Take();
        check(off && fake.Read(s => s["layout"][0]).Yes("enabled") && !fake.Read(s => s["layout"][0]["groups"][1]).Yes("enabled", true) && saves.Length == 3 && saves.All(s => s.Contains("\"command\":\"save\"")), $"AMB-44 lights and groups are switched in the light map of this program too: {off} {fake.Read(s => s["layout"][0]["groups"]).ToJsonString()} {saves.Length} {tab.MessageForVerification}");

        AmbientClick(Card("l1").Identify); await Settled(); AmbientClick(tab.AllForVerification); await Settled();
        var menu = tab.MenuForVerification();
        tab.NameForVerification = () => "Night";
        AmbientChoose(AmbientEntry(menu, "Evening")); await Settled(); AmbientChoose(AmbientEntry(menu, "Save as\u2026")); await Settled();
        check(string.Join(" ", fake.Take()) == """{"command":"identify","device":"l1"} {"command":"identify_all"} {"command":"hardware","action":"profile_load","name":"Evening"} {"command":"hardware","action":"profile_save","name":"Night"}"""
            && AmbientEntry(menu, "Remove") == null && AmbientEntry(tab.MenuForVerification(), "Night") != null, "AMB-47 its profiles are loaded and saved; it removes none, so that is not offered");

        await VerifyAmbientProfileNames(fake, tab, async () => { await Settled(); await tab.LookForVerification(); await Settled(); }, set => fake.Change(_ => fake.Hardware["profiles"] = new JsonArray([.. set.Select(n => (JsonNode)n)])), check);
        fake.Change(s => s["screen"]["lighting_disabled"] = true); await Settled();
        check(AmbientSays(Card("l1")) == "Dark: the lights are off" && !AmbientShown(Card("l1").Effect) && !AmbientShown(Card("l1").Identify) && !AmbientShown(tab.AllForVerification) && !tab.ProfilesForVerification.IsEnabled, "AMB-36 what this program refuses while the lights are off is not offered then");
        fake.Change(s => s["screen"]["lighting_disabled"] = false); await Settled();
        AmbientClick(tab.AgainForVerification); await Settled();
        check(fake.Take() is ["""{"command":"hardware","action":"rescan"}"""] && tab.AgainForVerification.Content as string == "Looking, 40%" && !tab.AgainForVerification.IsEnabled && !AmbientShown(Card("l1").Effect), "AMB-44 this program looks for lights again too, and offers no effect meanwhile");
    });

    void VerifyAmbientEffectDialog(Action<bool, string> check)
    {
        LightEffectKind[] kinds =
        [
            new("pulse", "Pulse", LightColours.Exactly, Speed: true, Speeds: 10, Count: 3, Brightness: 100, Directions: [("horizontal", "Horizontal"), ("up_left", "To the upper left")]),
            new("some", "Some", LightColours.Several, Speed: true, Speeds: 3, Least: 2, Count: 4, Brightness: 255, Dimmest: 0),
            new("leds", "A colour for each LED", LightColours.None, Leds: 4),
        ];
        var lights = new LightLeds([.. Enumerable.Range(0, 4).Select(i => new LightSpot(i, i * 10, 0, 8, 8))], ["Left", "Middle", "Right"], ["111111", "222222", "333333", "444444"]);
        var dialog = new LightEffectDialog(null, "Effect", kinds, new("pulse", 7, "up_left", ["FF0000", "00FF00", "0000FF"], false, false, 40), lights);
        var first = dialog.ResultForVerification();
        check(dialog.SpeedForVerification is { Minimum: 1, Maximum: 10, Value: 7 } && dialog.SwatchesForVerification == 3 && first is { Type: "pulse", Speed: 7, Direction: "up_left", Brightness: 40, Leds: null } && first.Colours.SequenceEqual(["FF0000", "00FF00", "0000FF"]) && !AmbientShown(dialog.LedsForVerification),
            "AMB-45 a light with ten speeds and three colours has them in the dialog, which gives back what it was opened with: " + first);
        dialog.SelectTypeForVerification("some");
        var some = dialog.ResultForVerification();
        check(dialog.SpeedForVerification == null && some is { Speed: 2, Colours.Length: 3 } && dialog.LevelSliderForVerification is { Minimum: 0, Maximum: 255 } && dialog.SwatchesForVerification == 5, "AMB-45 three speeds are words, and between two and four colours one can be added or taken away: " + some);
        // more colours than are drawn at a time
        string[] many = [.. Enumerable.Range(0, 401).Select(i => i.ToString("X6"))];
        var palette = new LightEffectDialog(null, "Effect", [new LightEffectKind("many", "Many", LightColours.Several, Count: 1000, Least: 1)], new("many", 0, null, many, false, false)) { ColourForVerification = _ => "ABCDEF" };
        bool start = !palette.PagesForVerification.Earlier.IsEnabled && palette.PagesForVerification.Says == "1 to 200 of 401" && palette.SwatchForVerification(201) == null;
        AmbientClick(palette.PagesForVerification.Later);
        AmbientClick(palette.SwatchForVerification(201));
        string there = palette.PagesForVerification.Says;
        AmbientClick(palette.PagesForVerification.Later);
        AmbientClick(palette.SwatchForVerification(401));
        many[200] = many[400] = "ABCDEF";
        check(start && there == "201 to 400 of 401" && !palette.PagesForVerification.Later.IsEnabled && palette.ResultForVerification().Colours.SequenceEqual(many), "AMB-45 each of 401 colours can be changed, and the others stay: " + there);
        RenderThemeCaptures((FrameworkElement)palette.Content, 400, 420, "lights-dialog-many");
        LightEffectKind[] flash = [new("flash", "Flash", LightColours.Several, Speed: true, Speeds: 10, Count: 1, Least: 0), new("beat", "Beat", LightColours.Several, Count: 3, Least: 1)];
        var bare = new LightEffectDialog(null, "Effect", flash, new("flash", 4, null, [], false, false));
        var (nothing, drawn) = (bare.ResultForVerification(), bare.SwatchesForVerification);
        RenderThemeCaptures((FrameworkElement)bare.Content, 380, 320, "lights-dialog-bare");
        bare.SelectTypeForVerification("beat");
        var beat = bare.ResultForVerification();
        var begun = new LightEffectDialog(null, "Effect", flash, null).ResultForVerification();
        check(nothing is { Type: "flash", Speed: 4, Colours.Length: 0, Random: false } && drawn == 1 && beat.Colours.Length == 1 && begun is { Type: "flash", Colours: ["FFFFFF"] }, $"AMB-62 a palette without a colour stays so in the dialog, and a new one begins with a colour: {nothing} {drawn} {beat} {begun}");
        dialog.SelectTypeForVerification("leds");
        var leds = dialog.LedsForVerification;
        dialog.ColourForVerification = now => now == "222222" ? "ABCDEF" : "FEDCBA";
        leds.MapForVerification.Select([1, 2]);
        RenderThemeCaptures((FrameworkElement)dialog.Content, 380, 460, "lights-dialog-leds");
        bool joined = leds.ListForVerification.Items.Cast<ListBoxItem>().Select(i => i.IsSelected).SequenceEqual([false, true, true, false]) && leds.SomeForVerification.IsEnabled;
        AmbientClick(leds.SomeForVerification);
        var some2 = dialog.ResultForVerification();
        check(AmbientShown(leds) && joined && some2 is { Type: "leds", Speed: 0, Brightness: 0 } && some2.Leds.SequenceEqual(["111111", "ABCDEF", "ABCDEF", "444444"]), "AMB-45 the picked LEDs get a colour, and the list marks the ones picked in the drawing: " + string.Join(",", some2.Leds));
        AmbientClick(leds.AllForVerification);
        check(dialog.ResultForVerification().Leds.All(c => c == "FEDCBA"), "AMB-45 All gives every LED one colour");
    }
}
#endif
