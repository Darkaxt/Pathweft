using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace FileExplorer.Automations;

// After Lenovo Legion Toolkit's NativeWindowsMessageListener.cs, PowerStateListener.cs, SessionLockUnlockListener.cs,
// DisplayConfigurationListener.cs and BatteryAutoListener.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
internal sealed class WindowEventSource : IAutomationSource
{
    static readonly string[] SupportedKinds =
    [
        "power.adapter", "power.battery", "power.battery_below", "power.battery_above",
        "session.resume", "session.lock", "session.unlock",
        "display.lid_closed", "display.lid_opened", "display.off", "display.on",
        "display.external_connected", "display.external_disconnected", "display.hdr_on", "display.hdr_off",
        "device.connected", "device.disconnected",
    ];

    public string[] Kinds => SupportedKinds;

    readonly object sync = new();
    Action<AutomationSignal> raise;
    Thread thread;
    IntPtr hwnd;
    uint threadId;
    bool disposed;
    bool failedLogged;

    bool wantPower, wantBattery, wantLid, wantDisplayPower, wantSession, wantDevices, wantMonitors, wantHdr;
    PowerLine lastPowerLine = PowerLine.Unknown;
    bool? lastLidOpen, lastDisplayOn, lastHdrOn;
    int lastBatteryPercent = -1;
    HashSet<(long, uint)> lastExternal; // null until Windows has answered once

    /// PC-14: three-state power line; unknown allows no transition and changes no remembered state.
    internal enum PowerLine { Unknown, Battery, Mains }
    internal sealed record PowerReading(PowerLine Line, bool HasBattery, int Percent)
    {
        internal bool OnAc => Line == PowerLine.Mains;
    }

    public void Start(IReadOnlyList<AutomationPart> wanted, Action<AutomationSignal> raise)
    {
        Stop();
        if (wanted == null || wanted.Count == 0) return;

        var kinds = new HashSet<string>(wanted.Select(w => w.Kind), StringComparer.Ordinal);
        wantPower = kinds.Contains("power.adapter") || kinds.Contains("power.battery") || kinds.Contains("session.resume");
        wantBattery = kinds.Contains("power.battery_below") || kinds.Contains("power.battery_above");
        wantLid = kinds.Contains("display.lid_closed") || kinds.Contains("display.lid_opened");
        wantDisplayPower = kinds.Contains("display.off") || kinds.Contains("display.on");
        wantSession = kinds.Contains("session.lock") || kinds.Contains("session.unlock");
        wantDevices = kinds.Contains("device.connected") || kinds.Contains("device.disconnected");
        wantMonitors = kinds.Contains("display.external_connected") || kinds.Contains("display.external_disconnected");
        wantHdr = kinds.Contains("display.hdr_on") || kinds.Contains("display.hdr_off");

        if (!wantPower && !wantBattery && !wantLid && !wantDisplayPower && !wantSession && !wantDevices && !wantMonitors && !wantHdr)
            return;

        this.raise = raise;
        var power = QueryPowerStatus();
        lastPowerLine = power.Line;
        lastLidOpen = null;
        lastDisplayOn = null;
        lastBatteryPercent = power.HasBattery ? power.Percent : -1;
        lastHdrOn = wantHdr ? QueryHdrOn() : null;
        lastExternal = wantMonitors ? ExternalDisplays() : null;

        using var ready = new ManualResetEventSlim(false);
        thread = new Thread(() => RunMessageLoop(ready)) { IsBackground = true, Name = "Automation window events" };
        thread.Start();
        ready.Wait(3000);
    }

    public bool Matches(AutomationPart wanted, AutomationSignal signal)
    {
        if (wanted == null || signal == null || wanted.Kind != signal.Kind) return false;
        return wanted.Kind switch
        {
            "power.battery_below" => BatteryCrossedBelow(wanted.Number("percent", 20), ParseInt(signal["previous"]), ParseInt(signal["percent"])),
            "power.battery_above" => BatteryCrossedAbove(wanted.Number("percent", 80), ParseInt(signal["previous"]), ParseInt(signal["percent"])),
            "device.connected" or "device.disconnected" => DeviceMatches(wanted["device"], signal["device"]),
            _ => true,
        };
    }

