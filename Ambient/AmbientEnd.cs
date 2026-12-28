// AMB-53 (docs/AMBILIGHT-PARITY.md): the end of the lights until somebody starts them again or signs in again. What has ended is
// written down with the time of this sign-in: the helper reads it before it starts the engine, and the next sign-in is another one.
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

internal static class AmbientEnd
{
    internal const string FileName = "lights-ended.json";
    internal const string Said = "The lights have ended. They stay so until you start them or sign in again.";
    internal const string End = "End the lights", Start = "Start the lights";

    /// Window: they ended with Pathweft's window. Other: it was the OpenRGB light program, which its task starts again.
    sealed record Mark(bool Window, bool Other, AmbientTask Task);

    static readonly SemaphoreSlim turn = new(1, 1);
    static readonly object order = new();
    static Task windowLast = Task.CompletedTask;
    static AmbientMoveSteps steps = new();

#if DEBUG
    internal static Func<long> SessionForVerification;
    internal static void UseForVerification(AmbientMoveSteps own) => steps = own ?? new();
#endif

    static string Note => Path.Combine(Settings.Dir, FileName);

    /// They have ended in this sign-in.
    internal static bool Is => Noted() != null;

    /// The light programs an end would end: the OpenRGB one, and Pathweft's engine.
    internal sealed record Both(int? Other, bool Own);
    internal static Both Now => new(steps.Program(), ThermalsSettings.Read().Ambient);

    static Mark Noted()
    {
        try
        {
            if (!File.Exists(Note) || JsonNode.Parse(File.ReadAllText(Note)) is not { } note || Session() is not (> 0 and var here) || note.Whole("session", 0) != here) return null;
            return new(note.Yes("window"), note.Yes("other"), note.Text("task") is { Length: > 0 } task ? new(task, note.Text("definition") ?? "") : null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    static void Write(Mark mark)
    {
        if (Session() is not (> 0 and var here)) throw new InvalidOperationException("Windows does not say when you signed in, so the lights could not be ended until then.");
        Directory.CreateDirectory(Settings.Dir);
        var note = new JsonObject { ["session"] = here, ["window"] = mark.Window, ["other"] = mark.Other, ["task"] = mark.Task?.Path, ["definition"] = mark.Task?.Definition };
        File.WriteAllText(Note + ".tmp", note.ToJsonString());
        File.Move(Note + ".tmp", Note, overwrite: true);
    }

    /// Nothing holds the lights back any more.
    internal static void Forget()
    {
        try { File.Delete(Note); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new InvalidOperationException("Pathweft could not store that the lights start again: " + error.Message, error); }
    }

    /// Returns when the light program has let go of the lights, the screen and keep awake. Not done: why is thrown in words.
    /// first: throws when they are not to be ended after all. only: these and no others, as somebody saw them when he asked for it.
    internal static Task EndAsync(bool window = false, Func<Task> first = null, Both only = null) => TurnAsync(async () =>
    {
        if (Is) return;
        if (first != null) await first().ConfigureAwait(false);
        var (other, own) = Now;
        if (only != null && only != new Both(other, own)) throw new InvalidOperationException("Other light programs run now than when this was chosen. Nothing was ended.");
        if (other == null && !own) throw new InvalidOperationException(AmbientClient.NotRunning);
        if (other == null && steps.Elsewhere) throw new InvalidOperationException("The lights run in another Windows session.");
        // written first: whatever is ended is not started again meanwhile
        Write(new(window, other != null, other == null ? null : steps.Find()?.Task));
        try
        {
            if (own) await steps.EndEngineAsync().ConfigureAwait(false);
            if (other is { } pid) await steps.EndAsync(pid).ConfigureAwait(false);
        }
        catch (Exception error) when (AmbientMove.Expected(error)) { Forget(); throw; }
    });

    /// Returns when the light program that was ended answers again.
    internal static Task StartAsync() => TurnAsync(async () =>
    {
        var mark = Noted();
        if (mark is { Other: true } && steps.Program() == null)
        {
            if (mark.Task == null) { Forget(); throw new InvalidOperationException("Pathweft does not know the task that starts the OpenRGB light program. Start it yourself."); }
            steps.Start(mark.Task);
            await steps.ReturnedAsync().ConfigureAwait(false);
        }
        Forget();
        if (mark is not { Other: true } && ThermalsSettings.Read().Ambient) await steps.EngineStartedAsync().ConfigureAwait(false);
    });

    static Task TurnAsync(Func<Task> what) => Task.Run(async () =>
    {
        await turn.WaitAsync().ConfigureAwait(false);
        try { await what().ConfigureAwait(false); }
        catch (Exception error) when (AmbientMove.Expected(error) && error is not InvalidOperationException) { throw new InvalidOperationException(error.Message, error); }
        finally { turn.Release(); }
    });

    /// The choice that the lights end with Pathweft's window. An end that was asked for by hand outlasts the window.
    internal static Task WindowAsync(bool shown)
    {
        lock (order) return windowLast = windowLast.ContinueWith(_ => FollowAsync(shown), TaskScheduler.Default).Unwrap();
    }

    static async Task FollowAsync(bool shown)
    {
        try
        {
            if (shown) { if (Noted() is { Window: true }) await StartAsync().ConfigureAwait(false); }
            else if (ThermalsSettings.Read().LightsWindow && !Is) await EndAsync(window: true).ConfigureAwait(false);
        }
        catch (InvalidOperationException error) { Agent.Log("lights: " + error.Message); } // the page says how the lights are
    }

    /// When this user signed in, as Windows counts it; 0: not known.
    static long Session()
    {
#if DEBUG
        if (SessionForVerification != null) return SessionForVerification();
#endif
        const int info = 24, signedIn = 200; // WTSSessionInfo; LogonTime in WTSINFOW
        if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, info, out var told, out int length)) return 0;
        try { return length >= signedIn + 8 ? Marshal.ReadInt64(told, signedIn) : 0; }
        finally { WTSFreeMemory(told); }
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int what, out IntPtr told, out int length);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr memory);
}
