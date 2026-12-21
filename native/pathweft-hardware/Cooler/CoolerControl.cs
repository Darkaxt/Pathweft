// THERM-15/16: the cooler service: connection and reconnection, the fan curve, manual gears and fixed speed, the lights,
// suspend handling and the pipe operations. Ported from THRM internal/coreapp (monitoring.go, system_device.go,
// config_control.go) and internal/smartcontrol (target.go, helpers.go). All device work runs on the control thread.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace Pathweft.Hardware.Cooler;

internal sealed partial class CoolerControl : IDisposable
{
    private static readonly int[] ReconnectDelays = [2, 5, 10, 15, 20, 30, 30, 60, 60, 60];
    private static readonly string[] ThrmProcesses = ["THRM Core", "BS2PRO-Core"];

    private readonly string path;
    private readonly ServiceLog log;
    private readonly CoolerOpener open;
    private readonly string thrmPipe;
    // THERM-53: BS1 BLE address memory (in-memory only), unknown-family 15-min scan throttle, and USB unresponsive flag.
    private static readonly TimeSpan UnknownBleScanInterval = TimeSpan.FromMinutes(15);
    private ulong? lastBleAddress;
    private long lastBleScanAt;
    private bool bs1Unresponsive;
    private readonly object sync = new();
    private readonly BlockingCollection<Action> work = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Thread thread;
    private readonly LaptopFollow laptop;
    /// THERM-33: THRM's event timeline (connect, disconnect, automatic control, curve switches, sleep, resume, start).
    public CoolerTimeline Timeline { get; }
    // THERM-33: a wake is one resume event, whichever of Windows' two resume notices comes first.
    private bool resumeRecorded = true;
    private long resumeRecordedAt;
    /// THERM-32: the Flydigi Space Station compatibility setting; null where it is not available (console mode without
    /// --flydigi-fake), so verification never touches the registry.
    private readonly FlydigiCompat flydigi;
    private FlydigiStatus flydigiStatus;
    private long flydigiChecked;
    private string scheduleFailure;
    /// Verification only (cooler_clock): the local time the schedule sees.
    private DateTime? clock, clockAfterLightReservation;
    private CoolerConfig config;
    private CoolerDevice device;
    private Reading latest;
    private string state = "off", error, lightsError, fallbackNotice;
    private bool thrmRunning, suspended, replayed, lightsApplied, outputsStopped;
    private volatile bool shutDown;
    private long thrmChecked, nextConnect;
    private int reconnectIndex;

    // THERM-29 (THRM system_device.go): Disconnect keeps the cooler closed until Connect (in memory only, as THRM); why the last
    // connection attempt failed, for Connect's answer; when the cooler connected, for the start-up wait for a temperature.
    private static readonly TimeSpan StartupTempWait = TimeSpan.FromSeconds(25);
    private bool userDisconnected;
    private bool replayNextConnection = true, replayDeferred;
    private int connectedSampleSeq;
    private string connectFailure;
    private long connectedAt;

    // THERM-28 (THRM monitoring_tick.go): readings carry their arrival time and sequence, so a stalled sensor source counts as
    // invalid instead of repeating its last temperature, and one control decision is made per new reading.
    private readonly long controlStarted = Stopwatch.GetTimestamp();
    private long sampleAt, lastInvalidAt, lastStep;
    private int sampleSeq, seenSeq;

    // THERM-28 (THRM system_device.go): after an automatic wake (no one at the PC) the cooler is not taken back until you are,
    // or for 10 minutes; meanwhile its fan is held quiet.
    private static readonly TimeSpan WakeDeferral = TimeSpan.FromMinutes(10), QuietRetry = TimeSpan.FromSeconds(10);
    private bool resumeWanted, deferring, quietHeld;
    private long deferStart, lastQuietTry;

    // Curve loop state (THRM monitoring.go).
    private double ema;
    private bool emaReady, safeFallback;
    private int emaCount = 1, invalid, lastTarget = -1, controlTemp, tick, rampSeq = -1, rampBase = -1;
    private readonly List<int> raw = new(), averages = new();
    // THERM-31: the temperature inputs the smoothing and spike histories were built from.
    private string inputKey;
    // THERM-30 (THRM device/rgb.go updateSmartTemperatureLightLocked): the by-temperature light. lightBands is null while it is
    // not active on this connection; lightPreset -1 is unknown (never sent, or the last send failed). A preset change waits
    // until the new preset has been wanted for 3 s and 5 s have passed since the last attempt; a band with the same preset
    // sends nothing.
    private static readonly TimeSpan LightConfirm = TimeSpan.FromSeconds(3), LightSpacing = TimeSpan.FromSeconds(5);
    private int lightBand = -1, lightPreset = -1, lightHysteresis, pendingPreset = -1;
    private LightBand[] lightBands;
    private long pendingSince, lastLightTry;

    // THERM-26/40: steady-state learning (THRM monitoring_learning.go): one continuous observer and thermal response
    // filter per learning session; offsets saved every 3 minutes and before sleep and stop.
    private readonly ThermalResponse thermalResponse = new();
    private SteadyObserver observer;
    private string observerKey, learningState = "paused";
    private CoolerStatus lastLearnFan;
    private DateTimeOffset lastLearnTick;
    private bool learnedUnsaved;
    private long lastLearnSave;
    private DateTimeOffset? learnedAt;

    /// open is null when no device may be opened (console mode without --cooler-fake); thrmPipe replaces the THRM process
    /// check for verification.
    public CoolerControl(string directory, ServiceLog log, CoolerOpener open, string thrmPipe, ILaptopFirmware laptopFirmware = null,
        IFlydigiHost flydigiHost = null)
    {
        if (flydigiHost != null) flydigi = new FlydigiCompat(flydigiHost, directory);
        laptop = new LaptopFollow(laptopFirmware ?? new NoLaptopFirmware(), log, Path.Combine(directory, "laptop-fans.json"));
        fnq = new LenovoFnQ(laptopFirmware ?? new NoLaptopFirmware(), log, raw => work.Add(() => FnQChanged(raw)), laptopFirmware is WmiLaptopFirmware);
        path = Path.Combine(directory, "cooler.json");
        this.log = log;
        this.open = open;
        this.thrmPipe = thrmPipe;
        config = CoolerConfig.Load(path);
        log.Verbose = config.DebugMode;
        Timeline = new CoolerTimeline(directory, log);
        Timeline.Add(CoolerTimeline.Mode, CoolerTimeline.CoreStarted);
        work.Add(() => SyncFnQ(config));
        thread = new Thread(Loop) { IsBackground = true, Name = "Cooler control" };
        thread.Start();
    }

