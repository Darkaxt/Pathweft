// LN-12 (docs/LENOVO.md), after Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// LenovoLegionToolkit.Lib/Structs.cs, Enums.cs, Native.cs, Controllers/SpectrumKeyboardBacklightController.cs.
using System.IO;
using System.Text;
using System.Text.Json;

namespace FileExplorer.Thermals;

/// Reads and writes Lenovo Legion Toolkit's per-key keyboard profile JSON files.
internal static class LightProfileFile
{
    internal const int MaxBytes = 1024 * 1024;

    static readonly (string Internal, string Toolkit, int Num)[] EffectTypes =
    [
        ("always", "Always", 0),
        ("spiral_rainbow", "SpiralRainbow", 1),
        ("rainbow_wave", "RainbowWave", 2),
        ("colour_change", "ColorChange", 3),
        ("colour_wave", "ColorWave", 4),
        ("colour_pulse", "ColorPulse", 5),
        ("smooth", "Smooth", 6),
        ("raining", "Raining", 7),
        ("ripples", "Ripples", 8),
        ("lightning", "Lighting", 9),
        ("audio_bounce", "AudioBounce", 10),
        ("audio_ripple", "AudioRipple", 11),
        ("screen", "AuroraSync", 12),
        ("chase", "HorseRaceLamp", 13),
        ("breathing", "Breath", 14),
        ("wave", "Wave", 15),
    ];

    static readonly (int Internal, string Toolkit)[] Speeds =
        [(0, "None"), (1, "Speed1"), (2, "Speed2"), (3, "Speed3")];

    static readonly (string Internal, string Toolkit, int Num)[] Directions =
        [("none", "None", 0), ("up", "BottomToTop", 1), ("down", "TopToBottom", 2), ("right", "LeftToRight", 3), ("left", "RightToLeft", 4)];

    static readonly (string Internal, string Toolkit, int Num)[] Turns =
        [("none", "None", 0), ("clockwise", "Clockwise", 1), ("counterclockwise", "CounterClockwise", 2)];

