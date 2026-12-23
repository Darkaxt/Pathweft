// Ported from Lenovo Legion Toolkit OsdSettings.cs / OsdSettingsWindow.xaml.cs
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using FileExplorer.Thermals;

namespace FileExplorer.Overlay;

/// Position in physical pixels relative to the display's working area.
internal sealed record OsdPosition(int X, int Y);

internal sealed record OsdConfig
{
    public bool Enabled { get; init; }
    public string Style { get; init; } = "bar";
    public bool Locked { get; init; } = true;
    public bool OnlyInGames { get; init; }
    public int FontSize { get; init; } = 14;
    public double Opacity { get; init; } = 0.85;
    public int RefreshMs { get; init; } = 1000;
    public string Shortcut { get; init; } = "";
    public string NormalColor { get; init; } = "#F3F4F6";
    public string WarnColor { get; init; } = "#F59E0B";
    public string HotColor { get; init; } = "#EF4444";
    public int CpuWarn { get; init; } = 75;
    public int CpuHot { get; init; } = 85;
    public int GpuWarn { get; init; } = 75;
    public int GpuHot { get; init; } = 83;
    public string LastDisplay { get; init; } = "";
    public string[] Items { get; init; } = DefaultItems;
    public Dictionary<string, OsdPosition> Positions { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    internal static readonly string[] DefaultItems = ["fps", "cpu.temp", "cpu.load", "gpu.temp", "gpu.load", "ram.load"];

    internal OsdConfig Normalize()
    {
        var items = (Items ?? DefaultItems).Where(OsdMetrics.IsKnown).Distinct(StringComparer.Ordinal).ToArray();
        if (items.Length == 0) items = DefaultItems;
        var pos = new Dictionary<string, OsdPosition>(StringComparer.OrdinalIgnoreCase);
        if (Positions != null)
            foreach (var (k, v) in Positions)
                if (!string.IsNullOrWhiteSpace(k) && v != null)
                    pos[k] = v;
        return this with
        {
            Style = Style is "panel" ? "panel" : "bar",
            FontSize = Math.Clamp(FontSize, 10, 28),
            Opacity = double.IsFinite(Opacity) ? Math.Clamp(Opacity, 0.2, 1.0) : 0.85,
            RefreshMs = Math.Clamp(RefreshMs, 500, 5000),
            Shortcut = Shortcut ?? "",
            NormalColor = ValidHex(NormalColor, "#F3F4F6"),
            WarnColor = ValidHex(WarnColor, "#F59E0B"),
            HotColor = ValidHex(HotColor, "#EF4444"),
            CpuWarn = Math.Clamp(CpuWarn, 40, 110),
            CpuHot = Math.Clamp(CpuHot, 40, 110),
            GpuWarn = Math.Clamp(GpuWarn, 40, 110),
            GpuHot = Math.Clamp(GpuHot, 40, 110),
            LastDisplay = LastDisplay ?? "",
            Items = items,
            Positions = pos,
        };
    }

    private static string ValidHex(string value, string fallback)
        => !string.IsNullOrWhiteSpace(value) && value.Length is 7 or 9 && value[0] == '#' && value[1..].All(Uri.IsHexDigit) ? value : fallback;
}

/// OSD-01: reads and writes osd.json whole and atomically, keeping a damaged file beside the new one (osd.json.bad).
/// Only a JsonException marks the file damaged; transient I/O or sharing errors keep the last good values.
internal static class OsdSettings
{
    internal const string FileName = "osd.json";
    internal static string FilePath => Path.Combine(Settings.Dir, FileName);
    private static readonly object gate = new();
    private static OsdConfig lastGood;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    internal static OsdConfig Read()
    {
        lock (gate)
        {
            string path = FilePath;
            if (!File.Exists(path)) return lastGood = new OsdConfig().Normalize();
            string text;
            try { text = File.ReadAllText(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { Thread.Sleep(50); text = File.ReadAllText(path); }
                catch (Exception again) when (again is IOException or UnauthorizedAccessException)
                {
                    return lastGood ?? new OsdConfig().Normalize();
                }
            }
            try
            {
                var cfg = JsonSerializer.Deserialize<OsdConfig>(text, Json);
                if (cfg != null) return lastGood = cfg.Normalize();
            }
            catch (JsonException) { }

            PreserveDamaged(path);
            return lastGood = new OsdConfig().Normalize();
        }
    }

    internal static void Write(OsdConfig config)
    {
        lock (gate)
        {
            var normalized = (config ?? new OsdConfig()).Normalize();
            Directory.CreateDirectory(Settings.Dir);
            string path = FilePath;
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(normalized, Json));
            File.Move(temp, path, overwrite: true);
            lastGood = normalized;
        }
    }

    internal static void Update(Func<OsdConfig, OsdConfig> change)
    {
        lock (gate) Write(change(Read()));
    }

    internal static ThermalsSettingsWatcher Watch(Action changed) => new(changed, FileName);

    private static void PreserveDamaged(string path)
    {
        try
        {
            if (File.Exists(path)) File.Move(path, path + ".bad", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
