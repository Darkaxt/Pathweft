// Ported from Lenovo Legion Toolkit GPUOverclockController.cs (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using FileExplorer.GraphicsCards;

namespace FileExplorer.Tuning;

internal enum GraphicsTunerState
{
    Off,
    Asleep,
    Ready,
    Unsupported
}

internal sealed record IntRange(int Min, int Max);

internal sealed record GraphicsTune(int CoreMhz, int MemoryMhz, int VoltageLimitMv, int VoltageFixedMv)
{
    internal static readonly GraphicsTune Zero = new(0, 0, 0, 0);
    internal bool IsZero => CoreMhz == 0 && MemoryMhz == 0 && VoltageLimitMv == 0 && VoltageFixedMv == 0;
}

internal sealed record GraphicsTuneRanges(IntRange CoreMhz, IntRange MemoryMhz, IntRange VoltageMv)
{
    internal static readonly GraphicsTuneRanges None = new(null, null, null);
    internal bool HasAny => CoreMhz != null || MemoryMhz != null || VoltageMv != null;
}

internal interface IGraphicsTuner
{
    GraphicsTunerState State { get; }
    GraphicsTuneRanges Ranges { get; }
    GraphicsTune Current { get; }
    /// Whether the card is on, asked without waking it or keeping it awake.
    bool CardIsOn { get; }
    void Refresh();
    bool Apply(GraphicsTune tune);
    bool Reset();
}

internal readonly record struct CurveRange(int FirstIndex, int LastIndex, int MinKhz, int MaxKhz);

internal readonly record struct CurvePoint(uint FrequencyKhz, uint VoltageMicroV)
{
    internal int VoltageMv => (int)(VoltageMicroV / 1000);
}

internal readonly record struct CurveDelta(uint PointMode, int DeltaKhz);

internal readonly record struct CurveApplyPlan(
    int[] DeltasKhz,
    int AnchorIndex,
    uint LockVoltageMicroV,
    bool LockRequested,
    bool OffsetsApplied,
    bool Valid);

internal static class GraphicsCurveMath
{
    internal const int DefaultCurveStructVersion = 1;
    internal const int AdjustedClockCurveStructVersion = 2;

    internal static int ComputeClockMultiplier(int structVersion, int graphicsMaxKhz, int maxCoreDeltaKhz) =>
        structVersion == AdjustedClockCurveStructVersion || maxCoreDeltaKhz <= 0 || graphicsMaxKhz != 2 * maxCoreDeltaKhz ? 1 : 2;

    internal static int FindCurvePoint(CurvePoint[] points, int firstIndex, int lastIndex, int voltageMv)
    {
        if (points == null || points.Length == 0) return -1;
        int last = Math.Min(lastIndex, points.Length - 1);
        for (int i = Math.Max(0, firstIndex); i <= last; i++)
        {
            if (points[i].VoltageMicroV > 0 && points[i].VoltageMv >= voltageMv)
                return i;
        }
        return -1;
    }

    internal static int GetStockFrequencyKhz(CurvePoint[] points, CurveDelta[] deltas, int index) =>
        (int)points[index].FrequencyKhz - deltas[index].DeltaKhz;

    internal static int? ReadSettableDeltaMhz(CurveDelta[] deltas, CurveRange range)
    {
        if (deltas == null || deltas.Length == 0) return null;
        int last = Math.Min(range.LastIndex, deltas.Length - 1);
        for (int i = Math.Max(0, range.FirstIndex); i <= last; i++)
        {
            if (deltas[i].PointMode == 0)
                return deltas[i].DeltaKhz / 1000;
        }
        return null;
    }

