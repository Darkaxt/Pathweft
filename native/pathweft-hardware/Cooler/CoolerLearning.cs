// THERM-26/40: thermal response filter, steady-state observer and curve-point learning, ported from THRM
// internal/smartcontrol (response.go, observer.go, learning.go, helpers.go, target.go) and
// internal/coreapp/smartcontrol_profile_offsets.go (remapCurveOffsets). THRM is Copyright (c) 2025 Tianli, MIT License.
// THERM-31: the measured noise profile's gain on slower steps (localNoiseSlope, noiseDownGain).
namespace Pathweft.Hardware.Cooler;

/// THERM-31: one point of THRM's microphone noise profile: the noise (dB, relative) measured at a speed.
internal sealed record NoisePoint(int Rpm, double Db);

/// THRM's control tuning (its smartControl block). These apply even with THRM's smart control off.
internal sealed class CoolerTuning
{
    public bool Learning { get; set; } = false;
    public string Bias { get; set; } = "balanced";
    public int MaxOffset { get; set; } = 300;
    /// THRM's learning speed 1..10, steady window (samples) and settle delay (samples); THRM's defaults.
    public int LearnRate { get; set; } = 3;
    public int LearnWindow { get; set; } = 8;
    public int LearnDelay { get; set; } = 3;
    public bool FilterSpikes { get; set; } = true;
    public int Hysteresis { get; set; } = 2;
    public int TargetTemp { get; set; } = 68;
    public int MinChange { get; set; } = 50;
    public int RampUp { get; set; } = 220;
    public int RampDown { get; set; } = 160;
    /// THERM-31 (THRM noiseProfile, noiseWeight): the measured noise profile weights the learning's slower steps; 0 ignores it.
    public NoisePoint[] NoiseProfile { get; set; } = [];
    public DateTimeOffset? NoiseProfileAt { get; set; }
    public int NoiseWeight { get; set; } = 4;
}

/// THERM-40 (THRM ThermalSample): one raw observation at a point in time. TargetRpm is the commanded target, not RPM.
internal readonly record struct ThermalSample(
    DateTimeOffset At,
    int Temp,
    int Rpm,
    int TargetRpm,
    double CpuPower = 0,
    double GpuPower = 0,
    int CpuFanRpm = 0,
    int GpuFanRpm = 0)
{
    /// CPU and GPU are compared separately so a load shift at constant total power still resets observation.
    /// Sensors absent on both sides are skipped; a sensor appearing or disappearing mid-window resets.
    internal bool SimilarLoad(ThermalSample other, double tolerance)
    {
        bool CloseEnough(double x, double y, double floor, double ratio)
        {
            if (x == 0 || y == 0) return x == y;
            return Math.Abs(x - y) <= tolerance * Math.Max(floor, Math.Min(x, y) * ratio);
        }
        return CloseEnough(CpuPower, other.CpuPower, 6, 0.12)
            && CloseEnough(GpuPower, other.GpuPower, 6, 0.12)
            && CloseEnough(CpuFanRpm, other.CpuFanRpm, 200, 0.08)
            && CloseEnough(GpuFanRpm, other.GpuFanRpm, 200, 0.08);
    }
}

/// One steady observation: the curve point it belongs to, its mean temperature and speed, and the local cooling
/// efficiency (°C per RPM) when the point's history spans enough speeds.
internal readonly record struct SteadyResult(int Bucket, int MeanTemp, int MeanRpm, double Efficiency, bool HaveEfficiency, bool Ready);

/// THERM-40 (THRM ThermalResponse): first-order thermal response filter used for realtime control only when learning is on.
internal sealed class ThermalResponse
{
    private DateTimeOffset last;
    private double temp, power;
    private int output;

    public void Reset()
    {
        last = default;
        temp = power = 0;
        output = 0;
    }

