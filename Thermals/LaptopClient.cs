using System.IO;
using System.Text.Json;

namespace FileExplorer.Thermals;

// LN-01..LN-06 (docs/LENOVO.md): the laptop's controls through the hardware service's pipe. The service owns the firmware; this
// client reads laptop_status and sends each change once (laptop_set, laptop_preset).
internal static class LaptopClient
{
    internal static readonly (string Id, string Name, string Glyph)[] Modes =
    [
        ("quiet", "Quiet", "\uEC48"), ("balance", "Balance", "\uEC49"), ("performance", "Performance", "\uEC4A"), ("extreme", "Extreme", "\uE945"), ("custom", "Custom", "\uE9E9"),
    ];
    internal static string ModeName(string id) => Modes.FirstOrDefault(m => m.Id == id).Name ?? "Unknown";

    /// Each switch: its group on the Laptop page, its name and its states' names.
    internal sealed record Switch(string Id, string Group, string Name, string Tip, (string Id, string Name)[] States = null);
    static readonly (string, string)[] OffOn = [("off", "Off"), ("on", "On")];
    internal static readonly Switch[] Switches =
    [
        new("charging", "Battery", "Charging", "Conservation stops at about 80% to spare the battery; Rapid charges as fast as the adapter allows",
            [("conservation", "Conservation"), ("normal", "Normal"), ("rapid", "Rapid")]),
        new("night_charging", "Battery", "Overnight charging", "Holds the charge below full overnight and completes it towards the morning"),
        new("usb_power", "Battery", "Power USB devices", "Whether the always-on USB port charges devices while the laptop sleeps or is off",
            [("off", "Off"), ("sleep", "While asleep"), ("always", "Always")]),
        new("instant_boot", "Battery", "Start when power is connected", "Turns the laptop on when a charger is plugged in",
            [("off", "Off"), ("adapter", "Power adapter"), ("usb_c", "USB-C charger"), ("both", "Either")]),
        new("flip_to_start", "Battery", "Start when the lid opens", "Turns the laptop on when the lid is opened"),
        new("fn_lock", "Keyboard", "Fn lock", "The F1 to F12 keys do their second function without Fn"),
        new("win_key_lock", "Keyboard", "Lock the Windows key", "The built-in keyboard's Windows key does nothing while this is on"),
        new("touchpad_lock", "Keyboard", "Lock the touchpad", "The touchpad does nothing while this is on"),
        new("fnq_custom", "Keyboard", "Custom in the Fn+Q cycle", "Fn+Q also stops at Custom mode"),
        new("overdrive", "Display and graphics", "Display overdrive", "A faster pixel response, with slight ghosting on some screens"),
        new("graphics", "Display and graphics", "Graphics mode", "Hybrid uses both cards; Integrated only turns the discrete card off; Automatic turns it off on battery; Discrete drives the screen from it and needs a restart",
            [("hybrid", "Hybrid"), ("integrated", "Integrated only"), ("auto", "Automatic"), ("discrete", "Discrete")]),
        new("logo_light", "Lights", "Lid logo", "The light in the lid's logo"),
        new("port_lights", "Lights", "Port lights", "The lights beside the rear ports"),
        new("power_light", "Lights", "Power button brightness", "How bright the power button's light is", [("1", "1"), ("2", "2"), ("3", "3"), ("4", "4")]),
    ];
    internal static Switch Of(string id) => Switches.FirstOrDefault(s => s.Id == id);
    internal static string StateName(string id, string state) => (Of(id)?.States ?? OffOn).FirstOrDefault(s => s.Item1 == state).Item2 ?? state ?? "--";

