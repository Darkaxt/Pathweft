#if DEBUG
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
        DisplayActions.RatesForVerification = (60, [60, 144, 240]);
        DisplayActions.TouchpadForVerification = false;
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
            PresetState: "applied", PresetFailed: [], Error: null);
        AutomationSteps.LaptopForVerification = laptop;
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
        AutomationSteps.CoolerForVerification = new CoolerInfo(
            Enabled: true, State: "connected", Error: null, ThrmRunning: false, Model: "BS2 Pro", Firmware: "1.0",
            Tier: 1, CurrentRpm: 2000, TargetRpm: 2000, Realtime: true, Gear: "standard", ControlTemp: 55,
            CommandedRpm: 2000, LightBand: null, GearTable: [], Config: coolerConfig, Laptop: null,
            LearnedAt: null, Raw: default, TopRpm: 4000, GearLimit: 3);
        AutomationSteps.CoolerResultForVerification = _ => new CoolerAnswer("applied", null, coolerConfig);

        var run = new AutomationRun(
            AutomationItem.New("Test"), "manual",
            text => notices.Add(text),
            (id, _) => Task.FromResult(id == "other-1" ? null : "The target automation was not found."));

        try
        {
            check(AutomationSteps.Kinds.Length == 25, $"Expected 25 step kinds, got {AutomationSteps.Kinds.Length}.");
            check(AutomationSteps.Of("laptop.mode") != null && AutomationSteps.Of("unknown.step") == null, "Of() lookup works.");

            var cases = new (string Id, Dictionary<string, string> Good, string ExpectedCall, Dictionary<string, string> Bad)[]
            {
                ("laptop.mode", new() { ["mode"] = "performance" }, "laptop.mode performance", new() { ["mode"] = "extreme" }),
                ("laptop.preset", new() { ["preset"] = "p2" }, "laptop.preset p2", new() { ["preset"] = "missing" }),
                ("laptop.preset_next", new(), "laptop.preset_next p2", null),
                ("laptop.full_speed", new() { ["state"] = "on" }, "laptop.full_speed on", new() { ["state"] = "turbo" }),
                ("laptop.switch", new() { ["feature"] = "charging", ["value"] = "conservation" }, "laptop.switch charging=conservation", new() { ["feature"] = "charging", ["value"] = "invalid" }),
                ("laptop.keyboard", new() { ["level"] = "b9" }, "laptop.keyboard b9", new() { ["level"] = "b99" }),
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
                ("cooler.mode", new() { ["target"] = "gear:performance" }, "cooler.mode gear:performance", new() { ["target"] = "gear:extreme" }),
                ("program.run", new() { ["file"] = @"C:\Tools\demo.exe", ["arguments"] = "--flag", ["hidden"] = "1", ["wait"] = "0" }, @"program.run C:\Tools\demo.exe hidden=1 wait=0", new() { ["file"] = @"C:\Tools\missing.exe" }),
                ("program.close", new() { ["program"] = "demo" }, "program.close demo", new() { ["program"] = "notrunning" }),
                ("notice", new() { ["text"] = "Hello" }, "notice Hello", new() { ["text"] = "" }),
                ("wait", new() { ["seconds"] = "3" }, "wait 3", new() { ["seconds"] = "0" }),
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

            // Graphics mode change says a restart is needed.
            string gfxMsg = await AutomationSteps.Of("laptop.switch").RunAsync(
                new AutomationPart("laptop.switch", new() { ["feature"] = "graphics", ["value"] = "discrete" }), run, CancellationToken.None).ConfigureAwait(false);
            check(gfxMsg != null && gfxMsg.Contains("restart", StringComparison.OrdinalIgnoreCase), $"Graphics switch reports restart needed: {gfxMsg}");

            // Laptop steps are refused while another tool holds the laptop.
            AutomationSteps.LaptopForVerification = laptop with { Tools = ["Lenovo Legion Toolkit"] };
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
            AutomationSteps.CallsForVerification = null;
            AutomationSteps.LaptopForVerification = null;
            AutomationSteps.CoolerForVerification = null;
            AutomationSteps.LaptopResultForVerification = null;
            AutomationSteps.CoolerResultForVerification = null;
            DisplayActions.CallsForVerification = null;
            DisplayActions.RatesForVerification = null;
            DisplayActions.TouchpadForVerification = null;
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
            AutomationPrograms.CloseRefusesForVerification = false;
        }
    }
}
#endif
