// TUNE-04, TUNE-05, TUNE-06 (docs/TUNING.md): fake-only verification checks for NVIDIA graphics overclocking.
#if DEBUG
namespace FileExplorer.Tuning;

internal static partial class TuningVerification
{
    internal sealed class FakeGraphicsTuner : IGraphicsTuner
    {
        internal readonly List<string> Calls = [];
        internal Action OnApply;
        internal GraphicsTunerState Now = GraphicsTunerState.Ready;
        internal bool Refuses, KeepsValues;
        internal int Reads;
        internal int Applied => Calls.Count(c => c.StartsWith("apply"));
        internal int Resets => Calls.Count(c => c == "reset");

        public GraphicsTunerState State => Now;
        public GraphicsTuneRanges Ranges { get; } = new(new(-200, 200), new(-500, 1000), new(700, 1100));
        public GraphicsTune Current { get; internal set; } = GraphicsTune.Zero;
        public bool CardIsOn => Now == GraphicsTunerState.Ready;
        public void Refresh() => Reads++;

        public bool Apply(GraphicsTune tune)
        {
            if (Now != GraphicsTunerState.Ready) throw new InvalidOperationException("written while the card is off");
            OnApply?.Invoke();
            Calls.Add("apply " + tune.CoreMhz);
            if (Refuses) return false;
            Current = tune;
            return true;
        }

        public bool Reset()
        {
            if (Now != GraphicsTunerState.Ready) throw new InvalidOperationException("written while the card is off");
            Calls.Add("reset");
            if (KeepsValues) return false;
            Current = GraphicsTune.Zero;
            return true;
        }
    }

    internal sealed class FakeTuneStore : IGraphicsTuneStore
    {
        internal GraphicsTuneState Data = new();
        public GraphicsTuneState Read() => Data;
        internal int Writes;
        internal bool Fails;
        public void Write(GraphicsTuneState state)
        {
            if (Fails) throw new System.IO.IOException("no room");
            Writes++; Data = state;
        }
    }

    /// A PC with a pretend card and clock.
    internal sealed class Bench
    {
        internal readonly FakeGraphicsTuner Card = new();
        internal readonly FakeTuneStore Store = new();
        internal DateTime Now = new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        internal bool EndedBadly;
        internal string Other;
        internal GraphicsTuneEngine Engine;

        internal Bench(GraphicsTuneState state = null) { if (state != null) Store.Data = state; Restart(); }
        internal void Restart() => Engine = new(Card, Store, () => Now, _ => EndedBadly, () => Other);
        internal void Do(string command, GraphicsTune tune = null) => Engine.Do(new(command, tune));
        internal void Pass(int seconds) { Now = Now.AddSeconds(seconds); Engine.Tick(); }
        internal GraphicsTuneState State => Store.Data;
    }

    static readonly GraphicsTune Tried = new(100, 200, 0, 900), KeptTune = new(80, 150, 900, 0);

    internal static void RunGraphics(Action<bool, string> check)
    {
        CheckStructSizes(check);
        CheckCurveMath(check);
        CheckTrial(check);
        CheckKept(check);
        CheckOtherProgram(check);
    }

    static void CheckStructSizes(Action<bool, string> check)
    {
        foreach (var (name, actual, expected) in NvapiTuning.CheckStructSizes())
            check(actual == expected, $"TUNE-04 struct size {name}: {actual} == {expected}");
    }

