// Adapted from taskbar-thermals SensorReader.cs (MIT).
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace Pathweft.Hardware;

/// Max is the fan's top speed when the source reports it (THERM-23 shows the speed as a percent of it).
internal sealed record Fan(string Name, float Rpm, float? Max = null);
/// THERM-23, THERM-57: one component's temperature for the Components map: kind cpu_core, memory, storage or board.
/// Bus is "nvme", "sata" or "usb" for a drive Windows identifies on that bus, else null. Temp is null for a drive that
/// lists temperature sensors but reports none of them (a USB bridge that passes only the drive's thresholds).
internal sealed record Part(string Kind, string Name, float? Temp, string Bus = null, int? Disk = null);
/// THERM-31 (THRM CollectTemperatureSensors): one temperature sensor of the CPU or the chosen graphics card, as THRM keys it.
internal sealed record TempSensor(string Key, string Name, int Temp);
/// THERM-31 (THRM BuildGpuDeviceKey): a graphics card, keyed vendor:index:name.
internal sealed record GpuCard(string Key, string Name);
internal sealed record Reading
{
    public float? CpuTemp { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public DateTimeOffset TemperatureTime { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool CpuUsesPawnIo { get; init; }
    public float? CpuLoad { get; init; }
    public float? CpuPower { get; init; }
    public float? CpuClock { get; init; }
    public float? CpuPClock { get; init; }
    public float? CpuEClock { get; init; }
    public float? SocVoltage { get; init; }
    public float? CoreVoltage { get; init; }
    public float? GpuTemp { get; init; }
    public float? GpuHotspot { get; init; }
    public float? GpuLoad { get; init; }
    public float? GpuPower { get; init; }
    public float? GpuClock { get; init; }
    public float? GpuMemClock { get; init; }
    public float? GpuMemTemp { get; init; }
    public float? GpuMemUsed { get; init; }
    public float? GpuMemTotal { get; init; }
    public float? GpuMemLoad { get; init; }
    public ulong? RamUsed { get; init; }
    public ulong? RamTotal { get; init; }
    public float? RamTemp { get; init; }
    public float? BoardTemp { get; init; }
    public float? NetDown { get; init; }
    public float? NetUp { get; init; }
    public float? DiskRead { get; init; }
    public float? DiskWrite { get; init; }
    public Fan[] Fans { get; init; } = [];
    public Part[] Parts { get; init; } = [];
    public TempSensor[] CpuSensors { get; init; } = [];
    public TempSensor[] GpuSensors { get; init; } = [];
    public GpuCard[] Gpus { get; init; } = [];
    /// The key of the card the GPU values come from; null when the graphics card is not read.
    public string Gpu { get; init; }
    /// THERM-31: the key of the sensor GpuTemp came from (one of GpuSensors); null when there is none.
    public string GpuTempKey { get; init; }
}

internal sealed record SensorValue(string Type, string Name, float? Value, float? Min, float? Max);
internal sealed record HardwareNode(string Name, string Type, SensorValue[] Sensors, HardwareNode[] Sub);

internal sealed class SensorReader : IDisposable
{
    private Computer computer;
    private IHardware cpu;
    private IHardware[] gpus;
    private GpuCard[] cards;
    // THERM-31: the cooler's card and sensor choice (null: automatic) and whether graphics cards are read at all; the card
    // the last reading came from and the cards asleep at that reading.
    private string deviceKey, sensorKey;
    private bool readGpu;
    private IHardware gpu;
    private HashSet<IHardware> asleep = [];
    private IHardware[] boards;
    private readonly PerformanceCounter cpuUtility, diskRead, diskWrite;
    private Dictionary<string, (long Rx, long Tx)> previous = new();
    private long netStamp, storageStamp, displayStamp;
    private string displaySignature;
    // Drives answer SMART queries: read their temperatures every 30 s, not every sample.
    private static readonly TimeSpan StorageEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DisplayCheckEvery = TimeSpan.FromSeconds(30);

    /// THERM-31 (THRM bridge InitializeHardwareMonitor): with readGpu off the graphics cards are not opened at all, so the
    /// library never polls a laptop's sleeping card.
    public SensorReader(bool readGpu = true)
    {
        this.readGpu = readGpu;
        OpenComputer();
        cpuUtility = OpenCounter("Processor Information", "% Processor Utility");
        diskRead = OpenCounter("PhysicalDisk", "Disk Read Bytes/sec");
        diskWrite = OpenCounter("PhysicalDisk", "Disk Write Bytes/sec");
    }

    private void OpenComputer()
    {
        computer = new() { IsCpuEnabled = true, IsGpuEnabled = readGpu, IsMotherboardEnabled = true, IsStorageEnabled = true, IsMemoryEnabled = true };
        try { computer.Open(); }
        catch { computer.Close(); throw; }
        cpu = Hardware(HardwareType.Cpu);
        gpus = computer.Hardware.Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel).ToArray();
        cards = gpus.Select((h, i) => new GpuCard(CardKey(h, i), h.Name?.Trim() ?? "")).ToArray();
        boards = computer.Hardware.Where(h => h.HardwareType == HardwareType.Motherboard).SelectMany(Flatten).ToArray();
        gpu = null;
        asleep = [];
        storageStamp = 0;
        displaySignature = GpuPowerGate.DisplayAdapterSignature();
        displayStamp = Stopwatch.GetTimestamp();
    }

    public string CpuName => cpu?.Name;
    public string GpuName => gpu?.Name;

    /// THERM-31: the card and sensor the GPU values come from (THRM gpuDevice, gpuSensor; null: automatic) and whether
    /// graphics cards are read at all (THRM disableGpuMonitoring). Changing that rebuilds the monitor, as THRM does: only
    /// closing the cards at the library stops its polling.
    public void Choose(string device, string sensor, bool read)
    {
        deviceKey = device;
        sensorKey = sensor;
        if (read == readGpu) return;
        readGpu = read;
        computer.Close();
        OpenComputer();
    }

    /// THERM-31 (THRM SelectGpuCandidate): the chosen card; else the card holding the chosen sensor; else the card with
    /// sensors ranked NVIDIA, AMD, Intel, then by its number of sensors; else the best-ranked card. -1 without cards.
    private int SelectCard(List<TempSensor>[] lists)
    {
        if (deviceKey != null && Array.FindIndex(cards, c => c.Key.Equals(deviceKey, StringComparison.OrdinalIgnoreCase)) is int chosen and >= 0) return chosen;
        if (sensorKey != null && Array.FindIndex(lists, l => l.Any(s => s.Key.Equals(sensorKey, StringComparison.OrdinalIgnoreCase))) is int holding and >= 0) return holding;
        static int Rank(IHardware h) => h.HardwareType switch { HardwareType.GpuNvidia => 300, HardwareType.GpuAmd => 200, _ => 100 };
        int withSensors = -1, fallback = -1;
        for (int i = 0; i < gpus.Length; i++)
        {
            bool Better(int best) => best < 0 || Rank(gpus[i]) > Rank(gpus[best]) || Rank(gpus[i]) == Rank(gpus[best]) && lists[i].Count > lists[best].Count;
            if (Better(fallback)) fallback = i;
            if (lists[i].Count > 0 && Better(withSensors)) withSensors = i;
        }
        return withSensors >= 0 ? withSensors : fallback;
    }

    /// THRM SelectTemperature for the automatic GPU sensor, among the card's valid sensors: GPU Core, else the first named
    /// like a card's main temperature, else the first.
    private static TempSensor CardTemp(List<TempSensor> list) =>
        list.FirstOrDefault(s => s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))
        ?? list.FirstOrDefault(s => new[] { "Average", "Core", "Edge", "Junction", "Hot Spot", "Temperature" }.Any(k => s.Name.Contains(k, StringComparison.OrdinalIgnoreCase)))
        ?? list.FirstOrDefault();

