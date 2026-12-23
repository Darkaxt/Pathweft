using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FileExplorer.Thermals;

// LN-07 (docs/LENOVO.md), MODE-03 (docs/TOOLKIT.md): what belongs to the signed-in user's session, in Pathweft's own process:
// the built-in display's refresh rate (including Windows dynamic refresh rate), Turn off displays, and the lock of a precision
// touchpad (Windows' own switch, which the firmware does not have). After Lenovo Legion Toolkit's RefreshRateFeature.cs,
// PrecisionTouchpadLockFeature.cs, TurnOffMonitorsAutomationStep.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit
// at ab16eb1b) and WindowsDisplayAPI (d251cd7d: wd_PathInfo.cs, wd_PathDisplayTarget.cs, wd_QueryDeviceConfigFlags.cs, wd_SetDisplayConfigFlags.cs).
internal static class DisplayActions
{
#if DEBUG
    /// Verification: the calls that would change the desktop, instead of making them; and the display's rates.
    internal static List<string> CallsForVerification;
    internal static (int Now, int[] Rates)? RatesForVerification;
    internal static bool? DynamicSupportedForVerification;
    internal static bool? DynamicActiveForVerification;
    internal static bool? TouchpadForVerification;
#endif

    static readonly Guid DynamicRefreshRatePropertyGuid = new("D2DB8E11-6861-4D69-912C-EEE5590E1980");
    static readonly object dynCacheGate = new();
    static bool? cachedDynamicSupported;
    static bool displayHooked;

    internal static int PathInfoSize => Marshal.SizeOf<PathInfo>();

    static void EnsureDisplayWatcher()
    {
        lock (dynCacheGate)
        {
            if (displayHooked) return;
            displayHooked = true;
            SystemEvents.DisplaySettingsChanged += (_, _) => { lock (dynCacheGate) cachedDynamicSupported = null; };
        }
    }

