#if DEBUG
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using FileExplorer.Ambient;
using FileExplorer.Automations;

namespace FileExplorer;

// AMB-63, AMB-64 (docs/AMBILIGHT-PARITY.md): the lights from the command line, from automations, through the agents' tools, and in the
// settings backup. Against FakeLightProgram only.
public partial class MainWindow
{
    static async Task<(int Code, string Out, string Err)> SayLights(params string[] args)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        int code = await CommandLine.RunAsync(["--lights", .. args], output, error, CancellationToken.None);
        return (code, output.ToString().Trim(), error.ToString().Trim());
    }

    static async Task VerifyAmbientCommandLine(Action<bool, string> check)
    {
        bool before = Settings.CommandLine;
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        fake.Change(s => s["effect_profiles"] = new JsonArray("Evening"));
        AmbientClient.UseForVerification(() => fake.Endpoint);
        try
        {
            Settings.CommandLine = false;
            check((await SayLights("list")).Code == 3 && fake.Take().Length == 0 && CommandLine.Handles(["--lights", "list"]), "AMB-63 the lights do not answer while the command line is off");
            Settings.CommandLine = true;
            var list = await SayLights("list");
            var names = list.Out.Split('\n').Select(l => l.Split('\t')[0]).ToArray();
            check(list.Code == 0 && names.Distinct().Count() == names.Length && new[] { "running", "doing", "lights", "level", "level.l1", "night_level.l1", "follows.l1", "follows.l1.0", "effect.l1", "ready_made", "profile", "identify", "look_again",
                "output.saturation", "output.standby", "warm_screen", "screen.night_temperature", "screen.place", "awake", "awake_display" }.All(names.Contains), "AMB-63 the list names everything the lights have: " + string.Join(" ", names));

            async Task Sets(string name, string value, Func<JsonObject, bool> then, string reads = null, Func<JsonObject, string> stored = null)
            {
                var set = await SayLights("set", name, value);
                var got = await SayLights("get", name);
                if (stored != null) reads = fake.Read(s => stored(s)).GetValue<string>();
                check(set.Code == 0 && set.Out == (got.Out == "-" ? "The light program took the change." : got.Out) && fake.Read(s => then(s)) is JsonValue ok && ok.GetValue<bool>() && got.Out == (reads ?? value), $"AMB-63 {name} is set to {value}: {set.Code} {set.Out}{set.Err} then {got.Out}");
            }
            await Sets("lights", "off", s => s["screen"].Yes("lighting_disabled"));
            await Sets("lights", "toggle", s => !s["screen"].Yes("lighting_disabled"), "on");
            await Sets("lights", "sunrise", s => s["screen"].At("lighting_pause").Text("kind") == "sunrise");
            fake.Change(s => (s["settings"]["enabled"], s["intensity"]["master"]) = (false, 0));
            await Sets("lights", "on", s => s["settings"].Yes("enabled") && s["intensity"].Number("master", 0) == 100 && !s["screen"].Yes("lighting_disabled"));
            await Sets("level", "40", s => s["intensity"].Number("master", 0) == 40);
            await Sets("level.Desk mouse", "35", s => ((JsonArray)s["intensity"]["devices"])[3].Number("value", 0) == 35);
            await Sets("night_level.l1", "screen", s => ((JsonArray)s["intensity"]["devices"])[0].Number("night") == null);
            await Sets("follows.l1", "off", s => !((JsonArray)s["layout"])[0].Yes("enabled"));
            await Sets("follows.Desk lamp.Right half", "off", s => !((JsonArray)((JsonArray)s["layout"])[0]["groups"])[1].Yes("enabled"));
            await Sets("ready_made", "Cinema", s => s["settings"].Number("blur", 0) == 2 && s["settings"].Text("strategy") == "adaptive", "-");
            await Sets("output.saturation", "150", s => s["settings"].Number("saturation", 0) == 1.5 && s["settings"]["a_later_setting"] != null);
            await Sets("output.adaptive_min", "30", s => s["settings"].Number("adaptive_max", 0) == 30);
            await Sets("output.standby", "aurora", s => s["settings"].Text("standby") == "aurora");
            fake.Take();
            await Sets("warm_screen", "30", s => s["screen"].At("screen_pause").Text("kind") == "duration", stored: s => "off until " + DateTimeOffset.FromUnixTimeMilliseconds(s["screen"].At("screen_pause").Whole("until", 0)).LocalDateTime.ToString(AmbientControls.Moment, CultureInfo.InvariantCulture));
            string length = string.Join(" ", fake.Take());
            check(length.Contains("\"mode\":\"duration\"") && length.Contains("\"minutes\":30"), "AMB-63 the pause is asked for with its length: " + length);
            await Sets("screen.night_temperature", "3400", s => s["screen"]["settings"]["NightConfiguration"].Number("Temperature", 0) == 3400);
            await Sets("screen.sunrise", "06:45", s => s["screen"]["settings"].Text("ManualSunriseTime") == "06:45:00");
            await Sets("screen.place", "10.5, -20", s => s["screen"]["settings"]["Location"].Number("Longitude", 0) == -20);
            await Sets("awake", "always", s => s["status"]["awake"].Text("mode") == "indefinite");
            await Sets("awake", "2100-01-02 03:04", s => s["status"]["awake"].Text("mode") == "expiration");
            await Sets("effect.l1", "Pulse: FF8000", s => ((JsonArray)s["lights"])[0]["effect"].Text("id") == "pulse" && ((JsonArray)((JsonArray)s["lights"])[0]["effect"]["colours"]).Select(c => (string)c).SequenceEqual(["FF8000", "FF8000", "FF8000"]), "Pulse: FF8000, FF8000, FF8000; speed 5; brightness 100; direction horizontal");
            fake.Take();
            await SayLights("set", "profile", "evening"); await SayLights("set", "identify", "l1"); await SayLights("set", "look_again", "picture");
            string sent = string.Join(" ", fake.Take());
            check(sent.Contains("profile_load") && sent.Contains("\"identify\"") && sent.Contains("recover"), "AMB-63 a profile, finding a light and looking again are asked for: " + sent);

            var refused = new[] { await SayLights("set", "level", "101"), await SayLights("set", "lights", "7"), await SayLights("set", "output.standby", "disco"), await SayLights("set", "no_such", "1"), await SayLights("get", "level.nobody"),
                await SayLights("set", "awake", "2100-13-02 03:04"), await SayLights("set", "effect.l1", "Disco"), await SayLights("set", "effect.l1", "Pulse: red"), await SayLights("set", "doing", "x"), await SayLights("set", "level", "NaN"), await SayLights("jump") };
            var asked = fake.Take();
            check(refused.All(r => r.Code == 2 && r.Err.Length > 0 && r.Out == "") && asked.All(a => !a.Contains("\"effect\":") && !a.Contains("intensity")) && refused[6].Err.Contains("Pulse"),
                "AMB-63 an unknown name or value answers 2 with what there is, and nothing changes: " + string.Join(" | ", refused.Select(r => r.Code + " " + r.Err[..Math.Min(60, r.Err.Length)])));
            fake.Refuse = "not now";
            var no = await SayLights("set", "level", "50");
            check(no is { Code: 1, Err: "Not now." }, "AMB-63 a refusal of the light program is told: " + no);

            // every control that has a value takes what it can be set to, and says so afterwards
            var wrong = new List<string>();
            int set = 0;
            var own = Thermals.ThermalsSettings.Read();
            fake.Change(s => s["status"]["awake"]["mode"] = "indefinite"); // else the screen has no switch
            foreach (var one in await AmbientControls.ReadAsync())
            {
                if (!one.Settled || one.Value == AmbientControl.Nothing) continue; // the others have checks of their own
                set++;
                string value = one.Choices?.LastOrDefault(c => c != one.Value) ?? (one.Name is "screen.sunrise" or "screen.sunset" ? "12:30" : one.Name == "screen.place" ? "1.2345678, -2" : one.Name == "awake_times" ? "45, 90" : one.Name.StartsWith("shortcut.", StringComparison.Ordinal) ? "Ctrl+F" + (1 + set % 24) : one.Value == "42" ? "7" : "42");
                if (one.Choices == null && one.Takes.StartsWith("500 ", StringComparison.Ordinal)) value = "4200";
                if (one.Name == "output.blur") value = "4.2";
                string error = await AmbientError(() => one.Plan(value)());
                string now = AmbientControls.Find(await AmbientControls.ReadAsync(), one.Name).Value;
                if (error != null || now != value) wrong.Add($"{one.Name}: {value} gave {now} {error}");
            }
            AmbientPlace.Keep(Thermals.ThermalsSettings.LightsLevelsKey, own.LightsLevels); AmbientPlace.Keep(Thermals.ThermalsSettings.LightsTrayKey, own.LightsTray); AmbientPlace.Keep(Thermals.ThermalsSettings.LightsWindowKey, own.LightsWindow);
            check(wrong.Count == 0 && set > 60, $"AMB-63 every one of the {set} values that are stored can be set and is read back: " + string.Join("; ", wrong));

            AmbientClient.UseForVerification(() => null);
            await WithEnd(async steps =>
            {
                var gone = await SayLights("get", "level");
                await AmbientEnd.EndAsync();
                var ended = await SayLights("get", "level");
                var off = await SayLights("get", "running");
                string took = steps.Take();
                AmbientClient.UseForVerification(() => fake.Endpoint); // it answers again
                var start = await SayLights("set", "running", "on");
                string began = steps.Take();
                var end = await SayLights("set", "running", "off");
                check(gone.Code == 4 && gone.Err == AmbientClient.NotRunning && ended.Code == 4 && ended.Err == AmbientEnd.Said && off.Out == "off" && start.Code == 0 && began.Contains("start") && end.Code == 0 && steps.Take().Contains("ends") && AmbientEnd.Is,
                    $"AMB-63 without a light program only its start answers, and it can be started and ended: {gone} {ended} {off} {took} / {start} {began} / {end}");
            });
        }
        finally { Settings.CommandLine = before; AmbientClient.UseForVerification(null); }
    }

    /// The OpenRGB program: its profiles, and the effects of a light, of a zone and of a light that is not in the map.
    static async Task VerifyAmbientWaysOld(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOld();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        try
        {
            async Task<string> Set(string name, string value) => await AmbientError(() => Run(name, value));
            static async Task Run(string name, string value) => await AmbientControls.Find(await AmbientControls.ReadAsync(), name).Plan(value)();
            async Task<string> Get(string name) => AmbientControls.Find(await AmbientControls.ReadAsync(), name).Value;
            string whole = await Set("effect.l1", "Breathing"), shown = await Get("effect.l1"), follows = await Get("follows.l1");
            string back = await Set("follows.l1", "on"), after = await Get("effect.l1") + " " + await Get("follows.l1");
            string zone = await Set("effect.native-1.1", "Wave"), inZone = await Get("effect.native-1.1");
            string profile = await Set("profile", "Evening"), look = await Set("look_again", "lights");
            check(whole == null && shown == "Breathing; random; speed 5; brightness 255" && follows == "off" && back == null && after == "- on" && zone == null && inZone == "Wave; speed 3; direction left" && profile == null && look == null,
                $"AMB-63 the OpenRGB program's effects, profiles and lights by name: {whole} {shown} {follows}; {back} {after}; {zone} {inZone}; {profile} {look}");
        }
        finally { AmbientClient.UseForVerification(null); }
    }

    static async Task VerifyAmbientAutomations(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        AmbientClient.UseForVerification(() => fake.Endpoint);
        var calls = AutomationSteps.CallsForVerification;
        AutomationSteps.CallsForVerification = null;
        try
        {
            AutomationDevices.SetForVerification(await AmbientControls.ReadAsync());
            var run = new AutomationRun(AutomationItem.New("Test"), "manual", _ => { }, (_, _) => Task.FromResult<string>(null));
            Task<string> Step(string kind, params (string, string)[] options) => AutomationSteps.Of(kind).RunAsync(new(kind, options.ToDictionary(o => o.Item1, o => o.Item2)), run, CancellationToken.None);
            string[] said = [await Step("lights.turn", ("do", "off")), await Step("lights.level", ("light", "level.l1"), ("level", "20")), await Step("lights.screen", ("do", "sunrise")), await Step("lights.awake", ("do", "60")),
                await Step("lights.ready", ("name", "Calm")), await Step("lights.set", ("name", "output.saturation"), ("value", "80"))];
            bool done = (bool)fake.Read(s => s["screen"].Yes("lighting_disabled") && ((JsonArray)s["intensity"]["devices"])[0].Number("value", 0) == 20 && s["screen"].At("screen_pause").Text("kind") == "sunrise"
                && s["status"]["awake"].Whole("interval_seconds", 0) == 3600 && s["settings"].Number("blur", 0) == 4 && s["settings"].Number("saturation", 0) == 0.8);
            string wrong = await Step("lights.set", ("name", "output.saturation"), ("value", "loud")), none = await Step("lights.set");
            check(said.All(s => s == null) && done && wrong?.Contains("0 to 250") == true && none != null, $"AMB-63 automations set the lights, and say what a setting takes: {string.Join("|", said)} {done} {wrong} {none}");
            var others = AutomationSteps.Of("lights.set").Options[0].Choices();
            check(others.Any(o => o.Id == "screen.night_temperature") && others.All(o => o.Id is not ("lights" or "running" or "doing")) && AutomationSteps.Of("lights.level").Options[0].Choices().Any(o => o.Name == "Desk lamp")
                && AutomationSteps.Of("lights.turn").Text(new("lights.turn", new() { ["do"] = "30" })) == "Ambient lights: off for 30 minutes", "AMB-63 the steps name the lights and their settings: " + AutomationSteps.Of("lights.turn").Text(new("lights.turn", new() { ["do"] = "30" })));
            AmbientClient.UseForVerification(() => null);
            check(await Step("lights.turn", ("do", "off")) == AmbientClient.NotRunning, "AMB-63 a step says that no light program runs");
        }
        finally { AutomationSteps.CallsForVerification = calls; AutomationDevices.SetForVerification(null); AmbientClient.UseForVerification(null); }
    }

    static async Task VerifyAmbientAgents(Action<bool, string> check)
    {
        using var fake = new FakeLightProgram();
        fake.MakeOwn();
        fake.Change(s => s["screen"]["settings"]["Location"] = new JsonObject { ["Latitude"] = 12.345, ["Longitude"] = 67.891 });
        AmbientClient.UseForVerification(() => fake.Endpoint);
        var shown = DownloadChangeWindow.ShownForVerification;
        try
        {
            static JsonElement Of(object value) => JsonSerializer.SerializeToElement(value);
            string got = Of(await McpTools.Query("get_lights", Of(new { }), CancellationToken.None)).GetRawText();
            check(got.Contains("output.saturation") && got.Contains("\"running\":true") && !got.Contains("12.345") && !got.Contains("67.891"), "AMB-63 agents read the lights without the place where the user lives");
            string wrong = null;
            try { await McpTools.Query("set_lights", Of(new { name = "level", value = "lots" }), CancellationToken.None); } catch (ArgumentException error) { wrong = error.Message; }
            string same = Of(await McpTools.Query("set_lights", Of(new { name = "level", value = "80" }), CancellationToken.None)).GetRawText();
            check(wrong?.Contains("0 to 100") == true && same.Contains("Nothing to change") && fake.Take().Length == 0, $"AMB-63 a wrong value is refused before anybody is asked, and what is so already is not asked: {wrong} {same}");

            string[] rows = null;
            async Task<DownloadChangeWindow.Outcome> Ask(bool apply, string name, string value)
            {
                DownloadChangeWindow.ShownForVerification = window => { rows = window.RowsForVerification; return apply ? window.ApplyForVerification() : Task.CompletedTask; };
                var control = AmbientControls.Find(await AmbientControls.ReadAsync(), name);
                return await McpTools.AskLights(control, value, control.Plan(value), CancellationToken.None);
            }
            var declined = await Ask(false, "level", "10");
            bool untouched = fake.Take().Length == 0;
            var done = await Ask(true, "level", "10");
            var pause = await Ask(true, "lights", "30");
            var place = await Ask(true, "screen.place", "1, 2");
            string placeRow = rows.Single();
            fake.Refuse = "not now";
            var refused = await Ask(true, "level", "20");
            check(declined == null && untouched && done.State == "Confirmed" && pause.State == "Accepted" && pause.Detail.Contains("off until") && !placeRow.Contains("12.345") && !Of(place.After).GetRawText().Contains("1, 2")
                && refused is { State: "Not applied", Detail: "Not now." } && fake.Read(s => s["intensity"]["master"]).ToString() == "10",
                $"AMB-63 a change by an agent waits for Apply and is read back: {declined?.State} {done.State} {pause.State} {pause.Detail} {placeRow} {refused.State} {refused.Detail}");
        }
        finally { DownloadChangeWindow.ShownForVerification = shown; AmbientClient.UseForVerification(null); }
    }

    static void VerifyAmbientBackup(string root, Action<bool, string> check)
    {
        string from = Path.Combine(root, "lights-from"), to = Path.Combine(root, "lights-to"), other = Path.Combine(root, "lights-new"), file = Path.Combine(root, "lights-backup.json");
        foreach (string folder in new[] { from, to }) Directory.CreateDirectory(Path.Combine(folder, "lights"));
        File.WriteAllText(Path.Combine(from, "lights", "lights.json"), "{\"revision\":5}");
        File.WriteAllText(Path.Combine(from, "lights", "keys.bin"), "a key");
        File.WriteAllText(Path.Combine(to, "lights", "lights.json"), "{\"revision\":1}");
        SettingsBackup.Save(from, ["lights"], file);
        var saved = SettingsBackup.Read(file);
        string earlier = SettingsBackup.Apply(to, SettingsBackup.Chosen(saved, ["lights"]));
        SettingsBackup.Apply(other, SettingsBackup.Chosen(saved, ["lights"])); // where the lights were never used
        string Told(string folder) => File.ReadAllText(Path.Combine(folder, "lights", "lights.json"));
        check(SettingsBackup.Present(from).Single().Id == "lights" && saved.Files.Count == 1 && !File.ReadAllText(file).Contains("a key") && Told(to) == "{\"revision\":5}" && Told(earlier) == "{\"revision\":1}" && Told(other) == "{\"revision\":5}",
            "AMB-64 the lights' settings are in the backup without the keys of network lights, and come back with the earlier ones kept");

        // when a later file cannot be written, the lights are as they were
        File.WriteAllText(Path.Combine(to, "notices.json"), "{}");
        string stopped = null;
        using (File.Open(Path.Combine(to, "notices.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            try { SettingsBackup.Apply(to, new() { ["lights/lights.json"] = "{\"revision\":9}", ["notices.json"] = "{\"on\":true}" }); } catch (IOException error) { stopped = error.Message; }
        check(stopped?.StartsWith("Nothing was changed", StringComparison.Ordinal) == true && Told(to) == "{\"revision\":5}", "AMB-64 a restore that fails puts the lights' settings back: " + stopped);
    }
}
#endif
