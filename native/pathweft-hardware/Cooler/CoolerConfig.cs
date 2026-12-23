// THERM-15/18: the cooler settings (cooler.json in the service's data folder) and the import of THRM's config.json.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pathweft.Hardware.Cooler;

internal sealed class CurveProfile
{
    public string Id { get; set; } = "default";
    public string Name { get; set; } = "Default";
    /// [[temp_c, rpm], ...]: 2..32 points, temperatures strictly rising up to 110 °C, RPM 0..5000 never falling.
    public int[][] Points { get; set; } = CoolerConfig.DefaultCurve();
    /// The learned per-point RPM adjustments (THERM-26; imported from THRM or learned by the service). One entry per point or empty.
    public int[] Offsets { get; set; } = [];
    /// THERM-31 (THRM targetTempByProfile, learningBiasByProfile): this curve's own target temperature and learning bias, brought
    /// back when the curve becomes active; null until the curve has been active once.
    public int? TargetTemp { get; set; }
    public string Bias { get; set; }
}

/// THERM-42 (THRM LegionFnQConfig, FanGearTarget): Enabled reads the power mode; TakeOver lets each mode pick a gear and level.
internal sealed class FnQConfig
{
    public bool Enabled { get; set; }
    public bool TakeOver { get; set; }
    public Dictionary<string, FnQTarget> Mapping { get; set; } = Defaults();

    public static Dictionary<string, FnQTarget> Defaults() => new()
    {
        ["Quiet"] = new("quiet", "medium"),
        ["Balance"] = new("standard", "medium"),
        ["Performance"] = new("performance", "medium"),
        ["Extreme"] = new("extreme", "medium"),
        ["GodMode"] = new("extreme", "high"),
    };

    /// THRM NormalizeLegionFnQConfig: every known mode has a valid target (the default fills gaps); unknown modes go.
    public void Normalize()
    {
        var defaults = Defaults();
        var mapping = new Dictionary<string, FnQTarget>();
        foreach (var (mode, fallback) in defaults)
        {
            var t = Mapping != null && Mapping.TryGetValue(mode, out var v) ? v : null;
            mapping[mode] = new(t != null && CoolerConfig.Gears.Contains(t.Gear) ? t.Gear : fallback.Gear,
                t != null && CoolerConfig.Levels.Contains(t.Level) ? t.Level : fallback.Level);
        }
        Mapping = mapping;
    }
}

internal sealed record FnQTarget(string Gear, string Level);

internal sealed class CoolerConfig
{
    /// PC-11: the identities confirmed as the user's cooler, the latest first; only in cooler.json, never logged. One cooler has
    /// several: its Bluetooth address, and over USB its serial number or, without one, the port.
    public List<string> SelectedUnits { get; set; } = [];

    /// PC-11: the unit to open. With nothing confirmed yet, the only one present; an unconfirmed one is never opened.
    public static (string Chosen, bool NeedsChoice) MatchUnit(IReadOnlyList<string> confirmed, IReadOnlyList<string> present)
    {
        if (present.Count == 0) return (null, false);
        if (confirmed.Count == 0) return present.Count == 1 ? (present[0], false) : (null, true);
        foreach (string known in confirmed)
            if (present.FirstOrDefault(u => string.Equals(u, known, StringComparison.OrdinalIgnoreCase)) is { } unit) return (unit, false);
        return (null, true);
    }

    /// The user's cooler goes by this identity too. Another one present at the same moment is not it any more.
    public void Confirm(string unit, IEnumerable<string> present)
    {
        SelectedUnits.RemoveAll(u => present.Contains(u, StringComparer.OrdinalIgnoreCase) || string.Equals(u, unit, StringComparison.OrdinalIgnoreCase));
        SelectedUnits.Insert(0, unit);
        if (SelectedUnits.Count > 16) SelectedUnits.RemoveRange(16, SelectedUnits.Count - 16);
    }
    public static readonly string[] Gears = ["quiet", "standard", "performance", "extreme"];
    public static readonly string[] Levels = ["low", "medium", "high"];
    public static readonly string[] Modes = ["curve", "gear", "fixed"];
    public static readonly string[] StartStop = ["off", "immediate", "delayed"];
    public static readonly string[] Sources = ["max", "cpu", "gpu"];

