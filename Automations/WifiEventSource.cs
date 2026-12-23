using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Networking.Connectivity;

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
        catch (DllNotFoundException ex) { LogOnce($"Wi-Fi service unavailable: {ex.Message}"); }
        catch (EntryPointNotFoundException ex) { LogOnce($"Wi-Fi service unavailable: {ex.Message}"); }
    }

    public bool Matches(AutomationPart wanted, AutomationSignal signal)
    {
        if (wanted == null || signal == null || wanted.Kind != signal.Kind) return false;
        if (wanted.Kind == "wifi.disconnected") return true;
        return SsidMatches(wanted.List("networks"), signal["ssid"]) || SsidMatches(wanted.List("networks"), signal["profile"]);
    }

    public bool? Holds(AutomationPart wanted)
    {
        if (wanted == null) return null;
        var (connected, name) = QueryConnection();
        if (wanted.Kind == "wifi.disconnected") return !connected;
        if (wanted.Kind == "wifi.connected") return connected && SsidMatches(wanted.List("networks"), name);
        return null;
    }

    internal static bool SsidMatches(string[] wantedNetworks, string ssid)
    {
        if (wantedNetworks == null || wantedNetworks.Length == 0) return true;
        if (string.IsNullOrEmpty(ssid)) return false;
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
        catch (DllNotFoundException) { return false; }
    }

    static (bool Connected, string Name) QueryConnection()
    {
        try
        {
            foreach (var profile in NetworkInformation.GetConnectionProfiles())
            {
                if (profile.IsWlanConnectionProfile && profile.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None)
                    return (true, profile.ProfileName ?? "");
            }
        }
        catch (COMException) { }
        return (false, null);
    }

    void OnWlanNotification(IntPtr dataPtr, IntPtr context)
    {
        if (dataPtr == IntPtr.Zero) return;
        var data = Marshal.PtrToStructure<L2NotificationData>(dataPtr);
        if (data.NotificationCode == WlanNotificationAcmConnectionComplete && data.DataPtr != IntPtr.Zero)
        {
            // WLAN_CONNECTION_NOTIFICATION_DATA: wlanConnectionMode(4) + strProfileName(512) + dot11Ssid(36) + dot11BssType(4) + bSecurityEnabled(4) + wlanReasonCode(offset 560)
            if (data.DataSize >= 564 && Marshal.ReadInt32(data.DataPtr, 560) != 0) return;
            string ssid = ReadSsid(IntPtr.Add(data.DataPtr, 516));
            string profile = Marshal.PtrToStringUni(IntPtr.Add(data.DataPtr, 4)) ?? ""; // what Holds can see, usually the same name
            raise?.Invoke(new AutomationSignal("wifi.connected", new Dictionary<string, string> { ["ssid"] = ssid, ["profile"] = profile }));
        }
        else if (data.NotificationCode == WlanNotificationAcmDisconnected)
        {
            raise?.Invoke(new AutomationSignal("wifi.disconnected"));
        }
    }

    static string ReadSsid(IntPtr dot11SsidPtr)
    {
        int len = Marshal.ReadInt32(dot11SsidPtr, 0);
        if (len <= 0 || len > 32) return "";
        byte[] bytes = new byte[len];
        Marshal.Copy(IntPtr.Add(dot11SsidPtr, 4), bytes, 0, len);
        return Encoding.UTF8.GetString(bytes);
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
        WlanRegisterNotification(handle, 0, true, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        WlanCloseHandle(handle, IntPtr.Zero);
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
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr memory);
}
