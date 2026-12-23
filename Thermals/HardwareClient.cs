using System.Globalization;
using System.Text.Json;

namespace FileExplorer.Thermals;

// THERM-01 (docs/THERMALS.md, pipe protocol v1): the hardware service's pipe, through the same kept-connection client
// as the network service's (NetworkClient). The service is the only Pathweft component that reads the sensors
// (THERM-02); the helper's readout, the Thermals page and the MCP all read them from here.
internal static class HardwareClient
{
    internal const string ServicePipe = "Pathweft.Hardware.v1", ServiceName = "PathweftHardware";
#if DEBUG
    // Verification points Pathweft and the helper at a fake service or a console instance on a test pipe.
    internal static NetworkClient Shared { get; } = new(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_PIPE") is { Length: > 0 } pipe ? pipe : ServicePipe, "hardware service");
#else
    internal static NetworkClient Shared { get; } = new(ServicePipe, "hardware service");
#endif

    internal static async Task<HardwareSnapshot> SnapshotAsync(CancellationToken cancel)
        => await Shared.RequestAsync("snapshot", null, cancel).ConfigureAwait(false) is { } root ? HardwareSnapshot.Parse(root) : null;

    internal static Task<JsonElement?> TestSensorsAsync(CancellationToken cancel) => Shared.RequestAsync("sensor_test", null, cancel);
    internal static Task<JsonElement?> RecoverSensorsAsync(CancellationToken cancel) => Shared.RequestAsync("sensor_recover", null, cancel);

    internal static async Task<HardwareHealth> HealthAsync(CancellationToken cancel)
        => await Shared.RequestAsync("health", null, cancel).ConfigureAwait(false) is { } root ? HardwareHealth.Parse(root) : null;

    internal static async Task<HardwareSeries> HistoryAsync(string metric, DateTimeOffset from, DateTimeOffset to, CancellationToken cancel)
    {
        var root = await Shared.RequestAsync("history", new { metric, from = from.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), to = to.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) }, cancel).ConfigureAwait(false);
        return root is { } r ? HardwareSeries.Parse(metric, r) : null;
    }

    /// THERM-33: the cooler event timeline over the range, oldest first (cooler_timeline).
    internal static async Task<HardwareEvent[]> TimelineAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancel)
    {
        var root = await Shared.RequestAsync("cooler_timeline", new { from = from.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), to = to.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) }, cancel).ConfigureAwait(false);
        if (root is not { } r || !r.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array) return root == null ? null : [];
        return events.EnumerateArray().Select(HardwareEvent.Parse).Where(e => e != null).ToArray();
    }

    internal static async Task<HardwareSpike[]> SpikesAsync(int limit, CancellationToken cancel)
    {
        var root = await Shared.RequestAsync("spikes", new { limit = Math.Clamp(limit, 1, 1000) }, cancel).ConfigureAwait(false);
        if (root is not { } r || !r.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array) return root == null ? null : [];
        return rows.EnumerateArray().Select(HardwareSpike.Parse).Where(s => s != null).ToArray();
    }

    internal static Task<JsonElement?> ConfigureAsync(int spikeJump, int spikeHot, CancellationToken cancel)
        => Shared.RequestAsync("configure", new { spike_jump = spikeJump, spike_hot = spikeHot }, cancel);

    internal static Task<JsonElement?> ResetMaxAsync(CancellationToken cancel) => Shared.RequestAsync("reset_max", null, cancel);

    /// THERM-36, THERM-37: the drives the service read and their tracked media error counts.
    internal static async Task<HardwareDrives> DrivesAsync(CancellationToken cancel)
        => await Shared.RequestAsync("drives", null, cancel).ConfigureAwait(false) is { } root ? HardwareDrives.Parse(root) : null;

    /// OSD-03: real-time ETW frame-rate session in the hardware service.
    internal static Task<JsonElement?> FramesStartAsync(int pid, CancellationToken cancel)
        => Shared.RequestAsync("frames_start", new { pid }, cancel);
    internal static async Task<(bool Active, double? Fps, double? Low, double? Ms)?> FramesAsync(CancellationToken cancel)
        => await Shared.RequestAsync("frames", null, cancel).ConfigureAwait(false) is { } r
            ? (r.TryGetProperty("active", out var a) && a.ValueKind == JsonValueKind.True, Number(r, "fps"), Number(r, "low"), Number(r, "ms")) : null;
    internal static Task<JsonElement?> FramesStopAsync(CancellationToken cancel)
        => Shared.RequestAsync("frames_stop", null, cancel);

    // History metrics (THERMALS.md): the service keeps these four tiers deep. THERM-33: the fan speeds in RPM.
    internal static readonly string[] HistoryMetrics = ["cpu_temp", "cpu_load", "cpu_power", "gpu_temp", "gpu_load", "gpu_power", "gpu_mem_temp", "cooler_rpm", "cpu_fan_rpm", "gpu_fan_rpm"];
    internal static readonly TimeSpan HistoryKept = TimeSpan.FromDays(400);

    internal static double? Number(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;
    internal static string Text(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    internal static DateTimeOffset? Time(JsonElement e, string name)
        => Text(e, name) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;
}

/// Max is the fan's top speed when the service knows it (THERM-23).
internal sealed record HardwareFan(string Name, double? Rpm, double? Max = null);
/// THERM-23: one component's temperature (kind cpu_core, memory, storage or board).
/// Bus is "usb" for a drive Windows reports as connected over USB (THERM-23). Temp is null only for a drive that
/// reports no temperature (a USB bridge that passes only the drive's thresholds); other parts without one are dropped.
internal sealed record HardwarePart(string Kind, string Name, double? Temp, string Bus = null);
/// OSD-02: a graphics card reported by the hardware service.
internal sealed record HardwareGpuCard(string Key, string Name);

// THERM-02: one sample; null means unreadable, never 0.
internal sealed record HardwareReading(
    double? CpuTemp, double? CpuLoad, double? CpuPower, double? CpuClock, double? SocVoltage, double? CoreVoltage,
    double? GpuTemp, double? GpuHotspot, double? GpuLoad, double? GpuPower, double? GpuMemClock, double? GpuMemTemp,
    double? RamUsed, double? RamTotal, double? NetDown, double? NetUp, double? DiskRead, double? DiskWrite, HardwareFan[] Fans)
{
    internal static readonly HardwareReading Empty = new(null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, []);
    internal HardwarePart[] Parts { get; init; } = [];
    internal double? CpuPClock { get; init; }
    internal double? CpuEClock { get; init; }
    internal double? GpuClock { get; init; }
    internal double? GpuMemUsed { get; init; }
    internal double? GpuMemTotal { get; init; }
    internal double? GpuMemLoad { get; init; }
    internal double? RamTemp { get; init; }
    internal double? BoardTemp { get; init; }
    internal string Gpu { get; init; }
    internal HardwareGpuCard[] Gpus { get; init; } = [];
    internal double? RamLoad => RamUsed is { } used && RamTotal is { } total && total > 0 ? used * 100 / total : null;

    internal static HardwareReading Parse(JsonElement r)
    {
        if (r.ValueKind != JsonValueKind.Object) return Empty;
        double? N(string name) => HardwareClient.Number(r, name);
        var fans = r.TryGetProperty("fans", out var f) && f.ValueKind == JsonValueKind.Array
            ? f.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => new HardwareFan(HardwareClient.Text(x, "name") ?? "Fan", HardwareClient.Number(x, "rpm"), HardwareClient.Number(x, "max"))).ToArray()
            : [];
        var gpus = r.TryGetProperty("gpus", out var g) && g.ValueKind == JsonValueKind.Array
            ? g.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => new HardwareGpuCard(HardwareClient.Text(x, "key") ?? "", HardwareClient.Text(x, "name") ?? "")).ToArray()
            : [];
        return new(N("cpu_temp"), N("cpu_load"), N("cpu_power"), N("cpu_clock"), N("soc_voltage"), N("core_voltage"),
            N("gpu_temp"), N("gpu_hotspot"), N("gpu_load"), N("gpu_power"), N("gpu_mem_clock"), N("gpu_mem_temp"),
            N("ram_used"), N("ram_total"), N("net_down"), N("net_up"), N("disk_read"), N("disk_write"), fans)
        {
            Parts = r.TryGetProperty("parts", out var p) && p.ValueKind == JsonValueKind.Array
                ? p.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object && (HardwareClient.Number(x, "temp") is not null || HardwareClient.Text(x, "kind") == "storage"))
                    .Select(x => new HardwarePart(HardwareClient.Text(x, "kind") ?? "board", HardwareClient.Text(x, "name") ?? "", HardwareClient.Number(x, "temp"), HardwareClient.Text(x, "bus"))).ToArray()
                : [],
            CpuPClock = N("cpu_p_clock"), CpuEClock = N("cpu_e_clock"),
            GpuClock = N("gpu_clock"), GpuMemUsed = N("gpu_mem_used"), GpuMemTotal = N("gpu_mem_total"), GpuMemLoad = N("gpu_mem_load"),
            RamTemp = N("ram_temp"), BoardTemp = N("board_temp"),
            Gpu = HardwareClient.Text(r, "gpu"), Gpus = gpus,
        };
    }
}

