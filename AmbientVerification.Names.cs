#if DEBUG
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using FileExplorer.Ambient;
using FileExplorer.Automations;
using FileExplorer.Thermals;

namespace FileExplorer;

// AMB-63 (docs/AMBILIGHT-PARITY.md): what the page has in lists and dialogs, by name; and what is applied long after it was looked at.
public partial class MainWindow
{
    static async Task NameLight(string name, string value) => await AmbientControls.Find(await AmbientControls.ReadAsync(), name).Plan(value)();
    /// Also what is refused before anything is asked.
    static async Task<string> LightError(Func<Task> run)
    {
        try { return await AmbientError(run); } catch (ArgumentException error) { return error.Message; }
    }
    static async Task<string> LightNamed(string name) => AmbientControls.Find(await AmbientControls.ReadAsync(), name).Value;

    static async Task VerifyAmbientNames(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        fake.Change(s => s["effect_profiles"] = new JsonArray("Evening", "evening", "-"));
        AmbientClient.UseForVerification(() => fake.Endpoint);
        try
        {
            string exact = await LightError(() => NameLight("profile", "evening")), sent = fake.Take()[^1];
            string which = await LightError(() => NameLight("profile", "EVENING"));
            check(exact == null && sent.Contains("\"evening\"") && which?.Contains("more than one") == true && await LightError(() => NameLight("profile", "-")) == null, $"AMB-63 names that differ only in capital letters are told apart: {exact} {sent} {which}");

            string made = await LightError(() => NameLight("save_profile", "Night")), again = await LightError(() => NameLight("save_profile", "Night")), empty = await LightError(() => NameLight("save_profile", " "));
            var late = AmbientControls.Find(await AmbientControls.ReadAsync(), "save_profile").Plan("Late");
            fake.Change(s => ((JsonArray)s["effect_profiles"]).Add((JsonNode)"Late"));
            fake.Take();
            string raced = await LightError(late);
            bool nothing = fake.Take().Length == 0;
            string replaced = await LightError(() => NameLight("replace_profile", "Night")), removed = await LightError(() => NameLight("remove_profile", "Night"));
            check(made == null && again?.Contains("replace_profile") == true && empty != null && raced?.Contains("already") == true && nothing && replaced == null && removed == null && !(await AmbientClient.Shared.StateAsync()).EffectProfiles.Contains("Night"),
                $"AMB-63 a profile is saved, replaced only when that is said, and removed: {made} {again} {raced} {replaced} {removed}");

            await NameLight("programs", "add Game.exe"); await NameLight("program_level.l3", "game.exe: 35"); await NameLight("program_level.Desk lamp", "player.exe: usual");
            var levels = fake.Read(s => s["settings"]["fullscreen_profiles"]);
            string told = await LightNamed("program_level.l3"), all = await LightNamed("programs");
            await NameLight("programs", "remove game.exe");
            check(levels["game.exe"].Number("l3") == 35 && levels["player.exe"].Number("l1") == null && told == "game.exe: 35" && all == "game.exe, player.exe" && await LightNamed("programs") == "player.exe"
                && await LightError(() => NameLight("program_level.l3", "game: 35")) != null, $"AMB-63 programs have levels of their own by name: {told} / {all}");

            await NameLight("output.enabled", "off");
            bool off = fake.Read(s => s["settings"]["enabled"]).ToString() == "false" && fake.Read(s => s["screen"]["lighting_disabled"]).ToString() == "false";
            await NameLight("output.enabled", "on");
            await NameLight("screen.left_out", @"add D:\Films\Other.exe");
            string left = await LightNamed("screen.left_out");
            await NameLight("screen.left_out", @"remove d:\films\other.exe");
            await NameLight("shortcut.warmer", "ctrl + alt + f5");
            string key = await LightNamed("shortcut.warmer"), taken = await LightError(() => NameLight("shortcut.cooler", "Ctrl+Alt+F5")), odd = await LightError(() => NameLight("shortcut.cooler", "Ctrl+Enter"));
            await NameLight("shortcut.warmer", "none");
            check(off && left.Contains(@"D:\Films\Other.exe") && !(await LightNamed("screen.left_out")).Contains("Other") && key == "Ctrl+Alt+F5" && taken?.Contains("already") == true && odd != null && await LightNamed("shortcut.warmer") == "none",
                $"AMB-63 the lights' switch, programs that are left out and shortcuts: {off} {left} {key} {taken}");

            fake.Change(s => s["unpaired"] = new JsonArray(new JsonObject { ["id"] = "nanoleaf-9", ["kind"] = "nanoleaf", ["address"] = "192.0.2.9", ["model"] = "NL00", ["sections"] = 30 }));
            string waits = await LightNamed("network_lights");
            fake.Found = [new JsonObject { ["kind"] = "nanoleaf", ["address"] = "192.0.2.19", ["model"] = "NL00", ["usable"] = true, ["added"] = false, ["again"] = "nanoleaf-9", ["sections"] = 30 }];
            await NameLight("network_lights", "find");
            string answered = await LightNamed("network_lights");
            fake.Take();
            await NameLight("network_lights", "pair nanoleaf-9"); await NameLight("network_lights", "add govee 192.0.2.20"); await NameLight("network_lights", "remove l2");
            string[] asked = fake.Take();
            check(waits.Contains("nanoleaf-9 192.0.2.9 (has to be paired)") && answered.Contains("found: nanoleaf 192.0.2.19 (to be paired as nanoleaf-9)") && asked is [_, var pair, var add, var gone] && pair.Contains("\"device\":\"nanoleaf-9\"") && pair.Contains("192.0.2.19") && pair.Contains("\"sections\":30") && add.Contains("govee") && gone.Contains("remove")
                && await LightError(() => NameLight("network_lights", "remove l3")) != null, $"AMB-63 AMB-64 lights on the network are looked for, added, paired where they are by now, and removed: {waits} {answered} / {string.Join(" ", asked)}");

            await NameLight("awake_times", "30, 1:30");
            AutomationDevices.SetForVerification(await AmbientControls.ReadAsync());
            var step = AutomationSteps.Of("lights.awake");
            string[] offered = [.. step.Options[0].Choices().Select(c => c.Id + "=" + c.Name)];
            var run = new AutomationRun(AutomationItem.New("Test"), "manual", _ => { }, (_, _) => Task.FromResult<string>(null));
            async Task<(string Said, string Mode, long Seconds)> Awake(string what, string time)
            {
                string said = await step.RunAsync(new("lights.awake", new() { ["do"] = what, ["time"] = time }), run, CancellationToken.None);
                var awake = fake.Read(s => s["status"]["awake"]);
                return (said, awake.Text("mode"), awake.Text("mode") == "interval" ? awake.Whole("interval_seconds", 0) : awake.Whole("until_ms", 0));
            }
            var listed = await Awake("90", null);
            var typed = await Awake("time", "2:15");
            var clock = await Awake("time", "until 23:59");
            var end = DateTimeOffset.FromUnixTimeMilliseconds(clock.Seconds).LocalDateTime;
            check(offered.Contains("30=For 30 minutes") && offered.Contains("90=For 1 hour 30 minutes") && !offered.Any(o => o.StartsWith("120=")) && listed == (null, "interval", 5400) && typed == (null, "interval", 8100) && clock.Mode == "expiration" && end > DateTime.Now
                && end is { Hour: 23, Minute: 59 } && (await Awake("time", "soon")).Said != null, $"AMB-63 keep awake's step offers the page's own times and any other: {string.Join(", ", offered)} {listed} {typed} {end}");

            var watch = Stopwatch.StartNew();
            var found = NameLight("identify", "l1");
            await Task.Delay(1500);
            bool held = !found.IsCompleted && fake.Connected > 0;
            await found;
            check(held && watch.Elapsed > TimeSpan.FromSeconds(2), $"AMB-63 a light that is looked for stays lit until it was seen, also from the command line: {watch.Elapsed}");

            using var old = new FakeLightProgram();
            old.MakeOld();
            List<string> warm = [];
            foreach (var program in new[] { fake, old })
            {
                AmbientClient.UseForVerification(() => program.Endpoint);
                program.Change(s => (s["screen"]["managed"], s["screen"]["screen_disabled"], s["screen"]["screen_pause"]) = (false, true, new JsonObject { ["kind"] = "forever", ["until"] = 0 }));
                await NameLight("warm_screen", "on");
                warm.Add(await LightNamed("warm_screen") + " " + program.Read(s => s["screen"]["managed"]));
            }
            check(warm.All(w => w == "on true"), "AMB-63 the warm screen comes on when it was not used and paused: " + string.Join(", ", warm));

            await NameLight("leds.native-1.1", "7"); await NameLight("option.native-1.order", "GRB");
            string token = await LightNamed("option.native-1.access_token"), wrong = await LightError(() => NameLight("option.native-1.gain", "9"));
            string saved = await LightError(() => NameLight("save_profile", "EVENING")), fresh = await LightError(() => NameLight("save_profile", "Night"));
            check(await LightNamed("leds.native-1.1") == "7" && await LightNamed("option.native-1.order") == "GRB" && token == "hidden" && wrong?.Contains("0.5") == true && saved?.Contains("already") == true && fresh == null
                && (await AmbientControls.ReadAsync()).All(c => c.Name is not ("remove_profile" or "awake_times" or "network_lights")), $"AMB-63 a light outside the light map is set up by name, and profiles of the OpenRGB program are files: {token} {wrong} {saved} {fresh}");
        }
        finally { AutomationDevices.SetForVerification(null); AmbientClient.UseForVerification(null); }
    }

