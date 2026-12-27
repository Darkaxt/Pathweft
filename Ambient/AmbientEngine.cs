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
        internal string Lock => Path.Combine(Folder, "lights.lock");
        internal string Single => "Local\\Pathweft-Lights-Single" + Tag;
        internal string EndSignal => "Local\\Pathweft-Lights-End" + Tag;
        internal string PageSignal => "Local\\Pathweft-Lights-Page" + Tag;
        internal string KeyboardSignal => "Local\\Pathweft-Lights-Keyboard" + Tag;
        internal string ActiveSignal => "Local\\Pathweft-Lights-Active" + Tag;
    }

    const int Second = 3, Elevated = 5; // its exit codes when another copy runs already, and when it was started as administrator
    static readonly TimeSpan[] Again = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1)];
    static readonly TimeSpan Settled = TimeSpan.FromMinutes(10);

    static readonly AmbientEngineTurns turns = new(() => new(Own, () => Thermals.ThermalsHost.Route(MainWindow.LightsRequest)), () =>
    {
        try { End(); }
        catch (IOException error) { Agent.Log("lights: " + error.Message); }
    });
    readonly CancellationTokenSource stop = new();
    readonly object starting = new();
    readonly Copy copy;
    readonly EventWaitHandle page, keyboard;
    readonly RegisteredWaitHandle pageWait, keyboardWait;
    readonly Func<CancellationToken, Task<bool>> leaveKeyboard;
    int leaving;

    /// The engine was asked to end, and this one does not start it again.
    internal bool Ended { get; private set; }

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

    /// showPage: the shortcut that shows the Lights page was pressed (AMB-29). leaveKeyboard: AMB-22, true when nothing of Pathweft's
    /// writes to the laptop's keyboard any more.
    internal AmbientEngine(Copy copy, Action showPage, Func<CancellationToken, Task<bool>> leaveKeyboard = null)
    {
        this.copy = copy;
        this.leaveKeyboard = leaveKeyboard ?? Thermals.LightScreen.LeaveKeyboardAsync;
        page = new(false, EventResetMode.AutoReset, copy.PageSignal);
        page.Reset(); // pressed while no helper ran
        pageWait = ThreadPool.RegisterWaitForSingleObject(page, (_, _) => showPage(), null, -1, false);
        keyboard = new(false, EventResetMode.AutoReset, copy.KeyboardSignal);
        keyboardWait = ThreadPool.RegisterWaitForSingleObject(keyboard, (_, _) => _ = LeaveKeyboardAsync(stop.Token), null, -1, false);
        _ = Task.Run(() => WatchAsync(stop.Token));
    }

    /// The helper follows the setting. An engine that an earlier helper left running is ended too when the lights are off now.
    internal static void Use(bool on)
    {
        if (Settings.Profile == null) turns.Use(on && !AmbientEnd.Is); // AMB-53: ended ones wait for their start or the next sign-in
    }

    /// The helper ends; the engine goes on, and the next helper looks after it.
    internal static void Leave() => turns.Leave();

    /// Returns when the engine has ended. An end that cannot be confirmed is an IOException: an update must not go on then.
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
            return code is 0 or 4 ? (code == 0, ReadThere(said)) : null;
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
        try
        {
            string said = await process.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return (process.ExitCode, said);
        }
        catch (OperationCanceledException)
        {
            // what nobody waits for any more must not go on writing
            try { process.Kill(); process.WaitForExit(5000); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            throw;
        }
    }

    /// AMB-31: the OpenRGB light program's settings become the engine's. That program must have ended: the lamps are asked which is which.
    /// Only what was agreed to: when the effects have changed since, nothing is stored and it is said.
    internal static async Task ImportAsync(AmbientReview agreed) => await ImportAsync("--import", agreed.Old.Folder, [Own.Folder, agreed.Seal, .. agreed.Same.Ids]).ConfigureAwait(false);

    /// What an import would leave out. Nothing is changed, and that program may still run.
    internal static async Task<AmbientReview> ImportCheckAsync(AmbientOld old, AmbientSame same)
    {
        string said = await ImportAsync("--import-check", old.Folder, same.Ids).ConfigureAwait(false);
        return new(old, same, JsonNode.Parse(said).Text("seal") ?? "", ImportLeft(said, same));
    }

    static async Task<string> ImportAsync(string how, string from, string[] rest)
    {
        string said;
        try { said = (await RunAsync(TimeSpan.FromMinutes(1), [how, from, .. rest]).ConfigureAwait(false)).Said; }
        catch (Exception error) when (error is IOException or Win32Exception or OperationCanceledException) { throw new InvalidOperationException("Ambilight's settings could not be taken over.", error); }
        if (ImportError(said) is { } why) throw new InvalidOperationException(why);
        return said;
    }

    internal static string ImportLeft(string said, AmbientSame same)
        => JsonNode.Parse(said).At("left") is JsonArray { Count: > 0 } left ? string.Join(", ", left.Select(l =>
            (l.Text("effect") is { Length: > 0 } effect ? "the effect " + effect : "the effect") + " of " + same.Name(l.Text("light")) + (l.Yes("other") ? " (the light it was chosen for is not there)" : ""))) : null;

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

    /// Whether an engine of this user may be writing to lights or looking at the screen, in this session or another, whether it can be
    /// asked or not. One that waits for the OpenRGB light program or for another session does neither.
    internal static bool IsActive()
    {
#if DEBUG
        if (ActiveForVerification != null) return ActiveForVerification();
#endif
        return Settings.Profile == null && IsActive(Own);
    }

    internal static bool IsActive(Copy copy) => IsHere(copy) || IsTaken(copy);

    /// Another Windows session of this user has the lights. Its engine can be neither asked nor ended from here.
    internal static bool IsElsewhere() => Settings.Profile == null && IsElsewhere(Own);

    internal static bool IsElsewhere(Copy copy) => !IsHere(copy) && IsTaken(copy);

    static bool IsHere(Copy copy) => Exists(() => EventWaitHandle.TryOpenExisting(copy.ActiveSignal, out var active) ? active : null);

    /// The engine keeps this file open for itself alone from before it touches anything until it has let go of everything. Unlike its
    /// names it is seen from every session.
    static bool IsTaken(Copy copy)
    {
        try
        {
            using var file = new FileStream(copy.Lock, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return false;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
    }

    static bool MayRun(Copy copy) => copy == null ? IsActive() : IsActive(copy);

    static bool Exists(Func<WaitHandle> open)
    {
        try { using var handle = open(); return handle != null; }
        catch (UnauthorizedAccessException) { return true; }
    }

#if DEBUG
    internal static Func<bool> ActiveForVerification;
#endif

    /// The engine's program in this session, whatever it is doing.
    static Process[] Processes(Copy copy)
    {
        using var own = Process.GetCurrentProcess();
        return [.. Process.GetProcessesByName(Path.GetFileNameWithoutExtension(copy.Exe)).Where(process =>
        {
            try { if (process.SessionId == own.SessionId && string.Equals(RunningApps.ImagePath(process.Id), copy.Exe, StringComparison.OrdinalIgnoreCase)) return true; }
            catch (InvalidOperationException) { } // ended meanwhile
            process.Dispose();
            return false;
        })];
    }

    /// The engine's process, or null. Its record says which it is; the record of a crash names one that is gone, and that of another
    /// session of this user one that is not ours.
    internal static Process Running(Copy copy) => Running(copy, out _);

    /// at: what that very process has written; the record may be another one's a moment later.
    static Process Running(Copy copy, out AmbientEndpoint at)
    {
        at = AmbientClient.ReadRecord(copy.Record, "PathweftLights-");
        if (at == null) return null;
        Process process = null;
        try
        {
            process = Process.GetProcessById(at.Pid);
            _ = process.Handle; // keeps its exit code
            using var own = Process.GetCurrentProcess();
            if (!process.HasExited && process.SessionId == own.SessionId && string.Equals(RunningApps.ImagePath(at.Pid), copy.Exe, StringComparison.OrdinalIgnoreCase)) return process;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { }
        process?.Dispose();
        at = null;
        return null;
    }

    /// What a client needs to talk to it, or null while it does not run.
    internal static AmbientEndpoint Find() => Settings.Profile == null ? Find(Own) : null;

    internal static AmbientEndpoint Find(Copy copy)
    {
        using var process = Running(copy, out var at);
        return at;
    }

    /// Before an update or a removal replaces the engine's program, and before its settings are moved.
    internal static void RefuseElsewhere()
    {
        if (Settings.Profile == null) RefuseElsewhere(Own);
    }

    /// An engine of another Windows session is not ours to end, but its program cannot be replaced while it runs: that is an
    /// IOException. One whose program Windows does not tell, as another user's, counts as well.
    internal static void RefuseElsewhere(Copy copy, int? session = null)
    {
        using var own = Process.GetCurrentProcess();
        int mine = session ?? own.SessionId;
        bool any = false;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(copy.Exe)))
            using (process)
                try
                {
                    if (process.SessionId == mine) continue;
                    string image = RunningApps.ImagePath(process.Id);
                    if (image == null) using (Process.GetProcessById(process.Id)) any = true; // throws when it has ended meanwhile
                    else any |= string.Equals(image, copy.Exe, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException) { }
        if (any) throw new IOException("Pathweft's ambient lights run in another Windows session. Sign out there first.");
    }

    /// Asks until nothing of it is left, also one that has just been started or that waits (AMB-32) and has no record.
    internal static void End(Copy copy, TimeSpan? patience = null)
    {
        var limit = patience ?? TimeSpan.FromSeconds(10);
        var clock = Stopwatch.StartNew();
        for (bool killed = false; ; Thread.Sleep(50))
        {
            var all = Processes(copy);
            try
            {
                if (all.Length == 0 && !Exists(() => Mutex.TryOpenExisting(copy.Single, out var single) ? single : null)) return;
                if (EventWaitHandle.TryOpenExisting(copy.EndSignal, out var signal)) using (signal) signal.Set();
                if (clock.Elapsed < limit) continue;
                if (killed || all.Length == 0) throw new IOException("Pathweft's light engine did not end.");
                Agent.Log("lights: the engine did not end in time");
                foreach (var process in all)
                    try { process.Kill(); }
                    catch (Exception error) when (error is InvalidOperationException or Win32Exception) { } // whether it is gone is looked at next
                (killed, limit) = (true, TimeSpan.FromSeconds(5));
                clock.Restart();
            }
            finally { foreach (var process in all) process.Dispose(); }
        }
    }

    /// Returns when the engine that was just switched on answers.
    internal static async Task StartedAsync()
    {
        if (Settings.Profile != null) return;
        var client = new AmbientClient(Find);
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(30); await Task.Delay(200).ConfigureAwait(false))
            try { if (await client.StateAsync().ConfigureAwait(false) != null) return; }
            catch (InvalidOperationException) { } // it is still beginning
        throw new InvalidOperationException("Pathweft's light engine did not start.");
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
                Process process;
                // none is started any more once this has been told to stop
                lock (starting)
                {
                    if (cancel.IsCancellationRequested) return;
                    process = Running(copy) ?? Process.Start(copy.Start()) ?? throw new IOException("not started");
                }
                using var watched = process;
                await process.WaitForExitAsync(cancel).ConfigureAwait(false);
                // asked to end: by an update, or because the session ends
                if (process.ExitCode == 0) { Ended = true; return; }
                // AMB-10: this helper has the rights of an administrator, and whatever it starts would have them too
                if (process.ExitCode == Elevated) { Agent.Log("lights: Pathweft runs as administrator, and the engine never does"); return; }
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

    /// AMB-22: the engine needs the laptop's keyboard. It asks every second until it is told that the keyboard is free.
    async Task LeaveKeyboardAsync(CancellationToken cancel)
    {
        if (Interlocked.Exchange(ref leaving, 1) == 1) return;
        try { if (await leaveKeyboard(cancel).ConfigureAwait(false)) await new AmbientClient(() => Find(copy)).AskAsync(new() { ["command"] = "keyboard_free" }).ConfigureAwait(false); }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException) { }
        finally { Volatile.Write(ref leaving, 0); }
    }

    /// AMB-22: whether the engine drives the laptop's keyboard, asked while nothing needs colours from it. Null: not known now.
    internal static bool? HasKeyboard(AmbientClient engine, Copy copy = null)
    {
        try { return engine.AskAsync(new() { ["command"] = "grid" }).GetAwaiter().GetResult() is { } answer ? answer.Yes("keyboard") : MayRun(copy) ? null : false; }
        catch (InvalidOperationException) { return null; }
    }

    /// The colours for Pathweft's own effect: `runs` is false when certainly no engine looks at the screen and the caller has to look
    /// itself. Null while it runs: no picture now (locked, just begun, or it cannot be asked). `keyboard`: the engine drives the laptop's
    /// keyboard itself; null: not known now.
    internal static byte[] Grid(AmbientClient engine, int columns, int rows, out bool runs, out bool? keyboard, Copy copy = null)
    {
        runs = true;
        keyboard = null;
        try
        {
            var answer = engine.AskAsync(new() { ["command"] = "grid", ["columns"] = columns, ["rows"] = rows }).GetAwaiter().GetResult();
            if (answer == null)
            {
                runs = MayRun(copy);
                if (!runs) keyboard = false;
                return null;
            }
            keyboard = answer.Yes("keyboard");
            return answer.Text("colours") is { } text && Convert.FromBase64String(text) is { } colours && colours.Length == columns * rows * 3 ? colours : null;
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException) { return null; }
    }

    public void Dispose()
    {
        lock (starting) stop.Cancel();
        pageWait.Unregister(null);
        keyboardWait.Unregister(null);
        page.Dispose();
        keyboard.Dispose();
    }
}
