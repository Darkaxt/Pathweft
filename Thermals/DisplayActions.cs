using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FileExplorer.Thermals;

// LN-07 (docs/LENOVO.md): what belongs to the signed-in user's session, in Pathweft's own process: the built-in display's refresh
// rate, Turn off displays, and the lock of a precision touchpad (Windows' own switch, which the firmware does not have). After Lenovo
// Legion Toolkit's RefreshRateFeature.cs, PrecisionTouchpadLockFeature.cs and TurnOffMonitorsAutomationStep.cs
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
internal static class DisplayActions
{
#if DEBUG
    /// Verification: the calls that would change the desktop, instead of making them; and the display's rates.
    internal static List<string> CallsForVerification;
    internal static (int Now, int[] Rates)? RatesForVerification;
    internal static bool? TouchpadForVerification;
#endif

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
    internal static string SetRate(int rate)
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

    /// KEY-01: switches the built-in display to the next fixed refresh rate; returns (newRate, error).
    internal static (int? Rate, string Error) NextRate()
    {
        if (Rates() is not { Rates.Length: >= 2 } r) return (null, "No other refresh rate is available.");
        int index = Array.IndexOf(r.Rates, r.Now);
        int next = r.Rates[(index + 1) % r.Rates.Length];
        string err = SetRate(next);
        if (err == null) Notices.ScreenNotice.Show("refresh_rate", "Refresh rate", next + " Hz");
        return (err == null ? next : null, err);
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

    const int Current = -1, UpdateRegistry = 1, Interlaced = 2, FrequencyField = 0x400000;

    // Pack 4: a LUID is two 32-bit fields, so it is not aligned to 8 bytes as the long standing in for it would be.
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
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SourceName name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsExW")] static extern bool EnumDisplaySettingsEx(string device, int index, ref DevMode mode, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "ChangeDisplaySettingsExW")] static extern int ChangeDisplaySettingsEx(string device, ref DevMode mode, IntPtr window, uint flags, IntPtr parameter);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);
}
