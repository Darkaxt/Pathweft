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
    private readonly bool canStartPawnIo;
    private sealed record SensorValueResult(double? Value, string Source, double? AgeMs);
    private sealed record SensorResult(SensorValueResult Cpu, SensorValueResult Gpu, string LastFailure, bool Warning);
    private sealed record SensorRequest(bool Recover, TaskCompletionSource<object> Reply, long Queued);
    private SensorRequest sensorRequest;
    private Reading lastTemperature;
    private long failedSince, restartStamp, readingSince;
    private string lastFailure;
    private int failedReads;
    private bool restartNeeded, temperatureStarting, automaticReopenLogged, pawnIoRunning;
    private long pawnIoChecked, closeWarningStamp;
    // THERM-51 fake sensor source: active only with a fixture; not #if DEBUG, because checks run the Release-published service.
    private int fixtureOpened, fixtureClosed;

    public Sampler(string directory, string fixture, int stepMs, ServiceLog log, Cooler.CoolerControl cooler,
        Func<LaptopFanReader> newLaptopFans = null, bool fakeLaptopFans = false, bool canStartPawnIo = false)
    {
        this.canStartPawnIo = canStartPawnIo;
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
        StreamReader source = null;
        using var processes = new ProcessSampler();
        SensorReader reader = null;
        Reading lastFixture = new();
        Thread fanThread = null;
        if (newLaptopFans != null) (fanThread = new Thread(() => ReadLaptopFans(stop)) { IsBackground = true, Name = "Laptop fans" }).Start();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                long beginning = Stopwatch.GetTimestamp();
                SensorRequest request;
                lock (sync) request = sensorRequest;
                if (request != null && Stopwatch.GetElapsedTime(request.Queued) >= TimeSpan.FromSeconds(9))
                {
                    Complete(request, new { ok = false, error = "The sampler did not begin the request in time." });
                    request = null;
                }
                SensorResult before = null;
                string recoveryError = null;
                bool manual = request?.Recover == true;
                bool coolingDown = restartStamp != 0 && Stopwatch.GetElapsedTime(restartStamp) < TimeSpan.FromSeconds(10);
                if (manual && coolingDown)
                {
                    Complete(request, new { ok = false, error = "Wait ten seconds between temperature recovery attempts." });
                    request = null;
                    manual = false;
                }
                if (!coolingDown && (manual || restartNeeded))
                {
                    if (manual) before = TemperatureStatus();
                    recoveryError = ReopenTemperatureReader(ref reader, ref source, manual, stop);
                }
                bool observedTemperature = false;
                try
                {
                    if (stop.IsCancellationRequested) break;
                    if (ReadTemperature(ref reader, ref source, ref lastFixture) is not { } reading)
                    {
                        if (manual) recoveryError = "The temperature reader is still starting.";
                        continue;
                    }
                    bool freshTemperature = TrackTemperature(reading);
                    observedTemperature = true;
                    if (!freshTemperature) reading = reading with { CpuTemp = null, GpuTemp = null, CpuSensors = [], GpuSensors = [] };
                    processes.Snapshot();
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
                    cooler?.Sample(reading, cpuName);
                }
                catch (Exception ex)
                {
                    lock (sync) errors++;
                    if (!observedTemperature) FailedTemperature(ex.Message);
                    long stamp = Stopwatch.GetTimestamp();
                    foreach (var old in logged.Where(p => Stopwatch.GetElapsedTime(p.Value, stamp) >= TimeSpan.FromHours(1)).Select(p => p.Key).ToArray()) logged.Remove(old);
                    if (logged.TryAdd(ex.Message, stamp)) log.Write("Sample failed: " + ex.Message);
                }
                finally
                {
                    if (request != null)
                    {
                        var after = TemperatureStatus();
                        Complete(request, manual ? new { ok = true, before, after, recoveryError } : new { ok = true, reading = after });
                    }
                    int delay = Math.Max(0, stepMs - (int)Stopwatch.GetElapsedTime(beginning).TotalMilliseconds);
                    stop.WaitHandle.WaitOne(delay);
                }
            }
        }
        finally
        {
            lock (sync) sensorRequest?.Reply.TrySetResult(new { ok = false, error = "The sampler stopped." });
            reader?.Dispose();
            source?.Dispose();
            // The fan thread waits on stop's handle, which the caller disposes after Run returns; a read is bounded at 5 s.
            fanThread?.Join(TimeSpan.FromSeconds(15));
        }
    }

    private string ReopenTemperatureReader(ref SensorReader reader, ref StreamReader source, bool manual, CancellationToken stop)
    {
        Volatile.Write(ref restartStamp, Stopwatch.GetTimestamp());
        failedReads = 0;
        restartNeeded = false;
        string error = null;
        try
        {
            reader?.Dispose();
            if (source != null)
            {
                source.Dispose();
                Interlocked.Increment(ref fixtureClosed);
            }
        }
        catch (Exception ex)
        {
            error = "Could not close the temperature reader: " + ex.Message;
            lock (sync) closeWarningStamp = Stopwatch.GetTimestamp();
            NoteFailure(error);
            log.Write(error);
        }
        finally { reader = null; source = null; }
        if (manual)
        {
            if (canStartPawnIo && error == null)
                try { ServiceCommands.PawnIoRunning(startIfStopped: true); }
                catch (Exception ex) { error = "Could not start PawnIO: " + ex.Message; }
            stop.WaitHandle.WaitOne(250);
            if (fixture == null && !stop.IsCancellationRequested) ReadPawnIoRunning(force: true);
            log.Write("Temperature monitoring reinitialization requested.");
        }
        else if (!automaticReopenLogged)
        {
            automaticReopenLogged = true;
            log.Write("Temperature reader reopened after invalid reads.");
        }
        // The next ReadTemperature call opens the replacement on this same sampler thread.
        return error;
    }

    private string pawnIoState = "unknown";

    private bool ReadPawnIoRunning(bool force = false)
    {
        long now = Stopwatch.GetTimestamp();
        if (force || pawnIoChecked == 0 || Stopwatch.GetElapsedTime(pawnIoChecked, now) >= TimeSpan.FromSeconds(30))
        {
            pawnIoChecked = now;
            try
            {
                pawnIoRunning = ServiceCommands.PawnIoRunning();
                pawnIoState = pawnIoRunning ? "running" : "stopped";
            }
            catch (System.ComponentModel.Win32Exception)
            {
                pawnIoRunning = false;
                pawnIoState = "unknown";
            }
        }
        return pawnIoRunning;
    }

    private Reading ReadTemperature(ref SensorReader reader, ref StreamReader source, ref Reading lastFixture)
    {
        temperatureStarting = fixture != null && File.Exists(fixture + ".sensor-starting");
        if (temperatureStarting)
        {
            failedReads = 0;
            return null;
        }
        if (fixture == null) reader ??= new SensorReader(cooler?.GpuChoice.Read ?? true);
        else if (source == null)
        {
            source = File.OpenText(fixture);
            Interlocked.Increment(ref fixtureOpened);
        }
        if (fixture != null && File.Exists(fixture + ".stall")) throw new IOException("Fixture stalled");
        if (source?.ReadLine() is string line)
        {
            using var json = JsonDocument.Parse(line);
            JsonElement value = json.RootElement;
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("reading", out var nested)) value = nested;
            lastFixture = value.Deserialize<Reading>(Protocol.Json) ?? new();
            lastFixture = lastFixture with { Fans = lastFixture.Fans ?? [], Parts = lastFixture.Parts ?? [],
                CpuSensors = lastFixture.CpuSensors ?? [], GpuSensors = lastFixture.GpuSensors ?? [], Gpus = lastFixture.Gpus ?? [] };
        }
        // THERM-31: the cooler chooses the graphics card or none (a sleeping laptop card stays asleep).
        if (reader != null && cooler != null) { var (device, sensor, read) = cooler.GpuChoice; reader.Choose(device, sensor, read); }
        Reading reading;
        Volatile.Write(ref readingSince, Stopwatch.GetTimestamp());
        try { reading = reader?.Read() ?? lastFixture; }
        finally { Volatile.Write(ref readingSince, 0); }
        if (reader == null && cooler != null && !cooler.GpuChoice.Read)
            reading = reading with { GpuTemp = null, GpuHotspot = null, GpuLoad = null, GpuPower = null, GpuMemClock = null, GpuMemTemp = null, GpuSensors = [], Gpu = null };
        if (source != null && FixtureTemps(fixture + ".temp") is (float cpu, float gpu, var gpuKey))
            reading = reading with { CpuTemp = cpu, GpuTemp = gpu, GpuTempKey = gpuKey ?? reading.GpuTempKey };
        if (source != null)
            reading = reading with { TemperatureTime = DateTimeOffset.UtcNow };
        else if (HasTemperature(reading.CpuTemp) || reading.CpuSensors.Length > 0)
            reading = reading with { CpuUsesPawnIo = ReadPawnIoRunning() };
        return reading;
    }

    // THRM monitoring.go / monitoring_tick.go (695dfb5): two consecutive failures trigger a reopen.
    // A reader still starting does not count as a failure.
    private static bool HasTemperature(float? value) => value is float v && float.IsFinite(v) && v is > 0 and < 150;

    private bool TrackTemperature(Reading reading)
    {
        if (!HasTemperature(reading.CpuTemp) && !HasTemperature(reading.GpuTemp)
            && reading.CpuSensors.Length == 0 && reading.GpuSensors.Length == 0)
        {
            FailedTemperature("No valid CPU or GPU temperature.");
            return false;
        }
        failedReads = 0;
        restartNeeded = false;
        automaticReopenLogged = false;
        lock (sync) { lastTemperature = reading; failedSince = 0; }
        return true;
    }

    private void FailedTemperature(string reason)
    {
        if (++failedReads >= 2) restartNeeded = true;
        NoteFailure(reason);
    }

    private void NoteFailure(string reason)
    {
        lock (sync)
        {
            if (failedSince == 0) failedSince = Stopwatch.GetTimestamp();
            lastFailure = reason;
        }
    }

    private string RecentCloseWarning => closeWarningStamp != 0 && Stopwatch.GetElapsedTime(closeWarningStamp) < TimeSpan.FromSeconds(10)
        ? "Pathweft could not close the previous temperature reader. It will try sampling with a replacement." : null;
    private bool TemperatureWarning => Aged(failedSince) || Aged(Volatile.Read(ref readingSince)) || RecentCloseWarning != null;
    private static bool Aged(long stamp) => stamp != 0 && Stopwatch.GetElapsedTime(stamp) >= TimeSpan.FromSeconds(2);

    private SensorResult TemperatureStatus()
    {
        // Read settings outside the sampler lock. Use the same selection routine as the cooler curve.
        var cfg = new Cooler.CoolerConfig();
        if (cooler != null)
        {
            cfg.CpuSensors = cooler.CpuChoice;
            (cfg.GpuDevice, cfg.GpuSensor, cfg.ReadGpu) = cooler.GpuChoice;
        }
        lock (sync)
        {
            var r = lastTemperature ?? new Reading();
            var selected = Cooler.CoolerControl.Resolve(cfg, r);
            bool retained = failedSince != 0 || temperatureStarting;
            string cpu = retained ? "Fallback (last valid CPU reading)"
                : r.CpuUsesPawnIo ? "PawnIO (LibreHardwareMonitor CPU)" : "Fallback (LibreHardwareMonitor CPU)";
            string gpu = retained ? "Fallback (last valid GPU reading)" : "Fallback (LibreHardwareMonitor GPU)";
            double age = (DateTimeOffset.UtcNow - r.TemperatureTime).TotalMilliseconds;
            SensorValueResult Result(int value, string source) => value > 0 ? new(value, source, Math.Max(0, age)) : new(null, null, null);
            return new(Result(selected.Cpu, cpu), Result(selected.Gpu, gpu), lastFailure, TemperatureWarning);
        }
    }

    private object QueueTemperature(bool recover)
    {
        SensorRequest request;
        lock (sync)
        {
            if (sensorRequest != null) throw new RequestException("A temperature operation is already running.");
            sensorRequest = request = new(recover, new(TaskCreationOptions.RunContinuationsAsynchronously), Stopwatch.GetTimestamp());
        }
        if (!((IAsyncResult)request.Reply.Task).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(12)))
            throw new RequestException("The sampler did not reply. The result is unknown; do not retry automatically.");
        return request.Reply.Task.GetAwaiter().GetResult();
    }

    private void Complete(SensorRequest request, object result)
    {
        lock (sync)
        {
            sensorRequest = null;
            request.Reply.TrySetResult(result);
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
        string operation = request.GetProperty("op").GetString();
        if (operation is "sensor_test" or "sensor_recover") return QueueTemperature(operation == "sensor_recover");
        // Cooler operations can wait on the device for seconds: they never hold the sampler's lock.
        if (cooler != null && request.GetProperty("op").GetString() is string op
            && (op.StartsWith("cooler_", StringComparison.Ordinal) || op == "noise_lease"))
            return cooler.Dispatch(request);
        // LN-01..LN-06: the laptop's controls run on their own thread and can wait on the firmware for seconds.
        if (operation.StartsWith("laptop_", StringComparison.Ordinal) && operation != "laptop_fans_reset")
            return Program.ActiveLaptop?.Dispatch(request) ?? throw new RequestException("unknown op");
        if (operation.StartsWith("lamps_", StringComparison.Ordinal))
            return Program.ActiveLamps?.Dispatch(request) ?? throw new RequestException("unknown op");
        if (operation == "lights_screen") return Program.ActiveScreen?.Dispatch(request) ?? throw new RequestException("unknown op");
        // OSD-03: real-time ETW frame-rate session.
        if (operation is "frames_start" or "frames" or "frames_stop" or "frames_selftest")
            return Program.ActiveFrames?.Dispatch(request) ?? new { ok = true, active = false, fps = (double?)null, low = (double?)null, ms = (double?)null };
        // THERM-36, THERM-37: the drives the drive watch read, and the tracked media error counts; read-only.
        if (request.GetProperty("op").GetString() == "drives")
            return DriveWatch.Current?.Answer() ?? new { ok = true, drives = Array.Empty<object>(), tracked = Array.Empty<object>() };
        lock (sync)
        {
            return request.GetProperty("op").GetString() switch
            {
                "sensor_fixture_state" when fixture != null => new
                {
                    ok = true, opened = Volatile.Read(ref fixtureOpened), closed = Volatile.Read(ref fixtureClosed),
                    cooling_down = Volatile.Read(ref restartStamp) is long attempt && attempt != 0 && Stopwatch.GetElapsedTime(attempt) < TimeSpan.FromSeconds(10),
                },
                "health" => new
                {
                    ok = true, version = Program.Version, started, uptime_s = (long)Stopwatch.GetElapsedTime(startStamp).TotalSeconds,
                    samples, errors, last_sample = sampleTime, cpu_name = cpuName, gpu_name = gpuName,
                    pawnio = latest.CpuTemp.HasValue && (latest.CpuUsesPawnIo || fixture != null),
                    has_cpu_temp = latest.CpuTemp.HasValue,
                    sensor_ready = sampleStamp != 0 && !temperatureStarting && !TemperatureWarning,
                    pawnio_state = fixture != null ? (latest.CpuTemp.HasValue ? "running" : "unknown") : pawnIoState,
                    data_bytes = dataBytes,
                    laptop_fan_reader = laptopFans?.BackendName, history_error = historyError
                },
                "snapshot" => new
                {
                    ok = true, t = sampleTime, reading = latest, max, last_spike = spikes.Last,
                    stale = sampleStamp == 0 || Stopwatch.GetElapsedTime(sampleStamp).TotalSeconds > 3,
                    cooler = cooler?.Brief(), sensor_warning = TemperatureWarning, sensor_warning_detail = RecentCloseWarning,
                    sensor_ready = sampleStamp != 0 && !temperatureStarting && !TemperatureWarning,
                    pawnio_state = fixture != null ? (latest.CpuTemp.HasValue ? "running" : "unknown") : pawnIoState,
                    cpu_temp_needs_pawnio = !latest.CpuTemp.HasValue && (fixture == null && pawnIoState == "stopped")
                },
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
