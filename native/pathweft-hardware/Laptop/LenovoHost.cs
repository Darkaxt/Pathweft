// LN-01, LN-11 (docs/LENOVO.md): everything the laptop controls read from or write to the machine goes through ILenovoHost:
// the firmware's WMI interface (root\WMI), Lenovo's energy driver, the keyboard's lighting device and Windows' power state.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// System/Management, System/Drivers.cs, System/Devices.cs, System/Power.cs, Controllers/WindowsPowerModeController.cs.
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Pathweft.Hardware.Laptop;

/// The machine's identity, used only to choose workarounds; it never leaves the service (LN-10).
internal sealed record LenovoMachine(string Type, string Model, string Bios)
{
    /// The generation: the digits after the platform letters ("16ABC8": 8).
    public int Generation
    {
        get
        {
            var m = System.Text.RegularExpressions.Regex.Match(Model ?? "", @"(?<=[A-Z]{3})\d{1,2}", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? int.Parse(m.Value, CultureInfo.InvariantCulture) : 0;
        }
    }

    public bool Has(string text) => Model?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;

    /// The firmware's four-letter family and its version number ("K1CN" and 45 of "K1CN45WW").
    public bool BiosIs(string family) => Bios?.StartsWith(family, StringComparison.OrdinalIgnoreCase) == true;
    public bool BiosBelow(string family, int version) =>
        BiosIs(family) && Bios.Length >= 6 && int.TryParse(Bios.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int v) && v < version;
}

/// PC-14: three-state power line; unknown is never mains or battery.
internal enum PowerLine { Unknown, Battery, Mains }

/// source: adapter, low_wattage, battery or unknown.
internal sealed record PowerNow(string Source, bool BatterySaver, bool HasBattery);

/// The keyboard's lighting device: feature reports of one length (33 for four zones, 960 for per-key lighting).
internal interface ILenovoLights : IDisposable
{
    int Length { get; }
    /// PC-13: parent device identity so two HID collections of one keyboard count as one device.
    string ParentId => null;
    bool Set(byte[] report);
    /// The feature report 7, or null when the device does not answer.
    byte[] Get();
}

internal interface ILenovoHost : IDisposable
{
    LenovoMachine Machine();
    /// Calls a method of the class's first instance and returns one output (null when output is null). Throws WmiUnavailableException when the
    /// class, instance or method is missing, any other exception when the call failed.
    object Call(string cls, string method, string output, params (string Name, object Value)[] inputs);
    List<Dictionary<string, object>> Rows(string cls, params string[] fields);
    /// One control code of Lenovo's energy driver; throws WmiUnavailableException when the driver is missing.
    uint Energy(uint code, uint input);
    /// LN-23: one battery block of Lenovo's energy driver (IOCTL 0x83102138, index 0..2); null when no answer.
    byte[] EnergyBlock(uint code, uint input, int outputSize);
    /// The device with this report length after skipping that many matches, or null.
    ILenovoLights Lights(int length, int skip);
    (PowerLine Line, bool Saver, bool Battery) SystemPower();
    void SetWindowsMode(Guid active, Guid adapter, Guid battery);
    /// Other tools that control the same hardware and are running now.
    string[] Tools();
    /// Whether the discrete graphics card with this vendor and device id is present and working.
    bool DiscretePresent(string vendor, string device);
    /// Calls changed on every firmware power mode event until disposed; null when the event cannot be registered.
    IDisposable WatchMode(Action changed);
    /// KEY-01: calls pressed on every LENOVO_UTILITY_EVENT (PressTypeDataVal) until disposed; null when unavailable.
    IDisposable WatchKeys(Action<int> pressed);
}

internal sealed class LenovoHost : ILenovoHost
{
    private const string Root = @"root\WMI";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private readonly object sync = new();
    private readonly Dictionary<string, ManagementObject> instances = new(StringComparer.Ordinal);
    private SafeFileHandle energy;

