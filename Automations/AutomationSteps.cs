using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FileExplorer.Thermals;

namespace FileExplorer.Automations;

// AUTO-03 (docs/AUTOMATION.md): the steps an automation can run, their options, availability and execution.
// After Lenovo Legion Toolkit's LenovoLegionToolkit.Lib.Automation/Steps (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
internal static class AutomationSteps
{
#if DEBUG
    /// Verification: records every call that would change the PC instead of making it.
    internal static List<string> CallsForVerification;
    internal static Func<object, bool, LaptopAnswer> LaptopResultForVerification;
    internal static Func<object, CoolerAnswer> CoolerResultForVerification;
#endif

    static readonly (string Id, string Name)[] OnOff = [("on", "On"), ("off", "Off")];
    static readonly (string Id, string Name)[] OffOn = [("off", "Off"), ("on", "On")];
    static readonly (string Id, string Name)[] MuteUnmute = [("mute", "Mute"), ("unmute", "Unmute")];
    static readonly (string Id, string Name)[] ShownHidden = [("0", "Shown"), ("1", "Hidden")];
    static readonly (string Id, string Name)[] NoYes = [("0", "No"), ("1", "Yes")];

    internal static readonly AutomationStepKind[] Kinds = BuildKinds();

    internal static AutomationStepKind Of(string id) => Kinds.FirstOrDefault(k => k.Id == id);

    static AutomationStepKind[] BuildKinds() => [.. LaptopKinds(), .. SwitchKinds(), .. DisplayKinds(), .. SoundAndNetworkKinds(), .. OtherKinds()];

    static AutomationStepKind[] LaptopKinds() =>
    [
        new("laptop.mode", "Laptop", "Power mode",
            [new("mode", "Mode", AutomationInput.Choice, LaptopModeChoices)],
            () => AutomationDevices.Laptop is { Supported: true, Modes.Length: > 0 },
            p => $"Set power mode to {LaptopClient.ModeName(p["mode"])}",
            false, RunLaptopModeAsync),

        new("laptop.preset", "Laptop", "Custom preset",
            [new("preset", "Preset", AutomationInput.Choice, LaptopPresetChoices)],
            () => AutomationDevices.Laptop is { Supported: true, PresetsSupported: true, Config.Presets.Length: > 0 },
            p => $"Use Custom preset {PresetName(p["preset"])}",
            false, RunLaptopPresetAsync),

        new("laptop.preset_next", "Laptop", "Next Custom preset",
            [],
            () => AutomationDevices.Laptop is { Supported: true, PresetsSupported: true, Config.Presets.Length: > 1 },
            _ => "Switch to the next Custom preset",
            false, RunLaptopPresetNextAsync),

        new("laptop.full_speed", "Laptop", "Fans at full speed",
            [new("state", "State", AutomationInput.Choice, () => OnOff, "on")],
            () => AutomationDevices.Laptop is { Supported: true, FullSpeed: not null },
            p => p["state"] == "off" ? "Turn fans at full speed off" : "Turn fans at full speed on",
            false, RunLaptopFullSpeedAsync),

        // MOVE-05 (docs/TOOLKIT.md): MODE-01's switch.
        new("laptop.game_balance", "Laptop", "Balance with games",
            [new("state", "State", AutomationInput.Choice, () => OnOff, "on")],
            () => AutomationDevices.Laptop is { Supported: true, AiSupported: true },
            p => p["state"] == "off" ? "Turn Balance with games off" : "Turn Balance with games on",
            false, RunGameBalanceAsync),

        new("laptop.keyboard", "Laptop", "Keyboard backlight",
            [new("level", "Setting", AutomationInput.Choice, LaptopKeyboardChoices)],
            () => AutomationDevices.Laptop?.Keyboard != null,
            p => $"Set keyboard backlight to {KeyboardChoiceName(p["level"])}",
            false, RunLaptopKeyboardAsync),

        // LN-17: a profile file of the Keyboard lights window or of Lenovo Legion Toolkit.
        new("laptop.light_file", "Laptop", "Keyboard light profile file",
            [new("file", "File", AutomationInput.LightFile), new("profile", "Load it into", AutomationInput.Choice, () => LightProfiles, "0")],
            () => AutomationDevices.Laptop?.Keyboard?.Kind == "keys",
            p => $"Load keyboard lights from {Path.GetFileName(p["file"] ?? "")}" + (p["profile"] is null or "0" ? "" : $" into profile {p["profile"]}"),
            false, RunLightFileAsync),
    ];

