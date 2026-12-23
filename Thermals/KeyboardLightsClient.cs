// LN-12, LN-14 (docs/LENOVO.md), after Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// LenovoLegionToolkit.WPF/Windows/KeyboardBacklight/Spectrum/SpectrumKeyboardBacklightEditEffectWindow.xaml.cs.
using System.Text.Json;
using System.Windows.Media;

namespace FileExplorer.Thermals;

internal sealed record KeyboardLightMap(string Layout, string Keys, int[][] Grid, int[] Extra, string[] Types)
{
    internal HashSet<int> AllCodes()
    {
        var set = new HashSet<int>();
        if (Grid != null) foreach (var row in Grid) if (row != null) foreach (int c in row) if (c > 0) set.Add(c);
        if (Extra != null) foreach (int c in Extra) if (c > 0) set.Add(c);
        return set;
    }
}

internal sealed record KeyboardLightEffect(string Type, int Speed, string Direction, string Turn, string[] Colours, bool Random, bool Boost, int[] Keys);

internal sealed record KeyboardLightProfile(int Profile, KeyboardLightEffect[] Effects, string Revision);

/// Client for the per-key keyboard lighting pipe operations (laptop_lights, laptop_set) and its effect catalog.
internal static class KeyboardLightsClient
{
    static readonly (string Id, string Name)[] WaveDirs =
        [("up", "Bottom to top"), ("down", "Top to bottom"), ("left", "Right to left"), ("right", "Left to right")];
    static readonly (string Id, string Name)[] TurnDirs =
        [("clockwise", "Clockwise"), ("counterclockwise", "Counter-clockwise")];

    /// All per-key keyboard effect types in the toolkit's order (SpectrumKeyboardBacklightEditEffectWindow.RefreshVisibility).
    internal static readonly LightEffectKind[] AllKinds =
    [
        new("always", "Always", LightColours.One, Random: true),
        new("spiral_rainbow", "Spiral rainbow", LightColours.None, Speed: true, Directions: TurnDirs),
        new("rainbow_wave", "Rainbow wave", LightColours.None, Speed: true, Directions: WaveDirs),
        new("colour_change", "Colour change", LightColours.Several, Speed: true, Random: true),
        new("colour_wave", "Colour wave", LightColours.Several, Speed: true, Directions: WaveDirs, Random: true),
        new("colour_pulse", "Colour pulse", LightColours.Several, Speed: true, Random: true),
        new("smooth", "Smooth", LightColours.Several, Speed: true, Random: true),
        new("raining", "Raining", LightColours.Several, Speed: true, Random: true),
        new("ripples", "Ripples", LightColours.Several, Speed: true, Random: true, Whole: true),
        new("lightning", "Lightning", LightColours.Several, Speed: true, Random: true, Whole: true),
        new("audio_bounce", "Audio bounce", LightColours.None, Whole: true),
        new("audio_ripple", "Audio ripple", LightColours.None, Whole: true),
        new("screen", "Screen colours", LightColours.None, Whole: true, Boost: true),
        new("chase", "Chase", LightColours.Several, Speed: true, Random: true),
        new("breathing", "Breathing", LightColours.Several, Speed: true, Random: true),
        new("wave", "Wave", LightColours.None, Speed: true),
    ];

    internal static LightEffectKind KindOf(string id) => AllKinds.FirstOrDefault(k => k.Id == id);
    internal static LightEffectKind[] AllowedKinds(string[] types) =>
        types is { Length: > 0 } ? AllKinds.Where(k => types.Contains(k.Id)).ToArray() : AllKinds;

    internal static bool IsAllLights(string type) => type is "audio_bounce" or "audio_ripple" or "screen";
    internal static bool IsWholeKeyboard(string type) => type is "ripples" or "lightning";

#if DEBUG
    internal static Func<string, object, CancellationToken, Task<JsonElement?>> RequestForVerification;
#endif

    static Task<JsonElement?> RequestAsync(string op, object fields, CancellationToken cancel)
    {
#if DEBUG
        if (RequestForVerification != null) return RequestForVerification(op, fields, cancel);
#endif
        return LaptopClient.Pipe.RequestAsync(op, fields, cancel);
    }

