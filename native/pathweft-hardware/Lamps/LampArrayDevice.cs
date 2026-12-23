// LN-16 (docs/LENOVO.md): HID LampArray devices (HID Usage Tables 1.6, Lighting and Illumination Page 0x59;
// Microsoft Dynamic Lighting devices specification; github.com/microsoft/ArduinoHidForWindows LampArrayReportDescriptor.h).
// after Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// Controllers/LampArrayController.cs.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Pathweft.Hardware.Lamps;

internal readonly record struct LampRgb(byte R, byte G, byte B);

internal readonly record struct HidField(int Bit, int Size);

internal sealed record LampInfo(
    int Index,
    double X,
    double Y,
    double Z,
    uint Purposes,
    uint UpdateLatencyUs,
    int RedLevels,
    int GreenLevels,
    int BlueLevels,
    int IntensityLevels,
    bool IsProgrammable,
    ushort InputBinding);

internal sealed record LampArrayAttributes(
    int LampCount,
    uint WidthUm,
    uint HeightUm,
    uint DepthUm,
    string Kind,
    uint MinUpdateIntervalUs);

internal sealed record LampDeviceDescriptor(
    string Path,
    ushort VendorId,
    ushort ProductId,
    string Name,
    LampArrayAttributes Attributes,
    LampInfo[] Lamps);

internal interface ILampArrayDevice : IDisposable
{
    LampArrayAttributes Attributes { get; }
    LampInfo[] Lamps { get; }
    bool SetAutonomousMode(bool autonomous);
    bool SetColours(LampRgb[] colours);
}

internal interface ILampArrayDiscovery
{
    List<LampDeviceDescriptor> Discover();
    ILampArrayDevice Open(LampDeviceDescriptor descriptor);
}

internal sealed class RealLampArrayDiscovery : ILampArrayDiscovery
{
    internal const ushort LightingPage = 0x59;
    internal const ushort UsageLampArray = 0x01;
    internal const ushort UsageLampArrayAttributesReport = 0x02;
    internal const ushort UsageLampCount = 0x03;
    internal const ushort UsageBoundingBoxWidth = 0x04;
    internal const ushort UsageBoundingBoxHeight = 0x05;
    internal const ushort UsageBoundingBoxDepth = 0x06;
    internal const ushort UsageLampArrayKind = 0x07;
    internal const ushort UsageMinUpdateInterval = 0x08;
    internal const ushort UsageLampAttributesRequestReport = 0x20;
    internal const ushort UsageLampId = 0x21;
    internal const ushort UsageLampAttributesResponseReport = 0x22;
    internal const ushort UsagePositionX = 0x23;
    internal const ushort UsagePositionY = 0x24;
    internal const ushort UsagePositionZ = 0x25;
    internal const ushort UsageLampPurposes = 0x26;
    internal const ushort UsageUpdateLatency = 0x27;
    internal const ushort UsageRedLevelCount = 0x28;
    internal const ushort UsageGreenLevelCount = 0x29;
    internal const ushort UsageBlueLevelCount = 0x2A;
    internal const ushort UsageIntensityLevelCount = 0x2B;
    internal const ushort UsageIsProgrammable = 0x2C;
    internal const ushort UsageInputBinding = 0x2D;
    internal const ushort UsageLampMultiUpdateReport = 0x50;
    internal const ushort UsageRedUpdateChannel = 0x51;
    internal const ushort UsageGreenUpdateChannel = 0x52;
    internal const ushort UsageBlueUpdateChannel = 0x53;
    internal const ushort UsageIntensityUpdateChannel = 0x54;
    internal const ushort UsageLampUpdateFlags = 0x55;
    internal const ushort UsageLampRangeUpdateReport = 0x60;
    internal const ushort UsageLampIdStart = 0x61;
    internal const ushort UsageLampIdEnd = 0x62;
    internal const ushort UsageLampArrayControlReport = 0x70;
    internal const ushort UsageAutonomousMode = 0x71;

    private readonly Dictionary<string, LampDeviceDescriptor> cache = new(StringComparer.OrdinalIgnoreCase);