    public int Filter(DateTimeOffset now, int filtered, int rawControlTemp, double cpuPower, double gpuPower, CoolerTuning t)
    {
        TimeSpan dt = now - last;
        double totalPower = cpuPower + gpuPower;
        if (dt <= TimeSpan.Zero || dt > SteadyObserver.MaxSampleGap || last == default)
        {
            last = now;
            temp = filtered;
            output = filtered;
            power = totalPower;
        }
        else
        {
            double delta = filtered - temp;
            double tau = 10.0;
            if (delta < -2) tau = 14.0;
            else if (delta > 0 && (filtered >= SteadyObserver.TargetCeiling(t) + 5 || (power > 0 && totalPower - power > Math.Max(12.0, power * 0.2)))) tau = 2.0;
            else if (delta > 2) tau = 4.0;
            temp += delta * (1.0 - Math.Exp(-dt.TotalSeconds / tau));
            power += (totalPower - power) * (1.0 - Math.Exp(-dt.TotalSeconds / 15.0));
            last = now;
            if (Math.Abs(temp - output) >= Math.Min(0.95, 0.5 + 0.2 * t.Hysteresis))
                output = SteadyObserver.Round(temp);
        }
        if (rawControlTemp >= Math.Min(85, SteadyObserver.TargetCeiling(t) + 10))
            return Math.Max(output, rawControlTemp);
        return output;
    }
}

internal sealed class SteadyObserver
{
    internal static readonly TimeSpan SettleDuration = TimeSpan.FromSeconds(12);
    internal static readonly TimeSpan StableDuration = TimeSpan.FromSeconds(24);
    internal static readonly TimeSpan MaxSampleGap = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan EquilibriumLifetime = TimeSpan.FromMinutes(15);

    internal const int HardOffsetCap = 600, RpmTolerance = 200, LearningMinRpm = 1000;
    internal const int EffHistoryLen = 6, MinRpmSpanForEff = 200, MaxLearnStep = 80, LearnStepDeadRpm = 20, MinSafetyStep = 20, DefaultTargetTemp = 70;
    internal const double EffFloor = 0.0008, EffCeil = 0.05, DefaultEff = 0.008;
    const int EqConsistencyBand = 3;

    private ThermalSample start;
    private DateTimeOffset last;
    private int delay;
    private readonly List<ThermalSample> samples = new(32);
    private List<ThermalSample>[] history;

    public SteadyObserver(int curveLength) => Allocate(Math.Max(1, curveLength));

    public int CurveLength => history.Length;

    /// Current observer phase for status reporting: "idle", "settling", or "observing".
    public string Phase => start.At == default ? "idle" : samples.Count > 0 ? "observing" : "settling";

    void Allocate(int n) => history = Enumerable.Range(0, n).Select(_ => new List<ThermalSample>()).ToArray();

    /// Interrupts the current observation window; the learned efficiency history stays.
    public void Reset()
    {
        start = default;
        last = default;
        delay = 0;
        samples.Clear();
    }

    internal static int TargetCeiling(CoolerTuning t) => t.TargetTemp > 0 ? t.TargetTemp : DefaultTargetTemp;
    internal static int ComfortBand(CoolerTuning t) => Math.Max(t.Hysteresis + 3, 3);

    internal static (int Min, int Max) Bounds(int[][] curve) => curve.Length == 0 ? (0, 4000) : (curve.Min(p => p[1]), curve.Max(p => p[1]));

    /// THRM temperature.CalculateTargetRPM: endpoints outside the curve, linear between, truncated toward zero.
    internal static int Interpolate(int temp, int[][] curve)
    {
        if (curve.Length < 2) return curve.Length == 1 ? curve[0][1] : 0;
        if (temp <= curve[0][0]) return curve[0][1];
        if (temp >= curve[^1][0]) return curve[^1][1];
        for (int i = 0; i < curve.Length - 1; i++)
        {
            var (a, b) = (curve[i], curve[i + 1]);
            if (temp >= a[0] && temp <= b[0])
                return (int)(a[1] + (double)(temp - a[0]) / (b[0] - a[0]) * (b[1] - a[1]));
        }
        return 0;
    }

