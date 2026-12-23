// THERM-29: device-arrival notices for the cooler, ported from THRM (https://github.com/TIANLI0/THRM, 655646e)
// internal/powernotify/hid_windows.go: CM_Register_Notification on the HID device interface class; an arrival whose
// symbolic link names the cooler's vendor wakes the reconnect at once instead of waiting out the backoff.
using System.Runtime.InteropServices;

namespace Pathweft.Hardware.Cooler;

internal sealed class CoolerArrival : IDisposable
{
    private static readonly Guid HidInterface = new("4d1e55b2-f16f-11cf-88cb-001111000030");
    // cfgmgr32.h: CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE = 0 (1 is DEVICEHANDLE); CM_NOTIFY_ACTION_DEVICEINTERFACEARRIVAL = 0.
    private const int FilterTypeDeviceInterface = 0, ActionInterfaceArrival = 0, SymbolicLinkOffset = 24;
    private const string VendorTag = "vid_37d7&";
    private const string Bs1DeviceTag = "vid_04a0&pid_2501";

    private readonly Action arrived;
    private readonly ServiceLog log;
    private readonly Callback callback; // Kept alive while registered.
    private IntPtr handle;

    private CoolerArrival(Action arrived, ServiceLog log)
    {
        this.arrived = arrived;
        this.log = log;
        callback = OnNotify;
    }

    /// Registers for HID interface arrivals; null (logged) when Windows refuses, and the backoff reconnect still works.
    public static CoolerArrival Register(Action arrived, ServiceLog log)
    {
        var arrival = new CoolerArrival(arrived, log);
        var filter = new Filter { Size = Marshal.SizeOf<Filter>(), FilterType = FilterTypeDeviceInterface, ClassGuid = HidInterface };
        int result = CM_Register_Notification(ref filter, IntPtr.Zero, arrival.callback, out arrival.handle);
        if (result == 0) { log.Write("Cooler: device-arrival notices registered."); return arrival; }
        log.Write($"Cooler: device-arrival notices are unavailable (CONFIGRET {result}); reconnecting on the backoff only.");
        return null;
    }

    private int OnNotify(IntPtr notify, IntPtr context, int action, IntPtr data, int size)
    {
        if (action != ActionInterfaceArrival || data == IntPtr.Zero || size <= SymbolicLinkOffset) return 0;
        string link = Marshal.PtrToStringUni(data + SymbolicLinkOffset, (size - SymbolicLinkOffset) / 2).TrimEnd('\0');
        // The work runs on the cooler's control thread; the callback only queues it (THRM runs it asynchronously).
        if (link.Contains(VendorTag, StringComparison.OrdinalIgnoreCase)
            || link.Contains(Bs1DeviceTag, StringComparison.OrdinalIgnoreCase)) arrived();
        return 0;
    }

    public void Dispose()
    {
        if (handle == IntPtr.Zero) return;
        int result = CM_Unregister_Notification(handle);
        handle = IntPtr.Zero;
        log.Write(result == 0 ? "Cooler: device-arrival notices removed." : $"Cooler: removing the device-arrival notices failed (CONFIGRET {result}).");
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Callback(IntPtr notify, IntPtr context, int action, IntPtr data, int size);

    // CM_NOTIFY_FILTER: cbSize, Flags, FilterType, Reserved, then a union whose largest member is WCHAR[200] (400 bytes).
    [StructLayout(LayoutKind.Explicit, Size = 416)]
    private struct Filter
    {
        [FieldOffset(0)] public int Size;
        [FieldOffset(4)] public int Flags;
        [FieldOffset(8)] public int FilterType;
        [FieldOffset(12)] public int Reserved;
        [FieldOffset(16)] public Guid ClassGuid;
    }

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Register_Notification(ref Filter filter, IntPtr context, Callback callback, out IntPtr notify);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Unregister_Notification(IntPtr notify);
}