    /// MODE-03: reads left-out rates from ThermalsSettings (persisted across processes so the helper's Fn+R sees Settings' choices).
    internal static (HashSet<int> Rates, bool SkipDynamic) LoadExcludedRates()
    {
        var rates = new HashSet<int>();
        bool skipDynamic = false;
        string raw = ThermalsSettings.Read().ExcludedRates;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            foreach (string token in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (token.Equals("dynamic", StringComparison.OrdinalIgnoreCase)) skipDynamic = true;
                else if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int hz) && hz > 1) rates.Add(hz);
            }
        }
        return (rates, skipDynamic);
    }

    /// MODE-03: saves left-out rates to ThermalsSettings; refuses if no rate would stay available.
    internal static bool SetExcludedRates(IEnumerable<int> excluded, bool skipDynamic = false)
    {
        var available = Rates();
        if (available == null) return false;
        var next = new HashSet<int>(excluded ?? []);
        bool hasDynamic = DynamicRateSupported();
        int remaining = available.Value.Rates.Count(r => !next.Contains(r)) + (hasDynamic && !skipDynamic ? 1 : 0);
        if (remaining < 1) return false;
        var tokens = next.OrderBy(r => r).Select(r => r.ToString(CultureInfo.InvariantCulture)).ToList();
        if (skipDynamic) tokens.Add("dynamic");
        ThermalsSettings.Set(ThermalsSettings.ExcludedRatesKey, string.Join(",", tokens));
        return true;
    }

    /// MODE-03: donor RefreshRateFeature.cs + wd_PathDisplayTarget.cs: Windows 11, internal display, highest rate >= 120 Hz,
    /// and a dynamic low rate from Windows.Devices.Display.Core.DisplayManager (D2DB8E11-6861-4D69-912C-EEE5590E1980).
    /// Cached per display change and probed on a worker thread.
    internal static bool DynamicRateSupported()
    {
#if DEBUG
        if (CallsForVerification != null) return DynamicSupportedForVerification == true;
#endif
        EnsureDisplayWatcher();
        lock (dynCacheGate)
        {
            if (cachedDynamicSupported.HasValue) return cachedDynamicSupported.Value;
        }
        bool supported = Task.Run(ProbeDynamicRateSupported).GetAwaiter().GetResult();
        lock (dynCacheGate) cachedDynamicSupported = supported;
        return supported;
    }

    static bool ProbeDynamicRateSupported()
    {
        if (Environment.OSVersion.Version.Build < 22000) return false;
        if (Rates() is not { Rates.Length: > 0 } rates) return false;
        int maxFreq = rates.Rates[^1];
        if (maxFreq < 120) return false;
        if (!QueryBuiltInPath(out var paths, out _, out int idx) || idx < 0) return false;
        if ((paths[idx].Flags & PathBoostRefreshRate) != 0) return true;
        return QueryDynamicLowFrequencyWinRt(paths[idx].TargetAdapter, paths[idx].TargetId, maxFreq) > 0;
    }

    static double QueryDynamicLowFrequencyWinRt(long adapterLuid, uint targetId, int maxFreq)
    {
        try
        {
            // VirtualRefreshRateAware (2) and a path's physical rate came after the Windows SDK Pathweft is built with.
            using var manager = Windows.Devices.Display.Core.DisplayManager.Create((Windows.Devices.Display.Core.DisplayManagerOptions)2);
            var result = manager.TryReadCurrentStateForAllTargets();
            if (result.ErrorCode != Windows.Devices.Display.Core.DisplayManagerResult.Success || result.State == null) return 0;
            foreach (var target in result.State.Targets)
            {
                if (!target.IsConnected || target.AdapterRelativeId != targetId) continue;
                var id = target.Adapter.Id;
                if (((long)id.HighPart << 32 | id.LowPart) != adapterLuid) continue;
                if (result.State.GetPathForTarget(target) is not { } path) continue;
                if (Low(path.Properties) is > 0 and var now) return now;
                foreach (var mode in path.FindModes(Windows.Devices.Display.Core.DisplayModeQueryOptions.None))
                    if (Low(mode.Properties) is > 0 and var low && low < maxFreq) return low;
            }
        }
        catch { }
        return 0;
    }

    /// The lowest rate of Windows' dynamic one, where the driver lists it.
    static double Low(IEnumerable<KeyValuePair<Guid, object>> properties) =>
        properties.FirstOrDefault(p => p.Key == DynamicRefreshRatePropertyGuid).Value is Windows.Devices.Display.Core.DisplayPresentationRate rate
            ? (double)rate.VerticalSyncRate.Numerator / Math.Max(1, rate.VerticalSyncRate.Denominator) : 0;

    internal static bool IsDynamicRateActive()
    {
#if DEBUG
        if (CallsForVerification != null) return DynamicActiveForVerification == true;
#endif
        if (!QueryBuiltInPath(out var paths, out _, out int idx) || idx < 0) return false;
        return (paths[idx].Flags & PathBoostRefreshRate) != 0;
    }

    /// MODE-03: sets or clears Windows dynamic refresh rate via QueryDisplayConfig / SetDisplayConfig
    /// with VirtualModeAware + VirtualRefreshRateAware (wd_QueryDeviceConfigFlags.cs, wd_SetDisplayConfigFlags.cs).
    internal static string SetDynamicRate(bool on)
    {
#if DEBUG
        if (CallsForVerification != null)
        {
            CallsForVerification.Add(on ? "rate dynamic" : "rate fixed");
            DynamicActiveForVerification = on;
            return null;
        }
#endif
        if (!QueryBuiltInPath(out var paths, out var modes, out int idx) || idx < 0)
            return "The built-in display was not found.";
        if (on) paths[idx].Flags |= PathBoostRefreshRate;
        else paths[idx].Flags &= ~PathBoostRefreshRate;
        const uint flags = SdcApply | SdcUseSuppliedDisplayConfig | SdcSaveToDatabase | SdcAllowChanges | SdcVirtualModeAware | SdcVirtualRefreshRateAware;
        int result = SetDisplayConfig((uint)paths.Length, paths, (uint)(modes.Length / 64), modes, flags);
        return result == 0 ? null : $"Windows refused dynamic refresh rate (code {result}).";
    }

    /// MODE-03: cycles to the next allowed refresh rate (skipping left-out rates); called by Fn+R and Quick controls.
    internal static (string Error, string Chosen) NextRate()
    {
        var (error, chosen) = SwitchToNext();
        if (error == null) Notices.ScreenNotice.Show("refresh_rate", "Refresh rate", chosen);
        return (error, chosen);
    }

    static (string Error, string Chosen) SwitchToNext()
    {
        var info = Rates();
        if (info == null) return ("The built-in display was not found.", null);
        var (excluded, skipDynamic) = LoadExcludedRates();
        var choices = info.Value.Rates.Where(r => !excluded.Contains(r)).Select(r => (Dynamic: false, Rate: r)).ToList();
        if (DynamicRateSupported() && !skipDynamic)
            choices.Add((Dynamic: true, Rate: 0));
        bool nowDynamic = IsDynamicRateActive();
        if (choices.Count == 0) return ("No refresh rates are available.", null);
        if (choices.Count == 1 && (nowDynamic ? choices[0].Dynamic : choices[0].Rate == info.Value.Now)) return ("No other refresh rate is available.", null);

        int currentIdx = nowDynamic
            ? choices.FindIndex(c => c.Dynamic)
            : choices.FindIndex(c => !c.Dynamic && c.Rate == info.Value.Now);
        var next = choices[(currentIdx + 1) % choices.Count];
        if (next.Dynamic)
            return (SetDynamicRate(true), "Dynamic");
        string err = SetRate(next.Rate);
        return (err, err == null ? $"{next.Rate} Hz" : null);
    }

    // Single-transition switch from Dynamic to a fixed rate when possible; aborts if clearing DRR fails.
    static string SetFixedRateFromDynamic(int rate)
    {
#if DEBUG
        if (CallsForVerification != null)
        {
            DynamicActiveForVerification = false;
            return ApplyRate(rate);
        }
#endif
        if (QueryBuiltInPath(out var paths, out var modes, out int idx) && idx >= 0)
        {
            paths[idx].Flags &= ~PathBoostRefreshRate;
            paths[idx].RefreshNumerator = (uint)rate;
            paths[idx].RefreshDenominator = 1;
            const uint flags = SdcApply | SdcUseSuppliedDisplayConfig | SdcSaveToDatabase | SdcAllowChanges | SdcVirtualModeAware | SdcVirtualRefreshRateAware;
            if (SetDisplayConfig((uint)paths.Length, paths, (uint)(modes.Length / 64), modes, flags) == 0 && !IsDynamicRateActive() && Rates() is { } now && now.Now == rate)
                return null;
        }
        string offErr = SetDynamicRate(false);
        if (offErr != null) return offErr;
        return ApplyRate(rate);
    }

    /// The built-in display's rate now and the rates Windows lists for its current resolution; null without a built-in display.
    internal static (int Now, int[] Rates)? Rates()
    {
#if DEBUG
        if (CallsForVerification != null) return RatesForVerification;
#endif
        if (BuiltIn() is not { } device || Mode(device, Current) is not { } now) return null;
        var rates = new SortedSet<int>();
        for (int i = 0; Mode(device, i) is { } m; i++)
            if (m.Width == now.Width && m.Height == now.Height && m.BitsPerPel == now.BitsPerPel && (m.DisplayFlags & Interlaced) == 0 && m.Frequency > 1) rates.Add(m.Frequency);
        return (now.Frequency, [.. rates]);
    }

    /// Null when done, else why not. Kept for the next sign-in, as Windows' own setting does.
    internal static string SetRate(int rate) => IsDynamicRateActive() ? SetFixedRateFromDynamic(rate) : ApplyRate(rate);

    static string ApplyRate(int rate)
    {
#if DEBUG
        if (CallsForVerification != null) { CallsForVerification.Add("rate " + rate); if (RatesForVerification is { } r) RatesForVerification = (rate, r.Rates); return null; }
#endif
        if (BuiltIn() is not { } device || Mode(device, Current) is not { } mode) return "The built-in display was not found.";
        mode.Frequency = rate;
        mode.Fields = FrequencyField;
        int result = ChangeDisplaySettingsEx(device, ref mode, IntPtr.Zero, UpdateRegistry, IntPtr.Zero);
        return result == 0 ? null : $"Windows refused {rate} Hz (code {result}).";
    }

    internal static void TurnOff()
    {
#if DEBUG
        if (CallsForVerification != null) { CallsForVerification.Add("displays off"); return; }
#endif
        // SC_MONITORPOWER 2 to every window; posted, so a hung window cannot hold it up. Moving the mouse turns them on again.
        PostMessage(new IntPtr(0xFFFF), 0x0112, new IntPtr(0xF170), new IntPtr(2));
    }

    /// Whether the precision touchpad is locked; null when Windows has none.
    internal static bool? TouchpadLocked()
    {
#if DEBUG
        if (CallsForVerification != null) return TouchpadForVerification;
#endif
        using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status");
        return key?.GetValue("Enabled") is int enabled ? enabled == 0 : null;
    }

    /// Windows toggles the touchpad on Ctrl+Win+F24, the key the laptop's own touchpad key sends.
    internal static void ToggleTouchpad()
    {
#if DEBUG
        if (CallsForVerification != null) { CallsForVerification.Add("touchpad"); TouchpadForVerification = !TouchpadForVerification; return; }
#endif
        (ushort Key, uint Flags)[] keys = [(0x11, 0), (0x5B, 0), (0x87, 0), (0x87, 2), (0x5B, 2), (0x11, 2)];
        var inputs = keys.Select(k => new Input { Type = 1, Key = k.Key, Flags = k.Flags }).ToArray();
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    // The active path whose output is built in (DisplayConfig's INTERNAL, or an embedded DisplayPort or UDI), and its GDI name.
    static string BuiltIn()
    {
        const uint onlyActive = 2;
        if (GetDisplayConfigBufferSizes(onlyActive, out uint paths, out uint modes) != 0) return null;
        var path = new PathInfo[paths];
        var mode = new byte[modes * 64];
        if (QueryDisplayConfig(onlyActive, ref paths, path, ref modes, mode, IntPtr.Zero) != 0) return null;
        foreach (var p in path.Take((int)paths))
        {
            if (!Automations.WindowEventSource.IsBuiltIn(p.TargetTechnology)) continue;
            var name = new SourceName { Type = 1, Size = Marshal.SizeOf<SourceName>(), Adapter = p.SourceAdapter, Id = p.SourceId };
            if (DisplayConfigGetDeviceInfo(ref name) == 0) return name.Device;
        }
        return null;
    }

    static DevMode? Mode(string device, int index)
    {
        var mode = new DevMode { Size = (short)Marshal.SizeOf<DevMode>() };
        return EnumDisplaySettingsEx(device, index, ref mode, 0) ? mode : null;
    }

    static bool QueryBuiltInPath(out PathInfo[] path, out byte[] mode, out int builtInIndex)
    {
        path = null; mode = null; builtInIndex = -1;
        // wd_QueryDeviceConfigFlags.cs: OnlyActivePaths | VirtualModeAware | VirtualRefreshRateAware.
        const uint flags = QdcOnlyActivePaths | QdcVirtualModeAware | QdcVirtualRefreshRateAware;
        if (GetDisplayConfigBufferSizes(flags, out uint paths, out uint modes) != 0) return false;
        path = new PathInfo[paths];
        mode = new byte[modes * 64];
        if (QueryDisplayConfig(flags, ref paths, path, ref modes, mode, IntPtr.Zero) != 0) return false;
        Array.Resize(ref path, (int)paths); // fewer than the buffer had room for
        Array.Resize(ref mode, (int)modes * 64);
        for (int i = 0; i < (int)paths; i++)
        {
            if (Automations.WindowEventSource.IsBuiltIn(path[i].TargetTechnology)) { builtInIndex = i; return true; }
        }
        return false;
    }

    const int Current = -1, UpdateRegistry = 1, Interlaced = 2, FrequencyField = 0x400000;
    // Exact flags from wd_QueryDeviceConfigFlags.cs, wd_DisplayConfigPathInfoFlags.cs, wd_SetDisplayConfigFlags.cs.
    const uint QdcOnlyActivePaths = 0x00000002, QdcVirtualModeAware = 0x00000010, QdcVirtualRefreshRateAware = 0x00000040;
    const uint PathBoostRefreshRate = 0x00000010;
    const uint SdcUseSuppliedDisplayConfig = 0x00000020, SdcApply = 0x00000080, SdcSaveToDatabase = 0x00000200, SdcAllowChanges = 0x00000400, SdcVirtualModeAware = 0x00008000, SdcVirtualRefreshRateAware = 0x00020000;

    // Pack 4: a LUID is two 32-bit fields, so it is not aligned to 8 bytes as the long standing in for it would be. Size = 72 bytes.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct PathInfo
    {
        public long SourceAdapter; public uint SourceId, SourceMode, SourceStatus;
        public long TargetAdapter; public uint TargetId, TargetMode, TargetTechnology, Rotation, Scaling, RefreshNumerator, RefreshDenominator, ScanLine; public int Available; public uint TargetStatus;
        public uint Flags;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    struct SourceName { public int Type, Size; public long Adapter; public uint Id; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra; public int Fields, PositionX, PositionY, Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public short LogPixels; public int BitsPerPel, Width, Height, DisplayFlags, Frequency, IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }
    /// INPUT with its keyboard member; 40 bytes on x64.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public ushort Key; [FieldOffset(12)] public uint Flags; }

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] PathInfo[] path, ref uint modes, [Out] byte[] mode, IntPtr topology);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint pathCount, [In] PathInfo[] path, uint modeCount, [In] byte[] mode, uint flags);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SourceName name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsExW")] static extern bool EnumDisplaySettingsEx(string device, int index, ref DevMode mode, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "ChangeDisplaySettingsExW")] static extern int ChangeDisplaySettingsEx(string device, ref DevMode mode, IntPtr window, uint flags, IntPtr parameter);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);
}
