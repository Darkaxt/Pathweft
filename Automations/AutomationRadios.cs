using System.ComponentModel;
using System.Runtime.InteropServices;

namespace FileExplorer.Automations;

// After Lenovo Legion Toolkit's WiFi.cs and AirplaneMode.cs
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
internal static class AutomationRadios
{
#if DEBUG
    internal static bool? HasWiFiForVerification;
    internal static bool? HasAirplaneModeForVerification;
#endif

    internal static bool HasWiFi()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null) return HasWiFiForVerification == true;
#endif
        return WithWlanInterfaces((_, list) => list.Length > 0);
    }

    internal static string SetWiFi(bool on)
    {
        if (!HasWiFi()) return "No Wi-Fi adapter was found.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            AutomationSteps.CallsForVerification.Add($"network.wifi {(on ? "on" : "off")}");
            return null;
        }
#endif
        bool ok = WithWlanInterfaces((handle, ids) =>
        {
            var state = new WlanPhyRadioState { PhyIndex = 0, SoftwareState = on ? 1 : 2 };
            IntPtr ptr = Marshal.AllocHGlobal(Marshal.SizeOf<WlanPhyRadioState>());
            try
            {
                Marshal.StructureToPtr(state, ptr, false);
                bool any = false;
                foreach (var id in ids)
                {
                    var guid = id;
                    if (WlanSetInterface(handle, ref guid, OpcodeRadioState, (uint)Marshal.SizeOf<WlanPhyRadioState>(), ptr, IntPtr.Zero) == 0)
                        any = true;
                }
                return any;
            }
            finally { Marshal.FreeHGlobal(ptr); }
        });
        return ok ? null : $"Windows refused to turn Wi-Fi {(on ? "on" : "off")}.";
    }

    internal static bool HasAirplaneMode()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null) return HasAirplaneModeForVerification == true;
#endif
        try
        {
            var type = Type.GetTypeFromCLSID(RadioManagerClsid);
            if (type == null) return false;
            var manager = (IRadioManager)Activator.CreateInstance(type);
            if (manager == null) return false;
            try { return manager.GetSystemRadioState(out _, out _, out _) == 0; }
            finally { Marshal.ReleaseComObject(manager); }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    internal static bool? IsAirplaneModeOn()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null) return false;
#endif
        try
        {
            var type = Type.GetTypeFromCLSID(RadioManagerClsid);
            if (type == null) return null;
            var manager = (IRadioManager)Activator.CreateInstance(type);
            if (manager == null) return null;
            try { return manager.GetSystemRadioState(out int radios, out _, out _) == 0 ? radios == 0 : null; }
            finally { Marshal.ReleaseComObject(manager); }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    internal static string SetAirplaneMode(bool on)
    {
        if (!HasAirplaneMode()) return "Airplane mode is not available on this PC.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            AutomationSteps.CallsForVerification.Add($"network.airplane {(on ? "on" : "off")}");
            return null;
        }
#endif
        try
        {
            var type = Type.GetTypeFromCLSID(RadioManagerClsid);
            if (type == null) return "Airplane mode is not available on this PC.";
            var manager = (IRadioManager)Activator.CreateInstance(type);
            if (manager == null) return "Airplane mode is not available on this PC.";
            try
            {
                // System radio state 0 disables radios (airplane mode on); 1 enables them (airplane mode off).
                int hr = manager.SetSystemRadioState(on ? 0 : 1);
                return hr == 0 ? null : $"Windows refused to turn airplane mode {(on ? "on" : "off")} (code 0x{hr:X8}).";
            }
            finally { Marshal.ReleaseComObject(manager); }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or Win32Exception) { return $"Airplane mode could not be changed: {ex.Message}"; }
    }

    static bool WithWlanInterfaces(Func<IntPtr, Guid[], bool> work)
    {
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr handle) != 0) return false;
            try
            {
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out IntPtr listPtr) != 0 || listPtr == IntPtr.Zero) return false;
                try
                {
                    int count = Marshal.ReadInt32(listPtr);
                    var ids = new Guid[count];
                    int itemSize = Marshal.SizeOf<WlanInterfaceInfo>();
                    for (int i = 0; i < count; i++)
                    {
                        var info = Marshal.PtrToStructure<WlanInterfaceInfo>(IntPtr.Add(listPtr, 8 + i * itemSize));
                        ids[i] = info.Guid;
                    }
                    return work(handle, ids);
                }
                finally { WlanFreeMemory(listPtr); }
            }
            finally { WlanCloseHandle(handle, IntPtr.Zero); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or Win32Exception or InvalidOperationException) { return false; }
    }

    // wlan_intf_opcode_radio_state (wlanapi.h)
    const uint OpcodeRadioState = 4;
    static readonly Guid RadioManagerClsid = new("581333F6-28DB-41BE-BC7A-FF201F12F3F6");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WlanInterfaceInfo
    {
        public Guid Guid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
        public int State;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct WlanPhyRadioState { public uint PhyIndex; public int SoftwareState; public int HardwareState; }

    [ComImport, Guid("DB3AFBFB-08E6-46C6-AA70-BF9A34C30AB7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IRadioManager
    {
        [PreserveSig] int VtblSlot3();
        [PreserveSig] int VtblSlot4();
        [PreserveSig] int GetSystemRadioState(out int state, out int arg2, out int arg3);
        [PreserveSig] int SetSystemRadioState(int state);
    }

    [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr handle);
    [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr memory);
    [DllImport("wlanapi.dll")] static extern uint WlanSetInterface(IntPtr handle, ref Guid interfaceGuid, uint opCode, uint dataSize, IntPtr data, IntPtr reserved);
}