    static AutomationStepKind[] DisplayKinds() =>
    [
        new("display.rate", "Display", "Refresh rate",
            [new("rate", "Refresh rate", AutomationInput.Choice, RateChoices)],
            () => AutomationDisplay.Rates() is { Rates.Length: > 1 },
            p => string.Equals(p["rate"], "dynamic", StringComparison.OrdinalIgnoreCase) ? "Set refresh rate to Dynamic" : $"Set refresh rate to {p["rate"]} Hz",
            false, RunDisplayRateAsync),

        new("display.resolution", "Display", "Resolution",
            [new("resolution", "Resolution", AutomationInput.Choice, ResolutionChoices)],
            () => AutomationDisplay.Resolutions().Length > 1,
            p => $"Set resolution to {(p["resolution"] ?? "").Replace("x", " x ")}",
            false, RunDisplayResolutionAsync),

        new("display.scale", "Display", "Scaling",
            [new("scale", "Scale", AutomationInput.Choice, ScaleChoices)],
            () => AutomationDisplay.DpiScales().Length > 1,
            p => $"Set display scaling to {p["scale"]}%",
            false, RunDisplayScaleAsync),

        new("display.brightness", "Display", "Brightness",
            [new("level", "Brightness", AutomationInput.Number, null, "50", 0, 100, "%")],
            AutomationDisplay.BrightnessSupported,
            p => $"Set display brightness to {p.Number("level", 50)}%",
            false, RunDisplayBrightnessAsync),

        new("display.hdr", "Display", "HDR",
            [new("state", "State", AutomationInput.Choice, () => OnOff, "on")],
            AutomationDisplay.HdrSupported,
            p => p["state"] == "off" ? "Turn HDR off" : "Turn HDR on",
            false, RunDisplayHdrAsync),

        new("display.colour", "Display", "Automatic colour management",
            [new("state", "State", AutomationInput.Choice, () => OnOff, "on")],
            AutomationDisplay.AutoColourSupported,
            p => p["state"] == "off" ? "Turn automatic colour management off" : "Turn automatic colour management on",
            false, RunDisplayColourAsync),

        new("display.off", "Display", "Turn off displays",
            [],
            () => true,
            _ => "Turn off displays",
            false, RunDisplayOffAsync),
    ];

    static AutomationStepKind[] SoundAndNetworkKinds() =>
    [
        new("sound.microphone", "Sound", "Microphone",
            [new("state", "State", AutomationInput.Choice, () => MuteUnmute, "mute")],
            AutomationSound.HasMicrophone,
            p => p["state"] == "unmute" ? "Unmute the microphone" : "Mute the microphone",
            false, RunSoundMicrophoneAsync),

        new("sound.speakers", "Sound", "Speakers",
            [new("state", "State", AutomationInput.Choice, () => MuteUnmute, "mute")],
            AutomationSound.HasSpeakers,
            p => p["state"] == "unmute" ? "Unmute the speakers" : "Mute the speakers",
            false, RunSoundSpeakersAsync),

        new("sound.volume", "Sound", "Volume",
            [new("level", "Volume", AutomationInput.Number, null, "50", 0, 100, "%")],
            AutomationSound.HasSpeakers,
            p => $"Set volume to {p.Number("level", 50)}%",
            false, RunSoundVolumeAsync),

        new("sound.play", "Sound", "Play a sound",
            [new("file", "Sound file", AutomationInput.SoundFile)],
            () => true,
            p => $"Play sound {Path.GetFileName(p["file"] ?? "")}",
            false, (p, _, ct) => AutomationSound.PlayAsync(p["file"], ct)),

        new("network.wifi", "Network", "Wi-Fi",
            [new("state", "State", AutomationInput.Choice, () => OnOff, "on")],
            AutomationRadios.HasWiFi,
            p => p["state"] == "off" ? "Turn Wi-Fi off" : "Turn Wi-Fi on",
            false, RunNetworkWiFiAsync),

        new("network.airplane", "Network", "Airplane mode",
            [new("state", "State", AutomationInput.Choice, () => OnOff, "on")],
            AutomationRadios.HasAirplaneMode,
            p => p["state"] == "off" ? "Turn airplane mode off" : "Turn airplane mode on",
            false, RunNetworkAirplaneAsync),
    ];

