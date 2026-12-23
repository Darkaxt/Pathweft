// KEY-02 (docs/TOOLKIT.md): numpad macro player and hook entry. OnHookKey never reads disk or spawns threads directly;
// macros.json and recording lock state are kept in memory via FileSystemWatcher. One unified playback path for both
// hook triggers and macro.play automation step; releases every held key and button on every stop and waits up to 1 s
// on helper exit before unhooking.
// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// LenovoLegionToolkit.Lib.Macro/Utils/MacroPlayer.cs, MacroController.cs.
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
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
    static FileSystemWatcher watcher;
    static CancellationTokenSource playingCts;
    static Task playingTask;
    static int? playingDigit;
    static bool playingBreakOnKey;
    static int swallowedDigitVk = -1;
    static volatile MacroData cached = new(false, []);
    static volatile bool recordingActive;

#if DEBUG
    internal static Action<string> SendForVerification;
    internal static (int Left, int Top, int Width, int Height)? VirtualDesktopForVerification;
    internal static void ReloadForVerification() => Reload();
    internal static MacroData CachedForVerification => cached;
    internal static void SetRecordingForVerification(bool on) => recordingActive = on;
#endif

    static volatile bool stopping;

    internal static bool IsPlaying { get { lock (Sync) return playingCts != null; } }

    internal static void Start()
    {
        lock (Sync)
        {
            if (watcher != null) return;
            stopping = false;
            Directory.CreateDirectory(Settings.Dir);
            watcher = new FileSystemWatcher(Settings.Dir) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime };
            watcher.Changed += OnFileChanged;
            watcher.Created += OnFileChanged;
            watcher.Deleted += OnFileChanged;
            watcher.Renamed += OnFileChanged;
            watcher.EnableRaisingEvents = true;
        }
        Reload();
        RefreshRecordingLock();
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    internal static void Stop()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        Task waitTask;
        lock (Sync)
        {
            watcher?.Dispose();
            watcher = null;
            stopping = true;
            CancelLocked();
            waitTask = playingTask;
        }
        // Wait up to 1 s so held keys are released before the process exits or unhooking completes.
        try { waitTask?.Wait(1000); } catch (Exception) { }
    }

    static void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        if (string.Equals(e.Name, "macros.json", StringComparison.OrdinalIgnoreCase)) Reload();
        else if (string.Equals(e.Name, "macros-recording.lock", StringComparison.OrdinalIgnoreCase)) RefreshRecordingLock();
    }

    static void RefreshRecordingLock()
    {
        recordingActive = HeldFile.IsHeld(MacroStore.RecordingLockPath);
    }

    internal static void Reload()
    {
        var data = MacroStore.Read();
        cached = data;
        if (data.On && Agent.IsRunningHere) Agent.EnsureKeyboardHook();
        if (!data.On) Cancel();
    }

    internal static void HandleSessionSwitch(SessionSwitchReason reason)
    {
        if (reason is SessionSwitchReason.SessionLock or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect)
            Cancel();
    }

    static void OnSessionSwitch(object sender, SessionSwitchEventArgs e) => HandleSessionSwitch(e.Reason);

    /// Fast hook callback from Agent.cs: zero disk I/O, no thread creation. Returns true to swallow the numpad digit.
    internal static bool OnHookKey(int vk, int flags, bool down)
    {
        if ((flags & 0x10) != 0) return false; // LLKHF_INJECTED: ignore our own SendInput
        if (recordingActive) return false;

        // Swallow auto-repeats of a held trigger digit until its key-up; never let repeat stop the macro.
        if (vk == swallowedDigitVk)
        {
            if (!down) swallowedDigitVk = -1;
            return true;
        }

        var data = cached;
        MacroSequence toPlay = null;
        lock (Sync)
        {
            if (playingCts != null)
            {
                if (down && playingDigit is int d && vk == 0x60 + d)
                {
                    CancelLocked();
                    swallowedDigitVk = vk;
                    return true;
                }
                if (down && vk >= 0x60 && vk <= 0x69 && !playingBreakOnKey &&
                    data.Sequences.Any(s => s.Digit == vk - 0x60 && s.Steps.Length > 0))
                {
                    swallowedDigitVk = vk;
                    return true; // swallow another macro digit while one plays with BreakOnKey off
                }
                if (down && playingBreakOnKey)
                    CancelLocked();
                return false;
            }
            if (!data.On || !down || vk < 0x60 || vk > 0x69) return false;
            int digit = vk - 0x60;
            var seq = data.Sequences.FirstOrDefault(s => s.Digit == digit);
            if (seq is not { Steps.Length: > 0 }) return false;
            toPlay = seq;
            swallowedDigitVk = vk;
        }
        // It counts as playing before the next key arrives; the sending itself runs on a pool thread.
        _ = PlayAsync(toPlay);
        return true;
    }

    internal static void Cancel()
    {
        lock (Sync) CancelLocked();
    }

    static void CancelLocked()
    {
        var cts = playingCts;
        playingCts = null;
        playingDigit = null;
        playingBreakOnKey = false;
        if (cts != null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    /// Unified playback path for both the keyboard hook and the macro.play automation step.
    internal static Task PlayAsync(MacroSequence sequence, CancellationToken externalCancel = default)
    {
        var cts = externalCancel.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(externalCancel)
            : new CancellationTokenSource();
        Task prevTask;
        lock (Sync)
        {
            CancelLocked();
            prevTask = playingTask;
            playingCts = cts;
            playingDigit = sequence.Digit;
            playingBreakOnKey = sequence.BreakOnKey;
            // Set under the lock, so that Stop always waits for the player that holds keys down.
            return playingTask = Task.Run(() =>
            {
                try { prevTask?.Wait(500); } catch (Exception) { }
                PlayCore(sequence, cts);
            });
        }
    }

    static void PlayCore(MacroSequence sequence, CancellationTokenSource cts)
    {
        var token = cts.Token;
        var heldKeys = new List<(uint Key, uint Scan, bool Ext)>();
        var heldButtons = new HashSet<int>();
        int repeat = Math.Clamp(sequence.Repeat, 1, 10);
        int? lastX = null, lastY = null;
        try
        {
            for (int r = 0; r < repeat && !token.IsCancellationRequested; r++)
            {
                for (int i = 0; i < sequence.Steps.Length && !token.IsCancellationRequested; i++)
                {
                    var step = sequence.Steps[i];
                    int waitMs = sequence.IgnoreDelays ? (i > 0 || r > 0 ? 1 : 0) : Math.Clamp(step.DelayMs, 0, MacroStep.MaxDelayMs);
                    if (waitMs > 0 && token.WaitHandle.WaitOne(waitMs)) break;
                    // An administrator's window came to the front: it takes nothing from here, and the hook that stops a macro is silent too.
                    if (MacroInput.Refused()) return;
                    SendStep(step, heldKeys, heldButtons, ref lastX, ref lastY);
                }
            }
        }
        finally
        {
            // Release every key and mouse button still held on every exit path, once Windows passes it on again.
            while ((heldKeys.Count > 0 || heldButtons.Count > 0) && !stopping && MacroInput.Refused()) Thread.Sleep(100);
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
            cts.Dispose();
        }
    }

    static void SendStep(MacroStep step, List<(uint Key, uint Scan, bool Ext)> heldKeys, HashSet<int> heldButtons, ref int? lastX, ref int? lastY)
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
                if ((step.X != 0 || step.Y != 0) && (lastX != step.X || lastY != step.Y))
                {
                    SendMouseMove(step.X, step.Y);
                    lastX = step.X; lastY = step.Y;
                }
                heldButtons.Add(step.Button);
                SendMouseButton(step.Button, down: true);
                break;
            case MacroEventKind.MouseUp:
                if ((step.X != 0 || step.Y != 0) && (lastX != step.X || lastY != step.Y))
                {
                    SendMouseMove(step.X, step.Y);
                    lastX = step.X; lastY = step.Y;
                }
                heldButtons.Remove(step.Button);
                SendMouseButton(step.Button, down: false);
                break;
            case MacroEventKind.MouseMove:
                SendMouseMove(step.X, step.Y);
                lastX = step.X; lastY = step.Y;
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
