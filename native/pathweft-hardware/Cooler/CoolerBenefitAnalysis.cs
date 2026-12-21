// Adapted from THRM internal/coolingbenefit/analysis.go (695dfb5), https://github.com/TIANLI0/THRM.
namespace Pathweft.Hardware.Cooler;

internal sealed record BenefitSensor(string Key, string Name, double Value);
internal sealed record BenefitSensorDelta(string Name, double Baseline, double Top, double Delta);
internal sealed record BenefitStep(int TargetRpm, int ActualRpm, double CpuTemp, double GpuTemp, double CpuPower,
    double GpuPower, double CpuFan, double GpuFan, int Samples, double TempRange, double PowerRange,
    bool Settled, bool Reached, BenefitSensor[] Sensors)
{
    public double Temperature => Math.Max(CpuTemp, GpuTemp);
    public double Power => CpuPower + GpuPower;
    public double LaptopFan => Math.Max(CpuFan, GpuFan);
}
internal sealed record BenefitAnalysis(string Regime, string[] Warnings, int BaselineRpm = 0, int TopRpm = 0,
    double TempDelta = 0, double PowerDelta = 0, double FanDelta = 0, double TempPer1000 = 0, double PowerPer1000 = 0,
    double FanPer1000 = 0, int KneeRpm = 0, int? WorthwhileRpm = null, BenefitSensorDelta[] SensorDeltas = null);
internal sealed record BenefitReport(DateTimeOffset Created, string Cooler, string Cpu, string Gpu, string Workload,
    BenefitStep[] Steps, BenefitAnalysis Analysis, NoisePoint[] Noise);

internal static class CoolerBenefitAnalysis
{
    public static double Round(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);

    public static BenefitAnalysis Analyze(IEnumerable<BenefitStep> steps, NoisePoint[] noise)
    {
        var ordered = steps.OrderBy(s => s.TargetRpm).ToArray();
        if (ordered.Length < 2) return new("Inconclusive", ["Too few valid steps"], SensorDeltas: []);
        List<string> warnings = [];
        if (ordered.Length < 3) warnings.Add("Too few valid steps");
        var first = ordered[0];
        var last = ordered[^1];
        double temp = Round(last.Temperature - first.Temperature), power = Round(last.Power - first.Power);
        double fan = Round(last.LaptopFan - first.LaptopFan);
        double scale = 1000d / (last.TargetRpm - first.TargetRpm);
        string regime = (temp <= -2, power >= 3) switch
        {
            (true, true) => "Mixed",
            (true, false) => "Power limited",
            (false, true) => "Thermal limited",
            _ => "Inconclusive",
        };
        var powers = ordered.Select(s => s.Power).Order().ToArray();
        double median = (powers[(powers.Length - 1) / 2] + powers[powers.Length / 2]) / 2;
        if (powers[^1] < 15) warnings.Add("Load too light");
        if (powers.Any(p => Math.Abs(p - median) > Math.Max(median, 15) * .25)) warnings.Add("Load unstable");
        if (ordered.Any(s => !s.Settled || s.TempRange > 3 || s.PowerRange > 15)) warnings.Add("At least one step did not settle");
        if (ordered.Any(s => !s.Reached || s.TargetRpm - s.ActualRpm > 250)) warnings.Add("At least one speed was unreachable");
        var baseline = first.Sensors.ToDictionary(s => s.Key);
        var sensors = last.Sensors.Where(s => s.Value > 0 && baseline.TryGetValue(s.Key, out var from) && from.Value > 0)
            .Select(s => new BenefitSensorDelta(s.Name, Round(baseline[s.Key].Value), Round(s.Value), Round(s.Value - baseline[s.Key].Value)))
            .OrderBy(s => s.Delta).ToArray();
        double Gain(BenefitStep step) => Math.Max(0, (first.Temperature - step.Temperature) / 2)
            + Math.Max(0, (step.Power - first.Power) / 3);
        int knee = last.TargetRpm;
        if (ordered.Length >= 3)
        {
            var slopes = ordered.Zip(ordered.Skip(1), (a, b) => (Gain(b) - Gain(a)) / (b.TargetRpm - a.TargetRpm)).ToArray();
            double best = slopes.Max();
            if (best <= 0) knee = first.TargetRpm;
            else for (int i = Array.IndexOf(slopes, best) + 1; i < slopes.Length; i++)
                if (slopes[i] < best * .35) { knee = ordered[i].TargetRpm; break; }
        }
        int? worthwhile = null;
        if (noise is { Length: >= 2 })
        {
            double best = 0, floor = NoiseAt(first.TargetRpm, noise);
            foreach (var step in ordered.Skip(1))
            {
                double value = Gain(step) / Math.Max(.5, NoiseAt(step.TargetRpm, noise) - floor);
                if (value > best) { best = value; worthwhile = step.TargetRpm; }
            }
        }
        return new(regime, warnings.ToArray(), first.TargetRpm, last.TargetRpm, temp, power, fan, Round(temp * scale),
            Round(power * scale), Round(fan * scale), knee, worthwhile, sensors);
    }

    internal static double NoiseAt(int rpm, NoisePoint[] points)
    {
        if (points.Length == 0) return 0;
        if (rpm <= points[0].Rpm) return points[0].Db;
        for (int i = 1; i < points.Length; i++)
        {
            var a = points[i - 1]; var b = points[i];
            if (rpm <= b.Rpm) return a.Db + (b.Db - a.Db) * (rpm - a.Rpm) / (b.Rpm - a.Rpm);
        }
        return points[^1].Db;
    }
}
