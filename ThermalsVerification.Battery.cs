#if DEBUG
using System.Text.Json;
using System.Windows.Threading;
using FileExplorer.Battery;

namespace FileExplorer;

public partial class MainWindow
{
    sealed class FakeBatterySource : IBatterySource
    {
        internal RawBattery[] Batteries = [];
        internal DateTime? Since;
        internal LenovoBatteryBlock[] Blocks = [];
        internal ManualResetEventSlim Hang;

        public RawBattery[] ReadBatteries()
        {
            Hang?.Wait(TimeSpan.FromSeconds(5));
            return Batteries;
        }
        public DateTime? ReadOnBatterySince(bool sinceLastStartOnly) => Since;
        public Task<LenovoBatteryBlock[]> ReadLenovoBlocksAsync(CancellationToken cancel) => Task.FromResult(Blocks);
    }

    internal async Task VerifyBattery237Async(Action<bool, string> check)
    {
        var tracker = new BatteryTracker();
        var src = new FakeBatterySource();

        // LN-23: none
        var none = await tracker.TryReadAsync(src, false, TimeSpan.FromSeconds(1), CancellationToken.None);
        check(none != null && none.Batteries.Length == 0, "LN-23 no battery returns empty snapshot");

        // LN-23: one battery with unknown values
        src.Batteries = [new("bat0", 0, BatteryReader.UnknownCapacity, 50000, 0, BatteryReader.UnknownCapacity, BatteryReader.Discharging, 25000, BatteryReader.UnknownRate, BatteryReader.UnknownTime)];
        var unk = await tracker.TryReadAsync(src, false, TimeSpan.FromSeconds(1), CancellationToken.None);
        var b0 = unk?.Batteries.FirstOrDefault();
        check(b0 != null && b0.Percent == 50 && b0.DesignMwh == null && b0.CycleCount == null && b0.RateMw == null && b0.TimeLeftSec == null,
            "LN-23 unknown battery values become null");

        // LN-23: relative units omit watts and Wh
        src.Batteries = [new("bat-rel", BatteryReader.CapacityRelative, 100, 100, 0, 12, BatteryReader.Discharging, 80, -15, 3600)];
        var rel = await tracker.TryReadAsync(src, false, TimeSpan.FromSeconds(1), CancellationToken.None);
        var br = rel?.Batteries.FirstOrDefault();
        check(br != null && br.RelativeUnits && br.Percent == 80 && br.RateMw == null && br.DesignMwh == null && br.FullChargeMwh == null && br.RemainingMwh == null,
            "LN-23 relative units omit watts and Wh");

        // LN-23: two batteries, independent min/max, direction change resets min/max
        src.Batteries =
        [
            new("bat1", 0, 80000, 76000, 5000, 20, BatteryReader.Discharging, 60000, -12000, 7200),
            new("bat2", 0, 40000, 38000, 2000, 10, BatteryReader.Discharging, 30000, -5000, 7200),
        ];
        await tracker.TryReadAsync(src, false, TimeSpan.FromSeconds(1), CancellationToken.None);
        src.Batteries =
        [
            new("bat1", 0, 80000, 76000, 5000, 20, BatteryReader.Discharging, 59000, -20000, 7000),
            new("bat2", 0, 40000, 38000, 2000, 10, BatteryReader.Charging | BatteryReader.PowerOnLine, 30500, 15000, BatteryReader.UnknownTime),
        ];
        var two = await tracker.TryReadAsync(src, false, TimeSpan.FromSeconds(1), CancellationToken.None);
        check(two != null && two.Batteries.Length == 2
            && two.Batteries[0].MinRateMw == -12000 && two.Batteries[0].MaxRateMw == -20000
            && two.Batteries[1].MinRateMw == 15000 && two.Batteries[1].MaxRateMw == 15000,
            "LN-23 two batteries keep independent min/max and direction change resets them");

        // LN-23: hanging read is dropped, never queued
        using var gate = new ManualResetEventSlim(false);
        src.Hang = gate;
        var hung = await tracker.TryReadAsync(src, false, TimeSpan.FromMilliseconds(80), CancellationToken.None);
        var dropped = await tracker.TryReadAsync(src, false, TimeSpan.FromMilliseconds(80), CancellationToken.None);
        gate.Set();
        src.Hang = null;
        check(hung == null && dropped == null, "LN-23 hanging battery read times out and late read is dropped");

        // LN-23: on battery since log rule with both switch states
        var t0 = new DateTime(2026, 12, 23, 12, 0, 0);
        var events = new[]
        {
            (t0.AddMinutes(-5), false),
            (t0.AddMinutes(-20), false),
            (t0.AddMinutes(-40), true),
            (t0.AddMinutes(-60), false),
        };
        var lastStart = t0.AddMinutes(-10);
        var allTime = BatteryReader.ComputeOnBatterySince(events, false, lastStart);
        var sinceStart = BatteryReader.ComputeOnBatterySince(events, true, lastStart);
        check(allTime == t0.AddMinutes(-20) && sinceStart == lastStart,
            "LN-23 on battery since stops at adapter event and respects last-start switch");

        check(BatteryReader.ComputeOnBatterySince([(t0.AddMinutes(-20), false)], true, lastStart) == lastStart
            && BatteryReader.ComputeOnBatterySince([(t0.AddMinutes(-20), true)], true, lastStart) == null,
            "LN-23 a PC started on battery counts from the start; one started on the adapter counts nothing");

        // LN-23: service fake battery block parsing
        using var doc = JsonDocument.Parse("{\"batteries\":[{\"temperature_c\":32.5,\"manufactured\":\"2024-03-15\",\"first_used\":null}]}");
        var blocks = BatteryReader.ParseLenovoBlocks(doc.RootElement);
        check(blocks.Length == 1 && blocks[0].TemperatureC == 32.5 && blocks[0].Manufactured == "2024-03-15" && blocks[0].FirstUsed == null,
            "LN-23 service battery block parses temperature, dates and nulls");
    }

