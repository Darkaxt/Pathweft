using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace Pathweft.Hardware.Cooler;

// cooler_set, cooler_curve, the THRM import, schedules, Space Station and Connect/Disconnect requests (split from
// CoolerControl.cs, audit issue 147).
internal sealed partial class CoolerControl
{
    /// PC-11: bind cooler control to the chosen opaque unit id ("Use this cooler").
    private object SelectUnit(JsonElement r)
    {
        RefuseDuringTest();
        string id = Str(r, "id");
        if (string.IsNullOrWhiteSpace(id)) throw new CoolerException("id is required.");
        CoolerConfig next;
        lock (sync)
        {
            if (presentUnits.Length > 0 && !presentUnits.Any(u => string.Equals(u.UnitId, id, StringComparison.OrdinalIgnoreCase)))
                throw new CoolerException("That cooler is not connected.");
            next = config.Clone();
            next.Confirm(id, presentUnits.Select(u => u.UnitId));
            config = next;
            unitChoiceNeeded = false;
        }
        try { next.Save(path); }
        catch (IOException ex) { throw new CoolerException("Could not save the chosen cooler: " + ex.Message); }
        if (device != null) Release(handBack: true);
        Connect(manual: true);
        return Status();
    }

    private object Set(JsonElement r)
    {
        if (testLease != null && Choice(r, "connection", ["connect", "disconnect"]) is "disconnect"
            && r.EnumerateObject().All(p => p.Name is "op" or "v" or "connection")) EndTest("disconnected");
        RefuseDuringTest();
        if (Str(r, "accent_rgb") is string accent) return SetAccent(r, accent);
        // Audit issue 100: the compatibility changes device entries outside the cooler, so it is changed on its own, checked before
        // anything else (a connection change or enabled included) so a refused request leaves everything as it was.
        if (r.TryGetProperty("flydigi_compat", out _) && r.EnumerateObject().Any(p => p.Name is not ("op" or "v" or "flydigi_compat")))
            throw new CoolerException("Space Station compatibility is changed on its own; send the other settings separately.");
        if (Choice(r, "connection", ["connect", "disconnect"]) is string connection)
            return Connection(connection == "connect", Bool(r, "retry") == true);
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
            if (colours.ValueKind != JsonValueKind.Array || colours.GetArrayLength() is < 1 or > 6) throw new CoolerException("colours takes 1..6 hex colours or accent");
            next.Colours = colours.EnumerateArray().Select(c => CoolerConfig.ParseSwatch(c.ValueKind == JsonValueKind.String ? c.GetString() : null)).ToArray();
            lightsChanged = true;
        }
        if (Int(r, "band_hysteresis", 0, 10) is int hysteresis) { next.BandHysteresis = hysteresis; lightsChanged = true; }
        if (r.TryGetProperty("bands", out var bands))
        {
            if (bands.ValueKind != JsonValueKind.Array) throw new CoolerException("bands is a list of [min_temp, preset]");
            next.Bands = CoolerLights.Normalize(bands.EnumerateArray().Select(b =>
                b.ValueKind == JsonValueKind.Array && b.GetArrayLength() == 2 && b[0].ValueKind == JsonValueKind.Number && b[1].ValueKind == JsonValueKind.Number
                    && b[0].TryGetInt32(out int t) && b[1].TryGetInt32(out int p)
                    ? new LightBand(t, p) : throw new CoolerException("bands is a list of [min_temp, preset]")).ToArray());
            lightsChanged = true;
        }
        bool gearTableChanged = r.TryGetProperty("gear_rpm", out var table);
        if (gearTableChanged)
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
        bool? debugAsked = Bool(r, "debug_mode");
        if (debugAsked is bool dm) next.DebugMode = dm;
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
            if (lightsChanged) ApplyLights(next, explicitApply: true);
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
        bool debugOnly = debugAsked != null && r.EnumerateObject().All(p => p.Name is "op" or "v" or "debug_mode");
        if (debugAsked is bool debugOn)
        {
            log.Verbose = debugOn;
            device?.SetDebugCapture(debugOn);
        }
        if (next.Enabled && !debugOnly) ArmReplayAfterSetting();
        SyncFnQ(next);
        // Audit issue 91: "Saved, but " tells the app (CoolerClient.PartlyApplied) that the settings were saved and read back.
        if (flydigiPartial != null) throw new CoolerException("Saved, but " + char.ToLowerInvariant(flydigiPartial[0]) + flydigiPartial[1..]);
        // Settings that wait for the start-up replay (the curve, lights, gear light, start options) are saved, not yet applied.
        bool waiting = live && (!replayed && (hardware || lightsChanged || modeChanged && next.Mode == "curve")
            || lightsChanged && next.UsesAccent && next.AccentRgb == null);
        if (gearTableChanged && (!live || next.Mode != "gear")) return Answer("saved");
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
        if (next.Enabled) ArmReplayAfterSetting();
        return Answer(live ? "applied" : "saved", id);
    }

    private object Import(JsonElement r)
    {
        string text = Str(r, "text") ?? throw new CoolerException("text is THRM's config.json content");
        CoolerConfig next;
        lock (sync)
        {
            next = CoolerConfig.FromThrm(text, config);
            if (config.Tuning.NoiseProfileAt is { } measured)
            {
                // An import without a noise profile should not erase a Pathweft measurement; a different imported
                // profile must not inherit the measurement time of the local points it displaced.
                if (next.Tuning.NoiseProfile.Length == 0) next.Tuning.NoiseProfile = config.Tuning.NoiseProfile;
                if (next.Tuning.NoiseProfile.SequenceEqual(config.Tuning.NoiseProfile)) next.Tuning.NoiseProfileAt = measured;
            }
        }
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
        if (next.Enabled) ArmReplayAfterSetting();
        return Answer(live ? "applied" : "saved");
    }

    private void ArmReplayAfterSetting()
    {
        if (device == null) replayNextConnection = true;
        replayDeferred = false;
    }

    /// A mode change the cooler refuses puts the previous mode's output back and fails the request (nothing is saved).
    private void ApplyModeOrRestore(CoolerConfig next)
    {
        try { ApplyMode(next); }
        catch (CoolerException)
        {
            if (replayed && !replayDeferred)
            {
                CoolerConfig previous;
                lock (sync) previous = config;
                Try("restoring the previous fan mode", () => ApplyMode(previous));
            }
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
        static DateTime? ReadTime(JsonElement request, string field)
        {
            if (Str(request, field) is not string text) return null;
            if (!DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed))
                throw new RequestException(field + " is a local date and time");
            return parsed;
        }
        DateTime? at = ReadTime(r, "now"), after = ReadTime(r, "after_light_reservation");
        lock (sync) { clock = at; clockAfterLightReservation = after; }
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
    private object Connection(bool connect, bool retry)
    {
        if (connect && retry && userDisconnected)
            throw new CoolerException("The cooler was disconnected on purpose; use Connect.");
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
            Connect(manual: true);
            if (device == null) throw new CoolerException(connectFailure ?? "No cooler was found. Check that it is plugged in.");
        }
        ArmReplayAfterSetting();
        log.Write("Cooler: connected by you.");
        return Answer("applied");
    }

    private static bool? Bool(JsonElement r, string key) =>
        !r.TryGetProperty(key, out var v) ? null : v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => throw new CoolerException(key + " is true or false") };

    private static string Str(JsonElement r, string key) =>
        !r.TryGetProperty(key, out var v) ? null : v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString().Trim() : throw new CoolerException("invalid " + key);

    private static string Choice(JsonElement r, string key, string[] allowed) =>
        Str(r, key) is not string s ? null : allowed.Contains(s) ? s : throw new CoolerException($"{key} is one of {string.Join(", ", allowed)}");

    private static int? Int(JsonElement r, string key, int min, int max) =>
        !r.TryGetProperty(key, out var v) ? null : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n >= min && n <= max ? n : throw new CoolerException($"{key} is {min}..{max}");
}