    /// The Custom preset's limits with their unit, in the order shown.
    internal static readonly (string Id, string Name, string Unit, string Tip)[] Limits =
    [
        ("cpu_long", "CPU long-term power", " W", "What the CPU may draw all the time (PL1)"),
        ("cpu_short", "CPU short-term power", " W", "What the CPU may draw in bursts (PL2)"),
        ("cpu_peak", "CPU peak power", " W", "The highest draw for an instant"),
        ("cpu_cross", "CPU power with the GPU busy", " W", "What the CPU may draw while the graphics card is loaded"),
        ("cpu_tau", "CPU burst time", " s", "How long a burst may last"),
        ("apu_sppt", "APU sustained power", " W", "The processor's slow package limit"),
        ("cpu_temp", "CPU temperature limit", "°C", "The CPU slows down from here"),
        ("gpu_tgp", "GPU power", " W", "The graphics card's configurable power"),
        ("gpu_boost", "GPU dynamic boost", " W", "Extra power the graphics card may take from the CPU"),
        ("gpu_to_cpu", "GPU to CPU boost", " W", "Power the CPU may take from the graphics card"),
        ("gpu_offset", "Total power over the baseline", " W", "The CPU and GPU together, above the firmware's baseline on the power adapter"),
        ("gpu_temp", "GPU temperature limit", "°C", "The graphics card slows down from here"),
    ];
    internal static string LimitName(string id) => id switch { "full_speed" => "Fans at full speed", "fan_table" => "Fan table", _ => Limits.FirstOrDefault(l => l.Id == id).Name ?? id };

    /// Lenovo Legion Toolkit's saved presets, in the signed-in user's profile.
    internal static string ToolkitPresets
    {
        get
        {
#if DEBUG
            if (ToolkitPresetsForVerification != null || Settings.Profile != null) return ToolkitPresetsForVerification;
#endif
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LenovoLegionToolkit", "godmode.json");
        }
    }
    /// Lenovo Legion Toolkit's saved four-zone presets, beside godmode.json.
    internal static string ToolkitRgbKeyboard
    {
        get
        {
#if DEBUG
            if (ToolkitRgbKeyboardForVerification != null || Settings.Profile != null) return ToolkitRgbKeyboardForVerification;
#endif
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LenovoLegionToolkit", "rgb_keyboard.json");
        }
    }
#if DEBUG
    internal static string ToolkitPresetsForVerification;
    internal static string ToolkitRgbKeyboardForVerification;
#endif

    /// Its own connection: a slow firmware answer never holds up the temperature readings on HardwareClient's.
    internal static NetworkClient Pipe { get; } = new(HardwareClient.Shared.PipeName, "hardware service");

    internal static async Task<LaptopInfo> StatusAsync(CancellationToken cancel, bool fresh = false)
        => await Pipe.RequestAsync("laptop_status", new { fresh }, cancel).ConfigureAwait(false) is { } root ? LaptopInfo.Parse(root) : null;

    internal static async Task<LaptopAnswer> SetAsync(object fields, CancellationToken cancel)
        => LaptopAnswer.Parse(await Pipe.RequestAsync("laptop_set", fields, cancel).ConfigureAwait(false));
    internal static async Task<LaptopAnswer> PresetAsync(object fields, CancellationToken cancel)
        => LaptopAnswer.Parse(await Pipe.RequestAsync("laptop_preset", fields, cancel).ConfigureAwait(false));
    internal static async Task HoldAsync(bool down, CancellationToken cancel)
        => await Pipe.RequestAsync("laptop_hold", new { down }, cancel).ConfigureAwait(false);

    internal static async Task<JsonElement?> AiModeAsync(bool? on, string game, CancellationToken cancel)
    {
        var payload = new Dictionary<string, object>();
        if (on.HasValue) payload["on"] = on.Value;
        payload["game"] = game;
        return await Pipe.RequestAsync("laptop_ai", payload, cancel).ConfigureAwait(false);
    }

    static bool? keyLightSupported;

    internal static async Task SetKeyLightAsync(string key, bool on, CancellationToken cancel = default)
    {
        if (keyLightSupported == false) return;
        try
        {
            var res = await Pipe.RequestAsync("laptop_key_light", new { key, on }, cancel).ConfigureAwait(false);
            // No answer (the service restarts) leaves it open; "supported" is the laptop's series, not whether this one call worked.
            if (res.HasValue && res.Value.TryGetProperty("supported", out var sv)) keyLightSupported = sv.ValueKind == JsonValueKind.True;
        }
        catch (Exception) { } // the service is not there yet: asked again at the next change
    }
}