    static void CheckCurveMath(Action<bool, string> check)
    {
        // Made-up 6-point curve: indices 0..3 graphics, 4..5 memory.
        var points = new[]
        {
            new CurvePoint(1500_000, 750_000),
            new CurvePoint(1700_000, 850_000),
            new CurvePoint(1900_000, 950_000),
            new CurvePoint(2100_000, 1050_000),
            new CurvePoint(0, 0),
            new CurvePoint(0, 0),
        };
        var deltas = new[]
        {
            new CurveDelta(0, 0),
            new CurveDelta(0, 0),
            new CurveDelta(0, 0),
            new CurveDelta(0, 0),
            new CurveDelta(0, 0),
            new CurveDelta(0, 0),
        };
        var gr = new CurveRange(0, 3, -500_000, 200_000);
        var mr = new CurveRange(4, 5, -500_000, 1000_000);

        // Offset + limit at 850 mV (index 1, stock 1700 MHz -> target 1800 MHz): points 2 and 3 flatten.
        var limitPlan = GraphicsCurveMath.BuildCurveDeltas(points, deltas, gr, mr, 2, 100_000, 200_000, 200_000, 850, 0);
        check(limitPlan.Valid && limitPlan.AnchorIndex == 1 && !limitPlan.LockRequested, "TUNE-04 curve limit anchor");
        check(limitPlan.DeltasKhz[0] == 100_000 && limitPlan.DeltasKhz[1] == 100_000 && limitPlan.DeltasKhz[2] == -100_000 && limitPlan.DeltasKhz[3] == -300_000, "TUNE-04 curve limit flattening");
        check(limitPlan.DeltasKhz[4] == 200_000 && limitPlan.DeltasKhz[5] == 200_000, "TUNE-04 curve memory offset");

        // Fixed voltage at 950 mV (index 2): lock requested at 950_000 uV.
        var fixedPlan = GraphicsCurveMath.BuildCurveDeltas(points, deltas, gr, mr, 2, 50_000, 0, 200_000, 0, 950);
        check(fixedPlan.LockRequested && fixedPlan.LockVoltageMicroV == 950_000, "TUNE-04 curve fixed voltage lock");

        // Point that cannot be set (all PointMode != 0): OffsetsApplied is false.
        var lockedDeltas = deltas.Select(d => new CurveDelta(1, d.DeltaKhz)).ToArray();
        var blockedPlan = GraphicsCurveMath.BuildCurveDeltas(points, lockedDeltas, gr, mr, 2, 50_000, 0, 200_000, 0, 0);
        check(!blockedPlan.OffsetsApplied, "TUNE-04 curve non-settable point rejected");

        // Multiplier 2 when structVersion == 1 and graphicsRange.MaxKhz == 2 * maxCoreDeltaKhz.
        var gr2x = new CurveRange(0, 3, -500_000, 400_000);
        var mult2Plan = GraphicsCurveMath.BuildCurveDeltas(points, deltas, gr2x, mr, 1, 50_000, 0, 200_000, 0, 0);
        check(mult2Plan.DeltasKhz[0] == 100_000, "TUNE-04 curve multiplier 2");

        // Missing voltage range -> null (no fallback).
        var emptyPoints = new[] { new CurvePoint(0, 0), new CurvePoint(0, 0) };
        check(GraphicsCurveMath.ReadVoltageRangeMv(emptyPoints, new CurveRange(0, 1, 0, 0)) == null, "TUNE-04 missing voltage range is null");
    }

