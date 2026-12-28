using System.Globalization;
using System.IO;

namespace FileExplorer.Thermals;

/// THERM-05, THERM-07, THERM-08, THERM-11 (docs/THERMALS.md): the taskbar readout's, the alerts' and the stability
/// watcher's settings, in thermals.txt in Pathweft's settings folder, one "name=value" per line. Settings writes them
/// in Pathweft's window; the helper (Agent.cs) watches the file (ThermalsSettingsWatcher) and follows at once, as the
/// Start menu does with startmenu.txt. A missing value keeps its default; everything starts off.
internal static class ThermalsSettings
{
    internal const string FileName = "thermals.txt";
    internal static string FilePath => Path.Combine(Settings.Dir, FileName);
    static readonly object gate = new();
    internal const string FnHoldKey = "fnhold", LightScreenKey = "lightscreen", AmbientKey = "ambient", LightsWindowKey = "lightswindow", LightsTrayKey = "lightstray", LightsLevelsKey = "lightslevels", LightsFoldedKey = "lightsfolded", KeyLayoutKey = "keylayout", BoostFloorKey = "boostfloor", BoostTargetKey = "boosttarget", BoostWhiteKey = "boostwhite", BoostBrightKey = "boostbright";
    internal const string HwinfoKey = "hwinfo", BatterySinceStartKey = "batterysincestart", WarrantyStartKey = "warrantystart", WarrantyEndKey = "warrantyend";
    internal const string KeepAwakeKey = "keepawake", KeepAwakeBatteryKey = "keepawakebattery", KeepAwakePinKey = "keepawakepin";
    internal const string ExcludedRatesKey = "excludedrates", SyncBrightnessKey = "syncbrightness", GameBalanceKey = "gamebalance";
    internal const string TempUnitKey = "tempunit";

    internal static readonly string[] DefaultMetrics = ["cpu.temp", "cpu.load", "gpu.temp", "gpu.load", "cooler.speed"];

    /// One read of the file: every value with its default.
    internal sealed record Values(
        bool Readout, bool Alerts, string[] Metrics, int FontSize, int? OffsetFromRight,
        int CpuWarn, int CpuHot, int GpuWarn, int GpuHot,
        bool AlertCpu, int AlertCpuTemp, bool AlertGpu, int AlertGpuTemp, int AlertSeconds, bool AlertStability,
        DateTimeOffset? StabilityAck, DateTimeOffset? StabilityNotified, int SpikeJump, int SpikeHot,
        bool AlertDrives = true, long DrivesNotified = 0,
        // THERM-43: the cooler's hotkeys (off by default) and their shortcuts (THRM's defaults).
        bool CoolerHotkeys = false, string HotkeyGear = FileExplorer.Thermals.CoolerHotkeys.GearDefault, string HotkeyAuto = FileExplorer.Thermals.CoolerHotkeys.AutoDefault,
        string HotkeyCurve = FileExplorer.Thermals.CoolerHotkeys.CurveDefault,
        bool Rtss = false, int RtssInterval = 1000, bool RtssCustom = false, int RtssX = 0, int RtssY = 0, bool CoolerAccent = false,
        // LN-13: ctrl, shift, alt: while one is held, Fn lock is released. The helper listens; empty is off.
        string FnHold = "",
        // LN-14: an effect shows the screen's colours, so the helper reads them; the stronger colours' values (the toolkit's defaults).
        bool LightScreen = false, int BoostFloor = 20, int BoostTarget = 80, int BoostWhite = 224, int BoostBright = 50,
        // LN-12: ansi, iso or jis as chosen by hand; empty follows the keyboard.
        string KeyLayout = "",
        // LN-23..LN-25: battery on-battery-since switch, cached warranty dates (never the serial number), HWiNFO sensors.
        bool BatterySinceStart = false, string WarrantyStart = "", string WarrantyEnd = "", bool Hwinfo = false,
        // OSD-02: display temperature unit ("c" or "f"; changes display only).
        bool Fahrenheit = false,
        // GPU-03, MODE-03, MODE-04: keep dGPU awake, left-out refresh rates, brightness sync across power plans.
        bool KeepAwake = false, bool KeepAwakeBattery = false, string KeepAwakePin = "",
        string ExcludedRates = "", bool SyncBrightness = false,
        // MODE-01: the helper reports the running game to the service (a copy of the service's own switch).
        bool GameBalance = false,
        // AMB-10: Pathweft's own ambient light engine runs.
        bool Ambient = false,
        // AMB-53, AMB-54: the lights end with Pathweft's window; a double click on the icon opens their page; quick controls open with
        // their levels, of which those of the single lights can be folded.
        bool LightsWindow = false, bool LightsTray = false, bool LightsLevels = false, bool LightsFolded = false)
    {
        internal (int Warn, int Hot)? Thresholds(string metric) => metric switch
        {
            "cpu.temp" => (CpuWarn, CpuHot),
            "gpu.temp" => (GpuWarn, GpuHot),
            _ => null,
        };
    }