    /// THRM smartcontrol.CalculateTargetRPM: the curve plus its learned offsets (when learning is on), with quiet offsets
    /// fading out as the temperature approaches the target ceiling, never below min(base, 1000).
    internal static int Target(int temp, int[][] curve, int[] offsets, CoolerTuning t)
    {
        if (curve.Length == 0) return 0;
        var (min, max) = Bounds(curve);
        int cap = t.MaxOffset is <= 0 or > HardOffsetCap ? HardOffsetCap : t.MaxOffset;
        var effective = new int[curve.Length][];
        for (int i = 0; i < curve.Length; i++)
        {
            int off = t.Learning && offsets != null && i < offsets.Length ? offsets[i] : 0;
            if (t.Bias == "cooling" && off < 0 || t.Bias == "quiet" && off > 0) off = 0;
            off = ClampOffset(off, curve[i][1], min, max, cap);
            effective[i] = [curve[i][0], Math.Clamp(curve[i][1] + off, min, max)];
            if (i > 0 && effective[i][1] < effective[i - 1][1]) effective[i][1] = effective[i - 1][1];
        }
        int rpm = Interpolate(temp, effective);
        if (t.Learning)
        {
            int baseRpm = Interpolate(temp, curve);
            if (rpm < baseRpm)
            {
                int band = ComfortBand(t);
                int headroom = Math.Clamp(TargetCeiling(t) - temp, 0, band);
                rpm = baseRpm - (baseRpm - rpm) * headroom / band;
                rpm = Math.Max(rpm, Math.Min(baseRpm, LearningMinRpm));
            }
        }
        if (rpm <= 0) return 0;
        return Math.Clamp(rpm, min, max);
    }

    /// THRM pickBucketIndex: nearest-neighbour curve point for a temperature.
    internal static int Bucket(int temp, int[][] curve)
    {
        if (curve.Length == 0) return -1;
        if (temp <= curve[0][0]) return 0;
        if (temp >= curve[^1][0]) return curve.Length - 1;
        for (int i = 0; i < curve.Length - 1; i++)
            if (temp >= curve[i][0] && temp < curve[i + 1][0])
                return temp - curve[i][0] < curve[i + 1][0] - temp ? i : i + 1;
        return curve.Length - 1;
    }

    /// THRM remapCurveOffsets: editing a curve keeps learned offsets for unchanged (temp, rpm) points only.
    internal static int[] RemapCurveOffsets(int[][] before, int[][] after, int[] offsets)
    {
        if (offsets == null || offsets.Length == 0) return [];
        if (before != null && before.Length == after.Length && !before.Where((p, i) => p[0] != after[i][0] || p[1] != after[i][1]).Any())
            return offsets;
        var byPoint = new Dictionary<(int Temp, int Rpm), int>(before?.Length ?? 0);
        if (before != null)
            for (int i = 0; i < before.Length && i < offsets.Length; i++)
                byPoint[(before[i][0], before[i][1])] = offsets[i];
        var next = new int[after.Length];
        for (int i = 0; i < after.Length; i++)
            next[i] = byPoint.GetValueOrDefault((after[i][0], after[i][1]), 0);
        return next;
    }