internal sealed record LaptopFeatureInfo(string Id, string State, string[] States, bool Restart);
internal sealed record LaptopLimitInfo(string Id, int Value, int Min, int Max, int Step, int[] Steps, int? Default);
internal sealed record LaptopFanInfo(int Id, int[] Levels, int[] Points);
internal sealed record LaptopPresetInfo(string Id, string Name, Dictionary<string, int> Values, int[] FanTable, bool FullSpeed, string Revision = null);
/// Kind keys: Brightness 0..9, Profile, Logo (null without a logo light), Screen (off|waiting|running).
/// Kind white: Level of Levels. Kind zones: Active (0=Off, 1..4=Preset), Presets (four), Zones (active one or null).
internal sealed record LaptopKeyboardInfo(string Kind, int Brightness, int Profile, bool? Logo, int Level, int Levels, LaptopZonesInfo Zones,
    int Active = 0, LaptopZonesInfo[] Presets = null, string Screen = null, string Note = null);
internal sealed record LaptopZonesInfo(string Effect, int Speed, int Brightness, string[] Colours)
{
    internal static readonly LaptopZonesInfo Default = new("static", 2, 2, ["FFFFFF", "FFFFFF", "FFFFFF", "FFFFFF"]);
}
internal sealed record LaptopConfigInfo(bool AllowOnBattery, bool KeepPreset, bool SourceRule, string AdapterMode, string BatteryMode, bool WindowsMode, Dictionary<string, string> Windows, string Active, LaptopPresetInfo[] Presets)
{
    internal LaptopPresetInfo ActivePreset => Presets.FirstOrDefault(p => p.Id == Active) ?? Presets.FirstOrDefault();
}

internal sealed record LaptopGraphicsNotifyInfo(string State, int Attempts, string Interface, string Message);

