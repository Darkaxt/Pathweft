// LN-23 (docs/LENOVO.md): battery reading through SetupAPI and IOCTL_BATTERY_QUERY_TAG/_INFORMATION/_STATUS,
// Lenovo's energy driver battery block (from the hardware service's laptop_status), and "on battery since" from
// System event 105. Ported from Lenovo Legion Toolkit (ab16eb1b, System/Battery.cs).
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FileExplorer.Thermals;
using Microsoft.Win32.SafeHandles;

namespace FileExplorer.Battery;

internal sealed record RawBattery(
    string Id,
    uint Capabilities,
    uint DesignedCapacity,
    uint FullChargedCapacity,
    uint DefaultAlert2,
    uint CycleCount,
    uint PowerState,
    uint Capacity,
    int Rate,
    uint EstimatedTimeSec = BatteryReader.UnknownTime);

internal sealed record LenovoBatteryBlock(double? TemperatureC, string Manufactured, string FirstUsed);

internal sealed record BatterySample(
    string Id,
    int? Percent,
    bool IsOnLine,
    bool IsCharging,
    bool IsDischarging,
    bool IsLowBattery,
    bool RelativeUnits,
    int? RateMw,
    int? MinRateMw,
    int? MaxRateMw,
    int? RemainingMwh,
    int? FullChargeMwh,
    int? DesignMwh,
    double? HealthPercent,
    int? CycleCount,
    int? TimeLeftSec,
    double? TemperatureC,
    string Manufactured,
    string FirstUsed);

internal sealed record BatterySnapshot(BatterySample[] Batteries, DateTime? OnBatterySince);

internal interface IBatterySource
{
    RawBattery[] ReadBatteries();
    DateTime? ReadOnBatterySince(bool sinceLastStartOnly);
    Task<LenovoBatteryBlock[]> ReadLenovoBlocksAsync(CancellationToken cancel);
}

internal sealed class BatteryTracker
{
    readonly Dictionary<string, (int? Min, int? Max)> rateExtremes = new(StringComparer.Ordinal);
    Task<BatterySnapshot> pending;
    readonly object gate = new();

    /// One read at a time; a late read is dropped, never queued (LN-23).
    internal async Task<BatterySnapshot> TryReadAsync(IBatterySource source, bool sinceLastStartOnly, TimeSpan timeout, CancellationToken cancel)
    {
        Task<BatterySnapshot> task;
        lock (gate)
        {
            if (pending is { IsCompleted: false }) return null;
            task = pending = Task.Run(() => ReadOnceAsync(source, sinceLastStartOnly, cancel), CancellationToken.None);
        }
        using var delayCancel = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var winner = await Task.WhenAny(task, Task.Delay(timeout, delayCancel.Token)).ConfigureAwait(false);
        if (winner != task) return null;
        delayCancel.Cancel();
        return await task.ConfigureAwait(false);
    }

