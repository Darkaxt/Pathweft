// KEY-02 (docs/TOOLKIT.md): macros.json storage, read whole and written atomically, keeping a damaged file beside it
// and retaining the last good values on IOException or UnauthorizedAccessException.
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

    static readonly object CacheSync = new();
    static MacroData lastGood = new(false, []);

    internal static string FilePath => Path.Combine(Settings.Dir, "macros.json");
    internal static string RecordingLockPath => Path.Combine(Settings.Dir, "macros-recording.lock");

    internal static MacroData Read(out string damaged)
    {
        damaged = null;
        string text;
        try { text = File.ReadAllText(FilePath); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            var empty = new MacroData(false, []);
            lock (CacheSync) lastGood = empty;
            return empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (CacheSync) return lastGood;
        }
        try
        {
            var data = JsonSerializer.Deserialize<MacroData>(text, Format);
            if (data?.Sequences != null && data.Sequences.All(s => s is { Digit: >= 0 and <= 9, Steps: not null }))
            {
                lock (CacheSync) lastGood = data;
                return data;
            }
        }
        catch (JsonException) { }
        damaged = FilePath + ".damaged";
        try
        {
            if (File.GetLastWriteTimeUtc(damaged) != File.GetLastWriteTimeUtc(FilePath))
                File.Copy(FilePath, damaged, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new(false, []);
    }

    internal static MacroData Read() => Read(out _);

    internal static void Write(MacroData data)
    {
        Directory.CreateDirectory(Settings.Dir);
        string partial = FilePath + ".new";
        File.WriteAllText(partial, JsonSerializer.Serialize(data, Format));
        File.Move(partial, FilePath, overwrite: true);
        lock (CacheSync) lastGood = data;
    }

    internal static MacroSequence ForDigit(MacroData data, int digit) =>
        data.Sequences.FirstOrDefault(s => s.Digit == digit) ?? new MacroSequence(digit, []);

    internal static MacroData WithSequence(MacroData data, MacroSequence seq)
    {
        var clamped = seq with
        {
            Repeat = Math.Clamp(seq.Repeat, 1, 10),
            Steps = seq.Steps.Take(MacroStep.MaxSteps).Select(s => s with { DelayMs = Math.Clamp(s.DelayMs, 0, MacroStep.MaxDelayMs) }).ToArray(),
        };
        var list = data.Sequences.Where(s => s.Digit != clamped.Digit).ToList();
        // Options chosen before the recording are kept.
        if (clamped.Steps.Length > 0 || clamped.Repeat != 1 || clamped.IgnoreDelays || !clamped.BreakOnKey) list.Add(clamped);
        list.Sort((a, b) => a.Digit.CompareTo(b.Digit));
        return data with { Sequences = [.. list] };
    }
}
