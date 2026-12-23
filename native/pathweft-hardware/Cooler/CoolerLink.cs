// THERM-14: the cooler's transport. HidCoolerLink talks to the real device; FakeCoolerLink emulates one for verification
// (run --console --cooler-fake <log>), so tests never open the owner's cooler.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Pathweft.Hardware.Cooler;

internal interface ICoolerLink : IDisposable
{
    ushort Product { get; }
    CoolerFamily Family => CoolerFamily.Bs23;
    CoolerTransport Transport => CoolerTransport.Usb;
    string TransportName => Transport == CoolerTransport.Ble ? "Bluetooth" : "USB";
    TimeSpan SilenceTimeout => CoolerDevice.SilenceTimeout;
    /// Sends one output report (report ID first) within timeoutMs; cancel ends the wait early (Windows shutdown).
    /// Throws IOException when the device is gone or stalled, or the write was cancelled.
    void Write(byte[] report, int timeoutMs, CancellationToken cancel);
    /// Reads one input report into buffer; 0 when nothing arrived within the timeout. Throws IOException on failure.
    /// Only the reader thread calls Read and Dispose, so a handle is never closed under an active read.
    int Read(byte[] buffer, int timeoutMs);
    /// THERM-30: the HID strings and release number; null fields where the device gives none.
    CoolerHidInfo Describe();
}

/// PC-11: one physical cooler unit discovered on USB (grouped by parent device) or BLE (by address).
/// UnitId is an opaque SHA-256 hash of the private device identity so raw paths/serials never leave the service.
internal sealed record CoolerUnit(string UnitId, string Model, string Transport, ushort Product, string Path = null, ulong? BleAddress = null)
{
    public static string HashIdentity(string raw)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw ?? ""));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }
}

/// THERM-53: result of one discovery attempt (BS2/BS3 HID -> BS1 USB HID -> BS1 BLE).
internal sealed record CoolerOpenResult(ICoolerLink Link, bool Bs1Unresponsive = false, bool BleUnavailable = false, ulong? BleAddress = null,
    CoolerUnit[] Units = null, string OpenedUnitId = null);

/// THERM-53: link opener delegate with manual-override, BLE-allowed and wantedUnit (PC-11) flags.
internal delegate CoolerOpenResult CoolerOpener(bool allowBle, ulong? lastBleAddress, string wantedUnit);

/// THERM-30 (THRM system_device.go device info): the HID device's own description. Serial is private to the PC.
internal sealed record CoolerHidInfo(string Manufacturer, string ProductName, string Serial, string Release);

