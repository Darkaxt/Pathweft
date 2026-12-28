using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace FileExplorer.Automations;

// AUTO-04 (docs/AUTOMATION.md): runs automations, one at a time. The helper runs what events start; a run by hand happens in the process
// that asked (window, helper, the MCP review), so it also works while no automation needs the helper. After Lenovo Legion Toolkit's
// AutomationProcessor.cs and AutomationPipeline.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).

/// The last run of one automation: Ended is null while it runs, or when its process ended in the middle.
internal sealed record AutomationOutcome(DateTime Started, DateTime? Ended, string By, bool Interrupted, string[] Failed);

/// One run at a time over all of Pathweft's processes. The open file is the lock, so a process that dies lets go of it; its content is
/// the time of the last step, by which the helper knows an event that a step caused.
internal sealed class AutomationGate : IDisposable
{
    const int SharingViolation = unchecked((int)0x80070020);
    readonly FileStream held;
    AutomationGate(FileStream held) => this.held = held;

    static string FilePath => Path.Combine(Settings.Dir, "automations.lock");

    internal static async Task<AutomationGate> EnterAsync(CancellationToken cancel)
    {
        Directory.CreateDirectory(Settings.Dir);
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            try { return new(new FileStream(FilePath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 1)); }
            catch (IOException ex) when (ex.HResult == SharingViolation) { await Task.Delay(100, cancel); }
        }
    }

    internal void Touch()
    {
        try
        {
            held.Position = 0;
            held.Write(BitConverter.GetBytes(DateTime.UtcNow.Ticks));
            held.Flush();
        }
        catch (IOException) { } // a full disk: the step matters more than the time it ran
    }

    internal static bool SteppedWithin(TimeSpan span)
    {
        try
        {
            using var read = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var ticks = new byte[8];
            return read.ReadAtLeast(ticks, 8, throwOnEndOfStream: false) == 8 && Math.Abs(DateTime.UtcNow.Ticks - BitConverter.ToInt64(ticks)) < span.Ticks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Dispose() => held.Dispose();
}

/// automations-runs.json: the last run of each automation, written only by whoever holds the gate.
internal static class AutomationRuns
{
    internal static string FilePath => Path.Combine(Settings.Dir, "automations-runs.json");

    internal static Dictionary<string, AutomationOutcome> Read()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, AutomationOutcome>>(File.ReadAllText(FilePath)) ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; } // only the last runs: shown as never run
    }

    internal static void Save(string id, AutomationOutcome outcome)
    {
        var kept = AutomationStore.Read().Items.Select(i => i.Id).ToHashSet();
        var all = Read().Where(r => kept.Contains(r.Key)).ToDictionary();
        all[id] = outcome;
        string partial = FilePath + ".new";
        File.WriteAllText(partial, JsonSerializer.Serialize(all));
        File.Move(partial, FilePath, overwrite: true);
    }
}

internal sealed class AutomationRunner : IDisposable
{
    internal const string SignIn = "session.signin";
    /// An event this soon after a step was most likely caused by it: two automations could otherwise switch each other for ever.
    internal static readonly TimeSpan OwnEffect = TimeSpan.FromSeconds(5);
    static readonly TimeSpan Repeat = TimeSpan.FromSeconds(2);

    readonly IAutomationSource[] sources;
    readonly Func<string, AutomationStepKind> stepOf;
    readonly Action<string> notice;
    readonly Channel<AutomationSignal> signals = Channel.CreateUnbounded<AutomationSignal>(new() { SingleReader = true });
    readonly CancellationTokenSource stop = new();
    readonly Dictionary<(string Id, string Kind), long> started = [];
    readonly Task loop;
    AutomationItem[] items = [];
    string wantedNow = "";
    readonly object sync = new();
    CancellationTokenSource running;
    Task run = Task.CompletedTask;
    bool saidBroken;

