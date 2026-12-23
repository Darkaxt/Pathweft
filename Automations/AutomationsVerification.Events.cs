#if DEBUG
using System.Globalization;

namespace FileExplorer.Automations;

// AUTO-02 and AUTO-05 (docs/AUTOMATION.md): pure verification of event matching, battery crossings, time scheduling,
// ranges over midnight and daylight saving changes, idle thresholds, and game detection rules.
internal static partial class AutomationsVerification
{
    internal static void CheckEvents(Action<bool, string> check)
    {
        CheckCatalogue(check);
        CheckBatteryAndDevice(check);
        CheckWifiAndLaptop(check);
        CheckIdle(check);
        CheckTime(check);
        CheckGames(check);
    }

    static void CheckCatalogue(Action<bool, string> check)
    {
        var ids = AutomationEvents.Kinds.Select(k => k.Id).ToArray();
        check(ids.Distinct().Count() == ids.Length, "AUTO-02: event ids are unique");
        check(AutomationEvents.Of("power.adapter") != null && AutomationEvents.Of("time.sunset") != null, "AUTO-02: Of() resolves known events");
        check(AutomationEvents.Of("unknown.event") == null, "AUTO-02: Of() returns null for unknown id");

        using var s0 = new WindowEventSource();
        using var s1 = new ProcessEventSource();
        using var s2 = new WifiEventSource();
        using var s3 = new TimeEventSource();
        using var s4 = new IdleEventSource();
        using var s5 = new LaptopEventSource();
        var covered = new HashSet<string>(s0.Kinds.Concat(s1.Kinds).Concat(s2.Kinds).Concat(s3.Kinds).Concat(s4.Kinds).Concat(s5.Kinds));
        check(!covered.Contains("session.signin"), "AUTO-02: no source owns session.signin (runner raises it)");
        check(ids.Where(id => id != "session.signin").All(covered.Contains), "AUTO-02: every other event kind has a source");
    }

    static void CheckBatteryAndDevice(Action<bool, string> check)
    {
        check(!WindowEventSource.StateChanged(null, true), "AUTO-02: initial unknown state does not count as changed");
        check(!WindowEventSource.StateChanged(true, true), "AUTO-02: same state does not count as changed");
        check(WindowEventSource.StateChanged(true, false), "AUTO-02: known state flipping counts as changed");

        check(WindowEventSource.BatteryCrossedBelow(20, 21, 20), "AUTO-02: battery crossing down to 20% matches");
        check(!WindowEventSource.BatteryCrossedBelow(20, 19, 18), "AUTO-02: battery already below 20% does not re-trigger");
        check(WindowEventSource.BatteryCrossedAbove(80, 79, 80), "AUTO-02: battery crossing up to 80% matches");
        check(!WindowEventSource.BatteryCrossedAbove(80, 81, 82), "AUTO-02: battery already above 80% does not re-trigger");

        check(WindowEventSource.DeviceMatches("", @"USB\VID_1234\5678"), "AUTO-02: empty device filter matches any device");
        check(WindowEventSource.DeviceMatches(@"usb\vid_1234\5678", @"USB\VID_1234\5678"), "AUTO-02: device id matches case-insensitively");
        check(!WindowEventSource.DeviceMatches(@"USB\VID_1234\5678", @"USB\VID_9999\0001"), "AUTO-02: different device id does not match");
        check(WindowEventSource.ConvertDevicePathToInstanceId(@"\\?\USB#VID_1234&PID_0001#ABCDEF#{a5dcbf10-6530-11d2-901f-00c04fb951ed}") == @"USB\VID_1234&PID_0001\ABCDEF",
            "AUTO-02: device interface path converts to instance id");
    }

    static void CheckWifiAndLaptop(Action<bool, string> check)
    {
        check(WifiEventSource.SsidMatches([], "HomeNet"), "AUTO-02: empty Wi-Fi filter matches any network");
        check(WifiEventSource.SsidMatches([], ""), "AUTO-02: empty Wi-Fi filter matches even without a name");
        check(WifiEventSource.SsidMatches(["HomeNet", "Office"], "homenet"), "AUTO-02: named Wi-Fi network matches");
        check(!WifiEventSource.SsidMatches(["HomeNet"], "CoffeeShop"), "AUTO-02: unlisted Wi-Fi network does not match");

        using var laptop = new LaptopEventSource();
        var wantPerf = new AutomationPart("laptop.mode", new() { ["mode"] = "performance" });
        check(laptop.Matches(wantPerf, new("laptop.mode", new() { ["mode"] = "performance" })), "AUTO-02: laptop mode matches");
        check(!laptop.Matches(wantPerf, new("laptop.mode", new() { ["mode"] = "quiet" })), "AUTO-02: different laptop mode does not match");
    }