    private static string CardKey(IHardware h, int index) =>
        (h.HardwareType switch { HardwareType.GpuNvidia => "nvidia", HardwareType.GpuAmd => "amd", _ => "intel" })
        + ":" + index + ":" + (string.IsNullOrWhiteSpace(h.Name) ? "gpu" : h.Name.Trim());

    /// THRM CollectTemperatureSensors: rounded temperatures between 1 and 149 °C, keyed prefix/hardware[/sub]/sensor.
    private static void Collect(IHardware h, string prefix, string keyPath, string displayPath, List<TempSensor> into)
    {
        foreach (var s in h.Sensors)
        {
            if (s.SensorType != SensorType.Temperature || s.Value is not float v || !float.IsFinite(v)) continue;
            int temp = (int)Math.Round(v);
            if (temp is <= 0 or >= 150) continue;
            into.Add(new(prefix + "/" + (keyPath.Length == 0 ? s.Name : keyPath + "/" + s.Name),
                displayPath.Length == 0 ? s.Name : displayPath + " / " + s.Name, temp));
        }
        foreach (var sub in h.SubHardware)
            Collect(sub, prefix, keyPath.Length == 0 ? sub.Name ?? "" : keyPath + "/" + sub.Name,
                displayPath.Length == 0 ? sub.Name ?? "" : displayPath + " / " + sub.Name, into);
    }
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
        // PC-24: rebuild the reader when a display adapter arrives or leaves (checked without waking a sleeping GPU).
        if (readGpu && Stopwatch.GetElapsedTime(displayStamp) >= DisplayCheckEvery)
        {
            displayStamp = Stopwatch.GetTimestamp();
            string currentSig = GpuPowerGate.DisplayAdapterSignature();
            if (currentSig != displaySignature)
            {
                computer.Close();
                OpenComputer();
            }
        }
        bool storage = storageStamp == 0 || Stopwatch.GetElapsedTime(storageStamp) >= StorageEvery;
        if (storage) storageStamp = Stopwatch.GetTimestamp();
        // THERM-31: a graphics card Windows has put to sleep (THRM GpuPowerStateGate) is not updated, and its sensors are
        // not listed; with Read the graphics card off no card is open at all.
        var power = gpus.Length > 0 ? GpuPowerGate.Capture(gpus) : null;
        asleep = gpus.Where(h => power.Asleep(h)).ToHashSet();
        foreach (var top in computer.Hardware.Where(h => !asleep.Contains(h)))
            foreach (var h in Flatten(top))
                if (storage || h.HardwareType != HardwareType.Storage) h.Update();
        var cpuSensors = new List<TempSensor>();
        if (cpu != null) Collect(cpu, "cpu", cpu.Name ?? "", "", cpuSensors);
        var lists = gpus.Select(h => { var l = new List<TempSensor>(); if (!asleep.Contains(h)) Collect(h, "gpu", h.Name ?? "", "", l); return l; }).ToArray();
        int selected = SelectCard(lists);
        gpu = selected >= 0 ? gpus[selected] : null;
        var card = gpu != null && !asleep.Contains(gpu) ? gpu : null;
        var gpuSensors = selected >= 0 ? lists[selected] : new List<TempSensor>();
        var gpuTemp = card == null ? null : CardTemp(gpuSensors);
        // THRM MaxPlausibleGpuPowerWatts: a laptop card waking from D3cold can report a power far above what it can draw.
        float maxGpuPower = card?.Name?.Contains("Laptop", StringComparison.OrdinalIgnoreCase) == true ? 250 : 2000;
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
        var parts = Parts(temps, boardSensors);
        float? Voltage(Func<string, bool> match) => boardSensors.Concat(Sensors(cpu))
            .Where(s => s.SensorType == SensorType.Voltage && match(s.Name))
            .Select(s => Clean(s.Value)).FirstOrDefault(v => v.HasValue);
        var cpuClocks = Sensors(cpu).Where(s => s.SensorType == SensorType.Clock).ToArray();
        float? pClock = cpuClocks.Where(s => s.Name.Contains("P-Core", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("Performance", StringComparison.OrdinalIgnoreCase))
            .Select(s => Clean(s.Value)).Max();
        float? eClock = cpuClocks.Where(s => s.Name.Contains("E-Core", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("Efficiency", StringComparison.OrdinalIgnoreCase))
            .Select(s => Clean(s.Value)).Max();
        float? gpuMemUsed = Find(card, SensorType.SmallData, "GPU Memory Used") ?? Find(card, SensorType.Data, "GPU Memory Used");
        float? gpuMemTotal = Find(card, SensorType.SmallData, "GPU Memory Total") ?? Find(card, SensorType.Data, "GPU Memory Total");
        float? gpuMemLoad = Find(card, SensorType.Load, "GPU Memory") ?? (gpuMemUsed is float u && gpuMemTotal is float t && t > 0 ? u * 100f / t : null);
        float? ramTemp = parts.Where(p => p.Kind == "memory" && p.Temp.HasValue).Select(p => p.Temp).Max();
        float? boardTemp = parts.Where(p => p.Kind == "board" && p.Temp.HasValue).Select(p => p.Temp).FirstOrDefault();
        return new()
        {
            // An in-process bridge response is stamped only when this read completes (THRM TempBridge response time).
            TemperatureTime = DateTimeOffset.UtcNow,
            CpuTemp = cpuTemp?.Value, CpuLoad = load,
            CpuPower = Find(cpu, SensorType.Power, "CPU Package", "Package"),
            CpuClock = cpuClocks.Where(s => s.Name.StartsWith("Core #") && !s.Name.Contains('('))
                .Select(s => Clean(s.Value)).Max(),
            CpuPClock = pClock, CpuEClock = eClock,
            SocVoltage = Voltage(n => n.Contains("SoC", StringComparison.OrdinalIgnoreCase)),
            CoreVoltage = Voltage(n => n is "Vcore" or "CPU Core" or "CPU VCore" or "CPU Core (SVI2 TFN)" or "CPU Core (SVI3 TFN)"),
            GpuTemp = gpuTemp?.Temp, GpuTempKey = gpuTemp?.Key,
            GpuHotspot = Find(card, SensorType.Temperature, "GPU Hot Spot", "GPU Hotspot"),
            GpuLoad = Find(card, SensorType.Load, "GPU Core", "GPU Total"),
            GpuPower = (Find(card, SensorType.Power, "GPU Package", "GPU Power", "GPU Board", "GPU Core") ??
                Sensors(card).Where(s => s.SensorType == SensorType.Power).Select(s => Clean(s.Value)).FirstOrDefault(v => v.HasValue))
                is float watts && watts <= maxGpuPower ? watts : null,
            GpuClock = Find(card, SensorType.Clock, "GPU Core"),
            GpuMemClock = Find(card, SensorType.Clock, "GPU Memory"),
            GpuMemTemp = Find(card, SensorType.Temperature, "GPU Memory Junction"),
            GpuMemUsed = gpuMemUsed, GpuMemTotal = gpuMemTotal, GpuMemLoad = gpuMemLoad,
            RamTotal = haveRam ? mem.TotalPhys : null, RamUsed = haveRam ? mem.TotalPhys - mem.AvailPhys : null,
            RamTemp = ramTemp, BoardTemp = boardTemp,
            NetDown = down, NetUp = up, DiskRead = Next(diskRead), DiskWrite = Next(diskWrite),
            Fans = boardSensors.Where(s => s.SensorType == SensorType.Fan && Clean(s.Value) > 0)
                .Select(s => new Fan(s.Name, s.Value.Value)).ToArray(),
            Parts = parts,
            CpuSensors = cpuSensors.ToArray(), GpuSensors = gpuSensors.ToArray(), Gpus = cards,
            Gpu = selected >= 0 ? cards[selected].Key : null,
        };
    }

    /// A device name without control or padding characters and with single spaces; empty when nothing printable is left.
    internal static string CleanName(string name) => name == null ? ""
        : string.Join(' ', new string(name.Select(c => char.IsControl(c) || c is '�' or ' ' ? ' ' : c).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// THERM-23: per-core CPU temperatures, memory modules, drives and the board's own sensors; plausible values only,
    /// and never a sensor's thresholds (PartSensors): one reading per memory module and per drive.
    private Part[] Parts(ISensor[] cpuTemps, ISensor[] boardSensors)
    {
        static bool Plausible(float? v) => PartSensors.Plausible(v);
        static (string, float?)[] Temperatures(IHardware h) => h.Sensors.Where(s => s.SensorType == SensorType.Temperature).Select(s => (s.Name, s.Value)).ToArray();
        var parts = new List<Part>();
        foreach (var s in cpuTemps)
            if (Plausible(s.Value) && (System.Text.RegularExpressions.Regex.IsMatch(s.Name, @"^Core #\d+$") || s.Name.StartsWith("CCD", StringComparison.OrdinalIgnoreCase)))
                parts.Add(new("cpu_core", s.Name, s.Value.Value));
        foreach (var h in computer.Hardware.SelectMany(Flatten))
        {
            if (h.HardwareType == HardwareType.Memory)
            {
                // The generic memory nodes list each sensor under its own name; a module (DIMM) is one part with its reading.
                if (h.Name == "Generic Memory" || h.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var s in h.Sensors.Where(s => s.SensorType == SensorType.Temperature && Plausible(s.Value) && !PartSensors.Threshold(s.Name)))
                        parts.Add(new("memory", s.Name, s.Value.Value));
                }
                else if (PartSensors.Module(Temperatures(h)) is float module) parts.Add(new("memory", h.Name, module));
            }
            else if (h.HardwareType == HardwareType.Storage)
            {
                var temperatures = Temperatures(h);
                int? number = DiskIdentity.Number(h.Identifier.ToString());
                var disk = number is int n ? DiskIdentity.Read(n, h.Name) : null;
                float? reading = PartSensors.Drive(temperatures);
                // THERM-36 (issue 127): a USB drive whose bridge passes no reading (no sensors, or only thresholds) takes the
                // drive watch's fresh one for the same disk number and Windows name; LibreHardwareMonitor's own comes first.
                if (reading == null && disk?.Bus == "usb" && number is int usb) reading = DriveWatch.Current?.Temperature(usb, disk?.Name);
                if (temperatures.Length == 0 && reading == null) continue;
                // THERM-23: some USB bridges report a name of padding or control characters; then Windows' own name for the disk.
                string name = CleanName(h.Name) is { Length: > 0 } own ? own : CleanName(disk?.Name);
                parts.Add(new("storage", name, reading, disk?.Bus, number));
            }
        }
        foreach (var s in boardSensors.Where(s => s.SensorType == SensorType.Temperature && Plausible(s.Value) && !PartSensors.Threshold(s.Name)))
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

    /// The sensor inventory; a card asleep at the last reading is listed without values (its cached ones are stale).
    public HardwareNode[] Inventory() => computer.Hardware.Select(h => asleep.Contains(h) ? new HardwareNode(h.Name, h.HardwareType.ToString(), [], []) : Node(h)).ToArray();
    private static HardwareNode Node(IHardware h) => new(h.Name, h.HardwareType.ToString(),
        h.Sensors.Select(s => new SensorValue(s.SensorType.ToString(), s.Name, Clean(s.Value), Clean(s.Min), Clean(s.Max))).ToArray(),
        h.SubHardware.Select(Node).ToArray());

    public void Dispose()
    {
        cpuUtility?.Dispose(); diskRead?.Dispose(); diskWrite?.Dispose(); computer.Close();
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
