// TUNE-04, TUNE-05, TUNE-06 (docs/TUNING.md): when an overclock is written to the card, taken back and set again. Only Pathweft's helper writes.
// Ported from Lenovo Legion Toolkit GPUOverclockController.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using FileExplorer.Thermals;
using Microsoft.Win32;

namespace FileExplorer.Tuning;

/// The decisions, on one thread. Every write to the card is preceded by its trace in the store.
internal sealed class GraphicsTuneEngine(IGraphicsTuner tuner, IGraphicsTuneStore store, Func<DateTime> utcNow, Func<DateTime, bool> endedBadlySince, Func<string> otherProgram)
{
    internal static readonly TimeSpan TrialTime = TimeSpan.FromSeconds(30);
    internal const string AfterCrash = "Windows did not end properly while the card was overclocked. Overclocking was turned off.",
        Refused = "The driver did not take these values.", CardOff = "The graphics card is off.",
        NotPutBack = "The driver did not put the card's own values back. Restarting Windows does.";
    const int ResetTries = 5;

    bool? cardOn;
    bool started; // the crash rule has been looked at: nothing is set before
    bool waiting; // for the card to be on, or for another program to end
    int resets;

    internal void Start()
    {
        var s = store.Read();
        if (s.ActiveSinceUtcTicks > 0 && endedBadlySince(new DateTime(s.ActiveSinceUtcTicks, DateTimeKind.Utc)))
        {
            // The restart itself put the card back.
            store.Write(s with { Enabled = false, Trial = null, TrialEndsUtcTicks = 0, ActiveSinceUtcTicks = 0, Applied = null, Owed = false, Note = AfterCrash });
            started = true;
            return;
        }
        started = true;
        // A trial still in the file was cut off: the helper ended in the middle of it.
        if (s.Trial != null || s.Enabled) Settle(s with { Trial = null, TrialEndsUtcTicks = 0, Owed = true });
    }

    internal void Do(GraphicsTuneAsk ask)
    {
        if (!started) Start();
        switch (ask?.Command)
        {
            case "try" when ask.Tune != null: Try(ask.Tune); break;
            case "keep": Keep(); break;
            case "undo": EndTrial(); break;
            case "off": Settle(store.Read() with { Enabled = false, Trial = null, TrialEndsUtcTicks = 0, Owed = true, Note = null }); break;
        }
    }

    void Try(GraphicsTune tune)
    {
        var s = store.Read();
        tuner.Refresh();
        if ((otherProgram() is { } other ? other + " is running." : tuner.State != GraphicsTunerState.Ready ? CardOff : null) is { } why)
        {
            store.Write(s with { Note = why });
            return;
        }
        s = s with { Trial = tune, TrialEndsUtcTicks = (utcNow() + TrialTime).Ticks, ActiveSinceUtcTicks = utcNow().Ticks, Note = null };
        store.Write(s);
        if (tuner.Apply(tune)) store.Write(s with { Applied = tuner.Current, TrialEndsUtcTicks = (utcNow() + TrialTime).Ticks });
        else Settle(s with { Trial = null, TrialEndsUtcTicks = 0, Applied = tuner.Current, Owed = true, Note = Refused }); // a part of it may have been taken
    }

    void Keep()
    {
        var s = store.Read();
        if (s.Trial != null && utcNow().Ticks < s.TrialEndsUtcTicks) store.Write(s with { Enabled = true, Kept = s.Trial, Trial = null, TrialEndsUtcTicks = 0 });
    }

    internal void EndTrial()
    {
        if (!started) return;
        var s = store.Read();
        if (s.Trial != null) Settle(s with { Trial = null, TrialEndsUtcTicks = 0, Owed = true });
    }

    /// The card may have lost its values: after sleep, a driver restart, another graphics mode.
    internal void CardReturned()
    {
        if (!started) return; // Tick starts it
        var s = store.Read();
        if (s.Enabled && s.Trial == null) Settle(s with { Owed = true });
    }

