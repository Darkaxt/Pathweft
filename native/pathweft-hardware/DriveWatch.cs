// THERM-36 (issue 127): temperatures of NVMe drives in USB enclosures whose ASMedia bridge LibreHardwareMonitor can't read,
// through the bridge's NVMe pass-through (smartmontools -d sntasmedia, scsinvme.cpp; https://www.smartmontools.org/).
// THERM-37 (issue 128): every NVMe drive's Media and Data Integrity Errors against a lasting baseline (DriveBook).
// Its own thread at storage cadence, never the 1 s sampler or the fan path; read-only commands only; a drive Windows
// reports powered down is skipped, never woken.
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Pathweft.Hardware;

/// One physical disk as the drive watch last read it. Temp and MediaErrors are null when unknown, never zero for unknown.
internal sealed record DriveReading(int Disk, string Name, string WindowsName, bool Usb, float? Temp, ulong? MediaErrors, string Key, DateTimeOffset At, string Problem);

internal sealed class DriveWatch
{
    internal const string FileName = "drive-errors.json";
    private static readonly TimeSpan ErrorsEvery = TimeSpan.FromMinutes(10);
    private readonly TimeSpan backOff;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// The running watch, for the sensor reader's USB drives.
    internal static volatile DriveWatch Current;

    private readonly object sync = new();
    private readonly string path;
    private readonly ServiceLog log;
    private readonly IDriveSource source;
    private readonly TimeSpan scanEvery;
    private readonly bool fake;
    private DriveBook book = new();
    private volatile DriveReading[] readings = [];
    private readonly Dictionary<string, (int Failures, long Since)> failing = [];
    private readonly Dictionary<string, long> observed = [];
    // A drive's identity from its last good Identify, so a refused or sparse Identify never switches it to another key.
    private readonly Dictionary<string, string> keys = [];

    internal DriveWatch(string directory, ServiceLog log, string fakeFile)
    {
        path = Path.Combine(directory, FileName);
        this.log = log;
        fake = fakeFile != null;
        source = fake ? new FakeDriveSource(fakeFile) : new WindowsDriveSource();
        scanEvery = fake ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(60);
        backOff = fake ? TimeSpan.FromSeconds(2) : TimeSpan.FromMinutes(30);
        Load();
    }

    private void Load()
    {
        try
        {
            if (File.Exists(path)) book = JsonSerializer.Deserialize<DriveBook>(File.ReadAllText(path), Json) ?? throw new JsonException("empty");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // An unreadable baseline file is set aside, not overwritten; the counts start a new baseline (never a false rise).
            log.Write("Drive errors: the saved counts could not be read (" + ex.GetType().Name + "); starting new baselines.");
            try { if (File.Exists(path)) FileReplace.Move(path, path + ".bad"); } catch (Exception move) when (move is IOException or UnauthorizedAccessException) { }
            book = new();
        }
    }