    /// <summary>LN-23 in the Performance strip itself: no battery, no card; a battery, the card and its page.</summary>
    async Task VerifyBatteryCard237Async(Action<bool, string> check)
    {
        async Task<bool> PolledUntil(Func<bool> done)
        {
            for (int i = 0; i < 40 && !done(); i++) { await performance.BatteryPollForVerification(); await Task.Delay(50); }
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            return done();
        }
        static string[] Texts(System.Windows.Controls.Panel body) => body.Children.OfType<System.Windows.Controls.Grid>()
            .Select(g => string.Join(": ", g.Children.OfType<System.Windows.Controls.TextBlock>().Select(t => t.Text))).ToArray();
        var src = new FakeBatterySource();
        performance.SetBatterySourceForVerification(src);
        try
        {
            check(await PolledUntil(() => performance.BatterySnapshotForVerification?.Batteries.Length == 0) && !performance.BatteryCardShownForVerification,
                "LN-23 a PC without a battery shows no Battery card");
            src.Batteries = [new("bat1", 0, 80000, 76000, 5000, 20, BatteryReader.Discharging, 57000, -12500, 7500)];
            src.Blocks = [new(32.5, "2024-03-15", "2024-04-02")];
            src.Since = DateTime.Now.AddMinutes(-75);
            check(await PolledUntil(() => performance.BatteryCardShownForVerification) && performance.BatteryCardForVerification == "75% | Discharging -12.50 W",
                "LN-23 a laptop's battery gets a card in Performance: " + performance.BatteryCardForVerification);
            performance.Select(PerformancePanel.Battery);
            // Lenovo's own part arrives after Windows' values and never delays them.
            await PolledUntil(() => Texts(performance.BatteryBodyForVerification).Contains("Temperature: 32.5 °C"));
            var rows = Texts(performance.BatteryBodyForVerification);
            check(performance.Selected == PerformancePanel.Battery && new[] { "Charge: 75%", "Time left: 2 h 5 min", "Temperature: 32.5 °C", "Health: 95.0%", "Cycle count: 20", "Manufactured: 2024-03-15", "First used: 2024-04-02" }.All(rows.Contains)
                && rows.Any(r => r.StartsWith("On battery since: ") && r.EndsWith("(1 h 15 min)")),
                "LN-23 the Battery page lists charge, time, temperature, health, cycles and dates: " + string.Join("; ", rows));
            CaptureNetwork("battery-page");
            src.Batteries = [];
            check(await PolledUntil(() => !performance.BatteryCardShownForVerification) && performance.Selected != PerformancePanel.Battery,
                "LN-23 a battery that is taken out closes its card and page");
        }
        finally { performance.SetBatterySourceForVerification(null); }
    }
}
#endif
