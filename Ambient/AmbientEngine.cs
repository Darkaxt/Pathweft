// AMB-10, AMB-35 (docs/AMBILIGHT.md): Pathweft's own light engine (native/pathweft-lights) in the user's session. The helper
// starts it, starts it again after a crash, and leaves it running when only the helper itself starts anew; switching the lights
// off, an update and a removal end it in order, so that the lights and the screen are as they were without it.
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer.Ambient;

internal sealed class AmbientEngine : IDisposable
{
    /// Where a copy of the engine is and what it is called; its names are in native/pathweft-lights/src/life.rs.
    internal sealed record Copy(string Exe, string Folder, string Tag, Func<ProcessStartInfo> Start)
    {
        internal string Record => Path.Combine(Folder, "lights-control.json");
        internal string Single => "Local\\Pathweft-Lights-Single" + Tag;
        internal string EndSignal => "Local\\Pathweft-Lights-End" + Tag;
        internal string PageSignal => "Local\\Pathweft-Lights-Page" + Tag;
    }

    const int Second = 3; // its exit code when another copy runs already
    static readonly TimeSpan[] Again = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1)];
    static readonly TimeSpan Settled = TimeSpan.FromMinutes(10);

    static AmbientEngine current;
    static bool used;
    readonly CancellationTokenSource stop = new();
    readonly Copy copy;
    readonly EventWaitHandle page;
    readonly RegisteredWaitHandle pageWait;

    /// Its settings.
    internal static string Folder => Path.Combine(Settings.Dir, "lights");

    static Copy Own
    {
        get
        {
            string exe = Path.Combine(AppContext.BaseDirectory, "services", "lights", "pathweft-lights.exe"), folder = Folder;
            return new(exe, folder, "", () => new(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe), ArgumentList = { "--folder", folder } });
        }
    }

    /// showPage: the shortcut that shows the Lights page was pressed (AMB-29).
    internal AmbientEngine(Copy copy, Action showPage)
    {
        this.copy = copy;
        page = new(false, EventResetMode.AutoReset, copy.PageSignal);
        page.Reset(); // pressed while no helper ran
        pageWait = ThreadPool.RegisterWaitForSingleObject(page, (_, _) => showPage(), null, -1, false);
        _ = Task.Run(() => WatchAsync(stop.Token));
    }

    /// The helper follows the setting. An engine that an earlier helper left running is ended too when the lights are off now.
    internal static void Use(bool on)
    {
        if (Settings.Profile != null || used && on == (current != null)) return;
        used = true;
        current?.Dispose();
        current = on ? new(Own, () => Thermals.ThermalsHost.Route(MainWindow.LightsRequest)) : null;
        if (!on) _ = Task.Run(() => End());
    }

    /// The helper ends; the engine goes on, and the next helper looks after it.
    internal static void Leave()
    {
        current?.Dispose();
        current = null;
    }

    internal static void End()
    {
        if (Settings.Profile == null) End(Own);
    }

    /// AMB-10, AMB-22, AMB-24: what the engine's program finds without opening a light: whether a USB light it knows is plugged in, and
    /// the maker and kind of those that will follow the screen. Null: this Pathweft has no engine.
    internal static async Task<(bool Any, (int Vendor, string Kind)[] Follow)?> ThereAsync()
    {
#if DEBUG
        if (ThereForVerification != null) return ThereForVerification();
#endif
        if (Settings.Profile != null || !File.Exists(Own.Exe)) return null;
        try
        {
            var (code, said) = await RunAsync(TimeSpan.FromSeconds(10), "--there", Own.Folder).ConfigureAwait(false);
            return (code == 0, ReadThere(said));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception or OperationCanceledException) { return null; }
    }

    /// The engine's program for one task, without a page or a light.
    static async Task<(int Code, string Said)> RunAsync(TimeSpan patience, params string[] arguments)
    {
        var start = Own.Start();
        start.ArgumentList.Clear();
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        start.RedirectStandardOutput = true;
        using var process = Process.Start(start) ?? throw new IOException("not started");
        using var limit = new CancellationTokenSource(patience);
        string said = await process.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false);
        await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        return (process.ExitCode, said);
    }

    /// AMB-31: the OpenRGB light program's settings become the engine's. That program must have ended: the lamps are asked which is which.
    internal static async Task ImportAsync(string from)
    {
        string said;
        try { said = (await RunAsync(TimeSpan.FromMinutes(1), "--import", from, Own.Folder).ConfigureAwait(false)).Said; }
        catch (Exception error) when (error is IOException or Win32Exception or OperationCanceledException) { throw new InvalidOperationException("Ambilight's settings could not be taken over.", error); }
        if (ImportError(said) is { } why) throw new InvalidOperationException(why);
    }

    /// Null: it is done.
    internal static string ImportError(string said)
    {
        try { if (JsonNode.Parse(said) is { } answer && answer.Text("error") is var why && (why != null || answer.Whole("lights", -1) >= 0)) return why == null ? null : AmbientClient.Sentence(why); }
        catch (JsonException) { }
        return "Ambilight's settings could not be taken over.";
    }

    internal static (int Vendor, string Kind)[] ReadThere(string said) => [.. said.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Split(' ', 2)).Where(p => p.Length == 2 && int.TryParse(p[0], out _)).Select(p => (int.Parse(p[0]), p[1]))];