    public LenovoMachine Machine()
    {
        string type = null, model = null, bios = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BIOSVersion", null) as string;
        using var search = new ManagementObjectSearcher(@"root\cimv2", "SELECT Name, Version FROM Win32_ComputerSystemProduct");
        foreach (ManagementObject row in search.Get())
            using (row) { type = row["Name"] as string; model = row["Version"] as string; }
        return new((type ?? "").Trim(), (model ?? "").Trim(), (bios ?? "").Trim());
    }

    public object Call(string cls, string method, string output, params (string Name, object Value)[] inputs)
    {
        var instance = Instance(cls);
        try
        {
            using var parameters = inputs.Length > 0 ? instance.GetMethodParameters(method) : null;
            foreach (var (name, value) in inputs) parameters[name] = value;
            using var result = instance.InvokeMethod(method, parameters, new InvokeMethodOptions(null, Timeout));
            return output == null ? null : result?[output] ?? throw new InvalidOperationException($"{method} returned nothing");
        }
        catch (ManagementException ex) when (Missing(ex)) { throw new WmiUnavailableException($"{cls} has no {method}"); }
        catch (ManagementException)
        {
            // The instance may be stale (a driver update): it is looked up again on the next call.
            lock (sync) if (instances.Remove(cls, out var dropped)) dropped.Dispose();
            throw;
        }
    }

    private ManagementObject Instance(string cls)
    {
        lock (sync) if (instances.TryGetValue(cls, out var cached)) return cached;
        try
        {
            using var type = new ManagementClass(Root, cls, null);
            using var all = type.GetInstances();
            var first = all.Cast<ManagementObject>().FirstOrDefault() ?? throw new WmiUnavailableException(cls + " has no instance");
            lock (sync) return instances[cls] = first;
        }
        catch (ManagementException ex) when (Missing(ex)) { throw new WmiUnavailableException(cls + " is not available"); }
    }

    public List<Dictionary<string, object>> Rows(string cls, params string[] fields)
    {
        var rows = new List<Dictionary<string, object>>();
        try
        {
            using var search = new ManagementObjectSearcher(Root, $"SELECT {string.Join(", ", fields)} FROM {cls}");
            foreach (ManagementObject row in search.Get())
                using (row) rows.Add(fields.ToDictionary(f => f, f => row[f]));
        }
        catch (ManagementException ex) when (Missing(ex)) { throw new WmiUnavailableException(cls + " is not available"); }
        return rows;
    }

    private static bool Missing(ManagementException ex) => ex.ErrorCode is ManagementStatus.InvalidClass or ManagementStatus.InvalidNamespace
        or ManagementStatus.NotFound or ManagementStatus.InvalidMethod or ManagementStatus.MethodNotImplemented or ManagementStatus.NotSupported
        or ManagementStatus.InvalidQuery;

