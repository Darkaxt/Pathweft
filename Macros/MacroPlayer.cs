// KEY-02 (docs/TOOLKIT.md): numpad macro player and hook entry. Plays on its own thread so the keyboard hook returns in
// under a millisecond; releases every held key and button on every stop (re-press, disable, break-on-key, lock screen, exit);
// sends extended keys, scan codes, horizontal wheel, and multi-monitor virtual desktop coordinates properly.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// LenovoLegionToolkit.Lib.Macro/Utils/MacroPlayer.cs, MacroController.cs.
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace FileExplorer.Macros;

internal static class MacroPlayer
{
    const uint KeyEventfExtendedKey = 0x0001, KeyEventfKeyUp = 0x0002;
    const uint MouseEventfMove = 0x0001, MouseEventfLeftDown = 0x0002, MouseEventfLeftUp = 0x0004;
    const uint MouseEventfRightDown = 0x0008, MouseEventfRightUp = 0x0010, MouseEventfMiddleDown = 0x0020, MouseEventfMiddleUp = 0x0040;
    const uint MouseEventfXDown = 0x0080, MouseEventfXUp = 0x0100, MouseEventfWheel = 0x0800, MouseEventfHWheel = 0x1000;
    const uint MouseEventfVirtualDesk = 0x4000, MouseEventfAbsolute = 0x8000;
    const int SmXVirtualScreen = 76, SmYVirtualScreen = 77, SmCxVirtualScreen = 78, SmCyVirtualScreen = 79;

    static readonly object Sync = new();
    static CancellationTokenSource playingCts;
    static int? playingDigit;
    static bool playingBreakOnKey;
    static int swallowedUpVk = -1;
    static MacroData cached = new(false, []);
    static long cachedAt;

#if DEBUG
    internal static Action<string> SendForVerification;
    internal static (int Left, int Top, int Width, int Height)? VirtualDesktopForVerification;
#endif

    internal static bool IsPlaying { get { lock (Sync) return playingCts != null; } }

    internal static void Start()
    {
        Reload();
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    internal static void Stop()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        Cancel();
    }

    internal static void Reload()
    {
        var data = MacroStore.Read();
        lock (Sync)
        {
            cached = data;
            cachedAt = Environment.TickCount64;
            if (!data.On) CancelLocked();
        }
    }

