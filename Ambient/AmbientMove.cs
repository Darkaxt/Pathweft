// AMB-31, AMB-32 (docs/AMBILIGHT.md): from the OpenRGB light program to Pathweft's own light engine, and back. Its start task is
// switched off, it is asked to end, its settings are read into the engine's, and the engine is switched on. When a step fails,
// everything is as before. The old program, its settings and its task stay where they are until the owner removes them.
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using FileExplorer.Thermals;

namespace FileExplorer.Ambient;

/// The light program that runs now: its process, its settings folder, and the task that starts it at sign-in.
internal sealed record AmbientOld(int Pid, string Folder, AmbientTask Task);

/// Ids: the lights, by the old program's names, that are still those their effects were chosen for. Only that program can tell.
internal sealed record AmbientSame(string[] Ids, IReadOnlyDictionary<string, string> Names)
{
    /// What the user knows the light by. One that is not there and not in the light map has only a number.
    internal string Name(string id) => Names.GetValueOrDefault(id) is { Length: > 0 } name ? name : id?.StartsWith("native-", StringComparison.Ordinal) == true ? "a light that is not there" : id;

    /// root: the old program's snapshot with its hardware.
    internal static AmbientSame Parse(JsonNode root)
    {
        var all = (root.At("hardware").At("devices") as JsonArray ?? []).Where(d => d.Text("id") != null).ToArray();
        return new([.. all.Where(d => d.Text("identity") is { Length: > 0 } now && d.At("selection").Text("identity") == now).Select(d => d.Text("id"))],
            all.GroupBy(d => d.Text("id")).ToDictionary(g => g.Key, g => g.First().Text("name")));
    }
}

/// What was looked at before a change-over: which program, which of its lights, and a mark for all their effects and what becomes of
/// each. Without: those that are not taken over, in words, or null.
internal sealed record AmbientReview(AmbientOld Old, AmbientSame Same, string Seal, string Without)
{
    /// The same program with the same effects and the same losses, whatever the words are.
    internal bool Is(AmbientReview other) => other != null && Old == other.Old && Seal == other.Seal;
}

/// What a change-over does to the PC; the checks have their own.
internal class AmbientMoveSteps
{
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(30), Returning = TimeSpan.FromMinutes(3); // its start script waits for lamps on the network

    /// Null: it does not run, or no task certainly starts it again.
    internal virtual AmbientOld Find()
    {
        if (Settings.Profile != null || AmbientClient.FindOpenRgb() is not { } found) return null;
        string[] me = AmbientStartTask.Me();
        var tasks = new List<AmbientTask>();
        using var session = new MaintenanceStartup.TaskSession();
        session.Each((task, _) =>
        {
            string xml = (bool)task.Enabled ? (string)task.Xml : null;
            if (xml != null && AmbientStartTask.Starts(xml, found.Program, me)) tasks.Add(new((string)task.Path, AmbientStartTask.Definition(xml)));
        }, default, (_, _) => { });
        return tasks.Count == 1 ? new(found.At.Pid, found.Folder, tasks[0]) : null;
    }

    /// The task as it was found: another one under its name is left alone.
    static void With(AmbientTask task, Action<dynamic> what)
    {
        using var session = new MaintenanceStartup.TaskSession();
        dynamic there = session.Own(session.Folder(Path.GetDirectoryName(task.Path)).GetTask(Path.GetFileName(task.Path)));
        if (AmbientStartTask.Definition((string)there.Xml) != task.Definition) throw new InvalidOperationException("The task that starts the OpenRGB light program was changed, so Pathweft leaves it alone.");
        what(there);
    }

    internal virtual bool HasTask(AmbientTask task)
    {
        try { With(task, _ => { }); return true; }
        catch (InvalidOperationException) { return false; }
        catch (Exception error) when (MaintenanceStartup.ReadError(error)) { return false; }
    }

    internal virtual void Enable(AmbientTask task, bool on) => With(task, t => t.Enabled = on);
    internal virtual void Start(AmbientTask task) => With(task, t => t.Run(null));

    internal virtual bool Runs(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited && process.ProcessName.Equals("OpenRGB", StringComparison.OrdinalIgnoreCase); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
        catch (Win32Exception) { return true; }
    }

