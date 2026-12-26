// AMB-10 (docs/AMBILIGHT.md): the helper switches the light engine on and off one step at a time, so that an engine that is still
// ending is never taken for the one that was switched on after it.
namespace FileExplorer.Ambient;

/// begin: starts looking after an engine. end: returns when none runs any more.
internal sealed class AmbientEngineTurns(Func<AmbientEngine> begin, Action end)
{
    readonly object gate = new();
    Task last = Task.CompletedTask;
    AmbientEngine current;
    bool? wanted;
    bool left;

    /// Returns at once. The newest wish counts; the steps are done in the background, each after the one before it.
    internal Task Use(bool on)
    {
        lock (gate)
        {
            if (left || wanted == on && !(on && current is { Ended: true })) return last;
            wanted = on;
            return last = last.ContinueWith(_ => Follow(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    void Follow()
    {
        lock (gate)
        {
            if (left || wanted == true && current is { Ended: false }) return;
            current?.Dispose();
            current = wanted == true ? begin() : null;
            if (current != null) return;
        }
        end();
    }

    /// The helper ends; an engine that runs goes on.
    internal void Leave()
    {
        lock (gate)
        {
            left = true;
            current?.Dispose();
            current = null;
        }
    }
}
