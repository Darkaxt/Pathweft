using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace FileExplorer;

/// CORE-49: what Pathweft was doing when its window did not answer for two seconds or longer. Once a second a worker asks the
/// window's thread for a sign of life. hangs.log keeps the last 60 lines: when, how long, the last steps, what the thread was
/// running and the memory before and after. Steps are Pathweft's own words, never a path, a file name or an address.
static class HangLog
{
    internal const int CheckMs = 1000, SlowMs = 2000;
    static readonly ConcurrentQueue<(long At, string What)> steps = new();
    static readonly object gate = new();
    static Dispatcher ui;
    static System.Threading.Timer timer;
    static volatile DispatcherOperation running;
    static bool asking, noted;
    static long asked, memory;
    static Task writing = Task.CompletedTask; // one line after the other

    internal static string FilePath => Path.Combine(Settings.Dir, "hangs.log");

    /// A step worth naming in a hang: a view that opens, a preview's stage.
    internal static void Doing(string what)
    {
        steps.Enqueue((Now(), what));
        while (steps.Count > 4) steps.TryDequeue(out _);
    }

    internal static void Start(Dispatcher dispatcher)
    {
        if (ui != null) return;
        ui = dispatcher;
        ui.Hooks.OperationStarted += (_, e) => running = e.Operation;
        ui.Hooks.OperationCompleted += (_, e) => { if (ReferenceEquals(running, e.Operation)) running = null; };
        timer = new System.Threading.Timer(_ => Check(), null, CheckMs, CheckMs);
    }

    static void Check()
    {
        lock (gate)
        {
            if (ui.HasShutdownStarted) { timer.Dispose(); return; }
            long now = Now();
            if (asking)
            {
                if (noted || now - asked < SlowMs) return;
                noted = true;
                memory = PrivateMb();
                Append($"not answering for {(now - asked) / 1000.0:0.0} s  running: {Name(running)}  before: {Steps(now)}  memory {memory} MB");
                return;
            }
            asking = true;
            asked = now;
        }
        // Send comes before everything that waits in the queue: a long queue is work, not a hang.
        ui.BeginInvoke(DispatcherPriority.Send, () =>
        {
            lock (gate)
            {
                long held = Now() - asked;
                if (!noted && held >= SlowMs)
                {
                    // It ended before the next look: only the steps before it are known, not what the thread was running.
                    memory = PrivateMb();
                    Append($"not answering for {held / 1000.0:0.0} s  running: not seen, it ended before the next look  before: {Steps(Now())}  memory {memory} MB");
                    noted = true;
                }
                if (noted) Append($"answers again after {held / 1000.0:0.0} s  memory {memory} -> {PrivateMb()} MB");
                asking = noted = false;
            }
        });
    }

    static string Steps(long now) => steps.IsEmpty ? "nothing noted" : string.Join(", ", steps.Select(s => $"{s.What} ({(now - s.At) / 1000.0:0.0} s ago)"));

    /// The method behind a queued operation. A click or a key is not one: Windows calls the window directly then.
    static string Name(DispatcherOperation operation)
    {
        if (operation == null) return "a window message (a click, a key or drawing)";
        try { return operation.GetType().GetProperty("Name", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(operation) as string ?? "a queued operation"; }
        catch (Exception ex) when (ex is System.Reflection.TargetInvocationException or InvalidOperationException) { return "a queued operation"; }
    }

    static long PrivateMb()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        return self.PrivateMemorySize64 >> 20;
    }

    /// Milliseconds the PC was awake: sleep is no hang.
    static long Now() => QueryUnbiasedInterruptTime(out ulong ticks) ? (long)(ticks / 10_000) : Environment.TickCount64;

    static void Append(string text)
    {
        string line = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}  {Updater.Current}");
        writing = writing.ContinueWith(_ =>
        {
            try
            {
                lock (steps)
                {
                    Directory.CreateDirectory(Settings.Dir);
                    var lines = File.Exists(FilePath) ? File.ReadAllLines(FilePath).TakeLast(59).ToList() : [];
                    lines.Add(line);
                    File.WriteAllLines(FilePath, lines, new UTF8Encoding(false));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // only a record
        }, TaskScheduler.Default);
    }

    [DllImport("kernel32.dll")]
    static extern bool QueryUnbiasedInterruptTime(out ulong time);
}