internal sealed record LaptopInfo(bool Supported, string[] Modes, string Mode, string Source, string[] Tools, LaptopFeatureInfo[] Features, LaptopLimitInfo[] Limits, LaptopFanInfo[] Fans, int[] FanTable, int[] FanMinimum,
    bool? FullSpeed, bool PresetsSupported, LaptopKeyboardInfo Keyboard, bool PrecisionTouchpad, LaptopConfigInfo Config, string PresetState, string[] PresetFailed, string Error, string[] PresetUnverified = null,
    string[] DefaultModes = null, bool AiSupported = false, bool AiMode = false, LaptopGraphicsNotifyInfo GraphicsNotify = null)
{
    internal static readonly LaptopInfo None = new(false, [], null, null, [], [], [], [], null, [], null, false, null, false, null, null, [], null, [], [], false, false, null);
    internal LaptopFeatureInfo Feature(string id) => Features.FirstOrDefault(f => f.Id == id);
    /// The other tool that writes presets on the same events (LN-08), or null.
    internal string Holder => Tools.FirstOrDefault();

    static bool Flag(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    static int Number(JsonElement e, string name) => (int)(HardwareClient.Number(e, name) ?? 0);
    static JsonElement[] List(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray()] : [];
    static string[] Texts(JsonElement e, string name) => List(e, name).Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()).ToArray();
    static int[] Numbers(JsonElement e, string name) => List(e, name).Where(v => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out _)).Select(v => v.GetInt32()).ToArray();
    static int[] Ten(JsonElement e, string name) => Numbers(e, name) is { Length: 10 } ten ? ten : null;
    static JsonElement Child(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

    internal static LaptopInfo Parse(JsonElement r)
    {
        if (!Flag(r, "supported")) return None with { Error = HardwareClient.Text(r, "error") };
        var c = Child(r, "config");
        var windows = new Dictionary<string, string>();
        if (Child(c, "windows") is { ValueKind: JsonValueKind.Object } w)
            foreach (var p in w.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.String) windows[p.Name] = p.Value.GetString();
        var k = Child(r, "keyboard");
        var z = Child(k, "zones");
        var gn = Child(r, "graphics_notify");
        LaptopGraphicsNotifyInfo notify = gn.ValueKind == JsonValueKind.Object
            ? new(HardwareClient.Text(gn, "state"), Number(gn, "attempts"), HardwareClient.Text(gn, "interface"), HardwareClient.Text(gn, "message"))
            : null;
        return new(true, Texts(r, "modes"), HardwareClient.Text(r, "mode"), HardwareClient.Text(r, "source"), Texts(r, "tools"),
            List(r, "features").Select(f => new LaptopFeatureInfo(HardwareClient.Text(f, "id"), HardwareClient.Text(f, "state"), Texts(f, "states"), Flag(f, "restart"))).ToArray(),
            List(r, "limits").Select(l => new LaptopLimitInfo(HardwareClient.Text(l, "id"), Number(l, "value"), Number(l, "min"), Number(l, "max"), Math.Max(1, Number(l, "step")), Numbers(l, "steps"), (int?)HardwareClient.Number(l, "default"))).ToArray(),
            List(r, "fans").Select(f => new LaptopFanInfo(Number(f, "id"), Ten(f, "levels"), Ten(f, "points"))).ToArray(),
            Ten(r, "fan_table"), Ten(r, "fan_minimum") ?? [1, 1, 1, 1, 1, 1, 1, 1, 3, 5],
            Child(r, "full_speed").ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null }, Flag(r, "presets_supported"),
            (HardwareClient.Text(k, "kind") ?? HardwareClient.Text(k, "note")) != null ? new(HardwareClient.Text(k, "kind"), Number(k, "brightness"), Number(k, "profile"), Child(k, "logo").ValueKind is JsonValueKind.True or JsonValueKind.False ? Flag(k, "logo") : null, Number(k, "level"), Number(k, "levels"),
                ParseZones(z), Number(k, "active"), List(k, "presets").Select(ParseZones).Where(p => p != null).ToArray(), HardwareClient.Text(k, "screen"), HardwareClient.Text(k, "note")) : null,
            Flag(r, "precision_touchpad"),
            new(Flag(c, "allow_on_battery"), Flag(c, "keep_preset"), Flag(c, "source_rule"), HardwareClient.Text(c, "adapter_mode"), HardwareClient.Text(c, "battery_mode"), Flag(c, "windows_mode"), windows,
                HardwareClient.Text(c, "active"), List(c, "presets").Select(Preset).ToArray()),
            HardwareClient.Text(r, "preset_state"), Texts(r, "preset_failed"), HardwareClient.Text(r, "last_error"), Texts(r, "preset_unverified"),
            Texts(r, "default_modes"), Flag(r, "ai_supported"), Flag(r, "ai_mode"), notify);
    }

    static LaptopZonesInfo ParseZones(JsonElement z) =>
        z.ValueKind == JsonValueKind.Object ? new(HardwareClient.Text(z, "effect"), Number(z, "speed"), Number(z, "brightness"), Texts(z, "colours")) : null;

    static LaptopPresetInfo Preset(JsonElement p)
    {
        var values = new Dictionary<string, int>();
        if (Child(p, "values") is { ValueKind: JsonValueKind.Object } v)
            foreach (var x in v.EnumerateObject()) if (x.Value.ValueKind == JsonValueKind.Number && x.Value.TryGetInt32(out int n)) values[x.Name] = n;
        return new(HardwareClient.Text(p, "id"), HardwareClient.Text(p, "name"), values, Ten(p, "fan_table"), Flag(p, "full_speed"), HardwareClient.Text(p, "revision"));
    }
}

/// Outcome: applied, saved, waiting (another tool runs), refused or failed; Message is the service's reason, or "restart".
internal sealed record LaptopAnswer(string Outcome, string Message, LaptopInfo Info, Dictionary<string, int> Values = null, int[] FanTable = null)
{
    internal static LaptopAnswer Parse(JsonElement? root)
    {
        if (root is not { } r) return null;
        Dictionary<string, int> values = null;
        if (r.TryGetProperty("values", out var v) && v.ValueKind == JsonValueKind.Object)
        {
            values = new Dictionary<string, int>();
            foreach (var p in v.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out int n)) values[p.Name] = n;
        }
        int[] fanTable = null;
        if (r.TryGetProperty("fan_table", out var ft) && ft.ValueKind == JsonValueKind.Array)
        {
            var arr = ft.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToArray();
            if (arr.Length == 10) fanTable = arr;
        }
        return new(HardwareClient.Text(r, "outcome"), HardwareClient.Text(r, "message"), r.TryGetProperty("status", out var s) ? LaptopInfo.Parse(s) : null, values, fanTable);
    }
    internal bool Done => Outcome is "applied" or "saved";
    internal bool NeedsRestart => Outcome == "applied" && Message == "restart";
}