    static async Task VerifyAmbientEffectNames(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        try
        {
            async Task<string> Set(string name, string value) => await LightError(() => NameLight(name, value)) ?? await LightNamed(name);
            string takes = AmbientControls.Find(await AmbientControls.ReadAsync(), "effect.l1").Takes;
            string[] own = [await Set("effect.l1", "Slow wave: FF0000, 00FF00; speed 3; brightness 2; direction out"), await Set("effect.l1", "slow_wave; speed 1"), await Set("effect.l1", "Slow wave; RANDOM")];
            check(own.SequenceEqual(["Slow wave: FF0000, 00FF00; speed 3; brightness 2; direction out", "Slow wave: FF0000, 00FF00; speed 1; brightness 2; direction out", "Slow wave; random; speed 1; brightness 2; direction out"])
                && takes.Contains("Slow wave (2 colours; random; speed 1 to 3; brightness 1 to 3; direction left, out)"), "AMB-63 an effect has its speed, brightness, direction and random colours by name, and tells what it takes: " + string.Join(" | ", own) + " / " + takes);
            string back = await Set("effect.l1", own[0]);
            fake.Take();
            string[] refused = [await Set("effect.l1", "Slow wave; speed 4"), await Set("effect.l1", "Slow wave; direction up"), await Set("effect.l1", "Pulse; random"), await Set("effect.l1", "Slow wave: FF0000; random"), await Set("effect.l1", "Slow wave; loud")];
            bool before = fake.Take().Length == 0;
            fake.KnowsEffects = false;
            string unknown = await Set("effect.l1", "Slow wave; speed 4");
            check(back == own[0] && before && refused.All(r => r.Contains("Slow wave") || r.Contains("Pulse") || r.Contains("not both")) && unknown.Contains("speed 1 to 3") && fake.Take().All(a => !a.Contains("\"effect\":")), "AMB-63 what is read can be set again, and what an effect does not take changes nothing: " + string.Join(" | ", refused) + " | " + unknown);

            using var old = new FakeLightProgram();
            old.MakeOld();
            AmbientClient.UseForVerification(() => old.Endpoint);
            string[] there = [await Set("effect.l1", "Breathing: 112233, 445566; speed 10; brightness 0"), await Set("effect.l1", "Breathing; random"), await Set("effect.l1", "Wave; speed 19001; direction vertical"), await Set("effect.native-1.1", "Wave; speed 5; direction right")];
            check(there.SequenceEqual(["Breathing: 112233, 445566; speed 10; brightness 0", "Breathing; random; speed 10; brightness 0", "Speed is outside the driver's supported range.", "Wave; speed 5; direction right"]), "AMB-63 the same for the OpenRGB program's lights and zones: " + string.Join(" | ", there));
        }
        finally { AmbientClient.UseForVerification(null); }
    }