    static AutomationStepKind[] OtherKinds() =>
    [
        new("cooler.mode", "Cooler", "Cooler mode",
            [new("target", "Mode", AutomationInput.Choice, CoolerChoices)],
            () => AutomationDevices.Cooler is { Config: not null } c && (c.Connected || c.ThrmRunning || c.Config.Enabled),
            p => $"Set cooler to {CoolerTargetName(p["target"])}",
            false, RunCoolerModeAsync),

        new("program.run", "Programs", "Run a program",
            [
                new("file", "Program", AutomationInput.Program),
                new("arguments", "Arguments", AutomationInput.Text),
                new("hidden", "Window", AutomationInput.Choice, () => ShownHidden, "0"),
                new("wait", "Wait until it ends", AutomationInput.Choice, () => NoYes, "0"),
                new("once", "Only when it is not running", AutomationInput.Choice, () => NoYes, "0"),
            ],
            () => true,
            p => $"Run {Path.GetFileName(p["file"] ?? "")}",
            true, (p, run, ct) => AutomationPrograms.RunAsync(p["file"], p["arguments"], p["hidden"] == "1", p["wait"] == "1", p["once"] == "1", run, ct)),

        new("program.close", "Programs", "Close a program",
            [new("program", "Program", AutomationInput.Program)],
            () => true,
            p => $"Close {Path.GetFileName(p["program"] ?? "")}",
            false, (p, _, ct) => AutomationPrograms.CloseAsync(p["program"], ct)),

        new("notice", "Pathweft", "Show a notice",
            [new("text", "Message", AutomationInput.Text)],
            () => true,
            p => $"Show notice: {p["text"]}",
            false, RunNoticeAsync),

        new("wait", "Pathweft", "Wait",
            [new("seconds", "Seconds", AutomationInput.Number, null, "5", 1, 3600, "s")],
            () => true,
            p => $"Wait {p.Number("seconds", 5)} s",
            false, RunWaitAsync),

        new("automation.run", "Pathweft", "Run another automation",
            [new("automation", "Automation", AutomationInput.Automation)],
            () => true,
            p => $"Run automation {AutomationName(p["automation"])}",
            false, RunOtherAutomationAsync),

        new("osd.show", "Pathweft", "Show on-screen display",
            [],
            () => true,
            _ => "Show on-screen display",
            false, (_, _, _) => RunOsdAsync(true)),

        new("osd.hide", "Pathweft", "Hide on-screen display",
            [],
            () => true,
            _ => "Hide on-screen display",
            false, (_, _, _) => RunOsdAsync(false)),

        new("macro.play", "Pathweft", "Play a macro",
            [new("digit", "Numpad key", AutomationInput.Choice, () => Enumerable.Range(0, 10).Select(i => (i.ToString(), $"Numpad {i}")).ToArray(), "0")],
            () => true,
            p => $"Play macro Numpad {p.Number("digit", 0)}",
            false, RunMacroAsync),
    ];

    static Task<string> RunOsdAsync(bool show)
    {
#if DEBUG
        if (CallsForVerification != null)
        {
            CallsForVerification.Add(show ? "osd.show" : "osd.hide");
            return Task.FromResult<string>(null);
        }
#endif
        return Task.FromResult(Overlay.OsdHost.Request(show) ? null : "The on-screen display belongs to Pathweft's helper, which is not running. Turn on Settings, Thermals, On-screen display.");
    }

    static async Task<string> RunMacroAsync(AutomationPart part, AutomationRun _, CancellationToken cancel)
    {
        int digit = Math.Clamp(part.Number("digit", 0), 0, 9);
#if DEBUG
        if (CallsForVerification != null)
        {
            CallsForVerification.Add($"macro.play {digit}");
            return null;
        }
#endif
        var data = Macros.MacroStore.Read();
        var seq = Macros.MacroStore.ForDigit(data, digit);
        if (seq.Steps.Length == 0) return $"No macro is recorded for Numpad {digit}.";
        await Macros.MacroPlayer.PlayAsync(seq, cancel).ConfigureAwait(false);
        return null;
    }

    static IEnumerable<AutomationStepKind> SwitchKinds()
    {
        foreach (var sw in LaptopClient.Switches)
        {
            var s = sw;
            var states = s.States ?? OffOn;
            yield return new(
                "laptop.switch." + s.Id, "Laptop", s.Name,
                [new("value", "State", AutomationInput.Choice, () => LaptopSwitchChoicesFor(s.Id, states), states[0].Id)],
                () => SwitchAvailable(s.Id),
                p => $"Set {s.Name} to {LaptopClient.StateName(s.Id, p["value"])}",
                s.Id == "graphics",
                (p, run, ct) => RunLaptopSwitchAsync(s, p["value"], run, ct));
        }
    }

    static bool SwitchAvailable(string id)
    {
        if (AutomationDevices.Laptop is not { Supported: true } l) return false;
        if (l.Feature(id) != null) return true;
        return id == "touchpad_lock" && l.PrecisionTouchpad && DisplayActions.TouchpadLocked() != null;
    }

