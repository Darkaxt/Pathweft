using System.Runtime.InteropServices;

namespace FileExplorer.Automations;

// After Lenovo Legion Toolkit's RefreshRateFeature.cs, ResolutionFeature.cs, DpiScaleFeature.cs, HDRFeature.cs,
// AutoColorManagementFeature.cs and DisplayBrightnessController.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
internal static class AutomationDisplay
{
#if DEBUG
    internal static (int Now, int[] Rates)? RatesForVerification;
    internal static (int Width, int Height)[] ResolutionsForVerification;
    internal static int[] ScalesForVerification;
    internal static bool? BrightnessSupportedForVerification;
    internal static bool? HdrSupportedForVerification;
    internal static bool? AutoColourSupportedForVerification;
#endif

    static readonly int[] ScaleTable = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];

    internal static (int Now, int[] Rates)? Rates()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null) return RatesForVerification;
#endif
        if (TargetDisplay() is not { } d || Mode(d.Device, Current) is not { } now) return null;
        var rates = new SortedSet<int>();
        for (int i = 0; Mode(d.Device, i) is { } m; i++)
            if (m.Width == now.Width && m.Height == now.Height && m.BitsPerPel == now.BitsPerPel && (m.DisplayFlags & Interlaced) == 0 && m.Frequency > 1)
                rates.Add(m.Frequency);
        return (now.Frequency, [.. rates]);
    }

    internal static string SetRateDynamic()
    {
        if (!Thermals.DisplayActions.DynamicRateSupported()) return "This display does not support dynamic refresh rate.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            AutomationSteps.CallsForVerification.Add("display.rate dynamic");
            return null;
        }
#endif
        return Thermals.DisplayActions.SetDynamicRate(true);
    }

    internal static string SetRate(int rate)
    {
        if (rate <= 1) return "Choose a valid refresh rate.";
        if (Rates() is not { } rates || !rates.Rates.Contains(rate)) return $"This display does not support {rate} Hz.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            AutomationSteps.CallsForVerification.Add($"display.rate {rate}");
            return null;
        }
#endif
        if (Thermals.DisplayActions.IsDynamicRateActive()) return Thermals.DisplayActions.SetRate(rate);
        if (TargetDisplay() is not { } d || Mode(d.Device, Current) is not { } mode) return "No active display was found.";
        if (mode.Frequency == rate) return null;
        mode.Frequency = rate;
        mode.Fields = FrequencyField;
        int result = ChangeDisplaySettingsEx(d.Device, ref mode, IntPtr.Zero, UpdateRegistry, IntPtr.Zero);
        return result == 0 ? null : $"Windows refused {rate} Hz (code {result}).";
    }

    internal static (int Width, int Height)[] Resolutions()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null) return ResolutionsForVerification ?? [];
#endif
        if (TargetDisplay() is not { } d || Mode(d.Device, Current) is not { } now) return [];
        var list = new HashSet<(int Width, int Height)>();
        for (int i = 0; Mode(d.Device, i) is { } m; i++)
            if (m.Width >= 800 && m.Height >= 600 && m.Frequency == now.Frequency && m.BitsPerPel == now.BitsPerPel && (m.DisplayFlags & Interlaced) == (now.DisplayFlags & Interlaced))
                list.Add((m.Width, m.Height));
        return list.OrderByDescending(r => r.Width).ThenByDescending(r => r.Height).ToArray();
    }

    internal static string SetResolution(int width, int height)
    {
        if (width < 800 || height < 600) return "Choose a valid resolution.";
        if (!Resolutions().Contains((width, height))) return $"This display does not support {width} x {height}.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            AutomationSteps.CallsForVerification.Add($"display.resolution {width}x{height}");
            return null;
        }
#endif
        if (TargetDisplay() is not { } d || Mode(d.Device, Current) is not { } mode) return "No active display was found.";
        if (mode.Width == width && mode.Height == height) return null;
        mode.Width = width;
        mode.Height = height;
        mode.Fields = WidthField | HeightField;
        int result = ChangeDisplaySettingsEx(d.Device, ref mode, IntPtr.Zero, UpdateRegistry, IntPtr.Zero);
        return result == 0 ? null : $"Windows refused {width} x {height} (code {result}).";
    }

    internal static int[] DpiScales()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null) return ScalesForVerification ?? [];
#endif
        if (TargetDisplay() is not { } d || !TryGetDpiInfo(d, out int minRel, out int maxRel)) return [];
        int recommended = Math.Clamp(-minRel, 0, ScaleTable.Length - 1);
        int count = Math.Clamp(recommended + maxRel + 1, 0, ScaleTable.Length);
        return ScaleTable[..count];
    }

    internal static string SetDpiScale(int percent)
    {
        if (!DpiScales().Contains(percent)) return $"This display does not support {percent}% scaling.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            AutomationSteps.CallsForVerification.Add($"display.scale {percent}");
            return null;
        }