    public List<LampDeviceDescriptor> Discover()
    {
        var found = new List<LampDeviceDescriptor>();
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string path in HidNative.HidPaths())
        {
            present.Add(path);
            if (cache.TryGetValue(path, out var cached))
            {
                found.Add(cached);
                continue;
            }

            // Open with access 0 first to inspect caps without touching non-LampArray HID devices.
            bool isLampArray = false;
            using (var probe = HidNative.CreateFile(path, 0, HidNative.FileShareReadWrite, IntPtr.Zero, HidNative.OpenExisting, 0, IntPtr.Zero))
            {
                if (!probe.IsInvalid && HidNative.HidD_GetPreparsedData(probe, out IntPtr preparsed))
                {
                    try
                    {
                        isLampArray = HidNative.TryGetCaps(preparsed, out var caps)
                            && caps.UsagePage == LightingPage && caps.Usage == UsageLampArray;
                    }
                    finally { HidNative.HidD_FreePreparsedData(preparsed); }
                }
            }
            if (!isLampArray) continue;

            using var handle = HidNative.CreateFile(path, HidNative.GenericRead, HidNative.FileShareReadWrite, IntPtr.Zero, HidNative.OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid) continue;
            if (!HidNative.HidD_GetPreparsedData(handle, out IntPtr data)) continue;
            try
            {
                if (!HidNative.TryGetCaps(data, out var caps)) continue;
                var layout = HidLampLayout.Inspect(data, caps);
                if (layout == null) continue;
                var attrs = new HidNative.HidAttributes { Size = Marshal.SizeOf<HidNative.HidAttributes>() };
                if (!HidNative.HidD_GetAttributes(handle, ref attrs)) continue;
                string name = ProductName(HidNative.GetProductString(handle), path) ?? $"Light device ({attrs.VendorId:X4}:{attrs.ProductId:X4})";
                if (!HidLampProtocol.ReadAttributes(handle, data, layout, out var arrayAttrs)) continue;
                if (!HidLampProtocol.ReadLamps(handle, data, layout, arrayAttrs.LampCount, out var lamps)) continue;
                var desc = new LampDeviceDescriptor(path, attrs.VendorId, attrs.ProductId, name, arrayAttrs, lamps);
                cache[path] = desc;
                found.Add(desc);
            }
            finally { HidNative.HidD_FreePreparsedData(data); }
        }

        foreach (string gone in cache.Keys.Where(k => !present.Contains(k)).ToList())
            cache.Remove(gone);

        return found;
    }

    /// LN-18: a light device that a program offers through Windows' virtual HID driver carries that driver's name; the device
    /// above it, the mouse or keyboard itself, has reported its own.
    internal static string ProductName(string reported, string path, Func<string, string> above = null) =>
        reported != null && !reported.Contains("VHF", StringComparison.Ordinal) ? reported : (above ?? HidNative.ReportedNameAbove)(path);

    public ILampArrayDevice Open(LampDeviceDescriptor descriptor)
    {
        var handle = HidNative.CreateFile(descriptor.Path, HidNative.GenericRead | HidNative.GenericWrite, HidNative.FileShareReadWrite, IntPtr.Zero, HidNative.OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid) throw new IOException($"Could not open light device (error {Marshal.GetLastPInvokeError()}).");
        if (!HidNative.HidD_GetPreparsedData(handle, out IntPtr preparsed))
        {
            handle.Dispose();
            throw new IOException("Could not read HID preparsed data for light device.");
        }
        if (!HidNative.TryGetCaps(preparsed, out var caps) || HidLampLayout.Inspect(preparsed, caps) is not { } layout)
        {
            HidNative.HidD_FreePreparsedData(preparsed);
            handle.Dispose();
            throw new IOException("Light device is missing required HID LampArray reports.");
        }
        var device = new RealLampArrayDevice(handle, preparsed, layout, descriptor.Attributes, descriptor.Lamps);
        if (!device.SetAutonomousMode(false))
        {
            device.Dispose();
            throw new IOException("Light device refused host control.");
        }
        return device;
    }

    internal static string KindName(uint kind) => kind switch
    {
        1 => "keyboard",
        2 => "mouse",
        3 => "game_controller",
        4 => "peripheral",
        5 => "scene",
        6 => "notification",
        7 => "chassis",
        8 => "wearable",
        9 => "furniture",
        10 => "art",
        _ => "other",
    };
}

internal sealed class HidLampLayout
{
    public int FeatureLength { get; init; }
    public byte AttributesReportId { get; init; }
    public byte RequestReportId { get; init; }
    public byte ResponseReportId { get; init; }
    public byte MultiUpdateReportId { get; init; }
    public byte RangeUpdateReportId { get; init; }
    public byte ControlReportId { get; init; }

