// KEY-02 (docs/TOOLKIT.md): temporary low-level keyboard and mouse hooks on their own dedicated message-loop thread
// while recording a macro. Ends on Esc, Stop, 20,000 step limit, lock screen or disconnected session, ignores injected
// events and the opening release/Stop click, and always releases any key or button still held at the end.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// LenovoLegionToolkit.Lib.Macro/Utils/MacroRecorder.cs.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace FileExplorer.Macros;

internal sealed class MacroRecorder : IDisposable
{
    const int WhKeyboardLl = 13, WhMouseLl = 14;
    const int WmKeyDown = 0x100, WmKeyUp = 0x101, WmSysKeyDown = 0x104, WmSysKeyUp = 0x105;
    const int WmMouseMove = 0x200, WmLButtonDown = 0x201, WmLButtonUp = 0x202, WmRButtonDown = 0x204, WmRButtonUp = 0x205;
    const int WmMButtonDown = 0x207, WmMButtonUp = 0x208, WmMouseWheel = 0x20A, WmXButtonDown = 0x20B, WmXButtonUp = 0x20C, WmMouseHWheel = 0x20E;
    const uint VkEscape = 0x1B, LlkhfInjected = 0x10, LlmhfInjected = 0x01;

    readonly object sync = new();
    readonly List<MacroStep> steps = [];
    readonly List<(uint Key, uint Scan, bool Ext)> heldKeys = [];
    readonly HashSet<int> heldButtons = [];
    readonly HookProc kbDelegate, mouseDelegate;
    Thread hookThread;
    IDisposable hold;
    uint hookThreadId;
    bool recording, recordClicks, recordMove, waitingForFirstPress, hitLimit;
    long lastAt;

    internal bool IsRecording { get { lock (sync) return recording; } }
    internal Func<int, int, bool> IsStopTarget { get; set; }
    internal event Action<MacroStep[], bool> Stopped;

    internal MacroRecorder()
    {
        kbDelegate = OnKeyboard;
        mouseDelegate = OnMouse;
    }

    /// False when Windows refuses the hooks: nothing is recorded then.
    internal bool Start(bool clicks, bool movement, bool useRealHooks = true)
    {
        lock (sync)
        {
            if (recording) return true;
            steps.Clear();
            heldKeys.Clear();
            heldButtons.Clear();
            recordClicks = clicks;
            recordMove = movement;
            waitingForFirstPress = true;
            hitLimit = false;
            lastAt = Stopwatch.GetTimestamp();
            recording = true;
        }
        hold = HeldFile.Hold(MacroStore.RecordingLockPath); // the helper plays no macro meanwhile
        SystemEvents.SessionSwitch += OnSessionSwitch;
        if (useRealHooks)
        {
            using var installed = new ManualResetEventSlim();
            bool hooked = false;
            hookThread = new Thread(() =>
            {
                hookThreadId = GetCurrentThreadId();
                IntPtr kb = SetWindowsHookEx(WhKeyboardLl, kbDelegate, GetModuleHandle(null), 0);
                IntPtr ms = (clicks || movement) ? SetWindowsHookEx(WhMouseLl, mouseDelegate, GetModuleHandle(null), 0) : IntPtr.Zero;
                hooked = kb != IntPtr.Zero && (ms != IntPtr.Zero || !(clicks || movement));
                installed.Set();
                while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
                if (ms != IntPtr.Zero) UnhookWindowsHookEx(ms);
                if (kb != IntPtr.Zero) UnhookWindowsHookEx(kb);
            }) { IsBackground = true, Name = "Macro recorder hooks" };
            hookThread.Start();
            installed.Wait();
            if (!hooked) { Stop(); return false; }
        }
        return true;
    }