#endif
        if (TargetDisplay() is not { } d || !TryGetDpiInfo(d, out int minRel, out int maxRel)) return "No active display was found.";
        int recommended = Math.Clamp(-minRel, 0, ScaleTable.Length - 1);
        int index = Array.IndexOf(ScaleTable, percent);
        if (index < 0) return $"This display does not support {percent}% scaling.";
        int relative = index - recommended;
        if (relative < minRel || relative > maxRel) return $"This display does not support {percent}% scaling.";
        var set = new SetDpiScaleInfo { Type = -4, Size = Marshal.SizeOf<SetDpiScaleInfo>(), Adapter = d.SourceAdapter, Id = d.SourceId, RelativeScale = relative };
        int result = DisplayConfigSetDeviceInfo(ref set);
        return result == 0 ? null : $"Windows refused {percent}% scaling (code {result}).";
    }

    internal static bool BrightnessSupported()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null) return BrightnessSupportedForVerification == true;
#endif
        using var handle = OpenLcd();
        if (handle == null) return false;
        var levels = new byte[256];
        return DeviceIoControl(handle.DangerousGetHandle(), IoctlQueryBrightness, IntPtr.Zero, 0, levels, (uint)levels.Length, out uint bytes, IntPtr.Zero) && bytes > 0;
    }

#if DEBUG
    internal static int? BrightnessForVerification;
    internal static bool? SyncBrightnessForVerification;
#endif
    internal static bool SyncBrightnessAcrossPlans
    {
        get
        {
#if DEBUG
            if (SyncBrightnessForVerification.HasValue) return SyncBrightnessForVerification.Value;
#endif
            return Thermals.ThermalsSettings.Read().SyncBrightness;
        }
        set
        {
#if DEBUG
            if (AutomationSteps.CallsForVerification != null) { SyncBrightnessForVerification = value; return; }
#endif
            Thermals.ThermalsSettings.Set(Thermals.ThermalsSettings.SyncBrightnessKey, value);
        }
    }

    internal static int? GetBrightness()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null) return BrightnessForVerification;
#endif
        using var handle = OpenLcd();
        if (handle == null) return null;
        var data = new DisplayBrightness();
        if (!DeviceIoControl(handle.DangerousGetHandle(), IoctlQueryDisplayBrightness, IntPtr.Zero, 0, ref data, (uint)Marshal.SizeOf<DisplayBrightness>(), out _, IntPtr.Zero))
            return null;
        bool onAc = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        return onAc ? data.Ac : data.Dc;
    }

    internal static string SetBrightness(int percent)
    {
        if (percent < 0 || percent > 100) return "Brightness must be between 0 and 100%.";
        if (!BrightnessSupported()) return "This display does not support brightness control.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            AutomationSteps.CallsForVerification.Add($"display.brightness {percent}");
            if (SyncBrightnessAcrossPlans)
                AutomationSteps.CallsForVerification.Add($"display.brightness.sync {percent}");
            return null;
        }
#endif
        using var handle = OpenLcd();
        if (handle == null) return "The built-in display brightness interface could not be opened.";
        var data = new DisplayBrightness { Policy = 3, Ac = (byte)percent, Dc = (byte)percent };
        if (!DeviceIoControl(handle.DangerousGetHandle(), IoctlSetBrightness, ref data, (uint)Marshal.SizeOf<DisplayBrightness>(), IntPtr.Zero, 0, out _, IntPtr.Zero))
            return $"Windows refused brightness {percent}%.";
        if (SyncBrightnessAcrossPlans)
            SyncBrightnessAcrossPowerPlans(percent);
        return null;
    }

    // MODE-04: writes AC and DC brightness for every Windows power scheme in the video subgroup.
    internal static int SyncBrightnessAcrossPowerPlans(int percent)
    {
        uint value = (uint)Math.Clamp(percent, 0, 100);
        Guid subgroup = GuidVideoSubgroup;
        Guid setting = GuidVideoBrightness;
        int updated = 0;
        uint index = 0;
        while (true)
        {
            uint size = (uint)Marshal.SizeOf<Guid>();
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                uint res = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, index++, buf, ref size);
                if (res != 0) break;
                Guid scheme = Marshal.PtrToStructure<Guid>(buf);
                uint ac = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, value);
                uint dc = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, value);
                if (ac == 0 || dc == 0) updated++;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return updated;
    }

    internal static bool HdrSupported()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null) return HdrSupportedForVerification == true;
