// THERM-23/THERM-32: a laptop's own CPU and GPU fan speeds, ported from THRM internal/laptopfan (https://github.com/TIANLI0/THRM
// at 655646e): the first of THRM's readers that answers is kept, in THRM's order: Uniwill (AcpiTest_MULong GetSetULong reading
// the embedded controller), ASUS (AsusAtkWmi_WMNB DSTS), older Lenovo (LENOVO_FAN_METHOD Fan_GetCurrentFanSpeed) and current
// Lenovo (LENOVO_OTHER_METHOD GetFeatureValue). Every reader only reads: no Set method, and Uniwill's function code 1 is a read.
// Lenovo fans keep their maximum from LENOVO_FAN_TABLE_DATA. Cooler/LaptopFans.cs writes the Lenovo fan table (THERM-24).
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Text.Json.Nodes;

namespace Pathweft.Hardware;

/// A call to a root\WMI class's first instance with one input; WmiUnavailableException when the class, an instance or the
/// method is missing (the normal answer on another make of laptop), any other exception when the call failed.
internal interface IWmiCall
{
    uint Call(string className, string method, string inputName, object input, string outputName);
    /// LENOVO_FAN_TABLE_DATA: each fan's highest maximum by Fan_Id (1 CPU, 2 GPU); empty where the firmware has no table.
    Dictionary<int, float> LenovoMax();
    /// After a failed call: the cached instances are dropped and found again (THRM closes its WMI session).
    void Reset();
}

internal sealed class WmiUnavailableException(string message) : Exception(message);

