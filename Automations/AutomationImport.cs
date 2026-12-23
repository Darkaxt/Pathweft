using System.Globalization;
using System.IO;
using System.Text.Json;

namespace FileExplorer.Automations;

// AUTO-09 (docs/AUTOMATION.md): Lenovo Legion Toolkit's automation.json (LenovoLegionToolkit.Lib.Automation/Utils/AutomationSettings.cs at
// ab16eb1b). Everything comes in switched off; an event or step without a counterpart is left out and named.
internal static class AutomationImport
{
#if DEBUG
    internal static string FolderForVerification;
#endif
    internal static string Folder
    {
        get
        {
#if DEBUG
            if (FolderForVerification != null || Settings.Profile != null) return FolderForVerification;
#endif
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LenovoLegionToolkit");
        }
    }

    /// The toolkit's file, or null without one.
    internal static string Source => Folder is { } f && Path.Combine(f, "automation.json") is var path && File.Exists(path) ? path : null;

    internal static (AutomationItem[] Added, string[] Without) Read(string path) => Read(path, out _);
    /// Ids: ours by the toolkit's, for what refers to an automation (the special keys, MOVE-02).
    internal static (AutomationItem[] Added, string[] Without) Read(string path, out Dictionary<string, string> ids)
    {
        using var file = JsonDocument.Parse(File.ReadAllText(path));
        if (!file.RootElement.TryGetProperty("Pipelines", out var pipelines) || pipelines.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("the file holds no automations");
        var without = new List<string>();
        var presets = PresetNames();
        var read = new List<(string Theirs, AutomationItem Item)>();
        foreach (var p in pipelines.EnumerateArray())
        {
            string name = Text(p, "Name");
            var events = new List<AutomationPart>();
            bool all = false;
            if (p.TryGetProperty("Trigger", out var trigger) && trigger.ValueKind == JsonValueKind.Object)
            {
                bool several = trigger.TryGetProperty("Triggers", out var many) && many.ValueKind == JsonValueKind.Array;
                all = several && Kind(trigger, "AutomationPipelineTrigger") == "And";
                foreach (var t in several ? many.EnumerateArray().ToArray() : [trigger])
                    if (Event(t, presets) is { } e) events.AddRange(e); else without.Add(Named(name, "the event " + Kind(t, "AutomationPipelineTrigger")));
                // Without its event it would become one to run by hand, and with only some of All it would run more often than it did.
                if (events.Count == 0 || all && events.Count < many.GetArrayLength()) { if (events.Count > 0) without.Add(Named(name, "its other events")); continue; }
            }
            var steps = new List<AutomationPart>();
            if (p.TryGetProperty("Steps", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var s in list.EnumerateArray())
                    if (Step(s, presets) is { } step) steps.Add(step); else without.Add(Named(name, "the step " + Kind(s, "AutomationStep")));
            if (steps.Count == 0) continue;
            var item = AutomationItem.New("") with { All = all, AtSignIn = p.TryGetProperty("RunOnStartup", out var startup) && startup.ValueKind == JsonValueKind.True, Events = [.. events], Steps = [.. steps] };
            read.Add((Text(p, "Id"), item with { Name = name ?? AutomationText.OfEvents(item) }));
        }
        // A step that runs another one names it by the toolkit's id.
        var added = read.Select(r => r.Item with
        {
            Steps = [.. r.Item.Steps.Select(s => s.Kind == "automation.run" ? s with { Options = new() { ["automation"] = read.FirstOrDefault(x => x.Theirs == s["automation"]).Item?.Id ?? "" } } : s)]
        }).ToArray();
        ids = read.Where(r => r.Theirs != null).DistinctBy(r => r.Theirs, StringComparer.OrdinalIgnoreCase).ToDictionary(r => r.Theirs, r => r.Item.Id, StringComparer.OrdinalIgnoreCase);
        return (added, [.. without.Distinct()]);
    }

    static string Named(string name, string what) => name == null ? what : $"{what} of \"{name}\"";

    static string Kind(JsonElement e, string suffix)
    {
        string type = Text(e, "$type") ?? "";
        type = type.Split(',')[0].Split('.')[^1];
        return type.EndsWith(suffix, StringComparison.Ordinal) ? type[..^suffix.Length] : type;
    }

    static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    static int? Whole(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : null;
    static bool True(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    static AutomationPart Part(string kind, params (string Id, string Value)[] options) => options.Any(o => o.Value == null) ? null : new(kind, options.Length == 0 ? null : options.ToDictionary(o => o.Id, o => o.Value));
    static string Number(int? n) => n?.ToString(CultureInfo.InvariantCulture);

    /// One event of the toolkit can be two of ours (a time range has two ends); null when there is none.
    static AutomationPart[] Event(JsonElement t, Dictionary<string, string> presets)
    {
        AutomationPart one = Kind(t, "AutomationPipelineTrigger") switch
        {
            "ACAdapterConnected" => Part("power.adapter"),
            "ACAdapterDisconnected" => Part("power.battery"),
            "LowWattageACAdapterConnected" => Part("power.weak_charger"),
            "BatteryPercentage" => Part(True(t, "IsBelow") ? "power.battery_below" : "power.battery_above", ("percent", Number(Whole(t, "Percentage")))),
            "PowerMode" => Part("laptop.mode", ("mode", Mode(Text(t, "PowerModeState")))),
            "GodModePresetChanged" => Part("laptop.preset", ("preset", Preset(t, presets))),
            "HybridMode" => Part("laptop.graphics", ("mode", Graphics(Text(t, "HybridModeState")))),
            "GamesAreRunning" => Part("game.started"),
            "GamesStop" => Part("game.stopped"),
            "ProcessesAreRunning" => Part("program.started", ("programs", Programs(t))),
            "ProcessesStopRunning" => Part("program.stopped", ("programs", Programs(t))),
            "OnStartup" => Part("session.signin"),
            "OnResume" => Part("session.resume"),
            "SessionLock" => Part("session.lock"),
            "SessionUnlock" => Part("session.unlock"),
            "UserInactivity" => Idle(t),
            "LidClosed" => Part("display.lid_closed"),
            "LidOpened" => Part("display.lid_opened"),
            "DisplayOff" => Part("display.off"),
            "DisplayOn" => Part("display.on"),
            "ExternalDisplayConnected" => Part("display.external_connected"),
            "ExternalDisplayDisconnected" => Part("display.external_disconnected"),
            "HDROn" => Part("display.hdr_on"),
            "HDROff" => Part("display.hdr_off"),
            "WiFiConnected" => Part("wifi.connected", ("networks", Joined(t, "Ssids") ?? "")),
            "WiFiDisconnected" => Part("wifi.disconnected"),
            "Periodic" => Minutes(t, "Period") is { } every ? Part("time.every", ("minutes", Number(Math.Clamp(every, 1, 1440)))) : null,
            _ => null,
        };
        if (one != null) return [one];
        return Kind(t, "AutomationPipelineTrigger") switch
        {
            "DeviceConnected" => Devices("device.connected"),
            "DeviceDisconnected" => Devices("device.disconnected"),
            "Time" => At(),
            "TimeRange" when Clock(t, "StartTime") is { } from && Clock(t, "EndTime") is { } to => [WithDays(Part("time.range", ("edge", "entered"), ("start", from), ("end", to)))],
            _ => null,
        };

        AutomationPart[] Devices(string kind) => Joined(t, "InstanceIds") is { } ids ? [.. ids.Split('|').Select(id => Part(kind, ("device", id), ("name", id)))] : [Part(kind)];
        AutomationPart[] At()
        {
            var at = new List<AutomationPart>();
            if (True(t, "IsSunrise")) at.Add(WithDays(Part("time.sunrise")));
            if (True(t, "IsSunset")) at.Add(WithDays(Part("time.sunset")));
            if (Clock(t, "Time") is { } time) at.Add(WithDays(Part("time.at", ("time", time))));
            return at.Count == 0 ? null : [.. at];
        }
        AutomationPart WithDays(AutomationPart part)
        {
            if (!t.TryGetProperty("Days", out var days) || days.ValueKind != JsonValueKind.Array) return part;
            var numbers = days.EnumerateArray().Select(d => d.ValueKind == JsonValueKind.String && Enum.TryParse<DayOfWeek>(d.GetString(), out var day) ? (int)day : d.ValueKind == JsonValueKind.Number ? d.GetInt32() : -1).Where(d => d is >= 0 and <= 6).Distinct().ToArray();
            if (numbers.Length is 0 or 7) return part;
            var options = part.Options == null ? [] : new Dictionary<string, string>(part.Options);
            options["days"] = string.Join('|', numbers);
            return part with { Options = options };
        }
    }

    static AutomationPart Step(JsonElement s, Dictionary<string, string> presets)
    {
        string state = Text(s, "State");
        string on = state switch { "On" => "on", "Off" => "off", _ => null };
        s.TryGetProperty("State", out var value);
        int? In(string name) => value.ValueKind == JsonValueKind.Object ? Whole(value, name) : null;
        AutomationPart Switch(string id, string to) => Part("laptop.switch." + id, ("value", to));
        switch (Kind(s, "AutomationStep"))
        {
            case "PowerMode": return Part("laptop.mode", ("mode", Mode(state)));
            case "GodModePreset": return Part("laptop.preset", ("preset", Preset(s, presets)));
            case "CycleGodModePreset": return Part("laptop.preset_next");
            case "FanMaxSpeed": return Part("laptop.full_speed", ("state", on));
            case "Battery": return Switch("charging", state switch { "Conservation" => "conservation", "Normal" => "normal", "RapidCharge" => "rapid", _ => null });
            case "BatteryNightCharge": return Switch("night_charging", on);
            case "AlwaysOnUsb": return Switch("usb_power", state switch { "Off" => "off", "OnWhenSleeping" => "sleep", "OnAlways" => "always", _ => null });
            case "InstantBoot": return Switch("instant_boot", state switch { "Off" => "off", "AcAdapter" => "adapter", "UsbPowerDelivery" => "usb_c", "AcAdapterAndUsbPowerDelivery" => "both", _ => null });
            case "FlipToStart": return Switch("flip_to_start", on);
            case "FnLock": return Switch("fn_lock", on);
            case "WinKey": return Switch("win_key_lock", on);
            case "TouchpadLock": return Switch("touchpad_lock", on);
            case "OverDrive": return Switch("overdrive", on);
            case "HybridMode": return Switch("graphics", Graphics(state));
            case "PanelLogoBacklight": return Switch("logo_light", on);
            case "PortsBacklight": return Switch("port_lights", on);
            case "WhiteKeyboardBacklight" or "OneLevelWhiteKeyboardBacklight": return Part("laptop.keyboard", ("level", state switch { "Off" => "l0", "Low" or "On" => "l1", "High" => "l2", _ => null }));
            case "RGBKeyboardBacklight": return Part("laptop.keyboard", ("level", state switch { "Off" => "off", "One" => "z1", "Two" => "z2", "Three" => "z3", "Four" => "z4", _ => null }));
            case "SpectrumKeyboardBacklightBrightness": return Part("laptop.keyboard", ("level", Whole(s, "State") is { } b ? "b" + b : null));
            case "SpectrumKeyboardBacklightProfile": return Part("laptop.keyboard", ("level", Whole(s, "State") is { } profile ? "p" + profile : null));
            case "SpectrumKeyboardBacklightImportProfile": return Part("laptop.light_file", ("file", Text(s, "Path")));
            case "RefreshRate": return Part("display.rate", ("rate", value.ValueKind == JsonValueKind.Object && True(value, "IsDynamic") ? "dynamic" : Number(In("Frequency"))));
            case "Resolution": return Part("display.resolution", ("resolution", In("Width") is { } w && In("Height") is { } h ? $"{w}x{h}" : null));
            case "DpiScale": return Part("display.scale", ("scale", Number(In("Scale"))));
            case "DisplayBrightness": return Part("display.brightness", ("level", Number(Whole(s, "Brightness"))));
            case "HDR": return Part("display.hdr", ("state", on));
            case "AutoColorManagement": return Part("display.colour", ("state", on));
            case "TurnOffMonitors": return Part("display.off");
            case "Microphone": return Part("sound.microphone", ("state", on == null ? null : on == "on" ? "unmute" : "mute"));
            case "Speaker": return Part("sound.speakers", ("state", on == null ? null : on == "on" ? "unmute" : "mute"));
            case "SpeakerVolume": return Part("sound.volume", ("level", Number(Whole(s, "Volume"))));
            case "PlaySound": return Part("sound.play", ("file", Text(s, "Path")));
            case "WiFi": return Part("network.wifi", ("state", on));
            case "AirplaneMode": return Part("network.airplane", ("state", on));
            case "Run":
                return Part("program.run", ("file", Text(s, "ScriptPath")), ("arguments", Text(s, "ScriptArguments") ?? ""), ("hidden", True(s, "RunSilently") ? "1" : "0"), ("wait", True(s, "WaitUntilFinished") ? "1" : "0"), ("once", True(s, "CheckInstance") ? "1" : "0"));
            case "Notification": return Part("notice", ("text", Text(s, "Text")?.Replace("$RUN_OUTPUT$", "{output}")));
            case "AIEngine": return Part("laptop.game_balance", ("state", on));
            case "Osd": return on == null ? null : Part(on == "on" ? "osd.show" : "osd.hide");
            case "Delay": return Part("wait", ("seconds", Number(In("DelaySeconds"))));
            case "QuickAction": return Part("automation.run", ("automation", Text(s, "PipelineId")));
            default: return null;
        }
    }

    static string Mode(string theirs) => theirs switch { "Quiet" => "quiet", "Balance" => "balance", "Performance" => "performance", "Extreme" => "extreme", "GodMode" => "custom", _ => null };
    static string Graphics(string theirs) => theirs switch { "On" => "hybrid", "OnIGPUOnly" => "integrated", "OnAuto" => "auto", "Off" => "discrete", _ => null };

    static AutomationPart Idle(JsonElement t)
    {
        if (!t.TryGetProperty("InactivityTimeSpan", out var span) || !TimeSpan.TryParse(span.GetString(), CultureInfo.InvariantCulture, out var time)) return null;
        return time <= TimeSpan.Zero ? Part("idle.active", ("minutes", "1")) : Part("idle", ("minutes", Number(Math.Clamp((int)Math.Round(time.TotalMinutes), 1, 1440)))); // zero is the toolkit's "user is active"
    }

    static int? Minutes(JsonElement t, string name) => Text(t, name) is { } text && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var span) ? (int)Math.Round(span.TotalMinutes) : null;

    /// The toolkit saves a picked time in UTC (its days as they were picked) and compares in UTC, so it is read with today's offset.
    static string Clock(JsonElement t, string name) => t.TryGetProperty(name, out var at) && at.ValueKind == JsonValueKind.Object && Whole(at, "Hour") is >= 0 and < 24 and { } hour && Whole(at, "Minute") is >= 0 and < 60 and { } minute
        ? DateTime.SpecifyKind(DateTime.UtcNow.Date.AddHours(hour).AddMinutes(minute), DateTimeKind.Utc).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) : null;

    static string Joined(JsonElement e, string name) => e.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0 ? string.Join('|', list.EnumerateArray().Select(x => x.GetString())) : null;

    static string Programs(JsonElement t) => t.TryGetProperty("Processes", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0
        ? string.Join('|', list.EnumerateArray().Select(x => Text(x, "ExecutablePath") is { } path ? Path.GetFileName(path) : Text(x, "Name")).Where(n => n != null)) : null;

    /// The toolkit names a preset by its own id; ours are found by the name they were imported with.
    static string Preset(JsonElement e, Dictionary<string, string> names) => Text(e, "PresetId") is { } id && names.TryGetValue(id, out var name)
        ? AutomationDevices.Laptop?.Config?.Presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Id : null;

    static Dictionary<string, string> PresetNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "godmode.json")));
            if (file.RootElement.TryGetProperty("Presets", out var presets) && presets.ValueKind == JsonValueKind.Object)
                foreach (var p in presets.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Object && Text(p.Value, "Name") is { } name) names[p.Name] = name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { } // its preset steps are then named as left out
        return names;
    }
}