#endif
        if (TargetDisplay() is not { } d) return false;
        var info2 = new AdvancedColorInfo2 { Type = 15, Size = Marshal.SizeOf<AdvancedColorInfo2>(), Adapter = d.TargetAdapter, Id = d.TargetId };
        if (DisplayConfigGetDeviceInfo(ref info2) == 0) return (info2.Value & HdrSupportedBit) != 0;
        var info = new AdvancedColorInfo { Type = 9, Size = Marshal.SizeOf<AdvancedColorInfo>(), Adapter = d.TargetAdapter, Id = d.TargetId };
        return DisplayConfigGetDeviceInfo(ref info) == 0 && (info.Value & 1u) != 0;
    }

    internal static string SetHdr(bool on)
    {
        if (!HdrSupported()) return "This display does not support HDR.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            AutomationSteps.CallsForVerification.Add($"display.hdr {(on ? "on" : "off")}");
            return null;
        }
#endif
        if (TargetDisplay() is not { } d) return "No active display was found.";
        int? rate = Rates()?.Now;
        var set2 = new SetColorState { Type = 16, Size = Marshal.SizeOf<SetColorState>(), Adapter = d.TargetAdapter, Id = d.TargetId, Value = on ? 1u : 0u };
        int result = DisplayConfigSetDeviceInfo(ref set2);
        if (result != 0)
        {
            var set1 = new SetColorState { Type = 10, Size = Marshal.SizeOf<SetColorState>(), Adapter = d.TargetAdapter, Id = d.TargetId, Value = on ? 1u : 0u };
            result = DisplayConfigSetDeviceInfo(ref set1);
        }
        if (result != 0) return $"Windows refused to turn HDR {(on ? "on" : "off")} (code {result}).";
        if (rate is int hz) SetRate(hz);
        return null;
    }

    internal static bool AutoColourSupported()
    {
#if DEBUG
        if (AutomationSteps.CallsForVerification != null) return AutoColourSupportedForVerification == true;
#endif
        if (TargetDisplay() is not { } d) return false;
        var info2 = new AdvancedColorInfo2 { Type = 15, Size = Marshal.SizeOf<AdvancedColorInfo2>(), Adapter = d.TargetAdapter, Id = d.TargetId };
        return DisplayConfigGetDeviceInfo(ref info2) == 0 && (info2.Value & WideColorSupportedBit) != 0;
    }

    internal static string SetAutoColour(bool on)
    {
        if (!AutoColourSupported()) return "This display does not support automatic colour management.";
#if DEBUG
        if (AutomationSteps.CallsForVerification != null)
        {
            AutomationSteps.CallsForVerification.Add($"display.colour {(on ? "on" : "off")}");
            return null;
        }
#endif
        if (TargetDisplay() is not { } d) return "No active display was found.";
        int? rate = Rates()?.Now;
        var set = new SetColorState { Type = 17, Size = Marshal.SizeOf<SetColorState>(), Adapter = d.TargetAdapter, Id = d.TargetId, Value = on ? 1u : 0u };
        int result = DisplayConfigSetDeviceInfo(ref set);
        if (result != 0) return $"Windows refused to turn automatic colour management {(on ? "on" : "off")} (code {result}).";
        if (rate is int hz) SetRate(hz);
        return null;
    }

    static bool TryGetDpiInfo(DisplayTarget d, out int minRel, out int maxRel)
    {
        var info = new GetDpiScaleInfo { Type = -3, Size = Marshal.SizeOf<GetDpiScaleInfo>(), Adapter = d.SourceAdapter, Id = d.SourceId };
        if (DisplayConfigGetDeviceInfo(ref info) != 0) { minRel = maxRel = 0; return false; }
        minRel = info.MinRelative;
        maxRel = info.MaxRelative;
        return true;
    }

    static Microsoft.Win32.SafeHandles.SafeFileHandle OpenLcd()
    {
        var h = CreateFile(@"\\.\LCD", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        return h.IsInvalid ? null : h;
    }

    readonly record struct DisplayTarget(string Device, long SourceAdapter, uint SourceId, long TargetAdapter, uint TargetId);

    // Built-in display first, else the primary display (source mode at position 0,0) so desktop PCs are supported too.
    static DisplayTarget? TargetDisplay()
    {
        const uint onlyActive = 2;
        if (GetDisplayConfigBufferSizes(onlyActive, out uint paths, out uint modes) != 0) return null;
        var path = new PathInfo[paths];
        var mode = new byte[modes * 64];
        if (QueryDisplayConfig(onlyActive, ref paths, path, ref modes, mode, IntPtr.Zero) != 0) return null;
        DisplayTarget? primary = null;
        foreach (var p in path.Take((int)paths))
        {
            var name = new SourceName { Type = 1, Size = Marshal.SizeOf<SourceName>(), Adapter = p.SourceAdapter, Id = p.SourceId };
            if (DisplayConfigGetDeviceInfo(ref name) != 0) continue;
            var target = new DisplayTarget(name.Device, p.SourceAdapter, p.SourceId, p.TargetAdapter, p.TargetId);
            if (WindowEventSource.IsBuiltIn(p.TargetTechnology)) return target;
            if (primary == null && IsPrimarySource(mode, modes, p.SourceMode)) primary = target;
        }
        return primary;
    }

    static bool IsPrimarySource(byte[] modeBytes, uint modeCount, uint sourceModeIndex)
    {
        if (sourceModeIndex >= modeCount) return false;
        int offset = (int)sourceModeIndex * 64;
        // DISPLAYCONFIG_MODE_INFO: infoType at +0 (1 = SOURCE); DISPLAYCONFIG_SOURCE_MODE.position (x, y) at +28 and +32.
        return BitConverter.ToInt32(modeBytes, offset) == 1
            && BitConverter.ToInt32(modeBytes, offset + 28) == 0
            && BitConverter.ToInt32(modeBytes, offset + 32) == 0;
    }

    static DevMode? Mode(string device, int index)
    {
        var mode = new DevMode { Size = (short)Marshal.SizeOf<DevMode>() };
        return EnumDisplaySettingsEx(device, index, ref mode, 0) ? mode : null;
    }

    const int Current = -1, UpdateRegistry = 1, Interlaced = 2, WidthField = 0x80000, HeightField = 0x100000, FrequencyField = 0x400000;
    // Verified from Windows SDK 10.0.19041.0 shared\ntddvdeo.h: 0x125, 0x126, 0x127.
    const uint IoctlQueryBrightness = 0x00230494, IoctlQueryDisplayBrightness = 0x00230498, IoctlSetBrightness = 0x0023049C;
    // DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2.value bits (wingdi.h): bit 4 = highDynamicRangeSupported, bit 6 = wideColorSupported.
    const uint HdrSupportedBit = 1u << 4, WideColorSupportedBit = 1u << 6;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct PathInfo
    {
        public long SourceAdapter; public uint SourceId, SourceMode, SourceStatus;
        public long TargetAdapter; public uint TargetId, TargetMode, TargetTechnology, Rotation, Scaling, RefreshNumerator, RefreshDenominator, ScanLine; public int Available; public uint TargetStatus;
        public uint Flags;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    struct SourceName { public int Type, Size; public long Adapter; public uint Id; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct GetDpiScaleInfo { public int Type, Size; public long Adapter; public uint Id; public int MinRelative, CurRelative, MaxRelative; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct SetDpiScaleInfo { public int Type, Size; public long Adapter; public uint Id; public int RelativeScale; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct AdvancedColorInfo { public int Type, Size; public long Adapter; public uint Id; public uint Value; public int ColorEncoding, BitsPerColorChannel; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct AdvancedColorInfo2 { public int Type, Size; public long Adapter; public uint Id; public uint Value; public int ColorEncoding, BitsPerColorChannel, ActiveColorMode; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct SetColorState { public int Type, Size; public long Adapter; public uint Id; public uint Value; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct DisplayBrightness { public byte Policy, Ac, Dc; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra; public int Fields, PositionX, PositionY, Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public short LogPixels; public int BitsPerPel, Width, Height, DisplayFlags, Frequency, IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] PathInfo[] path, ref uint modes, [Out] byte[] mode, IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SourceName name);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref GetDpiScaleInfo info);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref AdvancedColorInfo info);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref AdvancedColorInfo2 info);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(ref SetDpiScaleInfo info);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(ref SetColorState info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsExW")] static extern bool EnumDisplaySettingsEx(string device, int index, ref DevMode mode, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "ChangeDisplaySettingsExW")] static extern int ChangeDisplaySettingsEx(string device, ref DevMode mode, IntPtr window, uint flags, IntPtr parameter);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(IntPtr handle, uint code, IntPtr input, uint inSize, [Out] byte[] output, uint outSize, out uint returned, IntPtr overlapped);
    const uint AccessScheme = 16;
    static readonly Guid GuidVideoSubgroup = new("7516b95f-f776-4464-8c53-06167f40cc99");
    static readonly Guid GuidVideoBrightness = new("aded5e82-b909-4619-9949-f5d71dac0bcb");

    [DllImport("powrprof.dll")]
    static extern uint PowerEnumerate(IntPtr rootPowerKey, IntPtr schemeGuid, IntPtr subGroupOfPowerSettingsGuid, uint accessFlags, uint index, IntPtr buffer, ref uint bufferSize);
    [DllImport("powrprof.dll")]
    static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint acValueIndex);
    [DllImport("powrprof.dll")]
    static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint dcValueIndex);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(IntPtr handle, uint code, ref DisplayBrightness input, uint inSize, IntPtr output, uint outSize, out uint returned, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(IntPtr handle, uint code, IntPtr input, uint inSize, ref DisplayBrightness output, uint outSize, out uint returned, IntPtr overlapped);
}
