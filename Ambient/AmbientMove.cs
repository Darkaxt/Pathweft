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
internal sealed record AmbientOld(int Pid, string Folder, string Task);

/// What a change-over does to the PC; the checks have their own.
internal class AmbientMoveSteps
{
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// Null: it does not run, or nothing would start it again.
    internal virtual AmbientOld Find()
    {
        if (Settings.Profile != null || AmbientClient.FindOpenRgb() is not { } found) return null;
        // the folder that has all of it, when it is one of its own; "Program Files" is not
        string around = Path.GetDirectoryName(found.Program), root = around != null && Path.GetFileName(around).Contains("OpenRGB", StringComparison.OrdinalIgnoreCase) ? around : found.Program;
        var tasks = new List<string>();
        using var session = new MaintenanceStartup.TaskSession();
        session.Each((task, _) => { if ((bool)task.Enabled && Starts((string)task.Xml, root)) tasks.Add((string)task.Path); }, default, (_, _) => { });
        return tasks.Count == 1 ? new(found.At.Pid, found.Folder, tasks[0]) : null;
    }

    /// Whether a task's definition starts something in this folder at sign-in.
    internal static bool Starts(string xml, string folder)
    {
        try
        {
            var all = System.Xml.Linq.XDocument.Parse(xml).Descendants().ToArray();
            string inside = Path.TrimEndingDirectorySeparator(folder) + "\\";
            return all.Any(e => e.Name.LocalName == "LogonTrigger") && all.Any(e => e.Name.LocalName is "Command" or "Arguments" && e.Value.Replace('/', '\\').Contains(inside, StringComparison.OrdinalIgnoreCase));
        }
        catch (System.Xml.XmlException) { return false; }
    }

    static T With<T>(string task, Func<dynamic, T> what)
    {
        using var session = new MaintenanceStartup.TaskSession();
        return what(session.Own(session.Folder(Path.GetDirectoryName(task)).GetTask(Path.GetFileName(task))));
    }

    internal virtual bool HasTask(string task)
    {
        try { return With(task, t => t.Path is string); }
        catch (Exception error) when (MaintenanceStartup.ReadError(error)) { return false; }
    }

    internal virtual void Enable(string task, bool on) => With(task, t => { t.Enabled = on; return true; });
    internal virtual void Start(string task) => With(task, t => { t.Run(null); return true; });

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

    internal virtual Task ImportAsync(string from) => AmbientEngine.ImportAsync(from);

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

    static bool Expected(Exception error) => error is InvalidOperationException or IOException or UnauthorizedAccessException or System.Security.SecurityException or Win32Exception or COMException;

    /// The task of the program that was there before, as long as there is one to go back to.
    internal static Task<string> BeforeAsync() => Task.Run(() => ReadNote() is { } task && steps.HasTask(task) ? task : null);

    static string ReadNote()
    {
        try { return File.Exists(Note) && JsonNode.Parse(File.ReadAllText(Note)).Text("task") is { Length: > 0 } task ? task : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// import: with the old program's map, levels, times and network lights. What goes wrong is thrown in words.
    internal static Task OverAsync(AmbientOld old, bool import) => Task.Run(async () =>
    {
        bool off = false, ended = false, on = false;
        try
        {
            steps.Enable(old.Task, false);
            off = true;
            await steps.EndAsync(old.Pid).ConfigureAwait(false);
            ended = true;
            if (import) await steps.ImportAsync(old.Folder).ConfigureAwait(false);
            Directory.CreateDirectory(Path.GetDirectoryName(Note));
            File.WriteAllText(Note, new JsonObject { ["task"] = old.Task }.ToJsonString());
            on = true;
            await steps.UseAsync(true).ConfigureAwait(false);
        }
        catch (Exception error) when (Expected(error))
        {
            string more = "";
            try
            {
                if (on) { await steps.UseAsync(false).ConfigureAwait(false); File.Delete(Note); }
                if (off) steps.Enable(old.Task, true);
                if (ended) steps.Start(old.Task);
            }
            catch (Exception again) when (Expected(again)) { more = " The OpenRGB light program could not be started again: " + again.Message; }
            throw new InvalidOperationException(error.Message + more, error);
        }
    });

    internal static Task BackAsync(string task) => Task.Run(async () =>
    {
        try
        {
            await steps.UseAsync(false).ConfigureAwait(false);
            steps.Enable(task, true);
            steps.Start(task);
            File.Delete(Note);
        }
        catch (Exception error) when (Expected(error) && error is not InvalidOperationException) { throw new InvalidOperationException(error.Message, error); }
    });
}