#if DEBUG
    internal static Func<(bool, (int, string)[])?> ThereForVerification;
#endif

    /// The engine's process, or null. Its record says which it is; the record of a crash names one that is gone.
    internal static Process Running(Copy copy)
    {
        if (AmbientClient.ReadRecord(copy.Record, "PathweftLights-") is not { } at) return null;
        Process process = null;
        try
        {
            process = Process.GetProcessById(at.Pid);
            _ = process.Handle; // keeps its exit code
            if (!process.HasExited && string.Equals(RunningApps.ImagePath(at.Pid), copy.Exe, StringComparison.OrdinalIgnoreCase)) return process;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { }
        process?.Dispose();
        return null;
    }

    /// What a client needs to talk to it, or null while it does not run.
    internal static AmbientEndpoint Find() => Settings.Profile == null ? Find(Own) : null;

    internal static AmbientEndpoint Find(Copy copy)
    {
        using var process = Running(copy);
        return process == null ? null : AmbientClient.ReadRecord(copy.Record, "PathweftLights-");
    }

    internal static void End(Copy copy)
    {
        Process process;
        // one that has just been started, or that waits for the OpenRGB light program to end (AMB-32), has no record
        for (int waited = 0; (process = Running(copy)) == null; waited += 50)
        {
            if (waited >= 10_000 || !Mutex.TryOpenExisting(copy.Single, out var single)) return;
            single.Dispose();
            if (EventWaitHandle.TryOpenExisting(copy.EndSignal, out var early)) using (early) early.Set();
            Thread.Sleep(50);
        }
        using (process)
            try
            {
                if (EventWaitHandle.TryOpenExisting(copy.EndSignal, out var signal)) using (signal) signal.Set();
                if (process.WaitForExit(10_000)) return;
                Agent.Log("lights: the engine did not end in time");
                process.Kill();
                process.WaitForExit(5000);
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { } // it has ended meanwhile
    }

    async Task WatchAsync(CancellationToken cancel)
    {
        int failures = 0;
        while (!cancel.IsCancellationRequested)
        {
            long began = Stopwatch.GetTimestamp();
            string what;
            try
            {
                using var process = Running(copy) ?? Process.Start(copy.Start()) ?? throw new IOException("not started");
                await process.WaitForExitAsync(cancel).ConfigureAwait(false);
                // asked to end: by an update, or because the session ends
                if (process.ExitCode == 0) return;
                what = process.ExitCode == Second ? "another copy runs" : "ended with " + process.ExitCode;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception) { what = error.GetType().Name; }
            if (Stopwatch.GetElapsedTime(began) >= Settled) failures = 0;
            Agent.Log("lights: " + what);
            try { await Task.Delay(Again[Math.Min(failures++, Again.Length - 1)], cancel).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// AMB-22: whether the engine drives the laptop's keyboard, asked while nothing needs colours from it.
    internal static bool HasKeyboard(AmbientClient engine)
    {
        try { return engine.AskAsync(new() { ["command"] = "grid" }).GetAwaiter().GetResult().Yes("keyboard"); }
        catch (InvalidOperationException) { return false; }
    }

    /// The colours for Pathweft's own effect: `runs` is false when the engine does not run and the caller has to look itself.
    /// Null while it runs: no picture now (locked, or just begun). `keyboard`: the engine drives the laptop's keyboard itself.
    internal static byte[] Grid(AmbientClient engine, int columns, int rows, out bool runs, out bool keyboard)
    {
        runs = true;
        keyboard = false;
        try
        {
            var answer = engine.AskAsync(new() { ["command"] = "grid", ["columns"] = columns, ["rows"] = rows }).GetAwaiter().GetResult();
            runs = answer != null;
            keyboard = answer.Yes("keyboard");
            return answer.Text("colours") is { } text && Convert.FromBase64String(text) is { } colours && colours.Length == columns * rows * 3 ? colours : null;
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException) { return null; }
    }

    public void Dispose()
    {
        stop.Cancel();
        pageWait.Unregister(null);
        page.Dispose();
    }
}