    internal void Tick()
    {
        if (!started) { Start(); return; }
        var s = store.Read();
        if (s.Trial != null)
        {
            if (utcNow().Ticks >= s.TrialEndsUtcTicks) EndTrial();
            return;
        }
        if (s.Enabled)
        {
            bool on = tuner.CardIsOn; // asks without waking it
            if (on && cardOn == false) s = s with { Owed = true };
            cardOn = on;
        }
        if (s.Owed) Settle(s);
    }

    /// How long until Tick has something to look at; null while there is nothing.
    internal TimeSpan? NextTick()
    {
        if (!started) return TimeSpan.FromSeconds(5);
        var s = store.Read();
        return s.Trial != null ? TimeSpan.FromMilliseconds(500) : s.Owed ? TimeSpan.FromSeconds(waiting ? 15 : 5) : s.Enabled ? TimeSpan.FromSeconds(15) : null;
    }

    /// Brings the card to what is wanted, or leaves it owed until the card is on and nobody else writes to it.
    void Settle(GraphicsTuneState s)
    {
        // The cheap questions first: this is asked again every 15 s while it waits.
        waiting = !tuner.CardIsOn || s.Enabled && otherProgram() != null;
        if (!waiting)
        {
            tuner.Refresh();
            // Pathweft's own values are taken back also while another program runs; anybody else's are left alone.
            bool own = s.Applied != null && tuner.Current == s.Applied;
            waiting = tuner.State != GraphicsTunerState.Ready || !s.Enabled && !own && otherProgram() != null;
        }
        if (waiting)
        {
            Save(s);
            return;
        }
        if (s.Enabled)
        {
            s = s with { ActiveSinceUtcTicks = utcNow().Ticks };
            store.Write(s);
            bool taken = tuner.Apply(s.Kept ?? GraphicsTune.Zero);
            store.Write(s with { Applied = tuner.Current, Owed = false, Note = taken ? s.Note : Refused });
        }
        else
        {
            bool free = tuner.Reset();
            if (!free && ++resets < ResetTries) { Save(s); return; }
            resets = 0;
            store.Write(s with { Applied = null, Owed = false, ActiveSinceUtcTicks = 0, Note = free ? s.Note : NotPutBack });
        }
    }

    void Save(GraphicsTuneState s) { if (s != store.Read()) store.Write(s); } // a write reaches the disk
}

/// What the page shows of the card itself, read without waking it.
internal sealed record GraphicsTuneLive(GraphicsTunerState Card, GraphicsTuneRanges Ranges, GraphicsTune Current, string OtherProgram);

internal static class GraphicsTuneHost
{
    static readonly object Gate = new();
    static ManualResetEvent stop;
    static AutoResetEvent returned;
    static Thread worker;

    static string EventName => Agent.RequestEventName("GraphicsTune");

    /// The helper is needed while there is an overclock to look after or a request waits.
    internal static bool Wanted => GraphicsTuneSettings.Default.Read().NeedsHelper || GraphicsTuneSettings.Asked;

    internal static void Start()
    {
        lock (Gate)
        {
            if (worker != null) return;
            var end = stop = new ManualResetEvent(false);
            var back = returned = new AutoResetEvent(false);
            var asked = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
            SystemEvents.PowerModeChanged += OnPower;
            SystemEvents.DisplaySettingsChanged += OnDisplay;
            worker = new Thread(() => Run(end, asked, back)) { IsBackground = true, Name = "Graphics tuning" };
            worker.Start();
        }
    }

    internal static void Stop()
    {
        Thread ending;
        lock (Gate)
        {
            if (worker == null) return;
            SystemEvents.PowerModeChanged -= OnPower;
            SystemEvents.DisplaySettingsChanged -= OnDisplay;
            ending = worker;
            worker = null;
            stop.Set();
        }
        ending.Join(3000);
    }