    static (string Id, string Name)[] LaptopSwitchChoicesFor(string id, (string Id, string Name)[] fallback)
    {
        if (AutomationDevices.Laptop?.Feature(id) is { States.Length: > 0 } f)
            return f.States.Select(v => (v, LaptopClient.StateName(id, v))).ToArray();
        return fallback;
    }

    static async Task<LaptopInfo> LaptopAsync(CancellationToken cancel)
    {
#if DEBUG
        if (CallsForVerification != null) return AutomationDevices.Laptop;
#endif
        return (await AutomationDevices.TryAsync(LaptopClient.StatusAsync(cancel)).ConfigureAwait(false)).Answer;
    }

    static async Task<CoolerInfo> CoolerAsync(CancellationToken cancel)
    {
#if DEBUG
        if (CallsForVerification != null) return AutomationDevices.Cooler;
#endif
        return (await AutomationDevices.TryAsync(CoolerClient.StatusAsync(cancel)).ConfigureAwait(false)).Answer;
    }

    static async Task<string> SendLaptopAsync(string call, string label, object fields, bool preset, AutomationRun run, CancellationToken cancel)
    {
#if DEBUG
        if (CallsForVerification != null)
        {
            CallsForVerification.Add(call);
            if (LaptopResultForVerification?.Invoke(fields, preset) is { } fake)
                return InterpretLaptopAnswer(fake, label, run);
            return null;
        }
#endif
        var (answer, error) = await AutomationDevices.TryAsync(preset ? LaptopClient.PresetAsync(fields, cancel) : LaptopClient.SetAsync(fields, cancel)).ConfigureAwait(false);
        return error != null ? $"The hardware service could not apply the change: {error}" : InterpretLaptopAnswer(answer, label, run);
    }

    static string InterpretLaptopAnswer(LaptopAnswer answer, string label, AutomationRun run)
    {
        if (answer == null) return "The hardware service did not confirm the change.";
        if (answer.NeedsRestart)
        {
            run?.Notice?.Invoke($"{label} changes when you restart the PC.");
            return null;
        }
        return answer.Done ? null : answer.Message ?? answer.Outcome ?? "Refused.";
    }

    static async Task<string> SendCoolerAsync(string call, object fields, CancellationToken cancel)
    {
#if DEBUG
        if (CallsForVerification != null)
        {
            CallsForVerification.Add(call);
            if (CoolerResultForVerification?.Invoke(fields) is { } fake)
                return fake.Outcome is "applied" or "saved" ? null : fake.Outcome ?? "Refused.";
            return null;
        }
#endif
        var (answer, error) = await AutomationDevices.TryAsync(CoolerClient.SetAsync(fields, cancel)).ConfigureAwait(false);
        if (error != null) return $"The hardware service could not apply the cooler change: {error}";
        if (answer == null) return "The hardware service did not confirm the change.";
        return answer.Outcome is "applied" or "saved" ? null : answer.Outcome ?? "Refused.";
    }

    static string CheckLaptopReady(LaptopInfo l)
    {
        if (l is not { Supported: true }) return "This PC does not have Lenovo laptop controls.";
        if (l.Holder != null) return $"Refused while {l.Holder} is running.";
        return null;
    }

    internal static bool TryReadNumber(AutomationPart p, string option, int fallback, out int value)
    {
        string raw = p[option];
        if (string.IsNullOrWhiteSpace(raw)) { value = fallback; return true; }
        return int.TryParse(raw, out value);
    }

    static async Task<string> RunLaptopModeAsync(AutomationPart p, AutomationRun run, CancellationToken ct)
    {
        var l = await LaptopAsync(ct).ConfigureAwait(false);
        if (CheckLaptopReady(l) is { } err) return err;
        string mode = p["mode"];
        if (string.IsNullOrEmpty(mode) || !l.Modes.Contains(mode)) return $"Power mode {mode ?? ""} is not supported on this laptop.";
        return await SendLaptopAsync($"laptop.mode {mode}", "Power mode", new { mode }, false, run, ct).ConfigureAwait(false);
    }

    static async Task<string> RunLaptopPresetAsync(AutomationPart p, AutomationRun run, CancellationToken ct)
    {
        var l = await LaptopAsync(ct).ConfigureAwait(false);
        if (CheckLaptopReady(l) is { } err) return err;
        if (!l.PresetsSupported || l.Config is not { Presets.Length: > 0 }) return "Custom presets are not available on this laptop.";
        var preset = l.Config.Presets.FirstOrDefault(x => x.Id == p["preset"]);
        if (preset == null) return "The chosen Custom preset was not found.";
        object fields = l.Mode == "custom"
            ? new { action = "apply", id = preset.Id, revision = preset.Revision }
            : new { action = "choose", id = preset.Id, revision = preset.Revision, write = false };
        return await SendLaptopAsync($"laptop.preset {preset.Id}", "Custom preset", fields, true, run, ct).ConfigureAwait(false);
    }