    internal MacroStep[] Stop()
    {
        MacroStep[] result;
        bool limitReached;
        Thread toJoin;
        uint tid;
        lock (sync)
        {
            if (!recording) return [];
            recording = false;
            limitReached = hitLimit;
            // Always release any key or mouse button still held at the end of a recording.
            foreach (var (key, scan, ext) in heldKeys)
                steps.Add(new MacroStep(MacroEventKind.KeyUp, 0, Key: key, ScanCode: scan, Extended: ext));
            heldKeys.Clear();
            foreach (int btn in heldButtons)
                steps.Add(new MacroStep(MacroEventKind.MouseUp, 0, Button: btn));
            heldButtons.Clear();
            result = [.. steps];
            toJoin = hookThread;
            tid = hookThreadId;
            hookThread = null;
            hookThreadId = 0;
        }
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        if (toJoin != null)
        {
            if (tid != 0) PostThreadMessage(tid, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
            if (Thread.CurrentThread != toJoin) toJoin.Join(1000);
        }
        Interlocked.Exchange(ref hold, null)?.Dispose();
        Stopped?.Invoke(result, limitReached);
        return result;
    }

    internal void HandleSessionSwitch(SessionSwitchReason reason)
    {
        if (reason is SessionSwitchReason.SessionLock or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect)
            Stop();
    }

    void OnSessionSwitch(object sender, SessionSwitchEventArgs e) => HandleSessionSwitch(e.Reason);

    /// Feeds a keyboard event directly (used by the hook and by verification).
    internal bool RecordKey(uint vk, uint scan, bool extended, bool down, int? delayMs = null, uint flags = 0)
    {
        if ((flags & LlkhfInjected) != 0) return false;
        if (vk == VkEscape) { if (down) ThreadPool.QueueUserWorkItem(_ => Stop()); return down; }
        bool reachedLimit = false;
        lock (sync)
        {
            if (!recording) return false;
            if (waitingForFirstPress)
            {
                if (!down) return false; // ignore Enter/Space key-up that pressed Record
                waitingForFirstPress = false;
                lastAt = Stopwatch.GetTimestamp();
            }
            int delay = Math.Clamp(delayMs ?? TakeDelayLocked(), 0, MacroStep.MaxDelayMs);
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
            if (steps.Count >= MacroStep.MaxSteps) { hitLimit = true; reachedLimit = true; }
        }
        if (reachedLimit) ThreadPool.QueueUserWorkItem(_ => Stop());
        return false;
    }

    /// Feeds a mouse event directly (used by the hook and by verification).
    internal bool RecordMouse(MacroEventKind kind, int button = 0, int x = 0, int y = 0, int delta = 0, int? delayMs = null, uint flags = 0)
    {
        if ((flags & LlmhfInjected) != 0) return false;
        if (kind == MacroEventKind.MouseDown && button == 1 && IsStopTarget?.Invoke(x, y) == true)
        {
            ThreadPool.QueueUserWorkItem(_ => Stop());
            return true;
        }
        bool reachedLimit = false;
        lock (sync)
        {
            if (!recording) return false;
            if (kind == MacroEventKind.MouseMove && !recordMove) return false;
            if (kind != MacroEventKind.MouseMove && !recordClicks) return false;
            if (waitingForFirstPress)
            {
                if (kind is MacroEventKind.MouseUp or MacroEventKind.MouseMove) return false; // ignore mouse-up that clicked Record
                waitingForFirstPress = false;
                lastAt = Stopwatch.GetTimestamp();
            }
            int delay = Math.Clamp(delayMs ?? TakeDelayLocked(), 0, MacroStep.MaxDelayMs);
            if (kind == MacroEventKind.MouseDown) heldButtons.Add(button);
            else if (kind == MacroEventKind.MouseUp) heldButtons.Remove(button);
            steps.Add(new MacroStep(kind, delay, Button: button, X: x, Y: y, Delta: delta));
            if (steps.Count >= MacroStep.MaxSteps) { hitLimit = true; reachedLimit = true; }
        }
        if (reachedLimit) ThreadPool.QueueUserWorkItem(_ => Stop());
        return false;
    }

    int TakeDelayLocked()
    {
        long now = Stopwatch.GetTimestamp();
        int ms = steps.Count == 0 ? 0 : (int)Math.Clamp((now - lastAt) * 1000 / Stopwatch.Frequency, 0, MacroStep.MaxDelayMs);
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
                if (RecordKey(info.VkCode, info.ScanCode, (info.Flags & 0x01) != 0, down, flags: info.Flags))
                    return (IntPtr)1;
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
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
                case WmMouseMove: RecordMouse(MacroEventKind.MouseMove, x: info.X, y: info.Y, flags: info.Flags); break;
                case WmLButtonDown:
                    // The press on Stop is kept from the page: it would start a new recording there.
                    if (RecordMouse(MacroEventKind.MouseDown, button: 1, x: info.X, y: info.Y, flags: info.Flags)) return (IntPtr)1;
                    break;
                case WmLButtonUp: RecordMouse(MacroEventKind.MouseUp, button: 1, x: info.X, y: info.Y, flags: info.Flags); break;
                case WmRButtonDown: RecordMouse(MacroEventKind.MouseDown, button: 2, x: info.X, y: info.Y, flags: info.Flags); break;
                case WmRButtonUp: RecordMouse(MacroEventKind.MouseUp, button: 2, x: info.X, y: info.Y, flags: info.Flags); break;
                case WmMButtonDown: RecordMouse(MacroEventKind.MouseDown, button: 3, x: info.X, y: info.Y, flags: info.Flags); break;
                case WmMButtonUp: RecordMouse(MacroEventKind.MouseUp, button: 3, x: info.X, y: info.Y, flags: info.Flags); break;
                case WmXButtonDown: RecordMouse(MacroEventKind.MouseDown, button: high == 1 ? 4 : 5, x: info.X, y: info.Y, flags: info.Flags); break;
                case WmXButtonUp: RecordMouse(MacroEventKind.MouseUp, button: high == 1 ? 4 : 5, x: info.X, y: info.Y, flags: info.Flags); break;
                case WmMouseWheel: RecordMouse(MacroEventKind.MouseWheel, delta: high, flags: info.Flags); break;
                case WmMouseHWheel: RecordMouse(MacroEventKind.MouseHWheel, delta: high, flags: info.Flags); break;
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    public void Dispose() => Stop();

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] struct KbdLlHookStruct { public uint VkCode, ScanCode, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] struct MsLlHookStruct { public int X, Y; public uint MouseData, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] struct Msg { public IntPtr Hwnd; public uint Message; public IntPtr WParam, LParam; public uint Time; public int PtX, PtY; }

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern int GetMessage(out Msg msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
}
