using System.Globalization;
using System.IO;
using System.Text.Json;

namespace FileExplorer.Thermals;

// THERM-14..18 (docs/THERMALS.md): the cooler operations of the hardware service, which controls a Flydigi BS2, BS2 Pro, BS3
// or BS3 Pro itself (ported from THRM). Pathweft only asks: cooler_status, cooler_set, cooler_curve and cooler_import. A
// refusal (THRM running, a gear the controller cannot select, an invalid curve) comes back as the service's own message.
internal static partial class CoolerClient
{
    internal static readonly string[] Gears = ["quiet", "standard", "performance", "extreme"];
    internal static readonly string[] GearNames = ["Quiet", "Standard", "Performance", "Extreme"];
    /// THERM-44: the hardware service's defaults (CoolerConfig.DefaultCurve, DefaultGearRpm), for Reset curve and Reset speeds.
    internal static readonly int[][] DefaultCurve =
    [
        [30, 1000], [35, 1200], [40, 1400], [45, 1600], [50, 1800], [55, 2000], [60, 2300], [65, 2600], [70, 2900],
        [75, 3200], [80, 3500], [85, 3800], [90, 4000], [95, 4000], [100, 4000], [105, 4000], [110, 4000],
    ];
    internal static readonly int[][] DefaultGearRpm = [[1300, 1700, 1900], [2100, 2400, 2700], [2800, 3000, 3300], [3500, 3700, 4000]];
    internal static readonly string[] Levels = ["low", "medium", "high"];
    internal static readonly string[] Modes = ["curve", "gear", "fixed"];
    internal static readonly (string Id, string Name)[] Lights =
        [("off", "Off"), ("smart_temp", "By temperature"), ("single", "One colour"), ("multi", "Three colours"), ("rotation", "Rotation"), ("flow", "Flow"), ("breathing", "Breathing")];
    internal static readonly string[] StartStop = ["off", "immediate", "delayed"];
    internal static readonly string[] LearningBiases = ["balanced", "cooling", "quiet"];
    internal const int MaxRpm = 5000;
    /// The cooler's top factory gear (THRM's 4,000 RPM ceiling for curves and gears): 100% on the Components map.
    internal const int TopRpm = 4000;

    internal static async Task<CoolerInfo> StatusAsync(CancellationToken cancel)
        => await HardwareClient.Shared.RequestAsync("cooler_status", null, cancel).ConfigureAwait(false) is { } root ? CoolerInfo.Parse(root) : null;

    /// PC-11: bind cooler control to the chosen opaque unit id ("Use this cooler").
    internal static async Task<CoolerInfo> SelectUnitAsync(string id, CancellationToken cancel)
        => await HardwareClient.Shared.RequestAsync("cooler_unit", new { id }, cancel).ConfigureAwait(false) is { } root ? CoolerInfo.Parse(root) : null;

    internal static async Task<CoolerTemperatureTest> TestTemperatureAsync(CancellationToken cancel)
        => await HardwareClient.Shared.RequestAsync("cooler_test_temperature", null, cancel).ConfigureAwait(false) is { } r
            ? new(HardwareClient.Number(r, "temperature"), HardwareClient.Text(r, "source"), HardwareClient.Text(r, "sensor"), HardwareClient.Text(r, "error")) : null;

    internal static async Task<CoolerDiagnostics> DiagnosticsAsync(CancellationToken cancel)
        => await HardwareClient.Shared.RequestAsync("cooler_diagnostics", null, cancel).ConfigureAwait(false) is { } r
            ? new(HardwareClient.Text(r, "service_version"), HardwareClient.Text(r, "log_tail")) : null;

    // THERM-46/53: the raw nibble, not the current gear or configured speed, decides the hint; BS1 has its own hint.
    internal static string PowerHint(int? maxCode, bool connected, string model) => !connected ? null
        : model == "BS1" ? "BS1 can reach up to 3,000 RPM in overclock mode."
        : model is "BS2" or "BS3" ? "This model's maximum fan speed is 3,300 RPM." : maxCode switch
    {
        2 or 3 or 0xA => "The current maximum is the standard gear at 2,760 RPM. Use a PD 27 W charger to unlock the upper limit.",
        4 or 0xC => "The current maximum is the strong gear at 3,300 RPM. Use a PD 27 W charger to unlock the upper limit.",
        6 or 0xE => "The overclock ceiling is unlocked. Maximum fan speed is 4,000 RPM.",
        null => "Waiting for the cooler to report its top speed.",
        _ => $"The cooler reported an unknown top-speed code {maxCode:X}.",
    };

    /// The changed fields only (snake_case, as the protocol table lists them); the answer's outcome is "applied" (the cooler
    /// took it) or "saved" (kept for when Pathweft controls a connected cooler).
    internal static async Task<CoolerAnswer> SetAsync(object fields, CancellationToken cancel)
    {
        CoolerAnswer answer;
        try { answer = CoolerAnswer.Parse(await HardwareClient.Shared.RequestAsync("cooler_set", fields, cancel).ConfigureAwait(false)); }
        catch (InvalidOperationException ex) when (ex.InnerException != null && Settings.Profile == null)
        {
            // An unanswered mutation is never repeated. The readback can still recover local opt-in.
            CoolerInfo readback = null;
            try { readback = await StatusAsync(cancel).ConfigureAwait(false); }
            catch (Exception readError) when (readError is InvalidOperationException or OperationCanceledException) { }
            if (readback?.Config is { } saved) await ReconcileAccentAsync(saved).ConfigureAwait(false);
            throw;
        }
        if (answer?.Config is { } config) await ReconcileAccentAsync(config).ConfigureAwait(false);
        return answer;
    }