    private void Save()
    {
        if (!book.Changed) return;
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(book, Json));
        FileReplace.Move(temporary, path);
        book.Changed = false;
    }

    public void Run(CancellationToken stop)
    {
        Current = this;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try { Scan(); }
                catch (Exception ex) { log.Write("Drive watch: scan failed: " + ex.Message); }
                try { if (stop.WaitHandle.WaitOne(scanEvery)) break; }
                catch (ObjectDisposedException) { break; }
            }
        }
        finally { if (Current == this) Current = null; }
    }

    internal void Scan()
    {
        var now = DateTimeOffset.UtcNow;
        long stamp = Stopwatch.GetTimestamp();
        var next = new List<DriveReading>();
        var due = new List<DriveReading>();
        foreach (var disk in source.Disks())
        {
            // Only NVMe drives: native ones for their error count, USB ones behind a known ASMedia bridge for both.
            bool asmedia = disk.Usb && disk.Bridge is { } bridge && DriveLogs.Asmedia(bridge.Vid, bridge.Pid);
            if (!asmedia && !disk.Nvme) continue;
            bool errorsDue = !observed.TryGetValue(disk.Instance, out long last) || fake || Stopwatch.GetElapsedTime(last, stamp) >= ErrorsEvery;
            if (!asmedia && !errorsDue) { if (readings.FirstOrDefault(r => r.Disk == disk.Number && r.WindowsName == disk.Name) is { } kept) next.Add(kept); continue; }
            if (failing.TryGetValue(disk.Instance, out var fail) && fail.Failures >= 3 && Stopwatch.GetElapsedTime(fail.Since, stamp) < backOff)
            { next.Add(new(disk.Number, disk.Name, disk.Name, disk.Usb, null, null, null, now, "not answering; tried again later")); continue; }
            if (source.Asleep(disk)) { next.Add(new(disk.Number, disk.Name, disk.Name, disk.Usb, null, null, null, now, "asleep; not woken for a reading")); continue; }
            var (health, model, serial) = source.Read(disk, asmedia);
            if (health.Temp == null && health.MediaErrors == null)
            {
                failing[disk.Instance] = (fail.Failures + 1, stamp);
                if (fail.Failures + 1 == 3) log.Write("Drive watch: a drive's health log did not answer three times; trying it again in 30 minutes.");
            }
            else failing.Remove(disk.Instance);
            string name = model ?? disk.Name;
            // The identity comes only from the drive's own Identify (a bridge's descriptor serial is the enclosure's, not the drive's).
            string key = DriveLogs.IdentityKey(model, serial) ?? keys.GetValueOrDefault(disk.Instance);
            if (key != null) keys[disk.Instance] = key;
            next.Add(new(disk.Number, name, disk.Name, disk.Usb, asmedia ? health.Temp : null, health.MediaErrors, key, now, health.Problem));
            if (errorsDue) { due.Add(next[^1]); if (health.MediaErrors != null) observed[disk.Instance] = stamp; }
        }
        // Two drives giving one identity can't be told apart: neither is tracked (issue 128: ambiguity is explicit).
        var shared = next.Where(r => r.Key != null).GroupBy(r => r.Key).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        for (int i = 0; i < next.Count; i++)
            if (shared.Contains(next[i].Key)) next[i] = next[i] with { Key = null, Problem = "two drives report the same identity; its errors are not tracked" };
        lock (sync)
        {
            // THERM-37: the error counts every 10 minutes (each scan under verification); an unreadable count marks the drive
            // unavailable and is never taken for zero.
            foreach (var r in next.Where(r => r.Key != null && due.Any(d => d.Disk == r.Disk)))
                book.Observe(r.Key, r.Name, r.MediaErrors, now);
            readings = [.. next];
            try { Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Write("Drive errors: save failed: " + ex.Message); }
        }
    }

    /// THERM-36: a USB drive's temperature from the last scan, when the same disk (number and Windows' name) is still there
    /// and the reading is under three minutes old; otherwise null (never a stale value).
    internal float? Temperature(int disk, string windowsName)
    {
        var r = readings.FirstOrDefault(r => r.Disk == disk && r.Usb);
        return r != null && r.Temp != null && DateTimeOffset.UtcNow - r.At < TimeSpan.FromMinutes(3) && (windowsName == null || r.WindowsName == windowsName) ? r.Temp : null;
    }

    /// The USB drives read here (fresh readings only).
    internal DriveReading[] UsbReadings => readings.Where(r => r.Usb && r.Temp != null && DateTimeOffset.UtcNow - r.At < TimeSpan.FromMinutes(3)).ToArray();

    /// THERM-36: the Components map's drives with the USB readings added: a drive LibreHardwareMonitor lists no node for
    /// becomes a part of its own, and (byNumber, the verification's fixture parts) a USB part without a reading takes the one
    /// for its disk number. A disk already listed is never listed twice.
    internal Part[] Fill(Part[] parts, bool byNumber)
    {
        var fresh = UsbReadings;
        if (fresh.Length == 0) return parts;
        var result = new List<Part>(parts.Length + fresh.Length);
        foreach (var p in parts)
            result.Add(byNumber && p is { Kind: "storage", Temp: null, Bus: "usb", Disk: int n } && fresh.FirstOrDefault(r => r.Disk == n) is { } r ? p with { Temp = r.Temp } : p);
        foreach (var r in fresh)
            if (!result.Any(p => p.Kind == "storage" && p.Disk == r.Disk)) result.Add(new("storage", r.Name, r.Temp, "usb", r.Disk));
        return result.ToArray();
    }

    /// The "drives" operation: each drive read now, and every tracked count with its history. Serials never leave the service.
    internal object Answer()
    {
        lock (sync)
        {
            return new
            {
                ok = true,
                drives = readings.Select(r => new
                {
                    disk = r.Disk, name = r.Name, usb = r.Usb, temp = r.Temp, media_errors = r.MediaErrors, @checked = r.At, problem = r.Problem,
                    tracked = r.Key != null && book.Drives.TryGetValue(r.Key, out var t) ? Record(r.Key, t) : null,
                }).ToArray(),
                tracked = book.Drives.Select(d => Record(d.Key, d.Value)).ToArray(),
            };
        }
        static object Record(string key, DriveRecord t) => new
        {
            id = key[..8], name = t.Name, baseline = t.Baseline, baseline_at = t.BaselineAt, last = t.Last, last_at = t.LastAt, unavailable_at = t.UnavailableAt,
            events = t.Events.Select(e => new { id = e.Id, kind = e.Kind, from = e.From, to = e.To, from_at = e.FromAt, at = e.At }).ToArray(),
        };
    }
}