    /// Called by the sampler after every reading (once a second).
    public void Sample(Reading reading, string cpuName = null)
    {
        lock (sync)
        {
            latest = reading;
            benefitSampleCpu = cpuName;
            sampleAt = Stopwatch.GetTimestamp();
            sampleSeq++;
        }
    }

    public object Dispatch(JsonElement request)
    {
        string op = request.GetProperty("op").GetString();
        return op switch
        {
            "cooler_status" => Status(),
            "cooler_test_temperature" => TestTemperature(),
            "cooler_diagnostics" => Diagnostics(),
            "cooler_set" => Run(() => Set(request)),
            "cooler_curve" => Run(() => { RefuseDuringTest(); return Curve(request); }),
            "cooler_import" => Run(() => { RefuseDuringTest(); return Import(request); }),
            "cooler_device" => Run(() => DeviceInfo(request)),
            "cooler_maintenance" => Run(() => { RefuseDuringTest(); return Maintenance(request); }),
            "cooler_firmware" => Firmware(request),
            "cooler_benefit" => Run(() => BenefitRequest(request)),
            "noise_lease" => Run(() => NoiseLeaseRequest(request)),
            "cooler_debug" => DebugSnapshot(),
            "cooler_debug_send" => Run(() => { RefuseDuringTest(); return DebugSend(request); }),
            "cooler_timeline" => Timeline.Query(Sampler.Time(request, "from"), Sampler.Time(request, "to")),
            // Verification only (console instance with a fake THRM pipe): the service's power events.
            "cooler_power" when thrmPipe != null => Power(request),
            "cooler_clock" when thrmPipe != null => Clock(request),
            _ => throw new RequestException("unknown op"),
        };
    }