    internal static bool AccentRepairNeeded(CoolerConfigInfo config)
    {
        if (config?.UsesAccent != true) return false;
#if DEBUG
        if (Settings.Profile != null) return Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_COOLER_ACCENT_REPAIR") == "1";
#else
        if (Settings.Profile != null) return false;
#endif
        try { return !ThermalsSettings.Read().CoolerAccent || !Agent.IsReady; }
        catch (Exception ex) when (LocalActivationError(ex)) { return true; }
    }

    internal static Task ReconcileAccentAsync(CoolerConfigInfo config) => ReconcileAccentAsync(config, preserveSignIn: false);

    internal static Task ReconcileAccentAsync(CoolerConfigInfo config, bool preserveSignIn)
    {
        if (config == null) return Task.CompletedTask;
        if (Settings.Profile != null)
        {
#if DEBUG
            // The review fixture detects local writes but cannot launch or register a real helper.
            if (Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_COOLER_ACCENT_REPAIR") == "1")
                return ReconcileAccentAsync(config.UsesAccent, () => ThermalsSettings.Read().CoolerAccent,
                    wanted => ThermalsSettings.Set("cooleraccent", wanted), () => false, () => Task.CompletedTask);
#endif
            return Task.CompletedTask;
        }
        return ReconcileAccentAsync(config.UsesAccent, () => ThermalsSettings.Read().CoolerAccent,
            wanted => ThermalsSettings.Set("cooleraccent", wanted), () => Agent.IsRunningHere,
            () => Agent.IsReady ? Task.CompletedTask : preserveSignIn ? Agent.StartWithoutChangingSignInAsync(Environment.ProcessPath) : Agent.EnableAsync(Environment.ProcessPath));
    }

    internal sealed class AccentActivationException(string message, Exception cause, bool rollbackFailed) : InvalidOperationException(message, cause)
    {
        internal bool RollbackFailed { get; } = rollbackFailed;
    }

    internal static async Task ReconcileAccentAsync(bool wanted, Func<bool> read, Action<bool> save, Func<bool> isAgent, Func<Task> ensureAgent)
    {
        bool previous = false, changed = false;
        try
        {
            previous = read();
            if (previous != wanted) { save(wanted); changed = true; }
            // A running agent follows the persisted flag through its watcher; never restart the calling agent.
            if (wanted && !isAgent()) await ensureAgent().ConfigureAwait(false);
        }
        catch (Exception ex) when (LocalActivationError(ex))
        {
            bool rollbackFailed = false;
            string rollback = "";
            if (changed)
                try { save(previous); }
                catch (Exception restore) when (LocalActivationError(restore))
                {
                    rollbackFailed = true;
                    rollback = $" The previous local setting could not be restored; the saved accent flag may still be {(wanted ? "on" : "off")}: {restore.Message}";
                }
            throw new AccentActivationException(PartlyApplied + "the Windows accent follower could not be changed: " + ex.Message
                + rollback + " Retry the cooler setting after correcting the local error.", ex, rollbackFailed);
        }
    }

    static bool LocalActivationError(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidOperationException
        or System.Security.SecurityException or System.ComponentModel.Win32Exception;

    internal static async Task PushAccentAsync(string rgb, CancellationToken cancel)
        => _ = await HardwareClient.Shared.RequestAsync("cooler_set", new { accent_rgb = rgb }, cancel).ConfigureAwait(false);

    internal static async Task<CoolerAnswer> CurveAsync(object fields, CancellationToken cancel)
        => CoolerAnswer.Parse(await HardwareClient.Shared.RequestAsync("cooler_curve", fields, cancel).ConfigureAwait(false));

    internal static async Task<CoolerAnswer> ImportAsync(string text, CancellationToken cancel)
    {
        var answer = CoolerAnswer.Parse(await HardwareClient.Shared.RequestAsync("cooler_import", new { text }, cancel).ConfigureAwait(false));
        if (answer?.Config is { } config) await ReconcileAccentAsync(config).ConfigureAwait(false);
        return answer;
    }

    /// THERM-32 (THRM curveprofiles Export): every saved curve as a B2C1 share code.
    internal static async Task<string> ExportCodeAsync(CancellationToken cancel)
        => await HardwareClient.Shared.RequestAsync("cooler_curve", new { export = true }, cancel).ConfigureAwait(false) is { } root ? HardwareClient.Text(root, "code") : null;

    /// The longest share code Pathweft takes (the paste box and MCP import_code); the service's request line fits it.
    internal const int MaxShareCode = 200000;
    /// The start of a cooler_set refusal that comes after the settings were saved (a Space Station entry left unchanged).
    internal const string PartlyApplied = "Saved, but ";

    /// What importing a code would add and make active, without changing anything (audit issue 99).
    internal static async Task<CoolerImportPreview> PreviewCodeAsync(string code, CancellationToken cancel)
    {
        if (await HardwareClient.Shared.RequestAsync("cooler_curve", new { import_code = code, preview = true }, cancel).ConfigureAwait(false) is not { } root
            || !root.TryGetProperty("added", out var added) || added.ValueKind != JsonValueKind.Array) return null;
        var curves = added.EnumerateArray().Select(a => new CoolerCurveInfo(null, HardwareClient.Text(a, "name"), a.GetProperty("points").Deserialize<int[][]>(), [])).ToArray();
        return new(curves, HardwareClient.Text(root, "active"));
    }

    /// THERM-32 (THRM curveprofiles Import): adds the code's curves; the answer's profile is the curve made active.
    internal static async Task<CoolerAnswer> ImportCodeAsync(string code, CancellationToken cancel)
        => CoolerAnswer.Parse(await HardwareClient.Shared.RequestAsync("cooler_curve", new { import_code = code }, cancel).ConfigureAwait(false));

    /// THERM-30: what the connected cooler reports about itself; refresh reads it from the cooler again.
    internal static async Task<CoolerDeviceDetails> DeviceAsync(bool refresh, CancellationToken cancel)
        => await HardwareClient.Shared.RequestAsync("cooler_device", new { refresh }, cancel).ConfigureAwait(false) is { } root ? CoolerDeviceDetails.Parse(root) : null;

    /// THERM-50: controller maintenance (initialize, clear_latch, factory_reset) on the local pipe only.
    internal static async Task<CoolerMaintenanceResult> MaintenanceAsync(string action, CancellationToken cancel)
        => await HardwareClient.Shared.RequestAsync("cooler_maintenance", new { action }, cancel).ConfigureAwait(false) is { } root
            ? CoolerMaintenanceResult.Parse(root) : null;

    /// THERM-52: debug mode state, details and bounded 100-frame history.
    internal static async Task<CoolerDebugInfo> DebugAsync(CancellationToken cancel)
        => await HardwareClient.Shared.RequestAsync("cooler_debug", null, cancel).ConfigureAwait(false) is { } root
            ? CoolerDebugInfo.Parse(root) : null;

    /// THERM-52: raw debug console command. Non-read commands require confirmed=true.
    internal static async Task<CoolerDebugSendResult> DebugSendAsync(string input, int waitMs, bool confirmed, CancellationToken cancel)
        => await HardwareClient.Shared.RequestAsync("cooler_debug_send", new { input, wait_ms = waitMs, confirmed }, cancel).ConfigureAwait(false) is { } root
            ? CoolerDebugSendResult.Parse(root) : null;

    internal static readonly (string Hex, string Label)[] DebugReadPresets =
    [
        ("01", "01 Firmware"), ("02", "02 Init state"), ("04", "04 Device ID"), ("07", "07 Capability"),
        ("09", "09 Profile"), ("0B", "0B Identity"), ("22", "22 RPM state"), ("27", "27 Gear table"),
        ("25", "25 Work mode"), ("45", "45 RGB status"),
    ];

    /// THRM's settings file in the signed-in user's profile, read only (THERM-18).
    internal static string ThrmConfigPath
    {
        get
        {
#if DEBUG
            if (Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_THRM_CONFIG") is { Length: > 0 } fixture) return fixture;
#endif
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".thrm", "config.json");
        }
    }

    internal static string StateText(string state) => state switch
    {
        "connected" => "Connected",
        "off" => "Cooler control is off",
        "thrm_running" => "THRM is running",
        "no_device" => "No cooler found",
        "suspended" => "Asleep",
        "wake_deferred" => "Waiting for you after a wake",
        "shutdown" => "Stopped for shutdown",
        "disconnected" => "Disconnected",
        "choose_unit" => "Choose a cooler",
        "unresponsive" => "BS1 not responding — unplug and replug",
        _ => state ?? "Unknown",
    };

    internal static string GearName(string gear) => Array.IndexOf(Gears, gear) is int i and >= 0 ? GearNames[i] : gear;
    internal static string LevelName(string level) => level switch { "low" => "Low", "high" => "High", _ => "Medium" };
    internal static string LightName(string id) => Lights.FirstOrDefault(l => l.Id == id).Name ?? id;
}

internal sealed record CoolerTemperatureTest(double? Temperature, string Source, string Sensor, string Error);
internal sealed record CoolerDiagnostics(string ServiceVersion, string LogTail);

internal sealed record CoolerAnswer(string Outcome, string Profile, CoolerConfigInfo Config)
{
    internal static CoolerAnswer Parse(JsonElement? root) => root is not { } r ? null
        : new(HardwareClient.Text(r, "outcome"), HardwareClient.Text(r, "profile"), r.TryGetProperty("config", out var c) ? CoolerConfigInfo.Parse(c) : null);
}

internal sealed record CoolerCurveInfo(string Id, string Name, int[][] Points, int[] Offsets);

internal sealed record CoolerConfigInfo(
    bool Enabled, string Mode, string ActiveProfile, CoolerCurveInfo[] Profiles, string Gear, Dictionary<string, string> GearLevels, int[][] GearRpm,
    int FixedRpm, string TempSource, string Lights, string LightSpeed, int Brightness, string[] Colours, (int MinTemp, int Preset)[] Bands,
    bool GearLight, bool PowerOnStart, string SmartStartStop, bool SuspendTurnOff, DateTimeOffset? Imported, bool LaptopFollow,
    bool Learning, string LearningBias, JsonElement Raw, bool FollowCoolerButton = false)
{
    internal CoolerCurveInfo Active => Profiles.FirstOrDefault(p => p.Id == ActiveProfile) ?? Profiles.FirstOrDefault();
    internal string Level => GearLevels.GetValueOrDefault(Gear, "medium");
    internal bool UsesAccent => Colours.Take(Lights switch { "single" => 1, "multi" => 3, "rotation" => 6, "breathing" => 5, _ => 0 }).Contains("accent");
    internal string AccentRgb => Raw.ValueKind == JsonValueKind.Object ? HardwareClient.Text(Raw, "accent_rgb") : null;
    internal int BandHysteresis => Raw.ValueKind == JsonValueKind.Object && HardwareClient.Number(Raw, "band_hysteresis") is double d ? (int)d : 2;
    // THERM-31: the sensor and tuning settings, read from the settings as the service sent them.
    private JsonElement Tuning => Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("tuning", out var t) && t.ValueKind == JsonValueKind.Object ? t : default;
    internal int TargetTemp => Tuning.ValueKind == JsonValueKind.Object && HardwareClient.Number(Tuning, "target_temp") is double d ? (int)d : 68;
    internal bool FilterSpikes => Tuning.ValueKind != JsonValueKind.Object || !Tuning.TryGetProperty("filter_spikes", out var f) || f.ValueKind != JsonValueKind.False;
    internal int UpdateSeconds => Raw.ValueKind == JsonValueKind.Object && HardwareClient.Number(Raw, "update_seconds") is double d ? (int)d : 2;
    internal int Samples => Raw.ValueKind == JsonValueKind.Object && HardwareClient.Number(Raw, "samples") is double d ? (int)d : 1;
    internal string[] CpuSensors => Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("cpu_sensors", out var c) && c.ValueKind == JsonValueKind.Array
        ? c.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToArray() : [];
    internal string GpuDevice => Raw.ValueKind == JsonValueKind.Object ? HardwareClient.Text(Raw, "gpu_device") : null;
    internal string GpuSensor => Raw.ValueKind == JsonValueKind.Object ? HardwareClient.Text(Raw, "gpu_sensor") : null;
    internal bool ReadGpu => Raw.ValueKind != JsonValueKind.Object || !Raw.TryGetProperty("read_gpu", out var g) || g.ValueKind != JsonValueKind.False;
    /// THERM-32: the schedule for curves and the Flydigi Space Station compatibility setting.
    internal CoolerScheduleInfo Schedule => Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("schedule", out var s) && s.ValueKind == JsonValueKind.Object
        ? CoolerScheduleInfo.Parse(s) : new(false, []);
    internal bool FlydigiCompat => Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("flydigi_compat", out var f) && f.ValueKind == JsonValueKind.True;
    internal bool DebugMode => Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("debug_mode", out var d) && d.ValueKind == JsonValueKind.True;
    /// THERM-42: the Lenovo Fn+Q takeover settings (fn_q: enabled, take_over, mapping mode → gear, level).
    internal bool FnQEnabled => FnQRaw is { } q && q.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True
        && q.TryGetProperty("take_over", out var t) && t.ValueKind == JsonValueKind.True;
    internal (string Gear, string Level) FnQTarget(string mode) => FnQRaw is { } q && q.TryGetProperty("mapping", out var m) && m.ValueKind == JsonValueKind.Object
        && m.TryGetProperty(mode, out var x) && x.ValueKind == JsonValueKind.Object ? (HardwareClient.Text(x, "gear"), HardwareClient.Text(x, "level")) : (null, null);
    private JsonElement? FnQRaw => Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("fn_q", out var q) && q.ValueKind == JsonValueKind.Object ? q : null;
    internal int GearTarget => Array.IndexOf(CoolerClient.Gears, Gear) is int g and >= 0 && Array.IndexOf(CoolerClient.Levels, Level) is int l and >= 0 && g < GearRpm.Length && l < GearRpm[g].Length ? GearRpm[g][l] : 0;

    internal static CoolerConfigInfo Parse(JsonElement c)
    {
        if (c.ValueKind != JsonValueKind.Object) return null;
        bool Flag(string name) => c.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        int Int(string name, int fallback) => (int?)HardwareClient.Number(c, name) ?? fallback;
        static int[][] Pairs(JsonElement e) => e.ValueKind == JsonValueKind.Array
            ? e.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Array).Select(p => p.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).ToArray()).ToArray() : [];
        var profiles = c.TryGetProperty("profiles", out var ps) && ps.ValueKind == JsonValueKind.Array
            ? ps.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object).Select(p => new CoolerCurveInfo(
                HardwareClient.Text(p, "id") ?? "", HardwareClient.Text(p, "name") ?? "Curve",
                p.TryGetProperty("points", out var pts) ? Pairs(pts) : [],
                p.TryGetProperty("offsets", out var o) && o.ValueKind == JsonValueKind.Array ? o.EnumerateArray().Select(x => x.TryGetInt32(out int n) ? n : 0).ToArray() : [])).ToArray()
            : [];
        var levels = new Dictionary<string, string>();
        if (c.TryGetProperty("gear_levels", out var gl) && gl.ValueKind == JsonValueKind.Object)
            foreach (var p in gl.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.String) levels[p.Name] = p.Value.GetString();
        var bands = c.TryGetProperty("bands", out var b) && b.ValueKind == JsonValueKind.Array
            ? b.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => ((int)(HardwareClient.Number(x, "min_temp") ?? 0), (int)(HardwareClient.Number(x, "preset") ?? 1))).ToArray()
            : [];
        var tuning = c.TryGetProperty("tuning", out var tu) && tu.ValueKind == JsonValueKind.Object ? tu : default;
        bool learning = tuning.ValueKind != JsonValueKind.Object || !tuning.TryGetProperty("learning", out var le) || le.ValueKind != JsonValueKind.False;
        string bias = tuning.ValueKind == JsonValueKind.Object ? HardwareClient.Text(tuning, "bias") ?? "balanced" : "balanced";
        string[] colours = c.TryGetProperty("colours", out var cs) && cs.ValueKind == JsonValueKind.Array ? cs.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToArray() : [];
        return new(Flag("enabled"), HardwareClient.Text(c, "mode") ?? "curve", HardwareClient.Text(c, "active_profile"), profiles,
            HardwareClient.Text(c, "gear") ?? "standard", levels, c.TryGetProperty("gear_rpm", out var gr) ? Pairs(gr) : [],
            Int("fixed_rpm", 2000), HardwareClient.Text(c, "temp_source") ?? "max", HardwareClient.Text(c, "lights") ?? "smart_temp",
            HardwareClient.Text(c, "light_speed") ?? "medium", Int("brightness", 100), colours, bands,
            Flag("gear_light"), Flag("power_on_start"), HardwareClient.Text(c, "smart_start_stop") ?? "off", Flag("suspend_turn_off"),
            HardwareClient.Time(c, "imported"), Flag("laptop_follow"), learning, bias, c.Clone(), Flag("follow_cooler_button"));
    }
}