    internal static IntRange ReadVoltageRangeMv(CurvePoint[] points, CurveRange graphicsRange)
    {
        if (points == null || points.Length == 0) return null;
        int minMv = int.MaxValue;
        int maxMv = int.MinValue;
        int last = Math.Min(graphicsRange.LastIndex, points.Length - 1);
        for (int i = Math.Max(0, graphicsRange.FirstIndex); i <= last; i++)
        {
            if (points[i].VoltageMicroV == 0) continue;
            int mv = points[i].VoltageMv;
            if (mv < minMv) minMv = mv;
            if (mv > maxMv) maxMv = mv;
        }
        return minMv > maxMv ? null : new IntRange(minMv, maxMv);
    }

    internal static int ReadVoltageCapMv(CurvePoint[] points, CurveDelta[] deltas, CurveRange graphicsRange)
    {
        if (points == null || deltas == null) return 0;
        int last = Math.Min(graphicsRange.LastIndex, Math.Min(points.Length, deltas.Length) - 1);
        for (int i = Math.Max(0, graphicsRange.FirstIndex) + 1; i <= last; i++)
        {
            if (deltas[i].DeltaKhz < deltas[i - 1].DeltaKhz && points[i - 1].VoltageMicroV > 0)
                return points[i - 1].VoltageMv;
        }
        return 0;
    }

    internal static CurveApplyPlan BuildCurveDeltas(
        CurvePoint[] points,
        CurveDelta[] currentDeltas,
        CurveRange graphicsRange,
        CurveRange? memoryRange,
        int structVersion,
        int coreDeltaKhz,
        int memoryDeltaKhz,
        int maxCoreDeltaKhz,
        int voltageLimitMv,
        int voltageFixedMv)
    {
        int voltageMv = voltageFixedMv > 0 ? voltageFixedMv : voltageLimitMv;
        int available = Math.Min(points.Length, currentDeltas.Length);
        if (graphicsRange.FirstIndex < 0 || graphicsRange.FirstIndex >= available || graphicsRange.LastIndex >= available)
            return new CurveApplyPlan([], -1, 0, false, false, false);

        bool coreOk = coreDeltaKhz == 0 || ReadSettableDeltaMhz(currentDeltas, graphicsRange) is not null;
        bool memOk = memoryDeltaKhz == 0 || (memoryRange is { } mr && ReadSettableDeltaMhz(currentDeltas, mr) is not null);
        bool offsetsApplied = coreOk && memOk;

        int multiplier = ComputeClockMultiplier(structVersion, graphicsRange.MaxKhz, maxCoreDeltaKhz);
        int coreOffsetKhz = coreDeltaKhz * multiplier;

        int anchorIndex = voltageMv > 0 ? FindCurvePoint(points, graphicsRange.FirstIndex, graphicsRange.LastIndex, voltageMv) : -1;
        int anchorStockKhz = anchorIndex >= 0 ? GetStockFrequencyKhz(points, currentDeltas, anchorIndex) : 0;
        int anchorTargetKhz = anchorStockKhz + coreOffsetKhz;

        var deltas = new int[currentDeltas.Length];
        for (int i = 0; i < deltas.Length; i++)
        {
            int deltaKhz = currentDeltas[i].DeltaKhz;
            if (memoryRange is { } m && i >= m.FirstIndex && i <= m.LastIndex)
            {
                deltaKhz = memoryDeltaKhz;
            }
            else if (i >= graphicsRange.FirstIndex && i <= graphicsRange.LastIndex)
            {
                deltaKhz = coreOffsetKhz;
                if (anchorIndex >= 0)
                {
                    int stockKhz = GetStockFrequencyKhz(points, currentDeltas, i);
                    if (stockKhz > anchorStockKhz)
                        deltaKhz = Math.Max(anchorTargetKhz - stockKhz, graphicsRange.MinKhz);
                }
            }
            deltas[i] = deltaKhz;
        }

        bool lockRequested = voltageFixedMv > 0 && anchorIndex >= 0;
        uint lockMicroV = lockRequested ? points[anchorIndex].VoltageMicroV : 0;
        return new CurveApplyPlan(deltas, anchorIndex, lockMicroV, lockRequested, offsetsApplied, true);
    }
}