internal sealed record HardwareProcess(string Name, double Percent);

// THERM-04: one spike row.
internal sealed record HardwareSpike(DateTimeOffset Time, string Reason, double? Before, double? Temp, double? CpuLoad, double? GpuTemp, double? GpuLoad, HardwareProcess[] Top)
{
    internal static HardwareSpike Parse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || HardwareClient.Time(e, "t") is not { } t) return null;
        // PC-18: a spike whose stored temperature is missing or damaged is left out of lists, jumps and charts.
        if (HardwareClient.Number(e, "before") is not double before || HardwareClient.Number(e, "temp") is not double temp
            || before is <= 0 or >= 150 || temp is <= 0 or >= 150) return null;
        var top = e.TryGetProperty("top", out var p) && p.ValueKind == JsonValueKind.Array
            ? p.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => new HardwareProcess(HardwareClient.Text(x, "name") ?? "", HardwareClient.Number(x, "percent") ?? 0)).ToArray()
            : [];
        return new(t, HardwareClient.Text(e, "reason") ?? "", before, temp,
            HardwareClient.Number(e, "cpu_load"), HardwareClient.Number(e, "gpu_temp"), HardwareClient.Number(e, "gpu_load"), top);
    }
    // taskbar-thermals' wording: "jump +12°C" or "high temperature".
    internal string ReasonText => Reason == "jump" && Temp is { } now && Before is { } was ? $"jump +{now - was:0}°C" : Reason == "hot" ? "high temperature" : Reason;
    internal string TopText => string.Join("; ", Top.Select(x => $"{x.Name} {x.Percent:0}%"));
}

