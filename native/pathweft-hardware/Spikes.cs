// Adapted from taskbar-thermals SpikeLogger.cs (MIT).
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Pathweft.Hardware;

internal sealed record SpikeConfig(float SpikeJump = 10, float SpikeHot = 85)
{
    public bool Valid => SpikeJump is >= 3 and <= 40 && SpikeHot is >= 50 and <= 110;
}
internal sealed record Spike(DateTimeOffset T, string Reason, float Before, float Temp, float? CpuLoad,
    float? GpuTemp, float? GpuLoad, ProcessUsage[] Top);

internal sealed class Spikes(string directory)
{
    private const string Header = "Time,Reason,CPU °C before,CPU °C,CPU %,GPU °C,GPU %,Top CPU processes";
    private readonly Queue<(long Stamp, float Value)> recent = new();
    private readonly Queue<Spike> rows = new();
    private long lastStamp;
    private string ConfigPath => Path.Combine(directory, "config.json");
    public Spike Last => rows.LastOrDefault();
    public SpikeConfig Config { get; private set; } = new();

    public void Load()
    {
        if (!File.Exists(ConfigPath)) return;
        Config = JsonSerializer.Deserialize<SpikeConfig>(File.ReadAllText(ConfigPath), Protocol.Json) is { Valid: true } config ? config : new();
    }

    public SpikeConfig Configure(float jump, float hot)
    {
        var config = new SpikeConfig(jump, hot);
        if (!config.Valid) throw new RequestException("spike_jump must be 3..40 and spike_hot must be 50..110");
        string tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new { spike_jump = jump, spike_hot = hot }, Protocol.Json));
        FileReplace.Move(tmp, ConfigPath);
        return Config = config;
    }

    // The page and the readout's last spike survive a service restart: the newest rows come back from spikes.csv.
    public void LoadRows()
    {
        string path = Path.Combine(directory, "spikes.csv");
        if (!File.Exists(path)) return;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var lines = new Queue<string>();
        for (string line; (line = reader.ReadLine()) != null;)
        {
            if (line == Header) continue;
            lines.Enqueue(line);
            if (lines.Count > 1000) lines.Dequeue();
        }
        foreach (string line in lines) if (Parse(line) is { } spike) rows.Enqueue(spike);
    }

    internal static Spike Parse(string line)
    {
        int quote = line.IndexOf(",\"", StringComparison.Ordinal);
        string[] f = (quote < 0 ? line : line[..quote]).Split(',');
        if (f.Length < 7 || !DateTime.TryParseExact(f[0], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var local)) return null;
        static float? N(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : null;
        // PC-18: a spike whose stored temperature is missing or damaged is left out.
        if (N(f[2]) is not float before || N(f[3]) is not float temp || before is <= 0 or >= 150 || temp is <= 0 or >= 150) return null;
        string people = quote < 0 ? "" : line[(quote + 2)..].TrimEnd('"').Replace("\"\"", "\"");
        if (people.StartsWith('\'')) people = people[1..];
        var top = people.Split("; ", StringSplitOptions.RemoveEmptyEntries).Select(p =>
        {
            int space = p.LastIndexOf(' ');
            return space > 0 && N(p[(space + 1)..].TrimEnd('%')) is float percent ? new ProcessUsage(p[..space], percent) : null;
        }).Where(p => p != null).ToArray();
        return new(new DateTimeOffset(local), f[1].StartsWith("jump", StringComparison.Ordinal) ? "jump" : "hot",
            before, temp, N(f[4]), N(f[5]), N(f[6]), top);
    }

    public Spike[] Latest(int limit) => rows.Reverse().Take(limit).ToArray();

    public void Sample(DateTimeOffset now, Reading reading, ProcessSampler processes)
    {
        if (reading.CpuTemp is not float temp) return;
        long stamp = Stopwatch.GetTimestamp();
        while (recent.TryPeek(out var old) && Stopwatch.GetElapsedTime(old.Stamp, stamp).TotalSeconds > 5) recent.Dequeue();
        float before = recent.Count == 0 ? temp : Math.Min(temp, recent.Min(p => p.Value));
        recent.Enqueue((stamp, temp));
        float rise = temp - before;
        bool jump = rise >= Config.SpikeJump;
        if ((!jump && temp < Config.SpikeHot) || (lastStamp != 0 && Stopwatch.GetElapsedTime(lastStamp, stamp).TotalSeconds < 30)) return;
        var spike = new Spike(now, jump ? "jump" : "hot", before, temp, reading.CpuLoad, reading.GpuTemp, reading.GpuLoad, processes.Top());
        lastStamp = stamp;
        rows.Enqueue(spike);
        if (rows.Count > 1000) rows.Dequeue();
        try
        {
            using var stream = new FileStream(Path.Combine(directory, "spikes.csv"), FileMode.Append, FileAccess.Write, FileShare.Read);
            bool empty = stream.Length == 0;
            using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            if (empty) writer.WriteLine(Header);
            string people = string.Join("; ", spike.Top.Select(p => $"{p.Name} {p.Percent.ToString("0", CultureInfo.InvariantCulture)}%"));
            // Process names are untrusted; keep the field literal when viewed in a spreadsheet.
            if (people.Length != 0 && "=+-@\t\r\n".Contains(people[0])) people = "'" + people;
            writer.WriteLine(string.Join(',', now.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                jump ? $"jump +{Number(rise)}°C" : "high temperature", Number(before), Number(temp),
                Number(reading.CpuLoad), Number(reading.GpuTemp), Number(reading.GpuLoad), $"\"{people.Replace("\"", "\"\"")}\""));
        }
        catch (IOException) { /* Excel can hold an exclusive lock; retain the in-memory row. */ }
    }

    private static string Number(float? value) => value?.ToString("0", CultureInfo.InvariantCulture) ?? "";
}