    static void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect)
            Cancel();
    }

    /// Fast hook callback from Agent.cs: returns true to swallow the numpad digit so it does not reach the active program.
    internal static bool OnHookKey(int vk, int flags, bool down)
    {
        if ((flags & 0x10) != 0) return false; // LLKHF_INJECTED: ignore our own SendInput
        if (!down && vk == swallowedUpVk) { swallowedUpVk = -1; return true; }

        if (Environment.TickCount64 - cachedAt > 1000) Reload();

        MacroSequence toPlay = null;
        lock (Sync)
        {
            if (playingCts != null)
            {
                if (down && playingDigit is int d && vk == 0x60 + d)
                {
                    CancelLocked();
                    swallowedUpVk = vk;
                    return true;
                }
                if (down && playingBreakOnKey)
                    CancelLocked();
                return false;
            }
            if (!cached.On || !down || vk < 0x60 || vk > 0x69) return false;
            int digit = vk - 0x60;
            var seq = cached.Sequences.FirstOrDefault(s => s.Digit == digit);
            if (seq is not { Steps.Length: > 0 }) return false;
            toPlay = seq;
            swallowedUpVk = vk;
        }
        PlayAsync(toPlay);
        return true;
    }

    internal static void Cancel()
    {
        lock (Sync) CancelLocked();
    }

    static void CancelLocked()
    {
        playingCts?.Cancel();
        playingCts = null;
        playingDigit = null;
        playingBreakOnKey = false;
    }

    internal static void PlayAsync(MacroSequence sequence)
    {
        var cts = new CancellationTokenSource();
        lock (Sync)
        {
            CancelLocked();
            playingCts = cts;
            playingDigit = sequence.Digit;
            playingBreakOnKey = sequence.BreakOnKey;
        }
        var thread = new Thread(() => PlaySync(sequence, cts)) { IsBackground = true, Name = "Macro player" };
        thread.Start();
    }

    internal static void PlaySync(MacroSequence sequence, CancellationTokenSource cts = null)
    {
        var token = cts?.Token ?? CancellationToken.None;
        var heldKeys = new List<(uint Key, uint Scan, bool Ext)>();
        var heldButtons = new HashSet<int>();
        int repeat = Math.Clamp(sequence.Repeat, 1, 10);
        try
        {
            for (int r = 0; r < repeat && !token.IsCancellationRequested; r++)
            {
                foreach (var step in sequence.Steps)
                {
                    if (token.IsCancellationRequested) break;
                    if (!sequence.IgnoreDelays && step.DelayMs > 0)
                        if (token.WaitHandle.WaitOne(step.DelayMs)) break;
                    SendStep(step, heldKeys, heldButtons);
                }
            }
        }
        finally
        {
            // Release every key and mouse button still held on every exit path.
            for (int i = heldKeys.Count - 1; i >= 0; i--)
            {
                var (k, s, e) = heldKeys[i];
                SendKey(k, s, e, down: false);
            }
            foreach (int b in heldButtons)
                SendMouseButton(b, down: false);
            lock (Sync)
            {
                if (ReferenceEquals(playingCts, cts))
                {
                    playingCts = null;
                    playingDigit = null;
                    playingBreakOnKey = false;
                }
            }
            cts?.Dispose();
        }
    }

    static void SendStep(MacroStep step, List<(uint Key, uint Scan, bool Ext)> heldKeys, HashSet<int> heldButtons)
    {
        switch (step.Kind)
        {
            case MacroEventKind.KeyDown:
                if (!heldKeys.Any(k => k.Key == step.Key)) heldKeys.Add((step.Key, step.ScanCode, step.Extended));
                SendKey(step.Key, step.ScanCode, step.Extended, down: true);
                break;
            case MacroEventKind.KeyUp:
                heldKeys.RemoveAll(k => k.Key == step.Key);
                SendKey(step.Key, step.ScanCode, step.Extended, down: false);
                break;
            case MacroEventKind.MouseDown:
                heldButtons.Add(step.Button);
                SendMouseButton(step.Button, down: true);
                break;
            case MacroEventKind.MouseUp:
                heldButtons.Remove(step.Button);
                SendMouseButton(step.Button, down: false);
                break;
            case MacroEventKind.MouseMove:
                SendMouseMove(step.X, step.Y);
                break;
            case MacroEventKind.MouseWheel:
                SendWheel(step.Delta, horizontal: false);
                break;
            case MacroEventKind.MouseHWheel:
                SendWheel(step.Delta, horizontal: true);
                break;
        }
    }

    static void SendKey(uint vk, uint scan, bool extended, bool down)
    {
#if DEBUG
        if (SendForVerification != null)
        {
            SendForVerification($"key {(down ? "down" : "up")} vk=0x{vk:X2} scan=0x{scan:X2} ext={(extended ? 1 : 0)}");
            return;
        }
#endif
        uint flags = (extended ? KeyEventfExtendedKey : 0u) | (down ? 0u : KeyEventfKeyUp);
        var input = new Input { Type = 1, Ki = new KeybdInput { Vk = (ushort)vk, Scan = (ushort)scan, Flags = flags } };
        SendInput(1, [input], Marshal.SizeOf<Input>());
    }

    static void SendMouseButton(int button, bool down)
    {
#if DEBUG
        if (SendForVerification != null)
        {
            SendForVerification($"mouse {(down ? "down" : "up")} btn={button}");
            return;
        }
#endif
        (uint flags, uint data) = button switch
        {
            1 => (down ? MouseEventfLeftDown : MouseEventfLeftUp, 0u),
            2 => (down ? MouseEventfRightDown : MouseEventfRightUp, 0u),
            3 => (down ? MouseEventfMiddleDown : MouseEventfMiddleUp, 0u),
            4 => (down ? MouseEventfXDown : MouseEventfXUp, 1u),
            5 => (down ? MouseEventfXDown : MouseEventfXUp, 2u),
            _ => (0u, 0u),
        };
        if (flags == 0) return;
        var input = new Input { Type = 0, Mi = new MouseInput { Flags = flags, MouseData = data } };
        SendInput(1, [input], Marshal.SizeOf<Input>());
    }

    internal static (int NormX, int NormY) NormalizeVirtualDesktop(int x, int y)
    {
        int left, top, width, height;
#if DEBUG
        if (VirtualDesktopForVerification is { } vd) (left, top, width, height) = vd;
        else
#endif
        {
            left = GetSystemMetrics(SmXVirtualScreen);
            top = GetSystemMetrics(SmYVirtualScreen);
            width = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
            height = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));
        }
        int nx = (int)Math.Clamp(Math.Round((x - left) * 65535.0 / Math.Max(1, width - 1)), 0, 65535);
        int ny = (int)Math.Clamp(Math.Round((y - top) * 65535.0 / Math.Max(1, height - 1)), 0, 65535);
        return (nx, ny);
    }

    static void SendMouseMove(int x, int y)
    {
        var (nx, ny) = NormalizeVirtualDesktop(x, y);
#if DEBUG
        if (SendForVerification != null)
        {
            SendForVerification($"mouse move x={x} y={y} norm=({nx},{ny})");
            return;
        }
#endif
        var input = new Input { Type = 0, Mi = new MouseInput { Dx = nx, Dy = ny, Flags = MouseEventfMove | MouseEventfAbsolute | MouseEventfVirtualDesk } };
        SendInput(1, [input], Marshal.SizeOf<Input>());
    }

    static void SendWheel(int delta, bool horizontal)
    {
#if DEBUG
        if (SendForVerification != null)
        {
            SendForVerification($"mouse {(horizontal ? "hwheel" : "wheel")} delta={delta}");
            return;
        }
#endif
        var input = new Input { Type = 0, Mi = new MouseInput { MouseData = unchecked((uint)delta), Flags = horizontal ? MouseEventfHWheel : MouseEventfWheel } };
        SendInput(1, [input], Marshal.SizeOf<Input>());
    }

    // Standard Win32 INPUT (40 bytes on x64).
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public MouseInput Mi;
        [FieldOffset(8)] public KeybdInput Ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MouseInput { public int Dx, Dy; public uint MouseData, Flags, Time; public IntPtr Extra; }

    [StructLayout(LayoutKind.Sequential)]
    struct KeybdInput { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; }

    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
}