    public bool Enabled { get; set; }
    public string Mode { get; set; } = "curve";
    public string ActiveProfile { get; set; } = "default";
    public List<CurveProfile> Profiles { get; set; } = [new()];
    public string Gear { get; set; } = "standard";
    public Dictionary<string, string> GearLevels { get; set; } = Gears.ToDictionary(g => g, _ => "medium");
    /// RPM per gear (quiet, standard, performance, extreme) and level (low, medium, high).
    public int[][] GearRpm { get; set; } = DefaultGearRpm();
    public int FixedRpm { get; set; } = 2000;
    public string TempSource { get; set; } = "max";
    /// THERM-31 (THRM cpuSensors, gpuDevice, gpuSensor, disableGpuMonitoring): the CPU sensors the curve averages (THRM's keys
    /// cpu/<hardware>/<sensor>; empty: the package temperature), the graphics card (vendor:index:name; null: the first) and its
    /// sensor (gpu/...; null: GPU Core); ReadGpu off stops the service reading the graphics cards.
    public string[] CpuSensors { get; set; } = [];
    public string GpuDevice { get; set; }
    public string GpuSensor { get; set; }
    public bool ReadGpu { get; set; } = true;
    public int UpdateSeconds { get; set; } = 2;
    public int Samples { get; set; } = 1;
    public CoolerTuning Tuning { get; set; } = new();
    public string Lights { get; set; } = "smart_temp";
    public string LightSpeed { get; set; } = "medium";
    public int Brightness { get; set; } = 100;
    public string[] Colours { get; set; } = ["FF0000", "00FF00", "0080FF"];
    public string AccentRgb { get; set; }
    internal bool UsesAccent => Colours.Take(Lights switch { "single" => 1, "multi" => 3, "rotation" => 6, "breathing" => 5, _ => 0 }).Contains("accent");
    internal static string ParseSwatch(string colour) => string.Equals(colour, "accent", StringComparison.OrdinalIgnoreCase) ? "accent" : Rgb.Parse(colour).ToString();
    public LightBand[] Bands { get; set; } = CoolerLights.DefaultBands;
    public int BandHysteresis { get; set; } = 2;
    public bool GearLight { get; set; } = true;
    public bool PowerOnStart { get; set; }
    public string SmartStartStop { get; set; } = "off";
    public bool SuspendTurnOff { get; set; }
    /// THERM-24: a Lenovo laptop's own fans follow the cooler's speed (off by default).
    public bool LaptopFollow { get; set; }
    /// THERM-29 (THRM ignoreDeviceOnReconnect, inverted): when the cooler's own button picks a gear while the curve runs, Pathweft
    /// turns its curve off and keeps that gear. Off by default, as THRM's "keep the configuration" default: the curve takes the
    /// fan back.
    public bool FollowCoolerButton { get; set; }
    public DateTimeOffset? Imported { get; set; }
    /// THERM-32 (THRM timeCurveSchedule): weekday and time rules that make a curve active (off by default).
    public CoolerSchedule Schedule { get; set; } = new();
    /// THERM-32 (THRM flydigiCompatEnabled): the Flydigi Space Station compatibility setting (off by default). Only the owner
    /// turns it on, on the Cooling tab or through set_cooler; an import never carries it.
    public bool FlydigiCompat { get; set; }
    /// THERM-42 (THRM legionFnQ): the laptop's power mode (Fn+Q) picks a cooler gear. Off by default.
    public FnQConfig FnQ { get; set; } = new();
    /// THERM-52 (THRM debugMode): verbose service logging and bounded 100-frame HID capture. Off by default.
    public bool DebugMode { get; set; }
    // THERM-53: the protocol family last connected ("bs23" or "bs1"), for THRM's reconnect rules; not the transport.
    public string LastFamily { get; set; }

    public static int[][] DefaultCurve() =>
    [
        [30, 1000], [35, 1200], [40, 1400], [45, 1600], [50, 1800], [55, 2000], [60, 2300], [65, 2600], [70, 2900],
        [75, 3200], [80, 3500], [85, 3800], [90, 4000], [95, 4000], [100, 4000], [105, 4000], [110, 4000],
    ];

    public static int[][] DefaultGearRpm() => [[1300, 1700, 1900], [2100, 2400, 2700], [2800, 3000, 3300], [3500, 3700, 4000]];

