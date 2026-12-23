// Adapted from taskbar-thermals ProcessSampler.cs (MIT).
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Pathweft.Hardware;

internal sealed record ProcessUsage(string Name, double Percent);
internal sealed class ProcessSampler : IDisposable
{
    private const int LengthMismatch = unchecked((int)0xC0000004);
    private IntPtr buffer;
    private int size = 512 * 1024;
    private Dictionary<(long Pid, long Created), (string Name, long Cpu)> previous = new(), current = new();
    private long stamp, previousStamp;

    public void Snapshot()
    {
        if (buffer == IntPtr.Zero) buffer = Marshal.AllocHGlobal(size);
        int result;
        while ((result = NtQuerySystemInformation(5, buffer, size, out int needed)) == LengthMismatch)
        {
            size = checked(Math.Max(needed, size) + 64 * 1024);
            buffer = Marshal.ReAllocHGlobal(buffer, (IntPtr)size);
        }
        if (result != 0) throw new InvalidOperationException($"Process snapshot failed (0x{result:X8}).");
        (previous, current) = (current, previous);
        current.Clear();
        previousStamp = stamp;
        stamp = Stopwatch.GetTimestamp();
        // SYSTEM_PROCESS_INFORMATION, Windows x64.
        for (IntPtr p = buffer; ;)
        {
            long pid = Marshal.ReadIntPtr(p, 0x50).ToInt64();
            if (pid != 0)
            {
                var key = (pid, Marshal.ReadInt64(p, 0x20));
                long cpu = Marshal.ReadInt64(p, 0x28) + Marshal.ReadInt64(p, 0x30);
                int bytes = (ushort)Marshal.ReadInt16(p, 0x38);
                var text = Marshal.ReadIntPtr(p, 0x40);
                string name = previous.TryGetValue(key, out var before) ? before.Name :
                    text != IntPtr.Zero && bytes != 0 ? Marshal.PtrToStringUni(text, bytes / 2) : pid == 4 ? "System" : $"pid {pid}";
                current[key] = (name, cpu);
            }
            int next = Marshal.ReadInt32(p);
            if (next == 0) break;
            p += next;
        }
    }

    public ProcessUsage[] Top()
    {
        if (previousStamp == 0 || stamp <= previousStamp) return [];
        double capacity = Stopwatch.GetElapsedTime(previousStamp, stamp).TotalSeconds * 1e7 * Environment.ProcessorCount;
        var usage = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, now) in current)
            if (previous.TryGetValue(key, out var before) && now.Cpu > before.Cpu)
                usage[now.Name] = usage.GetValueOrDefault(now.Name) + now.Cpu - before.Cpu;
        return usage.OrderByDescending(row => row.Value).Take(5).Select(row => new ProcessUsage(row.Key, row.Value / capacity * 100)).ToArray();
    }

    public void Dispose() => Marshal.FreeHGlobal(buffer);

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int info, IntPtr buffer, int bytes, out int needed);
}
