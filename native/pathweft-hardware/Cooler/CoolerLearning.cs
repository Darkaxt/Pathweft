// THERM-26: steady-state learning of the curve's per-point offsets, ported from THRM internal/smartcontrol/learning.go
// (StableObserver, solveLearnStep, LearnSteadyOffset, smoothOffsets, enforceMonotonicWithOffsets) and helpers.go
// (clampOffsetForPoint, constrainOffsetsToLearningBias). THRM is Copyright (c) 2025 Tianli, MIT License.
// THERM-31: the measured noise profile's gain on slower steps (localNoiseSlope, noiseDownGain).
namespace Pathweft.Hardware.Cooler;

/// One steady observation: the curve point it belongs to, its mean temperature and speed, and the local cooling
/// efficiency (°C per RPM) when the point's history spans enough speeds.
internal readonly record struct SteadyResult(int Bucket, int MeanTemp, int MeanRpm, double Efficiency, bool HaveEfficiency, bool Ready);

internal sealed class SteadyObserver
{
    internal const int HardOffsetCap = 600, StableTempBand = 2, StableMinSamples = 6, StableRpmBand = 120;
    internal const int EffHistoryLen = 6, MinRpmSpanForEff = 80, MaxLearnStep = 80, LearnStepDeadRpm = 20, MinSafetyStep = 20, DefaultTargetTemp = 70;
    internal const double EffFloor = 0.0008, EffCeil = 0.05, DefaultEff = 0.008;
    const int SmoothPasses = 2, SmoothPullLimit = 30, SmoothRadius = 2, EqConsistencyBand = 3;
    const double SmoothSelf = 0.7, SmoothNeighbour = 0.15;

    List<int>[] samples, rpmSamples;
    List<(int Rpm, int Temp)>[] history;
    int[] settle, lastTemps, lastRpms;
    bool[] seen;

    public SteadyObserver(int curveLength) => Allocate(Math.Max(1, curveLength));

    public int CurveLength => samples.Length;

    void Allocate(int n)
    {
        samples = Enumerable.Range(0, n).Select(_ => new List<int>()).ToArray();
        rpmSamples = Enumerable.Range(0, n).Select(_ => new List<int>()).ToArray();
        history = Enumerable.Range(0, n).Select(_ => new List<(int, int)>()).ToArray();
        settle = new int[n]; lastTemps = new int[n]; lastRpms = new int[n]; seen = new bool[n];
    }

