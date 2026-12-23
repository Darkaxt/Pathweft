using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using FileExplorer.Thermals;

namespace FileExplorer.Automations;

/// The helper's one question to the hardware service about the laptop, for the automations (AUTO-02) and the plans by mode (TUNE-02).
/// It runs while anybody reads it and stops on a PC that is no such laptop.
internal static class LaptopPoll
{
    static readonly object Gate = new();
    static Action<LaptopInfo>[] readers = [];
    static CancellationTokenSource stop;

    /// Every answer goes to the reader, also "not supported"; disposing ends it.
    internal static IDisposable Read(Action<LaptopInfo> reader)
    {
        var own = new Reader(reader);
        lock (Gate)
        {
            readers = [.. readers, own.Give];
            if (stop == null)
            {
                var mine = stop = new CancellationTokenSource();
                _ = Task.Run(() => LoopAsync(mine));
            }
        }
        return own;
    }

    sealed class Reader(Action<LaptopInfo> reader) : IDisposable
    {
        volatile bool ended;
        internal void Give(LaptopInfo info)
        {
            if (ended) return;
            try { reader(info); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ExternalException) { Agent.Log("laptop state: " + ex.GetType().Name); }
        }
        public void Dispose()
        {
            ended = true;
            lock (Gate)
            {
                readers = [.. readers.Where(r => r.Target != this)];
                if (readers.Length > 0) return;
                stop?.Cancel();
                stop = null;
            }
        }
    }

    static async Task LoopAsync(CancellationTokenSource mine)
    {
        var ct = mine.Token;
        int failures = 0;
        var unanswered = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                LaptopInfo info = null;
                try { info = (await AutomationDevices.TryAsync(LaptopClient.StatusAsync(ct)).ConfigureAwait(false)).Answer; }
                catch (UnauthorizedAccessException) { }
                ct.ThrowIfCancellationRequested();
                if (info != null)
                {
                    unanswered.Restart();
                    failures = info.Supported ? 0 : failures + 1;
                    Action<LaptopInfo>[] now;
                    lock (Gate) now = readers;
                    foreach (var give in now) give(info);
                }
                if (LaptopEventSource.NextDelay(info, failures, unanswered.Elapsed) is not { } wait) break;
                await Task.Delay(wait, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            lock (Gate) if (stop == mine) stop = null; // the next reader asks again
        }
    }
}
