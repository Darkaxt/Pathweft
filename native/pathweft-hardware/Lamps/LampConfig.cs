// LN-16 (docs/LENOVO.md): persisted Dynamic Lighting settings (lamps.json) and import of Lenovo Legion Toolkit's
// LampArraySettings files.
// after Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// Settings/LampArraySettings.cs, Pages/LampArrayRGBKeyboardPage.xaml.cs.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pathweft.Hardware.Lamps;

internal sealed class LampEffectSpec
{
    public string Type { get; set; } = "static";
    public string[] Colours { get; set; } = ["FFFFFF"];
    public string Direction { get; set; }
    public int[] Lamps { get; set; }

    public LampEffectSpec Normalize(bool allowLamps)
    {
        string type = LampEffects.Types.Contains(Type) ? Type : "static";
        var colours = (Colours ?? [])
            .Select(c => LampEffects.ToHex(LampEffects.ParseHex(c, new(255, 255, 255))))
            .Take(16)
            .ToArray();
        if (colours.Length == 0 && type is "static" or "breathing" or "meteor" or "ripple" or "sparkle" or "custom")
            colours = ["FFFFFF"];
        else if (colours.Length < 2 && type is "wave" or "gradient")
            colours = colours.Length == 1 ? [colours[0], "0080FF"] : ["FFFFFF", "0080FF"];
        string dir = Direction is "left" or "right" or "up" or "down" ? Direction : null;
        int[] lamps = allowLamps ? (Lamps ?? []).Where(n => n >= 0).Distinct().OrderBy(n => n).ToArray() : null;
        return new() { Type = type, Colours = colours, Direction = dir, Lamps = lamps };
    }
}

internal sealed class LampDeviceConfig
{
    public bool On { get; set; }
    public List<LampEffectSpec> Effects { get; set; } = [];
    public LampEffectSpec Rest { get; set; } = new() { Type = "static", Colours = ["FFFFFF"] };

    public LampDeviceConfig Normalize()
    {
        Effects = (Effects ?? []).Where(e => e != null).Select(e => e.Normalize(allowLamps: true)).Where(e => e.Lamps is { Length: > 0 }).Take(64).ToList();
        Rest = (Rest ?? new()).Normalize(allowLamps: false);
        return this;
    }
}

internal sealed class LampConfig
{
    public int Brightness { get; set; } = 100;
    public int Speed { get; set; } = 100;
    public bool Smooth { get; set; } = true;
    public Dictionary<string, LampDeviceConfig> Devices { get; set; } = new(StringComparer.Ordinal);

    public LampConfig Normalize()
    {
        Brightness = Math.Clamp(Brightness, 0, 100);
        Speed = Math.Clamp(Speed, 10, 500);
        var clean = new Dictionary<string, LampDeviceConfig>(StringComparer.Ordinal);
        if (Devices != null)
            foreach (var (key, value) in Devices)
                if (!string.IsNullOrWhiteSpace(key) && value != null)
                    clean[key] = value.Normalize();
        Devices = clean;
        return this;
    }

    public static string DeviceKey(ushort vendorId, ushort productId, int ordinal)
        => $"{vendorId:X4}:{productId:X4}:{ordinal}";

    /// Stable public id derived from the config key, never exposing the HID device path or VID/PID directly.
    public static string DeviceId(string key)
        => "lamp-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("pathweft-lamp|" + key)))[..12].ToLowerInvariant();

    public LampDeviceConfig ForDevice(string key)
    {
        if (!Devices.TryGetValue(key, out var cfg))
            Devices[key] = cfg = new LampDeviceConfig().Normalize();
        return cfg;
    }