    static async Task<string> RunLaptopPresetNextAsync(AutomationPart _, AutomationRun run, CancellationToken ct)
    {
        var l = await LaptopAsync(ct).ConfigureAwait(false);
        if (CheckLaptopReady(l) is { } err) return err;
        if (!l.PresetsSupported || l.Config is not { Presets.Length: > 1 } c) return "At least two Custom presets are needed to cycle them.";
        int idx = Array.FindIndex(c.Presets, x => x.Id == c.Active);
        var next = c.Presets[(idx + 1) % c.Presets.Length];
        object fields = l.Mode == "custom"
            ? new { action = "apply", id = next.Id, revision = next.Revision }
            : new { action = "choose", id = next.Id, revision = next.Revision, write = false };
        return await SendLaptopAsync($"laptop.preset_next {next.Id}", "Custom preset", fields, true, run, ct).ConfigureAwait(false);
    }

    static async Task<string> RunGameBalanceAsync(AutomationPart p, AutomationRun run, CancellationToken ct)
    {
        var l = await LaptopAsync(ct).ConfigureAwait(false);
        if (CheckLaptopReady(l) is { } err) return err;
        if (!l.AiSupported) return "Balance with games is not supported on this laptop.";
        if (p["state"] is not ("on" or "off")) return "Choose on or off.";
        bool on = p["state"] == "on";
        string failed = await SendLaptopAsync($"laptop.game_balance {p["state"]}", "Balance with games", new { ai_mode = on }, false, run, ct).ConfigureAwait(false);
        // The helper looks for games while its own copy of the switch is on.
        if (failed == null) ThermalsSettings.Set(ThermalsSettings.GameBalanceKey, on ? "1" : "0");
        return failed;
    }

    static async Task<string> RunLaptopFullSpeedAsync(AutomationPart p, AutomationRun run, CancellationToken ct)
    {
        var l = await LaptopAsync(ct).ConfigureAwait(false);
        if (CheckLaptopReady(l) is { } err) return err;
        if (l.FullSpeed == null) return "Fans at full speed is not supported on this laptop.";
        string state = p["state"];
        if (state is not ("on" or "off")) return "Choose On or Off for fans at full speed.";
        return await SendLaptopAsync($"laptop.full_speed {state}", "Fans at full speed", new { full_speed = state == "on" }, false, run, ct).ConfigureAwait(false);
    }

    static async Task<string> RunLaptopSwitchAsync(LaptopClient.Switch sw, string value, AutomationRun run, CancellationToken ct)
    {
        var l = await LaptopAsync(ct).ConfigureAwait(false);
        if (CheckLaptopReady(l) is { } err) return err;
        if (l.Feature(sw.Id) is { } f)
        {
            if (string.IsNullOrEmpty(value) || !f.States.Contains(value)) return $"State {value ?? ""} is not supported for {sw.Name}.";
            return await SendLaptopAsync($"laptop.switch.{sw.Id} {value}", sw.Name, new { feature = sw.Id, value }, false, run, ct).ConfigureAwait(false);
        }
        if (sw.Id == "touchpad_lock" && l.PrecisionTouchpad && DisplayActions.TouchpadLocked() is bool locked)
        {
            if (value is not ("on" or "off")) return "Choose On or Off for touchpad lock.";
            bool want = value == "on";
#if DEBUG
            if (CallsForVerification != null)
            {
                CallsForVerification.Add($"laptop.switch.touchpad_lock {value}");
                return null;
            }
#endif
            if (locked != want) DisplayActions.ToggleTouchpad();
            return null;
        }
        return $"{sw.Name} is not available on this laptop.";
    }

    static async Task<string> RunLaptopKeyboardAsync(AutomationPart p, AutomationRun run, CancellationToken ct)
    {
        var l = await LaptopAsync(ct).ConfigureAwait(false);
        if (CheckLaptopReady(l) is { } err) return err;
        if (l.Keyboard is not { } k) return "Keyboard backlight control is not available on this laptop.";
        string choice = p["level"] ?? "";
        object fields = null;
        if (k.Kind == "keys")
        {
            if (choice.StartsWith('b') && int.TryParse(choice[1..], out int b) && b is >= 0 and <= 9) fields = new { brightness = b };
            else if (choice.StartsWith('p') && int.TryParse(choice[1..], out int prof) && prof is >= 1 and <= 6) fields = new { profile = prof };
        }
        else if (k.Kind == "white")
        {
            if (choice.StartsWith('l') && int.TryParse(choice[1..], out int lvl) && lvl >= 0 && lvl <= k.Levels) fields = new { level = lvl };
        }
        else
        {
            // LN-17: "off" and "static" are steps saved before there were presets.
            if (choice is "off" or "z0") fields = new { preset = 0 };
            else if (choice == "static") fields = new { on = true };
            else if (choice == "next") fields = new { next = true };
            else if (choice is ['z', >= '1' and <= '4']) fields = new { preset = choice[1] - '0' };
        }
        if (fields == null) return "That keyboard backlight setting is not supported on this laptop.";
        return await SendLaptopAsync($"laptop.keyboard {choice}", "Keyboard backlight", new { keyboard = fields }, false, run, ct).ConfigureAwait(false);
    }

