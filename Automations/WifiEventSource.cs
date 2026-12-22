using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace FileExplorer.Automations;

// After Lenovo Legion Toolkit's WiFiAutoListener.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
internal sealed class WifiEventSource : IAutomationSource
{
    static readonly string[] SupportedKinds = ["wifi.connected", "wifi.disconnected"];
    public string[] Kinds => SupportedKinds;

    readonly object sync = new();
    Action<AutomationSignal> raise;
    IntPtr wlanHandle;
    WlanCallbackDelegate callbackKeepAlive;
    bool disposed;
    bool failedLogged;

    public void Start(IReadOnlyList<AutomationPart> wanted, Action<AutomationSignal> raise)
    {
        Stop();
        if (wanted == null || wanted.Count == 0) return;

        this.raise = raise;
        callbackKeepAlive = OnWlanNotification;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr handle) != 0)
            {
                LogOnce("Could not open the Windows Wi-Fi service.");
                return;
            }
            uint res = WlanRegisterNotification(handle, WlanNotificationSourceAcm, true, callbackKeepAlive, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (res != 0)
            {
                WlanCloseHandle(handle, IntPtr.Zero);
                LogOnce($"Could not register for Wi-Fi notifications (code {res}).");
                return;
            }
            lock (sync) wlanHandle = handle;
        }
        catch (Exception ex)
        {
            LogOnce($"Wi-Fi event source failed to start: {ex.Message}");
        }
    }

    public bool Matches(AutomationPart wanted, AutomationSignal signal)
    {
        if (wanted == null || signal == null || wanted.Kind != signal.Kind) return false;
        if (wanted.Kind == "wifi.disconnected") return true;
        return SsidMatches(wanted.List("networks"), signal["ssid"]);
    }

    public bool? Holds(AutomationPart wanted)
    {
        if (wanted == null) return null;
        string ssid = QueryConnectedSsid();
        if (wanted.Kind == "wifi.disconnected") return ssid == null;
        if (wanted.Kind == "wifi.connected") return ssid != null && SsidMatches(wanted.List("networks"), ssid);
        return null;
    }

    internal static bool SsidMatches(string[] wantedNetworks, string ssid)
    {
        if (string.IsNullOrEmpty(ssid)) return false;
        if (wantedNetworks == null || wantedNetworks.Length == 0) return true;
        return wantedNetworks.Any(n => string.Equals(n, ssid, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsAvailable()
    {
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr handle) != 0) return false;
            try
            {
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out IntPtr listPtr) != 0 || listPtr == IntPtr.Zero) return false;
                try { return Marshal.ReadInt32(listPtr, 0) > 0; }
                finally { WlanFreeMemory(listPtr); }
            }
            finally { WlanCloseHandle(handle, IntPtr.Zero); }
        }
        catch { return false; }
    }

    static string QueryConnectedSsid()
    {
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr handle) != 0) return null;
            try
            {
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out IntPtr listPtr) != 0 || listPtr == IntPtr.Zero) return null;
                try
                {
                    int count = Marshal.ReadInt32(listPtr, 0);
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr item = IntPtr.Add(listPtr, 8 + i * WlanInterfaceInfoSize);
                        var guid = Marshal.PtrToStructure<Guid>(item);
                        int state = Marshal.ReadInt32(item, 16 + 512);
                        if (state != 1) continue; // wlan_interface_state_connected
                        if (WlanQueryInterface(handle, ref guid, WlanIntfOpcodeCurrentConnection, IntPtr.Zero, out uint size, out IntPtr dataPtr, IntPtr.Zero) != 0 || dataPtr == IntPtr.Zero) continue;
                        try
                        {
                            // WLAN_CONNECTION_ATTRIBUTES: isState(4) + wlanConnectionMode(4) + strProfileName(512) + wlanAssociationAttributes.dot11Ssid(offset 520)
                            if (size >= 524) return ReadSsid(IntPtr.Add(dataPtr, 520));
                        }
                        finally { WlanFreeMemory(dataPtr); }
                    }
                    return null;
                }
                finally { WlanFreeMemory(listPtr); }
            }
            finally { WlanCloseHandle(handle, IntPtr.Zero); }
        }
        catch { return null; }
    }

    void OnWlanNotification(IntPtr dataPtr, IntPtr context)
    {
        if (dataPtr == IntPtr.Zero) return;
        try
        {
            var data = Marshal.PtrToStructure<L2NotificationData>(dataPtr);
            if (data.NotificationCode == WlanNotificationAcmConnectionComplete && data.DataPtr != IntPtr.Zero)
            {
                // WLAN_CONNECTION_NOTIFICATION_DATA: wlanConnectionMode(4) + strProfileName(512) + dot11Ssid(offset 516)
                string ssid = ReadSsid(IntPtr.Add(data.DataPtr, 516));
                Emit("wifi.connected", new Dictionary<string, string> { ["ssid"] = ssid });
            }
            else if (data.NotificationCode == WlanNotificationAcmDisconnected)
            {
                Emit("wifi.disconnected");
            }
        }
        catch { }
    }

    static string ReadSsid(IntPtr dot11SsidPtr)
    {
        int len = Marshal.ReadInt32(dot11SsidPtr, 0);
        if (len <= 0 || len > 32) return "";
        byte[] bytes = new byte[len];
        Marshal.Copy(IntPtr.Add(dot11SsidPtr, 4), bytes, 0, len);
        return Encoding.UTF8.GetString(bytes);
    }

    void Emit(string kind, Dictionary<string, string> about = null)
    {
        var cb = raise;
        if (cb == null) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { cb(new AutomationSignal(kind, about)); }
            catch { }
        });
    }

    void LogOnce(string message)
    {
        if (failedLogged) return;
        failedLogged = true;
        Trace.WriteLine(message);
    }

    void Stop()
    {
        IntPtr handle;
        lock (sync) { handle = wlanHandle; wlanHandle = IntPtr.Zero; raise = null; }
        if (handle == IntPtr.Zero) return;
        try
        {
            WlanRegisterNotification(handle, 0, true, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            WlanCloseHandle(handle, IntPtr.Zero);
        }
        catch { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
    }

    const uint WlanNotificationSourceAcm = 0x00000008;
    const uint WlanNotificationAcmConnectionComplete = 0x0A;
    const uint WlanNotificationAcmDisconnected = 0x15;
    const int WlanIntfOpcodeCurrentConnection = 7;
    const int WlanInterfaceInfoSize = 532; // Guid(16) + Description[256](512) + State(4)

    delegate void WlanCallbackDelegate(IntPtr data, IntPtr context);

    [StructLayout(LayoutKind.Sequential)]
    struct L2NotificationData
    {
        public uint NotificationSource, NotificationCode;
        public Guid InterfaceGuid;
        public uint DataSize;
        public IntPtr DataPtr;
    }

    [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);
    [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);
    [DllImport("wlanapi.dll")] static extern uint WlanRegisterNotification(IntPtr clientHandle, uint source, bool ignoreDuplicate, WlanCallbackDelegate callback, IntPtr context, IntPtr reserved, IntPtr prevSource);
    [DllImport("wlanapi.dll")] static extern uint WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);
    [DllImport("wlanapi.dll")] static extern uint WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opCode, IntPtr reserved, out uint dataSize, out IntPtr data, IntPtr valueType);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr memory);
}