    /// Any of this session, whether it answers or not.
    internal virtual bool Runs()
    {
        using var own = Process.GetCurrentProcess();
        bool any = false;
        foreach (var process in Process.GetProcessesByName("OpenRGB"))
            using (process)
                try { any |= process.SessionId == own.SessionId; }
                catch (InvalidOperationException) { } // ended meanwhile
        return any;
    }

    /// Returns when the old program runs and answers. That its task was started does not say so: the task may only start a script.
    internal virtual async Task ReturnedAsync()
    {
        for (var clock = Stopwatch.StartNew(); ; await Task.Delay(1000).ConfigureAwait(false))
        {
            if (AmbientClient.FindOpenRgb() is { } found)
                try { if (await AmbientClient.For(found.At).StateAsync().ConfigureAwait(false) != null) return; }
                catch (InvalidOperationException) { } // it is still beginning
            if (clock.Elapsed > Returning) throw new InvalidOperationException(Runs() ? "The OpenRGB light program has started but does not answer." : "The OpenRGB light program did not start.");
        }
    }

    /// It lets go of its lights and of the screen before it ends.
    internal virtual async Task EndAsync(int pid)
    {
        Process process;
        try { process = Process.GetProcessById(pid); }
        catch (ArgumentException) { return; } // ended already
        using (process)
        {
            if (!EventWaitHandle.TryOpenExisting("Local\\OpenRGB.Office.Shutdown." + pid, out var signal)) throw new InvalidOperationException("The OpenRGB light program is still starting. Try again in a moment.");
            using (signal) signal.Set();
            using var limit = new CancellationTokenSource(Patience);
            try { await process.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw new InvalidOperationException("The OpenRGB light program did not end."); }
        }
    }

    /// AMB-53: the process of the OpenRGB light program that runs, and the engine's end and beginning.
    internal virtual int? Program() => Settings.Profile != null ? null : AmbientClient.FindOpenRgb()?.At.Pid;
    internal virtual bool Elsewhere => AmbientEngine.IsElsewhere();
    internal virtual Task EndEngineAsync() => Task.Run(AmbientEngine.End);
    internal virtual Task EngineStartedAsync() => AmbientEngine.StartedAsync();

    /// The old program still runs and says which lights are there.
    internal virtual async Task<AmbientSame> SameAsync(AmbientOld old)
    {
        if (AmbientClient.FindOpenRgb() is not { } found || found.At.Pid != old.Pid) throw new InvalidOperationException(AmbientClient.NotAnswering);
        return AmbientSame.Parse(await AmbientClient.For(found.At).AskAsync(new() { ["command"] = "snapshot", ["hardware"] = true }).ConfigureAwait(false));
    }

    internal virtual Task<AmbientReview> ImportCheckAsync(AmbientOld old, AmbientSame same) => AmbientEngine.ImportCheckAsync(old, same);
    internal virtual Task ImportAsync(AmbientReview agreed) => AmbientEngine.ImportAsync(agreed);

    /// Whether the engine has settings already.
    internal virtual bool HasSettings => File.Exists(Path.Combine(AmbientEngine.Folder, "lights.json"));

    /// Pathweft's helper follows the setting. Off: returns when the engine has let go of everything.
    internal virtual async Task UseAsync(bool on)
    {
        await AmbientSwitch.UseAsync(on).ConfigureAwait(false);
        if (!on) await Task.Run(AmbientEngine.End).ConfigureAwait(false);
    }
}

internal static class AmbientMove
{
    static AmbientMoveSteps steps = new();
#if DEBUG
    internal static void UseForVerification(AmbientMoveSteps own) => steps = own ?? new();
#endif

    static string Note => Path.Combine(AmbientEngine.Folder, "before.json");
    internal static bool HasSettings => steps.HasSettings;

    internal static Task<AmbientOld> FindAsync() => Task.Run(() =>
    {
        try { return steps.Find(); }
        catch (Exception error) when (Expected(error)) { return null; }
    });

    internal static bool Expected(Exception error) => error is InvalidOperationException or IOException or UnauthorizedAccessException or System.Security.SecurityException or Win32Exception or COMException;

    /// The task of the program that was there before, as long as there is one to go back to.
    internal static Task<AmbientTask> BeforeAsync() => Task.Run(() => ReadNote() is { } task && steps.HasTask(task) ? task : null);