    static readonly (string Id, string Name)[] LightProfiles = [("0", "The active profile"), .. Enumerable.Range(1, 6).Select(n => (n.ToString(CultureInfo.InvariantCulture), $"Profile {n}"))];

    static async Task<string> RunLightFileAsync(AutomationPart p, AutomationRun run, CancellationToken ct)
    {
        var l = await LaptopAsync(ct).ConfigureAwait(false);
        if (CheckLaptopReady(l) is { } err) return err;
        if (l.Keyboard is not { Kind: "keys" } k) return "This laptop has no keyboard with light profiles.";
        if (!TryReadNumber(p, "profile", 0, out int profile) || profile is < 0 or > 6) return "Choose a light profile.";
        if (profile == 0) profile = k.Profile;
        var (effects, problem) = LightProfileFile.ReadFile(p["file"] ?? "");
        if (problem != null) return problem;
        string failed = await SendLaptopAsync($"laptop.light_file {profile} {effects.Length}", "Keyboard lights", new { keyboard = KeyboardLightsClient.WriteFields(profile, effects, null) }, false, run, ct).ConfigureAwait(false);
#if DEBUG
        if (CallsForVerification != null) return failed;
#endif
        // The profile may have shown the screen's colours before, or show them now (LN-14).
        if (failed == null) await LightScreen.NoteAsync(ct).ConfigureAwait(false);
        return failed;
    }

    static Task<string> RunDisplayRateAsync(AutomationPart p, AutomationRun _, CancellationToken __)
    {
        if (string.Equals(p["rate"], "dynamic", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(AutomationDisplay.SetRateDynamic());
        if (!int.TryParse(p["rate"], out int hz)) return Task.FromResult("Choose a valid refresh rate.");
        return Task.FromResult(AutomationDisplay.SetRate(hz));
    }

    static Task<string> RunDisplayResolutionAsync(AutomationPart p, AutomationRun _, CancellationToken __)
    {
        string[] parts = (p["resolution"] ?? "").Split('x', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], out int w) || !int.TryParse(parts[1], out int h))
            return Task.FromResult("Choose a valid resolution.");
        return Task.FromResult(AutomationDisplay.SetResolution(w, h));
    }

    static Task<string> RunDisplayScaleAsync(AutomationPart p, AutomationRun _, CancellationToken __)
    {
        if (!int.TryParse(p["scale"], out int scale)) return Task.FromResult("Choose a valid display scale.");
        return Task.FromResult(AutomationDisplay.SetDpiScale(scale));
    }

    static Task<string> RunDisplayBrightnessAsync(AutomationPart p, AutomationRun _, CancellationToken __)
    {
        if (!TryReadNumber(p, "level", 50, out int level)) return Task.FromResult("Choose a brightness between 0 and 100%.");
        return Task.FromResult(AutomationDisplay.SetBrightness(level));
    }

    static Task<string> RunDisplayHdrAsync(AutomationPart p, AutomationRun _, CancellationToken __)
    {
        string state = p["state"];
        if (state is not ("on" or "off")) return Task.FromResult("Choose On or Off for HDR.");
        return Task.FromResult(AutomationDisplay.SetHdr(state == "on"));
    }

    static Task<string> RunDisplayColourAsync(AutomationPart p, AutomationRun _, CancellationToken __)
    {
        string state = p["state"];
        if (state is not ("on" or "off")) return Task.FromResult("Choose On or Off for automatic colour management.");
        return Task.FromResult(AutomationDisplay.SetAutoColour(state == "on"));
    }

    static Task<string> RunDisplayOffAsync(AutomationPart _, AutomationRun __, CancellationToken ___)
    {
#if DEBUG
        if (CallsForVerification != null) { CallsForVerification.Add("display.off"); return Task.FromResult<string>(null); }
#endif
        DisplayActions.TurnOff();
        return Task.FromResult<string>(null);
    }