internal sealed unsafe class NvidiaTuner : IGraphicsTuner
{
    public GraphicsTunerState State { get; private set; } = GraphicsTunerState.Unsupported;
    public GraphicsTuneRanges Ranges { get; private set; } = GraphicsTuneRanges.None;
    public GraphicsTune Current { get; private set; } = GraphicsTune.Zero;

    public bool CardIsOn => NvapiTuning.TryGetGpu(out var gpu, out bool laptop) && (!laptop || NvapiNative.QueryCoprocState(gpu) is not (NvapiNative.CoprocQueryState.GcOff or NvapiNative.CoprocQueryState.Gc6 or NvapiNative.CoprocQueryState.Unknown));

    public void Refresh()
    {
        if (!TryGetReadyGpu(out IntPtr gpu, out var state))
        {
            State = state;
            return;
        }
        Ranges = ReadRanges(gpu);
        Current = ReadCurrent(gpu);
        State = Ranges.HasAny ? GraphicsTunerState.Ready : GraphicsTunerState.Unsupported;
    }

    public bool Apply(GraphicsTune tune)
    {
        tune ??= GraphicsTune.Zero;
        if (!TryGetReadyGpu(out IntPtr gpu, out var state))
        {
            State = state;
            return false;
        }

        var ranges = ReadRanges(gpu);
        Ranges = ranges;
        if (!ranges.HasAny)
        {
            State = GraphicsTunerState.Unsupported;
            return false;
        }

        int coreMhz = ranges.CoreMhz != null ? Math.Clamp(tune.CoreMhz, ranges.CoreMhz.Min, ranges.CoreMhz.Max) : 0;
        int memMhz = ranges.MemoryMhz != null ? Math.Clamp(tune.MemoryMhz, ranges.MemoryMhz.Min, ranges.MemoryMhz.Max) : 0;
        int limitMv = ranges.VoltageMv != null && tune.VoltageLimitMv > 0 ? Math.Clamp(tune.VoltageLimitMv, ranges.VoltageMv.Min, ranges.VoltageMv.Max) : 0;
        int fixedMv = ranges.VoltageMv != null && tune.VoltageFixedMv > 0 ? Math.Clamp(tune.VoltageFixedMv, ranges.VoltageMv.Min, ranges.VoltageMv.Max) : 0;

        bool ok;
        var (graphicsRange, memoryRange) = GetCurveRanges(gpu);
        if (graphicsRange is null)
        {
            bool legacyOk = ApplyPerformanceStates(gpu, coreMhz * 1000, memMhz * 1000);
            ok = legacyOk && limitMv <= 0 && fixedMv <= 0;
        }
        else
        {
            int maxCoreKhz = (ranges.CoreMhz?.Max ?? 0) * 1000;
            ok = ApplyClockCurve(gpu, graphicsRange.Value, memoryRange, coreMhz * 1000, memMhz * 1000, maxCoreKhz, limitMv, fixedMv);
        }

        Current = ReadCurrent(gpu);
        State = GraphicsTunerState.Ready;
        return ok;
    }

    public bool Reset()
    {
        if (!TryGetReadyGpu(out IntPtr gpu, out var state))
        {
            State = state;
            return false;
        }
        bool ok = Apply(GraphicsTune.Zero);
        SetVoltageLock(gpu, 0, false);
        Current = ReadCurrent(gpu);
        return ok && Current.VoltageFixedMv == 0; // a card that knows no such lock refuses to free it
    }

