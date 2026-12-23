using System.Globalization;

namespace FileExplorer.Thermals;

internal enum ThermalsDevice { Cpu, Gpu, Ram, Net, Disk, Cooler }

/// THERM-05: a value the taskbar readout can show; Template is the widest text it can produce, for the layout, so the
/// columns never jitter. Adapted from taskbar-thermals Metrics.cs (MIT).
internal sealed record ThermalsMetric(string Id, ThermalsDevice Device, string Name, string Template, Func<HardwareReading, int?, string> Format);

internal static class ThermalsMetrics
{
    internal static readonly ThermalsMetric[] All =
    [
        new("cpu.temp", ThermalsDevice.Cpu, "CPU temperature", "100°C", (r, _) => Temp(r.CpuTemp)),
        new("cpu.load", ThermalsDevice.Cpu, "CPU usage", "100%", (r, _) => Percent(r.CpuLoad)),
        new("cpu.power", ThermalsDevice.Cpu, "CPU power", "000W", (r, _) => r.CpuPower is { } p ? $"{p:0}W" : "--W"),
        new("cpu.clock", ThermalsDevice.Cpu, "CPU clock", "8.8GHz", (r, _) => r.CpuClock is { } c ? (c / 1000).ToString("0.0", CultureInfo.CurrentCulture) + "GHz" : "--GHz"),
        new("gpu.temp", ThermalsDevice.Gpu, "GPU temperature", "100°C", (r, _) => Temp(r.GpuTemp)),
        new("gpu.load", ThermalsDevice.Gpu, "GPU usage", "100%", (r, _) => Percent(r.GpuLoad)),
        new("gpu.power", ThermalsDevice.Gpu, "GPU power", "000W", (r, _) => r.GpuPower is { } p ? $"{p:0}W" : "--W"),
        new("gpu.vram", ThermalsDevice.Gpu, "GPU memory temperature", "100°C", (r, _) => Temp(r.GpuMemTemp)),
        new("ram.load", ThermalsDevice.Ram, "RAM usage", "100%", (r, _) => Percent(r.RamLoad)),
        new("ram.used", ThermalsDevice.Ram, "RAM used", "88.8G", (r, _) => r.RamUsed is { } u ? (u / (1L << 30)).ToString("0.0", CultureInfo.CurrentCulture) + "G" : "--G"),
        new("net.down", ThermalsDevice.Net, "Network download", "↓888M", (r, _) => "↓" + Rate(r.NetDown)),
        new("net.up", ThermalsDevice.Net, "Network upload", "↑888M", (r, _) => "↑" + Rate(r.NetUp)),
        new("disk.read", ThermalsDevice.Disk, "Disk read", "R 888M", (r, _) => "R " + Rate(r.DiskRead)),
        new("disk.write", ThermalsDevice.Disk, "Disk write", "W 888M", (r, _) => "W " + Rate(r.DiskWrite)),
        new("cooler.speed", ThermalsDevice.Cooler, "Cooler fan speed", "100%", (_, cooler) => cooler is { } p ? p + "%" : "--%"),
    ];

    internal static string Label(ThermalsDevice d) => d switch { ThermalsDevice.Net => "NET", ThermalsDevice.Disk => "DISK", ThermalsDevice.Cooler => "FAN", _ => d.ToString().ToUpperInvariant() };

    // Threshold colours apply to the CPU and GPU core temperatures only.
    internal static double? Raw(ThermalsMetric m, HardwareReading r) => m.Id switch { "cpu.temp" => r.CpuTemp, "gpu.temp" => r.GpuTemp, _ => null };

    internal static bool UseFahrenheit { get; set; }

    internal static string Temp(double? t) => Temp(t, UseFahrenheit);
    internal static string Temp(double? t, bool fahrenheit)
    {
        if (t is not { } v) return fahrenheit ? "--°F" : "--°C";
        return fahrenheit ? $"{v * 9.0 / 5.0 + 32.0:0}°F" : $"{v:0}°C";
    }
    internal static string Percent(double? v) => v is { } p ? $"{p:0}%" : "--%";
    // Short rates in bytes per second: 1 digit units as taskbar-thermals (K, M, G).
    internal static string Rate(double? v)
    {
        if (v is not { } b) return "--";
        string[] units = ["B", "K", "M", "G"]; int u = 0;
        while (b >= 1000 && u < units.Length - 1) { b /= 1024; u++; }
        return (b < 10 && u > 0 ? b.ToString("0.0", CultureInfo.CurrentCulture) : b.ToString("0", CultureInfo.CurrentCulture)) + units[u];
    }
}
