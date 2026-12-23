// KEY-02 (docs/TOOLKIT.md): temporary low-level keyboard and mouse hooks while recording a macro. Ends on Esc, Stop,
// lock screen or disconnected session, and always releases any key or mouse button still held at the end.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// LenovoLegionToolkit.Lib.Macro/Utils/MacroRecorder.cs.
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FileExplorer.Macros;

internal sealed class MacroRecorder : IDisposable
{
    const int WhKeyboardLl = 13, WhMouseLl = 14;
    const int WmKeyDown = 0x100, WmKeyUp = 0x101, WmSysKeyDown = 0x104, WmSysKeyUp = 0x105;
    const int WmMouseMove = 0x200, WmLButtonDown = 0x201, WmLButtonUp = 0x202, WmRButtonDown = 0x204, WmRButtonUp = 0x205;
    const int WmMButtonDown = 0x207, WmMButtonUp = 0x208, WmMouseWheel = 0x20A, WmXButtonDown = 0x20B, WmXButtonUp = 0x20C, WmMouseHWheel = 0x20E;
    const uint VkEscape = 0x1B;

    readonly object sync = new();
    readonly List<MacroStep> steps = [];
    readonly List<(uint Key, uint Scan, bool Ext)> heldKeys = [];
    readonly HashSet<int> heldButtons = [];
    readonly HookProc kbDelegate, mouseDelegate;
    IntPtr kbHook, mouseHook;
    bool recording, recordClicks, recordMove;
    long lastAt;

    internal bool IsRecording { get { lock (sync) return recording; } }
    internal event Action<MacroStep[]> Stopped;

    internal MacroRecorder()
    {
        kbDelegate = OnKeyboard;
        mouseDelegate = OnMouse;
    }

    internal void Start(bool clicks, bool movement, bool useRealHooks = true)
    {
        lock (sync)
        {
            if (recording) return;
            steps.Clear();
            heldKeys.Clear();
            heldButtons.Clear();
            recordClicks = clicks;
            recordMove = movement;
            lastAt = Stopwatch.GetTimestamp();
            recording = true;
        }
        SystemEvents.SessionSwitch += OnSessionSwitch;
        if (useRealHooks)
        {
            kbHook = SetWindowsHookEx(WhKeyboardLl, kbDelegate, IntPtr.Zero, 0);
            if (clicks || movement)
                mouseHook = SetWindowsHookEx(WhMouseLl, mouseDelegate, IntPtr.Zero, 0);
        }
    }

    internal MacroStep[] Stop()
    {
        MacroStep[] result;
        lock (sync)
        {
            if (!recording) return [];
            recording = false;
            // Always release any key or mouse button still held at the end of a recording.
            foreach (var (key, scan, ext) in heldKeys)
                steps.Add(new MacroStep(MacroEventKind.KeyUp, 0, Key: key, ScanCode: scan, Extended: ext));
            heldKeys.Clear();
            foreach (int btn in heldButtons)
                steps.Add(new MacroStep(MacroEventKind.MouseUp, 0, Button: btn));
            heldButtons.Clear();
            result = [.. steps];
        }
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        if (kbHook != IntPtr.Zero) { UnhookWindowsHookEx(kbHook); kbHook = IntPtr.Zero; }
        if (mouseHook != IntPtr.Zero) { UnhookWindowsHookEx(mouseHook); mouseHook = IntPtr.Zero; }
        Stopped?.Invoke(result);
        return result;
    }

