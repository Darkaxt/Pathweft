// AMB-29, AMB-40 (docs/AMBILIGHT-PARITY.md): a test on the lights belongs to the view that began it and ends with it, whatever else
// asks the light program. Pathweft's own engine numbers it when it is asked to and ends one that nobody keeps; without a number, and in
// the OpenRGB program, it ends when the connection that asked for it closes.
using System.Text.Json.Nodes;

namespace FileExplorer.Ambient;

internal sealed class AmbientTest : IDisposable
{
    /// The engine waits five seconds for the next one.
    internal static TimeSpan Beat = TimeSpan.FromSeconds(2);

    static readonly SemaphoreSlim starting = new(1, 1); // the light program gets them in the order they were asked for
    static AmbientTest present;
    readonly CancellationTokenSource ended = new();

    /// Every LED has a colour for its place in the picture.
    internal Task CalibrateAsync(AmbientClient client) => BeginAsync(client, new() { ["command"] = "calibrate" });

    /// The standby effect on the lights.
    internal Task ShowStandbyAsync(AmbientClient client) => BeginAsync(client, new() { ["command"] = "preview_standby" });

    /// How long a light is lit up to be found: the light programs end it after two seconds.
    internal static readonly TimeSpan Look = TimeSpan.FromSeconds(2.2);

    /// Ends by itself. Both light programs need the connection for that long, and so whoever asks must not be gone before.
    internal static Task IdentifyAsync(AmbientClient client, JsonObject request) => new AmbientTest().BeginAsync(client, request, Look);

    /// Before the light program is told to stop whatever test it has.
    internal static void EndPresent() => Volatile.Read(ref present)?.Dispose();

    /// Done when it is accepted. One test at a time, as in the light program.
    async Task BeginAsync(AmbientClient client, JsonObject request, TimeSpan? length = null)
    {
        Interlocked.Exchange(ref present, this)?.End();
        IDisposable pipe = null;
        JsonNode answer;
        await starting.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ended.IsCancellationRequested) return; // the view was left before its turn came
            await client.PrepareTestAsync(request).ConfigureAwait(false);
            if (ended.IsCancellationRequested) return;
            answer = await client.AskAsync(request, held => pipe = held).ConfigureAwait(false);
        }
        finally { starting.Release(); }
        if (answer == null) return;
        long? number = answer.At("test") == null ? null : answer.Whole("test", 0);
        if (number != null) pipe.Dispose(); // this test does not hang on the connection
        _ = length is { } time ? HoldAsync(pipe, time) : KeepAsync(client, pipe, number);
    }

    async Task HoldAsync(IDisposable pipe, TimeSpan time)
    {
        using (pipe)
            try { await Task.Delay(time, ended.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
    }

    /// Until the view ends it, also when that was before the answer came.
    async Task KeepAsync(AmbientClient client, IDisposable pipe, long? number)
    {
        try
        {
            using (pipe)
                while (true)
                {
                    await Task.Delay(Beat, ended.Token).ConfigureAwait(false);
                    if (number is { } kept && (await client.AskAsync(new JsonObject { ["command"] = "keep_test", ["test"] = kept }).ConfigureAwait(false)).Yes("accepted") == false) return; // it is over
                }
        }
        catch (InvalidOperationException) when (!ended.IsCancellationRequested) { return; } // nobody keeps it now, so the engine ends it
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException) { }
        // without a number it would be the next one's test that is stopped
        if (number == null && Volatile.Read(ref present) != null) return;
        var stop = new JsonObject { ["command"] = "stop_test" };
        if (number is { } mine) stop["test"] = mine;
        try { await client.AskAsync(stop).ConfigureAwait(false); }
        catch (InvalidOperationException) { } // it is gone, or ends the test by itself
    }

    void End() => ended.Cancel();

    public void Dispose()
    {
        Interlocked.CompareExchange(ref present, null, this);
        End();
    }
}