    static void CheckTrial(Action<bool, string> check)
    {
        var pc = new Bench();
        bool traced = false;
        pc.Card.OnApply = () => traced = pc.State.ActiveSinceUtcTicks > 0 && pc.State.Trial == Tried;
        pc.Do("try", Tried);
        check(traced && pc.Card.Current == Tried && pc.State is { Enabled: false, Kept: null, NeedsHelper: true }, "TUNE-04 a try is on disk before it reaches the card, and is not kept by itself");
        pc.Pass(29);
        bool still = pc.Card.Current == Tried;
        pc.Pass(2);
        check(still && pc.Card.Current.IsZero && pc.State is { Trial: null, NeedsHelper: false, ActiveSinceUtcTicks: 0 }, "TUNE-04 without Keep it goes back after 30 seconds, without any window");
        pc.Do("keep");
        check(!pc.State.Enabled, "TUNE-04 Keep after the time is over keeps nothing");

        // The helper ends in the middle of a trial; the next one finds it.
        pc.Do("try", Tried);
        pc.Restart(); pc.Engine.Start();
        check(pc.Card.Current.IsZero && pc.State is { Trial: null, NeedsHelper: false }, "TUNE-04 a trial that was cut off goes back when the helper starts again");

        // Undo and the end of a trial go back to what was kept before, not to nothing.
        pc.Do("try", KeptTune); pc.Do("keep"); pc.Do("try", Tried);
        bool second = pc.Card.Current == Tried;
        pc.Do("undo");
        check(second && pc.Card.Current == KeptTune && pc.State is { Enabled: true, Trial: null } && pc.State.Kept == KeptTune, "TUNE-04 Undo of another try goes back to the values that were kept");

        // The card goes to sleep during a trial.
        var asleep = new Bench();
        asleep.Do("try", Tried);
        asleep.Card.Now = GraphicsTunerState.Asleep;
        asleep.Pass(31);
        bool owed = asleep.State is { Trial: null, Owed: true, NeedsHelper: true } && asleep.Engine.NextTick() != null;
        asleep.Card.Now = GraphicsTunerState.Ready;
        asleep.Pass(5);
        check(owed && asleep.Card.Current.IsZero && !asleep.State.NeedsHelper, "TUNE-04 a card asleep at the end of a trial is not woken and goes back once it is on");

        var refused = new Bench();
        refused.Card.Refuses = true;
        refused.Do("try", Tried);
        check(refused.State is { Trial: null, NeedsHelper: false, Note: GraphicsTuneEngine.Refused } && refused.Card.Resets == 1, "TUNE-04 values the driver refuses are said and what it took of them goes back");

        var off = new Bench();
        off.Card.Now = GraphicsTunerState.Off;
        off.Do("try", Tried);
        check(off.Card.Calls.Count == 0 && off.State.Note == GraphicsTuneEngine.CardOff, "TUNE-04 a card that is off is not written to");
    }

