// KEY-01 (docs/TOOLKIT.md): watches root\WMI LENOVO_UTILITY_EVENT (PressTypeDataVal) through ILenovoHost, keeps the last
// 64 values with a sequence number, and answers laptop_keys {after} by waiting up to 10 s without holding LaptopControl's
// thread or any lock other requests need. Ported from Lenovo Legion Toolkit
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b): Lib/Listeners/SpecialKeyListener.cs.
using System.Diagnostics;

namespace Pathweft.Hardware.Laptop;

internal sealed class SpecialKeys(ILenovoHost host) : IDisposable
{
    private const int Capacity = 64, MaxWaiters = 2;
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10), WatchRetry = TimeSpan.FromSeconds(30);
    private readonly object sync = new();
    private readonly List<(long Seq, int Key)> ring = new(Capacity);
    private long seq, nextWatchTry;
    private int waiters;
    private bool disposed;
    private IDisposable watch;

    private bool EnsureWatch()
    {
        lock (sync)
        {
            if (disposed) return false;
            if (watch != null) return true;
            if (nextWatchTry != 0 && Stopwatch.GetTimestamp() < nextWatchTry) return false;
            nextWatchTry = Stopwatch.GetTimestamp() + (long)(WatchRetry.TotalSeconds * Stopwatch.Frequency);
        }
        var w = host.WatchKeys(OnKey);
        lock (sync)
        {
            if (disposed) { w?.Dispose(); return false; }
            if (w != null) { watch = w; nextWatchTry = 0; return true; }
            return false;
        }
    }

    private void OnKey(int value)
    {
        lock (sync)
        {
            if (disposed) return;
            seq++;
            if (ring.Count == Capacity) ring.RemoveAt(0);
            ring.Add((seq, value));
            Monitor.PulseAll(sync);
        }
    }

    /// Waits up to 10 s for keys with sequence > after. after < 0 or after > seq (e.g. after service restart) answers at
    /// once with the present seq and no keys. At most 2 concurrent waiters; any further one answers at once.
    public object Wait(long after)
    {
        bool supported = EnsureWatch();
        lock (sync)
        {
            if (!supported || after < 0 || after > seq)
                return new { ok = true, supported, seq, keys = Array.Empty<object>() };

            if (seq <= after && !disposed && waiters < MaxWaiters)
            {
                waiters++;
                try
                {
                    long deadline = Stopwatch.GetTimestamp() + (long)(WaitLimit.TotalSeconds * Stopwatch.Frequency);
                    while (!disposed && seq <= after)
                    {
                        long remTicks = deadline - Stopwatch.GetTimestamp();
                        if (remTicks <= 0) break;
                        int ms = (int)Math.Clamp(remTicks * 1000 / Stopwatch.Frequency, 1, 10_000);
                        Monitor.Wait(sync, ms);
                    }
                }
                finally { waiters--; }
            }

            var items = new List<object>();
            foreach (var item in ring)
                if (item.Seq > after)
                    items.Add(new { seq = item.Seq, key = item.Key });
            return new { ok = true, supported, seq, keys = items.ToArray() };
        }
    }

    public void Dispose()
    {
        IDisposable w;
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            w = watch;
            watch = null;
            Monitor.PulseAll(sync);
        }
        w?.Dispose();
    }
}
