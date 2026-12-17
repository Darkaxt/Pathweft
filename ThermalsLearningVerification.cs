#if DEBUG
using Pathweft.Hardware.Cooler;

namespace FileExplorer;

// THERM-40: synthetic checks for THRM commit 695dfb5 ("learning follows the cooler's thermal inertia"):
// ThermalResponse time constants and hot bypass, SteadyObserver continuous window and transition rejection,
// efficiency regression, 1000 RPM floor and 0 RPM stop points, quiet-offset fade near target, curve-edit
// offset remapping, and a delayed-cooling closed loop. No device or service is touched.
public partial class MainWindow
{
    internal static void VerifyThermalsLearning40(Action<bool, string> check)
    {
        static int[][] DefaultCurve() =>
        [
            [30, 1000], [35, 1200], [40, 1400], [45, 1600], [50, 1800], [55, 2000], [60, 2300], [65, 2600], [70, 2900],
            [75, 3200], [80, 3500], [85, 3800], [90, 4000], [95, 4000], [100, 4000], [105, 4000], [110, 4000],
        ];
        static CoolerTuning DefaultTuning() => new() { Learning = true, TargetTemp = 68, Hysteresis = 2, LearnWindow = 8, LearnDelay = 3, LearnRate = 3, MaxOffset = 300, MinChange = 50, RampUp = 220, RampDown = 160 };

        // 1. ThermalResponse: time constants (heating fast, cooling slow, jitter ignored, hot bypass, gap reset).
        {
            var resp = new ThermalResponse();
            var cfg = DefaultTuning();
            var t0 = DateTimeOffset.FromUnixTimeSeconds(1000);
            int jitterMax = 0, jitterMin = 999;
            for (int i = 0; i < 60; i++)
            {
                int v = resp.Filter(t0.AddSeconds(2 * i), 68 + i % 2, 68 + i % 2, 40, 0, cfg);
                if (v > jitterMax) jitterMax = v;
                if (v < jitterMin) jitterMin = v;
            }
            bool jitterHeld = jitterMin == 68 && jitterMax == 68;
            int heated = 0;
            for (int i = 0; i < 6; i++) heated = resp.Filter(t0.AddSeconds(120 + 2 * i), 75, 75, 40, 0, cfg);
            int cooled = 0;
            for (int i = 0; i < 4; i++) cooled = resp.Filter(t0.AddSeconds(132 + 2 * i), 55, 55, 40, 0, cfg);
            int bypassed = resp.Filter(t0.AddSeconds(140), 55, 92, 40, 0, cfg);
            int afterGap = resp.Filter(t0.AddHours(1), 46, 46, 40, 0, cfg);
            check(jitterHeld && heated >= 74 && cooled > 60 && bypassed == 92 && afterGap == 46,
                $"THERM-40 ThermalResponse filters jitter, heats fast ({heated}), cools slowly ({cooled}), bypasses overheat ({bypassed}) and resets after gap ({afterGap})");
        }

        // 2. SteadyObserver: requires real-time continuous samples across 1 s, 2 s and 4 s periods; rejects transitions.
        {
            var curve = DefaultCurve();
            var cfg = DefaultTuning();
            cfg.LearnWindow = 3;
            cfg.LearnDelay = 1;
            var start = DateTimeOffset.FromUnixTimeSeconds(1000);
            bool periodsOk = true;
            foreach (int interval in new[] { 1, 2, 4 })
            {
                var o = new SteadyObserver(curve.Length);
                for (int dt = 0; dt <= 36; dt += interval)
                {
                    var r = o.Observe(new ThermalSample(start.AddSeconds(dt), 62 + (dt / interval) % 2, 2500, 2500), curve, cfg);
                    if (r.Ready != (dt == 36) || r.HaveEfficiency) periodsOk = false;
                }
            }
            bool transitionsRejected = true;
            var fullCfg = DefaultTuning();
            Action<ThermalSample[], int>[] disturbances =
            [
                (arr, i) => { if (i == 12) arr[i] = arr[i] with { Rpm = 0 }; },
                (arr, i) => { arr[i] = arr[i] with { Rpm = arr[i].Rpm - 200 }; },
                (arr, i) => { if (i == 12) arr[i] = arr[i] with { TargetRpm = arr[i].TargetRpm + 300, Rpm = arr[i].Rpm + 300 }; },
                (arr, i) => { if (i >= 12) arr[i] = arr[i] with { At = arr[i].At.AddHours(1) }; },
                (arr, i) => { if (i >= 12) arr[i] = arr[i] with { CpuPower = arr[i].CpuPower - 25, GpuPower = arr[i].GpuPower + 25 }; },
                (arr, i) => { if (i >= 12) arr[i] = arr[i] with { CpuFanRpm = arr[i].CpuFanRpm + 850 }; },
                (arr, i) => { arr[i] = arr[i] with { Temp = arr[i].Temp + i / 8 }; },
            ];
            foreach (var disturb in disturbances)
            {
                var o = new SteadyObserver(curve.Length);
                var samples = new ThermalSample[20];
                for (int i = 0; i < 20; i++)
                {
                    samples[i] = new ThermalSample(start.AddSeconds(2 * i), 70, 3000, 3000, 50, 80, 2500, 0);
                    disturb(samples, i);
                    if (o.Observe(samples[i], curve, fullCfg).Ready) transitionsRejected = false;
                }
            }
            check(periodsOk && transitionsRejected,
                $"THERM-40 SteadyObserver requires continuous settled windows (periodsOk={periodsOk}) and rejects transitions/drifts (rejected={transitionsRejected})");
        }

        // 3. Efficiency regression requires comparable loads and measurable cooling (returns false when out of [EffFloor, EffCeil]).
        {
            var t0 = DateTimeOffset.FromUnixTimeSeconds(100);
            var first = new ThermalSample(t0, 70, 2000, 2000, 40, 80, 0, 2400);
            var oGood = new SteadyObserver(1);
            oGood.RecordEquilibrium(0, first);
            oGood.RecordEquilibrium(0, first with { At = t0.AddMinutes(1), Rpm = 2400, Temp = 68 });
            var (effGood, okGood) = oGood.LocalEfficiency(0);
            var oFlat = new SteadyObserver(1);
            oFlat.RecordEquilibrium(0, first);
            oFlat.RecordEquilibrium(0, first with { At = t0.AddMinutes(1), Rpm = 2400, Temp = 70 });
            var (_, okFlat) = oFlat.LocalEfficiency(0);
            var oShift = new SteadyObserver(1);
            oShift.RecordEquilibrium(0, first);
            oShift.RecordEquilibrium(0, first with { At = t0.AddMinutes(1), Rpm = 2400, Temp = 68, CpuPower = 55, GpuPower = 65 });
            var (_, okShift) = oShift.LocalEfficiency(0);
            check(okGood && Math.Abs(effGood - 0.005) < 1e-6 && !okFlat && !okShift,
                $"THERM-40 efficiency regression accepts comparable cooling ({effGood:0.0000}, ok={okGood}) and rejects flat ({okFlat}) or shifted loads ({okShift})");
        }

        // 4. 1000 RPM floor, 0 RPM stop points, and quiet-offset fade near target ceiling.
        {
            int[][] curve = [[30, 0], [40, 800], [50, 1100], [60, 1800], [70, 2400], [80, 3500]];
            int[] offsets = [200, -300, -300, -300, -300, -300];
            var cfg = DefaultTuning();
            var expected = new (int Temp, int Rpm)[] { (30, 0), (40, 800), (50, 1000), (60, 1500), (65, 1920), (68, 2280), (70, 2400), (80, 3500) };
            bool matches = expected.All(e => SteadyObserver.Target(e.Temp, curve, offsets, cfg) == e.Rpm);
            bool monotonic = true;
            for (int temp = 31; temp <= 90; temp++)
                if (SteadyObserver.Target(temp, curve, offsets, cfg) < SteadyObserver.Target(temp - 1, curve, offsets, cfg)) monotonic = false;
            check(matches && monotonic,
                $"THERM-40 Target preserves 0 RPM stop, 1000 RPM learning floor, and fades quiet offsets near target (matches={matches}, monotonic={monotonic})");
        }

        // 5. Curve edit keeps learned offsets for unchanged (temp, rpm) points only.
        {
            var before = DefaultCurve();
            var offsets = new int[before.Length];
            offsets[4] = -80; // [50, 1800]
            offsets[5] = -70; // [55, 2000]
            var after = before.Where((_, i) => i != 1).Select(p => (int[])p.Clone()).ToArray();
            after[3][1] += 50; // [50, 1850] changed RPM
            int[] remapped = SteadyObserver.RemapCurveOffsets(before, after, offsets);
            check(remapped.Length == after.Length && remapped[3] == 0 && remapped[4] == -70 && remapped[5] == 0,
                $"THERM-40 curve edit keeps offsets only for unchanged points (idx3={remapped[3]}, idx4={remapped[4]}, idx5={remapped[5]})");
        }

        // 6. Delayed-cooling closed loop converges without oscillation or invalid RPM jumps.
        {
            var curve = DefaultCurve();
            var cfg = DefaultTuning();
            var offsets = new int[curve.Length];
            var resp = new ThermalResponse();
            var obs = new SteadyObserver(curve.Length);
            double temperature = 55.0, rpm = 2000.0;
            int lastTarget = 2000;
            bool rampOk = true, idleQuiet = false, heatBoost = false, idleAgainQuiet = false;
            var t0 = DateTimeOffset.FromUnixTimeSeconds(1000);
            for (int i = 0; i < 1200; i++)
            {
                var now = t0.AddSeconds(2 * i);
                double power = i is >= 400 and < 800 ? 105.0 : 25.0;
                double eq = i is >= 400 and < 800 ? 76.0 : 55.0;
                rpm += (lastTarget - rpm) * (1.0 - Math.Exp(-2.0 / 3.0));
                temperature += (eq - 0.004 * (rpm - 2000.0) - temperature) * (1.0 - Math.Exp(-2.0 / 40.0));
                int rawTemp = (int)Math.Round(temperature, MidpointRounding.AwayFromZero);
                int measuredRpm = (int)Math.Round(rpm / 100.0, MidpointRounding.AwayFromZero) * 100;
                int prev = lastTarget;
                int control = resp.Filter(now, rawTemp, rawTemp, power, 0, cfg);
                int target = SteadyObserver.Target(control, curve, offsets, cfg);
                if (target > prev) target = Math.Min(prev + cfg.RampUp, target);
                else if (target < prev) target = Math.Max(prev - cfg.RampDown, target);
                target = Math.Clamp(target, 1000, 4000);
                if (Math.Abs(target - prev) >= cfg.MinChange) lastTarget = target;
                if (target - prev > cfg.RampUp || prev - target > cfg.RampDown || target < 1000 || target > 4000) rampOk = false;
                if (prev == lastTarget)
                {
                    var steady = obs.Observe(new ThermalSample(now, rawTemp, measuredRpm, prev, power, 0), curve, cfg);
                    if (steady.Ready && SteadyObserver.Learn(steady, curve, offsets, cfg) is int[] next) offsets = next;
                }
                else obs.Reset();
                if (i == 399) idleQuiet = target < 2000 && offsets[5] < 0;
                if (i == 799) heatBoost = target > 2900 && offsets[8] > 0;
                if (i == 1199) idleAgainQuiet = target < 2000 && offsets[5] < 0;
            }
            check(rampOk && idleQuiet && heatBoost && idleAgainQuiet,
                $"THERM-40 delayed-cooling closed loop converges smoothly (rampOk={rampOk}, idleQuiet={idleQuiet}, heatBoost={heatBoost}, idleAgainQuiet={idleAgainQuiet})");
        }
    }
}
#endif