    internal AutomationRunner(IAutomationSource[] sources, Func<string, AutomationStepKind> stepOf, Action<string> notice)
    {
        (this.sources, this.stepOf, this.notice) = (sources, stepOf, notice);
        loop = Task.Run(ListenAsync);
    }

    IAutomationSource SourceOf(string kind) => sources.FirstOrDefault(s => s.Kinds.Contains(kind));

    /// Takes the saved automations. The sources start again only when what they wait for changed: editing a step does not disturb them.
    internal void Use(AutomationStore.Contents contents)
    {
        items = contents.On ? [.. contents.Items.Where(i => i.Enabled && !i.ByHand)] : [];
        var wanted = items.SelectMany(i => i.Events).ToArray();
        string now = JsonSerializer.Serialize(wanted);
        if (now == wantedNow) return;
        wantedNow = now;
        foreach (var source in sources)
            try { source.Start([.. wanted.Where(e => source.Kinds.Contains(e.Kind))], s => signals.Writer.TryWrite(s)); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
            { notice("Some automations cannot start by themselves: " + ex.Message); }
    }

    /// Once per sign-in: its event, and the automations whose condition already applies and that ask for it.
    internal void SignedIn() => signals.Writer.TryWrite(new(SignIn));

    bool Starts(AutomationItem item, AutomationSignal signal)
    {
        if (signal.Kind == SignIn && item.AtSignIn && item.Events.Length > 0 && (item.All ? item.Events.All(Applies) : item.Events.Any(Applies))) return true;
        var match = item.Events.FirstOrDefault(e => e.Kind == signal.Kind && (e.Kind == SignIn || SourceOf(e.Kind)?.Matches(e, signal) == true));
        return match != null && (!item.All || item.Events.All(e => ReferenceEquals(e, match) || Applies(e)));
    }

    bool Applies(AutomationPart e) => SourceOf(e.Kind)?.Holds(e) == true;

    async Task ListenAsync()
    {
        try
        {
            await foreach (var signal in signals.Reader.ReadAllAsync(stop.Token))
            {
                try { await HearAsync(signal); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Broken(ex); }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// One signal or run that goes wrong is told once; the next event is heard all the same.
    void Broken(Exception ex)
    {
        if (saidBroken) return;
        saidBroken = true;
        notice("An automation could not run: " + ex.Message);
    }

    /// The PC goes to sleep: what is left of an event's run belongs to a moment that is over when it wakes.
    internal void DropEventRun()
    {
        lock (sync) running?.Cancel();
    }

    async Task HearAsync(AutomationSignal signal)
    {
        if (signal.Kind != SignIn && AutomationGate.SteppedWithin(OwnEffect)) return;
        long now = Environment.TickCount64;
        var starting = items.Where(i => Starts(i, signal) && (!started.TryGetValue((i.Id, signal.Kind), out long last) || now - last >= Repeat.TotalMilliseconds)).ToArray();
        if (starting.Length == 0) return;
        foreach (var i in starting) started[(i.Id, signal.Kind)] = now;
        DropEventRun();
        await run;
        CancellationToken cancel;
        lock (sync)
        {
            running?.Dispose();
            running = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            cancel = running.Token;
        }
        string by = AutomationText.OfSignal(signal);
        run = Task.Run(async () =>
        {
            try { foreach (var i in starting) if (!cancel.IsCancellationRequested) await RunAsync(i, by, stepOf, notice, cancel); }
            catch (Exception ex) { Broken(ex); } // the settings folder cannot be written; the next event must still find this run ended
        }, CancellationToken.None);
    }

    /// Runs one automation by hand, after the one that runs now.
    internal static async Task<AutomationOutcome> RunByHandAsync(string id, Func<string, AutomationStepKind> stepOf, Action<string> notice, CancellationToken cancel, string by = "you")
    {
        var item = AutomationStore.Read().Items.FirstOrDefault(i => i.Id == id) ?? throw new InvalidOperationException("This automation is no longer there.");
        return await RunAsync(item, by, stepOf, notice, cancel);
    }

    static async Task<AutomationOutcome> RunAsync(AutomationItem item, string by, Func<string, AutomationStepKind> stepOf, Action<string> notice, CancellationToken cancel)
    {
        var begun = DateTime.UtcNow;
        var failed = new List<string>();
        try
        {
            using var gate = await AutomationGate.EnterAsync(cancel);
            Save(new(begun, null, by, false, []));
            bool interrupted = false;
            try { await StepsAsync(item, [item.Id]); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { interrupted = true; }
            var outcome = new AutomationOutcome(begun, DateTime.UtcNow, by, interrupted, [.. failed]);
            Save(outcome);
            return outcome;

            async Task StepsAsync(AutomationItem of, HashSet<string> within)
            {
                AutomationRun context = new(item, by, notice, async (other, token) =>
                {
                    if (AutomationStore.Read().Items.FirstOrDefault(i => i.Id == other) is not { } next) return "The other automation is no longer there.";
                    if (!within.Add(other)) return $"\"{next.Name}\" is already part of this run.";
                    await StepsAsync(next, within);
                    within.Remove(other);
                    return null;
                });
                foreach (var step in of.Steps)
                {
                    cancel.ThrowIfCancellationRequested();
                    string name = step.Kind, why;
                    try
                    {
                        var kind = stepOf(step.Kind);
                        name = kind?.Name ?? step.Kind;
                        gate.Touch();
                        why = kind == null ? "this version of Pathweft does not know it" : await kind.RunAsync(step, context, cancel);
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
                    catch (Exception ex) { why = ex.Message; } // whatever a step meets, the next one still runs (AUTO-04)
                    finally { gate.Touch(); }
                    if (why != null) failed.Add($"{name}: {why}");
                }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return new(begun, DateTime.UtcNow, by, true, [.. failed]); } // before its turn came

        void Save(AutomationOutcome outcome)
        {
            try { AutomationRuns.Save(item.Id, outcome); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the list then shows an older run; the steps matter more
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        foreach (var source in sources) source.Dispose();
        try { Task.WaitAll([loop, run], TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
    }
}

/// The helper's side: one runner while automations are on, following automations.json.
internal static class AutomationHost
{
    static AutomationRunner runner;
    static Thermals.ThermalsSettingsWatcher watcher;
    static bool saidDamaged, wantedBefore;

    /// Whether the helper is needed: something is on and waits for an event.
    internal static bool Wanted
    {
        get
        {
            try { wantedBefore = Needs(AutomationStore.Read()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // just being written: as it was
            return wantedBefore;
        }
    }

    static bool Needs(AutomationStore.Contents c) => c.On && c.Items.Any(i => i.Enabled && !i.ByHand);

    internal static void Start()
    {
        bool signIn = MarkSession();
        watcher ??= new(Follow, Path.GetFileName(AutomationStore.FilePath));
        Microsoft.Win32.SystemEvents.PowerModeChanged += Sleeping;
        Follow();
        if (runner == null) return;
        _ = AutomationDevices.RefreshAsync(CancellationToken.None);
        // The sources need a moment before they can say what already applies (the laptop's mode, the network).
        if (signIn && runner is { } first) _ = Task.Delay(5000).ContinueWith(_ => { if (ReferenceEquals(runner, first)) first.SignedIn(); }, TaskScheduler.Default);
    }

    /// The running helper follows the file by itself; it only has to be started when it is needed now, or ended when nothing needs it.
    internal static async Task SettleHelperAsync()
    {
        if (Settings.Profile == null && (Wanted ? !Agent.IsReady : Agent.IsReady && !Agent.Wanted)) await Agent.ApplyAsync(Environment.ProcessPath);
    }

    static void Follow()
    {
        AutomationStore.Contents contents;
        string damaged;
        try { contents = AutomationStore.Read(out damaged); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; } // just being written: its next change comes here again
        if (damaged != null && !saidDamaged) { saidDamaged = true; Notice("The saved automations could not be read. A copy is kept as " + Path.GetFileName(damaged) + "."); }
        if (!Needs(contents)) { runner?.Dispose(); runner = null; return; }
        runner ??= new(AutomationEvents.CreateSources(), AutomationSteps.Of, Notice);
        runner.Use(contents);
    }

    /// True the first time in a Windows session, by a key that Windows drops at sign-out. The helper also starts when a setting needs it
    /// or after an update, which is no sign-in: whoever starts it then marks the session first (Agent.Enable).
    internal static bool MarkSession()
    {
        try
        {
            using var parent = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Agent.StateKey);
            using var seen = parent.OpenSubKey("AutomationsSignIn");
            if (seen != null) return false;
            using var made = parent.CreateSubKey("AutomationsSignIn", false, Microsoft.Win32.RegistryOptions.Volatile);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    internal static void Notice(string text)
    {
        // One notice, not two: the on-screen one takes the balloon's place while it is on.
        if (Notices.ScreenNotice.Wants("automations")) { Notices.ScreenNotice.Show("automations", "Automation", text); return; }
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => TrayLink.Notice("Automations", text, System.Windows.Forms.ToolTipIcon.Info));
    }

    static void Sleeping(object sender, Microsoft.Win32.PowerModeChangedEventArgs e) { if (e.Mode == Microsoft.Win32.PowerModes.Suspend) runner?.DropEventRun(); }

    internal static void Stop() { Microsoft.Win32.SystemEvents.PowerModeChanged -= Sleeping; watcher?.Dispose(); watcher = null; runner?.Dispose(); runner = null; }
}

internal static class AutomationText
{
    /// What Quick controls and the icons' menus offer; nothing while automations are off or their file cannot be read.
    internal static AutomationItem[] ForMenus()
    {
        try { return AutomationStore.Read() is { On: true } c ? [.. c.Items.Where(i => i.ByHand && i.InMenu)] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// Those lines in a menu of the notification area; a failure comes as a notice.
    internal static void AddTo(System.Windows.Forms.ContextMenuStrip menu)
    {
        foreach (var item in ForMenus())
            menu.Items.Add(item.Name, null, async (_, _) =>
            {
                try
                {
                    var run = await AutomationRunner.RunByHandAsync(item.Id, AutomationSteps.Of, AutomationHost.Notice, CancellationToken.None);
                    if (run.Failed.Length > 0) AutomationHost.Notice($"{item.Name}. {string.Join(" ", run.Failed)}");
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { AutomationHost.Notice(ex.Message); }
            });
    }

    /// What started a run, for the list: "Power adapter connected".
    internal static string OfSignal(AutomationSignal signal) => signal.Kind == AutomationRunner.SignIn ? "Sign-in" : AutomationEvents.Of(signal.Kind)?.Name ?? signal.Kind;

    internal static string OfEvents(AutomationItem item) => item.ByHand ? "By hand" : string.Join(item.All ? " and " : " or ", item.Events.Select(e => AutomationEvents.Of(e.Kind)?.Text(e) ?? $"unknown event ({e.Kind})"));

    /// What it does, with a program's whole command line: seen before an imported one is turned on (AUTO-09).
    internal static string OfSteps(AutomationItem item) => string.Join(", then ", item.Steps.Select(s => OfStep(s) + CommandLine(s)));
    internal static string CommandLine(AutomationPart step) => step.Kind == "program.run" ? $" ({step["file"]} {step["arguments"]})".Replace(" )", ")") : "";

    /// For agents: without a value that is private (AMB-63), and as before without a program's command line.
    internal static string Told(AutomationPart step) => step.Kind == "lights.set" && Ambient.AmbientControl.IsPrivate(step["name"]) ? $"{AutomationLights.LabelOf(step["name"])}: a value that is not told to agents" : OfStep(step);

    internal static string OfStep(AutomationPart step) => AutomationSteps.Of(step.Kind)?.Text(step) ?? $"Unknown step ({step.Kind})";
}
