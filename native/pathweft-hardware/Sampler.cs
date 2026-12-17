using System.Diagnostics;
using System.Text.Json;

namespace Pathweft.Hardware;

internal sealed record TemperatureMax(float? CpuTemp, float? GpuTemp, DateTimeOffset Since);

internal sealed class Sampler
{
    private readonly object sync = new();
    private readonly DateTimeOffset started = DateTimeOffset.UtcNow;
    private readonly long startStamp = Stopwatch.GetTimestamp();
    private readonly string directory, fixture;
    private readonly int stepMs;
    private readonly History history;
    // THERM-33: the cooler's and the laptop's fan speeds, in their own files.
    private readonly History fanHistory;
    private readonly Spikes spikes;
    private readonly ServiceLog log;
    private readonly Dictionary<string, long> logged = new();
    private DateTimeOffset? sampleTime;
    private long sampleStamp, samples, errors, dataBytes;
    private string historyError;
    private Reading latest = new();
    private HardwareNode[] hardware = [];
    private string cpuName, gpuName;
    private TemperatureMax max = new(null, null, DateTimeOffset.UtcNow);
    private readonly Cooler.CoolerControl cooler;
    // THERM-32: the laptop's own fans (THRM laptopfan), kept across sensor-reader restarts; null in console mode without
    // --fan-wmi-fake. The fake's verification op starts a new reader (laptop_fans_reset). They are read on their own thread,
    // so a WMI call that hangs (up to 5 s each) never delays or re-stamps the temperatures; the samples merge the fans last
    // read, and leave them out once they are older than FanFresh.
    private static readonly TimeSpan FanFresh = TimeSpan.FromSeconds(12);
    private sealed record FanSample(Fan[] Fans, long Stamp);
    private readonly Func<LaptopFanReader> newLaptopFans;
    private volatile LaptopFanReader laptopFans;
    private volatile FanSample fanSample;
    private volatile bool resetLaptopFans;
    private readonly bool fakeLaptopFans;