/// cooler_status: the control state, the connected cooler and what Pathweft commands, with the settings.
internal sealed record CoolerInfo(
    bool Enabled, string State, string Error, bool ThrmRunning, string Model, string Firmware, int? Tier,
    int? CurrentRpm, int? TargetRpm, bool? Realtime, string Gear, int? ControlTemp, int? CommandedRpm, int? LightBand, int[] GearTable,
    CoolerConfigInfo Config, CoolerLaptopInfo Laptop, DateTimeOffset? LearnedAt, JsonElement Raw, int? TopRpm = null, int? GearLimit = null)
{
    internal bool AccentReplayPending => Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("accent_replay_pending", out var pending) && pending.ValueKind == JsonValueKind.True;
    internal bool Connected => State == "connected";
    internal string Family => Raw.ValueKind == JsonValueKind.Object ? HardwareClient.Text(Raw, "family") : null;
    internal string Transport => Raw.ValueKind == JsonValueKind.Object ? HardwareClient.Text(Raw, "transport") : null;
    internal bool IsBs1 => Family == "bs1" || Model == "BS1";
    internal string TransportLabel => Transport switch { "ble" => "Bluetooth", "usb" => "USB", _ => null };
    internal bool Bs1Unresponsive => State == "unresponsive" || (Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("bs1_unresponsive", out var u) && u.ValueKind == JsonValueKind.True);
    internal int? MaxCode => Raw.ValueKind == JsonValueKind.Object && HardwareClient.Number(Raw, "max_code") is double d ? (int)d : null;
    internal int? LightTemp => Raw.ValueKind == JsonValueKind.Object && HardwareClient.Number(Raw, "light_temp") is double d ? (int)d : null;
    internal bool SampleReady => Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("sample_ready", out var s) && s.ValueKind == JsonValueKind.True;
    /// PC-11: present cooler units and whether the user must choose one before Pathweft sends anything.
    internal bool UnitChoiceNeeded => Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("unit_choice_needed", out var u) && u.ValueKind == JsonValueKind.True;
    internal int UnitsCount => Raw.ValueKind == JsonValueKind.Object && HardwareClient.Number(Raw, "units_count") is double n ? (int)n : 0;
    internal (string Id, string Model, string Transport)[] Units => Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("units", out var list) && list.ValueKind == JsonValueKind.Array
        ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object && HardwareClient.Text(x, "id") != null)
            .Select(x => (HardwareClient.Text(x, "id"), HardwareClient.Text(x, "model") ?? "Cooler", HardwareClient.Text(x, "transport") ?? "usb")).ToArray()
        : [];
    /// THERM-31: what the curve follows, in words, and the error when the CPU temperature cannot be read.
    internal string ControlSource => HardwareClient.Text(Raw, "control_source");
    internal string SensorError => HardwareClient.Text(Raw, "sensor_error");
    internal CoolerSensors Sensors => Raw.TryGetProperty("sensors", out var s) && s.ValueKind == JsonValueKind.Object ? CoolerSensors.Parse(s) : null;
    /// THERM-32: Flydigi Space Station and the compatibility setting's state.
    internal CoolerFlydigiInfo Flydigi => Raw.TryGetProperty("flydigi", out var f) && f.ValueKind == JsonValueKind.Object ? CoolerFlydigiInfo.Parse(f) : null;
    /// THERM-40: learning running state (observing, settling, waiting for the cooler, paused...).
    /// THERM-42: whether the laptop reports its power mode (Fn+Q), and the mode read last.
    internal bool FnQSupported => Raw.TryGetProperty("fnq", out var q) && q.ValueKind == JsonValueKind.Object && q.TryGetProperty("supported", out var s) && s.ValueKind == JsonValueKind.True;
    internal string FnQMode => Raw.TryGetProperty("fnq", out var q) && q.ValueKind == JsonValueKind.Object ? HardwareClient.Text(q, "mode") : null;
    internal string LearningState => Raw.TryGetProperty("learning", out var l) && l.ValueKind == JsonValueKind.Object ? HardwareClient.Text(l, "state") : null;

    internal static CoolerInfo Parse(JsonElement r)
    {
        int? N(string name) => HardwareClient.Number(r, name) is double d ? (int)d : null;
        bool? B(string name) => r.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
        int[] table = r.TryGetProperty("gear_table", out var t) && t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().Select(x => x.TryGetInt32(out int n) ? n : 0).ToArray() : [];
        return new(B("enabled") == true, HardwareClient.Text(r, "state") ?? "off", HardwareClient.Text(r, "error"), B("thrm_running") == true,
            HardwareClient.Text(r, "model"), HardwareClient.Text(r, "firmware"), N("tier"), N("current_rpm"), N("target_rpm"), B("realtime"),
            HardwareClient.Text(r, "gear"), N("control_temp"), N("commanded_rpm"), N("light_band"), table,
            r.TryGetProperty("config", out var c) ? CoolerConfigInfo.Parse(c) : null,
            r.TryGetProperty("laptop", out var l) && l.ValueKind == JsonValueKind.Object ? CoolerLaptopInfo.Parse(l) : null, HardwareClient.Time(r, "learned_at"), r.Clone(),
            N("top_rpm"), N("gear_limit"));
    }
}