    public uint Energy(uint code, uint input)
    {
        lock (sync)
        {
            if (energy is not { IsInvalid: false })
            {
                energy?.Dispose();
                energy = Native.CreateFile(@"\\.\EnergyDrv", 3 /* read and write data */, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
                if (energy.IsInvalid) throw new WmiUnavailableException("Lenovo's energy driver is not available");
            }
            if (!Native.DeviceIoControl(energy, code, ref input, 4, out uint output, 4, out _, IntPtr.Zero))
            {
                int error = Marshal.GetLastPInvokeError();
                energy.Dispose();
                energy = null;
                throw new InvalidOperationException("Lenovo's energy driver refused the request (error " + error + ")");
            }
            return output;
        }
    }

    public byte[] EnergyBlock(uint code, uint input, int outputSize)
    {
        lock (sync)
        {
            if (energy is not { IsInvalid: false })
            {
                energy?.Dispose();
                energy = Native.CreateFile(@"\\.\EnergyDrv", 3, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
                if (energy.IsInvalid) throw new WmiUnavailableException("Lenovo's energy driver is not available");
            }
            var output = new byte[outputSize];
            if (!Native.DeviceIoControl(energy, code, ref input, 4, output, outputSize, out int returned, IntPtr.Zero))
            {
                int error = Marshal.GetLastPInvokeError();
                energy.Dispose();
                energy = null;
                throw new InvalidOperationException("Lenovo's energy driver refused the request (error " + error + ")");
            }
            return returned >= LaptopControl.BatteryFirstUseAt + 2 ? output : null;
        }
    }

    public ILenovoLights Lights(int length, int skip)
    {
        foreach (string path in Native.HidPaths("vid_048d"))
        {
            var handle = Native.CreateFile(path, 3, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (!handle.IsInvalid)
            {
                var attributes = new Native.HidAttributes { Size = Marshal.SizeOf<Native.HidAttributes>() };
                // Four zones: product C9xx; the per-key device is told by its report length and its own compatibility answer.
                if (Native.HidD_GetAttributes(handle, ref attributes) && attributes.VendorId == 0x048D
                    && (length != LenovoKeyboard.ZoneReport || (attributes.ProductId & 0xFF00) == 0xC900) && Native.FeatureLength(handle) == length && skip-- == 0)
                    return new LightsDevice(handle, length, ParentOf(path));
            }
            handle.Dispose();
        }
        return null;
    }

    private static string ParentOf(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        int col = path.IndexOf("&col", StringComparison.OrdinalIgnoreCase);
        if (col > 0) return path[..col];
        int guid = path.IndexOf("#{", StringComparison.Ordinal);
        return guid > 0 ? path[..guid] : path;
    }

    private sealed class LightsDevice(SafeFileHandle handle, int length, string parentId) : ILenovoLights
    {
        public int Length => length;
        public string ParentId => parentId;
        public bool Set(byte[] report) => Native.HidD_SetFeature(handle, report, report.Length);
        public byte[] Get()
        {
            var report = new byte[length];
            report[0] = 7;
            return Native.HidD_GetFeature(handle, report, length) ? report : null;
        }
        public void Dispose() => handle.Dispose();
    }

    public (PowerLine Line, bool Saver, bool Battery) SystemPower()
    {
        if (!Native.GetSystemPowerStatus(out var s)) return (PowerLine.Unknown, false, false);
        var line = s.AcLineStatus == 1 ? PowerLine.Mains : s.AcLineStatus == 0 ? PowerLine.Battery : PowerLine.Unknown;
        return (line, s.SystemStatusFlag == 1, (s.BatteryFlag & 0x80) == 0 && s.BatteryFlag != 255);
    }

    /// Windows' power mode is an overlay on a balanced plan; the two registry values keep the choice for each source.
    public void SetWindowsMode(Guid active, Guid adapter, Guid battery)
    {
        uint error = Native.PowerSetActiveOverlayScheme(active);
        if (error != 0) throw new InvalidOperationException("Windows refused the power mode (error " + error + ")");
        const string key = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";
        try
        {
            Registry.SetValue(key, "ActiveOverlayAcPowerScheme", adapter.ToString());
            Registry.SetValue(key, "ActiveOverlayDcPowerScheme", battery.ToString());
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { } // the active one is set
    }

    private static readonly (string Process, string Name)[] Known =
    [
        ("Lenovo Legion Toolkit", "Lenovo Legion Toolkit"), ("LenovoVantageService", "Lenovo Vantage"), ("LenovoVantage", "Lenovo Vantage"),
        ("Lenovo.Vantage", "Lenovo Vantage"), ("LegionZone", "Legion Zone"), ("LegionSpace", "Legion Space"),
    ];

    public string[] Tools()
    {
        var found = new List<string>();
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                string name;
                try { name = process.ProcessName; } catch (InvalidOperationException) { continue; }
                foreach (var (prefix, tool) in Known)
                    if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !found.Contains(tool)) found.Add(tool);
            }
        return [.. found];
    }

    public bool DiscretePresent(string vendor, string device)
    {
        using var search = new ManagementObjectSearcher(@"root\cimv2", "SELECT DeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE PNPClass = 'Display'");
        foreach (ManagementObject row in search.Get())
            using (row)
                if (row["DeviceID"] is string id && id.Contains("VEN_" + vendor, StringComparison.OrdinalIgnoreCase)
                    && id.Contains("DEV_" + device, StringComparison.OrdinalIgnoreCase) && Convert.ToInt32(row["ConfigManagerErrorCode"], CultureInfo.InvariantCulture) == 0)
                    return true;
        return false;
    }

    public IDisposable WatchMode(Action changed)
    {
        var watcher = new ManagementEventWatcher(new ManagementScope(Root), new WqlEventQuery("SELECT * FROM LENOVO_GAMEZONE_SMART_FAN_MODE_EVENT"));
        try
        {
            watcher.EventArrived += (_, _) => changed();
            watcher.Start();
            return new Watch(watcher);
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException) { watcher.Dispose(); return null; }
    }

    public IDisposable WatchKeys(Action<int> pressed)
    {
        var watcher = new ManagementEventWatcher(new ManagementScope(Root), new WqlEventQuery("SELECT * FROM LENOVO_UTILITY_EVENT"));
        try
        {
            watcher.EventArrived += (_, e) =>
            {
                try
                {
                    if (e.NewEvent?["PressTypeDataVal"] is { } raw)
                        pressed(Convert.ToInt32(raw, CultureInfo.InvariantCulture));
                }
                catch (Exception) { }
            };
            watcher.Start();
            return new Watch(watcher);
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException) { watcher.Dispose(); return null; }
    }

    private sealed class Watch(ManagementEventWatcher watcher) : IDisposable
    {
        public void Dispose()
        {
            try { watcher.Stop(); } catch (ManagementException) { }
            watcher.Dispose();
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            energy?.Dispose();
            foreach (var instance in instances.Values) instance.Dispose();
            instances.Clear();
        }
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct HidAttributes { public int Size; public ushort VendorId, ProductId, Version; }
        [StructLayout(LayoutKind.Sequential)] private struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        public struct PowerStatus { public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref uint input, int inputSize, out uint output, int outputSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref uint input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll")] public static extern bool GetSystemPowerStatus(out PowerStatus status);
        [DllImport("powrprof.dll")] public static extern uint PowerSetActiveOverlayScheme(Guid scheme);
        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetAttributes(SafeFileHandle device, ref HidAttributes attributes);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_SetFeature(SafeFileHandle device, byte[] report, int length);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetFeature(SafeFileHandle device, byte[] report, int length);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, byte[] caps);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetClassDevsW")]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid guid, IntPtr enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid guid, uint index, ref InterfaceData data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceData data, IntPtr detail, int size, out int required, IntPtr info);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        /// HIDP_CAPS.FeatureReportByteLength (the fifth 16-bit field).
        public static int FeatureLength(SafeFileHandle device)
        {
            if (!HidD_GetPreparsedData(device, out IntPtr data)) return 0;
            try
            {
                var caps = new byte[64];
                return HidP_GetCaps(data, caps) == 0x00110000 ? BitConverter.ToUInt16(caps, 8) : 0;
            }
            finally { HidD_FreePreparsedData(data); }
        }

        public static List<string> HidPaths(string containing)
        {
            var paths = new List<string>();
            HidD_GetHidGuid(out Guid guid);
            IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12 /* present, interfaces */);
            if (set == new IntPtr(-1)) return paths;
            try
            {
                var data = new InterfaceData { Size = Marshal.SizeOf<InterfaceData>() };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
                {
                    SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                    if (size <= 0) continue;
                    IntPtr detail = Marshal.AllocHGlobal(size);
                    try
                    {
                        Marshal.WriteInt32(detail, 8); // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W on x64
                        if (SetupDiGetDeviceInterfaceDetail(set, ref data, detail, size, out _, IntPtr.Zero)
                            && Marshal.PtrToStringUni(detail + 4) is { Length: > 0 } path && path.Contains(containing, StringComparison.OrdinalIgnoreCase))
                            paths.Add(path);
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return paths;
        }
    }
}