    static AmbientTask ReadNote()
    {
        try { return File.Exists(Note) && JsonNode.Parse(File.ReadAllText(Note)) is var note && note.Text("task") is { Length: > 0 } task ? new(task, note.Text("definition") ?? "") : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// Null: done. Otherwise why not.
    static async Task<string> TryAsync(Func<Task> step)
    {
        try { await step().ConfigureAwait(false); return null; }
        catch (Exception error) when (Expected(error)) { return error.Message; }
    }

    static Task<string> TryAsync(Action step) => TryAsync(() => { step(); return Task.CompletedTask; });

    /// What would and would not be taken over. Nothing is changed.
    internal static Task<AmbientReview> CheckAsync(AmbientOld old) => Task.Run(async () =>
    {
        try { return await steps.ImportCheckAsync(old, await steps.SameAsync(old).ConfigureAwait(false)).ConfigureAwait(false); }
        catch (Exception error) when (Expected(error) && error is not InvalidOperationException) { throw new InvalidOperationException(error.Message, error); }
    });

    /// agreed: with the old program's map, levels, times and network lights, and the effects as they were looked at; null: without them.
    /// What goes wrong is thrown in words. The way back is written down before anything is changed, and struck out only when everything is
    /// as it was, the old program seen running included.
    internal static Task OverAsync(AmbientOld old, AmbientReview agreed) => Task.Run(async () =>
    {
        bool engine = false, begun = false;
        try
        {
            AmbientSwitch.RefuseAdministrator();
            Directory.CreateDirectory(Path.GetDirectoryName(Note));
            File.WriteAllText(Note, new JsonObject { ["task"] = old.Task.Path, ["definition"] = old.Task.Definition }.ToJsonString());
            begun = true;
            steps.Enable(old.Task, false);
            await steps.EndAsync(old.Pid).ConfigureAwait(false);
            if (agreed != null) await steps.ImportAsync(agreed).ConfigureAwait(false);
            engine = true;
            await steps.UseAsync(true).ConfigureAwait(false);
        }
        catch (Exception error) when (Expected(error))
        {
            var left = new List<string>();
            void Failed(string why) { if (why != null) left.Add(why); }
            if (begun)
            {
                string still = engine ? await TryAsync(() => steps.UseAsync(false)).ConfigureAwait(false) : null;
                Failed(still);
                Failed(await TryAsync(() => steps.Enable(old.Task, true)).ConfigureAwait(false));
                // two programs on the same lights would be worse than none
                if (still == null)
                {
                    string start = steps.Runs(old.Pid) ? null : await TryAsync(() => steps.Start(old.Task)).ConfigureAwait(false);
                    // one that was asked to end and did not in time may still do so
                    Failed(start ?? await TryAsync(() => steps.ReturnedAsync()).ConfigureAwait(false));
                }
                if (left.Count == 0) await TryAsync(() => File.Delete(Note)).ConfigureAwait(false);
            }
            throw new InvalidOperationException(left.Count == 0 ? error.Message : error.Message + " Not everything could be put back: " + string.Join(" ", left.Distinct()), error);
        }
    });

    internal static Task BackAsync(AmbientTask task) => Task.Run(async () =>
    {
        bool was = ThermalsSettings.Read().Ambient, enabled = false, started = false;
        try
        {
            await steps.UseAsync(false).ConfigureAwait(false);
            enabled = true;
            steps.Enable(task, true);
            steps.Start(task);
            started = true;
            await steps.ReturnedAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (Expected(error))
        {
            if (started && steps.Runs()) throw new InvalidOperationException(error.Message + " Pathweft's own lights stay off, because both would drive the same lights.", error);
            // the lights go on as they were, and the way back stays
            string left = enabled ? await TryAsync(() => steps.Enable(task, false)).ConfigureAwait(false) : null;
            if (was) left = await TryAsync(() => steps.UseAsync(true)).ConfigureAwait(false) ?? left;
            throw new InvalidOperationException(left == null || left == error.Message ? error.Message : error.Message + " Not everything could be put back: " + left, error);
        }
        await TryAsync(() => File.Delete(Note)).ConfigureAwait(false); // a note that stays only offers this way once more
    });
}