    internal static async Task<KeyboardLightMap> MapAsync(CancellationToken cancel)
    {
        if (await RequestAsync("laptop_lights", new { get = "map" }, cancel).ConfigureAwait(false) is not { } r) return null;
        if (!Flag(r, "ok")) return null;
        var grid = List(r, "grid").Select(row => row.ValueKind == JsonValueKind.Array
            ? row.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out _)).Select(v => v.GetInt32()).ToArray()
            : []).ToArray();
        return new(Text(r, "layout") ?? "keyboard", Text(r, "keys") ?? "ansi", grid, Numbers(r, "extra"), Texts(r, "types"));
    }

    internal static async Task<KeyboardLightProfile> ProfileAsync(int profile, CancellationToken cancel)
    {
        if (await RequestAsync("laptop_lights", new { get = "profile", profile }, cancel).ConfigureAwait(false) is not { } r) return null;
        if (!Flag(r, "ok")) return null;
        var effects = List(r, "effects").Select(ParseEffect).Where(e => e != null).ToArray();
        return new(Int(r, "profile", profile), effects, Text(r, "revision"));
    }

    internal static async Task<Dictionary<int, Color>> StateAsync(CancellationToken cancel)
    {
        if (await RequestAsync("laptop_lights", new { get = "state" }, cancel).ConfigureAwait(false) is not { } r) return null;
        if (!Flag(r, "ok")) return null;
        var map = new Dictionary<int, Color>();
        foreach (var pair in List(r, "colours"))
        {
            if (pair.ValueKind != JsonValueKind.Array || pair.GetArrayLength() < 2) continue;
            if (!pair[0].TryGetInt32(out int code)) continue;
            if (pair[1].ValueKind == JsonValueKind.Number && pair[1].TryGetInt32(out int rgb))
                map[code] = Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
            else if (pair[1].ValueKind == JsonValueKind.String && pair[1].GetString() is { } hex)
                map[code] = LightStripPreview.Hex(hex);
        }
        return map;
    }

    internal static async Task<LaptopAnswer> WriteProfileAsync(int profile, KeyboardLightEffect[] effects, string revision, CancellationToken cancel) =>
        LaptopAnswer.Parse(await RequestAsync("laptop_set", new { keyboard = WriteFields(profile, effects, revision) }, cancel).ConfigureAwait(false));

    /// The request's keyboard part; revision null: whatever the profile holds now is replaced.
    internal static object WriteFields(int profile, KeyboardLightEffect[] effects, string revision)
    {
        var list = effects.Select(e => new
        {
            type = e.Type,
            speed = e.Speed,
            direction = e.Direction ?? "none",
            turn = e.Turn ?? "none",
            colours = e.Colours ?? [],
            random = e.Random,
            boost = e.Boost,
            keys = e.Keys ?? [],
        }).ToArray();
        return new { write_profile = new { profile, effects = list, revision } };
    }

    internal static async Task<LaptopAnswer> SetKeyboardAsync(object keyboardFields, CancellationToken cancel) =>
        LaptopAnswer.Parse(await RequestAsync("laptop_set", new { keyboard = keyboardFields }, cancel).ConfigureAwait(false));

    /// The profile and level now, read from the keyboard, so a change made with its own keys shows.
    internal static async Task<(int Profile, int Brightness)?> ActiveAsync(CancellationToken cancel) =>
        await RequestAsync("laptop_lights", new { get = "active" }, cancel).ConfigureAwait(false) is { } r ? (Int(r, "profile", 0), Int(r, "brightness", 0)) : null;

    static KeyboardLightEffect ParseEffect(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        string type = Text(e, "type");
        if (string.IsNullOrEmpty(type)) return null;
        return new(type, Int(e, "speed", 0), Text(e, "direction") ?? "none", Text(e, "turn") ?? "none",
            Texts(e, "colours"), Flag(e, "random"), Flag(e, "boost"), Numbers(e, "keys"));
    }

    static bool Flag(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static int Int(JsonElement e, string name, int fallback) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : fallback;
    static JsonElement[] List(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray()] : [];
    static string[] Texts(JsonElement e, string name) => List(e, name).Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()).ToArray();
    static int[] Numbers(JsonElement e, string name) => List(e, name).Where(v => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out _)).Select(v => v.GetInt32()).ToArray();
}