    public HidField MultiLampCount { get; init; }
    public HidField MultiFlags { get; init; }
    public HidField[] MultiLampId { get; init; } = [];
    public HidField[] MultiRed { get; init; } = [];
    public HidField[] MultiGreen { get; init; } = [];
    public HidField[] MultiBlue { get; init; } = [];
    public HidField[] MultiIntensity { get; init; } = [];
    public int MultiCapacity => Math.Min(MultiLampId.Length, Math.Min(MultiRed.Length, Math.Min(MultiGreen.Length, Math.Min(MultiBlue.Length, MultiIntensity.Length))));

    public HidField? RangeFlags { get; init; }
    public HidField? RangeStart { get; init; }
    public HidField? RangeEnd { get; init; }
    public HidField? RangeRed { get; init; }
    public HidField? RangeGreen { get; init; }
    public HidField? RangeBlue { get; init; }
    public HidField? RangeIntensity { get; init; }
    public bool HasRange => RangeUpdateReportId != 0 && RangeFlags != null && RangeStart != null && RangeEnd != null
        && RangeRed != null && RangeGreen != null && RangeBlue != null && RangeIntensity != null;

    public static HidLampLayout Inspect(IntPtr preparsed, HidNative.HidCaps caps)
    {
        if (caps.FeatureReportByteLength <= 1 || caps.NumberFeatureValueCaps == 0) return null;
        var values = HidNative.GetFeatureValueCaps(preparsed, caps.NumberFeatureValueCaps);
        if (values == null) return null;

        byte attrId = 0, reqId = 0, respId = 0, multiId = 0, rangeId = 0, ctrlId = 0;
        HidField? multiCount = null, multiFlags = null;
        var multiIds = new List<HidField>();
        var multiR = new List<HidField>();
        var multiG = new List<HidField>();
        var multiB = new List<HidField>();
        var multiI = new List<HidField>();

        HidField? rangeFlags = null, rangeStart = null, rangeEnd = null, rangeR = null, rangeG = null, rangeB = null, rangeI = null;
        var probe = new byte[caps.FeatureReportByteLength];

        foreach (var v in values)
        {
            if (v.UsagePage != RealLampArrayDiscovery.LightingPage || v.LinkUsagePage != RealLampArrayDiscovery.LightingPage) continue;
            switch (v.LinkUsage)
            {
                case RealLampArrayDiscovery.UsageLampArrayAttributesReport: attrId = v.ReportID; break;
                case RealLampArrayDiscovery.UsageLampAttributesRequestReport: reqId = v.ReportID; break;
                case RealLampArrayDiscovery.UsageLampAttributesResponseReport: respId = v.ReportID; break;
                case RealLampArrayDiscovery.UsageLampArrayControlReport: ctrlId = v.ReportID; break;
                case RealLampArrayDiscovery.UsageLampMultiUpdateReport:
                    multiId = v.ReportID;
                    if (!ProbeCap(preparsed, v, probe, out var mFields)) return null;
                    foreach (var (usage, field) in mFields)
                    {
                        switch (usage)
                        {
                            case RealLampArrayDiscovery.UsageLampCount: multiCount = field; break;
                            case RealLampArrayDiscovery.UsageLampUpdateFlags: multiFlags = field; break;
                            case RealLampArrayDiscovery.UsageLampId: multiIds.Add(field); break;
                            case RealLampArrayDiscovery.UsageRedUpdateChannel: multiR.Add(field); break;
                            case RealLampArrayDiscovery.UsageGreenUpdateChannel: multiG.Add(field); break;
                            case RealLampArrayDiscovery.UsageBlueUpdateChannel: multiB.Add(field); break;
                            case RealLampArrayDiscovery.UsageIntensityUpdateChannel: multiI.Add(field); break;
                        }
                    }
                    break;
                case RealLampArrayDiscovery.UsageLampRangeUpdateReport:
                    rangeId = v.ReportID;
                    if (!ProbeCap(preparsed, v, probe, out var rFields)) return null;
                    foreach (var (usage, field) in rFields)
                    {
                        switch (usage)
                        {
                            case RealLampArrayDiscovery.UsageLampUpdateFlags: rangeFlags = field; break;
                            case RealLampArrayDiscovery.UsageLampIdStart: rangeStart = field; break;
                            case RealLampArrayDiscovery.UsageLampIdEnd: rangeEnd = field; break;
                            case RealLampArrayDiscovery.UsageRedUpdateChannel: rangeR = field; break;
                            case RealLampArrayDiscovery.UsageGreenUpdateChannel: rangeG = field; break;
                            case RealLampArrayDiscovery.UsageBlueUpdateChannel: rangeB = field; break;
                            case RealLampArrayDiscovery.UsageIntensityUpdateChannel: rangeI = field; break;
                        }
                    }
                    break;
            }
        }

        multiIds.Sort((a, b) => a.Bit.CompareTo(b.Bit));
        multiR.Sort((a, b) => a.Bit.CompareTo(b.Bit));
        multiG.Sort((a, b) => a.Bit.CompareTo(b.Bit));
        multiB.Sort((a, b) => a.Bit.CompareTo(b.Bit));
        multiI.Sort((a, b) => a.Bit.CompareTo(b.Bit));

        if (attrId == 0 || reqId == 0 || respId == 0 || multiId == 0 || ctrlId == 0 || multiCount == null || multiFlags == null)
            return null;

        var layout = new HidLampLayout
        {
            FeatureLength = caps.FeatureReportByteLength,
            AttributesReportId = attrId,
            RequestReportId = reqId,
            ResponseReportId = respId,
            MultiUpdateReportId = multiId,
            RangeUpdateReportId = rangeId,
            ControlReportId = ctrlId,
            MultiLampCount = multiCount.Value,
            MultiFlags = multiFlags.Value,
            MultiLampId = multiIds.ToArray(),
            MultiRed = multiR.ToArray(),
            MultiGreen = multiG.ToArray(),
            MultiBlue = multiB.ToArray(),
            MultiIntensity = multiI.ToArray(),
            RangeFlags = rangeFlags,
            RangeStart = rangeStart,
            RangeEnd = rangeEnd,
            RangeRed = rangeR,
            RangeGreen = rangeG,
            RangeBlue = rangeB,
            RangeIntensity = rangeI,
        };
        return layout.MultiCapacity > 0 ? layout : null;
    }

