// AMB-61 (docs/AMBILIGHT-PARITY.md, "Export"): Pathweft.exe --lights-export: pictures of everything the lights have, and export.json, without
// anybody at the PC. After --export-views and OPENRGB_OFFICE_EXPORT of https://github.com/Darkaxt/OpenRGB-Ambient at 2fb7f47.
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace FileExplorer.Ambient;

/// Folder: where the pictures go. State: the folder of the light program's record.
internal sealed record AmbientExportWish(string Folder, string State, bool Unavailable, bool Exercise);

/// The run has a process of its own, with settings that are thrown away: the open window, its tabs and its drafts are not touched.
internal static class AmbientExport
{
    internal const int Done = 0, Wrong = 1, Missing = 2;
    const string Worker = "--lights-export-worker", Prefix = "PATHWEFT_LIGHTS_";
    const string Export = "--lights-export", State = "--lights-state", Unavailable = "--allow-unavailable", Exercise = "--exercise-editor", Help = "--lights-help";
    static readonly TimeSpan Longest = TimeSpan.FromMinutes(10);

    internal const string Usage =
        "Pathweft.exe --lights-export <folder> [--lights-state <folder>] [--allow-unavailable] [--exercise-editor]\n" +
        "  --lights-export      writes pictures of the Lights page, its settings, menus and dialogs, and export.json (PATHWEFT_LIGHTS_EXPORT)\n" +
        "  --lights-state       the state folder of the light program to ask (PATHWEFT_LIGHTS_STATE)\n" +
        "  --allow-unavailable  goes on without a picture of the screen (PATHWEFT_LIGHTS_ALLOW_UNAVAILABLE)\n" +
        "  --exercise-editor    changes the light map, saves it, reads it back and restores it first (PATHWEFT_LIGHTS_EXERCISE_EDITOR)\n" +
        "Exit codes: 0 done, 1 wrong arguments, 2 no light program answers or the picture is missing";

    /// How it looks and what the pages show, from the user's own settings.
    static readonly string[] Look = ["backdrop", "opacity", "accent", "accentstrength", "theme.native", "theme.mode", "theme.windowsaccent", "rowpad", "textscale", "ambient.map"];
    static readonly string[] LightsLook = [Thermals.ThermalsSettings.AmbientKey, Thermals.ThermalsSettings.LightsTrayKey, Thermals.ThermalsSettings.LightsLevelsKey, Thermals.ThermalsSettings.LightsFoldedKey];

    static string Told(string name) => Environment.GetEnvironmentVariable(Prefix + name) is { Length: > 0 } value ? value : null;
    static bool Set(string name) => Told(name) is not (null or "0");

    internal static bool Handles(string[] args) => args.Length == 0 ? Told("EXPORT") != null : args.Any(a => a is Export or State or Unavailable or Exercise or Help);

    /// Null, and why: the arguments make no sense.
    internal static AmbientExportWish Read(string[] args, out string why)
    {
        string folder = Told("EXPORT"), state = Told("STATE");
        bool unavailable = Set("ALLOW_UNAVAILABLE"), exercise = Set("EXERCISE_EDITOR");
        why = null;
        for (int i = 0; i < args.Length; i++)
            switch (args[i])
            {
                case Export or State when i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal): why = args[i] + " needs a folder."; return null;
                case Export: folder = args[++i]; break;
                case State: state = args[++i]; break;
                case Unavailable: unavailable = true; break;
                case Exercise: exercise = true; break;
                default: why = $"\u201C{args[i]}\u201D is not known here."; return null;
            }
        if (folder == null) { why = "--lights-export with a folder is missing."; return null; }
        try { return new(Path.GetFullPath(folder), state == null ? null : Path.GetFullPath(state), unavailable, exercise); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { why = error.Message; return null; }
    }

    internal static int Run(string[] args)
    {
        using var output = CommandLine.Open(-11, "CONOUT$");
        using var error = CommandLine.Open(-12, "CONOUT$");
        if (args.Contains(Help)) { output.WriteLine(Usage); return Done; }
        if (Read(args, out string why) is not { } wish) { error.WriteLine(why); error.WriteLine(Usage); return Wrong; }
        string state = wish.State ?? (AmbientEngine.Find() != null ? AmbientEngine.Folder : AmbientClient.FindOpenRgb()?.Folder);
        if (state == null || At(state) == null) { error.WriteLine(AmbientClient.NotRunning); return Missing; }
        string own = Path.Combine(Path.GetTempPath(), "pathweft-lights-export-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(own);
            Keep(Settings.FilePath, Path.Combine(own, Path.GetFileName(Settings.FilePath)), Look, "tray=0");
            Keep(Thermals.ThermalsSettings.FilePath, Path.Combine(own, Thermals.ThermalsSettings.FileName), LightsLook);
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, ArgumentList = { Worker } };
            start.Environment["PATHWEFT_PROFILE"] = own;
            foreach (var (name, value) in new[] { ("EXPORT", wish.Folder), ("STATE", state), ("ALLOW_UNAVAILABLE", wish.Unavailable ? "1" : "0"), ("EXERCISE_EDITOR", wish.Exercise ? "1" : "0") }) start.Environment[Prefix + name] = value;
            using var worker = Process.Start(start);
            var said = worker.StandardError.ReadToEndAsync();
            bool ended = worker.WaitForExit(Longest);
            if (!ended) { worker.Kill(entireProcessTree: true); worker.WaitForExit(); }
            if (said.GetAwaiter().GetResult().Trim() is { Length: > 0 } text) error.WriteLine(text);
            if (!ended) { error.WriteLine("The run took too long and was ended."); return Missing; }
            if (worker.ExitCode != Done) return Missing;
            output.WriteLine(Path.Combine(wish.Folder, AmbientPictures.FileName));
            return Done;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { error.WriteLine(problem.Message); return Missing; }
        finally
        {
            try { if (Directory.Exists(own)) Directory.Delete(own, recursive: true); }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) { error.WriteLine($"The settings of this run stayed in {own}: {problem.Message}"); }
        }
    }

    static void Keep(string from, string to, string[] keys, params string[] more)
    {
        string[] lines = File.Exists(from) ? File.ReadAllLines(from) : [];
        File.WriteAllLines(to, lines.Where(l => keys.Contains(l.Split('=', 2)[0].Trim())).Concat(more));
    }

    /// The light program whose record is in this folder: Pathweft's own engine or OpenRGB's.
    internal static AmbientEndpoint At(string folder)
        => AmbientClient.ReadRecord(Path.Combine(folder, "lights-control.json"), "PathweftLights-") ?? AmbientClient.ReadRecord(Path.Combine(folder, "office-control.json"), "OpenRGBOffice-");

    // ---- in the process of its own

    internal static bool Works(string[] args) => args is [Worker] && Settings.Profile != null;

    internal static void Begin(Application app)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Dispatcher.InvokeAsync(async () =>
        {
            int code = Missing;
            using (var error = CommandLine.Open(-12, "CONOUT$"))
                try
                {
                    if (Read([], out string why) is not { } wish) error.WriteLine(why);
                    else if (StartupStorage.Initialize(hidden: true))
                    {
                        Appearance.Initialize();
                        await new AmbientPictures(wish).RunAsync();
                        code = Done;
                    }
                }
                catch (Exception problem) { error.WriteLine(problem is InvalidOperationException ? problem.Message : problem.ToString()); } // whatever it was, the caller has to hear of it
            Environment.Exit(code); // its settings go with it, and no window asks anything
        });
    }
}
