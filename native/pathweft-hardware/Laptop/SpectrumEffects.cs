// LN-12, LN-14 (docs/LENOVO.md): per-key keyboard effect model, compression and 960-byte report encoding, after Lenovo Legion
// Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b): Native.cs,
// Controllers/SpectrumKeyboardBacklightController.cs, Extensions/SpectrumKeyboardBacklightEffectTypeExtensions.cs.
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pathweft.Hardware.Laptop;

internal sealed record SpectrumEffect(
    string Type,
    int Speed,
    string Direction,
    string Turn,
    string[] Colours,
    bool Random,
    bool Boost,
    int[] Keys);

internal static class SpectrumEffects
{
    public const ushort AllLightsKey = 0x65;
    public const int MaxKeysPerEffect = 255;

    private static readonly (string Id, byte Code, string Name)[] Types =
    [
        ("spiral_rainbow", 1, "Spiral rainbow"),
        ("rainbow_wave", 2, "Rainbow wave"),
        ("colour_change", 3, "Colour change"),
        ("colour_pulse", 4, "Colour pulse"),
        ("colour_wave", 5, "Colour wave"),
        ("smooth", 6, "Smooth"),
        ("raining", 7, "Raining"),
        ("ripples", 8, "Ripples"),
        ("audio_ripple", 9, "Audio ripple"),
        ("audio_bounce", 10, "Audio bounce"),
        ("always", 11, "Always"),
        ("lightning", 12, "Lightning"),
        ("screen", 13, "Screen colours"),
        ("chase", 20, "Chase"),
        ("breathing", 21, "Breathing"),
        ("wave", 22, "Wave"),
    ];

    public static readonly string[] AllTypeIds = Types.Select(t => t.Id).ToArray();
    private static readonly Dictionary<string, byte> TypeToCode = Types.ToDictionary(t => t.Id, t => t.Code);
    private static readonly Dictionary<byte, string> CodeToType = Types.ToDictionary(t => t.Code, t => t.Id);
    private static readonly Dictionary<string, string> TypeToName = Types.ToDictionary(t => t.Id, t => t.Name);

    public static string DisplayName(string type) => TypeToName.GetValueOrDefault(type, type);

    public static bool IsAllLights(string type) => type is "audio_bounce" or "audio_ripple" or "screen";
    public static bool IsWholeKeyboard(string type) => type is "lightning" or "ripples";
    public static bool SupportsColourMode(string type) => type is "always" or "breathing" or "colour_change" or "colour_pulse"
        or "colour_wave" or "chase" or "smooth" or "raining" or "ripples" or "lightning";