    static void CheckKept(Action<bool, string> check)
    {
        var kept = new GraphicsTuneState(Enabled: true, Kept: KeptTune);
        var pc = new Bench(kept);
        pc.Engine.Start();
        check(pc.Card.Current == KeptTune && pc.State.ActiveSinceUtcTicks > 0, "TUNE-05 the kept values are set at sign-in");
        pc.Card.Current = GraphicsTune.Zero; pc.Engine.CardReturned();
        bool back = pc.Card.Current == KeptTune;
        pc.Pass(15);
        pc.Card.Now = GraphicsTunerState.Asleep; pc.Pass(15); pc.Card.Current = GraphicsTune.Zero;
        pc.Card.Now = GraphicsTunerState.Ready; pc.Pass(15);
        int writes = pc.Card.Applied;
        pc.Pass(15);
        check(back && pc.Card.Current == KeptTune && pc.Card.Applied == writes, "TUNE-05 and again when the card returns, once");
        pc.Do("off");
        check(pc.Card.Current.IsZero && pc.State is { Enabled: false, NeedsHelper: false } && pc.State.Kept == KeptTune, "TUNE-05 Off puts the card back and remembers the values for the next time");

        // A frozen PC: after a kept overclock, and after a first try, which has nothing kept.
        var crashed = new Bench(kept with { ActiveSinceUtcTicks = 1 }) { EndedBadly = true };
        crashed.Engine.Start();
        var tried = new Bench(new(Trial: Tried, TrialEndsUtcTicks: 5, ActiveSinceUtcTicks: 1)) { EndedBadly = true };
        tried.Engine.Start();
        check(crashed.Card.Calls.Count == 0 && crashed.State is { Enabled: false, Note: GraphicsTuneEngine.AfterCrash, NeedsHelper: false }
            && tried.Card.Calls.Count == 0 && tried.State is { Trial: null, Note: GraphicsTuneEngine.AfterCrash, NeedsHelper: false }, "TUNE-05 after a start that followed a crash it stays off and says why, also when the crash was in a first try");

        var late = new Bench(kept);
        late.Card.Now = GraphicsTunerState.Asleep;
        late.Engine.Start();
        bool waits = late.Card.Calls.Count == 0 && late.State.Owed;
        late.Card.Now = GraphicsTunerState.Ready; late.Pass(5);
        check(waits && late.Card.Current == KeptTune, "TUNE-05 a card asleep at sign-in gets the kept values when it is on");

        // Waiting costs one question to the card every 15 s: no reading of its values, nothing written to the disk.
        foreach (bool other in new[] { false, true })
        {
            var idle = new Bench(kept) { Other = other ? "Lenovo Vantage" : null };
            if (!other) idle.Card.Now = GraphicsTunerState.Asleep;
            idle.Engine.Start();
            int saved = idle.Store.Writes, reads = idle.Card.Reads;
            for (int i = 0; i < 20; i++) { idle.Pass(15); idle.Engine.CardReturned(); }
            check(idle.State.Owed && idle.Store.Writes == saved && idle.Card.Reads == reads && idle.Engine.NextTick() == TimeSpan.FromSeconds(15), "TUNE-05 while it waits nothing is written and the card is left in peace, " + (other ? "another program running" : "card asleep"));
        }

        var stuck = new Bench(kept);
        stuck.Engine.Start(); stuck.Card.KeepsValues = true; stuck.Do("off");
        for (int i = 0; i < 10; i++) stuck.Pass(5);
        check(stuck.Card.Resets == 5 && stuck.State is { NeedsHelper: false, Note: GraphicsTuneEngine.NotPutBack }, "TUNE-05 a driver that does not put the card back is asked five times, then it is said");

        // The crash rule comes before anything else, also when its note could not be written at first.
        var full = new Bench(kept with { ActiveSinceUtcTicks = 1 }) { EndedBadly = true };
        full.Store.Fails = true;
        try { full.Engine.Start(); } catch (System.IO.IOException) { }
        full.Store.Fails = false;
        full.Engine.CardReturned();
        bool untouched = full.Card.Calls.Count == 0 && full.Engine.NextTick() != null;
        full.Pass(5);
        check(untouched && full.Card.Calls.Count == 0 && full.State is { Enabled: false, Note: GraphicsTuneEngine.AfterCrash }, "TUNE-05 after a crash nothing is set before the rule was carried out");

        var asked = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        check(new GraphicsTuneAsk("try", Tried, asked.Ticks).TooLate(asked.AddMinutes(2)) && !new GraphicsTuneAsk("try", Tried, asked.Ticks).TooLate(asked.AddSeconds(5))
            && !new GraphicsTuneAsk("off", null, asked.Ticks).TooLate(asked.AddDays(1)), "TUNE-04 a try left behind is not carried out later; taking values back is");
    }

    static void CheckOtherProgram(Action<bool, string> check)
    {
        var pc = new Bench(new(Enabled: true, Kept: KeptTune)) { Other = "Lenovo Vantage" };
        pc.Engine.Start();
        pc.Do("try", Tried);
        check(pc.Card.Calls.Count == 0 && pc.State.Note == "Lenovo Vantage is running.", "TUNE-06 while another program sets the same values it is named and nothing is written");
        pc.Other = null; pc.Pass(5);
        bool own = pc.Card.Current == KeptTune;
        pc.Other = "Lenovo Vantage"; pc.Do("off");
        check(own && pc.Card.Current.IsZero, "TUNE-06 Pathweft's own values can still be taken back");
        pc.Other = null; pc.Do("try", Tried); pc.Other = "Lenovo Vantage"; pc.Card.Current = KeptTune; pc.Pass(31);
        check(pc.Card.Current == KeptTune && pc.State.Owed, "TUNE-06 what the other program has set since is left alone");
    }
}
#endif