    public bool? Holds(AutomationPart wanted)
    {
        if (wanted == null) return null;
        return wanted.Kind switch
        {
            "power.adapter" => QueryPowerStatus().Line switch { PowerLine.Mains => true, PowerLine.Battery => false, _ => null },
            "power.battery" => QueryPowerStatus().Line switch { PowerLine.Battery => true, PowerLine.Mains => false, _ => null },
            "power.battery_below" => QueryPowerStatus() is { HasBattery: true } p ? p.Percent <= wanted.Number("percent", 20) : false,
            "power.battery_above" => QueryPowerStatus() is { HasBattery: true } p ? p.Percent >= wanted.Number("percent", 80) : false,
            "session.lock" => QuerySessionLocked(),
            "session.unlock" => QuerySessionLocked() is { } locked ? !locked : null,
            "display.lid_closed" => lastLidOpen is { } open ? !open : null,
            "display.lid_opened" => lastLidOpen,
            "display.off" => lastDisplayOn is { } on ? !on : null,
            "display.on" => lastDisplayOn,
            "display.external_connected" => ExternalDisplays() is { } there ? there.Count > 0 : null,
            "display.external_disconnected" => ExternalDisplays() is { } none ? none.Count == 0 : null,
            "display.hdr_on" => QueryHdrOn(),
            "display.hdr_off" => QueryHdrOn() is { } hdr ? !hdr : null,
            _ => null,
        };
    }

    internal static bool BatteryCrossedBelow(int threshold, int? previous, int? current)
    {
        if (current is not { } now) return false;
        if (previous is { } prev) return prev > threshold && now <= threshold;
        return now <= threshold;
    }

    internal static bool BatteryCrossedAbove(int threshold, int? previous, int? current)
    {
        if (current is not { } now) return false;
        if (previous is { } prev) return prev < threshold && now >= threshold;
        return now >= threshold;
    }