internal sealed class LaptopFanReader
{
    public const int MaxRpm = 12000, MaxFailures = 3;
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2), RetryBase = TimeSpan.FromSeconds(30), RetryMax = TimeSpan.FromMinutes(10);

    private sealed record Backend(string Name, bool Lenovo, Func<IWmiCall, (int Cpu, int? Gpu)> Read);

    /// THRM fanBackends, in its order.
    private static readonly Backend[] Backends =
    [
        new("Uniwill WMI EC", false, Uniwill),
        new("ASUS ATK WMI", false, Asus),
        new("Lenovo WMI", true, LenovoOlder),
        new("Lenovo WMI (current)", true, LenovoCurrent),
    ];

    private readonly IWmiCall wmi;
    private readonly ServiceLog log;
    private readonly Func<TimeSpan> now;
    private int backend = -1, failures;
    private bool unsupported, stamped;
    private TimeSpan lastRead, retryAt;
    private Dictionary<int, float> max;
    private Fan[] last = [];

    public LaptopFanReader(IWmiCall wmi, ServiceLog log, Func<TimeSpan> now = null)
    {
        this.wmi = wmi;
        this.log = log;
        long start = Stopwatch.GetTimestamp();
        this.now = now ?? (() => Stopwatch.GetElapsedTime(start));
    }

    /// The reader in use; null while probing or when none answers.
    public string BackendName => backend >= 0 ? Backends[backend].Name : null;

    /// The fans' speeds, read at most every two seconds; empty while no reader answers.
    public Fan[] Read()
    {
        if (unsupported) return [];
        var t = now();
        if (stamped && t - lastRead < Every) return last;
        stamped = true;
        lastRead = t;
        return last = ReadNow(t);
    }

    private Fan[] ReadNow(TimeSpan t)
    {
        // THRM read: the kept reader only; three failures in a row wait 30 s, doubling up to 10 min (after a wake WMI often
        // fails for a few seconds, so the fans are not given up for the run).
        if (backend >= 0)
        {
            if (t < retryAt) return [];
            var kept = Backends[backend];
            try
            {
                var speeds = Run(kept);
                failures = 0;
                retryAt = TimeSpan.Zero;
                return Fans(kept, speeds);
            }
            catch (Exception ex) when (Failed(ex))
            {
                failures++;
                if (failures >= MaxFailures)
                {
                    var delay = RetryDelay(failures);
                    retryAt = t + delay;
                    if (failures == MaxFailures) log?.Write($"Laptop fans: {kept.Name} failed {MaxFailures} times in a row; trying again in {delay.TotalSeconds:0} s: {ex.Message}");
                }
                return [];
            }
        }
        // THRM probing: each reader in turn; the first that answers is kept.
        string lastError = null;
        for (int i = 0; i < Backends.Length; i++)
        {
            try
            {
                var speeds = Run(Backends[i]);
                backend = i;
                failures = 0;
                log?.Write($"Laptop fans: reading through {Backends[i].Name}.");
                return Fans(Backends[i], speeds);
            }
            catch (Exception ex) when (Failed(ex)) { lastError = ex.Message; }
        }
        if (++failures >= MaxFailures)
        {
            unsupported = true;
            log?.Write("Laptop fans: no supported fan interface on this PC: " + lastError);
        }
        return [];
    }

    private static bool Failed(Exception ex) => ex is not (OutOfMemoryException or StackOverflowException);

    private (int Cpu, int? Gpu) Run(Backend b)
    {
        try
        {
            var speeds = b.Read(wmi);
            // THRM validateSpeeds.
            if (speeds.Cpu > MaxRpm || speeds.Gpu > MaxRpm) throw new InvalidDataException($"fan speed out of range: {speeds.Cpu}/{speeds.Gpu}");
            return speeds;
        }
        catch (Exception ex) when (ex is not WmiUnavailableException && Failed(ex))
        {
            // THRM comWorker: any failure but a missing class drops the connection; the next call finds the instances again.
            wmi.Reset();
            throw;
        }
    }

    /// THRM lockedBackendRetryDelay.
    internal static TimeSpan RetryDelay(int failures)
    {
        var delay = RetryBase;
        for (int i = MaxFailures; i < failures && delay < RetryMax; i++) delay *= 2;
        return delay < RetryMax ? delay : RetryMax;
    }

    private Fan[] Fans(Backend b, (int Cpu, int? Gpu) speeds)
    {
        if (b.Lenovo && max == null)
        {
            try { max = wmi.LenovoMax(); }
            catch (Exception ex) when (Failed(ex)) { max = []; }
        }
        float? Top(int id) => b.Lenovo && max.TryGetValue(id, out float top) ? top : null;
        var fans = new List<Fan> { new("CPU fan", speeds.Cpu, Top(1)) };
        if (speeds.Gpu is int gpu) fans.Add(new("GPU fan", gpu, Top(2)));
        return fans.ToArray();
    }

    /// THRM readUniwillFanSpeeds: big-endian 16-bit registers 0x0464 (CPU) and 0x046C (GPU); one call returns EC[addr] in the
    /// low byte and EC[addr+1] above it. Input byte 5 is the function code, 1 = read.
    private static (int, int?) Uniwill(IWmiCall wmi)
    {
        int Register(ulong address)
        {
            uint value = wmi.Call("AcpiTest_MULong", "GetSetULong", "Data", address | 1UL << 40, "Return");
            if (value == 0xFEFEFEFE) throw new InvalidOperationException($"EC read error at 0x{address:X4}");
            return (int)(value & 0xff) << 8 | (int)(value >> 8 & 0xff);
        }
        return (Register(0x0464), Register(0x046C));
    }

    /// THRM readAsusFanSpeeds: DSTS 0x00110013 (CPU) and 0x00110014 (GPU); bit 0x10000 says the fan exists, the low 16 bits
    /// are hundreds of RPM, 0xFFFF is an error. The GPU fan may be missing.
    private static (int, int?) Asus(IWmiCall wmi)
    {
        int Fan(uint device)
        {
            uint status = wmi.Call("AsusAtkWmi_WMNB", "DSTS", "Device_ID", device, "device_status");
            if ((status & 0x10000) == 0) throw new InvalidOperationException($"DSTS 0x{device:X8}: no such fan");
            uint value = status & 0xffff;
            if (value == 0xffff) throw new InvalidOperationException($"DSTS 0x{device:X8}: invalid speed");
            return (int)value * 100;
        }
        int cpu = Fan(0x00110013);
        int? gpu;
        try { gpu = Fan(0x00110014); }
        catch (Exception ex) when (ex is not WmiUnavailableException && Failed(ex)) { gpu = null; }
        return (cpu, gpu);
    }

    /// THRM readLenovoFanSpeedsLegacy: Fan_GetCurrentFanSpeed with FanID 0 (CPU) and 1 (GPU); the GPU fan may be missing.
    private static (int, int?) LenovoOlder(IWmiCall wmi)
    {
        int cpu = (int)wmi.Call("LENOVO_FAN_METHOD", "Fan_GetCurrentFanSpeed", "FanID", 0u, "CurrentFanSpeed");
        int? gpu;
        try { gpu = (int)wmi.Call("LENOVO_FAN_METHOD", "Fan_GetCurrentFanSpeed", "FanID", 1u, "CurrentFanSpeed"); }
        catch (Exception ex) when (ex is not WmiUnavailableException && Failed(ex)) { gpu = null; }
        return (cpu, gpu);
    }

    /// THRM readLenovoFanSpeedsModern: GetFeatureValue 0x04030001 (CPU) and 0x04030002 (GPU); the GPU fan may be missing.
    private static (int, int?) LenovoCurrent(IWmiCall wmi)
    {
        int cpu = (int)wmi.Call("LENOVO_OTHER_METHOD", "GetFeatureValue", "IDs", 0x04030001u, "Value");
        int? gpu;
        try { gpu = (int)wmi.Call("LENOVO_OTHER_METHOD", "GetFeatureValue", "IDs", 0x04030002u, "Value"); }
        catch (Exception ex) when (ex is not WmiUnavailableException && Failed(ex)) { gpu = null; }
        return (cpu, gpu);
    }
}