    void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect)
            Stop();
    }

    /// Feeds a keyboard event directly (used by the hook and by verification).
    internal bool RecordKey(uint vk, uint scan, bool extended, bool down, int? delayMs = null)
    {
        if (down && vk == VkEscape) { Stop(); return true; }
        lock (sync)
        {
            if (!recording) return false;
            int delay = delayMs ?? TakeDelayLocked();
            if (down)
            {
                if (!heldKeys.Any(k => k.Key == vk)) heldKeys.Add((vk, scan, extended));
                steps.Add(new MacroStep(MacroEventKind.KeyDown, delay, Key: vk, ScanCode: scan, Extended: extended));
            }
            else
            {
                heldKeys.RemoveAll(k => k.Key == vk);
                steps.Add(new MacroStep(MacroEventKind.KeyUp, delay, Key: vk, ScanCode: scan, Extended: extended));
            }
        }
        return false;
    }

    /// Feeds a mouse event directly (used by the hook and by verification).
    internal void RecordMouse(MacroEventKind kind, int button = 0, int x = 0, int y = 0, int delta = 0, int? delayMs = null)
    {
        lock (sync)
        {
            if (!recording) return;
            if (kind == MacroEventKind.MouseMove && !recordMove) return;
            if (kind != MacroEventKind.MouseMove && !recordClicks) return;
            int delay = delayMs ?? TakeDelayLocked();
            if (kind == MacroEventKind.MouseDown) heldButtons.Add(button);
            else if (kind == MacroEventKind.MouseUp) heldButtons.Remove(button);
            steps.Add(new MacroStep(kind, delay, Button: button, X: x, Y: y, Delta: delta));
        }
    }

    int TakeDelayLocked()
    {
        long now = Stopwatch.GetTimestamp();
        int ms = steps.Count == 0 ? 0 : (int)Math.Clamp((now - lastAt) * 1000 / Stopwatch.Frequency, 0, 60_000);
        lastAt = now;
        return ms;
    }

    IntPtr OnKeyboard(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int msg = (int)wParam;
            bool down = msg is WmKeyDown or WmSysKeyDown;
            bool up = msg is WmKeyUp or WmSysKeyUp;
            if (down || up)
            {
                var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                if (RecordKey(info.VkCode, info.ScanCode, (info.Flags & 0x01) != 0, down))
                    return (IntPtr)1;
            }
        }
        return CallNextHookEx(kbHook, code, wParam, lParam);
    }

    IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var info = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
            int msg = (int)wParam;
            int high = (short)((info.MouseData >> 16) & 0xFFFF);
            switch (msg)
            {
                case WmMouseMove: RecordMouse(MacroEventKind.MouseMove, x: info.X, y: info.Y); break;
                case WmLButtonDown: RecordMouse(MacroEventKind.MouseDown, button: 1, x: info.X, y: info.Y); break;
                case WmLButtonUp: RecordMouse(MacroEventKind.MouseUp, button: 1, x: info.X, y: info.Y); break;
                case WmRButtonDown: RecordMouse(MacroEventKind.MouseDown, button: 2, x: info.X, y: info.Y); break;
                case WmRButtonUp: RecordMouse(MacroEventKind.MouseUp, button: 2, x: info.X, y: info.Y); break;
                case WmMButtonDown: RecordMouse(MacroEventKind.MouseDown, button: 3, x: info.X, y: info.Y); break;
                case WmMButtonUp: RecordMouse(MacroEventKind.MouseUp, button: 3, x: info.X, y: info.Y); break;
                case WmXButtonDown: RecordMouse(MacroEventKind.MouseDown, button: high == 1 ? 4 : 5, x: info.X, y: info.Y); break;
                case WmXButtonUp: RecordMouse(MacroEventKind.MouseUp, button: high == 1 ? 4 : 5, x: info.X, y: info.Y); break;
                case WmMouseWheel: RecordMouse(MacroEventKind.MouseWheel, delta: high); break;
                case WmMouseHWheel: RecordMouse(MacroEventKind.MouseHWheel, delta: high); break;
            }
        }
        return CallNextHookEx(mouseHook, code, wParam, lParam);
    }

    public void Dispose() => Stop();

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] struct KbdLlHookStruct { public uint VkCode, ScanCode, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] struct MsLlHookStruct { public int X, Y; public uint MouseData, Flags, Time; public IntPtr Extra; }

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
}
