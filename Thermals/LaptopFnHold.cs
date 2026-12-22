using System.Threading;

namespace FileExplorer.Thermals;

// LN-13 (docs/LENOVO.md): modifier hold detection for releasing Fn lock while a modifier is held. Behaviour ported from
// Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b), Controllers/SmartFnLockController.cs.
internal sealed class LaptopFnHold : IDisposable
{
    internal const int HoldThresholdMs = 180;
    internal const int RenewIntervalMs = 1000;

    internal static LaptopFnHold Current { get; private set; }

    readonly Func<bool, CancellationToken, Task> send;
    readonly int holdMs, renewMs;
    readonly object sync = new();
    readonly AutoResetEvent changed = new(false);
    readonly CancellationTokenSource stop = new();
    readonly Thread worker;
    bool wantCtrl, wantShift, wantAlt;
    bool ctrlDown, shiftDown, altDown, active;
    bool disposed;

    /// isDown: the key's state now. The hook sees no release while the lock screen or an elevated prompt has the keyboard.
    readonly Func<int, bool> isDown;

    internal LaptopFnHold(Func<bool, CancellationToken, Task> send = null, int holdMs = HoldThresholdMs, int renewMs = RenewIntervalMs, Func<int, bool> isDown = null)
    {
        this.isDown = isDown ?? (key => (GetAsyncKeyState(key) & 0x8000) != 0);
        this.send = send ?? LaptopClient.HoldAsync;
        this.holdMs = holdMs;
        this.renewMs = renewMs;
        worker = new Thread(Run) { IsBackground = true, Name = "Laptop Fn hold" };
        worker.Start();
    }

    /// The keys of the setting ("ctrl,shift"); empty ends it.
    internal static void Use(string setting)
    {
        string[] keys = setting.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (keys.Length > 0)
        {
            var h = Current ?? new LaptopFnHold();
            h.SetModifiers(keys);
            Current = h;
            return;
        }
        var ended = Current;
        Current = null;
        ended?.Dispose();
    }

    internal void SetModifiers(string[] modifiers)
    {
        lock (sync)
        {
            wantCtrl = modifiers != null && modifiers.Contains("ctrl", StringComparer.OrdinalIgnoreCase);
            wantShift = modifiers != null && modifiers.Contains("shift", StringComparer.OrdinalIgnoreCase);
            wantAlt = modifiers != null && modifiers.Contains("alt", StringComparer.OrdinalIgnoreCase);
            bool now = (wantCtrl && ctrlDown) || (wantShift && shiftDown) || (wantAlt && altDown);
            if (now != active) { active = now; changed.Set(); }
        }
    }

    /// Called from the low-level key hook (or directly in verification): only notes key state and returns at once.
    internal void OnKey(int vkCode, bool down)
    {
        lock (sync)
        {
            if (disposed) return;
            switch (vkCode)
            {
                case 0x11 or 0xA2 or 0xA3: ctrlDown = down; break;
                case 0x10 or 0xA0 or 0xA1: shiftDown = down; break;
                case 0x12 or 0xA4 or 0xA5: altDown = down; break;
                default: return;
            }
            bool now = (wantCtrl && ctrlDown) || (wantShift && shiftDown) || (wantAlt && altDown);
            if (now == active) return;
            active = now;
            changed.Set();
        }
    }

    void Run()
    {
        bool sentDown = false;
        var ct = stop.Token;
        while (!ct.IsCancellationRequested)
        {
            bool held;
            lock (sync) held = active;
            if (!held)
            {
                if (sentDown)
                {
                    sentDown = false;
                    SendSafe(false, ct);
                }
                changed.WaitOne();
                continue;
            }
            if (!sentDown)
            {
                if (changed.WaitOne(holdMs)) continue;
                lock (sync) held = active;
                if (!held || ct.IsCancellationRequested) continue;
                sentDown = true;
                SendSafe(true, ct);
            }
            else
            {
                if (changed.WaitOne(renewMs)) continue;
                lock (sync)
                {
                    ctrlDown &= isDown(0x11); shiftDown &= isDown(0x10); altDown &= isDown(0x12);
                    active = held = wantCtrl && ctrlDown || wantShift && shiftDown || wantAlt && altDown;
                }
                if (!held || ct.IsCancellationRequested) continue;
                SendSafe(true, ct);
            }
        }
        if (sentDown) SendSafe(false, CancellationToken.None);
    }

    void SendSafe(bool down, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            send(down, timeout.Token).GetAwaiter().GetResult();
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            active = false;
        }
        stop.Cancel();
        changed.Set();
        worker.Join(2000);
        changed.Dispose();
        stop.Dispose();
    }
}
