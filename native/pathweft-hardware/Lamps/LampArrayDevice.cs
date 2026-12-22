// LN-16 (docs/LENOVO.md): HID LampArray devices (HID Usage Tables 1.6, Lighting and Illumination Page 0x59;
// Microsoft Dynamic Lighting devices specification).
// after Lenovo Legion Toolkit (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b):
// Controllers/LampArrayController.cs.
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Pathweft.Hardware.Lamps;

internal readonly record struct LampRgb(byte R, byte G, byte B);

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

    public List<LampDeviceDescriptor> Discover()
    {
        var found = new List<LampDeviceDescriptor>();
        foreach (string path in HidNative.HidPaths())
        {
            using var handle = HidNative.CreateFile(path, HidNative.GenericRead, HidNative.FileShareReadWrite, IntPtr.Zero, HidNative.OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid) continue;
            if (!HidNative.HidD_GetPreparsedData(handle, out IntPtr preparsed)) continue;
            try
            {
                if (!HidNative.TryGetCaps(preparsed, out var caps)) continue;
                if (caps.UsagePage != LightingPage || caps.Usage != UsageLampArray) continue;
                var layout = HidLampLayout.Inspect(preparsed, caps);
                if (layout == null) continue;
                var attrs = new HidNative.HidAttributes { Size = Marshal.SizeOf<HidNative.HidAttributes>() };
                if (!HidNative.HidD_GetAttributes(handle, ref attrs)) continue;
                string name = HidNative.GetProductString(handle) ?? $"Light device ({attrs.VendorId:X4}:{attrs.ProductId:X4})";
                if (!HidLampProtocol.ReadAttributes(handle, preparsed, layout, out var arrayAttrs)) continue;
                if (!HidLampProtocol.ReadLamps(handle, preparsed, layout, arrayAttrs.LampCount, out var lamps)) continue;
                found.Add(new(path, attrs.VendorId, attrs.ProductId, name, arrayAttrs, lamps));
            }
            finally { HidNative.HidD_FreePreparsedData(preparsed); }
        }
        return found;
    }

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
    public int MultiCapacity { get; init; }
    public int MultiLampIdBitSize { get; init; }
    public int MultiRedBitSize { get; init; }
    public int MultiGreenBitSize { get; init; }
    public int MultiBlueBitSize { get; init; }
    public int MultiIntensityBitSize { get; init; }

    public static HidLampLayout Inspect(IntPtr preparsed, HidNative.HidCaps caps)
    {
        if (caps.FeatureReportByteLength <= 0 || caps.NumberFeatureValueCaps == 0) return null;
        var values = HidNative.GetFeatureValueCaps(preparsed, caps.NumberFeatureValueCaps);
        byte attrId = 0, reqId = 0, respId = 0, multiId = 0, rangeId = 0, ctrlId = 0;
        int multiCap = 0, multiLampBits = 16, multiRedBits = 8, multiGreenBits = 8, multiBlueBits = 8, multiIntBits = 8;

        foreach (var v in values)
        {
            if (v.UsagePage != RealLampArrayDiscovery.LightingPage) continue;
            if (v.LinkUsagePage == RealLampArrayDiscovery.LightingPage)
            {
                switch (v.LinkUsage)
                {
                    case RealLampArrayDiscovery.UsageLampArrayAttributesReport: attrId = v.ReportID; break;
                    case RealLampArrayDiscovery.UsageLampAttributesRequestReport: reqId = v.ReportID; break;
                    case RealLampArrayDiscovery.UsageLampAttributesResponseReport: respId = v.ReportID; break;
                    case RealLampArrayDiscovery.UsageLampMultiUpdateReport:
                        multiId = v.ReportID;
                        if (v.Usage == RealLampArrayDiscovery.UsageLampId) { multiCap = v.ReportCount; multiLampBits = v.BitSize; }
                        else if (v.Usage == RealLampArrayDiscovery.UsageRedUpdateChannel) multiRedBits = v.BitSize;
                        else if (v.Usage == RealLampArrayDiscovery.UsageGreenUpdateChannel) multiGreenBits = v.BitSize;
                        else if (v.Usage == RealLampArrayDiscovery.UsageBlueUpdateChannel) multiBlueBits = v.BitSize;
                        else if (v.Usage == RealLampArrayDiscovery.UsageIntensityUpdateChannel) multiIntBits = v.BitSize;
                        break;
                    case RealLampArrayDiscovery.UsageLampRangeUpdateReport: rangeId = v.ReportID; break;
                    case RealLampArrayDiscovery.UsageLampArrayControlReport: ctrlId = v.ReportID; break;
                }
            }
        }
        if (attrId == 0 || reqId == 0 || respId == 0 || multiId == 0 || ctrlId == 0 || multiCap <= 0) return null;
        return new()
        {
            FeatureLength = caps.FeatureReportByteLength,
            AttributesReportId = attrId,
            RequestReportId = reqId,
            ResponseReportId = respId,
            MultiUpdateReportId = multiId,
            RangeUpdateReportId = rangeId,
            ControlReportId = ctrlId,
            MultiCapacity = multiCap,
            MultiLampIdBitSize = multiLampBits,
            MultiRedBitSize = multiRedBits,
            MultiGreenBitSize = multiGreenBits,
            MultiBlueBitSize = multiBlueBits,
            MultiIntensityBitSize = multiIntBits,
        };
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

    public static bool SetArray(IntPtr preparsed, byte[] report, ushort usage, uint[] values, int bitSize)
    {
        int bytesPerItem = Math.Max(1, (bitSize + 7) / 8);
        var buf = new byte[values.Length * bytesPerItem];
        for (int i = 0; i < values.Length; i++)
        {
            uint v = values[i];
            for (int b = 0; b < bytesPerItem; b++)
                buf[i * bytesPerItem + b] = (byte)((v >> (b * 8)) & 0xFF);
        }
        return HidNative.HidP_SetUsageValueArray(HidNative.ReportTypeFeature, RealLampArrayDiscovery.LightingPage, 0, usage, buf, (ushort)buf.Length, preparsed, report, (uint)report.Length) == HidNative.HidpStatusSuccess;
    }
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
        bool ok = AllEqual(colours) && layout.RangeUpdateReportId != 0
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
            if (waitMs > 0) Thread.Sleep(waitMs);
        }
    }

    private static bool AllEqual(LampRgb[] colours)
    {
        var first = colours[0];
        for (int i = 1; i < colours.Length; i++)
            if (colours[i] != first) return false;
        return true;
    }

    private static uint Scale(byte channel, int levels)
        => levels <= 1 ? 0u : (uint)Math.Round(channel * (levels - 1) / 255.0);

    private static uint Intensity(LampRgb c, int levels)
        => (c.R | c.G | c.B) == 0 ? 0u : levels <= 1 ? 1u : (uint)(levels - 1);

    private bool SendRange(LampRgb c)
    {
        var first = Lamps[0];
        Array.Clear(report);
        report[0] = layout.RangeUpdateReportId;
        HidLampProtocol.SetVal(preparsed, report, RealLampArrayDiscovery.UsageLampUpdateFlags, 1);
        HidLampProtocol.SetVal(preparsed, report, RealLampArrayDiscovery.UsageLampIdStart, 0);
        HidLampProtocol.SetVal(preparsed, report, RealLampArrayDiscovery.UsageLampIdEnd, (uint)(Lamps.Length - 1));
        HidLampProtocol.SetVal(preparsed, report, RealLampArrayDiscovery.UsageRedUpdateChannel, Scale(c.R, first.RedLevels));
        HidLampProtocol.SetVal(preparsed, report, RealLampArrayDiscovery.UsageGreenUpdateChannel, Scale(c.G, first.GreenLevels));
        HidLampProtocol.SetVal(preparsed, report, RealLampArrayDiscovery.UsageBlueUpdateChannel, Scale(c.B, first.BlueLevels));
        HidLampProtocol.SetVal(preparsed, report, RealLampArrayDiscovery.UsageIntensityUpdateChannel, Intensity(c, first.IntensityLevels));
        return HidNative.HidD_SetFeature(handle, report, report.Length);
    }

    private bool SendMulti(LampRgb[] colours)
    {
        int cap = layout.MultiCapacity;
        var ids = new uint[cap];
        var rs = new uint[cap];
        var gs = new uint[cap];
        var bs = new uint[cap];
        var ints = new uint[cap];

        for (int offset = 0; offset < colours.Length; offset += cap)
        {
            int count = Math.Min(cap, colours.Length - offset);
            bool last = offset + count >= colours.Length;
            Array.Clear(ids); Array.Clear(rs); Array.Clear(gs); Array.Clear(bs); Array.Clear(ints);
            for (int i = 0; i < count; i++)
            {
                int idx = offset + i;
                var c = colours[idx];
                var l = Lamps[idx];
                ids[i] = (uint)idx;
                rs[i] = Scale(c.R, l.RedLevels);
                gs[i] = Scale(c.G, l.GreenLevels);
                bs[i] = Scale(c.B, l.BlueLevels);
                ints[i] = Intensity(c, l.IntensityLevels);
            }
            Array.Clear(report);
            report[0] = layout.MultiUpdateReportId;
            HidLampProtocol.SetVal(preparsed, report, RealLampArrayDiscovery.UsageLampCount, (uint)count);
            HidLampProtocol.SetVal(preparsed, report, RealLampArrayDiscovery.UsageLampUpdateFlags, last ? 1u : 0u);
            HidLampProtocol.SetArray(preparsed, report, RealLampArrayDiscovery.UsageLampId, ids, layout.MultiLampIdBitSize);
            HidLampProtocol.SetArray(preparsed, report, RealLampArrayDiscovery.UsageRedUpdateChannel, rs, layout.MultiRedBitSize);
            HidLampProtocol.SetArray(preparsed, report, RealLampArrayDiscovery.UsageGreenUpdateChannel, gs, layout.MultiGreenBitSize);
            HidLampProtocol.SetArray(preparsed, report, RealLampArrayDiscovery.UsageBlueUpdateChannel, bs, layout.MultiBlueBitSize);
            HidLampProtocol.SetArray(preparsed, report, RealLampArrayDiscovery.UsageIntensityUpdateChannel, ints, layout.MultiIntensityBitSize);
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

    internal readonly record struct HidCaps(ushort Usage, ushort UsagePage, ushort InputReportByteLength, ushort OutputReportByteLength, ushort FeatureReportByteLength, ushort NumberFeatureValueCaps);

    internal readonly record struct HidValueCap(ushort UsagePage, byte ReportID, ushort LinkUsage, ushort LinkUsagePage, ushort BitSize, ushort ReportCount, ushort Usage);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] public static extern bool HidD_GetAttributes(SafeFileHandle device, ref HidAttributes attributes);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] private static extern bool HidD_GetProductString(SafeFileHandle device, byte[] buffer, int length);
    [DllImport("hid.dll")] public static extern bool HidD_SetFeature(SafeFileHandle device, byte[] report, int length);
    [DllImport("hid.dll")] public static extern bool HidD_GetFeature(SafeFileHandle device, byte[] report, int length);
    [DllImport("hid.dll")] public static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);
    [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, byte[] caps);
    [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int reportType, byte[] valueCaps, ref ushort length, IntPtr preparsed);
    [DllImport("hid.dll")] public static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort linkCollection, ushort usage, out uint usageValue, IntPtr preparsed, byte[] report, uint reportLength);
    [DllImport("hid.dll")] public static extern int HidP_SetUsageValue(int reportType, ushort usagePage, ushort linkCollection, ushort usage, uint usageValue, IntPtr preparsed, byte[] report, uint reportLength);
    [DllImport("hid.dll")] public static extern int HidP_SetUsageValueArray(int reportType, ushort usagePage, ushort linkCollection, ushort usage, byte[] usageValue, ushort usageValueByteLength, IntPtr preparsed, byte[] report, uint reportLength);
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
        var list = new List<HidValueCap>();
        if (count == 0) return list;
        ushort len = count;
        var buf = new byte[count * 72];
        if (HidP_GetValueCaps(ReportTypeFeature, buf, ref len, preparsed) != HidpStatusSuccess) return list;
        for (int i = 0; i < len; i++)
        {
            int o = i * 72;
            list.Add(new(
                BitConverter.ToUInt16(buf, o + 0),
                buf[o + 2],
                BitConverter.ToUInt16(buf, o + 8),
                BitConverter.ToUInt16(buf, o + 10),
                BitConverter.ToUInt16(buf, o + 18),
                BitConverter.ToUInt16(buf, o + 20),
                BitConverter.ToUInt16(buf, o + 56)));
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
