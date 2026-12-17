// THERM-15/16: the cooler service: connection and reconnection, the fan curve, manual gears and fixed speed, the lights,
// suspend handling and the pipe operations. Ported from THRM internal/coreapp (monitoring.go, system_device.go,
// config_control.go) and internal/smartcontrol (target.go, helpers.go). All device work runs on the control thread.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace Pathweft.Hardware.Cooler;

internal sealed class CoolerControl : IDisposable
{
    private static readonly int[] ReconnectDelays = [2, 5, 10, 15, 20, 30, 30, 60, 60, 60];
    private static readonly string[] ThrmProcesses = ["THRM Core", "BS2PRO-Core"];

    private readonly string path;
    private readonly ServiceLog log;
    private readonly Func<ICoolerLink> open;
    private readonly string thrmPipe;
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
    private DateTime? clock;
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
    public CoolerControl(string directory, ServiceLog log, Func<ICoolerLink> open, string thrmPipe, ILaptopFirmware laptopFirmware = null,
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
        Timeline = new CoolerTimeline(directory, log);
        Timeline.Add(CoolerTimeline.Mode, CoolerTimeline.CoreStarted);
        work.Add(() => SyncFnQ(config));
        thread = new Thread(Loop) { IsBackground = true, Name = "Cooler control" };
        thread.Start();
    }