    /// Between the plan and its run somebody reads what would change; until then anything may happen.
    static async Task VerifyAmbientLateApply(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        using var other = new FakeLightProgram();
        fake.MakeOwn(); other.MakeOwn();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        var shown = DownloadChangeWindow.ShownForVerification;
        try
        {
            async Task<Func<Task>> Plan(string name, string value) => AmbientControls.Find(await AmbientControls.ReadAsync(), name).Plan(value);
            var effect = await Plan("effect.l1", "Pulse");
            fake.Change(s => ((JsonArray)s["lights"])[0]["identity"] = "identity of another");
            fake.Take();
            string exchanged = await LightError(effect);
            check(exchanged?.StartsWith("Another light is there now") == true && fake.Take().All(a => !a.Contains("\"effect\":")) && fake.Read(s => ((JsonArray)s["layout"])[0]["enabled"]).ToString() == "true", "AMB-63 an effect is not given to a light that was exchanged meanwhile: " + exchanged);

            var preview = await Plan("screen.preview", "on"); var still = await Plan("screen.preview", "off"); var toggle = await Plan("lights", "toggle");
            fake.Change(s => s["screen"]["preview"] = true);
            await preview();
            bool on = fake.Read(s => s["screen"]["preview"]).ToString() == "true";
            await still();
            bool ended = fake.Read(s => s["screen"]["preview"]).ToString() == "false";
            fake.Change(s => s["screen"]["lighting_disabled"] = true);
            await toggle();
            check(on && ended && fake.Read(s => s["screen"]["lighting_disabled"]).ToString() == "false", "AMB-63 a preview and a turn over go by how it is when they run");

            string automatic = await LightError(() => NameLight("awake_display", "on"));
            await NameLight("awake", "always");
            var display = await Plan("awake_display", "on");
            await NameLight("awake", "off");
            fake.Take();
            string late = await LightError(display);
            check(automatic != null && late == automatic && fake.Take().Length == 0, "AMB-63 the screen is kept on only where the page can do it too: " + late);

            var level = AmbientControls.Find(await AmbientControls.ReadAsync(), "level");
            async Task<DownloadChangeWindow.Outcome> Ask(AmbientControl control, string value, Action meanwhile)
            {
                DownloadChangeWindow.ShownForVerification = window => { meanwhile(); return window.ApplyForVerification(); };
                return await McpTools.AskLights(control, value, control.Plan(value), CancellationToken.None);
            }
            fake.Change(s => s["effect_profiles"] = new JsonArray("Evening"));
            var replace = await Plan("replace_profile", "Evening");
            fake.Change(s => s["effect_profiles"] = new JsonArray("evening"));
            fake.Take();
            string without = await LightError(replace);
            check(without?.Contains("not there any more") == true && fake.Take().Length == 0, "AMB-63 a profile that was removed meanwhile is not made again: " + without);

            var place = AmbientControls.Find(await AmbientControls.ReadAsync(), "screen.place");
            var kept = await Ask(place, "1.5, 2", () => { });
            var lost = await Ask(place, "3.5, 4", () => fake.Forgets = true);
            var stays = await Ask(level, "71", () => { });
            fake.Forgets = false;
            check(kept is { State: "Accepted" } && (kept.State, kept.Detail) == (lost.State, lost.Detail) && JsonSerializer.Serialize(kept.After) == JsonSerializer.Serialize(lost.After) && stays is { State: "Accepted" } && stays.Detail.Contains("but it says now"),
                $"AMB-63 whether a private value was kept is not told to agents, of any other it is: {kept.Detail} / {stays.Detail}");
            void Swap() => AmbientClient.UseForVerification(() => other.Endpoint);
            other.Change(s => s["intensity"]["master"] = 55);
            var read = await Ask(level, "44", Swap);
            check(read.State == "Confirmed" && JsonSerializer.Serialize(read.After).Contains("44") && other.Read(s => s["intensity"]["master"]).ToString() == "55", $"AMB-63 a change is read back from the light program that took it: {read.State} {read.Detail}");
            await WithEnd(async steps =>
            {
                ThermalsSettings.Set(ThermalsSettings.AmbientKey, true);
                AmbientClient.UseForVerification(() => fake.Endpoint);
                steps.Pid = null;
                var running = AmbientControls.Find(await AmbientControls.ReadAsync(), "running");
                var joined = await Ask(running, "off", () => steps.Pid = 9);
                check(joined is { State: "Not applied" } && joined.Detail.StartsWith("Other light programs") && steps.Take() == "" && !AmbientEnd.Is, "AMB-63 a light program that came meanwhile is not ended with the other one: " + joined.Detail);
                steps.Pid = null;
                var end = await Ask(running, "off", Swap);
                string took = steps.Take();
                AmbientClient.UseForVerification(() => fake.Endpoint);
                var same = await Ask(running, "off", () => { });
                check(end.State == "Not applied" && end.Detail.StartsWith("Another light program") && took == "" && same.State == "Accepted" && steps.Take() == "engine ends" && AmbientEnd.Is, $"AMB-63 only the light program that was looked at is ended: {end.State} {end.Detail} {took} / {same.State}");
                AmbientEnd.Forget();
                steps.Pid = 7;
                await Ask(running, "off", () => { });
                string both = steps.Take();
                check(both == "engine ends, program ends", "AMB-63 as on the page, both are ended where both ran: " + both);
            });
        }
        finally { DownloadChangeWindow.ShownForVerification = shown; AmbientClient.UseForVerification(null); }
    }

