// MODE-04 (docs/TOOLKIT.md): with "One brightness for all power plans" on, a brightness the owner sets anywhere (the keyboard, Windows,
// Pathweft) becomes the value of every power plan, on mains power and on battery.
// After Lenovo Legion Toolkit's DisplayBrightnessListener.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Runtime.InteropServices;

namespace FileExplorer.Automations;

internal static class BrightnessSync
{
    static readonly object gate = new();
    static readonly Callback told = Told; // kept: Windows calls it for as long as the notices are registered
    static readonly Guid Brightness = new("8ffee2c6-2d01-46be-adb9-398addc5b4ff"), DisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47"); // winnt.h
    static IntPtr brightness, display;
    static Timer settle;
    static volatile int state = 1; // 0 off, 1 on, 2 dimmed
    static long brightSince;
    static bool first;

    internal static void Use(bool on)
    {
        lock (gate)
        {
            if (on == (settle != null)) return;
            if (on)
            {
                settle = new Timer(_ => Write(), null, Timeout.Infinite, Timeout.Infinite);
                first = true;
                var to = new Subscribe { Callback = Marshal.GetFunctionPointerForDelegate(told) };
                Guid b = Brightness, d = DisplayState;
                _ = PowerSettingRegisterNotification(ref d, 2 /* DEVICE_NOTIFY_CALLBACK */, ref to, out display);
                _ = PowerSettingRegisterNotification(ref b, 2, ref to, out brightness);
                return;
            }
            settle.Dispose(); settle = null;
        }
        // Outside the lock: Windows waits here for a running call, which takes it.
        if (brightness != IntPtr.Zero) { _ = PowerSettingUnregisterNotification(brightness); brightness = IntPtr.Zero; }
        if (display != IntPtr.Zero) { _ = PowerSettingUnregisterNotification(display); display = IntPtr.Zero; }
    }

    static int Told(IntPtr context, int type, IntPtr setting)
    {
        if (type != 0x8013 || setting == IntPtr.Zero) return 0;
        var which = Marshal.PtrToStructure<Guid>(setting); // POWERBROADCAST_SETTING: a GUID, the data's length, the data
        int value = Marshal.ReadInt32(setting, 20);
        lock (gate)
        {
            if (which == DisplayState)
            {
                if (value == 1 && state != 1) brightSince = Environment.TickCount64;
                state = value;
                if (value != 1) settle?.Change(Timeout.Infinite, Timeout.Infinite);
                return 0;
            }
            // Windows tells the present value once at the start: that is no change.
            if (first) { first = false; return 0; }
            // The display dimming before it turns off, and coming back from it, are not the owner's changes.
            if (state == 1 && Environment.TickCount64 - brightSince > 3000) settle?.Change(2000, Timeout.Infinite);
        }
        return 0;
    }

    static void Write()
    {
        lock (gate) if (settle == null || state != 1) return;
        try { if (AutomationDisplay.GetBrightness() is int now) AutomationDisplay.SyncBrightnessAcrossPowerPlans(now); }
        catch (Exception ex) when (ex is System.IO.IOException or System.ComponentModel.Win32Exception) { }
    }

    delegate int Callback(IntPtr context, int type, IntPtr setting);
    [StructLayout(LayoutKind.Sequential)] struct Subscribe { public IntPtr Callback, Context; }
    [DllImport("powrprof.dll")] static extern int PowerSettingRegisterNotification(ref Guid setting, int flags, ref Subscribe recipient, out IntPtr handle);
    [DllImport("powrprof.dll")] static extern int PowerSettingUnregisterNotification(IntPtr handle);
}