    private static bool ProbeCap(IntPtr preparsed, HidNative.HidValueCap cap, byte[] report, out List<(ushort Usage, HidField Field)> fields)
    {
        fields = [];
        if (cap.BitSize == 0 || cap.BitSize > 32) return false;
        uint mask = cap.BitSize == 32 ? uint.MaxValue : (1u << cap.BitSize) - 1;

        if (cap.IsRange != 0)
        {
            for (ushort u = cap.UsageMin; u <= cap.UsageMax; u++)
            {
                ushort dataIndex = (ushort)(cap.DataIndexMin + (u - cap.UsageMin));
                if (!ProbeDataIndex(preparsed, cap.ReportID, dataIndex, mask, report, out int bit)) return false;
                fields.Add((u, new HidField(bit, cap.BitSize)));
            }
            return true;
        }

        if (cap.ReportCount <= 1)
        {
            if (!ProbeDataIndex(preparsed, cap.ReportID, cap.DataIndexMin, mask, report, out int bit)) return false;
            fields.Add((cap.UsageMin, new HidField(bit, cap.BitSize)));
            return true;
        }

        // ReportCount > 1: probe with HidP_SetUsageValueArray setting only element 0 to all ones.
        int arrayBytes = (cap.BitSize * cap.ReportCount + 7) / 8;
        var buf = new byte[arrayBytes];
        WriteBits(buf, 0, cap.BitSize, mask);
        Array.Clear(report);
        report[0] = cap.ReportID;
        if (HidNative.HidP_SetUsageValueArray(HidNative.ReportTypeFeature, cap.UsagePage, cap.LinkCollection, cap.UsageMin,
            buf, (ushort)buf.Length, preparsed, report, (uint)report.Length) != HidNative.HidpStatusSuccess)
            return false;
        int firstBit = FirstSetBit(report);
        if (firstBit < 8) return false;
        for (int i = 0; i < cap.ReportCount; i++)
            fields.Add((cap.UsageMin, new HidField(firstBit + i * cap.BitSize, cap.BitSize)));
        return true;
    }

    private static bool ProbeDataIndex(IntPtr preparsed, byte reportId, ushort dataIndex, uint mask, byte[] report, out int bit)
    {
        bit = -1;
        Array.Clear(report);
        report[0] = reportId;
        var data = new HidNative.HidpData[] { new() { DataIndex = dataIndex, RawValue = mask } };
        uint len = 1;
        if (HidNative.HidP_SetData(HidNative.ReportTypeFeature, data, ref len, preparsed, report, (uint)report.Length) != HidNative.HidpStatusSuccess)
            return false;
        bit = FirstSetBit(report);
        return bit >= 8;
    }