    /// The same for the OpenRGB program, whose requests hold a light's whole effect or all its options; and long lists of colours.
    static async Task VerifyAmbientLateOld(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOld();
        fake.Change(_ =>
        {
            var modes = (JsonArray)((JsonArray)fake.Hardware["devices"])[3]["modes"];
            modes.Add((JsonNode)FakeLightProgram.OldMode(5, "Many", FakeLightProgram.Palette, colours: (1, 1000), colourMode: 2));
            modes.Add((JsonNode)FakeLightProgram.OldMode(6, "Glow", 0)); modes.Add((JsonNode)FakeLightProgram.OldMode(7, "glow", 0));
        });
        AmbientClient.UseForVerification(() => fake.Endpoint);
        try
        {
            async Task<Func<Task>> Plan(string name, string value) => AmbientControls.Find(await AmbientControls.ReadAsync(), name).Plan(value);
            async Task<string> Late(string name, string value, params (string Name, string Value)[] meanwhile)
            {
                var plan = await Plan(name, value);
                foreach (var one in meanwhile) await NameLight(one.Name, one.Value);
                return await LightError(plan) ?? await LightNamed(name);
            }
            string order = await Late("option.native-1.order", "GRB", ("option.native-1.gain", "0.9")), gain = await LightNamed("option.native-1.gain"), clash = await Late("option.native-1.gain", "0.7", ("option.native-1.gain", "1.1"));
            check(order == "GRB" && gain == "0.9" && clash.Contains("changed meanwhile") && await LightNamed("option.native-1.gain") == "1.1", $"AMB-63 one option of a driver leaves the others as they are by then: {order} {gain} {clash}");

            await NameLight("effect.l1", "Breathing: 112233; speed 3; brightness 200"); await NameLight("effect.native-1.1", "Wave; speed 2; direction left");
            string light = await Late("effect.l1", "Breathing; speed 8", ("effect.l1", "Breathing: AABBCC; brightness 50")), zone = await Late("effect.native-1.1", "Wave; speed 5", ("effect.native-1.1", "Wave; direction right"));
            check(light == "Breathing: AABBCC; speed 8; brightness 50" && zone == "Wave; speed 5; direction right", $"AMB-63 a speed alone leaves the rest of an effect as it is by then, for a light and a zone: {light} / {zone}");

            await NameLight("effect.native-1", "Many: 000001, 000002; 401 colours");
            string all = await LightNamed("effect.native-1");
            await NameLight("effect_colours.native-1.401-401", "#abcdef");
            await NameLight("effect.native-1", all);
            var parts = (await AmbientControls.ReadAsync()).Where(c => c.Name.StartsWith("effect_colours.native-1.", StringComparison.Ordinal)).ToArray();
            string[] colours = [.. parts.SelectMany(p => p.Value.Split(", "))];
            string few = await LightError(() => NameLight("effect_colours.native-1.201-400", "FF0000")), gone = await Late("effect_colours.native-1.1-200", parts[0].Value, ("effect.native-1", "Many; 300 colours"));
            check(all == "Many; 401 colours" && parts.Length == 3 && parts.All(p => p.Value.Length <= 2000) && colours.Length == 401 && colours[0] == "000001" && colours[1..400].All(c => c == "000002") && colours[400] == "ABCDEF" && few?.Contains("200 colours") == true && gone.Contains("another number of colours"),
                $"AMB-63 each colour of a long list is read and changed by name, and the others stay: {all} {parts.Length} {colours.Length} {colours[^1]} / {few} / {gone}");

            await NameLight("effect.native-1", "glow");
            string glow = await LightNamed("effect.native-1"), either = await LightError(() => NameLight("effect.native-1", "GLOW"));
            fake.Change(s => { var lights = (JsonArray)s["intensity"]["devices"]; (lights[0]["name"], lights[2]["name"]) = ("Lamp", "lamp"); });
            var named = await AmbientControls.ReadAsync();
            string which = null;
            try { AmbientControls.Find(named, "level.LAMP"); } catch (ArgumentException error) { which = error.Message; }
            check(glow == "glow" && either?.Contains("Glow, glow") == true && AmbientControls.Find(named, "level.Lamp").Name == "level.l1" && AmbientControls.Find(named, "level.lamp").Name == "level.l3" && which?.Contains("level.l1, level.l3") == true,
                $"AMB-63 effects and lights whose names differ only in capital letters are told apart: {glow} / {either} / {which}");
        }
        finally { AmbientClient.UseForVerification(null); }
    }

