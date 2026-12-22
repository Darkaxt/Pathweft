// LN-15 (docs/LENOVO.md): four-zone keyboard presets and import of Lenovo Legion Toolkit's rgb_keyboard.json, after Lenovo
// Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b): Settings/RGBKeyboardSettings.cs,
// Controllers/RGBKeyboardBacklightController.cs, Enums.cs, Structs.cs.
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Pathweft.Hardware.Laptop;

internal sealed class ZonePresets
{
    /// 0 off, 1..4 preset.
    public int Active { get; set; }
    /// 1..4: the preset edited and switched on when an edit arrives while off.
    public int LastUsed { get; set; } = 1;
    public ZoneLights[] Presets { get; set; } = DefaultPresets();

    [JsonIgnore] public ZoneLights Current => Active is >= 1 and <= 4 && Presets is { Length: 4 } ? Presets[Active - 1] : null;

    public static ZonePresets Default() => new() { Active = 0, LastUsed = 1, Presets = DefaultPresets() };

    public static ZoneLights[] DefaultPresets() =>
    [
        new() { Effect = "static", Speed = 1, Brightness = 1, Colours = ["8EFF00", "00D4FF", "6500FF", "BA00FF"] },
        new() { Effect = "static", Speed = 1, Brightness = 1, Colours = ["FF0000", "FF0000", "FF0000", "FF0000"] },
        new() { Effect = "breathing", Speed = 1, Brightness = 1, Colours = ["FFFFFF", "FFFFFF", "FFFFFF", "FFFFFF"] },
        new() { Effect = "smooth", Speed = 1, Brightness = 1, Colours = ["FFFFFF", "FFFFFF", "FFFFFF", "FFFFFF"] },
    ];

    public ZonePresets Normalize()
    {
        Active = Math.Clamp(Active, 0, 4);
        LastUsed = Active > 0 ? Active : Math.Clamp(LastUsed, 1, 4);
        var defaults = DefaultPresets();
        var list = new ZoneLights[4];
        for (int i = 0; i < 4; i++)
        {
            var p = Presets != null && i < Presets.Length && Presets[i] != null ? Presets[i] : defaults[i];
            p.Normalize();
            if (p.Effect == "off") p.Effect = "static";
            list[i] = p;
        }
        Presets = list;
        return this;
    }

    public ZoneLights ToSend() => Current ?? new ZoneLights { Effect = "off" };

    public ZonePresets Clone() => new()
    {
        Active = Active,
        LastUsed = LastUsed,
        Presets = Presets.Select(p => new ZoneLights { Effect = p.Effect, Speed = p.Speed, Brightness = p.Brightness, Colours = [.. p.Colours] }).ToArray(),
    };

    /// Migrates the single ZoneLights saved by 1.1.259..1.1.263 into preset 1.
    public static ZonePresets FromLegacy(ZoneLights legacy)
    {
        legacy.Normalize();
        var result = Default();
        bool off = legacy.Effect == "off";
        result.Presets[0] = new ZoneLights
        {
            Effect = off ? "static" : legacy.Effect,
            Speed = legacy.Speed,
            Brightness = legacy.Brightness,
            Colours = [.. legacy.Colours],
        };
        result.Active = off ? 0 : 1;
        result.LastUsed = 1;
        return result.Normalize();
    }

    /// Parses the toolkit's rgb_keyboard.json (enum values as names or numbers).
    public static ZonePresets FromToolkit(string text)
    {
        JsonObject root;
        try { root = JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { root = null; }
        if (root?["State"] is not JsonObject state) throw new LaptopException("The toolkit's keyboard preset file could not be read.");

        var result = Default();
        if (state["SelectedPreset"] is JsonValue sel)
            result.Active = ParsePreset(sel) ?? result.Active;
        if (result.Active > 0) result.LastUsed = result.Active;

        if (state["Presets"] is JsonObject presets)
        {
            foreach (var (key, node) in presets)
            {
                int? slot = key switch
                {
                    "One" or "0" => 1,
                    "Two" or "1" => 2,
                    "Three" or "2" => 3,
                    "Four" or "3" => 4,
                    _ => null,
                };
                if (slot == null || node is not JsonObject p) continue;
                var target = result.Presets[slot.Value - 1];
                if (p["Effect"] is JsonValue ef && ParseEffect(ef) is string effect) target.Effect = effect;
                if (p["Speed"] is JsonValue sp && ParseSpeed(sp) is int speed) target.Speed = speed;
                if (p["Brightness"] is JsonValue br && ParseBrightness(br) is int brightness) target.Brightness = brightness;
                string[] colours = [.. target.Colours];
                for (int z = 0; z < 4; z++)
                    if (p["Zone" + (z + 1)] is JsonObject rgb && ParseRgb(rgb) is string hex) colours[z] = hex;
                target.Colours = colours;
            }
        }
        return result.Normalize();
    }

    private static int? ParsePreset(JsonValue v)
    {
        if (v.TryGetValue(out int n)) return n switch { -1 => 0, 0 => 1, 1 => 2, 2 => 3, 3 => 4, _ => null };
        if (v.TryGetValue(out string s)) return s.ToLowerInvariant() switch { "off" => 0, "one" => 1, "two" => 2, "three" => 3, "four" => 4, _ => null };
        return null;
    }

    private static string ParseEffect(JsonValue v)
    {
        if (v.TryGetValue(out int n)) return n switch { 0 => "static", 1 => "breathing", 2 => "smooth", 3 => "wave_left", 4 => "wave_right", _ => null };
        if (v.TryGetValue(out string s)) return s.ToLowerInvariant() switch { "static" => "static", "breath" => "breathing", "smooth" => "smooth", "wavertl" => "wave_left", "waveltr" => "wave_right", _ => null };
        return null;
    }

    private static int? ParseSpeed(JsonValue v)
    {
        if (v.TryGetValue(out int n)) return n is >= 0 and <= 3 ? n + 1 : null;
        if (v.TryGetValue(out string s)) return s.ToLowerInvariant() switch { "slowest" => 1, "slow" => 2, "fast" => 3, "fastest" => 4, _ => null };
        return null;
    }

    private static int? ParseBrightness(JsonValue v)
    {
        if (v.TryGetValue(out int n)) return n is 0 or 1 ? n + 1 : null;
        if (v.TryGetValue(out string s)) return s.ToLowerInvariant() switch { "low" => 1, "high" => 2, _ => null };
        return null;
    }

    private static string ParseRgb(JsonObject rgb)
    {
        static int? Byte(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue(out int n) && n is >= 0 and <= 255 ? n : null;
        return Byte(rgb, "R") is int r && Byte(rgb, "G") is int g && Byte(rgb, "B") is int b ? $"{r:X2}{g:X2}{b:X2}" : null;
    }
}
