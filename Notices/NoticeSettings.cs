// KEY-04 (docs/TOOLKIT.md): notices.json settings for on-screen notices. Read whole and written atomically, keeping a
// damaged file beside it. Ported from Lenovo Legion Toolkit
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b): Lib/Settings/ApplicationSettings.cs.
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileExplorer.Notices;

internal enum NoticePosition
{
    TopLeft, TopCenter, TopRight,
    CenterLeft, Center, CenterRight,
    BottomLeft, BottomCenter, BottomRight,
}

internal enum NoticeDisplay
{
    Primary,
    Pointer,
    All,
}

internal sealed record NoticeData(
    bool On = false,
    NoticePosition Position = NoticePosition.BottomCenter,
    int DurationSeconds = 2,
    NoticeDisplay Display = NoticeDisplay.Primary,
    bool ShowOverFullscreen = false,
    Dictionary<string, bool> Kinds = null)
{
    internal bool IsKindEnabled(string kind) =>
        Kinds == null || !Kinds.TryGetValue(kind, out bool enabled) || enabled;
}

internal static class NoticeSettings
{
    internal static readonly (string Id, string Label)[] AllKinds =
    [
        ("caps_lock", "Caps Lock"),
        ("num_lock", "Num Lock"),
        ("fn_lock", "Fn lock"),
        ("microphone", "Microphone"),
        ("camera", "Camera"),
        ("touchpad", "Touchpad"),
        ("airplane_mode", "Airplane mode"),
        ("keyboard_light", "Keyboard light"),
        ("power_mode", "Power mode"),
        ("power_adapter", "Power adapter"),
        ("refresh_rate", "Refresh rate"),
        ("automations", "Automations"),
        ("special_keys", "Special keys"),
    ];

    static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    internal static string FilePath => Path.Combine(Settings.Dir, "notices.json");

    internal static NoticeData Read(out string damaged)
    {
        damaged = null;
        string text;
        try { text = File.ReadAllText(FilePath); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(); }
        try
        {
            var data = JsonSerializer.Deserialize<NoticeData>(text, Format);
            if (data != null)
                return data with { DurationSeconds = Math.Clamp(data.DurationSeconds, 1, 10) };
        }
        catch (JsonException) { }
        damaged = FilePath + ".damaged";
        if (File.GetLastWriteTimeUtc(damaged) != File.GetLastWriteTimeUtc(FilePath))
            File.Copy(FilePath, damaged, overwrite: true);
        return new();
    }

    internal static NoticeData Read() => Read(out _);

    internal static void Write(NoticeData data)
    {
        Directory.CreateDirectory(Settings.Dir);
        string partial = FilePath + ".new";
        File.WriteAllText(partial, JsonSerializer.Serialize(data with { DurationSeconds = Math.Clamp(data.DurationSeconds, 1, 10) }, Format));
        File.Move(partial, FilePath, overwrite: true);
    }
}