    /// AMB-62: the effect that was chosen has another name or number by then; and a palette without a colour.
    static async Task VerifyAmbientChanged(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        using var own = new FakeLightProgram();
        fake.MakeOld(); own.MakeOwn();
        JsonArray Modes(int light) => (JsonArray)((JsonArray)fake.Hardware["devices"])[light]["modes"];
        fake.Change(_ =>
        {
            Modes(3).Add((JsonNode)FakeLightProgram.OldMode(1, "Many", FakeLightProgram.Palette, colours: (0, 401), colourMode: 2));
            Modes(3).Add((JsonNode)FakeLightProgram.OldMode(2, "Flash", FakeLightProgram.Palette, colours: (0, 1), colourMode: 2));
        });
        AmbientClient.UseForVerification(() => fake.Endpoint);
        try
        {
            async Task<string> Late(string name, string value, Action meanwhile)
            {
                var plan = AmbientControls.Find(await AmbientControls.ReadAsync(), name).Plan(value);
                meanwhile();
                fake.Take(); own.Take();
                string said = await LightError(plan);
                return said + (fake.Take().Length == 0 && own.Take().All(r => !r.Contains("\"effect\":")) ? "" : " SENT");
            }
            void Call(JsonNode modes, int at, string name) => fake.Change(_ => modes[at]["name"] = name);
            JsonNode Zone() => ((JsonArray)((JsonArray)fake.Hardware["devices"])[3]["zones"])[1]["modes"];
            const string changed = "The light's effects have changed. Nothing was changed.";
            string number = await Late("effect.l1", "1; speed 4", () => Call(Modes(0), 1, "Flicker"));
            string moved = await Late("effect.l1", "Flicker; speed 4", () => { Call(Modes(0), 1, "Wave"); Call(Modes(0), 2, "Flicker"); });
            string zone = await Late("effect.native-1.1", "1; speed 2", () => Call(Zone(), 1, "Tide"));
            await NameLight("effect.native-1", "Many: 010203; 401 colours");
            string part = await Late("effect_colours.native-1.401-401", "FF0000", () => Call(Modes(3), 1, "More"));
            Call(Modes(3), 1, "Many");
            AmbientClient.UseForVerification(() => own.Endpoint);
            string engine = await Late("effect.l1", "slow_wave; speed 1", () => own.WaveName = "Swell");
            AmbientClient.UseForVerification(() => fake.Endpoint);
            check(number == changed && moved == changed && zone == changed && part == changed && engine == changed, $"AMB-62 an effect whose name or number changed is not shown by name: {number} / {moved} / {zone} / {part} / {engine}");

            async Task<string> Set(string value) => await LightError(() => NameLight("effect.native-1", value)) ?? await LightNamed("effect.native-1");
            string few = await Set("Many: 000001, 000002"), none = await Set("Many; 0 colours"), kept = await Set("Many"), same = await Set(none), back = await Set(few), fresh = await Set("Flash"), flash = await Set("Flash; 0 colours"), one = await Set("Flash: 0000FF");
            string takes = AmbientControls.Find(await AmbientControls.ReadAsync(), "effect.native-1").Takes;
            check(few == "Many: 000001, 000002" && none == "Many; 0 colours" && kept == none && same == none && back == few && fresh == "Flash: FFFFFF" && flash == "Flash; 0 colours" && one == "Flash: 0000FF" && takes.Contains("Many (0 to 401 colours)") && takes.Contains("Flash (0 to 1 colours)"),
                $"AMB-63 a palette can have no colour where the light allows it, and that is read and set again: {few} / {none} / {kept} / {same} / {back} / {fresh} / {flash} / {one}");
        }
        finally { AmbientClient.UseForVerification(null); }
    }

