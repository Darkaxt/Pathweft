// Adapted from taskbar-thermals SensorReader.cs (MIT).
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace Pathweft.Hardware;

/// Max is the fan's top speed when the source reports it (THERM-23 shows the speed as a percent of it).
internal sealed record Fan(string Name, float Rpm, float? Max = null);
/// THERM-23: one component's temperature for the Components map: kind cpu_core, memory, storage or board.
/// Bus is "usb" for a drive Windows reports as connected over USB.
internal sealed record Part(string Kind, string Name, float Temp, string Bus = null);
internal sealed record Reading
{
    public float? CpuTemp { get; init; }
    public float? CpuLoad { get; init; }
    public float? CpuPower { get; init; }
    public float? CpuClock { get; init; }
    public float? SocVoltage { get; init; }
    public float? CoreVoltage { get; init; }
    public float? GpuTemp { get; init; }
    public float? GpuHotspot { get; init; }
    public float? GpuLoad { get; init; }
    public float? GpuPower { get; init; }
    public float? GpuMemClock { get; init; }
    public float? GpuMemTemp { get; init; }
    public ulong? RamUsed { get; init; }
    public ulong? RamTotal { get; init; }
    public float? NetDown { get; init; }
    public float? NetUp { get; init; }
    public float? DiskRead { get; init; }
    public float? DiskWrite { get; init; }
    public Fan[] Fans { get; init; } = [];
    public Part[] Parts { get; init; } = [];
}

internal sealed record SensorValue(string Type, string Name, float? Value, float? Min, float? Max);
internal sealed record HardwareNode(string Name, string Type, SensorValue[] Sensors, HardwareNode[] Sub);

internal sealed class SensorReader : IDisposable
{
    private readonly LenovoFans lenovoFans = new();
    private readonly Computer computer = new() { IsCpuEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true, IsStorageEnabled = true, IsMemoryEnabled = true };
    private readonly IHardware cpu, gpu;
    private readonly IHardware[] boards;
    private readonly PerformanceCounter cpuUtility, diskRead, diskWrite;
    private Dictionary<string, (long Rx, long Tx)> previous = new();
    private long netStamp, storageStamp;
    // Drives answer SMART queries: read their temperatures every 30 s, not every sample.
    private static readonly TimeSpan StorageEvery = TimeSpan.FromSeconds(30);

    public SensorReader()
    {
        computer.Open();
        cpu = Hardware(HardwareType.Cpu);
        gpu = Hardware(HardwareType.GpuNvidia) ?? Hardware(HardwareType.GpuAmd) ?? Hardware(HardwareType.GpuIntel);
        boards = computer.Hardware.Where(h => h.HardwareType == HardwareType.Motherboard).SelectMany(Flatten).ToArray();
        cpuUtility = OpenCounter("Processor Information", "% Processor Utility");
        diskRead = OpenCounter("PhysicalDisk", "Disk Read Bytes/sec");
        diskWrite = OpenCounter("PhysicalDisk", "Disk Write Bytes/sec");
    }

    public string CpuName => cpu?.Name;
    public string GpuName => gpu?.Name;
    private IHardware Hardware(HardwareType type) => computer.Hardware.FirstOrDefault(h => h.HardwareType == type);
    private static IEnumerable<IHardware> Flatten(IHardware h) => new[] { h }.Concat(h.SubHardware.SelectMany(Flatten));
    private static ISensor[] Sensors(IHardware h) => h?.Sensors ?? [];
    private static bool Named(ISensor s, string name) => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
    private static float? Clean(float? value, bool keepZero = false) =>
        value is float v && float.IsFinite(v) && (keepZero || v != 0) ? v : null;

    private static PerformanceCounter OpenCounter(string category, string name)
    {
        PerformanceCounter counter = null;
        try { counter = new(category, name, "_Total", readOnly: true); counter.NextValue(); return counter; }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { counter?.Dispose(); return null; }
    }