    static void CheckIdle(Action<bool, string> check)
    {
        var triggered = new HashSet<int>();
        int[] thresholds = [300_000]; // 5 min
        var (s1, d1) = IdleEventSource.Evaluate(60_000, thresholds, triggered, true);
        check(s1.Count == 0 && d1 == 240_000, "AUTO-02: idle timer aims at remaining threshold");

        var (s2, d2) = IdleEventSource.Evaluate(300_000, thresholds, triggered, true);
        check(s2.Count == 1 && s2[0].Kind == "idle" && d2 == IdleEventSource.MinCheckMs, "AUTO-02: idle fires once at threshold");

        var (s3, _) = IdleEventSource.Evaluate(360_000, thresholds, triggered, true);
        check(s3.Count == 0, "AUTO-02: staying idle does not fire again");

        var (s4, _) = IdleEventSource.Evaluate(1_000, thresholds, triggered, true);
        check(s4.Count == 1 && s4[0].Kind == "idle.active", "AUTO-02: input again fires idle.active");

        var seeded = new HashSet<int>();
        IdleEventSource.SeedTriggered(400_000, thresholds, seeded);
        var (s5, _) = IdleEventSource.Evaluate(405_000, thresholds, seeded, false);
        check(s5.Count == 0, "AUTO-02: already-idle threshold seeded at start does not fire on first tick");
    }

    static void CheckTime(Action<bool, string> check)
    {
        var tz = TimeZoneInfo.Utc;
        var atPart = new AutomationPart("time.at", new() { ["time"] = "09:30", ["days"] = "1|3|5" });
        var monMorning = new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero); // Monday
        var nextAt = TimeEventSource.NextOccurrence(atPart, monMorning, tz, (null, null));
        check(nextAt == new DateTimeOffset(2026, 12, 21, 9, 30, 0, TimeSpan.Zero), "AUTO-02: next time.at finds same-day match");

        // Range over midnight: 22:00 to 07:00 on Monday -> active Monday 23:00 and Tuesday 02:00, not Tuesday 23:00.
        var monOnly = new[] { DayOfWeek.Monday };
        check(TimeEventSource.InRange(new(22, 0), new(7, 0), monOnly, new DateTime(2026, 12, 21, 23, 0, 0)), "AUTO-02: midnight range holds before midnight");
        check(TimeEventSource.InRange(new(22, 0), new(7, 0), monOnly, new DateTime(2026, 12, 22, 2, 0, 0)), "AUTO-02: midnight range holds after midnight");
        check(!TimeEventSource.InRange(new(22, 0), new(7, 0), monOnly, new DateTime(2026, 12, 22, 23, 0, 0)), "AUTO-02: midnight range does not hold on unlisted day");