/// THERM-30: the Device information panel's rows (label, value), in THRM's order; Unanswered lists the commands the cooler
/// did not answer at the last read.
internal sealed record CoolerDeviceDetails((string Label, string Value)[] Rows, string[] Unanswered, DateTimeOffset? ReadAt)
{
    internal static CoolerDeviceDetails Parse(JsonElement r)
    {
        var rows = new List<(string, string)>();
        void Add(string label, string value) { if (!string.IsNullOrEmpty(value)) rows.Add((label, value)); }
        string N(double? v) => v is double d ? ((int)d).ToString("N0", CultureInfo.CurrentCulture) : null;
        JsonElement info = r.TryGetProperty("info", out var i) && i.ValueKind == JsonValueKind.Object ? i : default;
        JsonElement live = r.TryGetProperty("live", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
        JsonElement hid = info.ValueKind == JsonValueKind.Object && info.TryGetProperty("hid", out var h) && h.ValueKind == JsonValueKind.Object ? h : default;
        string T(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object ? HardwareClient.Text(e, name) : null;
        double? Num(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object ? HardwareClient.Number(e, name) : null;
        bool? B(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
        int[] Ints(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Select(x => x.TryGetInt32(out int n) ? n : 0).ToArray() : [];
        Add("Model", HardwareClient.Text(r, "model"));
        Add("Transport", HardwareClient.Text(r, "transport") switch { "ble" => "Bluetooth", "usb" => "USB", _ => null });
        string firmware = T(info, "firmware");
        Add("Firmware", firmware == null ? null : Num(info, "thrm_firmware") is double tf ? $"{firmware} (THRM firmware {(int)tf})" : firmware);
        Add("Setup state", T(info, "config_state"));
        Add("Device ID", T(info, "device_id"));
        Add("Identity marker", T(info, "identity_marker"));
        Add("Controller tier", Num(info, "tier") is double tier && tier > 0 ? ((int)tier).ToString(CultureInfo.CurrentCulture) : null);
        Add("Gears it can select", Num(info, "gear_limit") is double gl ? "1 to " + (int)gl : null);
        Add("Runtime profile", Num(info, "runtime_profile") is double rp ? ((int)rp).ToString(CultureInfo.CurrentCulture) : null);
        Add("Fan at the read", N(Num(info, "measured_rpm")) is string m ? $"{m} RPM, target {N(Num(info, "target_rpm"))} RPM" : null);
        int[] table = Ints(info, "gear_table");
        Add("Gear speeds", table.Any(v => v > 0) ? string.Join(" / ", table.Select(v => v > 0 ? N(v) : "–")) + " RPM" : null);
        Add("Work state", T(info, "work_state"));
        Add("Lights", B(info, "lights_on") is bool on ? on ? "On" : "Off" : null);
        if (r.TryGetProperty("light_uploads", out var uploads))
            Add("Light uploads saved to the cooler", uploads.ValueKind == JsonValueKind.Number && uploads.TryGetInt64(out long total) ? total.ToString(CultureInfo.CurrentCulture) : "Unavailable");
        if (r.TryGetProperty("light_uploads_uncertain", out var uncertain) && uncertain.ValueKind == JsonValueKind.Number
            && uncertain.TryGetInt64(out long unconfirmed) && unconfirmed > 0)
            Add("Accent uploads without a confirmed result", unconfirmed.ToString(CultureInfo.CurrentCulture));
        if (r.TryGetProperty("light_uploads_unsaved", out var unsaved) && unsaved.ValueKind == JsonValueKind.True)
            Add("Light upload count", "Latest confirmed total could not be saved to disk");
        if (live.ValueKind == JsonValueKind.Object)
        {
            Add("Now", B(live, "realtime") == true ? "Speed set by Pathweft" : Num(live, "gear") is double g && g > 0 ? "Gear " + (int)g : null);
            Add("Top gear on its power now", Num(live, "max_gear") is double mg && mg > 0 ? "Gear " + (int)mg : null);
            Add("Smart start/stop", T(live, "smart_start_stop") switch { "off" => "Off", "immediate" => "At once", "delayed" => "Delayed", _ => null });
        }
        Add("Maker", T(hid, "manufacturer"));
        Add("Product name", T(hid, "product_name"));
        Add("Serial number", T(hid, "serial"));
        Add("Hardware release", T(hid, "release"));
        string[] errors = info.ValueKind == JsonValueKind.Object && info.TryGetProperty("read_errors", out var e) && e.ValueKind == JsonValueKind.Array
            ? e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToArray() : [];
        return new([.. rows], errors, info.ValueKind == JsonValueKind.Object ? HardwareClient.Time(info, "read_at") : null);
    }
}

/// THERM-24/25: the laptop fans following the cooler. State: off, following, needs_custom (the laptop is not in its Custom
/// power mode), waiting (the cooler's speed is not known yet), cooler_lost (the laptop's own table is back), unsupported or error; level is the fan table level written (1..10); other_writer is Lenovo's own toolkit running.
internal sealed record CoolerLaptopInfo(bool Supported, string State, int? Level, int? PowerMode, bool OtherWriter, string Error, bool PerChip = false, int[] Table = null)
{
    internal static CoolerLaptopInfo Parse(JsonElement l)
    {
        int? N(string name) => HardwareClient.Number(l, name) is double d ? (int)d : null;
        bool B(string name) => l.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        int[] table = l.TryGetProperty("table", out var t) && t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().Select(x => x.TryGetInt32(out int n) ? n : 0).ToArray() : null;
        return new(B("supported"), HardwareClient.Text(l, "state") ?? "off", N("level"), N("power_mode"), B("other_writer"), HardwareClient.Text(l, "error"), B("per_chip"), table);
    }

    internal static string ModeName(int? mode) => mode switch { 1 => "Quiet", 2 => "Balance", 3 => "Performance", 255 => "Custom", null => "unknown", _ => "mode " + mode };
}

/// THERM-31: the temperature sensors the service reads (CPU, the chosen graphics card) and the graphics cards it can read.
internal sealed record CoolerSensors((string Key, string Name, int Temp)[] Cpu, (string Key, string Name, int Temp)[] Gpu, (string Key, string Name)[] Gpus, string SelectedGpu)
{
    internal static CoolerSensors Parse(JsonElement s)
    {
        static (string, string, int)[] List(JsonElement s, string name) => s.TryGetProperty(name, out var l) && l.ValueKind == JsonValueKind.Array
            ? l.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object && HardwareClient.Text(x, "key") != null)
                .Select(x => (HardwareClient.Text(x, "key"), HardwareClient.Text(x, "name") ?? HardwareClient.Text(x, "key"), (int)(HardwareClient.Number(x, "temp") ?? 0))).ToArray()
            : [];
        var gpus = s.TryGetProperty("gpus", out var g) && g.ValueKind == JsonValueKind.Array
            ? g.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object && HardwareClient.Text(x, "key") != null)
                .Select(x => (HardwareClient.Text(x, "key"), HardwareClient.Text(x, "name") ?? HardwareClient.Text(x, "key"))).ToArray()
            : [];
        return new(List(s, "cpu"), List(s, "gpu"), gpus, HardwareClient.Text(s, "selected_gpu"));
    }
}

/// THERM-32: a schedule rule (weekdays 0..6, Sunday 0; start and end HH:mm) and the schedule.
internal sealed record CoolerScheduleRule(string Id, string Name, bool Enabled, int[] Weekdays, string Start, string End, string Profile);

internal sealed record CoolerScheduleInfo(bool Enabled, CoolerScheduleRule[] Rules)
{
    internal static CoolerScheduleInfo Parse(JsonElement s)
    {
        var rules = s.TryGetProperty("rules", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => new CoolerScheduleRule(
                HardwareClient.Text(x, "id"), HardwareClient.Text(x, "name") ?? "", !x.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False,
                x.TryGetProperty("weekdays", out var d) && d.ValueKind == JsonValueKind.Array ? d.EnumerateArray().Select(v => v.TryGetInt32(out int n) ? n : -1).Where(n => n is >= 0 and <= 6).ToArray() : [],
                HardwareClient.Text(x, "start") ?? "00:00", HardwareClient.Text(x, "end") ?? "23:59", HardwareClient.Text(x, "profile"))).ToArray()
            : [];
        return new(s.TryGetProperty("enabled", out var on) && on.ValueKind == JsonValueKind.True, rules);
    }

    /// The cooler_set "schedule" object.
    internal object Request() => new
    {
        enabled = Enabled,
        rules = Rules.Select(r => new { id = r.Id, name = r.Name, enabled = r.Enabled, weekdays = r.Weekdays, start = r.Start, end = r.End, profile = r.Profile }).ToArray(),
    };
}

/// THERM-32: the curves a share code would add, and the name of the curve it would make active.
internal sealed record CoolerImportPreview(CoolerCurveInfo[] Added, string Active);

/// THERM-32: Flydigi Space Station's service, the cooler's device entries and whether the compatibility setting is in force.
internal sealed record CoolerFlydigiInfo(bool Supported, bool ServiceInstalled, bool ServiceRunning, int Nodes, int Applied, int Present, bool? Effective, bool NeedsReconnect, string Error)
{
    internal static CoolerFlydigiInfo Parse(JsonElement f)
    {
        bool B(string name) => f.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        int N(string name) => (int)(HardwareClient.Number(f, name) ?? 0);
        bool? effective = f.TryGetProperty("effective", out var e) ? e.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
        return new(B("supported"), B("service_installed"), B("service_running"), N("total_nodes"), N("applied_nodes"), N("present_nodes"), effective, B("needs_reconnect"), HardwareClient.Text(f, "error"));
    }

    /// The setting's state in words.
    internal string StateText(bool on) =>
        Error != null ? Error
        : Nodes == 0 ? "The cooler has not been connected to this PC yet."
        : NeedsReconnect ? $"Set on {Applied} of {Nodes} device entries; unplug the cooler and plug it in again (or restart Windows) for it to take effect."
        : on && Effective == true ? "In force: Space Station cannot open the cooler."
        : on ? $"Set on {Applied} of {Nodes} device entries."
        : Applied > 0 ? $"Off, but {Applied} of {Nodes} device entries still carry it (THRM may have set it)."
        : "Off.";
}

/// THERM-50: controller maintenance result with per-step outcomes and refreshed device details.
internal sealed record CoolerMaintenanceStep(string Step, bool Ok, string Error);

internal sealed record CoolerMaintenanceResult(string Action, string Outcome, int Status, bool AlreadyInitialized, CoolerMaintenanceStep[] Steps, CoolerDeviceDetails Device)
{
    internal static CoolerMaintenanceResult Parse(JsonElement r)
    {
        var steps = r.TryGetProperty("steps", out var st) && st.ValueKind == JsonValueKind.Array
            ? st.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => new CoolerMaintenanceStep(
                HardwareClient.Text(x, "step") ?? "",
                x.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True,
                HardwareClient.Text(x, "error"))).ToArray()
            : [];
        var dev = r.TryGetProperty("device", out var d) && d.ValueKind == JsonValueKind.Object ? CoolerDeviceDetails.Parse(d) : null;
        return new(
            HardwareClient.Text(r, "action") ?? "",
            HardwareClient.Text(r, "outcome") ?? "",
            (int)(HardwareClient.Number(r, "status") ?? 0),
            r.TryGetProperty("already_initialized", out var ai) && ai.ValueKind == JsonValueKind.True,
            steps, dev);
    }
}

/// THERM-52: one captured HID frame in the bounded 100-frame debug history (identity bytes already masked by service).
internal sealed record CoolerDebugFrame(long Id, string Time, string Direction, string RawHex, string FrameHex, string Command, int? Length, string Checksum, string Decoded)
{
    internal static CoolerDebugFrame Parse(JsonElement f) => new(
        f.TryGetProperty("id", out var id) && id.TryGetInt64(out long n) ? n : 0,
        HardwareClient.Text(f, "time") ?? "",
        HardwareClient.Text(f, "direction") ?? "",
        HardwareClient.Text(f, "raw_hex") ?? "",
        HardwareClient.Text(f, "frame_hex") ?? "",
        HardwareClient.Text(f, "command") ?? "",
        HardwareClient.Number(f, "length") is double l ? (int)l : null,
        HardwareClient.Text(f, "checksum") ?? "",
        HardwareClient.Text(f, "decoded") ?? "");
}

internal sealed record CoolerDebugInfo(bool DebugMode, string State, string Transport, bool LinkAlive, bool SampleReady, CoolerDebugFrame[] Frames)
{
    internal static CoolerDebugInfo Parse(JsonElement r)
    {
        var d = r.TryGetProperty("details", out var det) && det.ValueKind == JsonValueKind.Object ? det : default;
        var frames = r.TryGetProperty("frames", out var fr) && fr.ValueKind == JsonValueKind.Array
            ? fr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(CoolerDebugFrame.Parse).ToArray()
            : [];
        return new(
            r.TryGetProperty("debug_mode", out var dm) && dm.ValueKind == JsonValueKind.True,
            d.ValueKind == JsonValueKind.Object ? HardwareClient.Text(d, "state") ?? "" : "",
            d.ValueKind == JsonValueKind.Object ? HardwareClient.Text(d, "transport") ?? "" : "",
            d.ValueKind == JsonValueKind.Object && d.TryGetProperty("link_alive", out var la) && la.ValueKind == JsonValueKind.True,
            d.ValueKind == JsonValueKind.Object && d.TryGetProperty("sample_ready", out var sr) && sr.ValueKind == JsonValueKind.True,
            frames);
    }
}

internal sealed record CoolerDebugSendResult(string Command, bool IsRead, string FrameHex, string RawHex, int WaitMs, CoolerDebugFrame[] Frames)
{
    internal static CoolerDebugSendResult Parse(JsonElement r)
    {
        var frames = r.TryGetProperty("frames", out var fr) && fr.ValueKind == JsonValueKind.Array
            ? fr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(CoolerDebugFrame.Parse).ToArray()
            : [];
        return new(
            HardwareClient.Text(r, "command") ?? "",
            r.TryGetProperty("is_read", out var ir) && ir.ValueKind == JsonValueKind.True,
            HardwareClient.Text(r, "frame_hex") ?? "",
            HardwareClient.Text(r, "raw_hex") ?? "",
            (int)(HardwareClient.Number(r, "wait_ms") ?? 0),
            frames);
    }
}