    /// A driver's option is read back as its kind is: numbers by their value, texts and choices by each sign.
    static async Task VerifyAmbientOptionNames(Action<bool, string> check)
    {
        bool before = Settings.CommandLine;
        var known = AutomationDevices.Lights;
        using var fake = new FakeLightProgram();
        fake.MakeOld();
        JsonNode Light() => ((JsonArray)fake.Hardware["devices"])[3];
        fake.Change(_ =>
        {
            Light()["schema"]["properties"]["label"] = new JsonObject { ["type"] = "string" };
            Light()["schema"]["properties"]["size"] = new JsonObject { ["enum"] = new JsonArray("A 1", "a1", "a1 ") };
            (Light()["configuration"]["label"], Light()["configuration"]["size"]) = ("Desk", "A 1");
        });
        AmbientClient.UseForVerification(() => fake.Endpoint);
        try
        {
            Settings.CommandLine = true;
            var run = new AutomationRun(AutomationItem.New("Test"), "manual", _ => { }, (_, _) => Task.FromResult<string>(null));
            Task<(int Code, string Out, string Err)> Say(string option, string value) => SayLights("set", "option.native-1." + option, value);
            Task<string> Step(string option, string value) => AutomationSteps.Of("lights.set").RunAsync(new("lights.set", new() { ["name"] = "option.native-1." + option, ["value"] = value }), run, CancellationToken.None);
            var comma = await Say("gain", "0,9"); var power = await Say("gain", "11e-1"); var whole = await Say("tries", " 5 "); var text = await Say("label", "50 % Up"); var size = await Say("size", "a1");
            string step = await Step("gain", "0,8"), steps = await Step("label", "50% up");
            check(comma == (0, "0.9", "") && power == (0, "1.1", "") && whole == (0, "5", "") && text == (0, "50 % Up", "") && size == (0, "a1", "") && step == null && steps == null, $"AMB-63 an option counts as set in every way its value can be written: {comma} {power} {whole} {text} {size} / {step} {steps}");
            var empty = await AmbientControls.SetAsync(AmbientControls.Find(await AmbientControls.ReadAsync(), "option.native-1.label"), "");
            await NameLight("option.native-1.label", "50% up");
            fake.Forgets = true;
            var spaced = await Say("label", "50 % up"); var large = await Say("label", "50% UP"); var other = await Say("size", "A 1"); var lost = await Say("gain", "0,7");
            string failed = await Step("label", "50 % up");
            fake.Forgets = false;
            check(empty.Held && new[] { spaced, large, other, lost }.All(r => r.Code == 1 && r.Err.Contains("has another value now")) && failed != null, $"AMB-63 a text or a choice that differs in a space, a sign or a capital letter is not said to be set: {empty.Say} {spaced} {large} {other} {lost} / {failed}");

            // the ways that take a text in: an agent's request and the editor of an automation
            string Stored(string option) => (string)Light()["configuration"][option];
            List<string> rows = [];
            DownloadChangeWindow.ShownForVerification = window => { rows.AddRange(window.RowsForVerification); return window.ApplyForVerification(); };
            McpReview.HereForVerification = true;
            async Task<string> Agent(string option, string value)
            {
                await McpTools.Query("set_lights", JsonSerializer.SerializeToElement(new { name = "option.native-1." + option, value }), CancellationToken.None);
                return Stored(option);
            }
            string[] agent = [await Agent("label", " Left side "), await Agent("size", "a1 "), await Agent("label", "")];
            check(agent.SequenceEqual([" Left side ", "a1 ", ""]) && rows is [var spaces, _, var clear] && spaces.EndsWith("\u201C Left side \u201D") && clear.EndsWith("\u201C\u201D"), $"AMB-63 an agent's text for a driver is set as it was written, and the review shows its spaces: {string.Join("|", agent)} {string.Join("|", rows)}");

            AutomationDevices.SetForVerification(await AmbientControls.ReadAsync());
            async Task<string> Edited(string name, string value)
            {
                var editor = AutomationEditor.MakeForVerification(AutomationItem.New("Test") with { Steps = [new("lights.set", value == null ? new() { ["name"] = name } : new() { ["name"] = name, ["value"] = value })] });
                if (!editor.TakeForVerification()) return "refused: " + editor.ProblemForVerification;
                return await AutomationSteps.Of("lights.set").RunAsync(editor.Result.Steps[0], run, CancellationToken.None) ?? Stored(name[(name.LastIndexOf('.') + 1)..]);
            }
            string[] typed = [await Edited("option.native-1.label", " Right "), await Edited("option.native-1.label", null), await Edited("option.native-1.label", "  "), await Edited("option.native-1.size", "a1 "), await Edited("option.native-1.gain", null), await Edited("level.l1", " ")];
            check(typed[..4].SequenceEqual([" Right ", "", "  ", "a1 "]) && typed[4..].All(t => t.StartsWith("refused: ") && t.Contains("fill in Value")), "AMB-63 the editor of an automation keeps a driver's text as it was typed, also an empty one, and still asks for any other value: " + string.Join("|", typed));
        }
        finally { AutomationDevices.SetForVerification(known); McpReview.HereForVerification = false; DownloadChangeWindow.ShownForVerification = null; Settings.CommandLine = before; AmbientClient.UseForVerification(null); }
    }

