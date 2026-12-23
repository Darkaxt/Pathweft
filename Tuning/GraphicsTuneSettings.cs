// TUNE-04, TUNE-05 (docs/TUNING.md): graphics-tune.json, written by Pathweft's helper only, and graphics-tune-ask.json, what the window asks of it.
// Ported from Lenovo Legion Toolkit GPUOverclockSettings.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileExplorer.Tuning;

/// Kept is set again at sign-in while Enabled. ActiveSinceUtcTicks is on disk before a value reaches the card: a card that freezes at once
/// must leave a trace. Owed: the card has yet to be brought to what is wanted (Kept while Enabled, else its own values).
internal sealed record GraphicsTuneState(
    bool Enabled = false,
    GraphicsTune Kept = null,
    GraphicsTune Trial = null,
    long TrialEndsUtcTicks = 0,
    long ActiveSinceUtcTicks = 0,
    GraphicsTune Applied = null,
    bool Owed = false,
    string Note = null)
{
    internal bool NeedsHelper => Enabled || Trial != null || Owed;
}

internal sealed record GraphicsTuneAsk(string Command, GraphicsTune Tune = null, long AskedUtcTicks = 0)
{
    /// Nobody watches a trial asked for a minute ago; taking values back is never too late.
    internal bool TooLate(DateTime utcNow) => Command is "try" or "keep" && Math.Abs(utcNow.Ticks - AskedUtcTicks) > TimeSpan.TicksPerMinute;
}

internal interface IGraphicsTuneStore
{
    GraphicsTuneState Read();
    void Write(GraphicsTuneState state);
}

internal sealed class GraphicsTuneSettings : IGraphicsTuneStore
{
    static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    static readonly object Sync = new();
    static GraphicsTuneState lastGood = new();

    internal static string FilePath => Path.Combine(Settings.Dir, "graphics-tune.json");
    internal static string AskPath => Path.Combine(Settings.Dir, "graphics-tune-ask.json");
    internal static readonly GraphicsTuneSettings Default = new();

    public GraphicsTuneState Read()
    {
        try
        {
            var state = JsonSerializer.Deserialize<GraphicsTuneState>(File.ReadAllText(FilePath), Format) ?? new();
            lock (Sync) return lastGood = state;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { lock (Sync) return lastGood = new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lock (Sync) return lastGood; }
        catch (JsonException) { return new(); } // unreadable: nothing is applied from it
    }

    public void Write(GraphicsTuneState state)
    {
        Save(FilePath, state);
        lock (Sync) lastGood = state;
    }

    internal static void Ask(GraphicsTuneAsk ask) => Save(AskPath, ask with { AskedUtcTicks = DateTime.UtcNow.Ticks });

    internal static bool Asked => File.Exists(AskPath);

    /// The waiting request, once.
    internal static GraphicsTuneAsk TakeAsk()
    {
        try
        {
            string taken = AskPath + ".taken"; // moved first: a request written meanwhile is the next one
            File.Move(AskPath, taken, overwrite: true);
            string text = File.ReadAllText(taken);
            File.Delete(taken);
            var ask = JsonSerializer.Deserialize<GraphicsTuneAsk>(text, Format);
            return ask?.TooLate(DateTime.UtcNow) == true ? null : ask;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    static void Save<T>(string path, T data)
    {
        Directory.CreateDirectory(Settings.Dir);
        string partial = path + ".new";
        using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write))
        {
            JsonSerializer.Serialize(file, data, Format);
            file.Flush(flushToDisk: true); // it must outlive a PC that freezes a moment later
        }
        File.Move(partial, path, overwrite: true);
    }
}