    static bool TryGetReadyGpu(out IntPtr gpu, out GraphicsTunerState state)
    {
        gpu = IntPtr.Zero;
        if (!NvapiTuning.TryGetGpu(out gpu, out bool isLaptop))
        {
            state = GraphicsTunerState.Unsupported;
            return false;
        }
        // Never wake a sleeping laptop dGPU: check coprocessor state and P-state first.
        if (isLaptop)
        {
            var coproc = NvapiNative.QueryCoprocState(gpu);
            if (coproc is NvapiNative.CoprocQueryState.GcOff or NvapiNative.CoprocQueryState.Gc6)
            {
                state = GraphicsTunerState.Asleep;
                return false;
            }
            if (coproc == NvapiNative.CoprocQueryState.Unknown)
            {
                state = GraphicsTunerState.Off;
                return false;
            }
        }
        NvapiNative.TryGetCurrentPState(gpu, out _, out bool notPowered);
        if (notPowered)
        {
            state = GraphicsTunerState.Asleep;
            return false;
        }
        state = GraphicsTunerState.Ready;
        return true;
    }

    static GraphicsTuneRanges ReadRanges(IntPtr gpu)
    {
        var (core, mem) = ReadClockDeltaRangesMhz(gpu);
        var voltage = ReadVoltageRangeMv(gpu);
        return new GraphicsTuneRanges(core, mem, voltage);
    }

    static (IntRange Core, IntRange Memory) ReadClockDeltaRangesMhz(IntPtr gpu)
    {
        if (NvapiTuning.GetPStates20(gpu, out var info) != NvapiTuning.NvapiOk)
            return (null, null);

        uint pCount = Math.Min(info.NumberOfPerformanceStates, 16u);
        uint cCount = Math.Min(info.NumberOfClocks, 8u);
        for (int p = 0; p < pCount; p++)
        {
            var ps = info.PerformanceStates[p];
            if (ps.Id != NvapiTuning.PStateP0) continue;
            IntRange core = null, mem = null;
            for (int c = 0; c < cCount; c++)
            {
                var clk = ps.Clocks[c];
                var d = clk.FrequencyDeltaInkHz;
                if (d.Minimum == 0 && d.Maximum == 0) continue;
                int minMhz = d.Minimum / 1000;
                int maxMhz = d.Maximum / 1000;
                if (minMhz > maxMhz) continue;
                if (clk.DomainId == NvapiTuning.PublicClockGraphics) core = new IntRange(minMhz, maxMhz);
                else if (clk.DomainId == NvapiTuning.PublicClockMemory) mem = new IntRange(minMhz, maxMhz);
            }
            return (core, mem);
        }
        return (null, null);
    }

    static IntRange ReadVoltageRangeMv(IntPtr gpu)
    {
        var (graphicsRange, _) = GetCurveRanges(gpu);
        if (graphicsRange is null) return null;
        if (!TryReadCurvePoints(gpu, out var points, out _)) return null;
        return GraphicsCurveMath.ReadVoltageRangeMv(points, graphicsRange.Value);
    }

    static (CurveRange? Graphics, CurveRange? Memory) GetCurveRanges(IntPtr gpu)
    {
        if (NvapiTuning.GetClockBoostRanges(gpu, out var raw) != NvapiTuning.NvapiOk)
            return (null, null);
        int present = 0;
        for (uint mask = raw.ClockDomainMask; mask != 0; mask >>= 1)
            present += (int)(mask & 1);
        present = Math.Min(present, 32);

        CurveRange? graphics = null, memory = null;
        for (int i = 0; i < present; i++)
        {
            var r = raw.ClockBoostRanges[i];
            if (r.ClockDomain == NvapiTuning.PublicClockGraphics && r.LastPointIndex > 0)
                graphics ??= new CurveRange(r.FirstPointIndex, r.LastPointIndex, r.RangeMinimumInkHz, r.RangeMaximumInkHz);
            else if (r.ClockDomain == NvapiTuning.PublicClockMemory && r.LastPointIndex > 0)
                memory ??= new CurveRange(r.FirstPointIndex, r.LastPointIndex, r.RangeMinimumInkHz, r.RangeMaximumInkHz);
        }
        return graphics is null ? (null, null) : (graphics, memory);
    }