internal sealed record DiskInfo(int Number, string Instance, string Name, string Model, string Serial, bool Usb, bool Nvme, (ushort Vid, ushort Pid)? Bridge);

internal interface IDriveSource
{
    IEnumerable<DiskInfo> Disks();
    bool Asleep(DiskInfo disk);
    (DriveLogs.Health Health, string Model, string Serial) Read(DiskInfo disk, bool asmedia);
}

/// Verification (console --drives-fake): the disks and their logs from a JSON file the checks rewrite; the logs are built as
/// bytes and parsed like a real drive's, so the same checks cover the parser.
internal sealed class FakeDriveSource(string file) : IDriveSource
{
    private sealed record FakeDisk(int Disk, string Name, string Model, string Serial, bool Usb, string Bridge, int? Kelvin, ulong? MediaErrors,
        bool Truncated, bool Sparse, bool Asleep, bool Fail);

    private FakeDisk[] Read()
    {
        try { return JsonSerializer.Deserialize<FakeDisk[]>(File.ReadAllText(file), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower }) ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public IEnumerable<DiskInfo> Disks() => Read().Select(d => new DiskInfo(d.Disk, "FAKE\\" + d.Disk + "\\" + d.Serial, d.Name, d.Model, d.Serial, d.Usb, !d.Usb,
        d.Bridge is { Length: 9 } b ? (Convert.ToUInt16(b[..4], 16), Convert.ToUInt16(b[5..], 16)) : null));

    public bool Asleep(DiskInfo disk) => Read().FirstOrDefault(d => d.Disk == disk.Number)?.Asleep == true;

    public (DriveLogs.Health, string, string) Read(DiskInfo disk, bool asmedia)
    {
        var d = Read().FirstOrDefault(d => d.Disk == disk.Number);
        if (d == null || d.Fail) return (new DriveLogs.Health(null, null, "the bridge did not answer"), null, null);
        var log = new byte[512];
        if (d.Kelvin is int k) BinaryPrimitives.WriteUInt16LittleEndian(log.AsSpan(1), (ushort)k);
        log[3] = 100; log[4] = 10;
        if (d.MediaErrors is ulong m) BinaryPrimitives.WriteUInt128LittleEndian(log.AsSpan(160), m);
        var health = DriveLogs.ParseHealth(log, d.Truncated ? 256 : 512);
        if (d.MediaErrors == null && !d.Truncated) health = health with { MediaErrors = null };
        var identify = new byte[4096];
        Encoding.ASCII.GetBytes((d.Serial ?? "").PadRight(20)).CopyTo(identify, 4);
        Encoding.ASCII.GetBytes((d.Model ?? "").PadRight(40)).CopyTo(identify, 24);
        var (model, serial) = d.Sparse ? (null, null) : DriveLogs.ParseIdentify(identify, 4096);
        return (health, model, serial);
    }
}

/// The real disks: the disk interfaces Windows lists now (so a reused disk number is read afresh each scan), their bus and
/// names from STORAGE_DEVICE_DESCRIPTOR, and the USB bridge from the device tree.
internal sealed class WindowsDriveSource : IDriveSource
{
    private static readonly Guid DiskInterface = new("53f56307-b6bf-11d0-94f2-00a0c91efb8b");