    public static SpectrumEffect Parse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) throw new LaptopException("Each effect must be an object.");
        string type = e.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        if (type == null || !TypeToCode.ContainsKey(type)) throw new LaptopException("Unknown keyboard effect type.");

        int speed = 0;
        if (e.TryGetProperty("speed", out var sp))
        {
            if (sp.ValueKind != JsonValueKind.Number || !sp.TryGetInt32(out speed) || speed is < 0 or > 3)
                throw new LaptopException("Effect speed must be 0 to 3.");
        }

        string direction = "none";
        if (e.TryGetProperty("direction", out var dir) && dir.ValueKind != JsonValueKind.Null)
        {
            if (dir.ValueKind != JsonValueKind.String || dir.GetString() is not ("none" or "up" or "down" or "left" or "right"))
                throw new LaptopException("Invalid effect direction.");
            direction = dir.GetString();
        }

        string turn = "none";
        if (e.TryGetProperty("turn", out var trn) && trn.ValueKind != JsonValueKind.Null)
        {
            if (trn.ValueKind != JsonValueKind.String || trn.GetString() is not ("none" or "clockwise" or "counterclockwise"))
                throw new LaptopException("Invalid effect turn.");
            turn = trn.GetString();
        }

        var colours = new List<string>();
        if (e.TryGetProperty("colours", out var cols) && cols.ValueKind != JsonValueKind.Null)
        {
            if (cols.ValueKind != JsonValueKind.Array) throw new LaptopException("Effect colours must be a list.");
            foreach (var c in cols.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.String || !ZoneLights.IsColour(c.GetString()))
                    throw new LaptopException("Each colour must be six hex digits.");
                colours.Add(c.GetString().ToUpperInvariant());
            }
            if (colours.Count > 255) throw new LaptopException("An effect can have at most 255 colours.");
        }

        bool random = e.TryGetProperty("random", out var rnd) && rnd.ValueKind == JsonValueKind.True;
        bool boost = e.TryGetProperty("boost", out var bst) && bst.ValueKind == JsonValueKind.True;

        var keys = new List<int>();
        if (e.TryGetProperty("keys", out var ks) && ks.ValueKind != JsonValueKind.Null)
        {
            if (ks.ValueKind != JsonValueKind.Array) throw new LaptopException("Effect keys must be a list.");
            foreach (var k in ks.EnumerateArray())
            {
                if (k.ValueKind != JsonValueKind.Number || !k.TryGetInt32(out int code) || code is < 1 or > 65535)
                    throw new LaptopException("Each key code must be 1 to 65535.");
                keys.Add(code);
            }
            if (keys.Count > MaxKeysPerEffect) throw new LaptopException($"An effect can cover at most {MaxKeysPerEffect} keys.");
        }

        return Normalize(new SpectrumEffect(type, speed, direction, turn, [.. colours], random, boost, [.. keys]));
    }

    public static SpectrumEffect Normalize(SpectrumEffect e)
    {
        bool supportsColour = SupportsColourMode(e.Type);
        bool random = supportsColour && (e.Random || e.Colours.Length == 0);
        string[] colours = supportsColour && !random ? e.Colours.Select(c => c.ToUpperInvariant()).ToArray() : [];
        bool boost = e.Type == "screen" && e.Boost;
        // The screen effect has no speed; 3 marks its stronger colours, as Lenovo Vantage does.
        int speed = e.Type == "screen" ? (boost ? 3 : 0) : Math.Clamp(e.Speed, 0, 3);
        int[] keys = IsAllLights(e.Type) ? [] : e.Keys;
        return new(e.Type, speed, e.Direction ?? "none", e.Turn ?? "none", colours, random, boost, keys);
    }

    /// Later effects take keys from earlier ones; all-lights effects replace everything else.
    public static SpectrumEffect[] Compress(SpectrumEffect[] effects)
    {
        if (effects.Length == 0) return [];
        if (effects.Any(e => IsAllLights(e.Type)))
            return [Normalize(effects.Last(e => IsAllLights(e.Type)))];

        var used = new HashSet<int>();
        var kept = new List<SpectrumEffect>();
        for (int i = effects.Length - 1; i >= 0; i--)
        {
            var e = Normalize(effects[i]);
            if (IsWholeKeyboard(e.Type) && e.Keys.Any(used.Contains)) continue;
            var free = e.Keys.Where(k => !used.Contains(k)).Distinct().ToArray();
            foreach (int k in free) used.Add(k);
            if (free.Length == 0) continue;
            if (free.Length > MaxKeysPerEffect) throw new LaptopException($"An effect can cover at most {MaxKeysPerEffect} keys.");
            kept.Add(e with { Keys = free });
        }
        kept.Reverse();
        return [.. kept];
    }

    /// Encodes the profile's effects into the 960-byte CB feature report.
    public static byte[] Encode(int profile, SpectrumEffect[] effects, bool isOneZone)
    {
        var report = new byte[LenovoKeyboard.KeyReport];
        report[0] = 7;
        report[1] = 0xCB;
        report[4] = (byte)profile;
        report[5] = 1;
        report[6] = 1;
        int pos = 7;

        for (int i = 0; i < effects.Length; i++)
        {
            var e = Normalize(effects[i]);
            byte effectType = TypeToCode[e.Type];
            byte speed = (byte)e.Speed;
            byte direction = isOneZone ? (byte)4 : DirectionToByte(e.Direction);
            byte turn = TurnToByte(e.Turn);
            byte colourMode = SupportsColourMode(e.Type) ? (byte)(!e.Random && e.Colours.Length > 0 ? 2 : 1) : (byte)0;
            string[] colours = colourMode == 2 ? e.Colours : [];
            ushort[] keys = isOneZone ? [1] : IsAllLights(e.Type) ? [AllLightsKey] : e.Keys.Select(k => (ushort)k).ToArray();

            if (keys.Length > MaxKeysPerEffect) throw new LaptopException($"An effect can cover at most {MaxKeysPerEffect} keys.");
            if (colours.Length > 255) throw new LaptopException("An effect can have at most 255 colours.");

            int needed = 1 + 13 + 1 + colours.Length * 3 + 1 + keys.Length * 2;
            if (pos + needed > LenovoKeyboard.KeyReport)
                throw new LaptopException("The profile does not fit in the keyboard's 960-byte limit.");

            report[pos++] = (byte)(i + 1);
            report[pos++] = 0x06;
            report[pos++] = 0x01;
            report[pos++] = effectType;
            report[pos++] = 0x02;
            report[pos++] = speed;
            report[pos++] = 0x03;
            report[pos++] = turn;
            report[pos++] = 0x04;
            report[pos++] = direction;
            report[pos++] = 0x05;
            report[pos++] = colourMode;
            report[pos++] = 0x06;
            report[pos++] = 0x00;

            report[pos++] = (byte)colours.Length;
            foreach (string hex in colours)
            {
                byte[] rgb = Convert.FromHexString(hex);
                report[pos++] = rgb[0];
                report[pos++] = rgb[1];
                report[pos++] = rgb[2];
            }

            report[pos++] = (byte)keys.Length;
            foreach (ushort k in keys)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(pos, 2), k);
                pos += 2;
            }
        }

        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(2, 2), checked((ushort)(pos - 4)));
        return report;
    }

    /// Decodes a 960-byte CC/CB report. Counts that run past the buffer end the list instead of failing.
    public static (int Profile, SpectrumEffect[] Effects) Decode(byte[] bytes)
    {
        if (bytes == null || bytes.Length < 7) return (0, []);
        int profile = bytes[4];
        var effects = new List<SpectrumEffect>();
        int pos = 7;
        int lastNo = 1;

        while (pos < bytes.Length)
        {
            byte effectNo = bytes[pos++];
            if (effectNo < lastNo) break;
            lastNo = effectNo;

            if (pos + 14 > bytes.Length) break;
            byte typeCode = bytes[pos + 2];
            byte speed = bytes[pos + 4];
            byte turn = bytes[pos + 6];
            byte direction = bytes[pos + 8];
            byte colourMode = bytes[pos + 10];
            pos += 13;

            byte colourCount = bytes[pos++];
            if (pos + colourCount * 3 + 1 > bytes.Length) break;
            var colours = new string[colourCount];
            for (int i = 0; i < colourCount; i++)
            {
                colours[i] = $"{bytes[pos]:X2}{bytes[pos + 1]:X2}{bytes[pos + 2]:X2}";
                pos += 3;
            }

            byte keyCount = bytes[pos++];
            if (pos + keyCount * 2 > bytes.Length) break;
            var keys = new int[keyCount];
            for (int i = 0; i < keyCount; i++)
            {
                keys[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos, 2));
                pos += 2;
            }

            if (!CodeToType.TryGetValue(typeCode, out string type)) continue;
            if (keys is [AllLightsKey]) keys = [];
            bool boost = type == "screen" && speed == 3;
            bool random = colourMode == 1;
            effects.Add(Normalize(new SpectrumEffect(type, speed <= 3 ? speed : 0, ByteToDirection(direction), ByteToTurn(turn), colours, random, boost, keys)));
        }

        return (profile, [.. effects]);
    }

    public static string Revision(SpectrumEffect[] effects)
    {
        var sb = new StringBuilder();
        foreach (var raw in effects)
        {
            var e = Normalize(raw);
            sb.Append(e.Type).Append('|').Append(e.Speed).Append('|').Append(e.Direction).Append('|').Append(e.Turn)
                .Append('|').Append(string.Join(",", e.Colours)).Append('|').Append(e.Random).Append('|').Append(e.Boost)
                .Append('|').Append(string.Join(",", e.Keys)).Append(';');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..8].ToLowerInvariant();
    }

    /// Names of effects in sent that did not come back matching in readBack.
    public static string[] Mismatched(SpectrumEffect[] sent, SpectrumEffect[] readBack, bool isOneZone)
    {
        var failed = new List<string>();
        for (int i = 0; i < sent.Length; i++)
        {
            var s = Normalize(sent[i]);
            if (i >= readBack.Length || !Same(s, Normalize(readBack[i]), isOneZone))
                failed.Add(DisplayName(s.Type));
        }
        return [.. failed.Distinct()];
    }

    private static bool Same(SpectrumEffect a, SpectrumEffect b, bool isOneZone) =>
        a.Type == b.Type
        && a.Speed == b.Speed
        && (isOneZone || a.Direction == b.Direction)
        && a.Turn == b.Turn
        && a.Random == b.Random
        && a.Boost == b.Boost
        && a.Colours.SequenceEqual(b.Colours)
        && (isOneZone || a.Keys.SequenceEqual(b.Keys));

    public static object ToJson(SpectrumEffect e) => new
    {
        type = e.Type, speed = e.Speed, direction = e.Direction, turn = e.Turn,
        colours = e.Colours, random = e.Random, boost = e.Boost, keys = e.Keys,
    };

    private static byte DirectionToByte(string d) => d switch { "up" => 1, "down" => 2, "left" => 3, "right" => 4, _ => 0 };
    private static string ByteToDirection(byte b) => b switch { 1 => "up", 2 => "down", 3 => "left", 4 => "right", _ => "none" };
    private static byte TurnToByte(string t) => t switch { "clockwise" => 1, "counterclockwise" => 2, _ => 0 };
    private static string ByteToTurn(byte b) => b switch { 1 => "clockwise", 2 => "counterclockwise", _ => "none" };
}