    static Task<string> RunSoundMicrophoneAsync(AutomationPart p, AutomationRun _, CancellationToken __)
    {
        string state = p["state"];
        if (state is not ("mute" or "unmute")) return Task.FromResult("Choose Mute or Unmute for the microphone.");
        return Task.FromResult(AutomationSound.SetMicrophoneMuted(state == "mute"));
    }

    static Task<string> RunSoundSpeakersAsync(AutomationPart p, AutomationRun _, CancellationToken __)
    {
        string state = p["state"];
        if (state is not ("mute" or "unmute")) return Task.FromResult("Choose Mute or Unmute for the speakers.");
        return Task.FromResult(AutomationSound.SetSpeakersMuted(state == "mute"));
    }

    static Task<string> RunSoundVolumeAsync(AutomationPart p, AutomationRun _, CancellationToken __)
    {
        if (!TryReadNumber(p, "level", 50, out int level)) return Task.FromResult("Choose a volume between 0 and 100%.");
        return Task.FromResult(AutomationSound.SetVolume(level));
    }

    static Task<string> RunNetworkWiFiAsync(AutomationPart p, AutomationRun _, CancellationToken __)
    {
        string state = p["state"];
        if (state is not ("on" or "off")) return Task.FromResult("Choose On or Off for Wi-Fi.");
        return Task.FromResult(AutomationRadios.SetWiFi(state == "on"));
    }

    static Task<string> RunNetworkAirplaneAsync(AutomationPart p, AutomationRun _, CancellationToken __)
    {
        string state = p["state"];
        if (state is not ("on" or "off")) return Task.FromResult("Choose On or Off for airplane mode.");
        return Task.FromResult(AutomationRadios.SetAirplaneMode(state == "on"));
    }

    static async Task<string> RunCoolerModeAsync(AutomationPart p, AutomationRun _, CancellationToken ct)
    {
        var c = await CoolerAsync(ct).ConfigureAwait(false);
        if (c?.Config is not { } cfg || !(c.Connected || c.ThrmRunning || cfg.Enabled)) return "No cooler is available.";
        if (c.ThrmRunning) return "Refused while THRM is controlling the cooler.";
        string target = p["target"] ?? "";
        object fields = null;
        if (target.StartsWith("mode:", StringComparison.Ordinal))
        {
            string mode = target[5..];
            if (CoolerClient.Modes.Contains(mode)) fields = new { mode };
        }
        else if (target.StartsWith("profile:", StringComparison.Ordinal))
        {
            string id = target[8..];
            if (cfg.Profiles.Any(x => x.Id == id)) fields = new { mode = "curve", profile = id };
        }
        else if (target.StartsWith("gear:", StringComparison.Ordinal))
        {
            string g = target[5..];
            int limit = Math.Clamp(c.GearLimit ?? CoolerClient.Gears.Length, 1, CoolerClient.Gears.Length);
            if (Array.IndexOf(CoolerClient.Gears, g) is int idx and >= 0 && idx < limit) fields = new { mode = "gear", gear = g };
        }
        if (fields == null) return "That cooler mode, curve or gear is not available.";
        return await SendCoolerAsync($"cooler.mode {target}", fields, ct).ConfigureAwait(false);
    }

