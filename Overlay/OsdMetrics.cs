// Ported from Lenovo Legion Toolkit Enums.cs (OsdItem) and OsdWindowBase.cs
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Globalization;
using FileExplorer.Thermals;

namespace FileExplorer.Overlay;

internal enum OsdLevel { Normal, Warn, Hot }

internal sealed record OsdFrameSample(double? Fps, double? Low, double? Ms)
{
    internal static readonly OsdFrameSample Empty = new(null, null, null);
}

internal sealed record OsdMetric(
    string Id,
    string Group,
    string Name,
    string ShortLabel,
    bool NeedsFrames,
    Func<HardwareReading, int?, OsdFrameSample, bool, string> Format,
    Func<HardwareReading, bool> HasValue,
    Func<HardwareReading, OsdConfig, OsdLevel> Level = null);

/// OSD-01, OSD-02, OSD-03: values available on the on-screen display.
internal static class OsdMetrics
{
    internal static readonly OsdMetric[] All =
    [
        new("fps", "Frames", "FPS", "FPS", true, (_, _, f, _) => f.Fps is { } v ? $"{v:0}" : "--", _ => true),
        new("fps.low", "Frames", "1% low FPS", "1% LOW", true, (_, _, f, _) => f.Low is { } v ? $"{v:0}" : "--", _ => true),
        new("fps.ms", "Frames", "Frame time", "FT", true, (_, _, f, _) => f.Ms is { } v ? $"{v:0.0} ms" : "-- ms", _ => true),

        new("cpu.load", "CPU", "CPU usage", "CPU", false, (r, _, _, _) => ThermalsMetrics.Percent(r.CpuLoad), r => r.CpuLoad.HasValue),
        new("cpu.temp", "CPU", "CPU temperature", "CPU", false, (r, _, _, f) => ThermalsMetrics.Temp(r.CpuTemp, f), r => r.CpuTemp.HasValue,
            (r, c) => TempLevel(r.CpuTemp, c.CpuWarn, c.CpuHot)),
        new("cpu.power", "CPU", "CPU power", "CPU", false, (r, _, _, _) => r.CpuPower is { } p ? $"{p:0}W" : "--W", r => r.CpuPower.HasValue),
        new("cpu.clock", "CPU", "CPU clock", "CPU", false, (r, _, _, _) => Clock(r.CpuClock), r => r.CpuClock.HasValue),
        new("cpu.pclock", "CPU", "CPU P-core clock", "P-CORE", false, (r, _, _, _) => Clock(r.CpuPClock), r => r.CpuPClock.HasValue),
        new("cpu.eclock", "CPU", "CPU E-core clock", "E-CORE", false, (r, _, _, _) => Clock(r.CpuEClock), r => r.CpuEClock.HasValue),
        new("cpu.voltage", "CPU", "CPU voltage", "VCORE", false, (r, _, _, _) => r.CoreVoltage is { } v ? v.ToString("0.00", CultureInfo.CurrentCulture) + "V" : "--V", r => r.CoreVoltage.HasValue),

        new("gpu.load", "Graphics", "GPU usage", "GPU", false, (r, _, _, _) => ThermalsMetrics.Percent(r.GpuLoad), r => r.GpuLoad.HasValue),
        new("gpu.temp", "Graphics", "GPU temperature", "GPU", false, (r, _, _, f) => ThermalsMetrics.Temp(r.GpuTemp, f), r => r.GpuTemp.HasValue,
            (r, c) => TempLevel(r.GpuTemp, c.GpuWarn, c.GpuHot)),
        new("gpu.power", "Graphics", "GPU power", "GPU", false, (r, _, _, _) => r.GpuPower is { } p ? $"{p:0}W" : "--W", r => r.GpuPower.HasValue),
        new("gpu.clock", "Graphics", "GPU clock", "GPU", false, (r, _, _, _) => Clock(r.GpuClock), r => r.GpuClock.HasValue),
        new("gpu.memload", "Graphics", "GPU memory usage", "VRAM", false, (r, _, _, _) => ThermalsMetrics.Percent(r.GpuMemLoad), r => r.GpuMemLoad.HasValue),
        new("gpu.memtemp", "Graphics", "GPU memory temperature", "VRAM", false, (r, _, _, f) => ThermalsMetrics.Temp(r.GpuMemTemp, f), r => r.GpuMemTemp.HasValue,
            (r, c) => TempLevel(r.GpuMemTemp, c.GpuWarn, c.GpuHot)),

        new("ram.load", "Memory", "Memory usage", "RAM", false, (r, _, _, _) => ThermalsMetrics.Percent(r.RamLoad), r => r.RamLoad.HasValue),
        new("ram.temp", "Memory", "Memory temperature", "RAM", false, (r, _, _, f) => ThermalsMetrics.Temp(r.RamTemp, f), r => r.RamTemp.HasValue),
        new("disk.temp", "Storage", "Drive temperature", "SSD", false, (r, _, _, f) => ThermalsMetrics.Temp(MaxDriveTemp(r), f), r => MaxDriveTemp(r).HasValue),
        new("board.temp", "Mainboard", "Mainboard temperature", "BOARD", false, (r, _, _, f) => ThermalsMetrics.Temp(r.BoardTemp, f), r => r.BoardTemp.HasValue),

        new("fan.cpu", "Fans", "CPU fan", "CPU FAN", false, (r, _, _, _) => FanRpm(r, "CPU"), r => FindFan(r, "CPU").HasValue),
        new("fan.gpu", "Fans", "GPU fan", "GPU FAN", false, (r, _, _, _) => FanRpm(r, "GPU"), r => FindFan(r, "GPU").HasValue),
        new("fan.cooler", "Fans", "Cooler fan", "COOLER", false, (_, c, _, _) => c is { } p ? p + "%" : "--%", _ => true),

        new("net.down", "Network", "Network download", "DOWN", false, (r, _, _, _) => "↓" + ThermalsMetrics.Rate(r.NetDown), r => r.NetDown.HasValue),
        new("net.up", "Network", "Network upload", "UP", false, (r, _, _, _) => "↑" + ThermalsMetrics.Rate(r.NetUp), r => r.NetUp.HasValue),
    ];