    /// What is said after a change is how it is then, from the program that took it.
    static async Task VerifyAmbientAfter(Action<bool, string> check)
    {
        bool before = Settings.CommandLine;
        using var fake = new FakeLightProgram();
        using var other = new FakeLightProgram();
        fake.MakeOwn(); other.MakeOwn();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        try
        {
            Settings.CommandLine = true;
            other.Change(s => s["intensity"]["master"] = 55);
            var turned = await SayLights("set", "lights", "toggle");
            var plain = await SayLights("set", "level", " 40% ");
            fake.Meanwhile = _ => AmbientClient.UseForVerification(() => other.Endpoint);
            var swapped = await SayLights("set", "level", "41");
            AmbientClient.UseForVerification(() => fake.Endpoint);
            fake.Forgets = true;
            var lost = await SayLights("set", "level", "60");
            var run = new AutomationRun(AutomationItem.New("Test"), "manual", _ => { }, (_, _) => Task.FromResult<string>(null));
            Task<string> Step(string level) => AutomationSteps.Of("lights.level").RunAsync(new("lights.level", new() { ["light"] = "level", ["level"] = level }), run, CancellationToken.None);
            string failed = await Step("61");
            fake.Forgets = false;
            string done = await Step("61");
            check(turned == (0, "off", "") && plain == (0, "40", "") && swapped == (0, "41", "") && lost.Code == 1 && lost.Out == "" && lost.Err.Contains("it says now: 41") && failed?.Contains("it says now: 41") == true && done == null,
                $"AMB-63 a change is said to be done as it is read back, on the command line and in automations: {turned} {plain} {swapped} {lost} / {failed} {done}");
        }
        finally { Settings.CommandLine = before; AmbientClient.UseForVerification(null); }
    }