    public SteadyResult Observe(ThermalSample s, int[][] curve, CoolerTuning t)
    {
        var pending = new SteadyResult(-1, 0, 0, 0, false, false);
        if (s.At == default || s.Temp <= 0 || s.Rpm <= 0 || s.TargetRpm <= 0
            || Math.Abs(s.Rpm - s.TargetRpm) > RpmTolerance || curve.Length == 0)
        {
            Reset();
            return pending;
        }
        if (history.Length != curve.Length)
        {
            Reset();
            Allocate(curve.Length);
        }
        if (s.At <= last || s.At - last > MaxSampleGap
            || Math.Abs(s.TargetRpm - start.TargetRpm) > 120
            || Math.Abs(s.Temp - start.Temp) > 4
            || !s.SimilarLoad(start, 2.5))
        {
            Reset();
        }
        if (start.At == default) start = s;
        last = s.At;
        if (s.At - start.At < SettleDuration || delay < Math.Clamp(t.LearnDelay, 0, 8))
        {
            delay++;
            return pending;
        }
        int window = Math.Clamp(t.LearnWindow <= 0 ? 8 : t.LearnWindow, 3, 24);
        samples.Add(s);
        while (samples.Count > window && s.At - samples[1].At >= StableDuration)
            samples.RemoveAt(0);
        if (samples.Count < window || s.At - samples[0].At < StableDuration)
            return pending;
        if (!SteadyMean(samples, out var mean))
            return pending;
        Reset();
        int idx = Bucket(mean.Temp, curve);
        RecordEquilibrium(idx, mean);
        var (eff, have) = LocalEfficiency(idx);
        return new(idx, mean.Temp, mean.Rpm, eff, have, true);
    }

    static (ThermalSample Mean, double Temp) SampleMean(List<ThermalSample> list, int offset, int count)
    {
        long temp = 0, rpm = 0, target = 0, cpuFan = 0, gpuFan = 0;
        double cpuPower = 0, gpuPower = 0;
        for (int i = offset; i < offset + count; i++)
        {
            var p = list[i];
            temp += p.Temp;
            rpm += p.Rpm;
            target += p.TargetRpm;
            cpuPower += p.CpuPower;
            gpuPower += p.GpuPower;
            cpuFan += p.CpuFanRpm;
            gpuFan += p.GpuFanRpm;
        }
        double t = (double)temp / count;
        var mean = new ThermalSample(
            list[offset + count - 1].At,
            Round(t),
            (int)(rpm / count),
            (int)(target / count),
            cpuPower / count,
            gpuPower / count,
            (int)(cpuFan / count),
            (int)(gpuFan / count));
        return (mean, t);
    }

    static bool SteadyMean(List<ThermalSample> list, out ThermalSample mean)
    {
        int loT = list[0].Temp, hiT = list[0].Temp, loR = list[0].Rpm, hiR = list[0].Rpm;
        for (int i = 1; i < list.Count; i++)
        {
            var p = list[i];
            if (p.Temp < loT) loT = p.Temp;
            if (p.Temp > hiT) hiT = p.Temp;
            if (p.Rpm < loR) loR = p.Rpm;
            if (p.Rpm > hiR) hiR = p.Rpm;
        }
        int n = list.Count / 2;
        var (first, t1) = SampleMean(list, 0, n);
        var (lastHalf, t2) = SampleMean(list, list.Count - n, n);
        if (hiT - loT > 3 || hiR - loR > 300 || Math.Abs(t2 - t1) >= 0.8
            || Math.Abs(lastHalf.Rpm - first.Rpm) > 100 || !first.SimilarLoad(lastHalf, 1))
        {
            mean = default;
            return false;
        }
        (mean, _) = SampleMean(list, 0, list.Count);
        return Math.Abs(mean.Rpm - mean.TargetRpm) <= 120;
    }

    internal void RecordEquilibrium(int idx, ThermalSample s)
    {
        var hist = history[idx];
        var kept = new List<ThermalSample>(EffHistoryLen);
        if (s.CpuPower + s.GpuPower >= 15)
        {
            foreach (var p in hist)
            {
                TimeSpan age = s.At - p.At;
                if (age >= TimeSpan.Zero && age <= EquilibriumLifetime && s.SimilarLoad(p, 1)
                    && Math.Abs(p.Rpm - s.Rpm) >= 80 && !Stale(p, s.Rpm, s.Temp))
                    kept.Add(p);
            }
            kept.Add(s);
            if (kept.Count > EffHistoryLen) kept.RemoveAt(0);
        }
        history[idx] = kept;
    }