    private object Run(Func<object> action)
    {
        var done = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        int phase = 0; // 0 waiting, 1 started, 2 given up: a request that timed out before it started never runs later.
        work.Add(() =>
        {
            if (Interlocked.CompareExchange(ref phase, 1, 0) != 0) { done.TrySetCanceled(); return; }
            try { done.SetResult(action()); }
            catch (Exception ex) { done.SetException(ex); }
        });
        // Wait on the handle: Task.Wait would throw the AggregateException of a refusal and lose its message.
        if (!((IAsyncResult)done.Task).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(15)))
            throw new RequestException(Interlocked.CompareExchange(ref phase, 2, 0) == 0
                ? "the cooler service was busy; the change was not made"
                : "the cooler did not answer in time");
        try { return done.Task.GetAwaiter().GetResult(); }
        catch (CoolerException ex) { throw new RequestException(ex.Message); }
    }

    /// THERM-33: the cooler's measured speed for the fan history while it is connected and its status is fresh; null
    /// otherwise, so a cached speed is never recorded as a reading (issue 108).
    public float? MeasuredRpm { get { lock (sync) return device is { StatusFresh: true, Status: { } s } ? s.CurrentRpm : null; } }

    /// THERM-31: the graphics card and GPU sensor the sampler chooses by (null: automatic) and whether it reads cards at all.
    public (string Device, string Sensor, bool Read) GpuChoice { get { lock (sync) return (config.GpuDevice, config.GpuSensor, config.ReadGpu); } }
    public string[] CpuChoice { get { lock (sync) return config.CpuSensors; } }

    private object Status()
    {
        lock (sync)
        {
            var d = device;
            var s = d?.Status;
            return new
            {
                ok = true, enabled = config.Enabled, state, error = Errors(), thrm_running = thrmRunning,
                model = d?.Model, firmware = d?.Firmware, tier = d?.Tier,
                family = d == null ? null : (d.IsBs1 ? "bs1" : "bs23"),
                transport = d == null ? null : (d.Transport == CoolerTransport.Ble ? "ble" : "usb"),
                bs1_unresponsive = bs1Unresponsive,
                current_rpm = s?.CurrentRpm, target_rpm = s?.TargetRpm, realtime = s?.Realtime, gear = s?.Gear > 0 ? CoolerConfig.Gears[s.Gear - 1] : null,
                control_temp = config.Mode == "curve" && controlTemp > 0 ? controlTemp : (int?)null,
                commanded_rpm = lastTarget >= 0 ? lastTarget : (int?)null,
                light_band = config.Lights == "smart_temp" && lightBand >= 0 && lightPreset >= 0 ? lightBand : (int?)null,
                accent_replay_pending = accentReplayPending,
                gear_table = d?.GearTable,
                gear_limit = d?.GearLimit,
                top_rpm = d?.TopRpm, max_gear = s?.MaxGear, max_code = s?.MaxCode,
                light_temp = LightTemperature(config, latest, sampleAt),
                sample_ready = sampleSeq != (d != null ? connectedSampleSeq : 0),
                laptop = laptop.Snapshot(),
                flydigi = FlydigiSnapshot(),
                fnq = new { supported = fnqSupported, running = fnq.Running, mode = fnq.Raw > 0 ? LenovoFnQ.ModeName(fnq.Raw) : null, error = fnq.Error },
                learned_at = learnedAt,
                learning = new { state = LearningState(config, d, s) },
                control_source = latest == null ? null : Resolve(config, latest).Source,
                sensor_error = SensorError(config, latest, sampleAt),
                sensors = latest == null ? null : new
                {
                    cpu = latest.CpuSensors ?? [], gpu = latest.GpuSensors ?? [], gpus = latest.Gpus ?? [], selected_gpu = latest.Gpu,
                },
                config,
            };
        }
    }

    /// THERM-31: a fresh reading whose CPU temperature the curve needs but cannot get is named.
    private static string SensorError(CoolerConfig cfg, Reading reading, long at) =>
        reading != null && at != 0 && Stopwatch.GetElapsedTime(at) <= TimeSpan.FromSeconds(3) && Resolve(cfg, reading).CpuMissing
            ? "The CPU temperature cannot be read" : null;

    private string Errors()
    {
        var all = new[] { error, lightsError, fallbackNotice }.Where(e => e != null).ToArray();
        return all.Length == 0 ? null : string.Join("; ", all);
    }

    /// THERM-16: the snapshot's cooler line while Pathweft controls a connected cooler (the readout's fan speed); null otherwise,
    /// and the readout then falls back to THRM's pipe (THERM-09).
    public object Brief()
    {
        lock (sync)
        {
            if (!config.Enabled || device?.Status is not { } s) return null;
            return new { model = device.Model, current_rpm = s.CurrentRpm, target_rpm = s.TargetRpm, top_rpm = device.TopRpm, mode = config.Mode };
        }
    }

    private void Loop()
    {
        while (!stop.IsCancellationRequested)
        {
            try { Step(); }
            catch (Exception ex) when (ex is CoolerException or IOException or InvalidOperationException)
            {
                lock (sync) error = ex.Message;
                log.Write("Cooler: " + ex.Message);
            }
            try
            {
                if (work.TryTake(out var action, testLease != null ? 50 : 1000, stop.Token)) action();
                while (work.TryTake(out action)) action();
            }
            catch (OperationCanceledException) { break; }
        }
        // THERM-28: a shutdown whose outputs were not stopped yet (no device then) is applied before the device is closed.
        EndTest(shutDown ? "shutdown" : "service_stopped");
        if (shutDown && !outputsStopped) StopOutputs();
        SaveLearned(force: true);
        Release(handBack: false);
        fnq.Dispose();
        laptop.Dispose();
    }

    private void Step()
    {
        CoolerConfig cfg;
        lock (sync) cfg = config;
        if (shutDown) { SetState("shutdown"); return; }
        CheckThrm();
        if (StepTest()) return;
        cfg = ApplySchedule(cfg);
        EnsureFlydigi(cfg);
        // THERM-28 (THRM maybeRecoverFromSystemResume): a long gap between steps with no recent frame from the cooler means the
        // PC slept without a sleep notice reaching us; the link is reopened at once.
        long stepAt = Stopwatch.GetTimestamp();
        if (lastStep != 0 && Stopwatch.GetElapsedTime(lastStep, stepAt) > TimeSpan.FromSeconds(30) && device is { Alive: false } && !suspended)
        {
            log.Write($"Cooler: no control step for {Stopwatch.GetElapsedTime(lastStep, stepAt).TotalSeconds:0} s and no recent frame from the cooler; reconnecting.");
            replayNextConnection = true;
            Release(handBack: false);
            SetState("no_device");
            reconnectIndex = 0;
            nextConnect = 0;
        }
        lastStep = stepAt;
        if (suspended && deferring)
        {
            if (Stopwatch.GetElapsedTime(deferStart) >= WakeDeferral)
            {
                log.Write("Cooler: 10 minutes after an automatic wake; taking the cooler back.");
                EndDeferral();
            }
            else
            {
                if (resumeWanted && !userDisconnected && cfg.Enabled && !thrmRunning && !quietHeld && (lastQuietTry == 0 || Stopwatch.GetElapsedTime(lastQuietTry) >= QuietRetry))
                    HoldQuiet();
                laptop.Restore();
                SetState("wake_deferred");
                return;
            }
        }
        if (!cfg.Enabled || suspended || thrmRunning)
        {
            Release(handBack: false);
            laptop.Restore();
            SetState(suspended ? "suspended" : !cfg.Enabled ? "off" : "thrm_running");
            return;
        }
        if (userDisconnected)
        {
            // THERM-29 (THRM DisconnectDevice): you disconnected the cooler; it stays closed, without reconnecting, until you
            // connect it again.
            Release(handBack: false);
            laptop.Restore("off", now: laptop.Following);
            SetState("disconnected");
            return;
        }
        if (device is { Broken: true })
        {
            Release(handBack: false);
            SetState("no_device");
            Schedule("Cooler connection lost");
        }
        if (device == null)
        {
            // THERM-25: the cooler is gone: the laptop's own table goes back at once, so its fans follow the temperature again.
            laptop.Restore(cfg.LaptopFollow ? "cooler_lost" : "off", now: laptop.Following);
            if (Stopwatch.GetTimestamp() < nextConnect) return;
            Connect();
            if (device == null || shutDown) return;
        }
        // THERM-46: monitor the device without taking control back until a new setting is applied.
        if (replayDeferred)
        {
            FollowButton(ref cfg);
            laptop.Restore(cfg.LaptopFollow ? "waiting" : "off");
            return;
        }
        // THERM-29 (THRM applyStartupDeviceConfig): the curve waits up to 25 s after connecting for its first temperature, so the
        // replayed speed follows the temperature rather than a guess.
        if (!replayed && cfg.Mode == "curve" && FreshTemp(cfg) <= 0 && Stopwatch.GetElapsedTime(connectedAt) < StartupTempWait) return;
        if (!replayed) Replay(cfg, startup: true);
        if (shutDown) return;
        if (!lightsApplied)
        {
            // THERM-28 (THRM replayDeviceConfig): a light failure is reported and does not stop the fan control.
            try { ApplyLights(cfg); }
            catch (CoolerException ex)
            {
                lightsApplied = true;
                lock (sync) lightsError = "Lights: " + ex.Message;
                log.Write("Cooler: applying the lights failed: " + ex.Message);
            }
        }
        bool retake = FollowButton(ref cfg);
        Control(cfg, force: retake);
        // THERM-24: the laptop's own fans follow the cooler's speed; on the safe fallback the firmware's own curve takes over.
        // THERM-25: until the cooler's speed is known (just connected, no status yet) the laptop keeps its own table.
        int rpm = lastTarget >= 0 ? lastTarget : device?.Status?.TargetRpm ?? -1;
        if (cfg.LaptopFollow && !safeFallback && device != null && rpm >= 0)
        {
            // S207: the share is of the top speed the cooler reports on its power now (THRM's reading: 2,760, 3,300 or 4,000 RPM),
            // not the gear slots' current speeds; on the curve each laptop fan follows its own chip's temperature.
            laptop.Follow(rpm, device.TopRpm, cfg.Mode == "curve" ? LaptopCurve(cfg) : null);
        }
        else laptop.Restore(cfg.LaptopFollow && device != null ? "waiting" : "off");
        SaveLearned(force: false);
    }

    private bool FollowButton(ref CoolerConfig cfg)
    {
        bool retake = false;
        if (device?.TakeButtonGear() is int pressed and > 0 && cfg.Mode == "curve")
        {
            if (cfg.FollowCoolerButton)
            {
                // THERM-29 (THRM handleDeviceSwitchedToManual): the button's gear wins; the curve is turned off and saved so.
                var next = cfg.Clone();
                next.Mode = "gear";
                next.Gear = CoolerConfig.Gears[pressed - 1];
                next.Normalize();
                Save(next);
                cfg = next;
                lock (sync) lastTarget = -1;
                log.Write($"Cooler: the cooler's own button chose gear {pressed}; the curve is off (Follow the cooler's button).");
            }
            else
            {
                // THRM's default (keep the configuration): the curve takes the fan back at once.
                lock (sync) lastTarget = -1;
                retake = true;
                log.Write($"Cooler: the cooler's own button chose gear {pressed}; the curve keeps control.");
            }
        }
        return retake;
    }

    /// The active curve's speed at a temperature, with its learned offsets as the cooler uses them (THERM-24, S207).
    private static Func<int, int> LaptopCurve(CoolerConfig cfg)
    {
        var profile = cfg.Active;
        var curve = profile.Points;
        if (curve.Length < 2) return null;
        var (min, max) = Bounds(curve);
        var offsets = profile.Offsets;
        var tuning = cfg.Tuning;
        return temp =>
        {
            int rpm = Target(temp, curve, offsets, tuning);
            if (rpm <= 0) rpm = Interpolate(temp, curve);
            return Math.Clamp(rpm, min, max);
        };
    }

    private void CheckThrm()
    {
        if (thrmPipe != null)
        {
            thrmRunning = Directory.EnumerateFiles(@"\\.\pipe\").Any(p => Path.GetFileName(p) == thrmPipe);
            return;
        }
        if (thrmChecked != 0 && Stopwatch.GetElapsedTime(thrmChecked) < TimeSpan.FromSeconds(5)) return;
        thrmChecked = Stopwatch.GetTimestamp();
        bool running = false;
        foreach (string name in ThrmProcesses)
        {
            var found = Process.GetProcessesByName(name);
            running |= found.Length > 0;
            foreach (var p in found) p.Dispose();
        }
        lock (sync) thrmRunning = running;
    }

    /// THERM-53 (THRM device.go): family-memory BLE scan permission rule.
    internal static bool ShouldAllowBleScan(bool manual, string lastFamily, bool hasScannedBefore, TimeSpan sinceLastScan)
    {
        if (manual) return true;
        if (lastFamily == "bs23") return false;
        if (lastFamily == "bs1") return true;
        return !hasScannedBefore || sinceLastScan >= UnknownBleScanInterval;
    }

    private void Connect(bool manual = false)
    {
        if (open == null) { connectFailure = "This instance opens no cooler."; SetState("no_device"); Schedule(null); return; }
        string lastFamily;
        lock (sync) lastFamily = config.LastFamily;
        bool allowBle = ShouldAllowBleScan(manual, lastFamily, lastBleScanAt != 0,
            lastBleScanAt == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(lastBleScanAt));
        if (allowBle && !manual && lastFamily == null) lastBleScanAt = Stopwatch.GetTimestamp();

        CoolerOpenResult result;
        connectFailure = "No cooler was found. Check that it is plugged in.";
        try { result = open(allowBle, lastBleAddress); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result = new(null);
            connectFailure = "The cooler could not be opened: " + ex.Message;
            log.Write("Cooler: open failed: " + ex.Message);
        }
        if (result.Bs1Unresponsive)
        {
            const string msg = "The BS1 cooler over USB did not respond. Unplug and replug it.";
            lock (sync) { bs1Unresponsive = true; error = msg; }
            connectFailure = msg;
            SetState("unresponsive");
            Schedule("Cooler: BS1 USB HID did not respond to probe; unplug and replug it.");
            return;
        }
        if (result.BleUnavailable)
        {
            lock (sync) bs1Unresponsive = false;
            connectFailure = "Bluetooth unavailable";
            SetState("no_device");
            Schedule("Cooler: Bluetooth unavailable.");
            return;
        }
        var link = result.Link;
        if (link == null) { lock (sync) bs1Unresponsive = false; SetState("no_device"); Schedule(null); return; }
        var next = new CoolerDevice(link, log);
        lock (sync) next.SetDebugCapture(config.DebugMode);
        try { next.Query(); }
        catch (CoolerException ex)
        {
            next.Dispose();
            connectFailure = "The cooler did not answer: " + ex.Message;
            Schedule("Cooler query failed: " + ex.Message);
            return;
        }
        // THERM-28 (THRM waitForDeviceReady): an opened handle that never answers is not a connected cooler.
        if (!next.WaitReady())
        {
            next.Dispose();
            SetState("no_device");
            connectFailure = "The cooler opened but did not answer within 6 s.";
            Schedule("Cooler: the device opened but did not answer within 6 s; trying again later.");
            return;
        }
        if (shutDown) { next.Dispose(); return; }
        if (result.BleAddress.HasValue) lastBleAddress = result.BleAddress;
        string fam = next.IsBs1 ? "bs1" : "bs23";
        bool saveFamily = false;
        CoolerConfig snapshot = null;
        lock (sync)
        {
            device = next; state = "connected"; error = null; lightsError = null; bs1Unresponsive = false;
            connectedSampleSeq = sampleSeq;
            replayDeferred = !replayNextConnection && config.FollowCoolerButton;
            replayNextConnection = false;
            if (config.LastFamily != fam) { config.LastFamily = fam; saveFamily = true; snapshot = config; }
        }
        if (saveFamily)
        {
            try { snapshot.Save(path); }
            catch (IOException ex) { log.Write("Cooler: saving last device family failed: " + ex.Message); }
        }
        Timeline.Add(CoolerTimeline.Mode, CoolerTimeline.DeviceConnected);
        reconnectIndex = 0;
        replayed = lightsApplied = accentReplayPending = false;
        ResetSmartLight();
        lastTarget = -1;
        connectFailure = null;
        connectedAt = Stopwatch.GetTimestamp();
        log.Write($"Cooler: connected {next.Model} via {next.TransportName} (firmware {next.Firmware ?? "unknown"}, tier {next.Tier}).");
    }

    private void Schedule(string reason)
    {
        if (reason != null) log.Write(reason);
        int delay = ReconnectDelays[Math.Min(reconnectIndex, ReconnectDelays.Length - 1)];
        reconnectIndex++;
        nextConnect = Stopwatch.GetTimestamp() + delay * Stopwatch.Frequency;
        log.Debug($"Cooler: next reconnect attempt in {delay} s (attempt {reconnectIndex}).");
    }

    private void SetState(string next) { lock (sync) state = next; }

    /// Hands the fan back to the remembered manual gear when Pathweft stops controlling it (turned off), so the cooler
    /// does not stay at a stale realtime speed; then closes the device.
    private void Release(bool handBack)
    {
        EndTest("disconnected");
        var d = device;
        if (d == null) return;
        if (handBack && !d.Broken)
        {
            CoolerConfig cfg;
            lock (sync) cfg = config;
            try { var (gear, rpm) = ConfiguredGear(cfg, d.GearLimit); d.SelectGear(gear, rpm); }
            catch (CoolerException ex) { log.Write("Cooler: hand back to the manual gear failed: " + ex.Message); }
        }
        d.Dispose();
        log.Debug($"Cooler: disconnected {d.Model} (handBack={handBack}).");
        lock (sync) { device = null; lastTarget = -1; ResetSmartLight(); safeFallback = false; fallbackNotice = null; }
        ResetThermalHistory();
        Timeline.Add(CoolerTimeline.Disconnect, CoolerTimeline.DeviceDisconnected);
    }

    /// THRM's startup replay: the mode's speed, then gear light, smart start/stop and power-on start. THERM-28 (THRM
    /// replayDeviceConfig): each step runs on its own; failures are collected and reported, and control continues.
    private void Replay(CoolerConfig cfg, bool mode = true, bool startup = false)
    {
        var steps = ReplayWithSteps(cfg, mode, startup, includeLights: false, explicitLights: false, preRealtimeTarget: null);
        var failed = steps.Where(s => !s.Ok).Select(s => s.Step + ": " + s.Error).ToList();
        if (failed.Count == 0) return;
        string text = "Restoring settings failed: " + string.Join("; ", failed);
        lock (sync) error = text;
        log.Write("Cooler: " + text + ".");
    }

    private void ApplyMode(CoolerConfig cfg, bool startup = false)
    {
        bool wasCurve;
        lock (sync) wasCurve = config.Mode == "curve";
        if (cfg.Mode != "curve" || !wasCurve)
        {
            lastTarget = -1;
            emaReady = false;
        }
        switch (cfg.Mode)
        {
            case "fixed": device.SetRpm(cfg.FixedRpm); lock (sync) lastTarget = cfg.FixedRpm; break;
            case "gear": { var (gear, rpm) = ConfiguredGear(cfg, device.GearLimit); device.SelectGear(gear, rpm); break; }
            default: if (startup) StartupCurve(cfg); else Control(cfg, force: true); break;
        }
    }

    /// THERM-29 (THRM supportedManualGear): a saved gear above what this cooler can select is clamped when it is sent, with that
    /// gear's speed; the setting keeps the gear you chose.
    private static (int Gear, int Rpm) ConfiguredGear(CoolerConfig cfg, int limit)
    {
        int gear = Math.Clamp(cfg.GearIndex + 1, 1, Math.Max(1, limit));
        // The level is the one saved for the gear actually sent (THRM system_device.go: the clamped gear's own level).
        int level = Math.Max(0, Array.IndexOf(CoolerConfig.Levels, cfg.GearLevels.GetValueOrDefault(CoolerConfig.Gears[gear - 1], "medium")));
        return (gear, cfg.GearRpm[gear - 1][level]);
    }

    /// THERM-29 (THRM automaticReplayTargetRPM): after connecting, a cooler already under realtime control keeps the speed it
    /// reports, 0 included; otherwise the curve's speed at the current temperature (without learned offsets), else at its
    /// first point. The next reading's decision moves on from there.
    private void StartupCurve(CoolerConfig cfg)
    {
        var curve = cfg.Active.Points;
        int temp = FreshTemp(cfg, out int seq);
        bool keep = device.Status is { Realtime: true };
        int rpm = keep ? device.Status.TargetRpm
            : temp > 0 ? Math.Clamp(Interpolate(temp, curve), Bounds(curve).Min, Bounds(curve).Max)
            : curve.Length > 0 ? curve[0][1] : 0;
        rpm = Math.Clamp(rpm, 0, CoolerDevice.MaxRpm);
        // The status shows the temperature the replayed speed came from, as after any control step.
        try { device.SetRpm(rpm); lock (sync) { lastTarget = rpm; if (!keep && temp > 0) controlTemp = temp; } }
        catch (CoolerException) { lock (sync) lastTarget = -1; throw; }
        // The replayed speed holds until the next reading: the reading it came from is not decided on again (a realtime 0 RPM
        // would otherwise be overridden by the same sample at once).
        seenSeq = seq;
    }

    /// The temperature the curve follows, from a reading no older than 3 s; 0 when there is none.
    private int FreshTemp(CoolerConfig cfg) => FreshTemp(cfg, out _);

    private int FreshTemp(CoolerConfig cfg, out int seq)
    {
        Reading reading;
        long at;
        lock (sync) { reading = latest; at = sampleAt; seq = sampleSeq; }
        bool fresh = reading != null && at != 0 && Stopwatch.GetElapsedTime(at) <= TimeSpan.FromSeconds(3);
        return fresh ? Resolve(cfg, reading).Temp : 0;
    }

    /// THERM-31: what one reading gives the curve: the CPU and GPU temperatures it uses, the one it follows, that choice in
    /// words, and whether the CPU temperature it needs is missing. The start-up wait, the control step, the status and the
    /// sensor error all take it from here.
    /// Inputs names the sensors and card the temperature it follows comes from (not their values), so the smoothing and the
    /// spike filter start afresh when that changes, whether by a setting, a sensor that is gone or the automatic choice.
    internal sealed record ControlInput(int Cpu, int Gpu, int Temp, string Source, bool CpuMissing, string Inputs);

    /// THERM-31 (THRM temperature.go applyMultiSensorCpuAverage, TemperatureSelection): the CPU temperature is the rounded
    /// average of the chosen CPU sensors that answer, else the package; the GPU temperature is the chosen sensor, else the
    /// card's own, and none at all while Read the graphics card is off (a reading taken before it was turned off included).
    internal static ControlInput Resolve(CoolerConfig cfg, Reading reading)
    {
        int cpu = Positive(reading.CpuTemp);
        string cpuText = "CPU package";
        var used = cfg.CpuSensors.Length == 0 ? Array.Empty<TempSensor>() : (reading.CpuSensors ?? [])
            .Where(s => s.Temp > 0 && cfg.CpuSensors.Contains(s.Key, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (used.Length == 1) { cpu = used[0].Temp; cpuText = "CPU: " + used[0].Name; }
        else if (used.Length > 1) { cpu = (used.Sum(s => s.Temp) + used.Length / 2) / used.Length; cpuText = $"CPU: average of {used.Length} sensors"; }
        int gpu = 0;
        string gpuText = null, gpuKey = null;
        if (cfg.ReadGpu)
        {
            // The automatic sensor is the one the reader took the card's temperature from; it is named as it is.
            gpu = Positive(reading.GpuTemp);
            gpuKey = reading.GpuTempKey;
            var auto = gpuKey == null ? null : reading.GpuSensors?.FirstOrDefault(s => s.Key.Equals(gpuKey, StringComparison.OrdinalIgnoreCase));
            gpuText = auto == null || auto.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase) ? "GPU core" : "GPU: " + auto.Name;
            if (cfg.GpuSensor != null && reading.GpuSensors?.FirstOrDefault(s => s.Key.Equals(cfg.GpuSensor, StringComparison.OrdinalIgnoreCase)) is { Temp: > 0 } chosen)
            { gpu = chosen.Temp; gpuText = "GPU: " + chosen.Name; gpuKey = chosen.Key; }
        }
        string source = cfg.ReadGpu ? cfg.TempSource : "cpu";
        int temp = Pick(source, cpu, gpu);
        bool usesCpu = source != "gpu" || gpu <= 0;
        string text = source switch
        {
            "cpu" => cpu > 0 || gpu <= 0 ? cpuText : gpuText,
            "gpu" => gpu > 0 ? gpuText : cpuText,
            _ => cpu > 0 && gpu > 0 ? $"Hottest of {cpuText} and {gpuText}" : gpu > 0 ? gpuText : cpuText,
        };
        // Only the side that can be followed counts: the CPU unless the GPU source has a GPU value, the GPU unless the CPU
        // source has a CPU value.
        string cpuInputs = cpu <= 0 || source == "gpu" && gpu > 0 ? "" : used.Length == 0 ? "package" : string.Join(",", used.Select(s => s.Key));
        string gpuInputs = gpu <= 0 || source == "cpu" && cpu > 0 ? "" : reading.Gpu + "/" + (gpuKey ?? "core");
        return new(cpu, gpu, temp, text, usesCpu && cpu <= 0, source + "|" + cpuInputs + "|" + gpuInputs);
    }

    private static int Pick(string source, int cpu, int gpu) => source switch
    {
        "cpu" => cpu > 0 ? cpu : gpu,
        "gpu" => gpu > 0 ? gpu : cpu,
        _ => Math.Max(cpu, gpu),
    };

    private void Control(CoolerConfig cfg, bool force = false)
    {
        Reading reading;
        long at;
        int seq;
        lock (sync) { reading = latest; at = sampleAt; seq = sampleSeq; }
        // THERM-28: a reading older than 3 s is no reading: the sensor source has stalled.
        bool fresh = reading != null && at != 0 && Stopwatch.GetElapsedTime(at) <= TimeSpan.FromSeconds(3);
        var input = fresh ? Resolve(cfg, reading) : null;
        int cpu = input?.Cpu ?? 0, gpu = input?.Gpu ?? 0;
        if (cfg.Lights == "smart_temp" && lightBands != null && Math.Max(cpu, gpu) > 0) UpdateSmartLight(Math.Max(cpu, gpu));
        if (cfg.Mode != "curve")
        {
            // The fallback belongs to the curve: a fixed speed or a gear is what was asked for.
            if (safeFallback) { safeFallback = false; invalid = 0; lock (sync) fallbackNotice = null; }
            ResetThermalHistory();
            return;
        }
        var curve = cfg.Active.Points;
        int temp = input?.Temp ?? 0;
        if (temp <= 0)
        {
            // THERM-28 (THRM monitoring_tick.go): while the sensors start (no reading yet, first 30 s) nothing counts; then one
            // invalid reading per update interval, and the third puts the fan at the safe fallback.
            if (at == 0 && Stopwatch.GetElapsedTime(controlStarted) < TimeSpan.FromSeconds(30)) return;
            if (lastInvalidAt == 0 || Stopwatch.GetElapsedTime(lastInvalidAt) >= TimeSpan.FromSeconds(cfg.UpdateSeconds))
            {
                lastInvalidAt = Stopwatch.GetTimestamp();
                invalid++;
            }
            if (invalid >= 3 && (!safeFallback || force))
            {
                int safe = Bounds(curve).Max;
                if (safe <= 0) safe = 3000;
                device.SetRpm(safe);
                safeFallback = true;
                lock (sync) { lastTarget = safe; fallbackNotice = $"Temperatures unavailable; fan at the safe fallback {safe:N0} RPM"; }
                log.Write($"Cooler: temperatures unavailable; fan set to the safe fallback {safe} RPM.");
            }
            return;
        }
        // One decision per new reading, every update interval (THRM's tick follows time, not loop passes).
        if (!force && seq == seenSeq) return;
        bool newSample = seq != seenSeq;
        seenSeq = seq;
        lastInvalidAt = 0;
        invalid = 0;
        bool recovering = safeFallback;
        if (recovering)
        {
            safeFallback = false;
            lock (sync) fallbackNotice = null;
            log.Write("Cooler: temperature source recovered.");
        }
        if (!force && !recovering && ++tick % cfg.UpdateSeconds != 0) return;
        var t = cfg.Tuning;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int control;
        bool suppressed = false, filtered = false;
        // THERM-31/40: another temperature to follow or a learning context change starts the smoothing, spike filter,
        // thermal response and steady observation afresh; the learned offsets and the ramp stay.
        string inputs = input?.Inputs ?? inputKey;
        if (inputs != inputKey)
        {
            if (inputKey != null) ResetThermalHistory();
            inputKey = inputs;
        }
        if (t.Learning) PrepareLearning(cfg, now, inputs);
        else if (observer != null) { observer.Reset(); thermalResponse.Reset(); lock (sync) learningState = "paused"; }
        if (!newSample && controlTemp > 0 && emaReady) control = controlTemp;
        else
        {
            if (cfg.Samples != emaCount) { emaCount = cfg.Samples; emaReady = false; }
            int sample = temp;
            if (t.FilterSpikes) (sample, filtered) = FilterSample(temp, raw, t.Hysteresis);
            raw.Add(temp);
            if (raw.Count > 6) raw.RemoveAt(0);
            ema = emaReady ? (2.0 * sample + (emaCount - 1) * ema) / (emaCount + 1) : sample;
            emaReady = true;
            int average = (int)Math.Round(ema, MidpointRounding.AwayFromZero);
            averages.Add(average);
            if (averages.Count > 24) averages.RemoveAt(0);
            control = average;
            if (t.FilterSpikes) (control, suppressed) = FilterSpike(average, averages, t.TargetTemp, t.Hysteresis);
            if (t.Learning)
            {
                double cpuPower = reading.CpuPower is > 0 ? reading.CpuPower.Value : 0;
                double gpuPower = cfg.ReadGpu && reading.GpuPower is > 0 ? reading.GpuPower.Value : 0;
                control = thermalResponse.Filter(now, control, temp, cpuPower, gpuPower, t);
            }
            lock (sync) controlTemp = control;
        }

        var (min, max) = Bounds(curve);
        int baseRpm = Interpolate(control, curve);
        int target = Target(control, curve, cfg.Active.Offsets, t);
        if (target <= 0) target = baseRpm;
        if (target > 0) target = Math.Clamp(target, min, max);
        // THERM-28: the ramp advances once per reading. A forced re-application of the same reading (a repeated mode or
        // curve request) starts from the target before that reading, so it yields the same output instead of another step.
        if (newSample || seq != rampSeq || lastTarget <= 0) { rampSeq = seq; rampBase = lastTarget; }
        int previous = rampBase;
        if (previous > 0 || target == 0)
        {
            target = target > previous ? Math.Min(previous + t.RampUp, target) : target < previous ? Math.Max(previous - t.RampDown, target) : target;
            if (target > 0) target = Math.Clamp(target, min, max);
        }
        // THERM-31/40 (THRM monitoring_tick.go): capture the cooler status before sending so learning pairs it with previous.
        var fanBefore = device.Status;
        if (force || ShouldSend(target, previous, t.MinChange, fanBefore))
        {
            try { device.SetRpm(target); lock (sync) lastTarget = target; }
            catch (CoolerException) { lock (sync) lastTarget = -1; throw; }
        }
        // A forced re-application without a new reading is not an observation.
        if (newSample) Learn(cfg, now, temp, reading, input, fanBefore, previous, suppressed || filtered);
    }

    private void ResetThermalHistory()
    {
        raw.Clear();
        averages.Clear();
        emaReady = false;
        thermalResponse.Reset();
        observer = null;
        observerKey = null;
        lastLearnFan = null;
        lastLearnTick = default;
    }

    private void PrepareLearning(CoolerConfig cfg, DateTimeOffset now, string inputs)
    {
        var profile = cfg.Active;
        var t = cfg.Tuning;
        string key = string.Join("|",
            profile.Id,
            string.Join(",", profile.Points.Select(p => p[0] + "/" + p[1])),
            inputs ?? "",
            cfg.Samples, cfg.UpdateSeconds,
            t.TargetTemp, t.Bias, t.FilterSpikes, t.LearnWindow, t.LearnDelay, t.MaxOffset);
        TimeSpan maxGap = TimeSpan.FromSeconds(Math.Max(3 * cfg.UpdateSeconds, 8));
        if (observer == null || key != observerKey || (lastLearnTick != default && (now <= lastLearnTick || now - lastLearnTick > maxGap)))
        {
            ResetThermalHistory();
            observer = new SteadyObserver(profile.Points.Length);
            observerKey = key;
        }
        lastLearnTick = now;
    }

    private string LearningState(CoolerConfig cfg, CoolerDevice d, CoolerStatus s)
    {
        if (!cfg.Tuning.Learning) return "paused";
        if (!cfg.Enabled || cfg.Mode != "curve") return "waiting for smart control";
        if (d == null || s == null) return "waiting for the cooler";
        return learningState ?? "waiting for the cooler";
    }

    private static int FanRpm(Fan[] fans, string kind)
    {
        if (fans == null || fans.Length == 0) return 0;
        foreach (var f in fans)
            if (f != null && f.Rpm > 0 && f.Name != null && f.Name.Contains(kind, StringComparison.OrdinalIgnoreCase))
                return (int)Math.Round(f.Rpm, MidpointRounding.AwayFromZero);
        return 0;
    }

    /// THERM-26/40 (THRM monitoring_learning.go): while learning is on, each fresh, unsuppressed step with raw temperature,
    /// power and laptop fan readings is observed once the cooler reaches its target; a steady window moves its point's offset.
    private void Learn(CoolerConfig cfg, DateTimeOffset now, int rawTemp, Reading reading, ControlInput input, CoolerStatus fanBefore, int previous, bool suppressed)
    {
        var profile = cfg.Active;
        if (!cfg.Tuning.Learning || observer == null) { observer?.Reset(); lock (sync) learningState = "paused"; return; }
        bool freshFan = fanBefore != null && !ReferenceEquals(fanBefore, lastLearnFan);
        lastLearnFan = fanBefore;
        bool fallback = cfg.ReadGpu && cfg.TempSource != "max"
            && ((cfg.TempSource == "cpu" && input.Cpu <= 0) || (cfg.TempSource == "gpu" && input.Gpu <= 0));
        if (!freshFan || fallback || suppressed || lastTarget <= 0 || previous != lastTarget
            || fanBefore.TargetRpm == 0 || Math.Abs(fanBefore.TargetRpm - previous) > 150)
        {
            observer.Reset();
            string why = fallback ? "paused: fallback sensor"
                : suppressed ? "paused: spike filtered"
                : "waiting for the cooler";
            lock (sync) learningState = why;
            return;
        }
        double cpuPower = reading.CpuPower is > 0 ? reading.CpuPower.Value : 0;
        double gpuPower = cfg.ReadGpu && reading.GpuPower is > 0 ? reading.GpuPower.Value : 0;
        var sample = new ThermalSample(now, rawTemp, fanBefore.CurrentRpm, previous, cpuPower, gpuPower,
            FanRpm(reading.Fans, "cpu"), FanRpm(reading.Fans, "gpu"));
        var steady = observer.Observe(sample, profile.Points, cfg.Tuning);
        string nextState = Math.Abs(fanBefore.CurrentRpm - previous) > SteadyObserver.RpmTolerance
            ? "waiting for the cooler"
            : observer.Phase == "observing" ? "observing" : "settling";
        lock (sync) learningState = nextState;
        if (!steady.Ready) return;
        int[] offsets = SteadyObserver.Learn(steady, profile.Points, profile.Offsets, cfg.Tuning);
        if (offsets == null) return;
        lock (sync)
        {
            var current = config.Active;
            if (config.ActiveProfile != profile.Id || current.Points.Length != profile.Points.Length
                || current.Points.Where((p, i) => p[0] != profile.Points[i][0] || p[1] != profile.Points[i][1]).Any()) return;
            current.Offsets = offsets;
            learnedAt = DateTimeOffset.UtcNow;
        }
        learnedUnsaved = true;
        log.Write($"Cooler: learned at {steady.MeanTemp}°C ({steady.MeanRpm} RPM): point {steady.Bucket + 1} offset {offsets[steady.Bucket]:+#;-#;0} RPM.");
    }

    private void SaveLearned(bool force)
    {
        if (!learnedUnsaved) return;
        if (!force && lastLearnSave != 0 && Stopwatch.GetElapsedTime(lastLearnSave) < TimeSpan.FromMinutes(3)) return;
        if (!force && lastLearnSave == 0) { lastLearnSave = Stopwatch.GetTimestamp(); return; }
        CoolerConfig snapshot;
        lock (sync) snapshot = config;
        try { snapshot.Save(path); learnedUnsaved = false; }
        catch (IOException ex) { log.Write("Cooler: saving the learned curve failed: " + ex.Message); }
        lastLearnSave = Stopwatch.GetTimestamp();
    }

    private static int Positive(float? value) => value is > 0 ? (int)Math.Round(value.Value, MidpointRounding.AwayFromZero) : 0;

    internal static (int Min, int Max) Bounds(int[][] curve) => SteadyObserver.Bounds(curve);

    /// THRM temperature.CalculateTargetRPM: endpoints outside the curve, linear between, truncated toward zero.
    internal static int Interpolate(int temp, int[][] curve) => SteadyObserver.Interpolate(temp, curve);

    /// THRM smartcontrol.CalculateTargetRPM: the curve plus its learned offsets (when learning is on), with quiet offsets
    /// fading out as the temperature approaches the target ceiling.
    internal static int Target(int temp, int[][] curve, int[] offsets, CoolerTuning t) => SteadyObserver.Target(temp, curve, offsets, t);

    internal static bool ShouldSend(int target, int previous, int minChange, CoolerStatus status)
    {
        if (target < 0) return false;
        if (previous < 0) return true;
        if (Math.Abs(target - previous) >= minChange) return true;
        if (status == null) return false;
        if (target > 0 && (status.TargetRpm == 0 || status.CurrentRpm == 0)) return true;
        return Math.Abs(target - status.TargetRpm) >= minChange;
    }

    private static int Median(int a, int b, int c) => Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));

    internal static (int, bool) FilterSample(int current, List<int> recent, int hysteresis)
    {
        if (recent.Count < 3) return (current, false);
        int a = recent[^3], b = recent[^2], c = recent[^1];
        int baseline = Median(a, b, c);
        if (Math.Max(a, Math.Max(b, c)) - Math.Min(a, Math.Min(b, c)) > Math.Max(2, hysteresis + 1)) return (current, false);
        return Math.Abs(current - baseline) >= Math.Max(5, hysteresis + 4) ? (baseline, true) : (current, false);
    }

    internal static (int, bool) FilterSpike(int current, List<int> recent, int targetTemp, int hysteresis)
    {
        if (recent.Count < 3 || current >= targetTemp + 10) return (current, false);
        int baseline = Median(recent[^3], recent[^2], recent[^1]);
        return current - baseline >= Math.Max(2, hysteresis + 2) ? (baseline, true) : (current, false);
    }

    public void Dispose()
    {
        stop.Cancel();
        thread.Join(5000);
        work.Dispose();
    }
}