    internal static (KeyboardLightEffect[] Effects, string Error) ReadFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return (null, "The file does not exist.");
            if (info.Length > MaxBytes) return (null, "The profile file is larger than 1 MB.");
            return Parse(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, ex.Message);
        }
    }

    internal static (KeyboardLightEffect[] Effects, string Error) Parse(string json)
    {
        if (string.IsNullOrEmpty(json) || Encoding.UTF8.GetByteCount(json) > MaxBytes)
            return (null, "The profile file is empty or larger than 1 MB.");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return (null, "The file is not valid JSON."); }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return (null, "The profile file must contain a list of effects.");
            var list = new List<KeyboardLightEffect>();
            int index = 0;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                index++;
                if (item.ValueKind != JsonValueKind.Object)
                    return (null, $"Effect {index} is not an object.");
                string type = ReadType(item);
                if (type == null) return (null, $"Effect {index} has an unknown effect type.");
                int speed = ReadSpeed(item);
                string dir = ReadDirection(item);
                string turn = ReadTurn(item);
                var (colours, colErr) = ReadColours(item, index);
                if (colErr != null) return (null, colErr);
                int[] keys = ReadKeys(item);
                bool boost = Prop(item, "UseVantageColorBoost") is { ValueKind: JsonValueKind.True };
                bool random = ReadRandom(item, colours.Length);
                list.Add(new(type, speed, dir, turn, colours, random, boost, keys));
            }
            return (list.ToArray(), null);
        }
    }

    internal static string Format(IEnumerable<KeyboardLightEffect> effects)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartArray();
            foreach (var e in effects ?? [])
            {
                w.WriteStartObject();
                string typeName = EffectTypes.FirstOrDefault(t => t.Internal == e.Type).Toolkit ?? "Always";
                string speedName = Speeds.FirstOrDefault(s => s.Internal == e.Speed).Toolkit ?? "None";
                string dirName = Directions.FirstOrDefault(d => d.Internal == e.Direction).Toolkit ?? "None";
                string turnName = Turns.FirstOrDefault(t => t.Internal == e.Turn).Toolkit ?? "None";
                bool supportsColor = KeyboardLightsClient.KindOf(e.Type)?.Random == true;
                string colorMode = !supportsColor ? "None" : e.Random ? "RandomColor" : "ColorList";

                w.WriteString("Type", typeName);
                w.WriteString("Speed", speedName);
                w.WriteString("Direction", dirName);
                w.WriteString("ClockwiseDirection", turnName);

                w.WritePropertyName("Colors");
                w.WriteStartArray();
                if (!e.Random && e.Colours != null)
                {
                    foreach (string hex in e.Colours)
                    {
                        var c = LightStripPreview.Hex(hex);
                        w.WriteStartObject();
                        w.WriteNumber("R", c.R);
                        w.WriteNumber("G", c.G);
                        w.WriteNumber("B", c.B);
                        w.WriteEndObject();
                    }
                }
                w.WriteEndArray();

                w.WritePropertyName("Keys");
                w.WriteStartArray();
                if (!KeyboardLightsClient.IsAllLights(e.Type) && e.Keys != null)
                    foreach (int k in e.Keys) w.WriteNumberValue(k);
                w.WriteEndArray();

                w.WriteBoolean("UseVantageColorBoost", e.Boost);
                w.WriteString("ColorMode", colorMode);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    static JsonElement? Prop(JsonElement obj, string name)
    {
        foreach (var p in obj.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
        return null;
    }

    static string ReadType(JsonElement obj)
    {
        if (Prop(obj, "Type") is not { } v) return null;
        if (v.ValueKind == JsonValueKind.String && v.GetString() is { } s)
            return EffectTypes.FirstOrDefault(t => string.Equals(t.Toolkit, s, StringComparison.OrdinalIgnoreCase) || string.Equals(t.Internal, s, StringComparison.OrdinalIgnoreCase)).Internal;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n))
            return EffectTypes.FirstOrDefault(t => t.Num == n).Internal;
        return null;
    }

    static int ReadSpeed(JsonElement obj)
    {
        if (Prop(obj, "Speed") is not { } v) return 0;
        if (v.ValueKind == JsonValueKind.String && v.GetString() is { } s)
            return Speeds.FirstOrDefault(x => string.Equals(x.Toolkit, s, StringComparison.OrdinalIgnoreCase)).Internal;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n))
            return Math.Clamp(n, 0, 3);
        return 0;
    }

    static string ReadDirection(JsonElement obj)
    {
        if (Prop(obj, "Direction") is not { } v) return "none";
        if (v.ValueKind == JsonValueKind.String && v.GetString() is { } s)
            return Directions.FirstOrDefault(x => string.Equals(x.Toolkit, s, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Internal, s, StringComparison.OrdinalIgnoreCase)).Internal ?? "none";
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n))
            return Directions.FirstOrDefault(x => x.Num == n).Internal ?? "none";
        return "none";
    }

    static string ReadTurn(JsonElement obj)
    {
        if (Prop(obj, "ClockwiseDirection") is not { } v) return "none";
        if (v.ValueKind == JsonValueKind.String && v.GetString() is { } s)
            return Turns.FirstOrDefault(x => string.Equals(x.Toolkit, s, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Internal, s, StringComparison.OrdinalIgnoreCase)).Internal ?? "none";
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n))
            return Turns.FirstOrDefault(x => x.Num == n).Internal ?? "none";
        return "none";
    }

    static (string[] Colours, string Error) ReadColours(JsonElement obj, int index)
    {
        if (Prop(obj, "Colors") is not { ValueKind: JsonValueKind.Array } arr) return ([], null);
        var list = new List<string>();
        foreach (var c in arr.EnumerateArray())
        {
            if (c.ValueKind == JsonValueKind.String && c.GetString() is { } s)
            {
                var col = LightStripPreview.Hex(s);
                list.Add($"{col.R:X2}{col.G:X2}{col.B:X2}");
            }
            else if (c.ValueKind == JsonValueKind.Object)
            {
                byte r = ByteProp(c, "R"), g = ByteProp(c, "G"), b = ByteProp(c, "B");
                list.Add($"{r:X2}{g:X2}{b:X2}");
            }
            else return (null, $"Effect {index} has an invalid colour.");
        }
        return (list.ToArray(), null);
    }

    static byte ByteProp(JsonElement obj, string name) =>
        Prop(obj, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out int n) ? (byte)Math.Clamp(n, 0, 255) : (byte)0;

    static int[] ReadKeys(JsonElement obj)
    {
        if (Prop(obj, "Keys") is not { ValueKind: JsonValueKind.Array } arr) return [];
        return arr.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n > 0).Select(v => v.GetInt32()).ToArray();
    }

    static bool ReadRandom(JsonElement obj, int colourCount)
    {
        if (Prop(obj, "ColorMode") is { } v)
        {
            if (v.ValueKind == JsonValueKind.String && v.GetString() is { } s)
            {
                if (string.Equals(s, "RandomColor", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(s, "ColorList", StringComparison.OrdinalIgnoreCase)) return false;
            }
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n))
            {
                if (n == 1) return true;
                if (n == 2) return false;
            }
        }
        return colourCount == 0 && Prop(obj, "Type") is { } t && KeyboardLightsClient.KindOf(ReadType(obj))?.Random == true;
    }
}
