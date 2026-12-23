// Adapted from THRM frontend/src/app/lib/cooling-benefit.ts (695dfb5), https://github.com/TIANLI0/THRM.
namespace Pathweft.Hardware.Cooler;

internal sealed record BenefitFrame(double? CpuTemp, double? GpuTemp, double? CpuPower, double? GpuPower,
    int CpuFan, int GpuFan, BenefitSensor[] Sensors)
{
    public double Hot => Math.Max(CpuTemp ?? 0, GpuTemp ?? 0);
    public double Power => (CpuPower ?? 0) + (GpuPower ?? 0);
    public bool HasPower => CpuPower.HasValue || GpuPower.HasValue;
}

// Driven on the cooler's control lane; no wait blocks pipe requests or lifecycle notices.
internal sealed class CoolerBenefitRun(Func<long> milliseconds, Func<BenefitFrame> sensors, Func<int> rpm, Action<int> setRpm)
{
    private static readonly int[] Speeds = [1000, 1600, 2200, 2800, 3400, 4000];
    private readonly Queue<double> settle = new();
    private readonly List<(BenefitFrame Frame, int Rpm)> samples = new();
    private int index, lastRpm, hits, stalls, polls;
    private bool settled, reached;
    private long began, next;
    public string Phase { get; private set; }
    public int Target => Speeds[index];
    public int Actual => lastRpm;
    public int Step => index + 1;
    public long ElapsedMs => milliseconds() - began;
    public List<BenefitStep> Steps { get; } = [];

    public static string LoadError(BenefitFrame frame) => frame == null || !frame.HasPower
        ? "CPU and GPU power are not readable yet." : frame.Power < 20 ? "Start a steady workload drawing at least 20 W." : null;

    public void Start() => StartStep();

    private void StartStep()
    {
        setRpm(Target);
        hits = stalls = lastRpm = polls = 0;
        reached = settled = false;
        settle.Clear();
        samples.Clear();
        Enter("spinning", 700);
    }

    private void Enter(string phase, int interval)
    {
        Phase = phase;
        began = milliseconds();
        next = began + interval;
    }

    // Returns true only after a complete sweep. The service owns restoration and report persistence.
    public bool Tick()
    {
        long now = milliseconds();
        if (now < next) return false;
        long elapsed = now - began;
        switch (Phase)
        {
            case "spinning":
                int current = rpm();
                if (current > 0)
                {
                    hits = Math.Abs(current - Target) <= Math.Max(120, Target * .06) ? hits + 1 : 0;
                    stalls = lastRpm > 0 && Math.Abs(current - lastRpm) < 30 ? stalls + 1 : 0;
                    lastRpm = current;
                }
                else hits = stalls = 0;
                if (hits >= 3 || stalls >= 5 || elapsed >= 25000)
                {
                    reached = current > 0 && Math.Abs(current - Target) <= Math.Max(120, Target * .06);
                    Enter("settling", 3000);
                }
                else next = Math.Min(now + 700, began + 25000);
                break;
            case "settling":
                if (sensors() is { Hot: > 0 } frame)
                {
                    settle.Enqueue(frame.Hot);
                    if (settle.Count > 6) settle.Dequeue();
                }
                else settle.Clear();
                settled = elapsed >= 30000 && settle.Count == 6 && settle.Max() - settle.Min() <= 1.5;
                if (settled || elapsed >= 150000) Enter("sampling", 1500);
                else next = Math.Min(now + 3000, began + 150000);
                break;
            case "sampling":
                if (sensors() is { Hot: > 0, HasPower: true } sample) samples.Add((sample, rpm()));
                polls++;
                if (elapsed < 15000 && polls < 10) { next = Math.Min(now + 1500, began + 15000); break; }
                if (samples.Count > 0) Steps.Add(Summarize());
                if (index + 1 == Speeds.Length) return true;
                index++;
                StartStep();
                break;
        }
        return false;
    }

    private BenefitStep Summarize()
    {
        double Mean(IEnumerable<double?> values) => CoolerBenefitAnalysis.Round(values.Where(v => v.HasValue)
            .Select(v => v.Value).DefaultIfEmpty().Average());
        double Spread(IEnumerable<double> values) => CoolerBenefitAnalysis.Round(values.Max() - values.Min());
        var frames = samples.Select(s => s.Frame).ToArray();
        var bySensor = frames.SelectMany(f => f.Sensors).GroupBy(s => s.Key, StringComparer.Ordinal);
        var means = bySensor.Select(g => new BenefitSensor(g.Key, g.First().Name, CoolerBenefitAnalysis.Round(g.Average(s => s.Value)))).ToArray();
        int actual = (int)Math.Round(samples.Where(s => s.Rpm > 0).Select(s => (double)s.Rpm).DefaultIfEmpty(lastRpm).Average());
        return new(Target, actual, Mean(frames.Select(s => s.CpuTemp)), Mean(frames.Select(s => s.GpuTemp)),
            Mean(frames.Select(s => s.CpuPower)), Mean(frames.Select(s => s.GpuPower)),
            Mean(frames.Select(s => s.CpuFan > 0 ? (double?)s.CpuFan : null)), Mean(frames.Select(s => s.GpuFan > 0 ? (double?)s.GpuFan : null)),
            frames.Length, Spread(frames.Select(s => s.Hot)), Spread(frames.Select(s => s.Power)), settled, reached, means);
    }
}
