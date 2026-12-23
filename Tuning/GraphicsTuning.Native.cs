// Ported from Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b)
// and NvAPIWrapper (https://github.com/LenovoLegionToolkit-Team/NvAPIWrapper at e6758b9a, LGPL-3.0).
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FileExplorer.GraphicsCards;

namespace FileExplorer.Tuning;

internal static unsafe class NvapiTuning
{
    internal const int NvapiOk = 0;

    internal const uint PublicClockGraphics = 0;
    internal const uint PublicClockMemory = 4;
    internal const uint PublicClockVoltage = 6; // PrivateClockBoostLockV2.cs: Domain 6
    internal const uint PStateP0 = 0;
    internal const uint ClockLockModeNone = 0;   // ClockLockMode.cs
    internal const uint ClockLockModeManual = 3; // ClockLockMode.cs

    // Exact function IDs from NvAPIWrapper/Native/Helpers/FunctionId.cs (e6758b9a).
    internal const uint IdGetPstates20 = 0x6FF81213;
    internal const uint IdSetPstates20 = 0x0F4DAE6B;
    internal const uint IdEnableOverclockedPStates = 0xB23B70EE;
    internal const uint IdGetClockBoostRanges = 0x64B43A6A;
    internal const uint IdGetClockBoostMask = 0x507B4B59;
    internal const uint IdGetClockBoostTable = 0x23F1B133;
    internal const uint IdSetClockBoostTable = 0x0733E009;
    internal const uint IdGetClientClkVFPointsStatus = 0x21537AD4;
    internal const uint IdGetClockBoostLock = 0xE440B867;
    internal const uint IdSetClockBoostLock = 0x39442CFB;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetPstates20Delegate(IntPtr gpu, ref PerformanceStates20InfoV1 info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvSetPstates20Delegate(IntPtr gpu, ref PerformanceStates20InfoV1 info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvEnableOverclockedPStatesDelegate(IntPtr gpu);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetClockBoostRangesDelegate(IntPtr gpu, ref PrivateClockBoostRangesV1 ranges);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetClockBoostMaskDelegate(IntPtr gpu, ref PrivateClockBoostMasksV1 masks);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetClockBoostTableDelegate(IntPtr gpu, ref PrivateClockBoostTableV1 table);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvSetClockBoostTableDelegate(IntPtr gpu, ref PrivateClockBoostTableV1 table);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetClientClkVFPointsStatusDelegate(IntPtr gpu, ref PrivateClientClkVFPointsStatusV1 status);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvGetClockBoostLockDelegate(IntPtr gpu, ref PrivateClockBoostLockV2 lockInfo);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvSetClockBoostLockDelegate(IntPtr gpu, ref PrivateClockBoostLockV2 lockInfo);

    // PerformanceStates20ParameterDelta.cs (12 bytes)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct PerformanceStates20ParameterDelta
    {
        public int DeltaValue;
        public int Minimum;
        public int Maximum;
    }

    // PerformanceStates20ClockEntryV1.cs (44 bytes)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct PerformanceStates20ClockEntryV1
    {
        public uint DomainId;
        public uint ClockType;
        public uint Flags;
        public PerformanceStates20ParameterDelta FrequencyDeltaInkHz;
        public uint Dep0;
        public uint Dep1;
        public uint Dep2;
        public uint Dep3;
        public uint Dep4;
    }

    // PerformanceStates20BaseVoltageEntryV1.cs (24 bytes)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct PerformanceStates20BaseVoltageEntryV1
    {
        public uint DomainId;
        public uint Flags;
        public uint Value;
        public PerformanceStates20ParameterDelta ValueDelta;
    }

    [InlineArray(8)]
    internal struct ClockEntryArray8 { private PerformanceStates20ClockEntryV1 _e0; }

    [InlineArray(4)]
    internal struct VoltageEntryArray4 { private PerformanceStates20BaseVoltageEntryV1 _e0; }

    // PerformanceStates20InfoV1.cs: PerformanceState20 (456 bytes)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct PerformanceState20
    {
        public uint Id;
        public uint Flags;
        public ClockEntryArray8 Clocks;
        public VoltageEntryArray4 BaseVoltages;
    }

    [InlineArray(16)]
    internal struct PerformanceStateArray16 { private PerformanceState20 _e0; }

    // PerformanceStates20InfoV1.cs (20 + 16 * 456 = 7316 bytes, version 1)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct PerformanceStates20InfoV1
    {
        public uint Version;
        public uint Flags;
        public uint NumberOfPerformanceStates;
        public uint NumberOfClocks;
        public uint NumberOfBaseVoltages;
        public PerformanceStateArray16 PerformanceStates;
    }

    // PrivateClockBoostRangesV1.cs: ClockBoostRange (18 * 4 = 72 bytes)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct ClockBoostRange
    {
        public uint Unknown1;
        public uint ClockDomain;
        public uint Unknown2;
        public uint Unknown3;
        public uint Unknown4;
        public uint Unknown5;
        public uint Unknown6;
        public uint Unknown7;
        public uint Unknown8;
        public uint Unknown9;
        public int RangeMaximumInkHz;
        public int RangeMinimumInkHz;
        public int PointIndexRange;
        public uint Unknown10;
        public uint Unknown11;
        public uint Unknown12;
        public uint Unknown13;
        public uint Unknown14;

        public byte FirstPointIndex => (byte)(PointIndexRange & 0xFF);
        public byte LastPointIndex => (byte)((PointIndexRange >> 8) & 0xFF);
    }

    [InlineArray(32)]
    internal struct ClockBoostRangeArray32 { private ClockBoostRange _e0; }

    // PrivateClockBoostRangesV1.cs (4 + 4 + 32 + 32 * 72 = 2344 bytes, version 1)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct PrivateClockBoostRangesV1
    {
        public uint Version;
        public uint ClockDomainMask;
        public fixed uint Unknown[8];
        public ClockBoostRangeArray32 ClockBoostRanges;
    }

    // PrivateClockBoostMasksV1.cs: ClockBoostMask (6 * 4 = 24 bytes)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct ClockBoostMask
    {
        public uint Unknown;
        public uint Unknown2;
        public uint Unknown3;
        public uint Unknown4;
        public int MemoryDelta;
        public int GpuDelta;
    }

    [InlineArray(255)]
    internal struct ClockBoostMaskArray255 { private ClockBoostMask _e0; }

    // PrivateClockBoostMasksV1.cs (4 + 32 + 32 + 255 * 24 = 6188 bytes, version 1)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct PrivateClockBoostMasksV1
    {
        public uint Version;
        public fixed uint Masks[8];
        public fixed uint Unknown1[8];
        public ClockBoostMaskArray255 ClockBoostMasks;
    }

    // PrivateClockBoostTableV1.cs: GPUDelta (9 * 4 = 36 bytes)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct GPUDelta
    {
        public uint PointMode; // _Unknown1: non-zero means driver-owned point
        public uint Unknown2;
        public uint Unknown3;
        public uint Unknown4;
        public uint Unknown5;
        public int FrequencyDeltaInkHz;
        public uint Unknown7;
        public uint Unknown8;
        public uint Unknown9;
    }

    [InlineArray(255)]
    internal struct GPUDeltaArray255 { private GPUDelta _e0; }

    // PrivateClockBoostTableV1.cs (4 + 32 + 32 + 255 * 36 = 9248 bytes, version 1 or 2)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct PrivateClockBoostTableV1
    {
        public uint Version;
        public fixed uint Masks[8];
        public fixed uint Unknown1[8];
        public GPUDeltaArray255 GpuDeltas;
    }

    // PrivateClientClkVFPointsStatusV1.cs: VFPoint (7 * 4 = 28 bytes)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct VFPoint
    {
        public uint FrequencyInkHz;
        public uint VoltageInMicroV;
        public uint Reserved1;
        public uint Reserved2;
        public uint Reserved3;
        public uint Reserved4;
        public uint Reserved5;
    }

    [InlineArray(254)]
    internal struct VFPointArray254 { private VFPoint _e0; }

    // PrivateClientClkVFPointsStatusV1.cs (4 + 68 + 254 * 28 + 24 = 7208 bytes, version 1 or 2)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct PrivateClientClkVFPointsStatusV1
    {
        public uint Version;
        public fixed uint ReservedHeader[17];
        public VFPointArray254 Points;
        public fixed uint ReservedTrailing[6];
    }

    // PrivateClockBoostLockV2.cs: ClockBoostLock (6 * 4 = 24 bytes)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct ClockBoostLock
    {
        public uint ClockDomain;
        public uint Mode;
        public uint LockMode;
        public uint Value;
        public uint VoltageInMicroV;
        public uint Flag;
    }

    [InlineArray(32)]
    internal struct ClockBoostLockArray32 { private ClockBoostLock _e0; }

    // PrivateClockBoostLockV2.cs (4 + 4 + 4 + 32 * 24 = 780 bytes, version 2)
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct PrivateClockBoostLockV2
    {
        public uint Version;
        public uint Unknown;
        public uint Count;
        public ClockBoostLockArray32 Locks;
    }

    static readonly object Gate = new();
    static bool resolved;
    static NvGetPstates20Delegate fnGetPstates20;
    static NvSetPstates20Delegate fnSetPstates20;
    static NvEnableOverclockedPStatesDelegate fnEnableOcPStates;
    static NvGetClockBoostRangesDelegate fnGetRanges;
    static NvGetClockBoostMaskDelegate fnGetMask;
    static NvGetClockBoostTableDelegate fnGetTable;
    static NvSetClockBoostTableDelegate fnSetTable;
    static NvGetClientClkVFPointsStatusDelegate fnGetVfPoints;
    static NvGetClockBoostLockDelegate fnGetLock;
    static NvSetClockBoostLockDelegate fnSetLock;

    internal static bool EnsureResolved()
    {
        lock (Gate)
        {
            if (resolved) return true;
            if (!NvapiNative.EnsureInitialized()) return false;
            fnGetPstates20 = NvapiNative.Function<NvGetPstates20Delegate>(IdGetPstates20);
            fnSetPstates20 = NvapiNative.Function<NvSetPstates20Delegate>(IdSetPstates20);
            fnEnableOcPStates = NvapiNative.Function<NvEnableOverclockedPStatesDelegate>(IdEnableOverclockedPStates);
            fnGetRanges = NvapiNative.Function<NvGetClockBoostRangesDelegate>(IdGetClockBoostRanges);
            fnGetMask = NvapiNative.Function<NvGetClockBoostMaskDelegate>(IdGetClockBoostMask);
            fnGetTable = NvapiNative.Function<NvGetClockBoostTableDelegate>(IdGetClockBoostTable);
            fnSetTable = NvapiNative.Function<NvSetClockBoostTableDelegate>(IdSetClockBoostTable);
            fnGetVfPoints = NvapiNative.Function<NvGetClientClkVFPointsStatusDelegate>(IdGetClientClkVFPointsStatus);
            fnGetLock = NvapiNative.Function<NvGetClockBoostLockDelegate>(IdGetClockBoostLock);
            fnSetLock = NvapiNative.Function<NvSetClockBoostLockDelegate>(IdSetClockBoostLock);
            return resolved = true;
        }
    }

    internal static bool TryGetGpu(out IntPtr gpu, out bool isLaptop) => NvapiNative.TryGetGpu(out gpu, out isLaptop) && EnsureResolved();

    internal static uint MakeVersion(int version, int size) => ((uint)version << 16) | (uint)size;

    internal static int GetPStates20(IntPtr gpu, out PerformanceStates20InfoV1 info)
    {
        info = new PerformanceStates20InfoV1 { Version = MakeVersion(1, sizeof(PerformanceStates20InfoV1)) };
        return fnGetPstates20 == null ? -1 : fnGetPstates20(gpu, ref info);
    }

    internal static int SetPStates20(IntPtr gpu, ref PerformanceStates20InfoV1 info)
    {
        info.Version = MakeVersion(1, sizeof(PerformanceStates20InfoV1));
        return fnSetPstates20 == null ? -1 : fnSetPstates20(gpu, ref info);
    }

    internal static int EnableOverclockedPStates(IntPtr gpu) =>
        fnEnableOcPStates == null ? -1 : fnEnableOcPStates(gpu);

    internal static int GetClockBoostRanges(IntPtr gpu, out PrivateClockBoostRangesV1 ranges)
    {
        ranges = new PrivateClockBoostRangesV1 { Version = MakeVersion(1, sizeof(PrivateClockBoostRangesV1)) };
        return fnGetRanges == null ? -1 : fnGetRanges(gpu, ref ranges);
    }

    internal static int GetClockBoostMask(IntPtr gpu, out PrivateClockBoostMasksV1 masks)
    {
        masks = new PrivateClockBoostMasksV1 { Version = MakeVersion(1, sizeof(PrivateClockBoostMasksV1)) };
        return fnGetMask == null ? -1 : fnGetMask(gpu, ref masks);
    }

    // GPUApi.Performance.cs: GetClockBoostTable copies _Masks and _Unknown1 from GetClockBoostMask first.
    internal static int GetClockBoostTable(IntPtr gpu, int structVersion, out PrivateClockBoostTableV1 table)
    {
        table = new PrivateClockBoostTableV1 { Version = MakeVersion(structVersion, sizeof(PrivateClockBoostTableV1)) };
        if (fnGetTable == null) return -1;
        int maskStatus = GetClockBoostMask(gpu, out var mask);
        if (maskStatus != NvapiOk) return maskStatus;
        for (int i = 0; i < 8; i++)
        {
            table.Masks[i] = mask.Masks[i];
            table.Unknown1[i] = mask.Unknown1[i];
        }
        return fnGetTable(gpu, ref table);
    }

    // GPUApi.Performance.cs: SetClockBoostTable reads current table first and preserves non-zero PointMode entries.
    internal static int SetClockBoostTable(IntPtr gpu, int[] deltasKhz, int structVersion)
    {
        if (fnSetTable == null || deltasKhz == null) return -1;
        int readStatus = GetClockBoostTable(gpu, structVersion, out var table);
        if (readStatus != NvapiOk) return readStatus;
        table.Version = MakeVersion(structVersion, sizeof(PrivateClockBoostTableV1));
        int count = Math.Min(deltasKhz.Length, 255);
        for (int i = 0; i < count; i++)
        {
            var entry = table.GpuDeltas[i];
            if (entry.PointMode == 0)
            {
                entry.FrequencyDeltaInkHz = deltasKhz[i];
                table.GpuDeltas[i] = entry;
            }
        }
        return fnSetTable(gpu, ref table);
    }

    // GPUApi.Performance.cs: GetClientClkVFPointsStatus copies _Masks[0..7] and _Unknown1[0..7] into _ReservedHeader[0..15].
    internal static int GetClientClkVFPointsStatus(IntPtr gpu, int structVersion, out PrivateClientClkVFPointsStatusV1 status)
    {
        status = new PrivateClientClkVFPointsStatusV1 { Version = MakeVersion(structVersion, sizeof(PrivateClientClkVFPointsStatusV1)) };
        if (fnGetVfPoints == null) return -1;
        int maskStatus = GetClockBoostMask(gpu, out var mask);
        if (maskStatus != NvapiOk) return maskStatus;
        for (int i = 0; i < 8; i++)
        {
            status.ReservedHeader[i] = mask.Masks[i];
            status.ReservedHeader[8 + i] = mask.Unknown1[i];
        }
        return fnGetVfPoints(gpu, ref status);
    }

    internal static int GetClockBoostLock(IntPtr gpu, uint clockDomain, out PrivateClockBoostLockV2 lockInfo)
    {
        lockInfo = new PrivateClockBoostLockV2
        {
            Version = MakeVersion(2, sizeof(PrivateClockBoostLockV2)),
            Count = 1
        };
        lockInfo.Locks[0] = new ClockBoostLock { ClockDomain = clockDomain, LockMode = ClockLockModeNone };
        return fnGetLock == null ? -1 : fnGetLock(gpu, ref lockInfo);
    }

    internal static int SetClockBoostLock(IntPtr gpu, ref PrivateClockBoostLockV2 lockInfo)
    {
        lockInfo.Version = MakeVersion(2, sizeof(PrivateClockBoostLockV2));
        return fnSetLock == null ? -1 : fnSetLock(gpu, ref lockInfo);
    }

    internal static (string Name, int Actual, int Expected)[] CheckStructSizes() =>
    [
        ("PerformanceStates20ParameterDelta", sizeof(PerformanceStates20ParameterDelta), 12),
        ("PerformanceStates20ClockEntryV1", sizeof(PerformanceStates20ClockEntryV1), 44),
        ("PerformanceStates20BaseVoltageEntryV1", sizeof(PerformanceStates20BaseVoltageEntryV1), 24),
        ("PerformanceState20", sizeof(PerformanceState20), 456),
        ("PerformanceStates20InfoV1", sizeof(PerformanceStates20InfoV1), 7316),
        ("ClockBoostRange", sizeof(ClockBoostRange), 72),
        ("PrivateClockBoostRangesV1", sizeof(PrivateClockBoostRangesV1), 2344),
        ("ClockBoostMask", sizeof(ClockBoostMask), 24),
        ("PrivateClockBoostMasksV1", sizeof(PrivateClockBoostMasksV1), 6188),
        ("GPUDelta", sizeof(GPUDelta), 36),
        ("PrivateClockBoostTableV1", sizeof(PrivateClockBoostTableV1), 9248),
        ("VFPoint", sizeof(VFPoint), 28),
        ("PrivateClientClkVFPointsStatusV1", sizeof(PrivateClientClkVFPointsStatusV1), 7208),
        ("ClockBoostLock", sizeof(ClockBoostLock), 24),
        ("PrivateClockBoostLockV2", sizeof(PrivateClockBoostLockV2), 780),
    ];
}