    public IEnumerable<DiskInfo> Disks()
    {
        var found = new List<DiskInfo>();
        foreach (string iface in Interfaces())
        {
            using var handle = CreateFile(iface, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle.IsInvalid) continue;
            var number = new byte[12];
            if (!DeviceIoControl(handle, 0x002D1080, null, 0, number, 12, out uint got, IntPtr.Zero) || got < 12) continue;
            var descriptor = new byte[1024];
            if (!DeviceIoControl(handle, 0x002D1400, new byte[12], 12, descriptor, (uint)descriptor.Length, out got, IntPtr.Zero) || got < 32) continue;
            string Text(int at)
            {
                int offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(descriptor.AsSpan(at));
                if (offset <= 0 || offset >= got) return null;
                int end = Array.IndexOf(descriptor, (byte)0, offset, (int)got - offset);
                return Encoding.ASCII.GetString(descriptor, offset, (end < 0 ? (int)got : end) - offset).Trim() is { Length: > 0 } s ? s : null;
            }
            uint bus = BinaryPrimitives.ReadUInt32LittleEndian(descriptor.AsSpan(28));
            string name = string.Join(" ", new[] { Text(12), Text(16) }.Where(s => s != null));
            string instance = InstanceOf(iface);
            found.Add(new((int)BinaryPrimitives.ReadUInt32LittleEndian(number.AsSpan(4)), instance, name, Text(16), Text(24), bus == 7, bus == 17,
                bus == 7 ? DriveLogs.UsbIds(UsbParent(instance)) : null));
        }
        return found;
    }