    private static int FirstSetBit(byte[] report)
    {
        for (int b = 1; b < report.Length; b++)
        {
            byte v = report[b];
            if (v == 0) continue;
            for (int k = 0; k < 8; k++)
                if ((v & (1 << k)) != 0) return b * 8 + k;
        }
        return -1;
    }

    /// Writes `size` bits (1..32) of `value` LSB-first at bit offset `bit` in `report`.
    internal static void WriteBits(byte[] report, int bit, int size, uint value)
    {
        if (size < 32) value = Math.Min(value, (1u << size) - 1);
        for (int i = 0; i < size; i++)
        {
            int pos = bit + i;
            int byteIndex = pos >> 3;
            int bitIndex = pos & 7;
            if (byteIndex >= report.Length) break;
            if (((value >> i) & 1u) != 0) report[byteIndex] |= (byte)(1 << bitIndex);
            else report[byteIndex] &= (byte)~(1 << bitIndex);
        }
    }

    /// A level count is the highest value: Microsoft's reference declares 255 and takes 0 to 255, and 1 is on or off.
    internal static uint Scale(byte channel, int levels) => (uint)Math.Round(channel * (double)Math.Max(1, levels) / 255.0);

    internal static uint Intensity(LampRgb c, int levels) => (c.R | c.G | c.B) == 0 ? 0u : (uint)Math.Max(1, levels);

    internal static void BuildRangeReport(HidLampLayout layout, LampInfo first, int lampCount, LampRgb c, byte[] report)
    {
        Array.Clear(report);
        report[0] = layout.RangeUpdateReportId;
        WriteBits(report, layout.RangeFlags!.Value.Bit, layout.RangeFlags.Value.Size, 1);
        WriteBits(report, layout.RangeStart!.Value.Bit, layout.RangeStart.Value.Size, 0);
        WriteBits(report, layout.RangeEnd!.Value.Bit, layout.RangeEnd.Value.Size, (uint)(lampCount - 1));
        WriteBits(report, layout.RangeRed!.Value.Bit, layout.RangeRed.Value.Size, Scale(c.R, first.RedLevels));
        WriteBits(report, layout.RangeGreen!.Value.Bit, layout.RangeGreen.Value.Size, Scale(c.G, first.GreenLevels));
        WriteBits(report, layout.RangeBlue!.Value.Bit, layout.RangeBlue.Value.Size, Scale(c.B, first.BlueLevels));
        WriteBits(report, layout.RangeIntensity!.Value.Bit, layout.RangeIntensity.Value.Size, Intensity(c, first.IntensityLevels));
    }

    internal static void BuildMultiReport(HidLampLayout layout, LampInfo[] lamps, LampRgb[] colours, int offset, int count, bool last, byte[] report)
    {
        Array.Clear(report);
        report[0] = layout.MultiUpdateReportId;
        WriteBits(report, layout.MultiLampCount.Bit, layout.MultiLampCount.Size, (uint)count);
        WriteBits(report, layout.MultiFlags.Bit, layout.MultiFlags.Size, last ? 1u : 0u);
        for (int i = 0; i < count; i++)
        {
            int idx = offset + i;
            var c = colours[idx];
            var l = lamps[idx];
            WriteBits(report, layout.MultiLampId[i].Bit, layout.MultiLampId[i].Size, (uint)idx);
            WriteBits(report, layout.MultiRed[i].Bit, layout.MultiRed[i].Size, Scale(c.R, l.RedLevels));
            WriteBits(report, layout.MultiGreen[i].Bit, layout.MultiGreen[i].Size, Scale(c.G, l.GreenLevels));
            WriteBits(report, layout.MultiBlue[i].Bit, layout.MultiBlue[i].Size, Scale(c.B, l.BlueLevels));
            WriteBits(report, layout.MultiIntensity[i].Bit, layout.MultiIntensity[i].Size, Intensity(c, l.IntensityLevels));
        }
    }
}

internal static class HidLampProtocol
{
    public static bool ReadAttributes(SafeFileHandle handle, IntPtr preparsed, HidLampLayout layout, out LampArrayAttributes attrs)
    {
        attrs = null;
        var report = new byte[layout.FeatureLength];
        report[0] = layout.AttributesReportId;
        if (!HidNative.HidD_GetFeature(handle, report, report.Length)) return false;
        if (!GetVal(preparsed, report, RealLampArrayDiscovery.UsageLampCount, out uint count) || count == 0 || count > 4096) return false;
        GetVal(preparsed, report, RealLampArrayDiscovery.UsageBoundingBoxWidth, out uint width);
        GetVal(preparsed, report, RealLampArrayDiscovery.UsageBoundingBoxHeight, out uint height);
        GetVal(preparsed, report, RealLampArrayDiscovery.UsageBoundingBoxDepth, out uint depth);
        GetVal(preparsed, report, RealLampArrayDiscovery.UsageLampArrayKind, out uint kind);
        GetVal(preparsed, report, RealLampArrayDiscovery.UsageMinUpdateInterval, out uint minUs);
        attrs = new((int)count, width, height, depth, RealLampArrayDiscovery.KindName(kind), minUs);
        return true;
    }