    public CurveProfile Active => Profiles.FirstOrDefault(p => p.Id == ActiveProfile) ?? Profiles[0];
    public int GearIndex => Math.Max(0, Array.IndexOf(Gears, Gear));
    public int LevelIndex => Math.Max(0, Array.IndexOf(Levels, GearLevels.GetValueOrDefault(Gear, "medium")));
    public int GearTarget => GearRpm[GearIndex][LevelIndex];

    public static void ValidateCurve(int[][] points)
    {
        if (points == null || points.Length is < 2 or > 32) throw new CoolerException("a curve has 2..32 points");
        for (int i = 0; i < points.Length; i++)
        {
            if (points[i] is not { Length: 2 }) throw new CoolerException("each curve point is [temp_c, rpm]");
            if (points[i][0] is < 0 or > 110) throw new CoolerException("curve temperatures are 0..110 °C");
            if (points[i][1] is < 0 or > CoolerDevice.MaxRpm) throw new CoolerException("curve RPM is 0..5000");
            if (i > 0 && points[i][0] <= points[i - 1][0]) throw new CoolerException("curve temperatures must rise");
            if (i > 0 && points[i][1] < points[i - 1][1]) throw new CoolerException("curve RPM must not fall");
        }
    }

    /// Fills gaps from the defaults, clamps 800..5000 and makes the twelve presets non-decreasing (THRM's normalization).
    public static int[][] NormalizeGearRpm(int[][] table)
    {
        var defaults = DefaultGearRpm();
        var result = new int[4][];
        int previous = 0;
        for (int g = 0; g < 4; g++)
        {
            result[g] = new int[3];
            for (int l = 0; l < 3; l++)
            {
                int value = table != null && g < table.Length && table[g] != null && l < table[g].Length && table[g][l] > 0 ? table[g][l] : defaults[g][l];
                value = Math.Max(Math.Clamp(value, 800, CoolerDevice.MaxRpm), previous);
                result[g][l] = previous = value;
            }
        }
        return result;
    }