internal static class HidCoolerLink
{
    /// PC-11: list present USB cooler units without opening them for control.
    /// Groups HID interfaces of one physical device by its USB\VID_37D7 parent devnode instance ID (hashed).
    public static CoolerUnit[] Units()
    {
        var byUnit = new Dictionary<string, Dictionary<ushort, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in HidPaths())
        {
            ushort product = 0;
            using (var probe = Native.CreateFile(path, 0, Native.ShareReadWrite, IntPtr.Zero, Native.OpenExisting, 0, IntPtr.Zero))
            {
                if (!probe.IsInvalid)
                {
                    var attributes = new Native.HiddAttributes { Size = Marshal.SizeOf<Native.HiddAttributes>() };
                    if (!Native.HidD_GetAttributes(probe, ref attributes) || attributes.VendorId != CoolerProtocol.VendorId) continue;
                    product = attributes.ProductId;
                }
                else if (Refused(path) && TryParsePid(path, out ushort pid))
                {
                    product = pid;
                }
                else continue;
            }
            string usbInstance = UsbParentInstance(path);
            string unitId = CoolerUnit.HashIdentity(usbInstance);
            if (!byUnit.TryGetValue(unitId, out var products)) byUnit[unitId] = products = new();
            products.TryAdd(product, path);
        }
        var units = new List<CoolerUnit>();
        foreach (var (unitId, products) in byUnit)
        {
            foreach (ushort p in CoolerProtocol.Products)
            {
                if (!products.TryGetValue(p, out string path)) continue;
                units.Add(new CoolerUnit(unitId, CoolerProtocol.Model(p), "usb", p, path));
                break;
            }
        }
        return units.ToArray();
    }

    /// PC-11: open only the chosen unit's interface (impersonating console user if refused).
    public static ICoolerLink OpenUnit(CoolerUnit unit)
    {
        var link = OpenPath(unit.Product, unit.Path, out bool denied);
        if (link != null || !denied) return link;
        link = ConsoleUser.Run(() => OpenPath(unit.Product, unit.Path, out _));
        return link ?? throw new UnauthorizedAccessException("Windows refused access to the cooler, also as the signed-in user.");
    }

    private static ICoolerLink OpenPath(ushort product, string path, out bool denied)
    {
        denied = false;
        var handle = Native.CreateFile(path, Native.GenericRead | Native.GenericWrite, Native.ShareReadWrite, IntPtr.Zero,
            Native.OpenExisting, Native.FlagOverlapped, IntPtr.Zero);
        if (handle.IsInvalid) { denied |= Refused(path); handle.Dispose(); return null; }
        int output = CoolerProtocol.ReportLength, input = 64;
        if (Native.HidD_GetPreparsedData(handle, out IntPtr data))
        {
            try
            {
                if (Native.HidP_GetCaps(data, out var caps) == Native.HidpStatusSuccess)
                {
                    if (caps.OutputReportByteLength > 0) output = caps.OutputReportByteLength;
                    if (caps.InputReportByteLength > 0) input = caps.InputReportByteLength;
                }
            }
            finally { Native.HidD_FreePreparsedData(data); }
        }
        return new Link(product, handle, output, input);
    }

    private static bool TryParsePid(string path, out ushort pid)
    {
        pid = 0;
        int idx = path.IndexOf("pid_", StringComparison.OrdinalIgnoreCase);
        return idx >= 0 && idx + 8 <= path.Length && ushort.TryParse(path.AsSpan(idx + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out pid);
    }

    private static string UsbParentInstance(string hidPath)
    {
        string p = hidPath.StartsWith(@"\\?\", StringComparison.Ordinal) ? hidPath[4..] : hidPath;
        int guid = p.IndexOf("#{", StringComparison.Ordinal);
        if (guid > 0) p = p[..guid];
        string instance = p.Replace('#', '\\');
        if (CM_Locate_DevNodeW(out uint devInst, instance, 0) == 0)
        {
            uint cur = devInst;
            for (int depth = 0; depth < 8; depth++)
            {
                if (CM_Get_Parent(out uint parent, cur, 0) != 0) break;
                cur = parent;
                var buf = new char[256];
                if (CM_Get_Device_IDW(cur, buf, buf.Length, 0) == 0)
                {
                    string id = new string(buf).TrimEnd('\0');
                    if (id.StartsWith(@"USB\VID_37D7", StringComparison.OrdinalIgnoreCase)) return id;
                }
            }
        }
        return instance;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(out uint parent, uint devInst, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_IDW(uint devInst, [Out] char[] buffer, int bufferLen, uint flags);

    /// Opens the cooler as the service; when Windows refuses that, opens it as the signed-in console user. THRM's
    /// Flydigi compatibility setting gives the cooler's HID node a DACL that denies LocalSystem (to keep Flydigi's
    /// own SYSTEM service off it) and allows the interactive user, so the service impersonates that user to open it.
    public static ICoolerLink Open()
    {
        var link = OpenAs(out bool denied);
        if (link != null || !denied) return link;
        link = ConsoleUser.Run(() => OpenAs(out _));
        return link ?? throw new UnauthorizedAccessException("Windows refused access to the cooler, also as the signed-in user.");
    }

    /// Enumerates the vendor once, keeps the first interface per product and opens them in THRM's priority order.
    /// denied: a cooler's interface (VID 37D7 in its path) could not be opened because access was refused.
    private static ICoolerLink OpenAs(out bool denied)
    {
        denied = false;
        var found = new Dictionary<ushort, string>();
        foreach (string path in HidPaths())
        {
            using var probe = Native.CreateFile(path, 0, Native.ShareReadWrite, IntPtr.Zero, Native.OpenExisting, 0, IntPtr.Zero);
            if (probe.IsInvalid) { denied |= Refused(path); continue; }
            var attributes = new Native.HiddAttributes { Size = Marshal.SizeOf<Native.HiddAttributes>() };
            if (!Native.HidD_GetAttributes(probe, ref attributes) || attributes.VendorId != CoolerProtocol.VendorId) continue;
            found.TryAdd(attributes.ProductId, path);
        }
        foreach (ushort product in CoolerProtocol.Products)
        {
            if (!found.TryGetValue(product, out string path)) continue;
            var handle = Native.CreateFile(path, Native.GenericRead | Native.GenericWrite, Native.ShareReadWrite, IntPtr.Zero,
                Native.OpenExisting, Native.FlagOverlapped, IntPtr.Zero);
            if (handle.IsInvalid) { denied |= Refused(path); handle.Dispose(); continue; }
            int output = CoolerProtocol.ReportLength, input = 64;
            if (Native.HidD_GetPreparsedData(handle, out IntPtr data))
            {
                try
                {
                    if (Native.HidP_GetCaps(data, out var caps) == Native.HidpStatusSuccess)
                    {
                        if (caps.OutputReportByteLength > 0) output = caps.OutputReportByteLength;
                        if (caps.InputReportByteLength > 0) input = caps.InputReportByteLength;
                    }
                }
                finally { Native.HidD_FreePreparsedData(data); }
            }
            return new Link(product, handle, output, input);
        }
        return null;
    }

    private static bool Refused(string path) =>
        Marshal.GetLastPInvokeError() == 5 && path.Contains("37d7", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> HidPaths()
    {
        Native.HidD_GetHidGuid(out Guid guid);
        IntPtr set = Native.SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, Native.DigcfPresent | Native.DigcfDeviceInterface);
        if (set == new IntPtr(-1)) yield break;
        try
        {
            var data = new Native.SpDeviceInterfaceData { Size = Marshal.SizeOf<Native.SpDeviceInterfaceData>() };
            for (uint i = 0; Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                Native.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                if (size <= 0) continue;
                IntPtr detail = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6); // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W
                    if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref data, detail, size, out _, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(detail + 4);
                    if (!string.IsNullOrEmpty(path)) yield return path;
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { Native.SetupDiDestroyDeviceInfoList(set); }
    }

    private sealed class Link(ushort product, SafeFileHandle handle, int output, int input) : ICoolerLink
    {
        private readonly FileStream stream = new(handle, FileAccess.ReadWrite, 0, isAsync: true);
        private readonly byte[] inbound = new byte[Math.Max(input, 2)];
        private Task<int> pending;

        public ushort Product => product;

        public void Write(byte[] report, int timeoutMs, CancellationToken cancel)
        {
            if (report.Length > output) throw new IOException("Report longer than the device's output report.");
            var padded = new byte[output];
            report.CopyTo(padded, 0);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(timeoutMs);
            try { stream.WriteAsync(padded, 0, padded.Length, limit.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw new IOException("The write was cancelled for shutdown."); }
            catch (OperationCanceledException) { throw new IOException($"The cooler did not accept a report within {timeoutMs} ms."); }
            catch (Exception ex) when (ex is not IOException) { throw new IOException("Writing to the cooler failed: " + ex.Message, ex); }
        }

        public int Read(byte[] buffer, int timeoutMs)
        {
            pending ??= stream.ReadAsync(inbound, 0, inbound.Length);
            if (!pending.Wait(timeoutMs)) return 0;
            var done = pending;
            pending = null;
            int count = done.GetAwaiter().GetResult();
            if (count == 0) throw new IOException("The cooler closed its HID handle.");
            int copied = Math.Min(count, buffer.Length);
            Array.Copy(inbound, buffer, copied);
            return copied;
        }

        public CoolerHidInfo Describe()
        {
            string Text(Func<SafeFileHandle, byte[], int, bool> get)
            {
                var buffer = new byte[256];
                if (handle.IsClosed || !get(handle, buffer, buffer.Length)) return null;
                string text = System.Text.Encoding.Unicode.GetString(buffer);
                int end = text.IndexOf('\0');
                text = (end >= 0 ? text[..end] : text).Trim();
                return text.Length > 0 ? text : null;
            }
            var attributes = new Native.HiddAttributes { Size = Marshal.SizeOf<Native.HiddAttributes>() };
            string release = !handle.IsClosed && Native.HidD_GetAttributes(handle, ref attributes)
                ? $"{attributes.VersionNumber >> 8:X}.{attributes.VersionNumber & 0xFF:X2}" : null;
            return new(Text(Native.HidD_GetManufacturerString), Text(Native.HidD_GetProductString), Text(Native.HidD_GetSerialNumberString), release);
        }

        public void Dispose()
        {
            stream.Dispose(); // Cancels a pending overlapped read; only the reader thread gets here.
            try { pending?.Wait(1000); } catch (AggregateException) { }
        }
    }

    private static class Native
    {
        public const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, ShareReadWrite = 3, OpenExisting = 3, FlagOverlapped = 0x40000000;
        public const int DigcfPresent = 2, DigcfDeviceInterface = 0x10, HidpStatusSuccess = 0x00110000;

        [StructLayout(LayoutKind.Sequential)]
        public struct HiddAttributes { public int Size; public ushort VendorId, ProductId, VersionNumber; }

        [StructLayout(LayoutKind.Sequential)]
        public struct SpDeviceInterfaceData { public int Size; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        public struct HidpCaps
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices, NumberFeatureButtonCaps,
                NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetAttributes(SafeFileHandle device, ref HiddAttributes attributes);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetManufacturerString(SafeFileHandle device, byte[] buffer, int length);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetProductString(SafeFileHandle device, byte[] buffer, int length);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetSerialNumberString(SafeFileHandle device, byte[] buffer, int length);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr data, out HidpCaps caps);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid guid, IntPtr enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid guid, uint index, ref SpDeviceInterfaceData data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SpDeviceInterfaceData data, IntPtr detail, int size, out int required, IntPtr info);
        [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }
}

/// A BS2 Pro emulator. Every report written is appended to the log as one JSON line
/// `{"t":ms,"cmd":"21","payload":"..."}`; answers follow the firmware's behaviour closely enough for the control paths.
internal sealed class FakeCoolerLink : ICoolerLink
{
    private readonly object sync = new();
    private readonly Queue<byte[]> answers = new();
    private readonly string log;
    private readonly long start = Stopwatch.GetTimestamp();
    private readonly ushort[] table = [1700, 2400, 3000, 4000];
    private bool realtime;
    private int gear = 2, rpm, target, tier = 3;
    private bool rgb = true;
    private long lastPeriodic;

    /// THERM-25: while <log>.unplugged exists the emulator is gone: it cannot be opened, writes fail and reads error.
    /// THERM-28: while <log>.silent exists it opens and takes writes (logged) but never answers and sends no status; while
    /// <log>.stuckgear exists a gear selection is acknowledged but the status keeps the old gear; while <log>.lightfail exists
    /// the light commands (41, 42, 43, 44, 46, 47) are refused; while <log>.slowlights exists each light frame (47) takes
    /// 250 ms to be accepted; while <log>.slowstop exists a fan stop (21 0000) takes 800 ms to be accepted and is never
    /// answered. Like the firmware it sends a status about once a second.
    /// THERM-29: <log>.product holds the product ID it reports (hex; the BS2 Pro without it); <log>.button holds a gear 1..4
    /// that the cooler's own button selects at the next status (the file is then removed), leaving realtime control; with
    /// <log>.realtime when it is opened it starts under realtime control at 0 RPM (a cooler Pathweft or THRM left so).
    public FakeCoolerLink(string log, ushort? productOverride = null, string unitId = null)
    {
        this.log = log;
        this.unitId = unitId;
        if (Unplugged) throw new IOException("Fake cooler: unplugged.");
        File.AppendAllText(log, "");
        realtime = File.Exists(log + ".realtime");
        if (productOverride is ushort po) product = po;
        else
        {
            try { if (File.Exists(log + ".product")) product = Convert.ToUInt16(File.ReadAllText(log + ".product").Trim(), 16); }
            catch (Exception ex) when (ex is IOException or FormatException or OverflowException) { }
        }
    }

    private readonly ushort product = CoolerProtocol.Bs2Pro;
    private readonly string unitId;

    private bool Unplugged => File.Exists(log + ".unplugged");
    private bool Silent => File.Exists(log + ".silent");

    public ushort Product => product;

    public void Write(byte[] report, int timeoutMs, CancellationToken cancel)
    {
        if (Unplugged) throw new IOException("Fake cooler: unplugged.");
        if (!CoolerProtocol.TryParse(report, out var frame) || !frame.ChecksumOk) throw new IOException("Fake cooler: malformed report.");
        CoolerProtocol.Validate(frame.Command, frame.Payload);
        if (frame.Command == Cmd.RgbFrame && File.Exists(log + ".slowlights")) Thread.Sleep(250);
        bool slowStop = frame.Command == Cmd.RealtimeRpm && frame.Payload is [0, 0, ..] && File.Exists(log + ".slowstop");
        if (slowStop) Thread.Sleep(800);
        lock (sync)
        {
            File.AppendAllText(log, JsonSerializer.Serialize(new
            {
                t = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                unit = unitId,
                cmd = frame.Command.ToString("X2"),
                payload = Convert.ToHexString(frame.Payload),
                length = report.Length,
            }) + "\n");
            byte[] p = frame.Payload;
            if (Silent || slowStop) return;
            // Fake-only fault injection: the app's DEBUG scenario can exercise a Release-published console service.
            if (frame.Command == Cmd.RgbCommit && File.Exists(log + ".commit-ack-lost")) return;
            // Issue 82: while <log>.offloss exists a strip switch-off (46 00) takes effect but its answer is lost.
            if (frame.Command == Cmd.RgbEnable && p is [0, ..] && File.Exists(log + ".offloss")) { rgb = false; return; }
            if (File.Exists(log + ".lightfail") && frame.Command is Cmd.RgbInit or Cmd.RgbChunk or Cmd.RgbCommit or Cmd.RgbPreset or Cmd.RgbEnable or Cmd.RgbFrame)
            {
                Answer(frame.Command, [0]);
                return;
            }
            if (File.Exists(log + ".stuckgear") && frame.Command is Cmd.FixedGear or Cmd.GearRpm)
            {
                Answer(frame.Command, [1]); Status();
                return;
            }
            if (frame.Command == Cmd.GearLight && File.Exists(log + ".gearlight-fail"))
            {
                Answer(frame.Command, [0]);
                return;
            }
            if (frame.Command is Cmd.Initialize or Cmd.ClearLatch or Cmd.FactoryReset)
            {
                if (File.Exists(log + ".maint-timeout")) return;
                if (File.Exists(log + ".maint-reject")) { Answer(frame.Command, [0]); return; }
                if (File.Exists(log + ".maint-empty")) { Answer(frame.Command, []); return; }
                if (File.Exists(log + ".maint-badsum"))
                {
                    byte[] bad = CoolerProtocol.Report(frame.Command, [1], 0)[1..];
                    bad[^1] ^= 0xFF;
                    answers.Enqueue(bad);
                    return;
                }
                if (frame.Command == Cmd.Initialize && File.Exists(log + ".maint-already"))
                {
                    Answer(frame.Command, [5]);
                    return;
                }
                if (frame.Command == Cmd.Initialize)
                {
                    realtime = false; gear = 1; target = rpm = table[0];
                    Answer(frame.Command, [1]); Status();
                    return;
                }
                if (frame.Command == Cmd.ClearLatch)
                {
                    Answer(frame.Command, [1]);
                    return;
                }
                if (frame.Command == Cmd.FactoryReset)
                {
                    table[0] = 1700; table[1] = 2400; table[2] = 3000; table[3] = 4000;
                    realtime = false; gear = 1; target = rpm = table[0]; rgb = false;
                    Answer(frame.Command, [1]); Status();
                    return;
                }
            }
            switch (frame.Command)
            {
                case Cmd.FirmwareVersion: Answer(frame.Command, [1, 0, 2, 0, 7]); break;
                // THERM-30: an initialized controller, made-up identity bytes and runtime profile 1.
                case Cmd.ConfigState: Answer(frame.Command, [2]); break;
                case Cmd.DeviceId: Answer(frame.Command, [0xFA, 0x4E, 0x00, 0x00, 0x00, 0x01]); break;
                case Cmd.RuntimeProfile: Answer(frame.Command, [1]); break;
                case Cmd.IdentityBlock: Answer(frame.Command, [0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x70, 0xFA, 0x4E, 0x00, 0x00, 0x00, 0x01]); break;
                case Cmd.Capability: Answer(frame.Command, [(byte)tier]); break;
                case Cmd.GearTable:
                    Answer(frame.Command, [.. table.SelectMany(v => new[] { (byte)v, (byte)(v >> 8) })]); break;
                case Cmd.RpmState: Answer(frame.Command, [(byte)rpm, (byte)(rpm >> 8), (byte)target, (byte)(target >> 8)]); break;
                case Cmd.RgbStatus: Answer(frame.Command, [(byte)(rgb ? 1 : 0)]); break;
                case Cmd.WorkMode: Answer(frame.Command, [(byte)(realtime ? 5 : gear)]); break;
                case Cmd.EnterRealtime: Answer(frame.Command, [(byte)(realtime ? 3 : 1)]); realtime = true; break;
                case Cmd.ExitRealtime: Answer(frame.Command, [(byte)(realtime ? 1 : 2)]); realtime = false; break;
                case Cmd.RealtimeRpm:
                    if (!realtime) { Answer(frame.Command, [2]); break; }
                    target = rpm = p[0] | p[1] << 8;
                    Answer(frame.Command, [1]); Status(); break;
                case Cmd.FixedGear:
                    realtime = false; gear = p[0]; target = rpm = table[gear - 1];
                    Answer(frame.Command, [1]); Status(); break;
                case Cmd.GearRpm:
                    realtime = false; gear = p[0] + 1; table[p[0]] = (ushort)(p[1] | p[2] << 8); target = rpm = table[p[0]];
                    Answer(frame.Command, [1]); Status(); break;
                case Cmd.RgbEnable: rgb = p.Length > 0 && p[0] == 1; Answer(frame.Command, [1]); break;
                default: Answer(frame.Command, [1]); break;
            }
        }
    }

    private void Answer(byte command, byte[] payload) => answers.Enqueue(CoolerProtocol.Report(command, payload, 0)[1..]);

    private void Status()
    {
        // THERM-24 (S207): <log>.ceiling holds the max-gear code the emulator reports (hex; 6, the overclock ceiling, without it).
        int code = 6;
        try { if (File.Exists(log + ".ceiling")) code = Convert.ToInt32(File.ReadAllText(log + ".ceiling").Trim(), 16) & 0xF; }
        catch (Exception ex) when (ex is IOException or FormatException) { }
        byte g = (byte)(gear switch { 1 => 0x8, 2 => 0xA, 3 => 0xC, _ => 0xE } | code << 4);
        Answer(Cmd.Status, [g, (byte)(realtime ? 1 : 0), 0, (byte)rpm, (byte)(rpm >> 8), (byte)target, (byte)(target >> 8)]);
    }

    private void Button()
    {
        string file = log + ".button";
        try
        {
            if (!File.Exists(file)) return;
            int pressed = Math.Clamp(int.Parse(File.ReadAllText(file).Trim()), 1, 4);
            File.Delete(file);
            realtime = false;
            gear = pressed;
            target = rpm = table[gear - 1];
        }
        catch (Exception ex) when (ex is IOException or FormatException or OverflowException) { }
    }

    public CoolerHidInfo Describe() => new("Fake Manufacturer", "Fake Cooler", "FAKE-0001", "1.00");

    public int Read(byte[] buffer, int timeoutMs)
    {
        if (Unplugged) throw new IOException("Fake cooler: unplugged.");
        lock (sync)
        {
            if (answers.Count == 0 && !Silent && (lastPeriodic == 0 || Stopwatch.GetElapsedTime(lastPeriodic) >= TimeSpan.FromSeconds(1)))
            {
                lastPeriodic = Stopwatch.GetTimestamp();
                Button();
                Status();
            }
            if (answers.TryDequeue(out var answer))
            {
                buffer[0] = CoolerProtocol.ReportId;
                answer.CopyTo(buffer, 1);
                return answer.Length + 1;
            }
        }
        Thread.Sleep(Math.Min(timeoutMs, 5));
        return 0;
    }

    public void Dispose() { }
}

/// THERM-53: real discovery order: BS2/BS3 HID -> BS1 USB HID -> BS1 BLE (when allowed and BS1 USB was not unresponsive).
internal static class CoolerDiscovery
{
    public static CoolerOpenResult OpenReal(bool allowBle, ulong? lastBleAddress, string wantedUnit)
    {
        // PC-11: list USB units without opening for control; open only the chosen unit.
        var usbUnits = HidCoolerLink.Units();
        if (usbUnits.Length > 0)
        {
            var (chosenId, needsChoice, _) = CoolerConfig.MatchUnit(wantedUnit, usbUnits.Select(u => u.UnitId).ToArray());
            if (needsChoice || chosenId == null) return new(null, Units: usbUnits);
            var chosen = usbUnits.First(u => string.Equals(u.UnitId, chosenId, StringComparison.OrdinalIgnoreCase));
            var link = HidCoolerLink.OpenUnit(chosen);
            return new(link, Units: usbUnits, OpenedUnitId: chosen.UnitId);
        }

        var bs1Usb = Bs1HidLink.Open(out bool unresponsive);
        if (bs1Usb != null) return new(bs1Usb);
        if (unresponsive) return new(null, Bs1Unresponsive: true);

        if (!allowBle) return new(null);
        try
        {
            var bs1Ble = Bs1BleLink.Open(lastBleAddress, out ulong? addr);
            string bleUnitId = addr is ulong a ? CoolerUnit.HashIdentity($"ble:{a:X12}") : null;
            CoolerUnit[] bleUnits = bleUnitId != null ? [new CoolerUnit(bleUnitId, "BS1", "ble", Bs1Protocol.ProductId, BleAddress: addr)] : null;
            if (bleUnits != null)
            {
                var (chosenId, needsChoice, _) = CoolerConfig.MatchUnit(wantedUnit, [bleUnitId]);
                if (needsChoice || chosenId == null) { bs1Ble?.Dispose(); return new(null, BleAddress: addr, Units: bleUnits); }
            }
            return new(bs1Ble, BleAddress: addr, Units: bleUnits, OpenedUnitId: bleUnitId);
        }
        // A1: also catch AggregateException wrapping BleUnavailableException.
        catch (Exception ex) when (ex is BleUnavailableException || (ex is AggregateException agg && agg.InnerExceptions.Any(e => e is BleUnavailableException)))
        {
            return new(null, BleUnavailable: true);
        }
    }

    /// Fake discovery for `--cooler-fake <log>`: selects BS1 USB (`<log>.bs1-usb`), BS1 BLE (`<log>.bs1-ble`),
    /// `<log>.units` (PC-11 multi-unit), or the existing BS2/BS3 `FakeCoolerLink`.
    public static CoolerOpenResult OpenFake(string log, bool allowBle, ulong? lastBleAddress, string wantedUnit)
    {
        if (File.Exists(log + ".unplugged")) throw new IOException("Fake cooler: unplugged.");
        if (File.Exists(log + ".units"))
        {
            var units = new List<CoolerUnit>();
            foreach (string raw in File.ReadAllLines(log + ".units"))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                ushort prod = Convert.ToUInt16(parts[1], 16);
                units.Add(new CoolerUnit(parts[0], CoolerProtocol.Model(prod), "usb", prod));
            }
            if (units.Count == 0) return new(null);
            var arr = units.ToArray();
            var (chosenId, needsChoice, _) = CoolerConfig.MatchUnit(wantedUnit, arr.Select(u => u.UnitId).ToArray());
            if (needsChoice || chosenId == null) return new(null, Units: arr);
            var chosen = arr.First(u => string.Equals(u.UnitId, chosenId, StringComparison.OrdinalIgnoreCase));
            return new(new FakeCoolerLink(log, chosen.Product, chosen.UnitId), Units: arr, OpenedUnitId: chosen.UnitId);
        }
        if (File.Exists(log + ".bs1-usb"))
        {
            if (File.Exists(log + ".bs1-unresponsive")) return new(null, Bs1Unresponsive: true);
            return new(new FakeBs1Link(log, CoolerTransport.Usb));
        }
        if (File.Exists(log + ".bs1-ble"))
        {
            if (!allowBle) return new(null);
            if (File.Exists(log + ".ble-unavailable")) return new(null, BleUnavailable: true);
            if (File.Exists(log + ".ble-cccd-fail") || File.Exists(log + ".ble-bogus")) return new(null);
            return new(new FakeBs1Link(log, CoolerTransport.Ble), BleAddress: lastBleAddress ?? 0x112233445566UL);
        }
        return new(new FakeCoolerLink(log));
    }
}

/// THERM-53: fake BS1 USB HID / BLE link with marker-file fault injection and raw wire logging.
internal sealed class FakeBs1Link : ICoolerLink
{
    private readonly object sync = new();
    private readonly Queue<byte[]> rx = new();
    private readonly string log;
    private readonly CoolerTransport transport;
    private readonly long start = Stopwatch.GetTimestamp();
    private bool realtime, stopped;
    private int gear = 2, rpm = 2100, target = 2100;
    private long lastPeriodic;

    public FakeBs1Link(string log, CoolerTransport transport)
    {
        this.log = log;
        this.transport = transport;
        if (Unplugged) throw new IOException("Fake BS1: unplugged.");
        File.AppendAllText(log, "");
        EnqueueStatus();
    }

    public ushort Product => Bs1Protocol.ProductId;
    public CoolerFamily Family => CoolerFamily.Bs1;
    public CoolerTransport Transport => transport;
    public TimeSpan SilenceTimeout => transport == CoolerTransport.Usb
        ? TimeSpan.FromMilliseconds(Bs1Protocol.HidNoDataTimeoutMs)
        : CoolerDevice.SilenceTimeout;

    private bool Unplugged => File.Exists(log + ".unplugged");
    private bool Silent => File.Exists(log + ".silent");

    public void Write(byte[] report, int timeoutMs, CancellationToken cancel)
    {
        if (Unplugged) throw new IOException("Fake BS1: unplugged.");
        byte[] frameBytes;
        if (transport == CoolerTransport.Usb)
        {
            if (report.Length != Bs1Protocol.UsbReportLength || report[0] != Bs1Protocol.UsbReportId)
                throw new IOException("Fake BS1 USB: invalid 32-byte envelope.");
            int len = report[4];
            if (report[1] != 0x5A || report[2] != 0xA5 || len < 2 || 4 + len >= Bs1Protocol.UsbReportLength)
                throw new IOException("Fake BS1 USB: malformed frame in envelope.");
            frameBytes = new byte[2 + len + 1];
            Array.Copy(report, 1, frameBytes, 0, 2 + len);
            frameBytes[^1] = report[Bs1Protocol.UsbReportLength - 1];
        }
        else
        {
            frameBytes = report;
        }
        if (!Bs1Protocol.TryParseIncoming(frameBytes, out var frame) || !frame.ChecksumOk)
            throw new IOException("Fake BS1: bad checksum or malformed frame.");

        lock (sync)
        {
            File.AppendAllText(log, JsonSerializer.Serialize(new
            {
                t = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                transport = transport == CoolerTransport.Ble ? "ble" : "usb",
                cmd = frame.Command.ToString("X2"),
                payload = Convert.ToHexString(frame.Payload),
                length = report.Length,
                raw = Convert.ToHexString(report),
            }) + "\n");

            if (File.Exists(log + ".write-fail")) throw new IOException("Fake BS1: injected write failure.");
            if (frame.Command == Cmd.RealtimeRpm && stopped && frame.Payload is [var lo, var hi, ..]
                && (lo | (hi << 8)) >= Bs1Protocol.WakeRpm && File.Exists(log + ".disconnect-on-kick"))
            {
                File.WriteAllText(log + ".unplugged", "");
                throw new IOException("Fake BS1: disconnected during kick.");
            }

            switch (frame.Command)
            {
                case Cmd.FixedGear when frame.Payload.Length >= 1:
                    realtime = false;
                    stopped = false;
                    gear = Math.Clamp((int)frame.Payload[0], 1, 4);
                    target = rpm = Bs1Protocol.NominalGearRpm[gear - 1];
                    EnqueueStatus();
                    break;
                case Cmd.EnterRealtime:
                    realtime = true;
                    break;
                case Cmd.RealtimeRpm when frame.Payload.Length >= 2:
                    realtime = true;
                    target = rpm = frame.Payload[0] | (frame.Payload[1] << 8);
                    stopped = target == 0;
                    EnqueueStatus();
                    break;
                case Cmd.RgbStatus:
                case Cmd.PowerOnStart:
                    break;
            }
        }
    }

    private void EnqueueStatus()
    {
        if (Silent) return;
        byte gearByte;
        string overrideFile = log + ".bs1-gear-byte";
        if (File.Exists(overrideFile) && byte.TryParse(File.ReadAllText(overrideFile).Trim(), System.Globalization.NumberStyles.HexNumber, null, out byte parsed))
        {
            gearByte = parsed;
        }
        else if (transport == CoolerTransport.Ble)
        {
            int low = gear switch { 1 => 0x8, 2 => 0xA, 3 => 0xC, _ => 0xE };
            gearByte = (byte)(0x60 | low); // Overclock ceiling 6 + gear nibble
        }
        else
        {
            gearByte = gear switch { 1 => 0x30, 2 => 0x32, 3 => 0x34, _ => 0x36 };
        }
        byte modeByte = (byte)(realtime ? 0x01 : 0x00);
        byte[] frame = Bs1Protocol.BuildFrame(Cmd.Status, [gearByte, modeByte, 0x00, (byte)rpm, (byte)(rpm >> 8), (byte)target, (byte)(target >> 8)]);
        if (transport == CoolerTransport.Usb)
        {
            var pkt = new byte[frame.Length + 1];
            pkt[0] = 0x03;
            frame.CopyTo(pkt, 1);
            rx.Enqueue(pkt);
        }
        else
        {
            rx.Enqueue(frame);
        }
    }

    public int Read(byte[] buffer, int timeoutMs)
    {
        if (Unplugged) throw new IOException("Fake BS1: unplugged.");
        lock (sync)
        {
            if (rx.Count == 0 && !Silent && (lastPeriodic == 0 || Stopwatch.GetElapsedTime(lastPeriodic) >= TimeSpan.FromMilliseconds(500)))
            {
                lastPeriodic = Stopwatch.GetTimestamp();
                EnqueueStatus();
            }
            if (rx.TryDequeue(out var pkt))
            {
                int copied = Math.Min(pkt.Length, buffer.Length);
                Array.Copy(pkt, buffer, copied);
                return copied;
            }
        }
        Thread.Sleep(Math.Min(timeoutMs, 5));
        return 0;
    }

    public CoolerHidInfo Describe() => new("Flydigi", "Flydigi BS1", null, "1.00");

    public void Dispose() { }
}