    /// An older equilibrium that contradicts the new one thermally (cooler at a lower speed, or a drop beyond physics):
    /// the load or the room changed, so it is dropped.
    static bool Stale(ThermalSample p, int rpm, int temp)
    {
        if (p.Rpm < rpm) return p.Temp + EqConsistencyBand < temp || p.Temp - temp > EffCeil * (rpm - p.Rpm) + EqConsistencyBand;
        if (p.Rpm > rpm) return p.Temp > temp + EqConsistencyBand || temp - p.Temp > EffCeil * (p.Rpm - rpm) + EqConsistencyBand;
        return false;
    }

    /// Least squares over the point's equilibria: the cooling efficiency (°C per RPM, positive); returns false when out of [EffFloor, EffCeil].
    internal (double, bool) LocalEfficiency(int idx)
    {
        if (idx < 0 || idx >= history.Length) return (0, false);
        var h = history[idx];
        if (h.Count < 2 || h.Max(p => p.Rpm) - h.Min(p => p.Rpm) < MinRpmSpanForEff) return (0, false);
        double meanR = h.Average(p => p.Rpm), meanT = h.Average(p => p.Temp), cov = 0, varR = 0;
        foreach (var p in h) { double dr = p.Rpm - meanR; cov += dr * (p.Temp - meanT); varR += dr * dr; }
        double eff = -cov / varR;
        if (eff < EffFloor || eff > EffCeil) return (0, false);
        return (eff, true);
    }

    internal static int Round(double v) => v >= 0 ? (int)(v + 0.5) : (int)(v - 0.5);

    /// THERM-31 (THRM localNoiseSlope): the noise slope (dB per RPM) around a speed, a centred difference over the profile's
    /// segment holding it and one point to each side; never negative.
    internal static (double, bool) LocalNoiseSlope(int rpm, NoisePoint[] profile)
    {
        int n = profile.Length;
        if (n < 2) return (0, false);
        int seg = n - 2;
        for (int i = 0; i < n - 1; i++)
            if (rpm < profile[i + 1].Rpm) { seg = i; break; }
        int lo = Math.Max(seg - 1, 0), hi = Math.Min(seg + 2, n - 1);
        int span = profile[hi].Rpm - profile[lo].Rpm;
        if (span <= 0) return (0, false);
        return (Math.Max(0, (profile[hi].Db - profile[lo].Db) / span), true);
    }

    /// THERM-31 (THRM noiseDownGain): how much bolder a slower step is where slowing saves more noise than on average (gain above
    /// 1) and how much more careful where it saves little (below 1); 1 without a usable measured profile or with weight 0.
    internal static double NoiseDownGain(int rpm, CoolerTuning t)
    {
        var profile = t.NoiseProfile ?? [];
        if (profile.Length < 3 || t.NoiseWeight <= 0 || rpm <= 0) return 1;
        int span = profile[^1].Rpm - profile[0].Rpm;
        double totalRise = profile[^1].Db - profile[0].Db;
        if (span < 500 || totalRise < 1.0) return 1;
        double average = totalRise / span;
        var (local, ok) = LocalNoiseSlope(rpm, profile);
        if (!ok || average <= 0) return 1;
        double raw = Math.Clamp(local / average, 0.3, 2.0);
        double influence = Math.Min(t.NoiseWeight / 4.0, 1.5);
        return Math.Clamp(1 + (raw - 1) * influence, 0.4, 1.8);
    }

    internal static int Step(int temp, int rpm, double eff, bool haveEff, CoolerTuning t)
    {
        int ceiling = TargetCeiling(t);
        int low = ceiling - ComfortBand(t);
        double alpha = 0.025 + (Math.Clamp(t.LearnRate, 1, 10) - 1) * 0.0125;
        if (!haveEff || eff < EffFloor) eff = DefaultEff;
        eff = Math.Min(eff, EffCeil);
        double step;
        if (temp > ceiling) step = Math.Max(MinSafetyStep, alpha * (temp - ceiling) / eff);
        else if (temp < low) step = -alpha * (low - temp) / eff * NoiseDownGain(rpm, t);
        else return 0;
        int delta = Round(Math.Clamp(step, -MaxLearnStep, MaxLearnStep));
        return temp <= ceiling && Math.Abs(delta) < LearnStepDeadRpm ? 0 : delta;
    }