/// root\WMI through System.Management. Each call runs on a pool thread and is given up after 5 s (THRM comCallTimeout): a
/// stuck provider after a wake must not stop the sampling.
internal sealed class ManagementWmiCall : IWmiCall
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private readonly object sync = new();
    private readonly Dictionary<string, ManagementObject> instances = new(StringComparer.Ordinal);

    public uint Call(string className, string method, string inputName, object input, string outputName)
    {
        var call = Task.Run(() =>
        {
            var instance = Instance(className);
            ManagementBaseObject parameters;
            try { parameters = instance.GetMethodParameters(method); }
            catch (ManagementException ex) when (Missing(ex)) { throw new WmiUnavailableException($"{className} has no {method}"); }
            using (parameters)
            {
                parameters[inputName] = input;
                using var output = instance.InvokeMethod(method, parameters, new InvokeMethodOptions(null, Timeout))
                    ?? throw new InvalidOperationException($"{method} returned nothing");
                return ToUInt(output[outputName]);
            }
        });
        try
        {
            if (!call.Wait(Timeout)) throw new TimeoutException($"{className}.{method} did not answer within 5 s");
            return call.Result;
        }
        catch (AggregateException ex) when (ex.InnerException != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private ManagementObject Instance(string className)
    {
        lock (sync)
        {
            if (instances.TryGetValue(className, out var cached)) return cached;
            try
            {
                using var type = new ManagementClass(@"root\WMI", className, null);
                using var all = type.GetInstances();
                var first = all.Cast<ManagementObject>().FirstOrDefault() ?? throw new WmiUnavailableException(className + " has no instance");
                instances[className] = first;
                return first;
            }
            catch (ManagementException ex) when (Missing(ex)) { throw new WmiUnavailableException(className + " is not available"); }
        }
    }

    private static bool Missing(ManagementException ex) => ex.ErrorCode is ManagementStatus.InvalidClass or ManagementStatus.InvalidNamespace
        or ManagementStatus.NotFound or ManagementStatus.InvalidMethod or ManagementStatus.MethodNotImplemented or ManagementStatus.NotSupported;

    internal static uint ToUInt(object value) => value switch
    {
        uint u => u,
        int i => unchecked((uint)i),
        ulong l => unchecked((uint)l),
        long l => unchecked((uint)l),
        ushort s => s,
        short s => unchecked((uint)s),
        byte b => b,
        sbyte b => unchecked((uint)b),
        string s => unchecked((uint)ulong.Parse(s, CultureInfo.InvariantCulture)),
        null => throw new InvalidOperationException("the output is empty"),
        _ => Convert.ToUInt32(value, CultureInfo.InvariantCulture),
    };

    public Dictionary<int, float> LenovoMax()
    {
        var max = new Dictionary<int, float>();
        try
        {
            using var tables = new ManagementObjectSearcher(@"root\WMI", "SELECT Fan_Id, CurrentFanMaxSpeed FROM LENOVO_FAN_TABLE_DATA");
            foreach (ManagementObject row in tables.Get())
                using (row)
                    if (Convert.ToInt32(row["Fan_Id"], CultureInfo.InvariantCulture) is int id && Convert.ToSingle(row["CurrentFanMaxSpeed"], CultureInfo.InvariantCulture) is float top and > 0)
                        max[id] = Math.Max(max.GetValueOrDefault(id), top);
        }
        catch (ManagementException) { }
        return max;
    }

    public void Reset()
    {
        lock (sync)
        {
            foreach (var instance in instances.Values) instance.Dispose();
            instances.Clear();
        }
    }
}

/// Verification (console mode, --fan-wmi-fake): a JSON table in place of root\WMI. "methods" maps "Class.Method" to an object
/// of input (decimal) to output (a number, or "error" for a failed call); a class missing from it is not on this PC.
/// "lenovo_max" maps Fan_Id to a maximum; "skew_s" moves the reader's clock forward. Each call is appended to <file>.calls.
internal sealed class FakeWmiCall(string file) : IWmiCall
{
    private JsonObject Load()
    {
        try { return JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject(); }
        catch (IOException) { return new JsonObject(); }
    }

    public TimeSpan Skew => Load()["skew_s"] is JsonValue v && v.TryGetValue(out double s) ? TimeSpan.FromSeconds(s) : TimeSpan.Zero;

    public uint Call(string className, string method, string inputName, object input, string outputName)
    {
        string key = Convert.ToString(input, CultureInfo.InvariantCulture);
        File.AppendAllText(file + ".calls", $"{className}.{method} {key}{Environment.NewLine}");
        if (Load()["methods"]?[className + "." + method] is not JsonObject table) throw new WmiUnavailableException(className + " is not available");
        return table[key] switch
        {
            JsonValue v when v.TryGetValue(out long n) => unchecked((uint)n),
            _ => throw new InvalidOperationException($"{className}.{method} failed for {key}"),
        };
    }

    public Dictionary<int, float> LenovoMax() =>
        (Load()["lenovo_max"] as JsonObject)?.Where(p => int.TryParse(p.Key, out _) && p.Value is JsonValue)
            .ToDictionary(p => int.Parse(p.Key, CultureInfo.InvariantCulture), p => p.Value.GetValue<float>()) ?? [];

    public void Reset() { }
}
