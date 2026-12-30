#if DEBUG
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using FileExplorer.Ambient;
using FileExplorer.Thermals;

namespace FileExplorer;

// AMB-59 (docs/AMBILIGHT-PARITY.md, "Hardware"): zones, their sizes and effects, and driver options, without a page, against FakeLightProgram.
public partial class MainWindow
{
    static async Task VerifyAmbientHardwareModel(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOld();
        var client = AmbientClient.For(fake.Endpoint);
        async Task<AmbientOldLight> Native() => (await client.HardwareAsync()).Others[0];
        var hardware = await client.HardwareAsync();
        var native = hardware.Others.Length == 1 ? hardware.Others[0] : null;
        check(native is { Mapped: false, Id: "native-1", Zones.Length: 3 } && hardware.Lights.All(l => l.Mapped) && native.Zones[1] is { Kind: "Line", First: 1, Count: 3, Least: 0, Most: 120, Resizable: true, Parts.Length: 2 }
            && native.Zones[2] is { Kind: "Grid", Grid: "2 \u00D7 2", Resizable: false } && native.Zones[0] is { Kind: "Single", Grid: "" }, "AMB-59 a light outside the light map is told of, with its zones and their parts");
        var counted = hardware.Lights.Concat(hardware.Others).Where(l => l.Zones.Sum(z => z.Count) != l.LedNames.Length).Select(l => l.Id).ToArray();
        check(hardware.Lights.Length > 0 && counted.Length == 0, "AMB-59 the zones of a light have all its LEDs: " + string.Join(", ", counted));

        // effects by zone
        var strip = native.Part(native.Zones[1]);
        check(native.ZonesWithEffects.Select(z => z.Index).SequenceEqual([1, 2]) && string.Join("|", strip.Kinds.Select(k => k.Id + " " + k.Name)) == "0:leds Static|1 Wave" && strip.LedNames.SequenceEqual(["Key 2", "Key 3", "Key 4"]),
            "AMB-59 a zone has its own effects and LEDs, without those that need the whole light: " + string.Join("|", strip.Kinds.Select(k => k.Id + " " + k.Name)));
        fake.Take();
        await client.ShowOldAsync(strip, new("1", 5, "right", [], false, false));
        await client.ShowOldAsync((await Native()).Part(native.Zones[2]), new("0:leds", 0, null, [], false, false, 0, ["010203", "010203", "010203", "010203"]));
        var sent = fake.Take().Select(r => JsonNode.Parse(r)).ToArray();
        native = await Native();
        check(sent.Length == 2 && sent[0].At("mode").Whole("zone", -1) == 1 && sent[0].At("mode").Whole("speed", 0) == 5 && sent[0].At("mode").Whole("direction", -1) == 1 && sent[1].At("mode").Whole("zone", -1) == 2
            && native is { Own: true, Now: null, Keepable: null, ShownName: "a different one in each zone" } && native.Part(native.Zones[1]).Now is { Type: "1", Speed: 5, Direction: "right" }, "AMB-59 each zone shows its own effect: " + native.ShownName);

        // sizes
        check(await AmbientError(() => client.ResizeAsync(native, native.Zones[1], 121)) is { } wide && wide.Contains("0 to 120") && await AmbientError(() => client.ResizeAsync(native, native.Zones[2], 4)) != null
            && await AmbientError(() => client.ResizeAsync(hardware.Lights[0], native.Zones[1], 5)) is { } bound && bound.Contains("light map") && fake.Take().Length == 0, "AMB-59 a size outside the zone's range, a fixed zone and a light of the light map are refused before anything is sent");
        await client.ResizeAsync(native, native.Zones[1], 60);
        check(fake.Take() is ["""{"command":"hardware","action":"resize","device":"native-1","identity":"identity of native-1","zone":1,"count":60}"""] && (await Native()).Zones[1].Count == 60
            && await AmbientError(() => client.ResizeAsync(native, native.Zones[1], 50)) is { } changed && changed.StartsWith("Another light is there now") && fake.Take().Length == 0, "AMB-59 a zone is sized, and a light read before that is another one");

        // driver options
        native = await Native();
        var options = AmbientOptions.Read(native.Schema, native.Configuration);
        AmbientOption Option(string key) => options.All.Single(o => o.Key == key);
        check(options.Known && string.Join("|", options.All.Select(o => $"{o.Group}/{o.Name}:{o.Kind}{(o.Hidden ? "*" : "")}")) == "/Order of the colours:Choice|/loud:Switch|/Tries:Whole|/gain:Number|/access_token:Text*|/places:List|Network/Port:Whole"
            && options.Value(Option("tries")).ToJsonString() == "3" && options.Value(Option("net/port")).ToJsonString() == "80" && options.Wrong() == null, "AMB-59 the driver's options are read, with what they begin with: " + string.Join("|", options.All.Select(o => o.Name + ":" + o.Kind)));
        string Tried(string key, JsonNode value)
        {
            var one = AmbientOptions.Read(native.Schema, native.Configuration);
            one.Set(one.All.Single(o => o.Key == key), value);
            return one.Wrong();
        }
        string[] faults = [Tried("order", null), Tried("order", "BGR"), Tried("tries", 10), Tried("tries", 2.5), Tried("gain", 0.4), Tried("access_token", "abc"), Tried("access_token", "wxyz"), Tried("places", new JsonArray(1, 2, 3)), Tried("net/port", 0)];
        check(faults.All(f => f != null) && Tried("order", "GRB") == null && Tried("tries", 9) == null && !faults.Any(f => f.Contains("wxyz")), "AMB-59 a missing, a wrong and a too large value are said: " + string.Join(" ", faults));
        check(AmbientOptions.Typed(Option("tries"), "4").ToJsonString() == "4" && AmbientOptions.Typed(Option("tries"), "4x") == null && AmbientOptions.Typed(Option("gain"), "1,25").ToJsonString() == "1.25", "AMB-59 a typed number is taken as it is meant");
        options.Set(Option("tries"), 10);
        fake.Take();
        bool held = await AmbientError(() => client.ConfigureAsync(native, null, options)) != null && fake.Take().Length == 0;
        options.Set(Option("tries"), 5); options.Set(Option("net/port"), 8080);
        await client.ConfigureAsync(native, null, options);
        var given = JsonNode.Parse(fake.Take().Single());
        check(held && given.Text("action") == "configuration" && given.At("zone") == null && given.At("configuration").Whole("tries", 0) == 5 && given.At("configuration").At("net").Whole("port", 0) == 8080 && given.At("configuration").At("places").ToJsonString() == "[1,2]",
            "AMB-59 the options are sent whole, and only when all of them are right");
        var strange = AmbientOptions.Read(JsonNode.Parse("""{"type":"object","properties":{"a":{"type":"integer"},"b":{"oneOf":[{"type":"integer"}]}}}"""), new JsonObject());
        check(strange is { Known: false, All.Length: 0 } && strange.Wrong() == AmbientOptions.Foreign && AmbientOptions.Read(null, null) == null && AmbientOptions.Read(new JsonObject(), null) == null, "AMB-59 a description this version does not know whole is not offered");
    }