    /// What agents get to know, and when nothing has to be asked.
    static async Task VerifyAmbientTold(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        fake.Change(s =>
        {
            s["screen"]["settings"]["Location"] = new JsonObject { ["Latitude"] = 12.3456789, ["Longitude"] = 67.891 };
            s["intensity"]["master"] = 0;
            s["effect_profiles"] = new JsonArray("-");
            s["settings"]["fullscreen_profiles"] = new JsonObject { ["secret.exe"] = new JsonObject { ["l1"] = 40 } };
            s["screen"]["settings"][AmbientSettings.Left] = new JsonArray(@"D:\Secret\other.exe");
        });
        AmbientClient.UseForVerification(() => fake.Endpoint);
        try
        {
            var all = await AmbientControls.ReadAsync();
            bool Nothing(string name, string value) => McpTools.NothingToDo(AmbientControls.Find(all, name), value);
            check(AmbientControls.Find(all, "screen.place").Value == "12.3456789, 67.891" && !Nothing("screen.place", "12.3456789, 67.891") && !Nothing("screen.place", "1, 2") && Nothing("level", "0%") && !Nothing("level", "1")
                && AmbientControls.Find(all, "lights").Value == "off" && !Nothing("lights", "off") && !Nothing("profile", "-") && AmbientControls.Find(all, "programs").Value == "secret.exe" && !Nothing("programs", "secret.exe"), "AMB-63 only a stored value that agents may know is said to be so already");
            string told = JsonSerializer.Serialize(McpTools.LightsView(all));
            check(!told.Contains("12.345") && !told.Contains("ecret") && !told.Contains("192.0.2"), "AMB-63 agents are not told the place, programs and addresses");

            AutomationDevices.SetForVerification(all);
            var item = AutomationItem.New("Test") with { Steps = [new("lights.set", new() { ["name"] = "screen.place", ["value"] = "12.3456789, 67.891" }), new("lights.set", new() { ["name"] = "Program_Level.Desk lamp", ["value"] = "secret.exe: 40" }), new("lights.set", new() { ["name"] = "output.fps", ["value"] = "30" })] };
            string listed = JsonSerializer.Serialize(McpTools.AutomationView(item, null)), ran = JsonSerializer.Serialize(McpTools.AutomationView(item, new(DateTime.Now, DateTime.Now, "an agent", false, [])));
            check(new[] { listed, ran }.All(t => !t.Contains("12.345") && !t.Contains("secret") && t.Contains("Updates per second: 30") && t.Contains("Place for sunrise")) && McpTools.AutomationReview(item, "run").Any(r => r.Contains("12.3456789")),
                "AMB-63 an automation's steps are told to agents without private values, and shown whole to the owner: " + listed);
        }
        finally { AutomationDevices.SetForVerification(null); AmbientClient.UseForVerification(null); }
    }
}
#endif