    public Sampler(string directory, string fixture, int stepMs, ServiceLog log, Cooler.CoolerControl cooler,
        Func<LaptopFanReader> newLaptopFans = null, bool fakeLaptopFans = false)
    {
        this.newLaptopFans = newLaptopFans;
        this.fakeLaptopFans = fakeLaptopFans;
        laptopFans = newLaptopFans?.Invoke();
        this.cooler = cooler;
        this.directory = directory;
        this.fixture = fixture;
        this.stepMs = stepMs;
        this.log = log;
        history = new(directory, "history", History.SensorMetrics);
        fanHistory = new(directory, "fans", History.FanMetrics);
        spikes = new(directory);
        try { spikes.Load(); spikes.LoadRows(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { log.Write("Config: " + ex.Message); }
    }

    /// Verification: "cpu gpu", optionally followed by the key of the GPU sensor the GPU temperature came from.
    private static (float, float, string)? FixtureTemps(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            string[] parts = File.ReadAllText(file).Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return parts.Length >= 2 && float.TryParse(parts[0], inv, out float cpu) && float.TryParse(parts[1], inv, out float gpu)
                ? (cpu, gpu, parts.Length == 3 ? parts[2] : null) : null;
        }
        catch (IOException) { return null; }
    }

    public void Run(CancellationToken stop)
    {
        using var source = fixture == null ? null : File.OpenText(fixture);
        using var processes = new ProcessSampler();
        SensorReader reader = null;
        Reading lastFixture = new();
        Thread fanThread = null;
        if (newLaptopFans != null) (fanThread = new Thread(() => ReadLaptopFans(stop)) { IsBackground = true, Name = "Laptop fans" }).Start();
        // THERM-28 (THRM monitoring_tick.go bridge restart): two failed reads in a row reopen the sensor reader, at most every 10 s.
        int failures = 0;
        long restarted = 0;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                long beginning = Stopwatch.GetTimestamp();
                try
                {
                    processes.Snapshot();
                    // Verification: while <fixture>.stall exists the fixture's sensor source fails like a stalled reader.
                    if (fixture != null && File.Exists(fixture + ".stall")) throw new IOException("Fixture stalled");
                    if (source == null) reader ??= new SensorReader(cooler?.GpuChoice.Read ?? true);
                    else if (source.ReadLine() is string line)
                    {
                        using var json = JsonDocument.Parse(line);
                        JsonElement value = json.RootElement;
                        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("reading", out var nested)) value = nested;
                        lastFixture = value.Deserialize<Reading>(Protocol.Json) ?? new();
                        if (lastFixture.Fans == null) lastFixture = lastFixture with { Fans = [] };
                        if (lastFixture.Parts == null) lastFixture = lastFixture with { Parts = [] };
                        if (lastFixture.CpuSensors == null) lastFixture = lastFixture with { CpuSensors = [] };
                        if (lastFixture.GpuSensors == null) lastFixture = lastFixture with { GpuSensors = [] };
                        if (lastFixture.Gpus == null) lastFixture = lastFixture with { Gpus = [] };
                    }
                    // THERM-31: the cooler's settings choose the graphics card, or none (a sleeping laptop card stays asleep).
                    if (reader != null && cooler != null) { var (device, sensor, read) = cooler.GpuChoice; reader.Choose(device, sensor, read); }
                    Reading reading = reader?.Read() ?? lastFixture;
                    // Verification: the fixture's GPU values follow Read the graphics card off as the reader's do.
                    if (reader == null && cooler != null && !cooler.GpuChoice.Read)
                        reading = reading with { GpuTemp = null, GpuHotspot = null, GpuLoad = null, GpuPower = null, GpuMemClock = null, GpuMemTemp = null, GpuSensors = [], Gpu = null };
                    // Verification: while <fixture>.temp exists ("cpu gpu") its temperatures replace the fixture's.
                    if (source != null && FixtureTemps(fixture + ".temp") is (float cpu, float gpu, var gpuKey)) reading = reading with { CpuTemp = cpu, GpuTemp = gpu, GpuTempKey = gpuKey ?? reading.GpuTempKey };
                    if (fanSample is { } fans && Stopwatch.GetElapsedTime(fans.Stamp) < FanFresh) reading = reading with { Fans = [.. reading.Fans ?? [], .. fans.Fans] };
                    // THERM-36: USB drives the drive watch read; the fixture's parts by their disk number (the reader matches names).
                    if (DriveWatch.Current is { } watch) reading = reading with { Parts = watch.Fill(reading.Parts ?? [], byNumber: source != null) };
                    var now = DateTimeOffset.UtcNow;
                    lock (sync)
                    {
                        // Issue 101: the files (history, fan history, spikes) never stop a sample: the reading, the cooler's
                        // control and the sensor reader carry on, and the failure is logged once and answered by health.
                        void Keep(string what, Action write)
                        {
                            try { write(); }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                errors++;
                                if (logged.TryAdd(what + ": " + ex.Message, Stopwatch.GetTimestamp())) log.Write(what + " failed: " + ex.Message);
                            }
                        }
                        Keep("History", () => history.Add(now.ToUnixTimeMilliseconds(), History.SensorValues(reading)));
                        Keep("Fan history", () => fanHistory.Add(now.ToUnixTimeMilliseconds(), FanValues(reading)));
                        Keep("Spikes", () => spikes.Sample(now, reading, processes));
                        string failing = history.Error ?? fanHistory.Error;
                        if (failing != historyError) { log.Write(failing == null ? "History: writing again." : "History: kept in memory: " + failing); historyError = failing; }
                        latest = reading;
                        max = max with { CpuTemp = Maximum(max.CpuTemp, reading.CpuTemp), GpuTemp = Maximum(max.GpuTemp, reading.GpuTemp) };
                        hardware = reader?.Inventory() ?? [];
                        cpuName = reader?.CpuName;
                        gpuName = reader?.GpuName;
                        sampleTime = now;
                        sampleStamp = Stopwatch.GetTimestamp();
                        samples++;
                        Keep("Data size", () => dataBytes = new DirectoryInfo(directory).EnumerateFiles().Sum(f => f.Length));
                    }
                    cooler?.Sample(reading);
                    failures = 0;
                }
                catch (Exception ex)
                {
                    lock (sync) errors++;
                    if (++failures >= 2 && reader != null && (restarted == 0 || Stopwatch.GetElapsedTime(restarted) >= TimeSpan.FromSeconds(10)))
                    {
                        try { reader.Dispose(); } catch (Exception dispose) { log.Write("Sensor reader dispose failed: " + dispose.Message); }
                        reader = null;
                        restarted = Stopwatch.GetTimestamp();
                        failures = 0;
                        log.Write("Sensor reader restarted after two failed reads.");
                    }
                    long stamp = Stopwatch.GetTimestamp();
                    foreach (var old in logged.Where(p => Stopwatch.GetElapsedTime(p.Value, stamp) >= TimeSpan.FromHours(1)).Select(p => p.Key).ToArray()) logged.Remove(old);
                    if (logged.TryAdd(ex.Message, stamp)) log.Write("Sample failed: " + ex.Message);
                }
                int delay = Math.Max(0, stepMs - (int)Stopwatch.GetElapsedTime(beginning).TotalMilliseconds);
                if (stop.WaitHandle.WaitOne(delay)) break;
            }
        }
        finally
        {
            reader?.Dispose();
            // The fan thread waits on stop's handle, which the caller disposes after Run returns; a read is bounded at 5 s.
            fanThread?.Join(TimeSpan.FromSeconds(15));
        }
    }

    private void ReadLaptopFans(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (resetLaptopFans) { resetLaptopFans = false; fanSample = null; laptopFans = newLaptopFans(); }
                if (laptopFans is { } reader) fanSample = new(reader.Read(), Stopwatch.GetTimestamp());
            }
            catch (Exception ex) { log.Write("Laptop fans: read failed: " + ex.Message); }
            try { if (stop.WaitHandle.WaitOne(500)) break; }
            catch (ObjectDisposedException) { break; }
        }
    }

    /// THERM-33: cooler_rpm while the cooler is connected, and the laptop's "CPU fan" and "GPU fan" (THRM laptopfan), from
    /// the laptop fan reader's fresh sample only, so a board fan with the same name is never taken for them (issue 105).
    private float[] FanValues(Reading reading)
    {
        var laptop = fanSample is { } sample && Stopwatch.GetElapsedTime(sample.Stamp) < FanFresh ? sample.Fans : [];
        float Laptop(string name) => laptop.FirstOrDefault(f => f.Name == name) is { } fan ? History.V(fan.Rpm) : float.NaN;
        return [History.V(cooler?.MeasuredRpm), Laptop("CPU fan"), Laptop("GPU fan")];
    }

    private static float? Maximum(float? before, float? next) => before == null ? next : next == null ? before : Math.Max(before.Value, next.Value);

    public object Dispatch(JsonElement request)
    {
        // Cooler operations can wait on the device for seconds: they never hold the sampler's lock.
        if (cooler != null && request.GetProperty("op").GetString() is string op && op.StartsWith("cooler_", StringComparison.Ordinal))
            return cooler.Dispatch(request);
        // THERM-36, THERM-37: the drives the drive watch read, and the tracked media error counts; read-only.
        if (request.GetProperty("op").GetString() == "drives")
            return DriveWatch.Current?.Answer() ?? new { ok = true, drives = Array.Empty<object>(), tracked = Array.Empty<object>() };
        lock (sync)
        {
            return request.GetProperty("op").GetString() switch
            {
                "health" => new
                {
                    ok = true, version = Program.Version, started, uptime_s = (long)Stopwatch.GetElapsedTime(startStamp).TotalSeconds,
                    samples, errors, last_sample = sampleTime, cpu_name = cpuName, gpu_name = gpuName,
                    pawnio = latest.CpuTemp.HasValue, data_bytes = dataBytes, laptop_fan_reader = laptopFans?.BackendName, history_error = historyError
                },
                "snapshot" => new { ok = true, t = sampleTime, reading = latest, max, last_spike = spikes.Last, stale = sampleStamp == 0 || Stopwatch.GetElapsedTime(sampleStamp).TotalSeconds > 3, cooler = cooler?.Brief() },
                "history" => (fanHistory.Has(String(request, "metric")) ? fanHistory : history).Query(String(request, "metric"), Time(request, "from"), Time(request, "to")),
                "sensors" => new { ok = true, hardware },
                "spikes" => new { ok = true, rows = spikes.Latest(Limit(request)) },
                "configure" => Configure(request),
                "reset_max" => new { ok = true, max = max = new(null, null, DateTimeOffset.UtcNow) },
                "laptop_fans_reset" when fakeLaptopFans => new { ok = resetLaptopFans = true },
                _ => throw new RequestException("unknown op"),
            };
        }
    }

    private object Configure(JsonElement request)
    {
        var config = spikes.Configure(Number(request, "spike_jump"), Number(request, "spike_hot"));
        return new { ok = true, spike_jump = config.SpikeJump, spike_hot = config.SpikeHot };
    }

    private static int Limit(JsonElement request)
    {
        if (!request.TryGetProperty("limit", out var field)) return 200;
        if (field.ValueKind != JsonValueKind.Number || !field.TryGetInt32(out int n) || n is < 1 or > 1000)
            throw new RequestException("limit must be 1..1000");
        return n;
    }

    private static string String(JsonElement request, string key) =>
        request.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : throw new RequestException("invalid " + key);

    internal static DateTimeOffset Time(JsonElement request, string key) =>
        request.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String && field.TryGetDateTimeOffset(out var value)
            ? value.ToUniversalTime() : throw new RequestException("invalid " + key);

    private static float Number(JsonElement request, string key) =>
        request.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number && field.TryGetSingle(out var value)
            ? value : throw new RequestException("invalid " + key);
}