        // Daylight saving spring-forward transition (synthetic rule: 02:00 -> 03:00 on 2026-03-29).
        var dstRule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 29),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 25));
        var dstTz = TimeZoneInfo.CreateCustomTimeZone("TestDST", TimeSpan.FromHours(1), "TestDST", "TestSTD", "TestDST", [dstRule]);
        var gapPart = new AutomationPart("time.at", new() { ["time"] = "02:30" });
        var beforeGap = new DateTimeOffset(2026, 3, 29, 0, 30, 0, TimeSpan.Zero); // 01:30 local
        var nextDst = TimeEventSource.NextOccurrence(gapPart, beforeGap, dstTz, (null, null));
        check(nextDst != null && nextDst.Value > beforeGap, "AUTO-02: time.at across DST spring-forward gap resolves safely");

        var (sr, ss) = TimeEventSource.CalculateSunTimes(new DateOnly(2026, 6, 21), 51.5, 0.0, TimeSpan.FromHours(1));
        check(sr is { Hour: >= 4 and <= 5 } && ss is { Hour: >= 20 and <= 22 }, "AUTO-02: NOAA sunrise/sunset computes plausible summer times");

        // time.every caps at midnight (1440) so 00:00 is not skipped.
        var everyPart = new AutomationPart("time.every", new() { ["minutes"] = "40" });
        var late = new DateTimeOffset(2026, 12, 21, 23, 30, 0, TimeSpan.Zero);
        var nextEvery = TimeEventSource.NextOccurrence(everyPart, late, tz, (null, null));
        check(nextEvery == new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero), "AUTO-02: time.every caps at midnight 00:00");

        // Early timer tick within 2 seconds snaps to scheduled moment.
        var sched = new DateTimeOffset(2026, 12, 21, 9, 30, 0, TimeSpan.Zero);
        check(TimeEventSource.InTime(sched.AddMilliseconds(-50), sched) && TimeEventSource.InTime(sched.AddSeconds(20), sched), "AUTO-02: a tick a little early or late still counts");
        check(!TimeEventSource.InTime(sched.AddHours(8), sched) && !TimeEventSource.InTime(sched.AddSeconds(-5), sched), "AUTO-02: a tick that comes after a sleep starts nothing");
        check(nextDst != null && TimeEventSource.Occurs(gapPart, nextDst.Value, dstTz, (null, null)), "AUTO-02: a time in the hour the clock skips runs once, at the first valid minute");
        var half = new AutomationPart("time.every", new() { ["minutes"] = "30" });
        var secondHour = new DateTimeOffset(2026, 10, 25, 1, 10, 0, TimeSpan.Zero); // 02:10 for the second time
        check(TimeEventSource.NextOccurrence(half, secondHour, dstTz, (null, null)) is { } again && again > secondHour && again - secondHour <= TimeSpan.FromHours(1), "AUTO-02: every 30 minutes goes on in the hour that comes twice");
        check(TimeEventSource.Occurs(atPart, new DateTimeOffset(2026, 12, 21, 9, 30, 0, TimeSpan.Zero), tz, (null, null)) && !TimeEventSource.Occurs(atPart, new DateTimeOffset(2026, 12, 22, 9, 30, 0, TimeSpan.Zero), tz, (null, null)), "AUTO-02: a time matches on its own days only");
        check(WindowEventSource.IsBuiltIn(0x80000000) && WindowEventSource.IsBuiltIn(11) && WindowEventSource.IsBuiltIn(6) && !WindowEventSource.IsBuiltIn(5) && !WindowEventSource.IsBuiltIn(10), "AUTO-02: a laptop's own panel is no external display");
    }

    static void CheckGames(Action<bool, string> check)
    {
        var knownPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Games\SpaceGame\space.exe" };
        var knownNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "space" };
        var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "mycustomgame" };
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "notreallyagame" };

        check(ProcessEventSource.IsGame(new(100, "space", @"C:\Games\SpaceGame\space.exe"), knownPaths, knownNames, included, excluded),
            "AUTO-05: GameConfigStore game is detected");
        check(!ProcessEventSource.IsGame(new(100, "space", @"C:\Other\space.exe"), knownPaths, knownNames, included, excluded),
            "AUTO-05: known game name with a different readable path is not detected");
        check(ProcessEventSource.IsGame(new(100, "space", null), knownPaths, knownNames, included, excluded),
            "AUTO-05: known game name counts when path cannot be read");
        check(ProcessEventSource.IsGame(new(101, "mycustomgame", null), knownPaths, knownNames, included, excluded),
            "AUTO-05: user-included game is detected");
        check(ProcessEventSource.IsGame(new(102, "fullscreenapp", null, IsFullScreenGameMode: true), knownPaths, knownNames, included, excluded),
            "AUTO-05: full-screen Game Mode process is detected");
        check(!ProcessEventSource.IsGame(new(103, "chrome", null, IsFullScreenGameMode: true), knownPaths, knownNames, included, excluded),
            "AUTO-05: browser is excluded by default");
        check(!ProcessEventSource.IsGame(new(104, "steam", null, IsFullScreenGameMode: true), knownPaths, knownNames, included, excluded),
            "AUTO-05: launcher is excluded by default");
        check(!ProcessEventSource.IsGame(new(105, "notreallyagame", null, IsFullScreenGameMode: true), knownPaths, knownNames, included, excluded),
            "AUTO-05: user-excluded program is ignored");

        // Already running at start: seeded, no game.started emitted.
        var tracker = new ProcessEventSource.GameStateTracker();
        var t0 = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        check(tracker.Seed([10]) == null && tracker.IsRunning, "AUTO-05: already-running game at start marks running without emitting");

        // Two games, one ends -> still running.
        check(tracker.OnStarted(20, t0) == null && tracker.ActiveCount == 2, "AUTO-05: second game does not emit game.started again");
        check(tracker.OnStopped(10, t0.AddSeconds(10)) == null && tracker.IsRunning, "AUTO-05: stopping one of two games keeps running");

        // Last game stops, then restarts within 5 seconds -> still running, no game.stopped.
        check(tracker.OnStopped(20, t0.AddSeconds(20)) == null, "AUTO-05: last game stop enters 5-second grace");
        check(tracker.FlushGrace(t0.AddSeconds(23)) == null && tracker.IsRunning, "AUTO-05: within 5 seconds still counts as running");
        check(tracker.OnStarted(30, t0.AddSeconds(24)) == null && tracker.IsRunning, "AUTO-05: restart within 5 seconds cancels stop");
        check(tracker.FlushGrace(t0.AddSeconds(30)) == null && tracker.IsRunning, "AUTO-05: after restart grace does not fire");

        // Last game stops and stays stopped for 5 seconds -> game.stopped.
        tracker.OnStopped(30, t0.AddSeconds(40));
        check(tracker.FlushGrace(t0.AddSeconds(45)) == "game.stopped" && !tracker.IsRunning, "AUTO-05: last game stopped after 5 seconds emits game.stopped");
    }
}
#endif