    // ---- the window of a light (AMB-44, AMB-45, AMB-59, AMB-62)

    /// Opens it with this button and works it; says whether it was there at once.
    async Task<bool> AmbientLightWindow(AmbientPage page, Button with, Func<AmbientLightDialog, Task> work)
    {
        var tab = page.DevicesForVerification;
        var done = new TaskCompletionSource();
        bool there = false;
        tab.WindowForVerification = async window =>
        {
            there = true;
            try { await work(window); done.SetResult(); }
            catch (Exception error) { done.SetException(error); }
        };
        AmbientClick(with);
        bool atOnce = there;
        await done.Task.WaitAsync(TimeSpan.FromSeconds(90));
        tab.WindowForVerification = null;
        await AmbientSettled(page);
        return atOnce;
    }

    static async Task AmbientEffectTab(AmbientLightDialog window)
    {
        AmbientClick(window.TabButtonsForVerification[AmbientLightDialog.EffectTab]);
        await window.Working;
    }

    static async Task AmbientApply(AmbientLightDialog window, LightEffectChoice choice = null, int part = 0)
    {
        if (choice != null) window.EditorForVerification.Put(part, choice);
        AmbientClick(window.CommandsForVerification.Apply);
        await window.Working;
    }

    Task VerifyAmbientOwnWindow(Action<bool, string> check) => WithOwnLights(async (fake, page) =>
    {
        page.Select(AmbientTab.Devices);
        var tab = page.DevicesForVerification;
        AmbientDevicesTab.LightCard Card(string id) => tab.CardForVerification(id);
        string[] Asked() => [.. fake.Take().Where(r => r.Contains("\"command\":\"hardware\""))];
        static string Offered(AmbientLightDialog of) => string.Join("|", of.PartsForVerification.Select(p => p.Name + ":" + string.Join(",", p.Kinds.Select(k => k.Id))));
        LightEffectChoice wave = new("slow_wave", 3, "left", ["FF0000", "00FF00"], false, false, 2);
        await AmbientSettled(page);

        // AMB-44: Device, Zones and Driver ask the light nothing
        string one = null, other = null;
        string[] before = null;
        fake.Take();
        bool atOnce = await AmbientLightWindow(page, Card("l1").Hardware, async window =>
        {
            foreach (int at in new[] { AmbientLightDialog.ZonesTab, AmbientLightDialog.DriverTab, AmbientLightDialog.DeviceTab }) AmbientClick(window.TabButtonsForVerification[at]);
            await Task.Delay(400); await page.RefreshAsync();
            before = Asked();
            await AmbientEffectTab(window);
            one = Offered(window);
        });
        await AmbientLightWindow(page, Card("l1").Effect, async window => { await window.Working; other = Offered(window); });
        check(atOnce && before.Length == 0, "AMB-44 the window of a light opens at once, and Device, Zones and Driver ask the light nothing: " + string.Join(" ", before));
        check(one == ":stored,slow_wave,pulse,leds" && one == other, $"AMB-45 Hardware and Effect offer the same effects: {one}; {other}");

        // a fault is not the same as no effects
        await AmbientLightWindow(page, Card("l1").Hardware, async window =>
        {
            fake.Refuse = "the light sleeps";
            await AmbientEffectTab(window);
            string why = window.LineForVerification;
            bool offered = AmbientShown(window.CommandsForVerification.Again) && window.EditorForVerification == null && !AmbientShown(window.CommandsForVerification.Apply);
            RenderThemeCaptures((FrameworkElement)window.Content, 500, 480, "ambient-light-failed");
            AmbientClick(window.CommandsForVerification.Again); await window.Working;
            check(offered && why?.Contains("the light sleeps", StringComparison.OrdinalIgnoreCase) == true && window.EditorForVerification != null && window.LineForVerification == null && !AmbientShown(window.CommandsForVerification.Again) && window.Refusal == null, "AMB-45 effects that cannot be read are said with the reason, and are asked for again: " + why);
        });

        // the pictures ask no light that is not known to be there; a click does
        fake.Change(s => s["layout"][1]["enabled"] = false);
        await page.RefreshAsync();
        async Task<string> Pictured(string id)
        {
            fake.Take();
            var all = await tab.DialogsAsync(id);
            string parts = string.Join(",", all.Select(d => d.Part));
            foreach (var (_, dialog) in all) dialog.Close();
            return $"{parts} {Asked().Length > 0}";
        }
        string quiet = await Pictured("l2"), known = await Pictured("l1");
        fake.Change(s => s["lights"][1]["online"] = true); // left over from when it followed
        await page.RefreshAsync();
        string left = await Pictured("l2");
        fake.Change(s => s["layout"][3]["enabled"] = false); // plugged in, and left alone
        await page.RefreshAsync();
        string plugged = await Pictured("l4");
        fake.Change(s => s["lights"][1]["online"] = false);
        await page.RefreshAsync(); await Task.Delay(300);
        fake.Take();
        string[] clicked = null;
        await AmbientLightWindow(page, Card("l2").Effect, async window => { await window.Working; clicked = Asked(); });
        fake.Take();
        string[] mouse = null;
        await AmbientLightWindow(page, Card("l4").Effect, async window => { await window.Working; mouse = Asked(); });
        fake.Change(s => (s["layout"][1]["enabled"], s["layout"][3]["enabled"]) = (true, true));
        await page.RefreshAsync();
        check(!quiet.Contains("Effect") && quiet.EndsWith("False", StringComparison.Ordinal) && left == quiet && !plugged.Contains("Effect") && plugged.EndsWith("False", StringComparison.Ordinal) && mouse.Length > 0 && known.Contains("Effect") && clicked.Length > 0, $"AMB-45 the pictures of the windows ask a light that is left alone nothing, on the network or plugged in, a click on Effect does: {quiet}; {left}; {plugged}; {known}; {clicked.Length}, {mouse.Length}");

        // the rules of the card's Effect: not there, and a network light that is left alone and was not asked yet
        await AmbientLightWindow(page, Card("l2").Hardware, async window =>
        {
            fake.Take();
            await AmbientEffectTab(window);
            string why = window.LineForVerification;
            bool none = Asked().Length == 0 && !AmbientShown(Card("l2").Effect);
            fake.Change(s => s["layout"][1]["enabled"] = false);
            await page.RefreshAsync(); await window.Working;
            check(why == "The light is not connected." && none && AmbientShown(Card("l2").Effect) && window.EditorForVerification != null, $"AMB-45 the window asks a light for its effects when its card offers Effect, and not before: {why} {none}");
        });

        // AMB-62, through Hardware
        await AmbientLightWindow(page, Card("l1").Hardware, async window =>
        {
            await AmbientEffectTab(window);
            fake.Change(s => s["lights"][0]["identity"] = "another one");
            fake.Take();
            await AmbientApply(window, wave);
            string why = window.SaidForVerification;
            var kept = window.EditorForVerification.BuildResult();
            string[] sent = [.. fake.Take().Where(r => r.Contains("\"effect\""))];
            check(sent.Length == 0 && why?.StartsWith("Another light is there now", StringComparison.Ordinal) == true && kept is { Type: "slow_wave", Speed: 3, Direction: "left", Brightness: 2 }, $"AMB-62 through Hardware too a light that was exchanged while the window was open is not written to, and the choice stays: {why} {string.Join(" ", sent)}");
        });
        await AmbientLightWindow(page, Card("l1").Hardware, async window =>
        {
            await AmbientEffectTab(window);
            fake.EffectError = "the light did not take it";
            await AmbientApply(window, wave);
            string why = window.SaidForVerification;
            var kept = window.EditorForVerification.BuildResult();
            fake.EffectError = null; fake.Take();
            await AmbientApply(window);
            string sent = string.Join(" ", fake.Take().Where(r => r.Contains("\"effect\"")));
            check(why == "The light did not take it." && kept is { Type: "slow_wave", Speed: 3, Direction: "left", Brightness: 2 } && window.SaidForVerification == null && window.EditorForVerification != null && sent.Contains("\"id\":\"slow_wave\"") && sent.Contains("\"identity\":\"another one\""), $"AMB-62 through Hardware too what was refused is said, and the choice is applied again without choosing it anew: {why} {sent}");

            // AMB-44: whose it is, and back to the screen, as the card's switch does it
            await page.RefreshAsync();
            string shows = window.OwnerForVerification;
            bool back = AmbientShown(window.CommandsForVerification.Follow), kept2 = AmbientShown(window.CommandsForVerification.Keep);
            RenderThemeCaptures((FrameworkElement)window.Content, 500, 480, "ambient-light-effect");
            fake.Take();
            AmbientClick(window.CommandsForVerification.Follow); await window.Working;
            check(shows == "Shows its own effect: Slow wave" && back && !kept2 && Card("l1").Follows.IsChecked != null && tab.CardForVerification("l1").Says.EndsWith("Not saved yet", StringComparison.Ordinal) && window.OwnerForVerification == tab.CardForVerification("l1").Says && !AmbientShown(window.CommandsForVerification.Follow) && fake.Take().All(r => !r.Contains("\"save\"")),
                $"AMB-44 the window says what the light shows and gives it back to the screen, which waits for Save as on its card: {shows}; {window.OwnerForVerification}");
        });
        check(tab.MessageForVerification == null, "AMB-62 a refusal that was followed by an effect is not said on the page: " + tab.MessageForVerification);
    });

