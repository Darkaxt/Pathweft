using System.Runtime.InteropServices;
using System.Threading;

namespace FileExplorer.Automations;

// After Lenovo Legion Toolkit's UserInactivityAutoListener.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
internal sealed class IdleEventSource : IAutomationSource
{
    static readonly string[] SupportedKinds = ["idle", "idle.active"];
    public string[] Kinds => SupportedKinds;

    internal const int MinCheckMs = 5000;

    readonly object sync = new();
    Action<AutomationSignal> raise;
    int[] thresholdsMs = [];
    readonly HashSet<int> triggered = [];
    bool wantActive;
    Timer timer;
    bool disposed;

    public void Start(IReadOnlyList<AutomationPart> wanted, Action<AutomationSignal> raise)
    {
        Stop();
        if (wanted == null || wanted.Count == 0) return;

        lock (sync)
        {
            this.raise = raise;
            wantActive = wanted.Any(w => w.Kind == "idle.active");
            thresholdsMs = wanted
                .Select(w => Math.Clamp(w.Number("minutes", 5), 1, 1440) * 60_000)
                .Distinct()
                .OrderBy(v => v)
                .ToArray();
            triggered.Clear();
            if (thresholdsMs.Length == 0) return;
            long idleMs = GetIdleMilliseconds();
            SeedTriggered(idleMs, thresholdsMs, triggered);
            ScheduleNextLocked(idleMs);
        }
    }

    internal static void SeedTriggered(long idleMs, int[] thresholds, HashSet<int> activeTriggered)
    {
        foreach (int t in thresholds)
            if (idleMs >= t) activeTriggered.Add(t);
    }

    public bool Matches(AutomationPart wanted, AutomationSignal signal)
    {
        if (wanted == null || signal == null || wanted.Kind != signal.Kind) return false;
        int wantMs = Math.Clamp(wanted.Number("minutes", 5), 1, 1440) * 60_000;
        return int.TryParse(signal["threshold_ms"], out int sigMs) && sigMs == wantMs;
    }

    public bool? Holds(AutomationPart wanted)
    {
        if (wanted == null) return null;
        int wantMs = Math.Clamp(wanted.Number("minutes", 5), 1, 1440) * 60_000;
        long idle = GetIdleMilliseconds();
        return wanted.Kind switch
        {
            "idle" => idle >= wantMs,
            "idle.active" => idle < wantMs,
            _ => null,
        };
    }

    /// Pure step: returns signals to emit and the next delay in milliseconds (always at least MinCheckMs).
    internal static (List<AutomationSignal> Signals, int NextDelayMs) Evaluate(
        long idleMs, int[] thresholds, HashSet<int> activeTriggered, bool wantActive)
    {
        var signals = new List<AutomationSignal>();

        foreach (int t in thresholds)
        {
            if (idleMs >= t && activeTriggered.Add(t))
                signals.Add(new AutomationSignal("idle", new Dictionary<string, string> { ["threshold_ms"] = t.ToString() }));
            else if (idleMs < t && activeTriggered.Remove(t) && wantActive)
                signals.Add(new AutomationSignal("idle.active", new Dictionary<string, string> { ["threshold_ms"] = t.ToString() }));
        }

        long next = long.MaxValue;
        foreach (int t in thresholds)
        {
            if (!activeTriggered.Contains(t))
            {
                long remaining = t - idleMs;
                if (remaining < next) next = remaining;
            }
        }
        if (activeTriggered.Count > 0 && wantActive)
            next = Math.Min(next, MinCheckMs);
        if (next == long.MaxValue) next = thresholds.Length > 0 ? thresholds[0] : MinCheckMs;
        int clamped = (int)Math.Clamp(next, MinCheckMs, int.MaxValue);
        return (signals, clamped);
    }

    void ScheduleNextLocked(long idleMs)
    {
        timer?.Dispose();
        timer = null;
        if (disposed || raise == null || thresholdsMs.Length == 0) return;

        var (_, delay) = Evaluate(idleMs, thresholdsMs, new HashSet<int>(triggered), wantActive);
        timer = new Timer(_ => OnTick(), null, delay, Timeout.Infinite);
    }

    void OnTick()
    {
        List<AutomationSignal> signals;
        lock (sync)
        {
            if (disposed || raise == null) return;
            long idleMs = GetIdleMilliseconds();
            int nextDelay;
            (signals, nextDelay) = Evaluate(idleMs, thresholdsMs, triggered, wantActive);
            timer?.Dispose();
            timer = new Timer(_ => OnTick(), null, nextDelay, Timeout.Infinite);
        }
        foreach (var s in signals) raise?.Invoke(s);
    }

    static long GetIdleMilliseconds()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return 0;
        uint now = unchecked((uint)Environment.TickCount);
        return unchecked(now - info.Time);
    }

    void Stop()
    {
        Timer t;
        lock (sync)
        {
            t = timer; timer = null;
            raise = null;
            thresholdsMs = [];
            triggered.Clear();
        }
        t?.Dispose();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LastInputInfo { public uint Size, Time; }

    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInputInfo info);
}