    public static bool ReadLamps(SafeFileHandle handle, IntPtr preparsed, HidLampLayout layout, int count, out LampInfo[] lamps)
    {
        lamps = new LampInfo[count];
        var req = new byte[layout.FeatureLength];
        var resp = new byte[layout.FeatureLength];
        for (int i = 0; i < count; i++)
        {
            bool ok = false;
            for (int attempt = 0; attempt < 3 && !ok; attempt++)
            {
                Array.Clear(req);
                req[0] = layout.RequestReportId;
                if (!SetVal(preparsed, req, RealLampArrayDiscovery.UsageLampId, (uint)i)) return false;
                if (!HidNative.HidD_SetFeature(handle, req, req.Length)) return false;

                Array.Clear(resp);
                resp[0] = layout.ResponseReportId;
                if (!HidNative.HidD_GetFeature(handle, resp, resp.Length)) return false;
                if (!GetVal(preparsed, resp, RealLampArrayDiscovery.UsageLampId, out uint returnedId) || returnedId != (uint)i)
                    continue;

                GetVal(preparsed, resp, RealLampArrayDiscovery.UsagePositionX, out uint x);
                GetVal(preparsed, resp, RealLampArrayDiscovery.UsagePositionY, out uint y);
                GetVal(preparsed, resp, RealLampArrayDiscovery.UsagePositionZ, out uint z);
                GetVal(preparsed, resp, RealLampArrayDiscovery.UsageLampPurposes, out uint purposes);
                GetVal(preparsed, resp, RealLampArrayDiscovery.UsageUpdateLatency, out uint latency);
                GetVal(preparsed, resp, RealLampArrayDiscovery.UsageRedLevelCount, out uint red);
                GetVal(preparsed, resp, RealLampArrayDiscovery.UsageGreenLevelCount, out uint green);
                GetVal(preparsed, resp, RealLampArrayDiscovery.UsageBlueLevelCount, out uint blue);
                GetVal(preparsed, resp, RealLampArrayDiscovery.UsageIntensityLevelCount, out uint intensity);
                GetVal(preparsed, resp, RealLampArrayDiscovery.UsageIsProgrammable, out uint prog);
                GetVal(preparsed, resp, RealLampArrayDiscovery.UsageInputBinding, out uint binding);

                lamps[i] = new(i, x / 1_000_000.0, y / 1_000_000.0, z / 1_000_000.0, purposes, latency,
                    (int)red, (int)green, (int)blue, (int)intensity, prog != 0, (ushort)binding);
                ok = true;
            }
            if (!ok) return false;
        }
        return true;
    }

    public static bool GetVal(IntPtr preparsed, byte[] report, ushort usage, out uint value)
        => HidNative.HidP_GetUsageValue(HidNative.ReportTypeFeature, RealLampArrayDiscovery.LightingPage, 0, usage, out value, preparsed, report, (uint)report.Length) == HidNative.HidpStatusSuccess;

    public static bool SetVal(IntPtr preparsed, byte[] report, ushort usage, uint value)
        => HidNative.HidP_SetUsageValue(HidNative.ReportTypeFeature, RealLampArrayDiscovery.LightingPage, 0, usage, value, preparsed, report, (uint)report.Length) == HidNative.HidpStatusSuccess;
}

internal sealed class RealLampArrayDevice : ILampArrayDevice
{
    private readonly SafeFileHandle handle;
    private IntPtr preparsed;
    private readonly HidLampLayout layout;
    private readonly byte[] report;
    private long lastUpdateStamp;
    private bool disposed;

    public LampArrayAttributes Attributes { get; }
    public LampInfo[] Lamps { get; }

    public RealLampArrayDevice(SafeFileHandle handle, IntPtr preparsed, HidLampLayout layout, LampArrayAttributes attrs, LampInfo[] lamps)
    {
        this.handle = handle;
        this.preparsed = preparsed;
        this.layout = layout;
        Attributes = attrs;
        Lamps = lamps;
        report = new byte[layout.FeatureLength];
    }