    Task VerifyAmbientOldWindow(Action<bool, string> check) => WithOldLights(async (fake, page) =>
    {
        page.Select(AmbientTab.Devices);
        var tab = page.DevicesForVerification;
        JsonNode Device(int at) => ((JsonArray)fake.Hardware["devices"])[at];
        LightEffectChoice breathing = new("1", 4, null, ["FF0000"], false, false, 128);
        await AmbientSettled(page); await tab.LookForVerification();
        await AmbientLightWindow(page, tab.CardForVerification("l1").Hardware, async window =>
        {
            var (follow, _, keep, _) = window.CommandsForVerification;
            await AmbientEffectTab(window);
            bool early = AmbientShown(keep) || AmbientShown(follow);
            fake.Take();
            await AmbientApply(window, breathing); await AmbientUntil(() => window.OwnerForVerification == "Shows its own effect: Breathing");
            string[] sent = fake.Take();
            bool offered = AmbientShown(keep) && AmbientShown(follow) && window.EditorForVerification != null;
            RenderThemeCaptures((FrameworkElement)window.Content, 500, 480, "ambient-light-keep");
            window.EditorForVerification.SpeedForVerification.Value = 7;
            bool edited = !AmbientShown(keep);
            await AmbientApply(window);
            bool again = AmbientShown(keep);
            fake.Take(); AmbientClick(keep); await window.Working;
            string saved = string.Join(" ", fake.Take());
            check(!early && sent.Length == 1 && sent[0].Contains("\"mode\"") && window.OwnerForVerification == "Shows its own effect: Breathing" && offered && edited && again && saved == """{"command":"hardware","action":"save_mode","device":"l1","identity":"identity of l1","mode":1,"name":"Breathing"}""",
                $"AMB-45 after Apply the window stays and offers to keep the effect in the light, until something else is chosen: {early} {sent.Length} {offered} {edited} {again} {window.OwnerForVerification} {saved}");

            await AmbientApply(window);
            fake.Refuse = "native write failed";
            await AmbientApply(window, breathing with { Speed = 6 });
            check(!AmbientShown(keep) && window.SaidForVerification?.Contains("native write failed", StringComparison.OrdinalIgnoreCase) == true && window.EditorForVerification.BuildResult() is { Type: "1", Speed: 6, Brightness: 128 }, "AMB-62 a mode that was refused through Hardware is said, stays chosen, and is not offered to be kept: " + window.SaidForVerification);

            await AmbientApply(window);
            bool there = AmbientShown(keep);
            fake.Change(_ => Device(0)["selection"]["modes"][0]["speed"] = 1);
            fake.Take(); AmbientClick(keep); await window.Working;
            check(there && fake.Take().Length == 0 && window.SaidForVerification?.StartsWith("The light shows another effect now", StringComparison.Ordinal) == true && !AmbientShown(keep), "AMB-62 another effect meanwhile is not written into the light: " + window.SaidForVerification);

            await AmbientApply(window);
            there = AmbientShown(keep);
            fake.Change(_ => Device(0)["identity"] = "another one");
            await tab.LookForVerification(); await AmbientUntil(() => !AmbientShown(keep));
            bool gone = !AmbientShown(keep);
            fake.Take(); await AmbientApply(window);
            check(there && gone && fake.Take().Length == 0 && window.SaidForVerification?.StartsWith("Another light is there now", StringComparison.Ordinal) == true && window.EditorForVerification.BuildResult() is { Type: "1", Speed: 6 }, $"AMB-62 a light of this program that was exchanged is not written to either, and nothing is kept in it: {there} {gone} {window.SaidForVerification}");

            fake.Take(); AmbientClick(follow); await window.Working;
            await AmbientUntil(() => window.OwnerForVerification == "Shows the screen's colours");
            check(string.Join(" ", fake.Take()) == """{"command":"hardware","action":"ambience","device":"l1","identity":"another one"}""" && window.OwnerForVerification == "Shows the screen's colours" && !AmbientShown(follow), "AMB-44 the window gives a light back to the screen: " + window.OwnerForVerification);

            fake.Change(s => s["screen"]["lighting_disabled"] = true); await page.RefreshAsync();
            bool held = !window.CommandsForVerification.Apply.IsEnabled && window.LineForVerification?.StartsWith("Not while the lights are off", StringComparison.Ordinal) == true;
            fake.Change(s => s["screen"]["lighting_disabled"] = false); await page.RefreshAsync();
            check(held && window.CommandsForVerification.Apply.IsEnabled && window.LineForVerification == null, "AMB-36 no effect can be applied while this program refuses it, and the window says why");
        });

        await AmbientLightWindow(page, tab.CardForVerification("\0native-1").Hardware, async window =>
        {
            await AmbientEffectTab(window);
            string whose = window.OwnerForVerification;
            fake.Take(); await AmbientApply(window, new("1", 4, "right", [], false, false), part: 1);
            check(whose == "Not in the light map" && fake.Take().Length == 1 && window.SaidForVerification == null && !AmbientShown(window.CommandsForVerification.Follow) && !AmbientShown(window.CommandsForVerification.Keep), "AMB-59 a light outside the light map says so, and an effect of one zone is not offered to be kept: " + whose);
        });
        await AmbientLightWindow(page, tab.CardForVerification("\0native-1").Hardware, async window =>
        {
            await AmbientEffectTab(window);
            void Part(int at) => window.EditorForVerification.PartsForVerification.SelectedIndex = at;
            string Now() => window.EditorForVerification.BuildResult() is var now ? $"{now.Type} {now.Speed}" : null;
            string Round() { Part(2); Part(1); return Now(); }
            Part(1); string opened = Now();
            window.EditorForVerification.SpeedForVerification.Value = 2;
            await AmbientApply(window); string taken = Round();
            window.EditorForVerification.SpeedForVerification.Value = 5;
            fake.Refuse = "native write failed";
            await AmbientApply(window); string refused = Now();
            window.EditorForVerification.SpeedForVerification.Value = 3;
            await AmbientApply(window); string again = Round();
            check((opened, taken, refused, again) == ("1 4", "1 2", "1 5", "1 3") && window.SaidForVerification == null, $"AMB-62 another zone and back shows what this one was given last: {opened}, {taken}, {refused}, {again}");
            Part(0); await AmbientApply(window); Part(1);
            check(Now().StartsWith("0:leds", StringComparison.Ordinal), "AMB-62 after an effect of the whole light a zone does not show its earlier one: " + Now());
        });
        await AmbientLightWindow(page, tab.CardForVerification("l4").Hardware, async window =>
        {
            await AmbientEffectTab(window);
            check(window.LineForVerification == "This light has no effects to choose here." && !AmbientShown(window.CommandsForVerification.Again) && !AmbientShown(window.CommandsForVerification.Apply), "AMB-45 a light without effects says so: " + window.LineForVerification);
        });
    });
}
#endif