    static Task<string> RunNoticeAsync(AutomationPart p, AutomationRun run, CancellationToken _)
    {
        string text = p["text"];
        if (string.IsNullOrWhiteSpace(text)) return Task.FromResult("Enter a message for the notice.");
        text = text.Replace("{output}", run?.Output ?? "", StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return Task.FromResult("The program wrote nothing to show.");
#if DEBUG
        if (CallsForVerification != null) CallsForVerification.Add($"notice {text}");
#endif
        run?.Notice?.Invoke(text);
        return Task.FromResult<string>(null);
    }

    static async Task<string> RunWaitAsync(AutomationPart p, AutomationRun _, CancellationToken ct)
    {
        if (!TryReadNumber(p, "seconds", 5, out int seconds) || seconds < 1 || seconds > 3600)
            return "Wait time must be between 1 and 3600 seconds.";
#if DEBUG
        if (CallsForVerification != null)
        {
            ct.ThrowIfCancellationRequested();
            CallsForVerification.Add($"wait {seconds}");
            return null;
        }
#endif
        await Task.Delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
        return null;
    }

    static async Task<string> RunOtherAutomationAsync(AutomationPart p, AutomationRun run, CancellationToken ct)
    {
        string id = p["automation"];
        if (string.IsNullOrWhiteSpace(id)) return "Choose an automation to run.";
        if (run?.Item != null && string.Equals(id, run.Item.Id, StringComparison.OrdinalIgnoreCase))
            return "An automation cannot run itself.";
#if DEBUG
        if (CallsForVerification != null) CallsForVerification.Add($"automation.run {id}");
#endif
        if (run?.RunOther == null) return "The automation runner is not available.";
        return await run.RunOther(id, ct).ConfigureAwait(false);
    }

    static (string Id, string Name)[] LaptopModeChoices() =>
        AutomationDevices.Laptop is { Supported: true } l ? l.Modes.Select(m => (m, LaptopClient.ModeName(m))).ToArray() : [];

    static (string Id, string Name)[] LaptopPresetChoices() =>
        AutomationDevices.Laptop is { Supported: true, Config.Presets: { } ps } ? ps.Select(p => (p.Id, p.Name)).ToArray() : [];

    static (string Id, string Name)[] LaptopKeyboardChoices()
    {
        if (AutomationDevices.Laptop?.Keyboard is not { } k) return [];
        return k.Kind switch
        {
            "keys" => Enumerable.Range(0, 10).Select(b => ("b" + b, b == 0 ? "Off" : $"Brightness {b}"))
                .Concat(Enumerable.Range(1, 6).Select(p => ("p" + p, $"Profile {p}"))).ToArray(),
            "white" => Enumerable.Range(0, k.Levels + 1).Select(n => ("l" + n, n == 0 ? "Off" : $"Level {n}")).ToArray(),
            _ => [("off", "Off"), ("static", "On"), .. Enumerable.Range(1, 4).Select(n => ("z" + n, $"Preset {n}")), ("next", "Next preset")],
        };
    }

    static (string Id, string Name)[] RateChoices()
    {
        var list = AutomationDisplay.Rates() is { } r ? r.Rates.Select(hz => (hz.ToString(CultureInfo.InvariantCulture), hz + " Hz")).ToList() : [];
        if (Thermals.DisplayActions.DynamicRateSupported()) list.Add(("dynamic", "Dynamic"));
        return [.. list];
    }

    static (string Id, string Name)[] ResolutionChoices() =>
        AutomationDisplay.Resolutions().Select(r => ($"{r.Width}x{r.Height}", $"{r.Width} x {r.Height}")).ToArray();

    static (string Id, string Name)[] ScaleChoices() =>
        AutomationDisplay.DpiScales().Select(s => (s.ToString(CultureInfo.InvariantCulture), s + "%")).ToArray();

    static (string Id, string Name)[] CoolerChoices()
    {
        if (AutomationDevices.Cooler is not { Config: { } cfg } c) return [];
        var list = new List<(string Id, string Name)>
        {
            ("mode:curve", "Fan curve"),
            ("mode:gear", "Gear"),
            ("mode:fixed", "Fixed speed"),
        };
        foreach (var p in cfg.Profiles) list.Add(("profile:" + p.Id, "Curve: " + p.Name));
        int limit = Math.Clamp(c.GearLimit ?? CoolerClient.Gears.Length, 1, CoolerClient.Gears.Length);
        for (int i = 0; i < limit; i++) list.Add(("gear:" + CoolerClient.Gears[i], "Gear: " + CoolerClient.GearNames[i]));
        return list.ToArray();
    }

    static string PresetName(string id) =>
        AutomationDevices.Laptop?.Config?.Presets.FirstOrDefault(p => p.Id == id)?.Name ?? id ?? "preset";

    static string KeyboardChoiceName(string choice) => choice switch
    {
        null or "" => "setting",
        "off" => "Off",
        "static" => "On",
        "next" => "the next preset",
        _ when choice.StartsWith('z') => choice == "z0" ? "Off" : $"Preset {choice[1..]}",
        _ when choice.StartsWith('b') => choice == "b0" ? "Off" : $"Brightness {choice[1..]}",
        _ when choice.StartsWith('p') => $"Profile {choice[1..]}",
        _ when choice.StartsWith('l') => choice == "l0" ? "Off" : $"Level {choice[1..]}",
        _ => choice,
    };

    static string CoolerTargetName(string target) => target switch
    {
        "mode:curve" => "Fan curve",
        "mode:gear" => "Gear",
        "mode:fixed" => "Fixed speed",
        _ when target != null && target.StartsWith("profile:", StringComparison.Ordinal) =>
            "Curve: " + (AutomationDevices.Cooler?.Config?.Profiles.FirstOrDefault(p => p.Id == target[8..])?.Name ?? target[8..]),
        _ when target != null && target.StartsWith("gear:", StringComparison.Ordinal) =>
            "Gear: " + CoolerClient.GearName(target[5..]),
        _ => target ?? "mode",
    };

    static string AutomationName(string id) =>
        AutomationStore.Read().Items.FirstOrDefault(i => i.Id == id)?.Name ?? id ?? "automation";
}