    public bool SetAutonomousMode(bool autonomous)
    {
        if (disposed) return false;
        Array.Clear(report);
        report[0] = layout.ControlReportId;
        if (!HidLampProtocol.SetVal(preparsed, report, RealLampArrayDiscovery.UsageAutonomousMode, autonomous ? 1u : 0u)) return false;
        return HidNative.HidD_SetFeature(handle, report, report.Length);
    }

    public bool SetColours(LampRgb[] colours)
    {
        if (disposed || colours.Length != Lamps.Length || colours.Length == 0) return false;
        RespectMinInterval();
        bool ok = AllEqual(colours) && layout.HasRange
            ? SendRange(colours[0])
            : SendMulti(colours);
        lastUpdateStamp = Stopwatch.GetTimestamp();
        return ok;
    }

    private void RespectMinInterval()
    {
        if (lastUpdateStamp == 0 || Attributes.MinUpdateIntervalUs == 0) return;
        double elapsedUs = Stopwatch.GetElapsedTime(lastUpdateStamp).TotalMicroseconds;
        if (elapsedUs < Attributes.MinUpdateIntervalUs)
        {
            int waitMs = (int)Math.Ceiling((Attributes.MinUpdateIntervalUs - elapsedUs) / 1000.0);
            if (waitMs > 0) Thread.Sleep(Math.Min(waitMs, 1000)); // the device's own word, within reason
        }
    }

    private static bool AllEqual(LampRgb[] colours)
    {
        var first = colours[0];
        for (int i = 1; i < colours.Length; i++)
            if (colours[i] != first) return false;
        return true;
    }

    private bool SendRange(LampRgb c)
    {
        HidLampLayout.BuildRangeReport(layout, Lamps[0], Lamps.Length, c, report);
        return HidNative.HidD_SetFeature(handle, report, report.Length);
    }

    private bool SendMulti(LampRgb[] colours)
    {
        int cap = layout.MultiCapacity;
        for (int offset = 0; offset < colours.Length; offset += cap)
        {
            int count = Math.Min(cap, colours.Length - offset);
            bool last = offset + count >= colours.Length;
            HidLampLayout.BuildMultiReport(layout, Lamps, colours, offset, count, last, report);
            if (!HidNative.HidD_SetFeature(handle, report, report.Length)) return false;
        }
        return true;
    }

    public void Dispose()
    {
        if (disposed) return;
        try { SetAutonomousMode(true); } catch (IOException) { }
        disposed = true;
        if (preparsed != IntPtr.Zero) { HidNative.HidD_FreePreparsedData(preparsed); preparsed = IntPtr.Zero; }
        handle.Dispose();
    }
}

internal static class HidNative
{
    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;
    public const uint FileShareReadWrite = 3;
    public const uint OpenExisting = 3;
    public const int ReportTypeFeature = 2;
    public const int HidpStatusSuccess = 0x00110000;