    /// Called by the sampler after every reading (once a second).
    public void Sample(Reading reading)
    {
        lock (sync)
        {
            latest = reading;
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
            "cooler_set" => Run(() => Set(request)),
            "cooler_curve" => Run(() => Curve(request)),
            "cooler_import" => Run(() => Import(request)),
            "cooler_device" => Run(() => DeviceInfo(request)),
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
                current_rpm = s?.CurrentRpm, target_rpm = s?.TargetRpm, realtime = s?.Realtime, gear = s?.Gear > 0 ? CoolerConfig.Gears[s.Gear - 1] : null,
                control_temp = config.Mode == "curve" && controlTemp > 0 ? controlTemp : (int?)null,
                commanded_rpm = lastTarget >= 0 ? lastTarget : (int?)null,
                light_band = config.Lights == "smart_temp" && lightBand >= 0 && lightPreset >= 0 ? lightBand : (int?)null,
                gear_table = d?.GearTable,
                gear_limit = d?.GearLimit,
                top_rpm = d?.TopRpm,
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
                if (work.TryTake(out var action, 1000, stop.Token)) action();
                while (work.TryTake(out action)) action();
            }
            catch (OperationCanceledException) { break; }
        }
        // THERM-28: a shutdown whose outputs were not stopped yet (no device then) is applied before the device is closed.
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
        cfg = ApplySchedule(cfg);
        EnsureFlydigi(cfg);
        // THERM-28 (THRM maybeRecoverFromSystemResume): a long gap between steps with no recent frame from the cooler means the
        // PC slept without a sleep notice reaching us; the link is reopened at once.
        long stepAt = Stopwatch.GetTimestamp();
        if (lastStep != 0 && Stopwatch.GetElapsedTime(lastStep, stepAt) > TimeSpan.FromSeconds(30) && device is { Alive: false } && !suspended)
        {
            log.Write($"Cooler: no control step for {Stopwatch.GetElapsedTime(lastStep, stepAt).TotalSeconds:0} s and no recent frame from the cooler; reconnecting.");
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

    private void Connect()
    {
        if (open == null) { connectFailure = "This instance opens no cooler."; SetState("no_device"); Schedule(null); return; }
        ICoolerLink link;
        connectFailure = "No cooler was found. Check that it is plugged in.";
        try { link = open(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            link = null;
            connectFailure = "The cooler could not be opened: " + ex.Message;
            log.Write("Cooler: open failed: " + ex.Message);
        }
        if (link == null) { SetState("no_device"); Schedule(null); return; }
        var next = new CoolerDevice(link, log);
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
        lock (sync) { device = next; state = "connected"; error = null; lightsError = null; }
        Timeline.Add(CoolerTimeline.Mode, CoolerTimeline.DeviceConnected);
        reconnectIndex = 0;
        replayed = lightsApplied = false;
        ResetSmartLight();
        lastTarget = -1;
        connectFailure = null;
        connectedAt = Stopwatch.GetTimestamp();
        log.Write($"Cooler: connected {next.Model} (firmware {next.Firmware ?? "unknown"}, tier {next.Tier}).");
    }

    private void Schedule(string reason)
    {
        if (reason != null) log.Write(reason);
        int delay = ReconnectDelays[Math.Min(reconnectIndex, ReconnectDelays.Length - 1)];
        reconnectIndex++;
        nextConnect = Stopwatch.GetTimestamp() + delay * Stopwatch.Frequency;
    }

    private void SetState(string next) { lock (sync) state = next; }

    /// Hands the fan back to the remembered manual gear when Pathweft stops controlling it (turned off), so the cooler
    /// does not stay at a stale realtime speed; then closes the device.
    private void Release(bool handBack)
    {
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
        lock (sync) { device = null; lastTarget = -1; ResetSmartLight(); safeFallback = false; fallbackNotice = null; }
        ResetThermalHistory();
        Timeline.Add(CoolerTimeline.Disconnect, CoolerTimeline.DeviceDisconnected);
    }

    /// THRM's startup replay: the mode's speed, then gear light, smart start/stop and power-on start. THERM-28 (THRM
    /// replayDeviceConfig): each step runs on its own; failures are collected and reported, and control continues.
    private void Replay(CoolerConfig cfg, bool mode = true, bool startup = false)
    {
        var failed = new List<string>();
        void Attempt(string what, Action action)
        {
            if (shutDown) return; // THERM-28: the replay stops at a shutdown.
            try { action(); }
            catch (CoolerException ex) { failed.Add(what + ": " + ex.Message); }
        }
        if (mode) Attempt("fan mode", () => ApplyMode(cfg, startup));
        Attempt("gear light", () => device.SetGearLight(cfg.GearLight));
        Attempt("smart start/stop", () => device.SetSmartStartStop(Array.IndexOf(CoolerConfig.StartStop, cfg.SmartStartStop)));
        Attempt("power-on start", () => device.SetPowerOnStart(cfg.PowerOnStart));
        replayed = true;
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

    private void ResetSmartLight()
    {
        lightBand = lightPreset = pendingPreset = -1;
        lightBands = null;
        pendingSince = lastLightTry = 0;
    }

    private void ApplyLights(CoolerConfig cfg)
    {
        // THRM's HasLightStrip: only the Pro models take light commands.
        if (!device.HasLightStrip) { ResetSmartLight(); lightsApplied = true; return; }
        if (cfg.Lights == "smart_temp")
        {
            // THERM-30 (THRM applySmartTemperatureLightLocked): already running on this connection, it is not started again;
            // new bands or hysteresis only make the next reading choose its band afresh.
            if (lightBands != null && lightPreset >= 0)
            {
                if (!lightBands.SequenceEqual(cfg.Bands) || lightHysteresis != cfg.BandHysteresis)
                {
                    lightBands = [.. cfg.Bands];
                    lightHysteresis = cfg.BandHysteresis;
                    lightBand = pendingPreset = -1;
                    pendingSince = lastLightTry = 0;
                }
            }
            else
            {
                ResetSmartLight();
                device.SetPreset(cfg.Bands[0].Preset, activate: true);
                lightBand = 0;
                lightPreset = cfg.Bands[0].Preset;
                lightBands = [.. cfg.Bands];
                lightHysteresis = cfg.BandHysteresis;
            }
        }
        else
        {
            // Audit issue 81: a refused change away from the lights by temperature keeps its tracking (the setting stays
            // saved as it was); the shown preset is unknown, so the next reading sends it again.
            try
            {
                if (cfg.Lights == "off") device.LightsOff();
                else device.UploadLights(CoolerLights.Program(cfg.Lights, cfg.Colours.Select(Rgb.Parse).ToArray(), cfg.LightSpeed, cfg.Brightness));
            }
            catch (CoolerException) { lightPreset = -1; throw; }
            ResetSmartLight();
        }
        lightsApplied = true;
        lock (sync) lightsError = null;
    }

    /// THERM-30: a port of THRM's updateSmartTemperatureLightLocked, once per control step with a temperature.
    private void UpdateSmartLight(int temp)
    {
        int index = CoolerLights.Select(lightBands, lightHysteresis, temp, lightPreset >= 0 ? lightBand : -1);
        int next = lightBands[index].Preset;
        long now = Stopwatch.GetTimestamp();
        if (lightPreset >= 0 && next == lightPreset)
        {
            lightBand = index;
            pendingPreset = -1;
            pendingSince = 0;
            if (lastLightTry == 0) lastLightTry = now;
            return;
        }
        if (lastLightTry != 0)
        {
            if (pendingPreset != next) { pendingPreset = next; pendingSince = now; }
            if (Stopwatch.GetElapsedTime(pendingSince) < LightConfirm || Stopwatch.GetElapsedTime(lastLightTry) < LightSpacing) return;
        }
        lastLightTry = now;
        // THRM monitoring_tick.go: a light failure is logged and the temperature decision continues.
        try { device.SetPreset(next, activate: false); }
        catch (CoolerException ex)
        {
            lightPreset = -1;
            lock (sync) lightsError = "Lights: " + ex.Message;
            log.Write("Cooler: switching the light band failed: " + ex.Message);
            return;
        }
        pendingPreset = -1;
        pendingSince = 0;
        lightPreset = next;
        lightBand = index;
        lock (sync) lightsError = null;
    }

    /// THERM-30 (THRM RefreshDeviceSettings): the cooler's own description, read again when refresh is set. The serial and
    /// device ID go only to the asking client (the Cooling tab's Device information), never to the log.
    private object DeviceInfo(JsonElement request)
    {
        var d = device;
        if (d == null) throw new CoolerException("The cooler is not connected.");
        if (request.TryGetProperty("refresh", out var r) && r.ValueKind == JsonValueKind.True) d.Query();
        var s = d.Status;
        return new
        {
            ok = true, model = d.Model, product = d.Product.ToString("X4"), info = d.Info,
            live = s == null ? null : new
            {
                gear = s.Gear, max_gear = s.MaxGear, realtime = s.Realtime, current_rpm = s.CurrentRpm, target_rpm = s.TargetRpm,
                smart_start_stop = s.SmartStartStop,
            },
        };
    }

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

    private object Set(JsonElement r)
    {
        // Audit issue 100: the compatibility changes device entries outside the cooler, so it is changed on its own, checked before
        // anything else (a connection change or enabled included) so a refused request leaves everything as it was.
        if (r.TryGetProperty("flydigi_compat", out _) && r.EnumerateObject().Any(p => p.Name is not ("op" or "v" or "flydigi_compat")))
            throw new CoolerException("Space Station compatibility is changed on its own; send the other settings separately.");
        if (Choice(r, "connection", ["connect", "disconnect"]) is string connection) return Connection(connection == "connect");
        CoolerConfig next;
        lock (sync) next = config.Clone();
        bool modeChanged = false, lightsChanged = false, hardware = false;
        if (Bool(r, "enabled") is bool enabled)
        {
            if (enabled && !next.Enabled) { CheckThrm(); if (thrmRunning) throw new CoolerException("THRM is running. Close THRM first so two programs never control the cooler."); }
            // THERM-29: turning the control on connects again after a Disconnect.
            if (enabled && !next.Enabled) userDisconnected = false;
            next.Enabled = enabled;
        }
        if (Choice(r, "mode", CoolerConfig.Modes) is string mode) { next.Mode = mode; modeChanged = true; }
        string gearAsked = Choice(r, "gear", CoolerConfig.Gears);
        if (gearAsked != null) { next.Gear = gearAsked; modeChanged |= next.Mode == "gear"; }
        if (Choice(r, "level", CoolerConfig.Levels) is string level) { next.GearLevels[next.Gear] = level; modeChanged |= next.Mode == "gear"; }
        if (Int(r, "rpm", 0, CoolerDevice.MaxRpm) is int rpm) { next.FixedRpm = rpm; modeChanged |= next.Mode == "fixed"; }
        if (Str(r, "profile") is string profile)
        {
            if (next.Profiles.All(p => p.Id != profile)) throw new CoolerException("no curve " + profile);
            next.ActiveProfile = profile;
        }
        if (Choice(r, "temp_source", CoolerConfig.Sources) is string source) next.TempSource = source;
        if (Choice(r, "lights", CoolerLights.Modes) is string lights) { next.Lights = lights; lightsChanged = true; }
        if (Int(r, "brightness", 0, 100) is int brightness) { next.Brightness = brightness; lightsChanged = true; }
        if (Choice(r, "light_speed", ["fast", "medium", "slow"]) is string speed) { next.LightSpeed = speed; lightsChanged = true; }
        if (r.TryGetProperty("colours", out var colours))
        {
            if (colours.ValueKind != JsonValueKind.Array || colours.GetArrayLength() is < 1 or > 6) throw new CoolerException("colours takes 1..6 hex colours");
            next.Colours = colours.EnumerateArray().Select(c => Rgb.Parse(c.ValueKind == JsonValueKind.String ? c.GetString() : null).ToString()).ToArray();
            lightsChanged = true;
        }
        if (r.TryGetProperty("bands", out var bands))
        {
            if (bands.ValueKind != JsonValueKind.Array) throw new CoolerException("bands is a list of [min_temp, preset]");
            next.Bands = CoolerLights.Normalize(bands.EnumerateArray().Select(b =>
                b.ValueKind == JsonValueKind.Array && b.GetArrayLength() == 2 && b[0].TryGetInt32(out int t) && b[1].TryGetInt32(out int p)
                    ? new LightBand(t, p) : throw new CoolerException("bands is a list of [min_temp, preset]")).ToArray());
            lightsChanged = true;
        }
        if (r.TryGetProperty("gear_rpm", out var table))
        {
            int[][] values;
            try { values = table.Deserialize<int[][]>(); }
            catch (JsonException) { throw new CoolerException("gear_rpm is four lists of three RPM values"); }
            if (values is not { Length: 4 } || values.Any(v => v is not { Length: 3 })) throw new CoolerException("gear_rpm is four lists of three RPM values");
            next.GearRpm = CoolerConfig.NormalizeGearRpm(values);
            modeChanged |= next.Mode == "gear";
        }
        bool? gearLight = Bool(r, "gear_light"), powerOn = Bool(r, "power_on_start");
        string startStop = Choice(r, "smart_start_stop", CoolerConfig.StartStop);
        if (gearLight is bool gl) { next.GearLight = gl; hardware = true; }
        if (powerOn is bool po) { next.PowerOnStart = po; hardware = true; }
        if (startStop != null) { next.SmartStartStop = startStop; hardware = true; }
        if (Bool(r, "suspend_turn_off") is bool sto) next.SuspendTurnOff = sto;
        if (Bool(r, "follow_cooler_button") is bool fcb) next.FollowCoolerButton = fcb;
        if (r.TryGetProperty("schedule", out var schedule))
        {
            CoolerSchedule asked;
            try { asked = schedule.ValueKind == JsonValueKind.Object ? schedule.Deserialize<CoolerSchedule>(Protocol.Json) : null; }
            catch (JsonException) { asked = null; }
            next.Schedule = asked ?? throw new CoolerException("schedule is {enabled, rules: [{name, enabled, weekdays, start, end, profile}]}");
        }
        bool? flydigiAsked = Bool(r, "flydigi_compat");
        if (flydigiAsked != null && flydigi == null) throw new CoolerException("Flydigi Space Station compatibility is not available here.");
        if (flydigiAsked is bool fc) next.FlydigiCompat = fc;
        // Audit issue 100: a refusal (nobody signed in, a backup that cannot be read) comes before anything else in the request
        // reaches the cooler.
        if (flydigiAsked != null) flydigi.Check();
        if (r.TryGetProperty("fnq", out var fnqAsked))
        {
            if (fnqAsked.ValueKind != JsonValueKind.Object) throw new CoolerException("fnq is {enabled, take_over, mapping: {Quiet: {gear, level}, ...}}");
            if (Bool(fnqAsked, "enabled") is bool on)
            {
                if (on && !next.FnQ.Enabled && fnqSupported != true) throw new CoolerException("This PC has no Lenovo power mode (Fn+Q) for Pathweft to read.");
                next.FnQ.Enabled = on;
            }
            if (Bool(fnqAsked, "take_over") is bool takeOver) next.FnQ.TakeOver = takeOver;
            if (fnqAsked.TryGetProperty("mapping", out var mapping))
            {
                if (mapping.ValueKind != JsonValueKind.Object) throw new CoolerException("fnq mapping is {Quiet: {gear, level}, ...}");
                foreach (var m in mapping.EnumerateObject())
                {
                    if (!LenovoFnQ.ModeNames.Contains(m.Name) || m.Value.ValueKind != JsonValueKind.Object) throw new CoolerException("fnq mapping modes are " + string.Join(", ", LenovoFnQ.ModeNames));
                    var current = next.FnQ.Mapping.GetValueOrDefault(m.Name) ?? FnQConfig.Defaults()[m.Name];
                    next.FnQ.Mapping[m.Name] = new(Choice(m.Value, "gear", CoolerConfig.Gears) ?? current.Gear, Choice(m.Value, "level", CoolerConfig.Levels) ?? current.Level);
                }
            }
        }
        if (Bool(r, "learning") is bool learning) next.Tuning.Learning = learning;
        // THERM-31 (THRM smartcontrol_profile_offsets.go): the target and the bias belong to the active curve as well.
        if (Choice(r, "learning_bias", ["balanced", "cooling", "quiet"]) is string bias) next.Tuning.Bias = next.Active.Bias = bias;
        if (Int(r, "target_temp", 45, 90) is int target) { next.Tuning.TargetTemp = target; next.Active.TargetTemp = target; }
        if (Int(r, "update_seconds", 1, 10) is int every) next.UpdateSeconds = every;
        if (Int(r, "samples", 1, 20) is int samples) next.Samples = samples;
        if (Bool(r, "filter_spikes") is bool spikes) next.Tuning.FilterSpikes = spikes;
        if (r.TryGetProperty("cpu_sensors", out var cpuSensors))
        {
            if (cpuSensors.ValueKind != JsonValueKind.Array || cpuSensors.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String))
                throw new CoolerException("cpu_sensors is a list of sensor keys; empty is the CPU package");
            next.CpuSensors = cpuSensors.EnumerateArray().Select(e => e.GetString()).ToArray();
        }
        if (r.TryGetProperty("gpu_device", out var gpuDevice)) next.GpuDevice = gpuDevice.ValueKind == JsonValueKind.String ? gpuDevice.GetString() : null;
        if (r.TryGetProperty("gpu_sensor", out var gpuSensor)) next.GpuSensor = gpuSensor.ValueKind == JsonValueKind.String ? gpuSensor.GetString() : null;
        if (Bool(r, "read_gpu") is bool readGpu) next.ReadGpu = readGpu;
        if (Bool(r, "reset_learning") == true) { next.Active.Offsets = []; ResetThermalHistory(); learnedAt = null; }
        if (Bool(r, "laptop_follow") is bool follow)
        {
            if (follow && !laptop.Supported) throw new CoolerException("This PC has no Lenovo fan interface for Pathweft to set.");
            next.LaptopFollow = follow;
        }
        next.Normalize();

        // Apply to the device first; save only what the device accepted (THRM persists after a successful selection).
        bool live = device != null && next.Enabled && !thrmRunning && !suspended && !shutDown;
        bool turningOff = !next.Enabled && config.Enabled && device != null && !shutDown;
        // THERM-29 (THRM ManualGearLimit validates commands): a gear this cooler cannot select is refused while it is connected.
        if (gearAsked != null && device != null && next.GearIndex + 1 > device.GearLimit)
            throw new CoolerException($"This cooler can select gears 1 to {device.GearLimit}.");
        if (live && replayed)
        {
            if (modeChanged || next.ActiveProfile != config.ActiveProfile) ApplyModeOrRestore(next);
            if (gearLight is bool g) device.SetGearLight(g);
            if (powerOn is bool p) device.SetPowerOnStart(p);
            if (startStop != null) device.SetSmartStartStop(Array.IndexOf(CoolerConfig.StartStop, startStop));
            if (lightsChanged) ApplyLights(next);
        }
        else if (live && next.Mode != "curve" && (modeChanged || next.ActiveProfile != config.ActiveProfile))
        {
            // THERM-29: the curve is waiting for its first temperature; a gear or fixed speed you choose is sent and confirmed
            // now, before it is saved, so a gear the cooler does not take is refused as when connected.
            ApplyModeOrRestore(next);
        }
        if (turningOff) Release(handBack: true);
        // THERM-32 (THRM SetFlydigiCompatEnabled): the registry change comes first; a refusal (nobody signed in) saves nothing.
        // Entries left unchanged are reported once the setting is saved (on: retried every 30 s; off: turning it off again).
        string flydigiPartial = flydigiAsked is bool turnOn ? FlydigiChange(turnOn) : null;
        Save(next);
        SyncFnQ(next);
        // Audit issue 91: "Saved, but " tells the app (CoolerClient.PartlyApplied) that the settings were saved and read back.
        if (flydigiPartial != null) throw new CoolerException("Saved, but " + char.ToLowerInvariant(flydigiPartial[0]) + flydigiPartial[1..]);
        // Settings that wait for the start-up replay (the curve, lights, gear light, start options) are saved, not yet applied.
        bool waiting = live && !replayed && (hardware || lightsChanged || modeChanged && next.Mode == "curve");
        return Answer(live && !waiting || !hardware && !modeChanged && !lightsChanged ? "applied" : "saved");
    }

    private object Curve(JsonElement r)
    {
        CoolerConfig next;
        lock (sync) next = config.Clone();
        // THERM-32 (THRM curveprofiles Export, Import): share codes.
        if (Bool(r, "export") == true) return new { ok = true, outcome = "exported", code = CurveShare.Export(next) };
        string id;
        if (r.TryGetProperty("import_code", out var shared))
        {
            if (shared.ValueKind != JsonValueKind.String) throw new CoolerException("import_code is a share code (B2C1.)");
            int had = next.Profiles.Count;
            id = CurveShare.Import(next, shared.GetString());
            // Audit issue 99: preview shows what an import would add and make active, on a copy; nothing is saved.
            if (Bool(r, "preview") == true)
                return new { ok = true, outcome = "preview", added = next.Profiles.Skip(had).Select(p => new { name = p.Name, points = p.Points }).ToArray(), active = next.Profiles.First(p => p.Id == id).Name };
        }
        else if (Bool(r, "delete") == true)
        {
            id = Str(r, "profile");
            if (id == null || next.Profiles.All(p => p.Id != id)) throw new CoolerException("no curve " + id);
            if (next.Profiles.Count == 1) throw new CoolerException("the last curve cannot be deleted");
            int index = next.Profiles.FindIndex(p => p.Id == id);
            next.Profiles.RemoveAt(index);
            if (next.ActiveProfile == id) next.ActiveProfile = next.Profiles[Math.Min(index, next.Profiles.Count - 1)].Id;
        }
        else
        {
            id = Str(r, "profile");
            int[][] points = null;
            if (r.TryGetProperty("points", out var list))
            {
                try { points = list.Deserialize<int[][]>(); }
                catch (JsonException) { throw new CoolerException("points is a list of [temp_c, rpm]"); }
                CoolerConfig.ValidateCurve(points);
            }
            var existing = id == null ? null : next.Profiles.FirstOrDefault(p => p.Id == id);
            if (existing == null)
            {
                if (points == null) throw new CoolerException("a new curve needs points");
                existing = new() { Id = id ?? "p" + Guid.NewGuid().ToString("N")[..8], Name = Str(r, "name") ?? "Curve", Points = points };
                next.Profiles.Add(existing);
            }
            else
            {
                if (points != null)
                {
                    // THERM-40 (THRM remapCurveOffsets): keep learned offsets for unchanged (temp, rpm) points only.
                    existing.Offsets = SteadyObserver.RemapCurveOffsets(existing.Points, points, existing.Offsets);
                    existing.Points = points;
                }
                if (Str(r, "name") is string name) existing.Name = name;
            }
            if (Bool(r, "activate") == true) next.ActiveProfile = existing.Id;
            id = existing.Id;
        }
        next.Normalize();
        bool live = device != null && next.Enabled && replayed && next.Mode == "curve" && !shutDown;
        if (live) { lastTarget = -1; emaReady = false; }
        Save(next);
        return Answer(live ? "applied" : "saved", id);
    }

    private object Import(JsonElement r)
    {
        string text = Str(r, "text") ?? throw new CoolerException("text is THRM's config.json content");
        CoolerConfig next;
        lock (sync) next = CoolerConfig.FromThrm(text, config);
        bool live = device != null && next.Enabled && replayed && !shutDown;
        if (live)
        {
            ApplyModeOrRestore(next);
            Replay(next, mode: false);
            ApplyLights(next);
        }
        else if (device != null && next.Enabled && !thrmRunning && !suspended && !shutDown && next.Mode != "curve")
        {
            // THERM-29: while the curve waits for its first temperature, an imported gear or fixed speed is sent and confirmed
            // before it is saved, as a request from the Cooling tab; the rest waits for the start-up replay.
            ApplyModeOrRestore(next);
        }
        Save(next);
        return Answer(live ? "applied" : "saved");
    }

    /// A mode change the cooler refuses puts the previous mode's output back and fails the request (nothing is saved).
    private void ApplyModeOrRestore(CoolerConfig next)
    {
        try { ApplyMode(next); }
        catch (CoolerException)
        {
            CoolerConfig previous;
            lock (sync) previous = config;
            Try("restoring the previous fan mode", () => ApplyMode(previous));
            throw;
        }
    }

    /// THERM-32 (THRM applyTimeCurveScheduleIfNeeded): while a rule matches and its curve is not the active one, the curve
    /// becomes active and is saved, as a curve chosen on the Cooling tab; outside every rule nothing changes. Checked at every
    /// step whether or not Pathweft controls the cooler.
    private CoolerConfig ApplySchedule(CoolerConfig cfg)
    {
        DateTime now;
        lock (sync) now = clock ?? DateTime.Now;
        var rule = cfg.Schedule.Enabled ? cfg.Schedule.Match(now) : null;
        if (rule == null || rule.Profile == cfg.ActiveProfile || cfg.Profiles.All(p => p.Id != rule.Profile)) return cfg;
        var next = cfg.Clone();
        next.ActiveProfile = rule.Profile;
        next.Normalize();
        try
        {
            if (device != null && next.Enabled && replayed && !thrmRunning && !suspended && !shutDown) ApplyModeOrRestore(next);
            Save(next);
            scheduleFailure = null;
            log.Write($"Cooler: schedule {rule.Name} made curve {next.Active.Name} active.");
            return next;
        }
        catch (Exception ex) when (ex is CoolerException or IOException or UnauthorizedAccessException)
        {
            string key = rule.Id + "\n" + ex.Message;
            if (key != scheduleFailure) log.Write($"Cooler: schedule {rule.Name} could not make curve {next.Active.Name} active: {ex.Message}");
            scheduleFailure = key;
            return cfg;
        }
    }

    private object Clock(JsonElement r)
    {
        DateTime? at = null;
        if (Str(r, "now") is string text)
        {
            if (!DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed))
                throw new RequestException("now is a local date and time");
            at = parsed;
        }
        lock (sync) clock = at;
        return new { ok = true };
    }

    /// THERM-32 (THRM ensureFlydigiCompat): while the setting is on, a node without the descriptor (a cooler plugged into
    /// another port) gets it, checked every 30 s; the status shown is refreshed at the same pace.
    private void EnsureFlydigi(CoolerConfig cfg)
    {
        if (flydigi == null || flydigiChecked != 0 && Stopwatch.GetElapsedTime(flydigiChecked) < TimeSpan.FromSeconds(30)) return;
        flydigiChecked = Stopwatch.GetTimestamp();
        FlydigiStatus status;
        try
        {
            if (cfg.FlydigiCompat && flydigi.NeedsApply())
            {
                status = flydigi.Apply(log);
                log.Write($"Cooler: Flydigi compatibility given to new device entries ({status.Applied} of {status.Nodes}).");
            }
            else status = flydigi.Detect();
        }
        catch (Exception ex) when (ex is CoolerException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            status = flydigi.Detect() with { Error = ex.Message };
        }
        lock (sync) flydigiStatus = status;
    }

    private string FlydigiChange(bool turnOn)
    {
        FlydigiStatus status;
        try { status = turnOn ? flydigi.Apply(log) : flydigi.Revert(log); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new CoolerException("The cooler's device entries could not be changed: " + ex.Message);
        }
        log.Write(turnOn
            ? $"Cooler: Flydigi compatibility on ({status.Applied} of {status.Nodes} device entries)."
            : $"Cooler: Flydigi compatibility off ({status.Applied} of {status.Nodes} device entries keep it).");
        lock (sync) flydigiStatus = status;
        flydigiChecked = Stopwatch.GetTimestamp();
        return status.Error;
    }

    private object FlydigiSnapshot()
    {
        if (flydigi == null) return new { supported = false };
        var s = flydigiStatus;
        if (s == null) return new { supported = true };
        return new
        {
            supported = true, service_installed = s.ServiceInstalled, service_running = s.ServiceRunning, total_nodes = s.Nodes,
            applied_nodes = s.Applied, present_nodes = s.Present, effective = s.Effective, needs_reconnect = s.NeedsReconnect, error = s.Error,
        };
    }

    private void Save(CoolerConfig next)
    {
        next.Save(path);
        CoolerConfig before;
        lock (sync) { before = config; config = next; }
        learnedUnsaved = false;
        // THERM-33 (THRM curve_profiles.go, config_control.go): a switched curve (by you, a schedule or an import) and automatic
        // control starting or stopping (Pathweft's control on in curve mode, THRM's AutoControl) are marked on the timeline.
        if (next.ActiveProfile != before.ActiveProfile) Timeline.Add(CoolerTimeline.Profile, CoolerTimeline.CurveSwitched);
        bool wasAuto = before.Enabled && before.Mode == "curve", isAuto = next.Enabled && next.Mode == "curve";
        if (wasAuto != isAuto) Timeline.Add(CoolerTimeline.Mode, isAuto ? CoolerTimeline.SmartControlOn : CoolerTimeline.SmartControlOff);
    }

    private object Answer(string outcome, string profile = null)
    {
        lock (sync) return new { ok = true, outcome, profile, config };
    }

    /// THERM-29 (THRM DisconnectDevice, ConnectDevice): Disconnect closes the cooler without handing it back and stops the
    /// reconnecting until you connect it again (not kept across a service restart); Connect tries at once and says why it failed.
    private object Connection(bool connect)
    {
        if (shutDown) throw new CoolerException("Windows is shutting down.");
        if (!connect)
        {
            userDisconnected = true;
            resumeWanted = false; // THERM-29: no quiet hold opens it during a wake wait either.
            Release(handBack: false);
            SetState("disconnected");
            log.Write("Cooler: disconnected by you; not reconnecting until you connect it.");
            return Answer("applied");
        }
        CoolerConfig cfg;
        lock (sync) cfg = config;
        CheckThrm();
        if (!cfg.Enabled) throw new CoolerException("Turn on Control the cooler from Pathweft first.");
        if (thrmRunning) throw new CoolerException("THRM is running. Close THRM first so two programs never control the cooler.");
        if (suspended) throw new CoolerException("The PC is asleep or waiting for you after a wake.");
        userDisconnected = false;
        reconnectIndex = 0;
        nextConnect = 0;
        if (device == null)
        {
            Connect();
            if (device == null) throw new CoolerException(connectFailure ?? "No cooler was found. Check that it is plugged in.");
        }
        log.Write("Cooler: connected by you.");
        return Answer("applied");
    }

    /// THERM-29 (THRM powernotify, handleDeviceArrival): Windows reports a cooler plugged in: connect now instead of waiting out
    /// the backoff. While asleep or after a wake without you it only renews the quiet hold; after Disconnect it does nothing.
    public void DeviceArrived() => work.Add(() =>
    {
        if (shutDown || userDisconnected || device != null) return;
        if (suspended)
        {
            if (deferring && resumeWanted) { quietHeld = false; lastQuietTry = 0; }
            return;
        }
        log.Write("Cooler: Windows reports a cooler plugged in; connecting now.");
        reconnectIndex = 0;
        nextConnect = 0;
    });

    public void Suspend()
    {
        // THERM-33 (THRM system_device.go): recorded at the notice, before the cooler is handed off.
        Timeline.Add(CoolerTimeline.Resume, CoolerTimeline.SystemSuspended);
        resumeRecorded = false;
        var done = new ManualResetEventSlim();
        work.Add(() =>
        {
            try
            {
                CoolerConfig cfg;
                lock (sync) cfg = config;
                if (device != null && !device.Broken && cfg.SuspendTurnOff)
                {
                    // THERM-28 (THRM powerOffDeviceOutputsForSuspend): each output separately, so one failure leaves the others.
                    // Each step is logged (THRM logs the power-off too), so a cooler still running in sleep can be traced.
                    log.Write("Cooler: going to sleep; turning the fan, lights and gear light off.");
                    if (Try("fan off before sleep", () => device.SetRpm(0))) log.Write("Cooler: fan off before sleep: done.");
                    if (device.HasLightStrip && Try("lights off before sleep", device.LightsOff)) log.Write("Cooler: lights off before sleep: done.");
                    if (Try("gear light off before sleep", () => device.SetGearLight(false))) log.Write("Cooler: gear light off before sleep: done.");
                }
                else log.Write(device == null || device.Broken ? "Cooler: going to sleep with no cooler connected." : "Cooler: going to sleep; the fan and lights stay as they are (Fan and lights off while asleep is off).");
                // THRM resumeReconnectWanted: the cooler is taken back after a wake only if Pathweft was driving it.
                resumeWanted = cfg.Enabled && !thrmRunning && !userDisconnected;
                deferring = false;
                SaveLearned(force: true);
                Release(handBack: false);
                laptop.Restore("suspended", now: true);
                suspended = true;
                SetState("suspended");
            }
            finally { done.Set(); }
        });
        done.Wait(TimeSpan.FromSeconds(2)); // THRM's 2 s grace; the rest continues in the background.
    }

    /// THERM-28 (THRM PBT_APMRESUMEAUTOMATIC): the PC woke on its own (a timer, maintenance, the network); nobody is at it.
    /// The cooler waits for you (PBT_APMRESUMESUSPEND follows when you use the PC) or 10 minutes, with its fan held quiet.
    public void ResumeAutomatic()
    {
        RecordResume(always: true);
        work.Add(ResumeAutomaticWork);
    }

    /// THERM-33 (THRM handleResume): one resume event per wake, whichever of Windows' two notices comes first; an automatic
    /// wake without a sleep notice is recorded too, unless a resume was recorded in the last minute (issue 107: the notices
    /// of one wake arrive within seconds of each other).
    private void RecordResume(bool always)
    {
        if (resumeRecorded && (!always || resumeRecordedAt != 0 && Stopwatch.GetElapsedTime(resumeRecordedAt) < TimeSpan.FromMinutes(1))) return;
        resumeRecorded = true;
        resumeRecordedAt = Stopwatch.GetTimestamp();
        Timeline.Add(CoolerTimeline.Resume, CoolerTimeline.ResumeFromSleep);
    }

    private void ResumeAutomaticWork()
    {
        if (!suspended)
        {
            if (shutDown) return;
            log.Write("Cooler: the PC woke without a sleep notice; reconnecting.");
            Release(handBack: false);
            SetState("no_device");
            reconnectIndex = 0;
            nextConnect = 0;
            return;
        }
        deferring = true;
        quietHeld = false;
        deferStart = Stopwatch.GetTimestamp();
        lastQuietTry = 0;
        log.Write("Cooler: the PC woke without you; the cooler waits until you are back, with its fan held quiet.");
        SetState("wake_deferred");
    }

    /// You are at the PC after a wake: take the cooler back now.
    public void Resume()
    {
        RecordResume(always: false);
        work.Add(ResumeWork);
    }

    private void ResumeWork()
    {
        if (deferring) log.Write("Cooler: you are back after an automatic wake; taking the cooler back.");
        EndDeferral();
    }

    private void EndDeferral()
    {
        deferring = false;
        suspended = false;
        reconnectIndex = 0;
        nextConnect = 0;
    }

    /// THRM holdDeviceQuietDuringUnattendedResume: open the cooler, wait until it answers, stop the fan, close it again.
    private void HoldQuiet()
    {
        lastQuietTry = Stopwatch.GetTimestamp();
        if (open == null) return;
        ICoolerLink link;
        try { link = open(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        if (link == null) return;
        using var quiet = new CoolerDevice(link, log);
        try
        {
            if (!quiet.WaitReady()) return;
            quiet.SetRpm(0);
            quietHeld = true;
            log.Write("Cooler: fan held quiet until you are back.");
        }
        catch (CoolerException ex) { log.Write("Cooler: holding the fan quiet failed: " + ex.Message); }
    }

    /// THERM-28 (THRM session_end.go): Windows is shutting down. Within 1.5 s the fan stops and the light strip goes off;
    /// the gear light keeps its saved setting. A service's shutdown notice cannot be cancelled, so nothing is restored.
    public void Shutdown()
    {
        long start = Stopwatch.GetTimestamp();
        shutDown = true; // Checked by Step, Connect, Replay and the requests before they drive the cooler.
        StopOutputs();
        SetState("shutdown");
        var done = new ManualResetEventSlim();
        work.Add(() =>
        {
            try
            {
                SaveLearned(force: true);
                // Closed, so a later request only saves its settings and nothing drives the cooler until the service restarts.
                Release(handBack: false);
                SetState("shutdown");
            }
            finally { done.Set(); }
        });
        var left = TimeSpan.FromMilliseconds(1500) - Stopwatch.GetElapsedTime(start);
        if (left > TimeSpan.Zero) done.Wait(left);
    }

    private void StopOutputs()
    {
        CoolerDevice d;
        CoolerConfig cfg;
        lock (sync) { d = device; cfg = config; }
        if (d == null || d.Broken) return;
        outputsStopped = true;
        string result = d.StopForShutdown(cfg.Lights != "off" && d.HasLightStrip, TimeSpan.FromMilliseconds(1200));
        log.Write("Cooler: Windows is shutting down: " + result + ".");
        if (result.Contains("failed")) lock (sync) error = "At shutdown: " + result;
    }

    // ------------------------------------------------------------------ THERM-42: Lenovo Fn+Q takeover (THRM plugins_hotkeys.go)

    private readonly LenovoFnQ fnq;
    private volatile object fnqSupportedBox;
    private bool? fnqSupported => fnqSupportedBox as bool?;

    /// On the control thread: the power mode is read only while the setting is on and the laptop has the interface (THRM
    /// applyPluginConfig); the host check runs once.
    private void SyncFnQ(CoolerConfig cfg)
    {
        if (fnqSupportedBox == null) fnqSupportedBox = fnq.Supported;
        if (cfg.FnQ.Enabled && fnqSupported == true) fnq.Start(); else fnq.Stop();
    }

    /// THRM applyLegionFnQFanMapping: with the takeover on and the cooler connected, the mode's gear and level are chosen as
    /// on the Cooling tab (the curve or a fixed speed gives way to the gear).
    private void FnQChanged(int raw)
    {
        CoolerConfig cfg;
        CoolerDevice d;
        lock (sync) { cfg = config; d = device; }
        if (!cfg.FnQ.Enabled || !cfg.FnQ.TakeOver || !cfg.Enabled) return;
        string mode = LenovoFnQ.ModeName(raw);
        if (d == null) { log.Write($"Cooler: Fn+Q {mode}: no cooler connected; nothing changed."); return; }
        if (cfg.FnQ.Mapping.GetValueOrDefault(mode) is not { } target) return;
        try
        {
            using var request = JsonDocument.Parse(JsonSerializer.Serialize(new { op = "cooler_set", mode = "gear", gear = target.Gear, level = target.Level }));
            Set(request.RootElement);
            log.Write($"Cooler: Fn+Q {mode}: gear {target.Gear}, {target.Level}.");
        }
        catch (Exception ex) when (ex is CoolerException or IOException or UnauthorizedAccessException)
        {
            log.Write($"Cooler: Fn+Q {mode}: the gear could not be chosen: {ex.Message}");
        }
    }

    private bool Try(string what, Action action)
    {
        try { action(); return true; }
        catch (CoolerException ex) { log.Write($"Cooler: {what} failed: {ex.Message}"); return false; }
    }

    private object Power(JsonElement r)
    {
        switch (r.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null)
        {
            case "suspend": Suspend(); break;
            case "resume_automatic": ResumeAutomatic(); break;
            case "resume": Resume(); break;
            case "shutdown": Shutdown(); break;
            case "arrival": DeviceArrived(); break;
            default: throw new RequestException("event is suspend, resume_automatic, resume, shutdown or arrival");
        }
        return new { ok = true };
    }

    private static bool? Bool(JsonElement r, string key) =>
        !r.TryGetProperty(key, out var v) ? null : v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => throw new CoolerException(key + " is true or false") };

    private static string Str(JsonElement r, string key) =>
        !r.TryGetProperty(key, out var v) ? null : v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString().Trim() : throw new CoolerException("invalid " + key);

    private static string Choice(JsonElement r, string key, string[] allowed) =>
        Str(r, key) is not string s ? null : allowed.Contains(s) ? s : throw new CoolerException($"{key} is one of {string.Join(", ", allowed)}");

    private static int? Int(JsonElement r, string key, int min, int max) =>
        !r.TryGetProperty(key, out var v) ? null : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n >= min && n <= max ? n : throw new CoolerException($"{key} is {min}..{max}");

    public void Dispose()
    {
        stop.Cancel();
        thread.Join(5000);
        work.Dispose();
    }
}
