// AMB-29 (docs/AMBILIGHT.md): the engine's shortcuts as text, as native/pathweft-lights/src/shortcuts.rs reads them. LightBulb's older
// form, an object with the numbers of its keys, is shown as the same text.
using System.Text.Json.Nodes;
using System.Windows.Input;

namespace FileExplorer.Ambient;

internal static class AmbientShortcut
{
    /// Avalonia's PhysicalKey numbers, which LightBulb stores.
    static string Older(long key) => key switch
    {
        >= 6 and <= 15 => ((char)('0' + key - 6)).ToString(), >= 20 and <= 45 => ((char)('A' + key - 20)).ToString(), >= 107 and <= 130 => "F" + (key - 106),
        63 => "Space", 80 => "Down", 81 => "Left", 82 => "Right", 83 => "Up", _ => null,
    };

    /// The names it has for them in a text, like KeyB.
    static string Named(string name)
    {
        foreach (string before in new[] { "Key", "Digit", "Arrow" }) if (name.StartsWith(before, StringComparison.Ordinal)) name = name[before.Length..];
        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0])) return name.ToUpperInvariant();
        if (name is "Space" or "Up" or "Down" or "Left" or "Right") return name;
        return name.StartsWith('F') && int.TryParse(name.AsSpan(1), System.Globalization.NumberStyles.None, null, out int f) && f is >= 1 and <= 24 ? "F" + f : null;
    }

    static string KeyOf(JsonNode of) => of.Text("Key") is { } name ? Named(name) : Older(of.Whole("Key", 0));

    /// It is stored, with a key that is none here.
    internal static bool IsUnread(JsonNode of) => of is JsonObject && KeyOf(of) == null && of.At("Key") is JsonValue key && key.ToJsonString() != "0";

    internal static string Text(JsonNode of)
    {
        if (of is JsonValue v && v.TryGetValue(out string text)) return text.Replace("Meta+", "Win+");
        if (KeyOf(of) is not { } key) return "";
        long held = of.Whole("Modifiers", 0);
        if (of.Text("Modifiers") is { } names)
            held = names.Split([',', ' ', '|'], StringSplitOptions.RemoveEmptyEntries).Aggregate(0L, (all, one) => all | one.ToLowerInvariant() switch { "alt" => 1L, "ctrl" or "control" => 2L, "shift" => 4L, "win" or "meta" => 8L, _ => 0L });
        return Join((held & 2) != 0, (held & 1) != 0, (held & 4) != 0, (held & 8) != 0, key);
    }

    /// As the light program stores it. OpenRGB's calls the Windows key Meta, and an empty text is no shortcut there.
    internal static string Write(string text, bool openRgb) => openRgb ? text.Replace("Win+", "Meta+") : text.Length == 0 ? null : text;

    /// Which shortcuts Windows did not give, with their names here in place of the settings' own.
    internal static string Refused(string error, (string Key, string Label)[] names)
    {
        if (string.IsNullOrEmpty(error)) return "";
        foreach (var (key, label) in names) error = error.Replace(key, "\u201C" + label + "\u201D");
        return AmbientClient.Sentence(error);
    }

    /// Null: a key the engine does not take.
    internal static string Text(ModifierKeys held, int key)
    {
        string name = key switch
        {
            >= '0' and <= '9' or >= 'A' and <= 'Z' => ((char)key).ToString(), >= 0x70 and <= 0x87 => "F" + (key - 0x6F),
            0x20 => "Space", 0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down", _ => null,
        };
        return name == null ? null : Join(held.HasFlag(ModifierKeys.Control), held.HasFlag(ModifierKeys.Alt), held.HasFlag(ModifierKeys.Shift), held.HasFlag(ModifierKeys.Windows), name);
    }

    /// A typed shortcut like ctrl+alt+f5 as it is stored; null: it is none.
    internal static string Typed(string text)
    {
        string[] parts = [.. text.Split('+').Select(p => p.Trim().ToLowerInvariant())];
        if (parts[^1].Length == 0 || parts[..^1].Any(p => p is not ("ctrl" or "control" or "alt" or "shift" or "win" or "windows" or "meta"))) return null;
        bool Held(params string[] names) => parts[..^1].Any(names.Contains);
        return Named(char.ToUpperInvariant(parts[^1][0]) + parts[^1][1..]) is { } key ? Join(Held("ctrl", "control"), Held("alt"), Held("shift"), Held("win", "windows", "meta"), key) : null;
    }

    static string Join(bool control, bool alt, bool shift, bool win, string key) => (control ? "Ctrl+" : "") + (alt ? "Alt+" : "") + (shift ? "Shift+" : "") + (win ? "Win+" : "") + key;
}