    internal static bool DeviceMatches(string wantedId, string signalId)
    {
        if (string.IsNullOrWhiteSpace(wantedId)) return true;
        if (string.IsNullOrWhiteSpace(signalId)) return false;
        return string.Equals(wantedId.Trim(), signalId.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    internal static string ConvertDevicePathToInstanceId(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var parts = path.Split('#');
        if (parts.Length < 3) return null;
        string p0 = parts[0].TrimStart('\\', '?');
        return $@"{p0}\{parts[1]}\{parts[2]}".ToUpperInvariant();
    }

    void RunMessageLoop(ManualResetEventSlim ready)
    {
        IntPtr h = IntPtr.Zero, hDev = IntPtr.Zero, hLid = IntPtr.Zero, hDisp = IntPtr.Zero, hBatt = IntPtr.Zero;
        bool wtsRegistered = false;
        string className = "Pathweft_AutoWindow_" + Guid.NewGuid().ToString("N");
        WndProcDelegate procedure = WndProc; // this thread's own: one that outlives a restart keeps its callback

        try
        {
            var wc = new WndClassEx
            {
                Size = (uint)Marshal.SizeOf<WndClassEx>(),
                WndProc = Marshal.GetFunctionPointerForDelegate(procedure),
                Instance = GetModuleHandle(null),
                ClassName = className,
            };
            if (RegisterClassEx(ref wc) == 0)
            {
                LogOnce("Could not register the automation event window class.");
                ready.Set();
                return;
            }

            // Hidden top-level window (not HWND_MESSAGE) so WM_POWERBROADCAST, WM_DISPLAYCHANGE and WTS notifications arrive.
            h = CreateWindowEx(0, className, "Pathweft_AutoEvents", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.Instance, IntPtr.Zero);
            if (h == IntPtr.Zero)
            {
                LogOnce("Could not create the automation event window.");
                UnregisterClass(className, wc.Instance);
                ready.Set();
                return;
            }

            lock (sync) { hwnd = h; threadId = GetCurrentThreadId(); }

            if (wantLid) hLid = RegisterPowerSettingNotification(h, ref GuidLidSwitch, 0);
            if (wantDisplayPower) hDisp = RegisterPowerSettingNotification(h, ref GuidConsoleDisplay, 0);
            if (wantBattery) hBatt = RegisterPowerSettingNotification(h, ref GuidBatteryPercentage, 0);
            if (wantSession) wtsRegistered = WTSRegisterSessionNotification(h, 0);
            if (wantDevices) hDev = RegisterAllDeviceNotifications(h);

            ready.Set();

            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            LogOnce($"Automation window event source failed: {ex.Message}");
            ready.Set();
        }
        finally
        {
            lock (sync) if (hwnd == h) { hwnd = IntPtr.Zero; threadId = 0; }
            if (hDev != IntPtr.Zero) UnregisterDeviceNotification(hDev);
            if (hLid != IntPtr.Zero) UnregisterPowerSettingNotification(hLid);
            if (hDisp != IntPtr.Zero) UnregisterPowerSettingNotification(hDisp);
            if (hBatt != IntPtr.Zero) UnregisterPowerSettingNotification(hBatt);
            if (wtsRegistered && h != IntPtr.Zero) WTSUnRegisterSessionNotification(h);
            if (h != IntPtr.Zero) DestroyWindow(h);
            UnregisterClass(className, GetModuleHandle(null));
            GC.KeepAlive(procedure);
        }
    }

    IntPtr WndProc(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WmPowerBroadcast: HandlePowerBroadcast(wParam, lParam); break;
            case WmWtsSessionChange: HandleSessionChange(wParam); break;
            case WmDeviceChange: HandleDeviceChange(wParam, lParam); break;
            case WmDisplayChange: HandleDisplayChange(); break;
        }
        return DefWindowProc(h, msg, wParam, lParam);
    }

    void HandlePowerBroadcast(IntPtr wParam, IntPtr lParam)
    {
        int code = wParam.ToInt32();
        if (code == PbtApmResumeAutomatic)
        {
            Emit("session.resume");
            CheckPowerChanges();
            return;
        }
        if (code == PbtApmPowerStatusChange)
        {
            CheckPowerChanges();
            return;
        }
        if (code != PbtPowerSettingChange || lParam == IntPtr.Zero) return;

        var setting = Marshal.PtrToStructure<PowerBroadcastSetting>(lParam);
        int value = setting.DataLength >= 4 ? Marshal.ReadInt32(lParam, Marshal.SizeOf<PowerBroadcastSetting>() - 4) : setting.Data;

        if (setting.PowerSetting == GuidLidSwitch)
        {
            bool open = value != 0;
            bool changed = StateChanged(lastLidOpen, open);
            lastLidOpen = open;
            if (changed) Emit(open ? "display.lid_opened" : "display.lid_closed");
        }
        else if (setting.PowerSetting == GuidConsoleDisplay)
        {
            bool on = value != 0;
            bool changed = StateChanged(lastDisplayOn, on);
            lastDisplayOn = on;
            if (changed) Emit(on ? "display.on" : "display.off");
        }
        else if (setting.PowerSetting == GuidBatteryPercentage)
        {
            EmitBatteryChange(value);
        }
    }

    internal static bool StateChanged(bool? previous, bool current) => previous is { } before && before != current;

    /// PC-14: unknown fires no event and changes no remembered state (mains -> unknown -> mains fires nothing).
    internal static string NextPowerEvent(ref PowerLine lastKnown, PowerLine current)
    {
        if (current == PowerLine.Unknown) return null;
        if (lastKnown == PowerLine.Unknown) { lastKnown = current; return null; }
        if (current == lastKnown) return null;
        lastKnown = current;
        return current == PowerLine.Mains ? "power.adapter" : "power.battery";
    }

    void CheckPowerChanges()
    {
        var p = QueryPowerStatus();
        if (NextPowerEvent(ref lastPowerLine, p.Line) is { } kind) Emit(kind);
        if (wantBattery && p.HasBattery) EmitBatteryChange(p.Percent);
    }

    void EmitBatteryChange(int percent)
    {
        int prev = lastBatteryPercent;
        if (percent == prev) return;
        lastBatteryPercent = percent;
        if (prev < 0) return;
        var about = new Dictionary<string, string>
        {
            ["previous"] = prev.ToString(),
            ["percent"] = percent.ToString(),
        };
        if (percent < prev) Emit("power.battery_below", about);
        if (percent > prev) Emit("power.battery_above", about);
    }

    void HandleSessionChange(IntPtr wParam)
    {
        int code = wParam.ToInt32();
        if (code == WtsSessionLock) Emit("session.lock");
        else if (code == WtsSessionUnlock) Emit("session.unlock");
    }

    void HandleDeviceChange(IntPtr wParam, IntPtr lParam)
    {
        int ev = wParam.ToInt32();
        if (ev == DbtDevNodesChanged) { HandleMonitors(); return; } // sent to every window: a display that is plugged in without being used
        if (ev != DbtDeviceArrival && ev != DbtDeviceRemoveComplete) return;
        if (lParam == IntPtr.Zero) return;

        int devType = Marshal.ReadInt32(lParam, 4);
        if (devType != DbtDevTypDeviceInterface) return;

        string name = Marshal.PtrToStringUni(IntPtr.Add(lParam, 28));
        bool arrived = ev == DbtDeviceArrival;

        if (wantDevices && !string.IsNullOrEmpty(name))
        {
            string id = ConvertDevicePathToInstanceId(name) ?? name;
            Emit(arrived ? "device.connected" : "device.disconnected", new Dictionary<string, string> { ["device"] = id });
        }
    }

    /// By the displays that are there, so the built-in one (which comes and goes with the lid and the graphics mode) counts for neither.
    void HandleMonitors()
    {
        if (!wantMonitors) return;
        if (ExternalDisplays() is not { } now) return; // Windows is still changing them: its next notice asks again
        if (lastExternal == null) { lastExternal = now; return; } // the first answer is the state at the start, not a change
        bool came = now.Except(lastExternal).Any(), went = lastExternal.Except(now).Any();
        lastExternal = now;
        if (came) Emit("display.external_connected");
        if (went) Emit("display.external_disconnected");
    }

    void HandleDisplayChange()
    {
        HandleMonitors();
        if (!wantHdr) return;
        bool? hdr = QueryHdrOn();
        if (hdr is { } now && StateChanged(lastHdrOn, now))
        {
            lastHdrOn = now;
            Emit(now ? "display.hdr_on" : "display.hdr_off");
        }
        else if (hdr.HasValue)
        {
            lastHdrOn = hdr;
        }
    }

    void Emit(string kind, Dictionary<string, string> about = null) => raise?.Invoke(new AutomationSignal(kind, about));

    void LogOnce(string message)
    {
        if (failedLogged) return;
        failedLogged = true;
        Trace.WriteLine(message);
    }

    void Stop()
    {
        Thread t;
        uint tid;
        lock (sync)
        {
            t = thread;
            tid = threadId;
            thread = null;
            raise = null;
        }
        if (tid != 0) PostThreadMessage(tid, WmQuit, IntPtr.Zero, IntPtr.Zero);
        if (t != null && t != Thread.CurrentThread) t.Join(2000);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
    }

    internal static PowerReading QueryPowerStatus() =>
        GetSystemPowerStatus(out var s) ? ParsePowerStatus(true, s.ACLineStatus, s.BatteryFlag, s.BatteryLifePercent) : new(PowerLine.Unknown, false, 100);

    /// PC-14: pure three-state parser shared by the event source, conditions and tests.
    internal static PowerReading ParsePowerStatus(bool ok, byte acLineStatus, byte batteryFlag, byte batteryLifePercent)
    {
        if (!ok) return new(PowerLine.Unknown, false, 100);
        PowerLine line = acLineStatus == 1 ? PowerLine.Mains : acLineStatus == 0 ? PowerLine.Battery : PowerLine.Unknown;
        bool hasBattery = (batteryFlag & 128) == 0 && batteryFlag != 255 && batteryLifePercent <= 100;
        int pct = hasBattery ? batteryLifePercent : 100;
        return new(line, hasBattery, pct);
    }

    internal static bool HasLidSwitch()
    {
        return GetPwrCapabilities(out var cap) && cap.LidPresent != 0;
    }

    static bool? QuerySessionLocked()
    {
        const uint ownSession = 0xFFFFFFFF;
        if (!WTSQuerySessionInformation(IntPtr.Zero, ownSession, WtsSessionInfoEx, out var buf, out uint bytes)) return null;
        try
        {
            if (bytes < 20) return null;
            int level = Marshal.ReadInt32(buf, 0);
            if (level != 1) return null;
            // WTSINFOEX_LEVEL1.SessionFlags is at offset 16 (Level:4, Reserved:4, SessionId:4, SessionState:4, SessionFlags:4).
            int flags = Marshal.ReadInt32(buf, 16);
            return flags switch { 0 => true, 1 => false, _ => null }; // WTS_SESSIONSTATE_LOCK, _UNLOCK, _UNKNOWN
        }
        finally { WTSFreeMemory(buf); }
    }

    /// Built in: internal, LVDS, embedded DisplayPort and embedded UDI.
    internal static bool IsBuiltIn(uint technology) => technology is 0x80000000 or 6 or 11 or 13;

    /// Null when Windows does not say, as while they change between its two answers.
    static HashSet<(long, uint)> ExternalDisplays()
    {
        const uint allPaths = 1;
        const int tooSmall = 122; // ERROR_INSUFFICIENT_BUFFER
        DisplayPathInfo[] path;
        uint paths;
        for (int again = 0; ; again++)
        {
            if (GetDisplayConfigBufferSizes(allPaths, out paths, out uint modes) != 0) return null;
            path = new DisplayPathInfo[paths];
            int result = QueryDisplayConfig(allPaths, ref paths, path, ref modes, new byte[modes * 64], IntPtr.Zero);
            if (result == 0) break;
            if (result != tooSmall || again == 2) return null;
        }
        return path.Take((int)paths).Where(p => p.Available != 0 && !IsBuiltIn(p.TargetTechnology)).Select(p => (p.TargetAdapter, p.TargetId)).ToHashSet();
    }

    static bool? QueryHdrOn()
    {
        const uint onlyActive = 2;
        if (GetDisplayConfigBufferSizes(onlyActive, out uint paths, out uint modes) != 0) return null;
        var path = new DisplayPathInfo[paths];
        var mode = new byte[modes * 64];
        if (QueryDisplayConfig(onlyActive, ref paths, path, ref modes, mode, IntPtr.Zero) != 0) return null;
        bool anySupported = false;
        foreach (var p in path.Take((int)paths))
        {
            // Automatic colour management is an advanced colour mode too; where Windows tells them apart, only HDR counts.
            var newer = new DisplayConfigGetAdvancedColorInfo2 { Type = 15, Size = Marshal.SizeOf<DisplayConfigGetAdvancedColorInfo2>(), Adapter = p.TargetAdapter, Id = p.TargetId };
            if (DisplayConfigGetDeviceInfo(ref newer) == 0)
            {
                if ((newer.Value & 16) != 0) anySupported = true;
                if (newer.ActiveColorMode == 2) return true;
                continue;
            }
            var info = new DisplayConfigGetAdvancedColorInfo { Type = 9, Size = Marshal.SizeOf<DisplayConfigGetAdvancedColorInfo>(), Adapter = p.TargetAdapter, Id = p.TargetId };
            if (DisplayConfigGetDeviceInfo(ref info) != 0) continue;
            if ((info.Value & 1) != 0) anySupported = true;
            if ((info.Value & 2) != 0) return true;
        }
        return anySupported ? false : null;
    }

    static IntPtr RegisterAllDeviceNotifications(IntPtr h)
    {
        var filter = new DevBroadcastDeviceInterface
        {
            Size = (uint)Marshal.SizeOf<DevBroadcastDeviceInterface>(),
            DeviceType = DbtDevTypDeviceInterface,
        };
        IntPtr ptr = Marshal.AllocHGlobal((int)filter.Size);
        try
        {
            Marshal.StructureToPtr(filter, ptr, false);
            return RegisterDeviceNotification(h, ptr, DeviceNotifyWindowHandle | DeviceNotifyAllInterfaceClasses);
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    static int? ParseInt(string s) => int.TryParse(s, out int n) ? n : null;

    const uint WmQuit = 0x0012, WmDisplayChange = 0x007E, WmPowerBroadcast = 0x0218, WmDeviceChange = 0x0219, WmWtsSessionChange = 0x02B1;
    const int PbtApmPowerStatusChange = 0x000A, PbtApmResumeAutomatic = 0x0012, PbtPowerSettingChange = 0x8013;
    const int WtsSessionLock = 7, WtsSessionUnlock = 8, WtsSessionInfoEx = 25;
    const int DbtDevNodesChanged = 7, DbtDeviceArrival = 0x8000, DbtDeviceRemoveComplete = 0x8004, DbtDevTypDeviceInterface = 5;
    const uint DeviceNotifyWindowHandle = 0, DeviceNotifyAllInterfaceClasses = 4;

    static Guid GuidLidSwitch = new("BA3E0F4D-B817-4094-A2D1-D56379E6A0F3");
    static Guid GuidConsoleDisplay = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
    static Guid GuidBatteryPercentage = new("A7AD8041-B45A-4CAE-87A3-EECBB468A9E1");

    delegate IntPtr WndProcDelegate(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WndClassEx
    {
        public uint Size, Style;
        public IntPtr WndProc;
        public int ClsExtra, WndExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public string MenuName, ClassName;
        public IntPtr IconSm;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct NativeMsg { public IntPtr Hwnd; public uint Message; public IntPtr WParam, LParam; public uint Time; public int PtX, PtY; }
    [StructLayout(LayoutKind.Sequential)]
    struct PowerBroadcastSetting { public Guid PowerSetting; public uint DataLength; public int Data; }
    [StructLayout(LayoutKind.Sequential)]
    struct DevBroadcastDeviceInterface { public uint Size, DeviceType, Reserved; public Guid ClassGuid; public short Name; }
    [StructLayout(LayoutKind.Sequential)]
    struct SystemPowerStatus { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public uint BatteryLifeTime, BatteryFullLifeTime; }
    [StructLayout(LayoutKind.Sequential)]
    struct SystemPowerCapabilities
    {
        public byte PowerButtonPresent, SleepButtonPresent, LidPresent, SystemS1, SystemS2, SystemS3, SystemS4, SystemS5;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 68)] public byte[] Rest;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct DisplayPathInfo
    {
        public long SourceAdapter; public uint SourceId, SourceMode, SourceStatus;
        public long TargetAdapter; public uint TargetId, TargetMode, TargetTechnology, Rotation, Scaling, RefreshNumerator, RefreshDenominator, ScanLine; public int Available; public uint TargetStatus, Flags;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct DisplayConfigGetAdvancedColorInfo { public int Type, Size; public long Adapter; public uint Id, Value, ColorEncoding, BitsPerColorChannel; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct DisplayConfigGetAdvancedColorInfo2 { public int Type, Size; public long Adapter; public uint Id, Value, ColorEncoding, BitsPerColorChannel, ActiveColorMode; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    [DllImport("powrprof.dll")] [return: MarshalAs(UnmanagedType.U1)] static extern bool GetPwrCapabilities(out SystemPowerCapabilities cap);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassExW")] static extern ushort RegisterClassEx(ref WndClassEx wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "UnregisterClassW")] static extern bool UnregisterClass(string name, IntPtr instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW")] static extern IntPtr CreateWindowEx(uint exStyle, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] static extern int GetMessage(out NativeMsg msg, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref NativeMsg msg);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] static extern IntPtr DispatchMessage(ref NativeMsg msg);
    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")] static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid guid, uint flags);
    [DllImport("user32.dll")] static extern bool UnregisterPowerSettingNotification(IntPtr handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterDeviceNotificationW")] static extern IntPtr RegisterDeviceNotification(IntPtr recipient, IntPtr filter, uint flags);
    [DllImport("user32.dll")] static extern bool UnregisterDeviceNotification(IntPtr handle);
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] DisplayPathInfo[] path, ref uint modes, [Out] byte[] mode, IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigGetAdvancedColorInfo info);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigGetAdvancedColorInfo2 info);
    [DllImport("wtsapi32.dll")] static extern bool WTSRegisterSessionNotification(IntPtr h, uint flags);
    [DllImport("wtsapi32.dll")] static extern bool WTSUnRegisterSessionNotification(IntPtr h);
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "WTSQuerySessionInformationW")] static extern bool WTSQuerySessionInformation(IntPtr server, uint sid, int infoClass, out IntPtr buffer, out uint bytes);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr memory);
}