    [StructLayout(LayoutKind.Sequential)] public struct HidAttributes { public int Size; public ushort VendorId, ProductId, Version; }
    [StructLayout(LayoutKind.Sequential)] private struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] public struct HidpData { public ushort DataIndex; public ushort Reserved; public uint RawValue; }

    internal readonly record struct HidCaps(ushort Usage, ushort UsagePage, ushort InputReportByteLength, ushort OutputReportByteLength, ushort FeatureReportByteLength, ushort NumberFeatureValueCaps);

    internal readonly record struct HidValueCap(
        ushort UsagePage, byte ReportID, ushort LinkCollection, ushort LinkUsage, ushort LinkUsagePage,
        byte IsRange, ushort BitSize, ushort ReportCount, ushort UsageMin, ushort UsageMax, ushort DataIndexMin, ushort DataIndexMax);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetAttributes(SafeFileHandle device, ref HidAttributes attributes);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool HidD_GetProductString(SafeFileHandle device, byte[] buffer, int length);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_SetFeature(SafeFileHandle device, byte[] report, int length);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetFeature(SafeFileHandle device, byte[] report, int length);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] public static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, byte[] caps);
    [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int reportType, byte[] valueCaps, ref ushort length, IntPtr preparsed);
    [DllImport("hid.dll")] public static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort linkCollection, ushort usage, out uint usageValue, IntPtr preparsed, byte[] report, uint reportLength);
    [DllImport("hid.dll")] public static extern int HidP_SetUsageValue(int reportType, ushort usagePage, ushort linkCollection, ushort usage, uint usageValue, IntPtr preparsed, byte[] report, uint reportLength);
    [DllImport("hid.dll")] public static extern int HidP_SetUsageValueArray(int reportType, ushort usagePage, ushort linkCollection, ushort usage, byte[] usageValue, ushort usageValueByteLength, IntPtr preparsed, byte[] report, uint reportLength);
    [DllImport("hid.dll")] public static extern int HidP_SetData(int reportType, [In] HidpData[] dataList, ref uint dataLength, IntPtr preparsed, byte[] report, uint reportLength);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetClassDevsW")]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid guid, IntPtr enumerator, IntPtr parent, int flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid guid, uint index, ref InterfaceData data);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceData data, IntPtr detail, int size, out int required, IntPtr info);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    public static string GetProductString(SafeFileHandle device)
    {
        var buf = new byte[256];
        if (!HidD_GetProductString(device, buf, buf.Length)) return null;
        string s = System.Text.Encoding.Unicode.GetString(buf).TrimEnd('\0').Trim();
        return s.Length > 0 ? s : null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Set; public uint Id; }
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")] private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, [Out] char[] buffer, ref uint bytes, uint flags);

    /// The nearest name a device above this interface has reported over its bus (DEVPKEY_Device_BusReportedDeviceDesc), or null.
    public static string ReportedNameAbove(string path)
    {
        string id = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
        int guid = id.LastIndexOf("#{", StringComparison.Ordinal);
        if (guid > 0) id = id[..guid];
        if (CM_Locate_DevNodeW(out uint node, id.Replace('#', '\\'), 0) != 0) return null;
        for (int depth = 0; depth < 6 && CM_Get_Parent(out uint parent, node, 0) == 0; depth++)
        {
            node = parent;
            var key = new PropertyKey { Set = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), Id = 4 };
            var buffer = new char[256];
            uint bytes = (uint)buffer.Length * 2;
            if (CM_Get_DevNode_PropertyW(node, ref key, out _, buffer, ref bytes, 0) != 0) continue;
            string name = new string(buffer).Split('\0')[0].Trim();
            if (name.Length > 0) return name;
        }
        return null;
    }

    public static bool TryGetCaps(IntPtr preparsed, out HidCaps caps)
    {
        var buf = new byte[64];
        if (HidP_GetCaps(preparsed, buf) != HidpStatusSuccess) { caps = default; return false; }
        caps = new(
            BitConverter.ToUInt16(buf, 0),
            BitConverter.ToUInt16(buf, 2),
            BitConverter.ToUInt16(buf, 4),
            BitConverter.ToUInt16(buf, 6),
            BitConverter.ToUInt16(buf, 8),
            BitConverter.ToUInt16(buf, 60));
        return true;
    }

    public static List<HidValueCap> GetFeatureValueCaps(IntPtr preparsed, ushort count)
    {
        if (count == 0) return [];
        ushort len = count;
        var buf = new byte[count * 72];
        if (HidP_GetValueCaps(ReportTypeFeature, buf, ref len, preparsed) != HidpStatusSuccess) return null;
        var list = new List<HidValueCap>(len);
        for (int i = 0; i < len; i++)
        {
            int o = i * 72;
            list.Add(new(
                BitConverter.ToUInt16(buf, o + 0),
                buf[o + 2],
                BitConverter.ToUInt16(buf, o + 6),
                BitConverter.ToUInt16(buf, o + 8),
                BitConverter.ToUInt16(buf, o + 10),
                buf[o + 12],
                BitConverter.ToUInt16(buf, o + 18),
                BitConverter.ToUInt16(buf, o + 20),
                BitConverter.ToUInt16(buf, o + 56),
                BitConverter.ToUInt16(buf, o + 58),
                BitConverter.ToUInt16(buf, o + 68),
                BitConverter.ToUInt16(buf, o + 70)));
        }
        return list;
    }

    public static List<string> HidPaths()
    {
        var paths = new List<string>();
        HidD_GetHidGuid(out Guid guid);
        IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12);
        if (set == new IntPtr(-1)) return paths;
        try
        {
            var data = new InterfaceData { Size = Marshal.SizeOf<InterfaceData>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                if (size <= 0) continue;
                IntPtr detail = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(detail, 8);
                    if (SetupDiGetDeviceInterfaceDetail(set, ref data, detail, size, out _, IntPtr.Zero)
                        && Marshal.PtrToStringUni(detail + 4) is { Length: > 0 } path)
                        paths.Add(path);
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return paths;
    }
}