internal sealed record HardwareSnapshot(DateTimeOffset? Time, HardwareReading Reading, double? MaxCpu, double? MaxGpu, DateTimeOffset? MaxSince, HardwareSpike LastSpike, bool Stale, CoolerSnapshot Cooler = null)
{
    internal bool SensorWarning { get; init; }
    internal string SensorWarningDetail { get; init; }
    /// PC-17: separate facts; missing field from an older service stays null (unknown).
    internal bool? SensorReady { get; init; }
    internal string PawnIoState { get; init; }
    internal bool? CpuTempNeedsPawnIo { get; init; }
    internal string MissingCpuTempHint => Reading.CpuTemp != null ? null
        : CpuTempNeedsPawnIo == true || PawnIoState is "stopped" or "not_installed" ? "CPU temperature needs the PawnIO driver"
        : SensorReady == false ? "Sensor service is not ready"
        : "CPU temperature is unavailable";

    internal static HardwareSnapshot Parse(JsonElement root)
    {
        var reading = root.TryGetProperty("reading", out var r) ? HardwareReading.Parse(r) : HardwareReading.Empty;
        root.TryGetProperty("max", out var max);
        var spike = root.TryGetProperty("last_spike", out var s) ? HardwareSpike.Parse(s) : null;
        bool stale = root.TryGetProperty("stale", out var st) && st.ValueKind == JsonValueKind.True;
        // THERM-19: the cooler Pathweft controls, when it does (null otherwise; THRM's observer is then the source).
        CoolerSnapshot cooler = root.TryGetProperty("cooler", out var c) && c.ValueKind == JsonValueKind.Object && HardwareClient.Number(c, "current_rpm") is double rpm
            ? new(CoolerState.Connected, (int)rpm, CoolerSnapshot.ModelOf(HardwareClient.Text(c, "model")), FromPathweft: true,
                HardwareClient.Number(c, "top_rpm") is double top ? (int)top : null) : null;
        static bool? OptBool(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
        return new(HardwareClient.Time(root, "t"), reading, HardwareClient.Number(max, "cpu_temp"), HardwareClient.Number(max, "gpu_temp"), HardwareClient.Time(max, "since"), spike, stale, cooler)
        {
            SensorWarning = root.TryGetProperty("sensor_warning", out var warning) && warning.ValueKind == JsonValueKind.True,
            SensorWarningDetail = HardwareClient.Text(root, "sensor_warning_detail"),
            SensorReady = OptBool(root, "sensor_ready"),
            PawnIoState = HardwareClient.Text(root, "pawnio_state"),
            CpuTempNeedsPawnIo = OptBool(root, "cpu_temp_needs_pawnio"),
        };
    }
}

internal sealed record HardwareHealth(string Version, DateTimeOffset? Started, double? Uptime, long Samples, long Errors, DateTimeOffset? LastSample, string CpuName, string GpuName, bool PawnIo, long DataBytes,
    bool? HasCpuTemp = null, bool? SensorReady = null, string PawnIoState = null)
{
    /// PC-17: a temperature that is there is never denied; a missing temperature names PawnIO only when the service says so.
    internal (string Label, bool IsOk) CpuTempChip()
    {
        if (HasCpuTemp == true || (HasCpuTemp == null && PawnIo)) return ("CPU temperature", true);
        if (PawnIoState is "stopped" or "not_installed") return ("No CPU temperature (needs PawnIO)", false);
        if (SensorReady == false) return ("Sensor service not ready", false);
        return ("No CPU temperature", false);
    }

    internal static HardwareHealth Parse(JsonElement root)
    {
        static bool? OptBool(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
        return new(
            HardwareClient.Text(root, "version"), HardwareClient.Time(root, "started"), HardwareClient.Number(root, "uptime_s"),
            (long)(HardwareClient.Number(root, "samples") ?? 0), (long)(HardwareClient.Number(root, "errors") ?? 0), HardwareClient.Time(root, "last_sample"),
            HardwareClient.Text(root, "cpu_name"), HardwareClient.Text(root, "gpu_name"),
            root.TryGetProperty("pawnio", out var p) && p.ValueKind == JsonValueKind.True, (long)(HardwareClient.Number(root, "data_bytes") ?? 0),
            OptBool(root, "has_cpu_temp"), OptBool(root, "sensor_ready"), HardwareClient.Text(root, "pawnio_state"));
    }
}

// THERM-03: one metric's rows over a range: [t_ms, avg, max], oldest first, gaps omitted.
/// THERM-33: one timeline event; Kind is THRM's type (mode, disconnect, profile, resume), Key its label key.
internal sealed record HardwareEvent(long T, string Kind, string Key)
{
    // THRM's English locale (frontend i18n timeline labels).
    internal string Label => Key switch
    {
        "deviceConnected" => "Device connected",
        "deviceDisconnected" => "Device disconnected",
        "smartControlOn" => "Smart cooling on",
        "smartControlOff" => "Smart cooling off",
        "curveSwitched" => "Fan curve switched",
        "resumeFromSleep" => "Resumed from sleep",
        "systemSuspended" => "System suspended",
        "coreStarted" => "Core service started",
        _ => Key,
    };
    // THRM HistoryCharts.tsx markerPriority.
    internal int Priority => Kind switch { "disconnect" => 3, "resume" => 2, "profile" => 1, _ => 0 };

    internal static HardwareEvent Parse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || HardwareClient.Number(e, "t") is not { } t) return null;
        return HardwareClient.Text(e, "kind") is { } kind && HardwareClient.Text(e, "key") is { } key ? new((long)t, kind, key) : null;
    }
}

internal sealed record HardwareSeries(string Metric, int Step, (long T, double? Avg, double? Max)[] Points)
{
    internal static HardwareSeries Parse(string metric, JsonElement root)
    {
        int step = (int)(HardwareClient.Number(root, "step_s") ?? 1);
        var points = new List<(long, double?, double?)>();
        if (root.TryGetProperty("points", out var p) && p.ValueKind == JsonValueKind.Array)
            foreach (var row in p.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 3 || row[0].ValueKind != JsonValueKind.Number) continue;
                double? V(JsonElement x) => x.ValueKind == JsonValueKind.Number && x.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;
                points.Add((row[0].GetInt64(), V(row[1]), V(row[2])));
            }
        return new(metric, Math.Max(1, step), points.ToArray());
    }
}
