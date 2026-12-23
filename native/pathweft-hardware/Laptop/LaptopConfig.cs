// LN-03, LN-04 (docs/LENOVO.md): the laptop settings (laptop.json in the service's data folder) and the import of Lenovo Legion
// Toolkit's saved presets (its godmode.json, GodModeSettings.cs at ab16eb1b).
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pathweft.Hardware.Laptop;

internal sealed class LaptopPreset
{
    public string Id { get; set; }
    public string Name { get; set; }
    /// Limit id to value; a limit missing here gets the firmware's default.
    public Dictionary<string, int> Values { get; set; } = new();
    /// Ten levels (1..10); null keeps the fans' table as it is.
    public int[] FanTable { get; set; }
    public bool FullSpeed { get; set; }

    /// Short hash of the preset's content so choose and apply can verify the user saw the same preset.
    public string Revision()
    {
        string canonical = $"{Name}|{string.Join(",", (Values ?? new()).OrderBy(v => v.Key).Select(v => v.Key + "=" + v.Value))}|{string.Join(",", FanTable ?? [])}|{FullSpeed}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..8].ToLowerInvariant();
    }
}

internal sealed class LaptopConfig
{
    public static readonly string[] WindowsChoices = ["efficiency", "balanced", "performance"];
    public const int MaxPresets = 20;

    public bool AllowOnBattery { get; set; }
    public bool KeepPreset { get; set; }
    public bool AiMode { get; set; }
    public bool SourceRule { get; set; }
    /// The mode for each source; null: no change.
    public string AdapterMode { get; set; }
    public string BatteryMode { get; set; }
    public bool WindowsMode { get; set; }
    public Dictionary<string, string> Windows { get; set; } = new();
    public string Active { get; set; }
    public List<LaptopPreset> Presets { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ZoneLights Zones { get; set; }
    public ZonePresets ZonePresets { get; set; }
    /// The power source the rule last acted on, so a change while the service was off is noticed.
    public string LastSource { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] public LaptopPreset ActivePreset => Presets.FirstOrDefault(p => p.Id == Active) ?? Presets.FirstOrDefault();

    public LaptopConfig Normalize(int[] fanMinimum = null)
    {
        static string Mode(string id) => LenovoCapabilities.AllModes.Any(m => m.Id == id) ? id : null;
        AdapterMode = Mode(AdapterMode);
        BatteryMode = Mode(BatteryMode);
        var windows = new Dictionary<string, string>();
        foreach (var (id, _) in LenovoCapabilities.AllModes)
            windows[id] = Windows != null && Windows.TryGetValue(id, out string w) && WindowsChoices.Contains(w) ? w : id switch { "quiet" => "efficiency", "balance" => "balanced", _ => "performance" };
        Windows = windows;
        int[] min = fanMinimum ?? Cooler.LaptopFollow.Minimum;
        Presets = (Presets ?? []).Where(p => p != null).Select(p => Clean(p, min)).DistinctBy(p => p.Id).Take(MaxPresets).ToList();
        Active = ActivePreset?.Id;
        if (ZonePresets == null && Zones != null) { ZonePresets = ZonePresets.FromLegacy(Zones); Zones = null; }
        ZonePresets?.Normalize();
        return this;
    }

    public static LaptopPreset Clean(LaptopPreset p, int[] fanMinimum = null)
    {
        if (string.IsNullOrWhiteSpace(p.Id) || p.Id.Length > 64) p.Id = Guid.NewGuid().ToString("N");
        p.Name = string.IsNullOrWhiteSpace(p.Name) ? "Custom" : p.Name.Trim() is { Length: > 60 } longName ? longName[..60] : p.Name.Trim();
        p.Values = (p.Values ?? new()).Where(v => LenovoLimits.Ids.Contains(v.Key)).ToDictionary(v => v.Key, v => v.Value);
        if (!Cooler.LaptopFollow.Valid(p.FanTable, fanMinimum ?? Cooler.LaptopFollow.Minimum)) p.FanTable = null;
        else p.FanTable = p.FanTable[..10];
        return p;
    }

    /// A damaged file is kept beside the settings as laptop.json.bad and the defaults apply; nothing is written to the firmware.
    /// Passes permissive minimum [0,0,0,0,0,0,0,1,3,5] on initial load before platform detection so legacy zeros are not dropped;
    /// Detect() re-normalizes with the detected platform's exact minimum.
    public static LaptopConfig Load(string path, ServiceLog log)
    {
        int[] initialMin = Cooler.LaptopFollow.OlderMinimum;
        try { return (File.Exists(path) ? JsonSerializer.Deserialize<LaptopConfig>(File.ReadAllText(path), Protocol.Json) ?? new() : new()).Normalize(initialMin); }
        catch (JsonException)
        {
            log.Write("Laptop: the saved settings are damaged; they are kept as laptop.json.bad and the defaults apply.");
            try { FileReplace.Move(path, path + ".bad"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Write("Laptop: reading the settings failed: " + ex.Message); }
        return new LaptopConfig().Normalize(initialMin);
    }

    public void Save(string path)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, Protocol.Json));
        FileReplace.Move(path + ".tmp", path);
    }

