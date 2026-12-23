// THERM-24: a Lenovo laptop's own fans follow the cooler (an option, off by default). The firmware's WMI interface
// (root\WMI, administrators and LocalSystem only) holds a fan table of ten levels that applies in the Custom power mode:
// LENOVO_FAN_METHOD Fan_Get_Table / Fan_Set_Table, LENOVO_FAN_TABLE_DATA (each level's speed per fan and mode) and
// LENOVO_GAMEZONE_DATA GetSmartFanMode. Pathweft never switches the power mode: the table is written only while the
// laptop is already in Custom mode, and the table found before is written back when following stops.
using System.Diagnostics;
using System.Management;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pathweft.Hardware.Cooler;

/// One laptop fan: its maximum speed, the speed of each of the ten table levels in Custom mode, and the temperature (°C)
/// of its own sensor at each of the ten points (SensorTable_Data; null when the firmware gives none).
internal sealed record LaptopFan(int Id, int MaxRpm, int[] LevelRpm, int[] Points = null);

internal interface ILaptopFirmware : IDisposable
{
    bool Supported { get; }
    /// The power mode (SmartFanMode): 1 Quiet, 2 Balance, 3 Performance, 255 Custom.
    int PowerMode();
    LaptopFan[] Fans();
    /// The ten levels now in force, or null when the firmware does not report them.
    int[] Table();
    void SetTable(int[] levels);
}

internal sealed class NoLaptopFirmware : ILaptopFirmware
{
    public bool Supported => false;
    public int PowerMode() => 0;
    public LaptopFan[] Fans() => [];
    public int[] Table() => null;
    public void SetTable(int[] levels) => throw new InvalidOperationException("no laptop fan interface");
    public void Dispose() { }
}

internal sealed class WmiLaptopFirmware : ILaptopFirmware
{
    private bool? supported;

    public bool Supported
    {
        get
        {
            if (supported is bool known) return known;
            try
            {
                using var methods = new ManagementClass(@"root\WMI", "LENOVO_FAN_METHOD", null);
                using var any = methods.GetInstances().Cast<ManagementObject>().FirstOrDefault();
                supported = any != null;
            }
            catch (ManagementException) { supported = false; }
            catch (UnauthorizedAccessException) { return false; } // not known yet: no rights in this process
            return supported.Value;
        }
    }

    private static ManagementObject First(string cls)
    {
        using var c = new ManagementClass(@"root\WMI", cls, null);
        return c.GetInstances().Cast<ManagementObject>().FirstOrDefault() ?? throw new InvalidOperationException(cls + " has no instance");
    }

    public int PowerMode()
    {
        using var zone = First("LENOVO_GAMEZONE_DATA");
        using var output = zone.InvokeMethod("GetSmartFanMode", null, null);
        return Convert.ToInt32(output?["Data"]);
    }

