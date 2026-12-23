// KEY-02 (docs/TOOLKIT.md): macros play in Pathweft's helper only, which holds the keyboard hook, follows the lock screen and the
// Macros switch and releases every key when it ends. "Play a macro" of an automation that runs elsewhere ("Run now", Quick
// controls, the command line) is passed on here and waits until the macro has ended.
using System.Threading;
using System.Threading.Tasks;

namespace FileExplorer.Macros;

internal static class MacroRequests
{
    const string Off = "Macros are off. Turn on Settings, Actions, Macros.";
    static readonly TimeSpan TakenWithin = TimeSpan.FromSeconds(3);

    static readonly object Sync = new();
    static ManualResetEvent stop;
    static Thread thread;

    static EventWaitHandle Signal(string name, EventResetMode mode = EventResetMode.AutoReset) => new(false, mode, Agent.RequestEventName(name));
    static EventWaitHandle Existing(string name) => EventWaitHandle.TryOpenExisting(Agent.RequestEventName(name), out var signal) ? signal : null;

    /// In the helper: listens for the ten digits and for "stop".
    internal static void Start()
    {
        lock (Sync)
        {
            if (thread != null) return;
            var end = stop = new ManualResetEvent(false);
            var plays = Enumerable.Range(0, 10).Select(d => Signal("MacroPlay" + d)).ToArray();
            EventWaitHandle cancel = Signal("MacroStop"), taken = Signal("MacroTaken"), idle = Signal("MacroIdle", EventResetMode.ManualReset);
            thread = new Thread(() =>
            {
                WaitHandle[] all = [end, cancel, .. plays];
                try
                {
                    while (WaitHandle.WaitAny(all) is var at and > 0)
                    {
                        if (at == 1) { MacroPlayer.Cancel(); continue; }
                        idle.Reset();
                        taken.Set();
                        var playing = PlayHereAsync(at - 2, CancellationToken.None);
                        _ = playing.ContinueWith(_ => { try { idle.Set(); } catch (ObjectDisposedException) { } }, TaskScheduler.Default);
                    }
                }
                finally
                {
                    idle.Set();
                    foreach (var h in all) h.Dispose();
                    taken.Dispose();
                    idle.Dispose();
                }
            }) { IsBackground = true, Name = "Macro requests" };
            thread.Start();
        }
    }

    internal static void Stop()
    {
        Thread ending;
        lock (Sync)
        {
            ending = thread;
            thread = null;
            stop?.Set();
            stop = null;
        }
        ending?.Join(1000);
    }

    /// Plays the digit's macro to its end; null, or why it did not play.
    internal static Task<string> PlayAsync(int digit, CancellationToken cancel) => Agent.IsRunningHere ? PlayHereAsync(digit, cancel) : Task.Run(() => PassOn(digit, cancel), cancel);

    static async Task<string> PlayHereAsync(int digit, CancellationToken cancel)
    {
        if (Refusal(digit, out var sequence) is { } why) return why;
        await MacroPlayer.PlayAsync(sequence, cancel).ConfigureAwait(false);
        return null;
    }

    static string Refusal(int digit, out MacroSequence sequence)
    {
        var data = MacroStore.Read();
        sequence = MacroStore.ForDigit(data, digit);
        return !data.On ? Off : sequence.Steps.Length == 0 ? $"No macro is recorded for Numpad {digit}." : null;
    }

    static string PassOn(int digit, CancellationToken cancel)
    {
        if (Refusal(digit, out _) is { } why) return why;
        using var play = Existing("MacroPlay" + digit);
        using var taken = Existing("MacroTaken");
        using var idle = Existing("MacroIdle");
        using var end = Existing("MacroStop");
        if (play == null || taken == null || idle == null || end == null) return "Macros are played by Pathweft's helper, which is not running.";
        taken.Reset();
        play.Set();
        if (!taken.WaitOne(TakenWithin)) { play.Reset(); return "Pathweft's helper did not answer."; }
        if (WaitHandle.WaitAny([idle, cancel.WaitHandle]) == 1) end.Set();
        cancel.ThrowIfCancellationRequested();
        return null;
    }
}