    /// A damaged file is kept beside the settings as lamps.json.bad and defaults apply; everything stays off.
    public static LampConfig Load(string path, ServiceLog log)
    {
        try
        {
            if (!File.Exists(path)) return new LampConfig().Normalize();
            return (JsonSerializer.Deserialize<LampConfig>(File.ReadAllText(path), Protocol.Json) ?? new()).Normalize();
        }
        catch (JsonException)
        {
            log.Write("Lamps: the saved settings are damaged; they are kept as lamps.json.bad and the defaults apply.");
            try { FileReplace.Move(path, path + ".bad"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write("Lamps: reading the settings failed: " + ex.Message);
        }
        return new LampConfig().Normalize();
    }

    public void Save(string path)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, Protocol.Json));
        FileReplace.Move(path + ".tmp", path);
    }

    internal sealed record ImportResult(int? Brightness, int? Speed, bool? Smooth, List<LampEffectSpec> Effects, LampEffectSpec Rest, List<string> LeftOut);

    /// Imports either Pathweft's own export JSON or Lenovo Legion Toolkit's LampArraySettings (keyboard devices only).
    public static ImportResult Import(string text, string deviceKind)
    {
        JsonObject root;
        try { root = JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { throw new RequestException("The lighting file is not valid JSON."); }
        if (root == null) throw new RequestException("The lighting file is not a JSON object.");

        if (root.ContainsKey("DefaultEffect") || root.ContainsKey("PerLampEffects"))
        {
            if (deviceKind != "keyboard")
                throw new RequestException("Lenovo Legion Toolkit lighting files can only be imported to a keyboard device.");
            return FromToolkit(root);
        }

        return FromPathweftExport(root);
    }

    private static ImportResult FromPathweftExport(JsonObject root)
    {
        var leftOut = new List<string>();
        int? brightness = root["brightness"] is JsonValue b && b.TryGetValue(out int bv) ? Math.Clamp(bv, 0, 100) : null;
        int? speed = root["speed"] is JsonValue s && s.TryGetValue(out int sv) ? Math.Clamp(sv, 10, 500) : null;
        bool? smooth = root["smooth"] is JsonValue sm && sm.TryGetValue(out bool smv) ? smv : null;

        var effects = new List<LampEffectSpec>();
        if (root["effects"] is JsonArray arr)
        {
            foreach (var item in arr.OfType<JsonObject>())
            {
                var spec = ParseSpec(item, allowLamps: true, leftOut);
                if (spec != null && spec.Lamps is { Length: > 0 }) effects.Add(spec);
            }
        }
        var rest = root["rest"] is JsonObject ro ? ParseSpec(ro, allowLamps: false, leftOut) ?? new LampEffectSpec().Normalize(false) : new LampEffectSpec().Normalize(false);
        return new(brightness, speed, smooth, effects, rest, leftOut);
    }

    private static LampEffectSpec ParseSpec(JsonObject obj, bool allowLamps, List<string> leftOut)
    {
        string type = (string)obj["type"];
        if (string.IsNullOrWhiteSpace(type) || !LampEffects.Types.Contains(type))
        {
            if (!string.IsNullOrWhiteSpace(type)) leftOut.Add($"effect '{type}'");
            return null;
        }
        var colours = obj["colours"] is JsonArray ca
            ? ca.Select(v => (string)v).Where(v => !string.IsNullOrWhiteSpace(v)).ToArray()
            : [];
        string dir = (string)obj["direction"];
        int[] lamps = allowLamps && obj["lamps"] is JsonArray la
            ? la.Select(v => v is JsonValue jv && jv.TryGetValue(out int n) ? n : -1).Where(n => n >= 0).ToArray()
            : null;
        return new LampEffectSpec { Type = type, Colours = colours, Direction = dir, Lamps = lamps }.Normalize(allowLamps);
    }

    private static ImportResult FromToolkit(JsonObject root)
    {
        var leftOut = new List<string>();
        int? brightness = root["Brightness"] is JsonValue b && b.TryGetValue(out double bd) ? Math.Clamp((int)Math.Round(bd * 100), 0, 100) : null;
        int? speed = root["Speed"] is JsonValue s && s.TryGetValue(out double sd) ? Math.Clamp((int)Math.Round(sd * 100), 10, 500) : null;
        bool? smooth = root["SmoothTransition"] is JsonValue sm && sm.TryGetValue(out bool smv) ? smv : null;

        var rest = root["DefaultEffect"] is JsonObject def
            ? MapToolkitEffect(def, leftOut) ?? new LampEffectSpec().Normalize(false)
            : new LampEffectSpec().Normalize(false);

        var grouped = new Dictionary<string, (LampEffectSpec Spec, List<int> Lamps)>(StringComparer.Ordinal);
        if (root["PerLampEffects"] is JsonObject perLamp)
        {
            foreach (var (key, node) in perLamp)
            {
                if (!int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lampIdx) || lampIdx < 0) continue;
                if (node is not JsonObject effObj) continue;
                var spec = MapToolkitEffect(effObj, leftOut);
                if (spec == null) continue;
                string sig = $"{spec.Type}|{spec.Direction}|{string.Join(",", spec.Colours ?? [])}";
                if (!grouped.TryGetValue(sig, out var entry))
                    grouped[sig] = entry = (spec, []);
                entry.Lamps.Add(lampIdx);
            }
        }

        var effects = grouped.Values.Select(g => new LampEffectSpec
        {
            Type = g.Spec.Type,
            Colours = g.Spec.Colours,
            Direction = g.Spec.Direction,
            Lamps = g.Lamps.Distinct().OrderBy(n => n).ToArray(),
        }.Normalize(true)).ToList();

        return new(brightness, speed, smooth, effects, rest, leftOut.Distinct().ToList());
    }

    private static LampEffectSpec MapToolkitEffect(JsonObject obj, List<string> leftOut)
    {
        string rawType = obj["EffectType"]?.ToString()?.Trim();
        string type = rawType switch
        {
            "0" or "Static" => "static",
            "1" or "Breathe" or "Breathing" => "breathing",
            "2" or "Wave" => "wave",
            "3" or "Rainbow" => "rainbow",
            "4" or "Meteor" => "meteor",
            "5" or "Ripple" => "ripple",
            "6" or "Sparkle" => "sparkle",
            "7" or "Gradient" => "gradient",
            "8" or "CustomPattern" or "Custom" => "custom",
            "9" or "AuroraSync" or "Screen" => "screen",
            "10" or "RainbowWave" => "rainbow_wave",
            "11" or "SpiralRainbow" => "spiral_rainbow",
            _ => null,
        };
        if (type == null)
        {
            if (!string.IsNullOrWhiteSpace(rawType)) leftOut.Add($"toolkit effect '{rawType}'");
            return null;
        }
        var colours = new List<string>();
        string direction = null;
        if (obj["Parameters"] is JsonObject p)
        {
            if (TryToolkitColour(p["Color"], out string c)) colours.Add(c);
            if (TryToolkitColour(p["Color1"], out string c1)) colours.Add(c1);
            if (TryToolkitColour(p["Color2"], out string c2)) colours.Add(c2);
            if (p["Colors"] is JsonArray ca)
                foreach (var item in ca)
                    if (TryToolkitColour(item, out string ci)) colours.Add(ci);
            if (p["Direction"] is { } dirNode)
            {
                direction = dirNode.ToString() switch
                {
                    "0" or "LeftToRight" => "left",
                    "1" or "RightToLeft" => "right",
                    "2" or "TopToBottom" => "down",
                    "3" or "BottomToTop" => "up",
                    _ => null,
                };
            }
            foreach (var (k, _) in p)
                if (k is not ("Color" or "Color1" or "Color2" or "Colors" or "Direction"))
                    leftOut.Add($"parameter '{k}'");
        }
        return new LampEffectSpec { Type = type, Colours = colours.ToArray(), Direction = direction }.Normalize(false);
    }

    private static bool TryToolkitColour(JsonNode node, out string hex)
    {
        hex = null;
        if (node == null) return false;
        if (node is JsonValue v && v.TryGetValue(out string s))
        {
            s = s.Trim().TrimStart('#');
            if (s.Length == 8) s = s[2..]; // AARRGGBB -> RRGGBB
            if (s.Length == 6 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            {
                hex = s.ToUpperInvariant();
                return true;
            }
        }
        if (node is JsonObject o && o["R"] is JsonValue rv && o["G"] is JsonValue gv && o["B"] is JsonValue bv
            && rv.TryGetValue(out int r) && gv.TryGetValue(out int g) && bv.TryGetValue(out int b))
        {
            hex = $"{Math.Clamp(r, 0, 255):X2}{Math.Clamp(g, 0, 255):X2}{Math.Clamp(b, 0, 255):X2}";
            return true;
        }
        return false;
    }
}