    public LaptopFan[] Fans()
    {
        var rows = new List<(int Mode, int Fan, int Max, int Min, int[] Levels, int Sensor, int[] Points)>();
        using (var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM LENOVO_FAN_TABLE_DATA"))
            foreach (ManagementObject row in searcher.Get())
                using (row)
                {
                    int[] levels = row["FanTable_Data"] is Array data ? data.Cast<object>().Select(Convert.ToInt32).ToArray() : [];
                    int length = row["FanTable_Len"] is object l ? Convert.ToInt32(l) : levels.Length;
                    int[] points = row["SensorTable_Data"] is Array sensor ? sensor.Cast<object>().Select(Convert.ToInt32).ToArray() : [];
                    rows.Add((Convert.ToInt32(row["Mode"]), Convert.ToInt32(row["Fan_Id"]), Convert.ToInt32(row["CurrentFanMaxSpeed"]),
                        Convert.ToInt32(row["CurrentFanMinSpeed"]), levels.Take(Math.Clamp(length, 0, levels.Length)).ToArray(),
                        row["Sensor_ID"] is object id ? Convert.ToInt32(id) : 0, points));
                }
        var custom = rows.Where(r => r.Mode == 255).ToList();
        if (custom.Count == 0) custom = rows;
        return custom.GroupBy(r => r.Fan).Select(g =>
        {
            var r = g.First();
            // A fan has a row per sensor; its own chip's row has ten real temperatures (others pad with 127).
            int[] points = g.OrderByDescending(x => x.Sensor).Select(x => LaptopFollow.Points(x.Points)).FirstOrDefault(p => p != null);
            return new LaptopFan(r.Fan, r.Max, LaptopFollow.Levels(r.Levels, r.Min, r.Max), points);
        }).Where(f => f.MaxRpm > 0).OrderBy(f => f.Id).ToArray();
    }

    public int[] Table()
    {
        using var method = First("LENOVO_FAN_METHOD");
        using var input = method.GetMethodParameters("Fan_Get_Table");
        input["FanID"] = (byte)1;
        input["SensorID"] = (byte)1;
        using var output = method.InvokeMethod("Fan_Get_Table", input, null);
        int[] table = output?["FanTable"] is Array a ? a.Cast<object>().Select(Convert.ToInt32).ToArray() : null;
        return LaptopFollow.Valid(table, LaptopFollow.OlderMinimum) ? table[..10] : null;
    }

    public void SetTable(int[] levels)
    {
        using var method = First("LENOVO_FAN_METHOD");
        using var input = method.GetMethodParameters("Fan_Set_Table");
        input["FanTable"] = LaptopFollow.Encode(levels);
        using var _ = method.InvokeMethod("Fan_Set_Table", input, null);
    }

    public void Dispose() { }
}

/// Verification's stand-in (console mode, --laptop-fake): the firmware state lives in a JSON file the test can change
/// (mode, fans, table); every write updates the table there and appends the 64-byte frame to <file>.log.
internal sealed class FakeLaptopFirmware(string file) : ILaptopFirmware
{
    private readonly object sync = new();

    private JsonObject State()
    {
        lock (sync) return JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? throw new InvalidOperationException("fake laptop state is not an object");
    }

    public bool Supported => File.Exists(file);
    public int PowerMode() => (int)State()["mode"];

    public LaptopFan[] Fans() => State()["fans"] is JsonArray fans
        ? fans.OfType<JsonObject>().Select(f => new LaptopFan((int)f["id"], (int)f["max"], f["levels"].AsArray().Select(x => (int)x).ToArray(),
            LaptopFollow.Points(f["points"]?.AsArray().Select(x => (int)x).ToArray()))).ToArray()
        : [];

    public int[] Table()
    {
        int[] table = State()["table"]?.AsArray().Select(x => (int)x).ToArray();
        return LaptopFollow.Valid(table, LaptopFollow.OlderMinimum) ? table : null;
    }

    public void SetTable(int[] levels)
    {
        byte[] frame = LaptopFollow.Encode(levels);
        lock (sync)
        {
            var state = JsonNode.Parse(File.ReadAllText(file)).AsObject();
            state["table"] = new JsonArray(levels.Select(l => (JsonNode)l).ToArray());
            state["writes"] = ((int?)state["writes"] ?? 0) + 1;
            File.WriteAllText(file, state.ToJsonString());
            File.AppendAllText(file + ".log", Convert.ToHexString(frame) + "\n");
        }
    }

    public void Dispose() { }
}

/// Runs on the cooler's control thread only; Snapshot() is safe from the pipe threads.
internal sealed class LaptopFollow : IDisposable
{
    /// The lowest level the firmware accepts at each of the ten points.
    public static readonly int[] Minimum = [1, 1, 1, 1, 1, 1, 1, 1, 3, 5];
    public static readonly int[] Default = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
    public const int Custom = 255;
    private static readonly string[] OtherWriters = ["Lenovo Legion Toolkit"];

    private readonly ILaptopFirmware firmware;
    private readonly ServiceLog log;
    private readonly object sync = new();
    private LaptopFan[] fans;
    private int[] saved, written;
    private bool readback = true, checkedReadback, ours;
    private long nextMode, nextCheck, nextOthers, lastWrite;
    private string state = "off", error, lastLogged;
    private int level = -1, mode = -1;
    private bool othersRunning, perChip;

    private readonly string savedPath;

