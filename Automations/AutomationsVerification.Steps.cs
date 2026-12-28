#if DEBUG
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FileExplorer.Thermals;

namespace FileExplorer.Automations;

// AUTO-03 (docs/AUTOMATION.md): checks every automation step kind through recording fakes; nothing real is touched.
internal static partial class AutomationsVerification
{
    internal static async Task CheckStepsAsync(Action<bool, string> check)
    {
        var calls = new List<string>();
        var notices = new List<string>();
        AutomationSteps.CallsForVerification = calls;
        DisplayActions.CallsForVerification = calls;
        DisplayActions.TouchpadForVerification = false;
        AutomationDisplay.RatesForVerification = (60, [60, 144, 240]);
        AutomationDisplay.ResolutionsForVerification = [(2560, 1600), (1920, 1200)];
        AutomationDisplay.ScalesForVerification = [100, 125, 150, 200];
        AutomationDisplay.BrightnessSupportedForVerification = true;
        AutomationDisplay.HdrSupportedForVerification = true;
        AutomationDisplay.AutoColourSupportedForVerification = true;
        AutomationSound.HasMicrophoneForVerification = true;
        AutomationSound.HasSpeakersForVerification = true;
        AutomationSound.SoundFileExistsForVerification = p => p == @"C:\Sounds\chime.wav";
        AutomationRadios.HasWiFiForVerification = true;
        AutomationRadios.HasAirplaneModeForVerification = true;
        AutomationPrograms.ProgramExistsForVerification = p => p == @"C:\Tools\demo.exe";
        AutomationPrograms.ProgramRunningForVerification = p => p == "demo";
        AutomationPrograms.ElevatedForVerification = false;
        AutomationPrograms.RunWin32ErrorForVerification = null;
        AutomationPrograms.CloseNoWindowForVerification = false;
        AutomationPrograms.CloseRefusesForVerification = false;

        var presets = new LaptopPresetInfo[]
        {
            new("p1", "Quiet custom", [], null, false, "1"),
            new("p2", "Gaming custom", [], null, false, "2"),
        };
        var laptop = new LaptopInfo(
            Supported: true, Modes: ["quiet", "balance", "performance", "custom"], Mode: "custom", Source: "ac", Tools: [],
            Features:
            [
                new("charging", "normal", ["conservation", "normal", "rapid"], false),
                new("graphics", "hybrid", ["hybrid", "integrated", "discrete"], true),
            ],
            Limits: [], Fans: [], FanTable: null, FanMinimum: [], FullSpeed: false, PresetsSupported: true,
            Keyboard: new("keys", 5, 1, null, 0, 0, null), PrecisionTouchpad: true,
            Config: new(false, true, false, "balance", "quiet", false, [], "p1", presets),
            PresetState: "applied", PresetFailed: [], Error: null, AiSupported: true);
        AutomationSteps.LaptopResultForVerification = (fields, _) =>
        {
            string s = fields?.ToString() ?? "";
            return s.Contains("graphics") && s.Contains("discrete")
                ? new LaptopAnswer("applied", "restart", null)
                : new LaptopAnswer("applied", null, null);
        };

        var coolerConfig = new CoolerConfigInfo(
            Enabled: true, Mode: "curve", ActiveProfile: "c1",
            Profiles: [new("c1", "Default", [], []), new("c2", "Silent", [], [])],
            Gear: "standard", GearLevels: [], GearRpm: [], FixedRpm: 2000, TempSource: "max",
            Lights: "off", LightSpeed: "medium", Brightness: 100, Colours: [], Bands: [],
            GearLight: false, PowerOnStart: false, SmartStartStop: "off", SuspendTurnOff: false,
            Imported: null, LaptopFollow: false, Learning: false, LearningBias: "balanced", Raw: default);
        var cooler = new CoolerInfo(
            Enabled: true, State: "connected", Error: null, ThrmRunning: false, Model: "BS2 Pro", Firmware: "1.0",
            Tier: 1, CurrentRpm: 2000, TargetRpm: 2000, Realtime: true, Gear: "standard", ControlTemp: 55,
            CommandedRpm: 2000, LightBand: null, GearTable: [], Config: coolerConfig, Laptop: null,
            LearnedAt: null, Raw: default, TopRpm: 4000, GearLimit: 3);
        AutomationDevices.SetForVerification(laptop, cooler);
        using (var lights = new Ambient.FakeLightProgram()) // only its state: nobody is asked
        {
            lights.Change(s => { s["lights"] = new System.Text.Json.Nodes.JsonArray(); s["effect_profiles"] = new System.Text.Json.Nodes.JsonArray("Evening"); });
            AutomationDevices.SetForVerification(Ambient.AmbientControls.All(Ambient.AmbientState.Parse(lights.Read(s => s))));
        }
        AutomationSteps.CoolerResultForVerification = _ => new CoolerAnswer("applied", null, coolerConfig);

        var run = new AutomationRun(
            AutomationItem.New("Test"), "manual",
            text => notices.Add(text),
            (id, _) => Task.FromResult(id == "other-1" ? null : "The target automation was not found."));

        string lightFile = Path.Combine(Path.GetTempPath(), "pathweft-light-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(lightFile, "[{\"Type\":\"Always\",\"Speed\":\"None\",\"Colors\":[{\"R\":1,\"G\":2,\"B\":3}],\"Keys\":[1,2],\"ColorMode\":\"ColorList\"}]");
        try
        {
            int expectedKinds = 36 + LaptopClient.Switches.Length;
            check(AutomationSteps.Kinds.Length == expectedKinds, $"Expected {expectedKinds} step kinds, got {AutomationSteps.Kinds.Length}.");
            check(AutomationSteps.Of("laptop.mode") != null && AutomationSteps.Of("unknown.step") == null, "Of() lookup works.");
            check(AutomationSteps.Of("laptop.switch.graphics")?.Disturbs == true, "Graphics switch is marked Disturbs.");
            check(AutomationSteps.Of("laptop.switch.charging")?.Disturbs == false, "Charging switch is not marked Disturbs.");
            check(AutomationSteps.Of("laptop.switch.overdrive")?.Available() == false, "Unavailable switch is not offered.");

            var cases = new (string Id, Dictionary<string, string> Good, string ExpectedCall, Dictionary<string, string> Bad)[]
            {
                ("laptop.mode", new() { ["mode"] = "performance" }, "laptop.mode performance", new() { ["mode"] = "extreme" }),
                ("laptop.preset", new() { ["preset"] = "p2" }, "laptop.preset p2", new() { ["preset"] = "missing" }),
                ("laptop.preset_next", new(), "laptop.preset_next p2", null),
                ("laptop.full_speed", new() { ["state"] = "on" }, "laptop.full_speed on", new() { ["state"] = "turbo" }),
                ("laptop.game_balance", new() { ["state"] = "on" }, "laptop.game_balance on", new() { ["state"] = "toggle" }),
                ("laptop.switch.charging", new() { ["value"] = "conservation" }, "laptop.switch.charging conservation", new() { ["value"] = "invalid" }),
                ("laptop.switch.touchpad_lock", new() { ["value"] = "on" }, "laptop.switch.touchpad_lock on", new() { ["value"] = "invalid" }),
                ("laptop.keyboard", new() { ["level"] = "b9" }, "laptop.keyboard b9", new() { ["level"] = "b99" }),
                ("laptop.light_file", new() { ["file"] = lightFile, ["profile"] = "4" }, "laptop.light_file 4 1", new() { ["file"] = lightFile + ".missing" }),
                ("display.rate", new() { ["rate"] = "144" }, "display.rate 144", new() { ["rate"] = "360" }),
                ("display.resolution", new() { ["resolution"] = "1920x1200" }, "display.resolution 1920x1200", new() { ["resolution"] = "3840x2160" }),
                ("display.scale", new() { ["scale"] = "150" }, "display.scale 150", new() { ["scale"] = "300" }),
                ("display.brightness", new() { ["level"] = "75" }, "display.brightness 75", new() { ["level"] = "150" }),
                ("display.hdr", new() { ["state"] = "on" }, "display.hdr on", new() { ["state"] = "auto" }),
                ("display.colour", new() { ["state"] = "on" }, "display.colour on", new() { ["state"] = "auto" }),
                ("display.off", new(), "display.off", null),
                ("sound.microphone", new() { ["state"] = "mute" }, "sound.microphone mute", new() { ["state"] = "toggle" }),
                ("sound.speakers", new() { ["state"] = "unmute" }, "sound.speakers unmute", new() { ["state"] = "toggle" }),
                ("sound.volume", new() { ["level"] = "40" }, "sound.volume 40", new() { ["level"] = "120" }),
                ("sound.play", new() { ["file"] = @"C:\Sounds\chime.wav" }, @"sound.play C:\Sounds\chime.wav", new() { ["file"] = @"C:\Sounds\missing.wav" }),
                ("network.wifi", new() { ["state"] = "off" }, "network.wifi off", new() { ["state"] = "toggle" }),
                ("network.airplane", new() { ["state"] = "on" }, "network.airplane on", new() { ["state"] = "toggle" }),
                ("lights.turn", new() { ["do"] = "off" }, "lights lights off", new() { ["do"] = "maybe" }),
                ("lights.level", new() { ["light"] = "level.l1", ["level"] = "40" }, "lights level.l1 40", new() { ["light"] = "level.l1", ["level"] = "140" }),
                ("lights.ready", new() { ["name"] = "Cinema" }, "lights ready_made Cinema", new() { ["name"] = "Theatre" }),
                ("lights.profile", new() { ["name"] = "Evening" }, "lights profile Evening", new() { ["name"] = "Morning" }),
                ("lights.screen", new() { ["do"] = "sunrise" }, "lights warm_screen sunrise", new() { ["do"] = "sunset" }),
                ("lights.awake", new() { ["do"] = "always" }, "lights awake always", new() { ["do"] = "never" }),
                ("lights.set", new() { ["name"] = "output.fps", ["value"] = "30" }, "lights output.fps 30", new() { ["name"] = "output.fps", ["value"] = "300" }),
                ("cooler.mode", new() { ["target"] = "gear:performance" }, "cooler.mode gear:performance", new() { ["target"] = "gear:extreme" }),
                ("program.run", new() { ["file"] = @"C:\Tools\demo.exe", ["arguments"] = "--flag", ["hidden"] = "1", ["wait"] = "0" }, @"program.run C:\Tools\demo.exe hidden=1 wait=0", new() { ["file"] = @"C:\Tools\missing.exe" }),
                ("program.close", new() { ["program"] = "demo" }, "program.close demo", new() { ["program"] = "notrunning" }),
                ("notice", new() { ["text"] = "Hello" }, "notice Hello", new() { ["text"] = "" }),
                ("wait", new() { ["seconds"] = "3" }, "wait 3", new() { ["seconds"] = "0" }),
                ("osd.show", new(), "osd.show", null),
                ("osd.hide", new(), "osd.hide", null),
                ("macro.play", new() { ["digit"] = "3" }, "macro.play 3", null),
                ("automation.run", new() { ["automation"] = "other-1" }, "automation.run other-1", new() { ["automation"] = "missing" }),
            };

            foreach (var c in cases)
            {
                var kind = AutomationSteps.Of(c.Id);
                check(kind != null, $"Step kind {c.Id} exists.");
                if (kind == null) continue;
                check(kind.Available(), $"Step kind {c.Id} is available in fixture.");
                calls.Clear();
                string okErr = await kind.RunAsync(new AutomationPart(c.Id, c.Good), run, CancellationToken.None).ConfigureAwait(false);
                check(okErr == null, $"Step {c.Id} valid run returned: {okErr ?? "null"}");
                check(calls.Contains(c.ExpectedCall), $"Step {c.Id} recorded '{c.ExpectedCall}' (got: {string.Join(", ", calls)}).");
                if (c.Bad != null)
                {
                    calls.Clear();
                    string badErr = await kind.RunAsync(new AutomationPart(c.Id, c.Bad), run, CancellationToken.None).ConfigureAwait(false);
                    check(!string.IsNullOrWhiteSpace(badErr), $"Step {c.Id} invalid run returned a reason.");
                }
            }

            calls.Clear();
            check(await AutomationSteps.Of("laptop.light_file").RunAsync(new AutomationPart("laptop.light_file", new() { ["file"] = lightFile }), run, CancellationToken.None).ConfigureAwait(false) == null
                && calls.SequenceEqual(["laptop.light_file 1 1"]), "LN-17 a light profile file goes into the active profile when none is chosen: " + string.Join(", ", calls));

            // LN-17: a four-zone keyboard's presets, and the steps saved before there were any.
            AutomationDevices.SetForVerification(laptop with { Keyboard = new("zones", 0, 0, null, 0, 0, null, Active: 2) }, cooler);
            var sentZones = new List<string>();
            var answers = AutomationSteps.LaptopResultForVerification;
            AutomationSteps.LaptopResultForVerification = (fields, _) => { sentZones.Add(System.Text.Json.JsonSerializer.Serialize(fields)); return new LaptopAnswer("applied", null, null); };
            foreach (string level in new[] { "off", "static", "z3", "next" })
                await AutomationSteps.Of("laptop.keyboard").RunAsync(new AutomationPart("laptop.keyboard", new() { ["level"] = level }), run, CancellationToken.None).ConfigureAwait(false);
            string wrongZone = await AutomationSteps.Of("laptop.keyboard").RunAsync(new AutomationPart("laptop.keyboard", new() { ["level"] = "z7" }), run, CancellationToken.None).ConfigureAwait(false);
            check(sentZones.SequenceEqual(["{\"keyboard\":{\"preset\":0}}", "{\"keyboard\":{\"on\":true}}", "{\"keyboard\":{\"preset\":3}}", "{\"keyboard\":{\"next\":true}}"]) && wrongZone != null,
                "LN-17 the keyboard step switches a four-zone keyboard's presets: " + string.Join(" ", sentZones));
            AutomationSteps.LaptopResultForVerification = answers;
            AutomationDevices.SetForVerification(laptop, cooler);

            // Missing numbers use their fallback.
            calls.Clear();
            check(await AutomationSteps.Of("display.brightness").RunAsync(new AutomationPart("display.brightness"), run, CancellationToken.None).ConfigureAwait(false) == null
                && calls.Contains("display.brightness 50"), "Missing brightness uses fallback 50.");
            calls.Clear();
            check(await AutomationSteps.Of("sound.volume").RunAsync(new AutomationPart("sound.volume"), run, CancellationToken.None).ConfigureAwait(false) == null
                && calls.Contains("sound.volume 50"), "Missing volume uses fallback 50.");
            calls.Clear();
            check(await AutomationSteps.Of("wait").RunAsync(new AutomationPart("wait"), run, CancellationToken.None).ConfigureAwait(false) == null
                && calls.Contains("wait 5"), "Missing wait uses fallback 5.");

            // Graphics mode change notifies about restart and succeeds (returns null).
            notices.Clear();
            string gfxErr = await AutomationSteps.Of("laptop.switch.graphics").RunAsync(
                new AutomationPart("laptop.switch.graphics", new() { ["value"] = "discrete" }), run, CancellationToken.None).ConfigureAwait(false);
            check(gfxErr == null && notices.Any(n => n == "Graphics mode changes when you restart the PC."),
                $"Graphics switch succeeded with restart notice (err={gfxErr ?? "null"}, notices={string.Join("; ", notices)}).");

            // MOVE-05: only when it is not running; a notice shows what the program before it wrote.
            calls.Clear();
            AutomationPrograms.ProgramRunningForVerification = _ => true;
            string once = await AutomationSteps.Of("program.run").RunAsync(new AutomationPart("program.run", new() { ["file"] = @"C:\Tools\demo.exe", ["once"] = "1" }), run, CancellationToken.None).ConfigureAwait(false);
            bool left = calls.Count == 0;
            await AutomationSteps.Of("program.run").RunAsync(new AutomationPart("program.run", new() { ["file"] = @"C:\Tools\demo.exe" }), run, CancellationToken.None).ConfigureAwait(false);
            AutomationPrograms.ProgramRunningForVerification = p => p == "demo";
            check(once == null && left && calls.Count == 1, "MOVE-05 a program that runs already is started again only when that was asked for.");
            notices.Clear();
            run.Output = "42 files";
            string told = await AutomationSteps.Of("notice").RunAsync(new AutomationPart("notice", new() { ["text"] = "Copied: {output}" }), run, CancellationToken.None).ConfigureAwait(false);
            run.Output = "";
            string silent = await AutomationSteps.Of("notice").RunAsync(new AutomationPart("notice", new() { ["text"] = "{output}" }), run, CancellationToken.None).ConfigureAwait(false);
            check(told == null && notices is ["Copied: 42 files"] && silent != null, "MOVE-05 a notice shows what the program before it wrote, and says so when there was nothing.");

            // Elevated program.run and error 740 refusals, and program.close with no visible window.
            AutomationPrograms.ElevatedForVerification = true;
            string elevErr = await AutomationSteps.Of("program.run").RunAsync(
                new AutomationPart("program.run", new() { ["file"] = @"C:\Tools\demo.exe" }), run, CancellationToken.None).ConfigureAwait(false);
            check(elevErr != null && elevErr.Contains("administrator", StringComparison.OrdinalIgnoreCase), $"Elevated run refused: {elevErr}");
            AutomationPrograms.ElevatedForVerification = false;

            AutomationPrograms.RunWin32ErrorForVerification = 740;
            string reqElevErr = await AutomationSteps.Of("program.run").RunAsync(
                new AutomationPart("program.run", new() { ["file"] = @"C:\Tools\demo.exe" }), run, CancellationToken.None).ConfigureAwait(false);
            check(reqElevErr != null && reqElevErr.Contains("administrator rights", StringComparison.OrdinalIgnoreCase), $"Error 740 refused: {reqElevErr}");
            AutomationPrograms.RunWin32ErrorForVerification = null;

            AutomationPrograms.CloseNoWindowForVerification = true;
            string noWinErr = await AutomationSteps.Of("program.close").RunAsync(
                new AutomationPart("program.close", new() { ["program"] = "demo" }), run, CancellationToken.None).ConfigureAwait(false);
            check(noWinErr == "The program has no window to close.", $"No-window close reported: {noWinErr}");
            AutomationPrograms.CloseNoWindowForVerification = false;

            // Laptop steps are refused while another tool holds the laptop.
            AutomationDevices.SetForVerification(laptop with { Tools = ["Lenovo Legion Toolkit"] }, cooler);
            string heldErr = await AutomationSteps.Of("laptop.mode").RunAsync(
                new AutomationPart("laptop.mode", new() { ["mode"] = "quiet" }), run, CancellationToken.None).ConfigureAwait(false);
            check(heldErr != null && heldErr.Contains("Lenovo Legion Toolkit", StringComparison.Ordinal), $"Holder refusal reported: {heldErr}");

            // Wait stops at once when cancelled.
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            bool waitCancelled = false;
            try { await AutomationSteps.Of("wait").RunAsync(new AutomationPart("wait", new() { ["seconds"] = "10" }), run, cancelled.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { waitCancelled = true; }
            check(waitCancelled, "Wait step stops at once when cancelled.");
        }
        finally
        {
            File.Delete(lightFile);
            AutomationSteps.CallsForVerification = null;
            AutomationSteps.LaptopResultForVerification = null;
            AutomationSteps.CoolerResultForVerification = null;
            AutomationDevices.SetForVerification(null, null);
            AutomationDevices.SetForVerification(null);
            DisplayActions.CallsForVerification = null;
            DisplayActions.TouchpadForVerification = null;
            AutomationDisplay.RatesForVerification = null;
            AutomationDisplay.ResolutionsForVerification = null;
            AutomationDisplay.ScalesForVerification = null;
            AutomationDisplay.BrightnessSupportedForVerification = null;
            AutomationDisplay.HdrSupportedForVerification = null;
            AutomationDisplay.AutoColourSupportedForVerification = null;
            AutomationSound.HasMicrophoneForVerification = null;
            AutomationSound.HasSpeakersForVerification = null;
            AutomationSound.SoundFileExistsForVerification = null;
            AutomationRadios.HasWiFiForVerification = null;
            AutomationRadios.HasAirplaneModeForVerification = null;
            AutomationPrograms.ProgramExistsForVerification = null;
            AutomationPrograms.ProgramRunningForVerification = null;
            AutomationPrograms.ElevatedForVerification = null;
            AutomationPrograms.RunWin32ErrorForVerification = null;
            AutomationPrograms.CloseNoWindowForVerification = false;
            AutomationPrograms.CloseRefusesForVerification = false;
        }
    }
}
#endif