    /// THRM clampOffsetForPoint: preserves 0 RPM stop points and never lowers a point below 1000 RPM on its own.
    internal static int ClampOffset(int offset, int baseRpm, int min, int max, int cap)
    {
        if (baseRpm == 0) return 0;
        int lo = Math.Max(Math.Max(min, Math.Min(baseRpm, LearningMinRpm)) - baseRpm, -cap);
        int hi = Math.Min(max - baseRpm, cap);
        return lo > hi ? 0 : Math.Clamp(offset, lo, hi);
    }

    /// THRM LearnSteadyOffset: one steady observation moves its point's offset within the local error budget,
    /// spreads a quarter of the applied delta to close neighbours, and enforces a non-decreasing effective curve.
    /// Returns null when nothing changes.
    internal static int[] Learn(SteadyResult s, int[][] curve, int[] previous, CoolerTuning t)
    {
        if (s.Bucket < 0 || s.Bucket >= curve.Length) return null;
        var offsets = new int[curve.Length];
        for (int i = 0; i < offsets.Length; i++) offsets[i] = previous != null && i < previous.Length ? previous[i] : 0;
        int steadyRpm = s.MeanRpm > 0 ? s.MeanRpm : curve[s.Bucket][1] + offsets[s.Bucket];
        int mainDelta = Step(s.MeanTemp, steadyRpm, s.Efficiency, s.HaveEfficiency, t);
        if (mainDelta == 0) return null;
        int cap = t.MaxOffset is <= 0 or > HardOffsetCap ? HardOffsetCap : t.MaxOffset;
        var (min, max) = Bounds(curve);
        int ceiling = TargetCeiling(t);
        int errorC = s.MeanTemp - ceiling;
        if (mainDelta < 0) errorC += ComfortBand(t);
        double eff = s.HaveEfficiency ? Math.Max(DefaultEff, s.Efficiency) : DefaultEff;
        int budget = Math.Min(cap, Math.Max(t.MinChange, Round(Math.Abs(errorC) / eff)));
        int Apply(int idx, int d)
        {
            int before = offsets[idx];
            int lo = t.Bias == "cooling" ? 0 : -budget;
            int hi = t.Bias == "quiet" ? 0 : budget;
            int next = Math.Clamp(before + d, Math.Min(lo, before), Math.Max(hi, before));
            next = ClampOffset(next, curve[idx][1], min, max, cap);
            if ((d > 0 && next > before) || (d < 0 && next < before)) offsets[idx] = next;
            return offsets[idx] - before;
        }
        int delta = s.Bucket > 0 && s.Bucket < curve.Length - 1 ? Round(0.75 * mainDelta) : mainDelta;
        int applied = Apply(s.Bucket, delta);
        if (applied == 0) return null;
        foreach (int i in new[] { s.Bucket - 1, s.Bucket + 1 })
        {
            if (i <= 0 || i >= curve.Length - 1 || Math.Abs(curve[i][0] - curve[s.Bucket][0]) > 5) continue;
            if (applied < 0 && curve[i][0] >= ceiling) continue;
            Apply(i, applied / 4);
        }
        for (int i = 1; i < curve.Length; i++)
            if (curve[i][1] + offsets[i] < curve[i - 1][1] + offsets[i - 1])
                offsets[i] = ClampOffset(curve[i - 1][1] + offsets[i - 1] - curve[i][1], curve[i][1], min, max, cap);
        bool changed = previous == null || previous.Length != offsets.Length || !offsets.SequenceEqual(previous);
        return changed ? offsets : null;
    }
}
