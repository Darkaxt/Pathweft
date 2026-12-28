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
            fake.Take();
            await NameLight("network_lights", "pair nanoleaf-9"); await NameLight("network_lights", "add govee 192.0.2.20"); await NameLight("network_lights", "remove l2");
            string[] asked = fake.Take();
            check(waits.Contains("nanoleaf-9 192.0.2.9 (has to be paired)") && asked is [var pair, var add, var gone] && pair.Contains("\"device\":\"nanoleaf-9\"") && pair.Contains("\"sections\":30") && add.Contains("govee") && gone.Contains("remove")
                && await LightError(() => NameLight("network_lights", "remove l3")) != null, $"AMB-63 AMB-64 lights on the network are added, paired and removed: {waits} / {string.Join(" ", asked)}");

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
            void Swap() => AmbientClient.UseForVerification(() => other.Endpoint);
            other.Change(s => s["intensity"]["master"] = 55);
            var read = await Ask(level, "44", Swap);
            check(read.State == "Confirmed" && JsonSerializer.Serialize(read.After).Contains("44") && other.Read(s => s["intensity"]["master"]).ToString() == "55", $"AMB-63 a change is read back from the light program that took it: {read.State} {read.Detail}");
            await WithEnd(async steps =>
            {
                ThermalsSettings.Set(ThermalsSettings.AmbientKey, true);
                AmbientClient.UseForVerification(() => fake.Endpoint);
                var running = AmbientControls.Find(await AmbientControls.ReadAsync(), "running");
                var end = await Ask(running, "off", Swap);
                string took = steps.Take();
                AmbientClient.UseForVerification(() => fake.Endpoint);
                var same = await Ask(running, "off", () => { });
                check(end.State == "Not applied" && end.Detail.StartsWith("Another light program") && took == "" && same.State == "Accepted" && steps.Take().Contains("ends") && AmbientEnd.Is, $"AMB-63 only the light program that was looked at is ended: {end.State} {end.Detail} {took} / {same.State}");
            });
        }
        finally { DownloadChangeWindow.ShownForVerification = shown; AmbientClient.UseForVerification(null); }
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