    static bool TryReadCurvePoints(IntPtr gpu, out CurvePoint[] points, out int structVersion)
    {
        if (NvapiTuning.GetClientClkVFPointsStatus(gpu, GraphicsCurveMath.AdjustedClockCurveStructVersion, out var v2) == NvapiTuning.NvapiOk)
        {
            structVersion = GraphicsCurveMath.AdjustedClockCurveStructVersion;
            points = ExtractPoints(ref v2);
            return true;
        }
        if (NvapiTuning.GetClientClkVFPointsStatus(gpu, GraphicsCurveMath.DefaultCurveStructVersion, out var v1) == NvapiTuning.NvapiOk)
        {
            structVersion = GraphicsCurveMath.DefaultCurveStructVersion;
            points = ExtractPoints(ref v1);
            return true;
        }
        points = [];
        structVersion = GraphicsCurveMath.DefaultCurveStructVersion;
        return false;
    }

    static CurvePoint[] ExtractPoints(ref NvapiTuning.PrivateClientClkVFPointsStatusV1 status)
    {
        var arr = new CurvePoint[254];
        for (int i = 0; i < 254; i++)
        {
            var p = status.Points[i];
            arr[i] = new CurvePoint(p.FrequencyInkHz, p.VoltageInMicroV);
        }
        return arr;
    }

    static bool TryReadCurveDeltas(IntPtr gpu, int structVersion, out CurveDelta[] deltas)
    {
        if (NvapiTuning.GetClockBoostTable(gpu, structVersion, out var table) != NvapiTuning.NvapiOk)
        {
            deltas = [];
            return false;
        }
        deltas = new CurveDelta[255];
        for (int i = 0; i < 255; i++)
        {
            var d = table.GpuDeltas[i];
            deltas[i] = new CurveDelta(d.PointMode, d.FrequencyDeltaInkHz);
        }
        return true;
    }

    static bool ApplyPerformanceStates(IntPtr gpu, int coreDeltaKhz, int memoryDeltaKhz)
    {
        NvapiTuning.EnableOverclockedPStates(gpu);
        var info = new NvapiTuning.PerformanceStates20InfoV1
        {
            NumberOfPerformanceStates = 1,
            NumberOfClocks = 2,
            NumberOfBaseVoltages = 0
        };
        var ps = new NvapiTuning.PerformanceState20 { Id = NvapiTuning.PStateP0 };
        ps.Clocks[0] = new NvapiTuning.PerformanceStates20ClockEntryV1
        {
            DomainId = NvapiTuning.PublicClockGraphics,
            FrequencyDeltaInkHz = new NvapiTuning.PerformanceStates20ParameterDelta { DeltaValue = coreDeltaKhz }
        };
        ps.Clocks[1] = new NvapiTuning.PerformanceStates20ClockEntryV1
        {
            DomainId = NvapiTuning.PublicClockMemory,
            FrequencyDeltaInkHz = new NvapiTuning.PerformanceStates20ParameterDelta { DeltaValue = memoryDeltaKhz }
        };
        info.PerformanceStates[0] = ps;
        return NvapiTuning.SetPStates20(gpu, ref info) == NvapiTuning.NvapiOk;
    }