    internal static Values Read()
    {
        var map = ReadMap();
        int Int(string name, int fallback, int min, int max) => map.TryGetValue(name, out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? Math.Clamp(v, min, max) : fallback;
        bool Bool(string name, bool fallback) => map.TryGetValue(name, out var s) ? s == "1" : fallback;
        DateTimeOffset? Time(string name) => map.TryGetValue(name, out var s) && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;
        string[] metrics = map.TryGetValue("metrics", out var m)
            ? m.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(id => ThermalsMetrics.All.Any(x => x.Id == id)).Distinct().ToArray()
            : DefaultMetrics;
        if (metrics.Length == 0) metrics = DefaultMetrics;
        int? offset = map.TryGetValue("offset", out var o) && int.TryParse(o, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ov) && ov >= 0 ? ov : null;
        return new(
            Bool("readout", false), Bool("alerts", false), metrics, Int("fontsize", 12, 9, 16), offset,
            Int("cpuwarn", 75, 40, 110), Int("cpuhot", 85, 40, 110), Int("gpuwarn", 75, 40, 110), Int("gpuhot", 83, 40, 110),
            Bool("alertcpu", true), Int("alertcputemp", 88, 50, 110), Bool("alertgpu", true), Int("alertgputemp", 85, 50, 110),
            Int("alertseconds", 10, 1, 600), Bool("alertstability", true), Time("stabilityack"), Time("stabilitynotified"),
            Int("spikejump", 10, 3, 40), Int("spikehot", 85, 50, 110),
            // THERM-37: a drive's media error count rising, and the last service event already told.
            Bool("alertdrives", true), map.TryGetValue("drivesnotified", out var dn) && long.TryParse(dn, NumberStyles.Integer, CultureInfo.InvariantCulture, out long seen) && seen >= 0 ? seen : 0,
            Bool("coolerhotkeys", false), Shortcut(CoolerHotkeys.GearKey, CoolerHotkeys.GearDefault), Shortcut(CoolerHotkeys.AutoKey, CoolerHotkeys.AutoDefault),
            Shortcut(CoolerHotkeys.CurveKey, CoolerHotkeys.CurveDefault), Bool("rtss", false),
            Int("rtssinterval", 1000, 0, int.MaxValue) is 250 or 500 or 1000 or 2000 ? Int("rtssinterval", 1000, 0, int.MaxValue) : 1000,
            Bool("rtsscustom", false), Int("rtssx", 0, -1000, 1000), Int("rtssy", 0, -1000, 1000), Bool("cooleraccent", false),
            map.TryGetValue(FnHoldKey, out var hold) ? string.Join(",", new[] { "ctrl", "shift", "alt" }.Intersect(hold.Split(',', StringSplitOptions.TrimEntries))) : "",
            Bool(LightScreenKey, false), Int(BoostFloorKey, 20, 0, 254), Int(BoostTargetKey, 80, 1, 255), Int(BoostWhiteKey, 224, 0, 255), Int(BoostBrightKey, 50, 0, 100),
            map.TryGetValue(KeyLayoutKey, out var layout) && layout is "ansi" or "iso" or "jis" ? layout : "",
            Bool(BatterySinceStartKey, false),
            map.TryGetValue(WarrantyStartKey, out var ws) ? ws : "",
            map.TryGetValue(WarrantyEndKey, out var we) ? we : "",
            Bool(HwinfoKey, false),
            map.TryGetValue(TempUnitKey, out var tu) && tu.Equals("f", StringComparison.OrdinalIgnoreCase),
            Bool(KeepAwakeKey, false),
            Bool(KeepAwakeBatteryKey, false),
            map.TryGetValue(KeepAwakePinKey, out var pin) && pin is "lowest" or "highest" ? pin : "",
            map.TryGetValue(ExcludedRatesKey, out var exRates) ? exRates : "",
            Bool(SyncBrightnessKey, false),
            Bool(GameBalanceKey, false),
            Bool(AmbientKey, false),
            Bool(LightsWindowKey, false), Bool(LightsTrayKey, false), Bool(LightsLevelsKey, false), Bool(LightsFoldedKey, false));
        // THRM normalizeHotkeyConfig: a shortcut that doesn't parse goes back to its default.
        string Shortcut(string name, string fallback) => map.TryGetValue(name, out var s) && CoolerHotkeys.Parse(s) != null ? s : fallback;
    }

    static Dictionary<string, string> ReadMap()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string[] lines;
        try { lines = File.ReadAllLines(FilePath); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return values; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // being replaced this moment: once more, else the defaults until the watcher reports it
            try { Thread.Sleep(50); lines = File.ReadAllLines(FilePath); }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException) { return values; }
        }
        foreach (var line in lines)
            if (!line.StartsWith('#') && line.IndexOf('=') is int at and > 0) values[line[..at].Trim()] = line[(at + 1)..].Trim();
        return values;
    }

    /// Changes several values at once (null removes one, so its default applies).
    internal static void Set(params (string Name, string Value)[] changes)
    {
        lock (gate)
        {
            var values = ReadMap();
            foreach (var (name, value) in changes) if (value == null) values.Remove(name); else values[name] = value;
            Directory.CreateDirectory(Settings.Dir);
            var lines = new List<string> { "# Pathweft's thermals settings (Settings → Thermals)." };
            lines.AddRange(values.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase).Select(v => v.Key + "=" + v.Value));
            string temp = FilePath + ".tmp";
            File.WriteAllLines(temp, lines);
            File.Move(temp, FilePath, overwrite: true);
        }
    }

    internal static void Set(string name, string value) => Set((name, value));
    internal static void Set(string name, int value) => Set((name, value.ToString(CultureInfo.InvariantCulture)));
    internal static void Set(string name, bool value) => Set((name, value ? "1" : "0"));
    internal static void SetTime(string name, DateTimeOffset value) => Set((name, value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)));
}

/// THERM-05: the helper follows a change to thermals.txt at once; each burst of changes is reported once, on the thread
/// that made the watcher (as StartMenuSettingsWatcher).
internal sealed class ThermalsSettingsWatcher : IDisposable
{
    readonly System.Windows.Threading.DispatcherTimer settle;
    readonly FileSystemWatcher file;

    internal ThermalsSettingsWatcher(Action changed, string fileName = ThermalsSettings.FileName)
    {
        settle = new() { Interval = TimeSpan.FromMilliseconds(250) };
        settle.Tick += (_, _) => { settle.Stop(); changed(); };
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        void Poke() => dispatcher.BeginInvoke(() => { settle.Stop(); settle.Start(); });
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            file = new FileSystemWatcher(Settings.Dir, fileName) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
            file.Changed += (_, _) => Poke(); file.Created += (_, _) => Poke(); file.Renamed += (_, _) => Poke(); file.Deleted += (_, _) => Poke();
            file.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { file = null; }
    }

    public void Dispose() { settle.Stop(); file?.Dispose(); }
}
