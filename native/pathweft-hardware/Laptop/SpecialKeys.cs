// KEY-01 (docs/TOOLKIT.md): watches root\WMI LENOVO_UTILITY_EVENT (PressTypeDataVal) through ILenovoHost, keeps the last
// 64 values with a sequence number, and answers laptop_keys {after} by waiting up to 25 s without holding LaptopControl's
// thread or any lock other requests need. Ported from Lenovo Legion Toolkit
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b): Lib/Listeners/SpecialKeyListener.cs.
using System.Diagnostics;

namespace Pathweft.Hardware.Laptop;

internal sealed class SpecialKeys(ILenovoHost host) : IDisposable
{
    private const int Capacity = 64;
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(25);
    private readonly object sync = new();
    private readonly List<(long Seq, int Key)> ring = new(Capacity);
    private long seq;
    private bool started, disposed;
    private IDisposable watch;

    private void EnsureStarted()
    {
        bool start = false;
        lock (sync)
        {
            if (started || disposed) return;
            started = true;
            start = true;
        }
        if (!start) return;
        var w = host.WatchKeys(OnKey);
        lock (sync)
        {
            if (disposed) w?.Dispose();
            else watch = w;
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

    /// Waits up to 25 s for keys with sequence > after, returning immediately if any are already buffered.
    public object Wait(long after)
    {
        EnsureStarted();
        long deadline = Stopwatch.GetTimestamp() + (long)(WaitLimit.TotalSeconds * Stopwatch.Frequency);
        lock (sync)
        {
            while (!disposed && seq <= after)
            {
                long remTicks = deadline - Stopwatch.GetTimestamp();
                if (remTicks <= 0) break;
                int ms = (int)Math.Clamp(remTicks * 1000 / Stopwatch.Frequency, 1, 25000);
                Monitor.Wait(sync, ms);
            }
            var items = new List<object>();
            foreach (var item in ring)
                if (item.Seq > after)
                    items.Add(new { seq = item.Seq, key = item.Key });
            return new { ok = true, seq, keys = items.ToArray() };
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
