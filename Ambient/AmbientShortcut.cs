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

    internal static string Text(JsonNode of)
    {
        if (of is JsonValue v && v.TryGetValue(out string text)) return text.Replace("Meta+", "Win+");
        if (Older(of.Whole("Key", 0)) is not { } key) return "";
        long held = of.Whole("Modifiers", 0);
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

    /// Null: no shortcut yet, or a key the engine does not take. A letter, a digit or an arrow alone would be lost for typing; the
    /// function keys from F13 on have no other use.
    internal static string Text(ModifierKeys held, int key)
    {
        string name = key switch
        {
            >= '0' and <= '9' or >= 'A' and <= 'Z' => ((char)key).ToString(), >= 0x70 and <= 0x87 => "F" + (key - 0x6F),
            0x20 => "Space", 0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down", _ => null,
        };
        bool strong = (held & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;
        bool function = key is >= 0x70 and <= 0x87, arrow = key is >= 0x25 and <= 0x28;
        strong |= held.HasFlag(ModifierKeys.Shift) && (function || arrow) || key is >= 0x7C and <= 0x87;
        return name == null || !strong ? null : Join(held.HasFlag(ModifierKeys.Control), held.HasFlag(ModifierKeys.Alt), held.HasFlag(ModifierKeys.Shift), held.HasFlag(ModifierKeys.Windows), name);
    }

    static string Join(bool control, bool alt, bool shift, bool win, string key) => (control ? "Ctrl+" : "") + (alt ? "Alt+" : "") + (shift ? "Shift+" : "") + (win ? "Win+" : "") + key;
}