    public LaptopConfig Clone() => JsonSerializer.Deserialize<LaptopConfig>(JsonSerializer.Serialize(this, Protocol.Json), Protocol.Json);

    private static readonly (string Theirs, string Ours)[] Names =
    [
        ("CPULongTermPowerLimit", "cpu_long"), ("CPUShortTermPowerLimit", "cpu_short"), ("CPUPeakPowerLimit", "cpu_peak"), ("CPUCrossLoadingPowerLimit", "cpu_cross"),
        ("CPUPL2Tau", "cpu_tau"), ("CPUPL1Tau", "cpu_tau"), ("APUsPPTPowerLimit", "apu_sppt"), ("CPUTemperatureLimit", "cpu_temp"), ("GPUPowerBoost", "gpu_boost"),
        ("GPUConfigurableTGP", "gpu_tgp"), ("GPUTemperatureLimit", "gpu_temp"), ("GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline", "gpu_offset"), ("GPUToCPUDynamicBoost", "gpu_to_cpu"),
    ];

    internal sealed record ImportedPreset(LaptopPreset Preset, List<string> Notes);

    /// The toolkit's presets; the one active there first.
    public static List<ImportedPreset> FromToolkit(string text, int[] fanMinimum = null)
    {
        JsonObject root;
        try { root = JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { root = null; }
        if (root?["Presets"] is not JsonObject presets) throw new LaptopException("The toolkit's preset file could not be read.");
        string active = root["ActivePresetId"] is JsonValue a && a.TryGetValue(out string id) ? id : null;
        var found = new List<ImportedPreset>();
        foreach (var (key, node) in presets.OrderByDescending(p => p.Key == active))
        {
            if (node is not JsonObject p) continue;
            var notes = new List<string>();
            var preset = new LaptopPreset { Name = p["Name"] is JsonValue n && n.TryGetValue(out string name) ? name : null };
            foreach (var (theirs, ours) in Names)
                if (p[theirs] is JsonObject limit && limit["Value"] is JsonValue v && v.TryGetValue(out int value)) preset.Values.TryAdd(ours, value);
            // MODE-02: name the toolkit's alternative graphics power field (GodModeSettings.cs / GodModeController.cs) at import and do not apply it.
            if (p["GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI"] != null)
                notes.Add("GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI not applied");
            if (p["FanTable"] is JsonObject fans)
            {
                var raw = new int[10];
                bool valid = true;
                for (int i = 0; i < 10; i++)
                {
                    if (fans["FSS" + i] is JsonValue s && s.TryGetValue(out int level) && level is >= 0 and <= 10) raw[i] = level;
                    else { valid = false; break; }
                }
                if (!valid) notes.Add("fan table left out");
                else
                {
                    int[] min = fanMinimum ?? Cooler.LaptopFollow.Minimum;
                    if (!Cooler.LaptopFollow.Valid(raw, min))
                        notes.Add("fan table below platform minimum, not applied");
                    else
                        preset.FanTable = raw[..10];
                }
            }
            preset.FullSpeed = p["FanFullSpeed"] is JsonValue f && f.TryGetValue(out bool full) && full;
            found.Add(new(Clean(preset, fanMinimum), notes));
        }
        return found.Count > 0 ? found : throw new LaptopException("The toolkit has no saved preset.");
    }
}