    /// Clears the samples in progress; the learned efficiency history stays.
    public void Reset()
    {
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i].Clear(); rpmSamples[i].Clear();
            settle[i] = lastTemps[i] = lastRpms[i] = 0;
            seen[i] = false;
        }
    }

    internal static int Bucket(int temp, int[][] curve)
    {
        if (curve.Length == 0) return -1;
        if (temp <= curve[0][0]) return 0;
        if (temp >= curve[^1][0]) return curve.Length - 1;
        for (int i = 0; i < curve.Length - 1; i++)
            if (temp >= curve[i][0] && temp < curve[i + 1][0])
                return temp < (curve[i][0] + curve[i + 1][0]) / 2 ? i : i + 1;
        return curve.Length - 1;
    }

    public SteadyResult Observe(int temp, int rpm, int[][] curve, CoolerTuning t)
    {
        int idx = Bucket(temp, curve);
        if (idx < 0 || idx >= samples.Length) return new(-1, 0, 0, 0, false, false);
        int window = Math.Clamp(t.LearnWindow <= 0 ? StableMinSamples : t.LearnWindow, 3, 24);
        int delay = Math.Clamp(t.LearnDelay, 0, 8);
        int rpmBand = Math.Max(StableRpmBand, t.MinChange);
        if (seen[idx])
        {
            bool tempJump = Math.Abs(temp - lastTemps[idx]) > StableTempBand + 1;
            bool rpmJump = rpm > 0 && lastRpms[idx] > 0 && Math.Abs(rpm - lastRpms[idx]) > rpmBand;
            if (tempJump || rpmJump) { samples[idx].Clear(); rpmSamples[idx].Clear(); settle[idx] = 0; }
        }
        else { seen[idx] = true; settle[idx] = 0; }
        lastTemps[idx] = temp; lastRpms[idx] = rpm;
        if (settle[idx] < delay) { settle[idx]++; return new(idx, 0, 0, 0, false, false); }
        samples[idx].Add(temp); rpmSamples[idx].Add(rpm);
        if (samples[idx].Count > window) { samples[idx].RemoveRange(0, samples[idx].Count - window); rpmSamples[idx].RemoveRange(0, rpmSamples[idx].Count - window); }
        if (samples[idx].Count < window) return new(idx, 0, 0, 0, false, false);
        if (samples[idx].Max() - samples[idx].Min() > StableTempBand || rpmSamples[idx].Max() - rpmSamples[idx].Min() > rpmBand) return new(idx, 0, 0, 0, false, false);
        int meanT = samples[idx].Sum() / samples[idx].Count, meanR = rpmSamples[idx].Sum() / rpmSamples[idx].Count;
        samples[idx].Clear(); rpmSamples[idx].Clear(); settle[idx] = 0;
        Record(idx, meanR, meanT);
        var (eff, have) = Efficiency(idx);
        return new(idx, meanT, meanR, eff, have, true);
    }

    void Record(int idx, int rpm, int temp)
    {
        var kept = new List<(int Rpm, int Temp)>();
        bool replaced = false;
        foreach (var p in history[idx])
        {
            if (!replaced && Math.Abs(p.Rpm - rpm) < MinRpmSpanForEff) { kept.Add((rpm, temp)); replaced = true; continue; }
            if (!Stale(p, rpm, temp)) kept.Add(p);
        }
        if (!replaced) kept.Add((rpm, temp));
        if (kept.Count > EffHistoryLen) kept.RemoveRange(0, kept.Count - EffHistoryLen);
        history[idx] = kept;
    }

    /// An older equilibrium that contradicts the new one thermally (cooler at a lower speed, or a drop beyond physics):
    /// the load or the room changed, so it is dropped.
    static bool Stale((int Rpm, int Temp) p, int rpm, int temp)
    {
        if (p.Rpm < rpm) return p.Temp + EqConsistencyBand < temp || p.Temp - temp > EffCeil * (rpm - p.Rpm) + EqConsistencyBand;
        if (p.Rpm > rpm) return p.Temp > temp + EqConsistencyBand || temp - p.Temp > EffCeil * (p.Rpm - rpm) + EqConsistencyBand;
        return false;
    }

    /// Least squares over the point's equilibria: the cooling efficiency (°C per RPM, positive), clamped.
    (double, bool) Efficiency(int idx)
    {
        var h = history[idx];
        if (h.Count < 2 || h.Max(p => p.Rpm) - h.Min(p => p.Rpm) < MinRpmSpanForEff) return (0, false);
        double meanR = h.Average(p => p.Rpm), meanT = h.Average(p => p.Temp), cov = 0, varR = 0;
        foreach (var p in h) { double dr = p.Rpm - meanR; cov += dr * (p.Temp - meanT); varR += dr * dr; }
        return (Math.Clamp(-cov / varR, EffFloor, EffCeil), true);
    }

    static int Round(double v) => v >= 0 ? (int)(v + 0.5) : (int)(v - 0.5);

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
        int ceiling = t.TargetTemp > 0 ? t.TargetTemp : DefaultTargetTemp;
        int low = ceiling - Math.Max(t.Hysteresis + 3, 3);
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

    internal static int ClampOffset(int offset, int baseRpm, int min, int max, int cap)
    {
        int lo = Math.Max(min - baseRpm, -cap), hi = Math.Min(max - baseRpm, cap);
        return lo > hi ? 0 : Math.Clamp(offset, lo, hi);
    }

    static void Bias(int[] offsets, string bias)
    {
        for (int i = 0; i < offsets.Length; i++)
            if (bias == "cooling" && offsets[i] < 0 || bias == "quiet" && offsets[i] > 0) offsets[i] = 0;
    }

    /// THRM LearnSteadyOffset: one steady observation moves its point's offset toward the target temperature band, then a
    /// local smoothing, the bias and a non-decreasing effective curve. Returns null when nothing changes.
    internal static int[] Learn(SteadyResult s, int[][] curve, int[] previous, CoolerTuning t)
    {
        if (s.Bucket < 0 || s.Bucket >= curve.Length) return null;
        var offsets = new int[curve.Length];
        for (int i = 0; i < offsets.Length; i++) offsets[i] = previous != null && i < previous.Length ? previous[i] : 0;
        int delta = Step(s.MeanTemp, s.MeanRpm, s.Efficiency, s.HaveEfficiency, t);
        if (delta == 0) return null;
        int cap = t.MaxOffset is <= 0 or > HardOffsetCap ? HardOffsetCap : t.MaxOffset;
        var (min, max) = CoolerControl.Bounds(curve);
        offsets[s.Bucket] = ClampOffset(offsets[s.Bucket] + delta, curve[s.Bucket][1], min, max, cap);
        Bias(offsets, t.Bias);
        Smooth(curve, offsets, s.Bucket, cap, min, max);
        Bias(offsets, t.Bias);
        for (int i = 1; i < curve.Length; i++)
            if (curve[i][1] + offsets[i] < curve[i - 1][1] + offsets[i - 1])
                offsets[i] = ClampOffset(curve[i - 1][1] + offsets[i - 1] - curve[i][1], curve[i][1], min, max, cap);
        bool changed = previous == null || previous.Length != offsets.Length || !offsets.SequenceEqual(previous);
        return changed ? offsets : null;
    }

    static void Smooth(int[][] curve, int[] offsets, int center, int cap, int min, int max)
    {
        int limit = Math.Min(offsets.Length, curve.Length);
        if (limit < 3) return;
        int lo = Math.Max(center - SmoothRadius, 1), hi = Math.Min(center + SmoothRadius, limit - 2);
        if (lo > hi) return;
        var work = (int[])offsets.Clone();
        for (int pass = 0; pass < SmoothPasses; pass++)
        {
            Array.Copy(offsets, work, offsets.Length);
            for (int i = lo; i <= hi; i++)
            {
                int target = Round(SmoothSelf * offsets[i] + SmoothNeighbour * offsets[i - 1] + SmoothNeighbour * offsets[i + 1]);
                target = Math.Clamp(target, offsets[i] - SmoothPullLimit, offsets[i] + SmoothPullLimit);
                work[i] = ClampOffset(target, curve[i][1], min, max, cap);
            }
            Array.Copy(work, offsets, offsets.Length);
        }
    }
}
