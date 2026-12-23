// KEY-02 (docs/TOOLKIT.md): macros.json storage, read whole and written atomically, keeping a damaged file beside it.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// LenovoLegionToolkit.Lib.Macro/Utils/MacroSettings.cs.
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileExplorer.Macros;

internal static class MacroStore
{
    static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    internal static string FilePath => Path.Combine(Settings.Dir, "macros.json");

    internal static MacroData Read(out string damaged)
    {
        damaged = null;
        string text;
        try { text = File.ReadAllText(FilePath); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(false, []); }
        try
        {
            var data = JsonSerializer.Deserialize<MacroData>(text, Format);
            if (data?.Sequences != null && data.Sequences.All(s => s is { Digit: >= 0 and <= 9, Steps: not null }))
                return data;
        }
        catch (JsonException) { }
        damaged = FilePath + ".damaged";
        if (File.GetLastWriteTimeUtc(damaged) != File.GetLastWriteTimeUtc(FilePath))
            File.Copy(FilePath, damaged, overwrite: true);
        return new(false, []);
    }

    internal static MacroData Read() => Read(out _);

    internal static void Write(MacroData data)
    {
        Directory.CreateDirectory(Settings.Dir);
        string partial = FilePath + ".new";
        File.WriteAllText(partial, JsonSerializer.Serialize(data, Format));
        File.Move(partial, FilePath, overwrite: true);
    }

    internal static MacroSequence ForDigit(MacroData data, int digit) =>
        data.Sequences.FirstOrDefault(s => s.Digit == digit) ?? new MacroSequence(digit, []);

    internal static MacroData WithSequence(MacroData data, MacroSequence seq)
    {
        var list = data.Sequences.Where(s => s.Digit != seq.Digit).ToList();
        if (seq.Steps.Length > 0) list.Add(seq);
        list.Sort((a, b) => a.Digit.CompareTo(b.Digit));
        return data with { Sequences = [.. list] };
    }
}