    static bool ApplyClockCurve(
        IntPtr gpu,
        CurveRange graphicsRange,
        CurveRange? memoryRange,
        int coreDeltaKhz,
        int memoryDeltaKhz,
        int maxCoreDeltaKhz,
        int voltageLimitMv,
        int voltageFixedMv)
    {
        bool offsetsRequested = coreDeltaKhz != 0 || memoryDeltaKhz != 0;
        int voltageMv = voltageFixedMv > 0 ? voltageFixedMv : voltageLimitMv;
        if (!TryReadCurvePoints(gpu, out var points, out int structVersion))
            return !offsetsRequested && voltageMv <= 0;
        if (!TryReadCurveDeltas(gpu, structVersion, out var currentDeltas))
            return !offsetsRequested && voltageMv <= 0;

        var plan = GraphicsCurveMath.BuildCurveDeltas(
            points, currentDeltas, graphicsRange, memoryRange, structVersion,
            coreDeltaKhz, memoryDeltaKhz, maxCoreDeltaKhz, voltageLimitMv, voltageFixedMv);
        if (!plan.Valid) return !offsetsRequested && voltageMv <= 0;

        if (NvapiTuning.SetClockBoostTable(gpu, plan.DeltasKhz, structVersion) != NvapiTuning.NvapiOk)
            return false;

        bool lockApplied = SetVoltageLock(gpu, plan.LockVoltageMicroV, plan.LockRequested);
        if (voltageMv <= 0) return plan.OffsetsApplied;
        if (plan.AnchorIndex < 0) return false;
        return plan.OffsetsApplied && (!plan.LockRequested || lockApplied);
    }

    static bool SetVoltageLock(IntPtr gpu, uint voltageMicroV, bool lockVoltage)
    {
        var lockInfo = new NvapiTuning.PrivateClockBoostLockV2 { Count = 1 };
        lockInfo.Locks[0] = new NvapiTuning.ClockBoostLock
        {
            ClockDomain = NvapiTuning.PublicClockVoltage,
            LockMode = lockVoltage ? NvapiTuning.ClockLockModeManual : NvapiTuning.ClockLockModeNone,
            VoltageInMicroV = lockVoltage ? voltageMicroV : 0
        };
        return NvapiTuning.SetClockBoostLock(gpu, ref lockInfo) == NvapiTuning.NvapiOk;
    }

    /// After Ranges.
    GraphicsTune ReadCurrent(IntPtr gpu)
    {
        int core = 0, memory = 0, voltageLock = 0, voltageCap = 0;
        var (graphicsRange, memoryRange) = GetCurveRanges(gpu);
        if (graphicsRange is { } gr && TryReadCurvePoints(gpu, out var points, out int ver) && TryReadCurveDeltas(gpu, ver, out var deltas))
        {
            core = (GraphicsCurveMath.ReadSettableDeltaMhz(deltas, gr) ?? 0) / GraphicsCurveMath.ComputeClockMultiplier(ver, gr.MaxKhz, (Ranges.CoreMhz?.Max ?? 0) * 1000);
            if (memoryRange is { } mr)
                memory = GraphicsCurveMath.ReadSettableDeltaMhz(deltas, mr) ?? 0;
            voltageCap = GraphicsCurveMath.ReadVoltageCapMv(points, deltas, gr);
        }
        else if (NvapiTuning.GetPStates20(gpu, out var info) == NvapiTuning.NvapiOk)
        {
            uint pCount = Math.Min(info.NumberOfPerformanceStates, 16u);
            uint cCount = Math.Min(info.NumberOfClocks, 8u);
            for (int p = 0; p < pCount; p++)
            {
                var ps = info.PerformanceStates[p];
                if (ps.Id != NvapiTuning.PStateP0) continue;
                for (int c = 0; c < cCount; c++)
                {
                    var clk = ps.Clocks[c];
                    if (clk.DomainId == NvapiTuning.PublicClockGraphics) core = clk.FrequencyDeltaInkHz.DeltaValue / 1000;
                    else if (clk.DomainId == NvapiTuning.PublicClockMemory) memory = clk.FrequencyDeltaInkHz.DeltaValue / 1000;
                }
                break;
            }
        }

        if (NvapiTuning.GetClockBoostLock(gpu, NvapiTuning.PublicClockVoltage, out var lockInfo) == NvapiTuning.NvapiOk &&
            lockInfo.Count > 0 && lockInfo.Locks[0].LockMode == NvapiTuning.ClockLockModeManual)
        {
            voltageLock = (int)(lockInfo.Locks[0].VoltageInMicroV / 1000);
        }

        return new GraphicsTune(core, memory, voltageCap, voltageLock);
    }
}