    /// savedPath keeps the table found before following started (THERM-25), so a service restart while Pathweft's table
    /// is in the firmware still restores the laptop's own table, not Pathweft's.
    public LaptopFollow(ILaptopFirmware firmware, ServiceLog log, string savedPath = null)
    {
        this.firmware = firmware;
        this.log = log;
        this.savedPath = savedPath;
        if (LoadSaved() is int[] earlier) { saved = earlier; ours = true; }
    }

    public bool Supported => firmware.Supported;

    /// Pathweft's table is in the firmware and the cooler drives it.
    public bool Following { get { lock (sync) return state == "following"; } }

    private int[] LoadSaved()
    {
        try
        {
            if (savedPath == null || !File.Exists(savedPath)) return null;
            int[] table = JsonSerializer.Deserialize<int[]>(File.ReadAllText(savedPath));
            return Valid(table, OlderMinimum) ? table[..10] : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private void StoreSaved(int[] table)
    {
        if (savedPath == null) return;
        try
        {
            if (table == null) File.Delete(savedPath);
            else File.WriteAllText(savedPath, JsonSerializer.Serialize(table));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Write("Laptop fans: keeping the earlier table failed: " + ex.Message); }
    }

    /// A table Pathweft writes: every point at the same level, or the firmware's minimum where that is higher.
    internal static bool Flat(int[] table) => Valid(table) && Enumerable.Range(1, 10).Any(l => table.Take(10).SequenceEqual(TableFor(l)));

    public object Snapshot()
    {
        lock (sync)
            return firmware.Supported || state != "off"
                ? new { supported = firmware.Supported, state, level = level > 0 ? level : (int?)null, power_mode = mode > 0 ? mode : (int?)null,
                    other_writer = othersRunning, error, per_chip = perChip && written != null, table = written }
                : null;
    }

    private void Set(string next, string message = null)
    {
        lock (sync) { state = next; error = message; }
        if (message != null && message != lastLogged) log.Write("Laptop fans: " + message);
        lastLogged = message;
    }

    /// The ten table levels for a cooler speed: the cooler's share of its top speed, applied to each laptop fan's maximum,
    /// then the level whose speed is nearest to that (the faster one on a tie), the highest over the fans; never below the
    /// firmware's minimum at any point. Nearest, not the first level at or above it: Lenovo's top two levels are far apart
    /// (4,400 and 5,100 RPM), so rounding up ran the fans at full speed whenever the cooler passed 86% (THERM-24, S205).
    internal static int LevelFor(int coolerRpm, int coolerTop, LaptopFan[] fans)
    {
        if (coolerRpm <= 0 || coolerTop <= 0 || fans.Length == 0) return 1;
        double share = (double)coolerRpm / coolerTop;
        int result = 1;
        foreach (var fan in fans)
            if (fan.LevelRpm.Length > 0) result = Math.Max(result, Nearest(fan, share));
        return Math.Clamp(result, 1, 10);
    }

    /// The level (1..10) whose speed is nearest to a share of the fan's maximum, the faster one on a tie.
    private static int Nearest(LaptopFan fan, double share)
    {
        double wanted = Math.Clamp(share, 0, 1) * fan.MaxRpm;
        int best = 0;
        for (int i = 1; i < fan.LevelRpm.Length; i++)
            if (Math.Abs(fan.LevelRpm[i] - wanted) <= Math.Abs(fan.LevelRpm[best] - wanted)) best = i;
        return Math.Clamp(best + 1, 1, 10);
    }

    /// Ten real sensor temperatures (1..126 °C, never falling), else null: the firmware pads unused points with 127.
    internal static int[] Points(int[] data) =>
        data is { Length: >= 10 } && data.Take(10).All(t => t is > 0 and < 127) && data.Take(9).Zip(data.Skip(1).Take(9)).All(p => p.First <= p.Second) ? data[..10] : null;

    /// THERM-24 (S207): each laptop fan by its own chip. The table is one list of ten levels for both fans, and each fan
    /// reaches point i when its own sensor reaches its temperature there (one fan's points are the CPU's, the other's the
    /// GPU's). At each point the level is the nearest to the cooler curve's speed at that temperature as a share of the
    /// cooler's top, applied to that fan's maximum; the faster over the fans, never falling along the table, never below the
    /// firmware's minimum. So a cool GPU's fan stays low while a hot CPU's runs fast. Null when no fan has its points.
    internal static int[] ChipTable(Func<int, int> rpmAt, int coolerTop, LaptopFan[] fans)
    {
        var withPoints = fans.Where(f => f.Points is { Length: 10 } && f.LevelRpm.Length > 0).ToArray();
        if (withPoints.Length == 0 || coolerTop <= 0) return null;
        var table = new int[10];
        for (int i = 0; i < 10; i++)
        {
            int wanted = 1;
            foreach (var fan in withPoints) wanted = Math.Max(wanted, Nearest(fan, (double)rpmAt(fan.Points[i]) / coolerTop));
            table[i] = Math.Max(Math.Max(wanted, Minimum[i]), i > 0 ? table[i - 1] : 1);
        }
        return table;
    }

    internal static int[] TableFor(int level) => Minimum.Select(m => Math.Max(m, level)).ToArray();

    /// MODE-02: the lowest table of the older laptops (Lenovo Legion Toolkit's LegacyLegion), whose fans may stop at the cool points. A table
    /// read from a firmware or kept from it may have it; what a preset may use is checked against its own platform before.
    internal static readonly int[] OlderMinimum = [0, 0, 0, 0, 0, 0, 0, 1, 3, 5];

    internal static bool Valid(int[] table) => Valid(table, Minimum);

    internal static bool Valid(int[] table, int[] minimum)
    {
        int[] floor = minimum is { Length: >= 10 } ? minimum : Minimum;
        return table is { Length: >= 10 } && table.Take(10).Select((v, i) => v >= floor[i] && v <= 10).All(ok => ok);
    }

    /// Each level's speed: the firmware's own list when it has ten rising values, else even steps from minimum to maximum.
    internal static int[] Levels(int[] data, int min, int max)
    {
        if (data is { Length: >= 10 } && data[9] > 0 && data.Take(10).Zip(data.Skip(1).Take(9)).All(p => p.First <= p.Second)) return data[..10];
        int low = Math.Max(0, min);
        return Enumerable.Range(1, 10).Select(i => low + (max - low) * i / 10).ToArray();
    }

    /// Fan_Set_Table's buffer: FSTM 1, FSID 0, FSTL 10 (uint32: the number of levels, as Lenovo Legion Toolkit sends it),
    /// then the ten levels as little-endian uint16, 64 bytes.
    internal static byte[] Encode(int[] levels)
    {
        if (!Valid(levels, OlderMinimum)) throw new ArgumentException("a fan table is ten levels up to 10, above the firmware's minimum");
        var frame = new byte[64];
        frame[0] = 1;
        frame[2] = 10;
        for (int i = 0; i < 10; i++) { frame[6 + 2 * i] = (byte)levels[i]; frame[7 + 2 * i] = (byte)(levels[i] >> 8); }
        return frame;
    }

    private static bool Due(ref long next, TimeSpan every)
    {
        long now = Stopwatch.GetTimestamp();
        if (now < next) return false;
        next = now + (long)(every.TotalSeconds * Stopwatch.Frequency);
        return true;
    }

    /// Called once a control step while the cooler is driven and the option is on. curve (the cooler's curve, its speed at a
    /// temperature) is given in curve mode: each fan then follows its own chip (ChipTable); otherwise one level for all points.
    public void Follow(int coolerRpm, int coolerTop, Func<int, int> curve = null)
    {
        try
        {
            if (!firmware.Supported) { Set("unsupported"); return; }
            if (Due(ref nextOthers, TimeSpan.FromSeconds(10)))
            {
                bool running = OtherWriters.Any(name => { var p = Process.GetProcessesByName(name); foreach (var x in p) x.Dispose(); return p.Length > 0; });
                lock (sync) othersRunning = running;
            }
            if (Due(ref nextMode, TimeSpan.FromSeconds(3)))
            {
                int now = firmware.PowerMode();
                lock (sync) mode = now;
            }
            if (mode != Custom)
            {
                // The firmware uses its own table outside Custom; ours is written again when Custom returns.
                written = null;
                lock (sync) level = -1;
                Set("needs_custom");
                return;
            }
            fans ??= firmware.Fans();
            if (fans.Length == 0) { Set("unsupported"); return; }
            int[] chip = curve != null ? ChipTable(curve, coolerTop, fans) : null;
            var table = chip ?? TableFor(LevelFor(coolerRpm, coolerTop, fans));
            lock (sync) perChip = chip != null;
            bool up = written == null || table.Where((v, i) => v > written[i]).Any(), changed = written == null || !table.SequenceEqual(written);
            bool settle = Stopwatch.GetElapsedTime(lastWrite) >= TimeSpan.FromSeconds(5);
            if (changed && (up || settle)) { Write(table, "following"); return; }
            if (written != null && Due(ref nextCheck, readback ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(60)))
            {
                // Another program (Lenovo's own tools) may write the table on its own events: put Pathweft's back.
                int[] current = readback ? firmware.Table() : null;
                if (!readback || current != null && !current.SequenceEqual(written))
                {
                    if (readback) log.Write("Laptop fans: the fan table was changed by another program; Pathweft's is applied again.");
                    Write(written, "following");
                    return;
                }
            }
            Set("following");
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or InvalidOperationException or IOException or JsonException
            or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Set("error", ex.Message);
        }
    }

    /// LN-03: the fan table of the owner's Custom preset. While Pathweft's own table is in the firmware (the fans follow the cooler) the
    /// preset's becomes the table restored afterwards (false); otherwise it is written now (true).
    public bool SetBase(int[] table, int[] minimum = null)
    {
        if (!Valid(table, minimum ?? Minimum)) throw new ArgumentException("a fan table is ten levels 0..10 above the platform's minimum");
        if (ours)
        {
            saved = table[..10];
            StoreSaved(saved);
            return false;
        }
        firmware.SetTable(table[..10]);
        if (firmware.Table() is int[] back && !back.SequenceEqual(table[..10])) throw new InvalidOperationException("the firmware did not keep the fan table");
        return true;
    }

    private void Write(int[] table, string next)
    {
        if (saved == null)
        {
            // A flat table found here is Pathweft's own from before a restart without its saved copy: never keep it as
            // the laptop's table, or a later restore would leave the fans at one fixed level.
            int[] before = firmware.Table();
            saved = before != null && !Flat(before) ? before : Default;
            StoreSaved(saved);
        }
        firmware.SetTable(table);
        ours = true;
        written = table;
        lastWrite = Stopwatch.GetTimestamp();
        nextCheck = 0;
        if (!checkedReadback)
        {
            checkedReadback = true;
            int[] back = firmware.Table();
            readback = back != null && back.SequenceEqual(table);
        }
        lock (sync) level = table.Max();
        Set(next);
    }

    /// Writes back the table found before following started (option off, cooler control off or released, safe fallback,
    /// sleep, service stop). The firmware uses the table only in Custom mode, so outside it the write waits until Custom
    /// returns (checked every few seconds while it waits).
    public void Restore(string next = "off", bool now = false)
    {
        if (now) nextMode = 0;
        written = null;
        fans = null; // read again when following starts again
        lock (sync) level = -1;
        if (ours && saved != null)
        {
            try
            {
                if (Due(ref nextMode, TimeSpan.FromSeconds(3)))
                {
                    int current = firmware.PowerMode();
                    lock (sync) mode = current;
                    if (current == Custom)
                    {
                        firmware.SetTable(saved);
                        ours = false;
                        saved = null;
                        StoreSaved(null);
                        log.Write(next == "cooler_lost" ? "Laptop fans: the cooler is gone; the laptop's own fan table is back." : "Laptop fans: the earlier fan table is back.");
                    }
                }
            }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or InvalidOperationException or IOException or JsonException
                or System.Runtime.InteropServices.COMException or ArgumentException)
            {
                Set(next, "writing the earlier table back failed: " + ex.Message);
                return;
            }
        }
        if (state != next || error != null) Set(next);
    }

    public void Dispose() { Restore(now: true); firmware.Dispose(); }
}