    public void Normalize()
    {
        SelectedUnits = SelectedUnits?.Where(u => !string.IsNullOrWhiteSpace(u)).ToList() ?? [];
        FnQ ??= new();
        FnQ.Normalize();
        Profiles = Profiles?.Where(p => p != null && p.Points != null).ToList() ?? [];
        foreach (var p in Profiles)
        {
            try { ValidateCurve(p.Points); } catch (CoolerException) { p.Points = DefaultCurve(); p.Offsets = []; }
            if (p.Offsets == null || p.Offsets.Length != p.Points.Length) p.Offsets = [];
            p.Id = string.IsNullOrWhiteSpace(p.Id) ? "p" + Guid.NewGuid().ToString("N")[..8] : p.Id.Trim();
            p.Name = string.IsNullOrWhiteSpace(p.Name) ? "Curve" : p.Name.Trim()[..Math.Min(p.Name.Trim().Length, 32)];
        }
        Profiles = Profiles.DistinctBy(p => p.Id).ToList();
        if (Profiles.Count == 0) Profiles.Add(new());
        if (Profiles.All(p => p.Id != ActiveProfile)) ActiveProfile = Profiles[0].Id;
        if (!Modes.Contains(Mode)) Mode = "curve";
        if (!Gears.Contains(Gear)) Gear = "standard";
        GearLevels = Gears.ToDictionary(g => g, g => GearLevels?.GetValueOrDefault(g) is string l && Levels.Contains(l) ? l : "medium");
        GearRpm = NormalizeGearRpm(GearRpm);
        FixedRpm = Math.Clamp(FixedRpm, 0, CoolerDevice.MaxRpm);
        if (!Sources.Contains(TempSource)) TempSource = "max";
        UpdateSeconds = Math.Clamp(UpdateSeconds, 1, 10);
        Samples = Math.Clamp(Samples, 1, 20);
        Tuning ??= new();
        if (Tuning.Bias is not ("balanced" or "cooling" or "quiet")) Tuning.Bias = "balanced";
        Tuning.Hysteresis = Math.Clamp(Tuning.Hysteresis, 0, 8);
        Tuning.TargetTemp = Math.Clamp(Tuning.TargetTemp, 45, 90);
        Tuning.MinChange = Math.Clamp(Tuning.MinChange, 20, 400);
        Tuning.RampUp = Math.Clamp(Tuning.RampUp, 50, 1200);
        Tuning.RampDown = Math.Clamp(Tuning.RampDown, 50, Math.Min(1200, Tuning.RampUp + 300));
        Tuning.MaxOffset = Tuning.MaxOffset is <= 0 or > 600 ? 600 : Tuning.MaxOffset;
        Tuning.LearnRate = Math.Clamp(Tuning.LearnRate, 1, 10);
        Tuning.LearnWindow = Math.Clamp(Tuning.LearnWindow, 3, 24);
        Tuning.LearnDelay = Math.Clamp(Tuning.LearnDelay, 0, 8);
        Tuning.NoiseProfile = (Tuning.NoiseProfile ?? []).Where(p => p != null && p.Rpm > 0 && double.IsFinite(p.Db)).OrderBy(p => p.Rpm).Take(64).ToArray();
        if (Tuning.NoiseWeight is < 0 or > 12) Tuning.NoiseWeight = 4;
        // THERM-31 (THRM loadSmartControlPrefsForActiveProfile, storeSmartControlPrefsForActiveProfile): the active curve's own
        // target temperature and bias apply; a curve without them takes the current ones.
        foreach (var p in Profiles)
        {
            if (p.TargetTemp is not (>= 45 and <= 90)) p.TargetTemp = null;
            if (p.Bias != null && p.Bias is not ("balanced" or "cooling" or "quiet")) p.Bias = "balanced";
        }
        var active = Active;
        if (active.TargetTemp is int ownTarget) Tuning.TargetTemp = ownTarget; else active.TargetTemp = Tuning.TargetTemp;
        if (active.Bias != null) Tuning.Bias = active.Bias; else active.Bias = Tuning.Bias;
        Schedule ??= new();
        Schedule.Normalize(Profiles, ActiveProfile);
        CpuSensors = (CpuSensors ?? []).Where(k => !string.IsNullOrWhiteSpace(k) && k.Trim() != "auto").Select(k => k.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToArray();
        if (string.IsNullOrWhiteSpace(GpuDevice) || GpuDevice.Trim() == "auto") GpuDevice = null; else GpuDevice = GpuDevice.Trim();
        if (string.IsNullOrWhiteSpace(GpuSensor) || GpuSensor.Trim() == "auto") GpuSensor = null; else GpuSensor = GpuSensor.Trim();
        if (!CoolerLights.Modes.Contains(Lights)) Lights = "smart_temp";
        if (LightSpeed is not ("fast" or "medium" or "slow")) LightSpeed = "medium";
        Brightness = Math.Clamp(Brightness, 0, 100);
        Colours = (Colours ?? []).Select(c => { try { return ParseSwatch(c); } catch (CoolerException) { return null; } }).Where(c => c != null).Take(6).ToArray();
        if (AccentRgb != null)
            try { AccentRgb = Rgb.Parse(AccentRgb).ToString(); } catch (CoolerException) { AccentRgb = null; }
        Bands = CoolerLights.Normalize(Bands);
        BandHysteresis = Math.Clamp(BandHysteresis, 0, 10);
        if (!StartStop.Contains(SmartStartStop)) SmartStartStop = "off";
    }

    public static CoolerConfig Load(string path)
    {
        CoolerConfig config;
        try { config = File.Exists(path) ? JsonSerializer.Deserialize<CoolerConfig>(File.ReadAllText(path), Protocol.Json) ?? new() : new(); }
        catch (JsonException) { config = new(); }
        config.Normalize();
        return config;
    }

    public void Save(string path)
    {
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Protocol.Json));
        FileReplace.Move(temporary, path);
    }

    public CoolerConfig Clone() => JsonSerializer.Deserialize<CoolerConfig>(JsonSerializer.Serialize(this, Protocol.Json), Protocol.Json);

    private static readonly Dictionary<string, string> ThrmGears = new() { ["静音"] = "quiet", ["标准"] = "standard", ["强劲"] = "performance", ["超频"] = "extreme" };
    private static readonly Dictionary<string, string> ThrmLevels = new() { ["低"] = "low", ["中"] = "medium", ["高"] = "high" };
    private static readonly Dictionary<string, string> ThrmLights = new()
    {
        ["off"] = "off", ["smart_temp"] = "smart_temp", ["static_single"] = "single", ["static_multi"] = "multi",
        ["rotation"] = "rotation", ["flowing"] = "flow", ["breathing"] = "breathing",
    };

    /// Builds settings from THRM's config.json text (Pathweft reads the file in the owner's profile and sends it here).
    /// `enabled` is kept from the current settings: importing never takes the cooler over by itself.
    public static CoolerConfig FromThrm(string text, CoolerConfig current)
    {
        JsonNode root;
        try { root = JsonNode.Parse(text); }
        catch (JsonException) { throw new CoolerException("THRM's settings file is not valid JSON"); }
        if (root is not JsonObject o) throw new CoolerException("THRM's settings file is not a JSON object");
        var c = new CoolerConfig { Enabled = current.Enabled, LaptopFollow = current.LaptopFollow, FlydigiCompat = current.FlydigiCompat, DebugMode = current.DebugMode, LastFamily = current.LastFamily, Imported = DateTimeOffset.UtcNow, Profiles = [] };
        var smart = o["smartControl"] as JsonObject;
        var byProfile = smart?["learnedOffsetsByProfile"] as JsonObject;
        var targetByProfile = smart?["targetTempByProfile"] as JsonObject;
        var biasByProfile = smart?["learningBiasByProfile"] as JsonObject;
        // THERM-31 (THRM syncSmartControlOffsetsForActiveProfile): a curve missing from the per-curve map takes the global
        // learned offsets when they fit its points.
        int[] globalOffsets = Ints(smart?["learnedOffsets"]);
        if (o["fanCurveProfiles"] is JsonArray profiles)
            foreach (var node in profiles.OfType<JsonObject>())
            {
                string id = Str(node["id"]);
                var points = Curve(node["curve"]);
                if (id == null || points == null) continue;
                int[] offsets = byProfile != null && byProfile.ContainsKey(id) ? Ints(byProfile[id]) : globalOffsets is { } g && g.Length == points.Length ? g : null;
                c.Profiles.Add(new()
                {
                    Id = id, Name = Str(node["name"]) ?? id, Points = points, Offsets = offsets ?? [],
                    TargetTemp = Int(targetByProfile?[id]), Bias = Str(biasByProfile?[id]),
                });
            }
        if (c.Profiles.Count == 0 && Curve(o["fanCurve"]) is int[][] top)
            c.Profiles.Add(new() { Id = "default", Name = "Default", Points = top, Offsets = Ints(smart?["learnedOffsets"]) ?? [] });
        c.ActiveProfile = Str(o["activeFanCurveProfileId"]) ?? c.Profiles.FirstOrDefault()?.Id ?? "default";
        bool custom = Bool(o["customSpeedEnabled"]) == true, auto = Bool(o["autoControl"]) == true;
        c.Mode = custom ? "fixed" : auto ? "curve" : "gear";
        c.FixedRpm = Int(o["customSpeedRPM"]) ?? 2000;
        c.Gear = ThrmGears.GetValueOrDefault(Str(o["manualGear"]) ?? "", "standard");
        c.GearLevels = Gears.ToDictionary(g => g, _ => "medium");
        if (o["manualGearLevels"] is JsonObject levels)
            foreach (var (key, value) in levels)
                if (ThrmGears.TryGetValue(key, out string gear) && ThrmLevels.TryGetValue(Str(value) ?? "", out string level)) c.GearLevels[gear] = level;
        if (ThrmLevels.TryGetValue(Str(o["manualLevel"]) ?? "", out string currentLevel)) c.GearLevels[c.Gear] = currentLevel;
        var table = DefaultGearRpm();
        if (o["manualGearRpm"] is JsonObject rpm)
            foreach (var (key, value) in rpm)
                if (ThrmGears.TryGetValue(key, out string gear) && value is JsonObject perLevel)
                    foreach (var (levelKey, levelValue) in perLevel)
                        if (ThrmLevels.TryGetValue(levelKey, out string level) && Int(levelValue) is int v)
                            table[Array.IndexOf(Gears, gear)][Array.IndexOf(Levels, level)] = v;
        c.GearRpm = table;
        c.TempSource = Str(o["tempSource"]) ?? "max";
        c.UpdateSeconds = Int(o["tempUpdateRate"]) ?? 2;
        c.Samples = Int(o["tempSampleCount"]) ?? 1;
        c.ReadGpu = !(Bool(o["disableGpuMonitoring"]) ?? false);
        c.GpuDevice = Str(o["gpuDevice"]);
        c.GpuSensor = Str(o["gpuSensor"]);
        c.CpuSensors = o["cpuSensors"] is JsonArray cpuKeys && cpuKeys.Count > 0 ? cpuKeys.Select(Str).Where(k => k != null).ToArray()
            : Str(o["cpuSensor"]) is string cpuKey ? [cpuKey] : [];
        if (smart != null)
        {
            string active = c.ActiveProfile;
            c.Tuning = new()
            {
                Learning = Bool(smart["learning"]) ?? true,
                Bias = Str(biasByProfile?[active]) ?? Str(smart["learningBias"]) ?? "balanced",
                MaxOffset = Int(smart["maxLearnOffset"]) ?? 300,
                LearnRate = Int(smart["learnRate"]) ?? 3,
                LearnWindow = Int(smart["learnWindow"]) ?? 8,
                LearnDelay = Int(smart["learnDelay"]) ?? 3,
                FilterSpikes = Bool(smart["filterTransientSpike"]) ?? true,
                Hysteresis = Int(smart["hysteresis"]) ?? 2,
                TargetTemp = Int(targetByProfile?[active]) ?? Int(smart["targetTemp"]) ?? 68,
                MinChange = Int(smart["minRpmChange"]) ?? 50,
                RampUp = Int(smart["rampUpLimit"]) ?? 220,
                RampDown = Int(smart["rampDownLimit"]) ?? 160,
                NoiseWeight = Int(smart["noiseWeight"]) ?? 4,
                NoiseProfile = smart["noiseProfile"] is JsonArray noise
                    ? noise.OfType<JsonObject>().Select(p => new NoisePoint(Int(p["rpm"]) ?? 0, Num(p["db"]) ?? double.NaN)).ToArray() : [],
            };
        }
        if (o["lightStrip"] is JsonObject light)
        {
            c.Lights = ThrmLights.GetValueOrDefault(Str(light["mode"]) ?? "", "smart_temp");
            c.LightSpeed = Str(light["speed"]) ?? "medium";
            c.Brightness = Int(light["brightness"]) ?? 100;
            if (light["colors"] is JsonArray colours)
                c.Colours = colours.OfType<JsonObject>().Select(x => new Rgb((byte)(Int(x["r"]) ?? 0), (byte)(Int(x["g"]) ?? 0), (byte)(Int(x["b"]) ?? 0)).ToString()).ToArray();
            if (light["smartTempBands"] is JsonArray bands)
                c.Bands = bands.OfType<JsonObject>().Select(x => new LightBand(Int(x["minTemp"]) ?? 0, Int(x["preset"]) ?? 1)).ToArray();
            c.BandHysteresis = Int(light["smartTempHysteresis"]) ?? 2;
        }
        c.GearLight = Bool(o["gearLight"]) ?? true;
        c.PowerOnStart = Bool(o["powerOnStart"]) ?? false;
        c.SmartStartStop = Str(o["smartStartStop"]) ?? "off";
        c.SuspendTurnOff = Bool(o["suspendTurnOff"]) ?? false;
        c.FollowCoolerButton = !(Bool(o["ignoreDeviceOnReconnect"]) ?? true);
        c.Schedule = CoolerSchedule.FromThrm(o["timeCurveSchedule"]);
        c.Normalize();
        return c;

        static string Str(JsonNode n) => n is JsonValue v && v.TryGetValue(out string s) && !string.IsNullOrWhiteSpace(s) ? s : null;
        static bool? Bool(JsonNode n) => n is JsonValue v && v.TryGetValue(out bool b) ? b : null;
        static int? Int(JsonNode n)
        {
            if (n is not JsonValue v) return null;
            if (v.TryGetValue(out int i)) return i;
            return v.TryGetValue(out double d) && double.IsFinite(d) ? (int)Math.Round(d) : null;
        }
        static double? Num(JsonNode n) => n is JsonValue v && v.TryGetValue(out double d) && double.IsFinite(d) ? d : null;
        static int[] Ints(JsonNode n) => n is JsonArray a ? a.Select(x => Int(x) ?? 0).ToArray() : null;
        static int[][] Curve(JsonNode n) => n is JsonArray a && a.Count >= 2
            ? a.OfType<JsonObject>().Select(p => new[] { Int(p["temperature"]) ?? -1, Int(p["rpm"]) ?? -1 }).ToArray() : null;
    }
}