    public bool Asleep(DiskInfo disk)
    {
        using var handle = CreateFile(@"\\.\PhysicalDrive" + disk.Number, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        return !handle.IsInvalid && GetDevicePowerState(handle, out bool on) && !on;
    }

    public (DriveLogs.Health, string, string) Read(DiskInfo disk, bool asmedia)
    {
        if (!asmedia)
        {
            using var handle = CreateFile(@"\\.\PhysicalDrive" + disk.Number, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle.IsInvalid) return (new DriveLogs.Health(null, null, "the drive could not be opened"), null, null);
            var log = Protocol(handle, 2, 2, 512);
            var health = log == null ? new DriveLogs.Health(null, null, "the drive did not return its health log") : DriveLogs.ParseHealth(log, log.Length);
            var identify = Protocol(handle, 1, 1, 4096);
            var (model, serial) = identify == null ? (null, null) : DriveLogs.ParseIdentify(identify, identify.Length);
            return (health, model, serial);
        }
        // The pass-through needs a read-write handle (SCSI_PASS_THROUGH); only the two read commands are ever sent.
        using (var handle = CreateFile(@"\\.\PhysicalDrive" + disk.Number, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            if (handle.IsInvalid) return (new DriveLogs.Health(null, null, "the drive could not be opened"), null, null);
            var log = PassThrough(handle, DriveLogs.HealthCdb, 512, out int got);
            var health = log == null ? new DriveLogs.Health(null, null, "the bridge did not return the health log") : DriveLogs.ParseHealth(log, got);
            // Identify is optional: a sparse or refused answer leaves the identity to Windows' descriptor, and never the reading.
            var identify = health.Temp != null || health.MediaErrors != null ? PassThrough(handle, DriveLogs.IdentifyCdb, 4096, out _) : null;
            var (model, serial) = identify == null ? (null, null) : DriveLogs.ParseIdentify(identify, identify.Length);
            return (health, model, serial);
        }
    }

    /// SCSI_PASS_THROUGH (x64 layout, 56 bytes) with 32 bytes of sense and the data after it; 5 s timeout, no retry.
    private static byte[] PassThrough(SafeFileHandle handle, byte[] cdb, int length, out int transferred)
    {
        transferred = 0;
        const int Header = 56, Sense = 32, Data = Header + Sense;
        var buffer = new byte[Data + length];
        BinaryPrimitives.WriteUInt16LittleEndian(buffer, Header);
        buffer[6] = (byte)cdb.Length; buffer[7] = Sense; buffer[8] = 1; // SCSI_IOCTL_DATA_IN
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12), (uint)length);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16), 5);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(24), Data);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(32), Header);
        cdb.CopyTo(buffer, 36);
        if (!DeviceIoControl(handle, 0x0004D004, buffer, (uint)buffer.Length, buffer, (uint)buffer.Length, out uint returned, IntPtr.Zero)) return null;
        if (buffer[2] != 0 || returned < Data) return null; // ScsiStatus: anything but GOOD is no answer
        transferred = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(12)), (uint)length);
        return buffer.AsSpan(Data, length).ToArray();
    }

    /// STORAGE_PROTOCOL_SPECIFIC query (as DriveHealth.cs in Pathweft): an NVMe log page or Identify, offsets validated.
    private static byte[] Protocol(SafeFileHandle handle, uint type, uint request, int length)
    {
        var buffer = new byte[48 + length];
        void Put(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset), value);
        Put(0, 50); Put(8, 3); Put(12, type); Put(16, request); Put(24, 40); Put(28, (uint)length);
        if (!DeviceIoControl(handle, 0x002D1400, buffer, (uint)buffer.Length, buffer, (uint)buffer.Length, out uint count, IntPtr.Zero)) return null;
        if (count < 48 || BinaryPrimitives.ReadUInt32LittleEndian(buffer) != 48 || BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4)) != 48) return null;
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(24)), size = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(28));
        if (offset < 40 || size < length || 8UL + offset + size > count) return null;
        return buffer.AsSpan(8 + (int)offset, length).ToArray();
    }

    private static IEnumerable<string> Interfaces()
    {
        var guid = DiskInterface;
        if (CM_Get_Device_Interface_List_SizeW(out uint size, ref guid, null, 0) != 0 || size <= 1) return [];
        var chars = new char[size];
        if (CM_Get_Device_Interface_ListW(ref guid, null, chars, size, 0) != 0) return [];
        return new string(chars).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    /// "\\?\usbstor#disk&ven_x#123&0#{guid}" is the interface of instance "USBSTOR\DISK&VEN_X\123&0".
    private static string InstanceOf(string iface)
    {
        string s = iface.StartsWith(@"\\?\", StringComparison.Ordinal) ? iface[4..] : iface;
        int guid = s.LastIndexOf("#{", StringComparison.Ordinal);
        return (guid > 0 ? s[..guid] : s).Replace('#', '\\');
    }

    /// The nearest USB device above a disk (its enclosure's bridge), "USB\VID_xxxx&PID_yyyy\..."; null when there is none.
    private static string UsbParent(string instance)
    {
        if (CM_Locate_DevNodeW(out uint node, instance, 0) != 0) return null;
        var id = new StringBuilder(512);
        for (int level = 0; level < 4; level++)
        {
            if (CM_Get_Parent(out uint parent, node, 0) != 0) return null;
            node = parent;
            id.Clear();
            if (CM_Get_Device_IDW(node, id, id.Capacity, 0) != 0) return null;
            if (id.ToString().StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase)) return id.ToString();
        }
        return null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW", SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputLength, byte[] output, uint outputLength, out uint returned, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetDevicePowerState(SafeFileHandle device, out bool on);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List_SizeW(out uint size, ref Guid guid, string device, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string device, [Out] char[] buffer, uint length, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint node, string instance, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint parent, uint node, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_IDW(uint node, StringBuilder buffer, int length, uint flags);
}