    internal static bool IsKnown(string id) => All.Any(m => m.Id == id);
    internal static OsdMetric ById(string id) => All.FirstOrDefault(m => m.Id == id);
    internal static bool AnyNeedsFrames(IEnumerable<string> ids) => ids.Any(id => ById(id)?.NeedsFrames == true);

    internal static OsdMetric[] Available(HardwareReading reading, bool hasConnectedCooler = false, bool includeAllWhenUnknown = true)
    {
        if (reading == null || ReferenceEquals(reading, HardwareReading.Empty))
            return includeAllWhenUnknown ? All : [];
        return All.Where(m => m.NeedsFrames || (m.Id == "fan.cooler" ? hasConnectedCooler : m.HasValue(reading))).ToArray();
    }

    private static OsdLevel TempLevel(double? temp, int warn, int hot)
    {
        if (temp is not { } v) return OsdLevel.Normal;
        if (v >= hot) return OsdLevel.Hot;
        if (v >= warn) return OsdLevel.Warn;
        return OsdLevel.Normal;
    }

    private static string Clock(double? mhz)
        => mhz is { } c ? (c >= 1000 ? (c / 1000.0).ToString("0.00", CultureInfo.CurrentCulture) + " GHz" : $"{c:0} MHz") : "--";

    private static double? MaxDriveTemp(HardwareReading r)
        => r.Parts?.Where(p => p.Kind == "storage" && p.Temp.HasValue).Select(p => p.Temp).Max();

    private static double? FindFan(HardwareReading r, string token)
        => r.Fans?.FirstOrDefault(f => f.Name.Contains(token, StringComparison.OrdinalIgnoreCase) && f.Rpm.HasValue)?.Rpm;

    private static string FanRpm(HardwareReading r, string token)
        => FindFan(r, token) is { } rpm ? $"{rpm:0} RPM" : "-- RPM";
}