    internal BatterySnapshot Evaluate(RawBattery[] raw, LenovoBatteryBlock[] blocks, DateTime? onBatterySince)
    {
        if (raw == null || raw.Length == 0)
        {
            rateExtremes.Clear();
            return new([], onBatterySince);
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var samples = new BatterySample[raw.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            var b = raw[i];
            seen.Add(b.Id);
            bool relative = (b.Capabilities & BatteryReader.CapacityRelative) != 0;
            bool onLine = (b.PowerState & BatteryReader.PowerOnLine) != 0;
            bool charging = (b.PowerState & BatteryReader.Charging) != 0;
            bool discharging = (b.PowerState & BatteryReader.Discharging) != 0;
            bool critical = (b.PowerState & BatteryReader.Critical) != 0;

            int? design = b.DesignedCapacity == BatteryReader.UnknownCapacity ? null : unchecked((int)b.DesignedCapacity);
            int? full = b.FullChargedCapacity == BatteryReader.UnknownCapacity ? null : unchecked((int)b.FullChargedCapacity);
            int? rem = b.Capacity == BatteryReader.UnknownCapacity ? null : unchecked((int)b.Capacity);
            int? percent = rem is >= 0 && full is > 0 ? Math.Clamp((int)Math.Round(rem.Value * 100.0 / full.Value), 0, 100) : null;
            double? health = full is > 0 && design is > 0 ? Math.Round(full.Value * 100.0 / design.Value, 1) : null;
            int? cycles = b.CycleCount == BatteryReader.UnknownCapacity || b.CycleCount == 0 ? null : unchecked((int)b.CycleCount);
            int? timeLeft = !onLine && b.EstimatedTimeSec != BatteryReader.UnknownTime && b.EstimatedTimeSec > 0 ? unchecked((int)b.EstimatedTimeSec) : null;
            bool low = critical || (!onLine && rem.HasValue && b.DefaultAlert2 != BatteryReader.UnknownCapacity && b.DefaultAlert2 > 0 && rem.Value <= b.DefaultAlert2);

            int? rateMw = null, minMw = null, maxMw = null;
            if (!relative && b.Rate != BatteryReader.UnknownRate)
            {
                rateMw = b.Rate;
                (minMw, maxMw) = UpdateRate(b.Id, b.Rate);
            }
            else if (relative)
            {
                rateExtremes.Remove(b.Id);
            }
            else if (rateExtremes.TryGetValue(b.Id, out var prev))
            {
                (minMw, maxMw) = prev;
            }

            var block = blocks != null && i < blocks.Length ? blocks[i] : null;
            samples[i] = new(
                b.Id, percent, onLine, charging, discharging, low, relative,
                rateMw, minMw, maxMw,
                relative ? null : rem, relative ? null : full, relative ? null : design,
                health, cycles, timeLeft,
                block?.TemperatureC, block?.Manufactured, block?.FirstUsed);
        }
        foreach (var stale in rateExtremes.Keys.Where(k => !seen.Contains(k)).ToArray()) rateExtremes.Remove(stale);
        return new(samples, onBatterySince);
    }

    (int? Min, int? Max) UpdateRate(string id, int rate)
    {
        if (rate == 0)
        {
            rateExtremes.Remove(id);
            return (null, null);
        }
        rateExtremes.TryGetValue(id, out var cur);
        if (cur.Min is not int min || cur.Max is not int max || (rate > 0 && (min < 0 || max < 0)) || (rate < 0 && (min > 0 || max > 0)))
        {
            rateExtremes[id] = (rate, rate);
            return (rate, rate);
        }
        if (Math.Abs(rate) < Math.Abs(min)) min = rate;
        if (Math.Abs(rate) > Math.Abs(max)) max = rate;
        rateExtremes[id] = (min, max);
        return (min, max);
    }

    async Task<BatterySnapshot> ReadOnceAsync(IBatterySource source, bool sinceLastStartOnly, CancellationToken cancel)
    {
        var raw = source.ReadBatteries();
        if (raw == null || raw.Length == 0)
        {
            rateExtremes.Clear();
            return new([], null);
        }
        bool anyOnBattery = raw.Any(b => (b.PowerState & BatteryReader.PowerOnLine) == 0);
        DateTime? since = anyOnBattery ? source.ReadOnBatterySince(sinceLastStartOnly) : null;
        LenovoBatteryBlock[] blocks = [];
        try { blocks = await source.ReadLenovoBlocksAsync(cancel).ConfigureAwait(false) ?? []; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or JsonException) { }
        return Evaluate(raw, blocks, since);
    }
}

internal sealed class BatteryReader : IBatterySource
{
    internal const uint UnknownCapacity = 0xFFFFFFFF;
    internal const uint UnknownTime = 0xFFFFFFFF;
    internal const int UnknownRate = unchecked((int)0x80000000);
    internal const uint CapacityRelative = 0x40000000;
    internal const uint PowerOnLine = 0x01, Discharging = 0x02, Charging = 0x04, Critical = 0x08;

    const uint IoctlBatteryQueryTag = 0x294040;
    const uint IoctlBatteryQueryInformation = 0x294044;
    const uint IoctlBatteryQueryStatus = 0x29404C;
    static readonly Guid GuidDevClassBattery = new(0x72631e54, 0x78a4, 0x11d0, 0xbc, 0xf7, 0x00, 0xaa, 0x00, 0xb7, 0xb3, 0x2a);

    internal static readonly BatteryReader Shared = new();