    /// From any of Pathweft's processes: handed to the helper, which is started when it does not run.
    internal static async Task AskAsync(string command, GraphicsTune tune = null)
    {
        GraphicsTuneSettings.Ask(new(command, tune));
        if (EventWaitHandle.TryOpenExisting(EventName, out var signal)) using (signal) signal.Set();
        else
        {
            await Agent.ApplyAsync(Environment.ProcessPath);
            if (command is "try" or "keep") return;
            // The helper may have done this and ended before its sign-in entry was written.
            for (int i = 0; i < 50 && (GraphicsTuneSettings.Asked || GraphicsTuneSettings.Default.Read() is { Trial: not null } or { Owed: true }); i++) await Task.Delay(100);
            if (!Agent.Wanted) await Agent.ApplyAsync(Environment.ProcessPath);
        }
    }

    internal static Func<GraphicsTuneLive> Live = ReadLive;

    static GraphicsTuneLive ReadLive()
    {
        var tuner = new NvidiaTuner();
        tuner.Refresh();
        return new(tuner.State, tuner.Ranges, tuner.Current, tuner.State == GraphicsTunerState.Unsupported ? null : OtherProgram());
    }

    static void Run(ManualResetEvent end, EventWaitHandle asked, AutoResetEvent back)
    {
        var engine = new GraphicsTuneEngine(new NvidiaTuner(), GraphicsTuneSettings.Default, () => DateTime.UtcNow, EndedBadlySince, OtherProgram);
        WaitHandle[] all = [end, asked, back];
        try
        {
            bool busy = Wanted;
            Guarded(engine.Start);
            while (true)
            {
                if (GraphicsTuneSettings.TakeAsk() is { } ask) { busy = true; Guarded(() => engine.Do(ask)); }
                // Also when a trial went back by itself: a helper started only for it ends, with its sign-in entry.
                bool wanted = Wanted;
                if (busy && !wanted) Agent.RetireIfUnwanted();
                busy = wanted;
                TimeSpan wait = Timeout.InfiniteTimeSpan;
                Guarded(() => wait = engine.NextTick() ?? Timeout.InfiniteTimeSpan);
                int at = WaitHandle.WaitAny(all, wait);
                if (at == 0) break;
                if (at == 2) Guarded(engine.CardReturned);
                Guarded(engine.Tick);
            }
        }
        finally
        {
            Guarded(engine.EndTrial);
            foreach (var h in all) h.Dispose();
        }
    }

    static void Guarded(Action work)
    {
        try { work(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException) { Agent.Log("graphics tuning: " + ex.GetType().Name); }
    }

    static void OnPower(object sender, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) Returned(); }
    static void OnDisplay(object sender, EventArgs e) => Returned();
    static void Returned() { lock (Gate) if (worker != null) returned.Set(); }

    /// TUNE-05: Windows noted since then that it was not shut down (Kernel-Power 41, EventLog 6008).
    static bool EndedBadlySince(DateTime sinceUtc)
    {
        string since = sinceUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        string query = $"*[System[((Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or (Provider[@Name='EventLog'] and EventID=6008)) and TimeCreated[@SystemTime>='{since}']]]";
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, query));
            using var record = reader.ReadEvent();
            return record != null;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException) { return true; } // not known to be safe: it stays off
    }

    /// TUNE-06: a running program that sets the same values, or null.
    static string OtherProgram()
    {
        var toolkit = Process.GetProcessesByName("Lenovo Legion Toolkit");
        foreach (var p in toolkit) p.Dispose();
        if (toolkit.Length > 0) return "Lenovo Legion Toolkit";
        var pc = new WindowsLenovoPc();
        return new[] { "vantage", "legion_zone", "legion_space" }.Select(LenovoPrograms.Of).FirstOrDefault(p => pc.Running(p) > 0)?.Name;
    }
}