    private static float? Next(PerformanceCounter counter)
    {
        try { return Clean(counter?.NextValue(), keepZero: true); }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return null; }
    }

    private (float? Down, float? Up) ReadNetwork()
    {
        var current = new Dictionary<string, (long Rx, long Tx)>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is not
                (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet
                 or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT)
                || new[] { "Virtual", "Pseudo", "VPN", "TAP-Windows", "Wintun" }.Any(n => nic.Description.Contains(n, StringComparison.OrdinalIgnoreCase)))
                continue;
            try
            {
                var stats = nic.GetIPStatistics();
                current[nic.Id] = (stats.BytesReceived, stats.BytesSent);
            }
            catch (NetworkInformationException) { }
        }
        long now = Stopwatch.GetTimestamp();
        (float?, float?) rates = (null, null);
        if (netStamp != 0 && now > netStamp)
        {
            long rx = 0, tx = 0;
            bool matched = false;
            foreach (var (id, value) in current)
            {
                if (!previous.TryGetValue(id, out var before)) continue;
                matched = true;
                rx += Math.Max(0, value.Rx - before.Rx);
                tx += Math.Max(0, value.Tx - before.Tx);
            }
            double seconds = Stopwatch.GetElapsedTime(netStamp, now).TotalSeconds;
            if (matched) rates = ((float)(rx / seconds), (float)(tx / seconds));
        }
        previous = current;
        netStamp = now;
        return rates;
    }

    public Reading Read()
    {
        bool storage = storageStamp == 0 || Stopwatch.GetElapsedTime(storageStamp) >= StorageEvery;
        if (storage) storageStamp = Stopwatch.GetTimestamp();
        foreach (var h in computer.Hardware.SelectMany(Flatten))
            if (storage || h.HardwareType != HardwareType.Storage) h.Update();
        var temps = Sensors(cpu).Where(s => s.SensorType == SensorType.Temperature && Clean(s.Value) > 0).ToArray();
        var cpuTemp = temps.FirstOrDefault(s => Named(s, "Core (Tctl/Tdie)"))
            ?? temps.FirstOrDefault(s => s.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase))
            ?? temps.FirstOrDefault(s => Named(s, "CPU Package"))
            ?? temps.FirstOrDefault(s => s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
            ?? temps.Where(s => s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase)).MaxBy(s => s.Value);
        float? load = Next(cpuUtility);
        if (load is float utility) load = Math.Clamp(utility, 0, 100);
        else load = Find(cpu, SensorType.Load, "CPU Total");
        var mem = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        bool haveRam = GlobalMemoryStatusEx(ref mem);
        var (down, up) = ReadNetwork();
        var boardSensors = boards.SelectMany(h => h.Sensors).ToArray();
        float? Voltage(Func<string, bool> match) => boardSensors.Concat(Sensors(cpu))
            .Where(s => s.SensorType == SensorType.Voltage && match(s.Name))
            .Select(s => Clean(s.Value)).FirstOrDefault(v => v.HasValue);
        return new()
        {
            CpuTemp = cpuTemp?.Value, CpuLoad = load,
            CpuPower = Find(cpu, SensorType.Power, "CPU Package", "Package"),
            CpuClock = Sensors(cpu).Where(s => s.SensorType == SensorType.Clock && s.Name.StartsWith("Core #") && !s.Name.Contains('('))
                .Select(s => Clean(s.Value)).Max(),
            SocVoltage = Voltage(n => n.Contains("SoC", StringComparison.OrdinalIgnoreCase)),
            CoreVoltage = Voltage(n => n is "Vcore" or "CPU Core" or "CPU VCore" or "CPU Core (SVI2 TFN)" or "CPU Core (SVI3 TFN)"),
            GpuTemp = Find(gpu, SensorType.Temperature, "GPU Core"),
            GpuHotspot = Find(gpu, SensorType.Temperature, "GPU Hot Spot", "GPU Hotspot"),
            GpuLoad = Find(gpu, SensorType.Load, "GPU Core", "GPU Total"),
            GpuPower = Find(gpu, SensorType.Power, "GPU Package", "GPU Power", "GPU Board", "GPU Core") ??
                Sensors(gpu).Where(s => s.SensorType == SensorType.Power).Select(s => Clean(s.Value)).FirstOrDefault(v => v.HasValue),
            GpuMemClock = Find(gpu, SensorType.Clock, "GPU Memory"),
            GpuMemTemp = Find(gpu, SensorType.Temperature, "GPU Memory Junction"),
            RamTotal = haveRam ? mem.TotalPhys : null, RamUsed = haveRam ? mem.TotalPhys - mem.AvailPhys : null,
            NetDown = down, NetUp = up, DiskRead = Next(diskRead), DiskWrite = Next(diskWrite),
            Fans = boardSensors.Where(s => s.SensorType == SensorType.Fan && Clean(s.Value) > 0)
                .Select(s => new Fan(s.Name, s.Value.Value)).Concat(lenovoFans.Read()).ToArray(),
            Parts = Parts(temps, boardSensors),
        };
    }

    /// A device name without control or padding characters and with single spaces; empty when nothing printable is left.
    internal static string CleanName(string name) => name == null ? ""
        : string.Join(' ', new string(name.Select(c => char.IsControl(c) || c is '�' or ' ' ? ' ' : c).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// THERM-23: per-core CPU temperatures, memory modules, drives and the board's own sensors; plausible values only.
    private Part[] Parts(ISensor[] cpuTemps, ISensor[] boardSensors)
    {
        static bool Plausible(float? v) => v is > 5 and < 130;
        var parts = new List<Part>();
        foreach (var s in cpuTemps)
            if (Plausible(s.Value) && (System.Text.RegularExpressions.Regex.IsMatch(s.Name, @"^Core #\d+$") || s.Name.StartsWith("CCD", StringComparison.OrdinalIgnoreCase)))
                parts.Add(new("cpu_core", s.Name, s.Value.Value));
        foreach (var h in computer.Hardware.SelectMany(Flatten))
        {
            if (h.HardwareType == HardwareType.Memory)
                foreach (var s in h.Sensors.Where(s => s.SensorType == SensorType.Temperature && Plausible(s.Value)))
                    parts.Add(new("memory", h.Name == "Generic Memory" || h.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase) ? s.Name : h.Name, s.Value.Value));
            else if (h.HardwareType == HardwareType.Storage)
            {
                var t = h.Sensors.Where(s => s.SensorType == SensorType.Temperature && Plausible(s.Value))
                    .OrderByDescending(s => s.Name.Contains("Composite", StringComparison.OrdinalIgnoreCase) || Named(s, "Temperature")).FirstOrDefault();
                if (t == null) continue;
                var disk = DiskIdentity.Number(h.Identifier.ToString()) is int n ? DiskIdentity.Read(n, h.Name) : null;
                // THERM-23: some USB bridges report a name of padding or control characters; then Windows' own name for the disk.
                string name = CleanName(h.Name) is { Length: > 0 } own ? own : CleanName(disk?.Name);
                parts.Add(new("storage", name, t.Value.Value, disk?.Usb == true ? "usb" : null));
            }
        }
        foreach (var s in boardSensors.Where(s => s.SensorType == SensorType.Temperature && Plausible(s.Value)))
            parts.Add(new("board", s.Name, s.Value.Value));
        return parts.ToArray();
    }

    private static float? Find(IHardware hardware, SensorType type, params string[] names)
    {
        foreach (var name in names)
            foreach (var sensor in Sensors(hardware))
                if (sensor.SensorType == type && Named(sensor, name) && Clean(sensor.Value) is float value) return value;
        return null;
    }

    public HardwareNode[] Inventory() => computer.Hardware.Select(Node).ToArray();
    private static HardwareNode Node(IHardware h) => new(h.Name, h.HardwareType.ToString(),
        h.Sensors.Select(s => new SensorValue(s.SensorType.ToString(), s.Name, Clean(s.Value), Clean(s.Min), Clean(s.Max))).ToArray(),
        h.SubHardware.Select(Node).ToArray());

    public void Dispose()
    {
        cpuUtility?.Dispose(); diskRead?.Dispose(); diskWrite?.Dispose(); lenovoFans.Dispose(); computer.Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