    public RawBattery[] ReadBatteries()
    {
        var list = new List<RawBattery>();
        foreach (string path in EnumerateBatteryPaths())
        {
            using var handle = CreateFile(path, 0xC0000000u, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (handle.IsInvalid) continue;
            uint wait = 0;
            if (!DeviceIoControl(handle, IoctlBatteryQueryTag, ref wait, 4, out uint tag, 4, out _, IntPtr.Zero) || tag == 0) continue;
            var qInfo = new BatteryQueryInformation { BatteryTag = tag, InformationLevel = 0 };
            if (!DeviceIoControl(handle, IoctlBatteryQueryInformation, ref qInfo, Marshal.SizeOf<BatteryQueryInformation>(), out BatteryInformation info, Marshal.SizeOf<BatteryInformation>(), out _, IntPtr.Zero)) continue;
            var waitStatus = new BatteryWaitStatus { BatteryTag = tag };
            if (!DeviceIoControl(handle, IoctlBatteryQueryStatus, ref waitStatus, Marshal.SizeOf<BatteryWaitStatus>(), out BatteryStatus status, Marshal.SizeOf<BatteryStatus>(), out _, IntPtr.Zero)) continue;
            uint estTime = UnknownTime;
            var qTime = new BatteryQueryInformation { BatteryTag = tag, InformationLevel = 3, AtRate = 0 };
            if (DeviceIoControl(handle, IoctlBatteryQueryInformation, ref qTime, Marshal.SizeOf<BatteryQueryInformation>(), out uint t, 4, out _, IntPtr.Zero)) estTime = t;
            list.Add(new(path, info.Capabilities, info.DesignedCapacity, info.FullChargedCapacity, info.DefaultAlert2, info.CycleCount, status.PowerState, status.Capacity, status.Rate, estTime));
        }
        return [.. list];
    }

    public DateTime? ReadOnBatterySince(bool sinceLastStartOnly)
    {
        try
        {
            var lastStart = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
            var query = new EventLogQuery("System", PathType.LogName, "*[System[EventID=105]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            using var selector = new EventLogPropertySelector(["Event/EventData/Data[@Name='AcOnline']"]);
            return ComputeOnBatterySince(ReadEvents(reader, selector), sinceLastStartOnly, lastStart);
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or IOException) { return null; }
    }

    static IEnumerable<(DateTime Time, bool AcOnline)> ReadEvents(EventLogReader reader, EventLogPropertySelector selector)
    {
        while (reader.ReadEvent() is EventLogRecord record)
        {
            using (record)
            {
                if (record.TimeCreated is not DateTime time) continue;
                var vals = record.GetPropertyValues(selector);
                if (vals.Count > 0 && vals[0] is bool acOnline) yield return (time, acOnline);
            }
        }
    }

    /// LN-23: newest first, stop at the first change to the adapter; when sinceLastStartOnly is on, ignore events before lastStart.
    internal static DateTime? ComputeOnBatterySince(IEnumerable<(DateTime Time, bool AcOnline)> newestFirst, bool sinceLastStartOnly, DateTime lastStart)
    {
        DateTime? earliest = null;
        foreach (var (time, acOnline) in newestFirst)
        {
            if (sinceLastStartOnly && time < lastStart) break;
            if (acOnline) break;
            earliest = time;
        }
        return earliest;
    }

    public async Task<LenovoBatteryBlock[]> ReadLenovoBlocksAsync(CancellationToken cancel)
    {
        var root = await LaptopClient.Pipe.RequestAsync("laptop_status", new { fresh = false }, cancel).ConfigureAwait(false);
        return ParseLenovoBlocks(root);
    }

    internal static LenovoBatteryBlock[] ParseLenovoBlocks(JsonElement? root)
    {
        if (root is not { ValueKind: JsonValueKind.Object } r || !r.TryGetProperty("battery", out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
        var list = new List<LenovoBatteryBlock>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            list.Add(new(HardwareClient.Number(item, "temperature_c"), HardwareClient.Text(item, "manufactured"), HardwareClient.Text(item, "first_used")));
        }
        return [.. list];
    }

    static List<string> EnumerateBatteryPaths()
    {
        var paths = new List<string>();
        var guid = GuidDevClassBattery;
        IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12 /* DIGCF_PRESENT | DIGCF_DEVICEINTERFACE */);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return paths;
        try
        {
            var data = new SpDeviceInterfaceData { CbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, null, 0, out uint needed, IntPtr.Zero);
                if (needed <= 4 || needed > 65536) continue;
                var buf = new byte[needed];
                BitConverter.GetBytes(IntPtr.Size == 8 ? 8 : 6).CopyTo(buf, 0);
                if (!SetupDiGetDeviceInterfaceDetail(set, ref data, buf, needed, out _, IntPtr.Zero)) continue;
                string path = Encoding.Unicode.GetString(buf, 4, (int)needed - 4);
                int nul = path.IndexOf('\0');
                if (nul >= 0) path = path[..nul];
                if (path.Length > 0) paths.Add(path);
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return paths;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SpDeviceInterfaceData { public uint CbSize; public Guid InterfaceClassGuid; public uint Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    struct BatteryQueryInformation { public uint BatteryTag; public uint InformationLevel; public int AtRate; }
    [StructLayout(LayoutKind.Sequential)]
    struct BatteryInformation { public uint Capabilities; public byte Technology, R0, R1, R2; public uint Chemistry, DesignedCapacity, FullChargedCapacity, DefaultAlert1, DefaultAlert2, CriticalBias, CycleCount; }
    [StructLayout(LayoutKind.Sequential)]
    struct BatteryWaitStatus { public uint BatteryTag, Timeout, PowerState, LowCapacity, HighCapacity; }
    [StructLayout(LayoutKind.Sequential)]
    struct BatteryStatus { public uint PowerState, Capacity, Voltage; public int Rate; }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SpDeviceInterfaceData deviceInterfaceData);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SpDeviceInterfaceData deviceInterfaceData, byte[] detailData, uint detailDataSize, out uint requiredSize, IntPtr deviceInfoData);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref uint input, int inputSize, out uint output, int outputSize, out int returned, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref BatteryQueryInformation input, int inputSize, out BatteryInformation output, int outputSize, out int returned, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref BatteryQueryInformation input, int inputSize, out uint output, int outputSize, out int returned, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref BatteryWaitStatus input, int inputSize, out BatteryStatus output, int outputSize, out int returned, IntPtr overlapped);
}
