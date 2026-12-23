// LN-01..LN-06, LN-11 (docs/LENOVO.md): the laptop's controls. One thread owns the firmware: requests from the pipe, the firmware's
// power mode event, the power source and resume all become work on it, one after another. Behaviour after Lenovo Legion Toolkit
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b): Features/PowerModeFeature.cs,
// Listeners/PowerModeListener.cs, Controllers/WindowsPowerModeController.cs, System/Power.cs.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace Pathweft.Hardware.Laptop;

internal sealed partial class LaptopControl : IDisposable
{
    private static readonly TimeSpan ToolCheck = TimeSpan.FromSeconds(10), SourceSettle = TimeSpan.FromSeconds(1), DetectRetry = TimeSpan.FromSeconds(30);
    private readonly ILenovoHost host;
    private readonly LenovoIo io;
    private readonly ServiceLog log;
    private readonly SpecialKeys specialKeys;
    private readonly string path;
    private readonly bool polled;
    private readonly Func<int[], int[], bool> fanTable;
    private readonly Cooler.ILaptopFirmware fans;
    private readonly BlockingCollection<Action> work = new();
    private readonly Thread thread;
    private volatile bool stopped;

    // Owned by the control thread.
    private LaptopConfig config;
    private LenovoCapabilities has;
    private List<LaptopFeature> features = [];
    private LenovoLimits limits;
    private LenovoKeyboard keyboard;
    private Cooler.LaptopFan[] fanRows = [];
    private bool detected;
    private long nextDetect, toolsAt, sourceDue, nextTick, resumeDue, cardDue, fnHoldDue;
    private int cardTries;
    private GraphicsNotify graphicsNotify;
    private AiMode aiMode;
    private string[] tools = [];
    private bool hadHolder, fnHeld;
    private int fnReleaseTries;
    private string mode, source, lastError, settlingSource, deferredSource;
    private readonly HashSet<string> restart = [];
    /// The preset now in the firmware: its id, limits refused/different, and limits that could not be verified or wait; null when none of Pathweft's is.
    private (string Id, string[] Failed, string[] Unverified)? applied;
    private IDisposable watch;

    private readonly object answerSync = new();
    private object answer;
    private long answerAt;

    /// host is null for a console instance without a fake. fanTable hands a fan table to the cooler control (THERM-24), which writes it,
    /// or keeps it for later while the laptop fans follow the cooler (false).
    public LaptopControl(string directory, ServiceLog log, ILenovoHost host, Cooler.ILaptopFirmware fans, Func<int[], int[], bool> fanTable, bool polled)
    {
        this.host = host;
        this.log = log;
        this.fans = fans;
        this.fanTable = fanTable;
        this.polled = polled;
        path = Path.Combine(directory, "laptop.json");
        config = LaptopConfig.Load(path, log);
        if (host == null) return;
        io = new(host);
        specialKeys = new(host);
        thread = new Thread(Loop) { IsBackground = true, Name = "Laptop control" };
        thread.Start();
    }

    private bool Automatic => config.KeepPreset || config.SourceRule || config.WindowsMode || config.ZonePresets != null;
    private bool HasHold => fnHoldDue != 0 || fnHeld;

    private void Loop()
    {
        // The automatic parts need the laptop at service start; otherwise it is first looked at when somebody asks.
        if (Automatic) Guard("starting", () => { Detect(); Tick(start: true); });
        // LN-13: the service was ended while a key was held.
        if (File.Exists(HeldMark)) Guard("turning Fn lock back on", () => { Detect(); fnHeld = true; ReleaseFnHold(); });
        while (!stopped)
        {
            try
            {
                int wait = !Automatic && cardDue == 0 && !HasHold && aiMode?.Active != true ? Timeout.Infinite : polled || HasHold ? 100 : 1000;
                if (work.TryTake(out var action, wait)) Guard("a queued change", action);
                if (stopped) break;
                if (HasHold && Due(ref fnHoldDue)) Guard("releasing Fn hold", ReleaseFnHold);
                if (Automatic || cardDue != 0 || aiMode?.Active == true) Guard("the laptop's automatic settings", () => Tick(start: false));
            }
            catch (InvalidOperationException) when (work.IsAddingCompleted) { break; }
        }
        if (fnHeld) Guard("releasing Fn hold", ReleaseFnHold);
        if (aiMode != null) Guard("stopping AI mode", () => aiMode.Stop());
        StopScreenIfRunning();
        specialKeys?.Dispose();
        watch?.Dispose();
        keyboard?.Dispose();
        host.Dispose();
    }

    private void Guard(string what, Action action)
    {
        // Everything: an exception left here would end the thread and with it the service.
        try { action(); }
        catch (Exception ex) { Failed(what, ex); }
    }

    private void Failed(string what, Exception ex)
    {
        string message = ex is LaptopException ? ex.Message : $"{what} failed: {ex.Message}";
        if (message != lastError) log.Write("Laptop: " + message);
        lastError = message;
    }

    private static bool Due(ref long at)
    {
        if (at == 0 || Stopwatch.GetTimestamp() < at) return false;
        at = 0;
        return true;
    }
    private static long After(TimeSpan time) => Stopwatch.GetTimestamp() + (long)(time.TotalSeconds * Stopwatch.Frequency);

    // KEY-03 (docs/TOOLKIT.md): microphone/speaker key LED via LENOVO_UTILITY_DATA.SetFeature(featuretype)
    // for ThinkBook, IdeaPad (excluding IdeaPad Gaming; including XiaoXin), Motorola (including Motobook), and YOGA
    // (donor: Lib/Utils/SpecialKeyLedHelper.cs, Lib/Utils/Compatibility.cs).
    private static bool SupportsKeyLight(LenovoMachine m)
    {
        if (m.Has("IdeaPad Gaming")) return false;
        return m.Has("ThinkBook") || m.Has("IdeaPad") || m.Has("XiaoXin") || m.Has("Motorola") || m.Has("Motobook") || m.Has("YOGA");
    }

    private object SetKeyLight(string key, bool on)
    {
        if (key is not ("microphone" or "speakers")) throw new RequestException("unknown key");
        var machine = io.Do("machine info", h => h.Machine());
        if (!SupportsKeyLight(machine)) return new { ok = true, supported = false };
        int featureType = key == "microphone" ? (on ? 1 : 2) : (on ? 4 : 5);
        try
        {
            io.Do("key light", h => { h.Call("LENOVO_UTILITY_DATA", "SetFeature", null, ("featuretype", (uint)featureType)); return true; });
            return new { ok = true, supported = true };
        }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { return new { ok = true, supported = false }; }
    }

    /// LN-01: once per service run, tried again later when the firmware did not answer in time.
    private void Detect()
    {
        if (detected || Stopwatch.GetTimestamp() < nextDetect) return;
        nextDetect = After(polled ? TimeSpan.FromSeconds(1) : DetectRetry);
        has = LenovoCapabilities.Find(io);
        if (has != null)
        {
            features = LenovoFeatures.Find(io, has, io.Do("the power state", h => h.SystemPower()).Battery, m => log.Write("Laptop: " + m), CardChanged);
            limits = new(io, has);
            keyboard = new(io, has);
            if (has.Preset != null)
                try { fanRows = io.Do("the fan tables", _ => fans?.Supported == true ? fans.Fans() : []); }
                catch (Exception ex) when (LenovoIo.Failed(ex)) { log.Write("Laptop: reading the fan tables failed: " + ex.Message); }
            config.Normalize(LenovoLimits.PlatformFanMinimum(has));
            aiMode ??= new AiMode(io);
            Guard("Balance with games", () => aiMode.Start(config.AiMode));
            log.Write($"Laptop: found {has.Modes.Length} power modes, {features.Count} switches" + (has.Preset != null ? ", Custom presets" : "") + (keyboard.Kind != null ? ", a keyboard backlight" : "") + ".");
        }
        detected = true;
    }

    // --- the automatic parts ---

    private void Tick(bool start)
    {
        if (!start && Stopwatch.GetTimestamp() < nextTick) return;
        // The firmware's event reports a mode change at once; the check every 30 s is the safety net.
        nextTick = After(polled ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(1));
        if (Due(ref cardDue)) SettleCard();
        // MODE-01: also without the other automatic settings a mode or power change, and a helper that is gone, end the game's sub-mode.
        if (aiMode is { Active: true } && (polled || aiMode.LeaseEnded || Stopwatch.GetTimestamp() >= aiCheck))
        {
            aiCheck = After(TimeSpan.FromSeconds(5));
            Guard("Balance with games", () => aiMode.Reconcile(ReadMode(), Source()));
        }
        if (!Automatic) return;
        Detect();
        if (has == null) return;
        if (watch == null && !polled && (config.KeepPreset || config.WindowsMode) && Stopwatch.GetTimestamp() >= nextWatch)
        {
            nextWatch = After(DetectRetry); // when Windows does not register the event, the 30 s check below still sees the change
            watch = io.Do("the power mode event", h => h.WatchMode(() => { if (!stopped) TryAdd(() => Guard("the power mode", ModeEvent)); }));
        }
        if (Due(ref resumeDue)) Resumed();
        CheckHolder();
        bool settled = Due(ref sourceDue);
        if (start || settled || polled || SourceChanged()) CheckSource(start || settled);
        if (start && keyboard.Kind == "zones" && config.ZonePresets != null && Holder() == null) keyboard.Send(config.ZonePresets.ToSend());
        if (start || polled || Due(ref modeCheck)) { modeCheck = After(TimeSpan.FromSeconds(30)); ModeEvent(); }
        else if (modeCheck == 0) modeCheck = After(TimeSpan.FromSeconds(30));
    }
    private long modeCheck, nextWatch, aiCheck;

    private PowerLine lastLine = PowerLine.Unknown;
    private bool SourceChanged()
    {
        var line = host.SystemPower().Line;
        if (line == PowerLine.Unknown) return false;
        bool changed = lastLine != PowerLine.Unknown && line != lastLine;
        lastLine = line;
        return changed;
    }

    /// adapter, low_wattage, battery or unknown (PC-14).
    private string Source()
    {
        var line = io.Do("the power state", h => h.SystemPower()).Line;
        if (line == PowerLine.Unknown) return "unknown";
        if (line == PowerLine.Battery) return "battery";
        bool Good(string method) { try { return io.ZoneGet(method) == 1; } catch (Exception ex) when (LenovoIo.Failed(ex) && ex is not TimeoutException) { return true; } }
        return Good("IsACFitForOC") && Good("GetPowerChargeMode") ? "adapter" : "low_wattage";
    }

    /// LN-04: acts once per change, after the same source was seen twice a second apart (a plug that is still settling reports
    /// low wattage first). PC-14: unknown changes no remembered state and fires nothing.
    private void CheckSource(bool settled)
    {
        string now = Source();
        source = now;
        if (now == "unknown") { settlingSource = null; return; }
        if (now == config.LastSource) { settlingSource = null; return; }
        if (!settled && settlingSource == now) return; // waiting for the second look
        if (settlingSource != now)
        {
            settlingSource = now;
            sourceDue = After(polled ? TimeSpan.FromMilliseconds(200) : SourceSettle);
            return;
        }
        settlingSource = null;
        var next = config.Clone();
        next.LastSource = now;
        if (!TryCommit(next)) return;
        string wanted = !config.SourceRule ? null : now switch { "adapter" => config.AdapterMode, "battery" => config.BatteryMode, _ => null };
        if (wanted == null) return;
        if (Holder() is string holder) { deferredSource = now; Failed("", new LaptopException($"The mode for the power source was not set: {holder} is running.")); return; }
        deferredSource = null;
        if (!has.Modes.Contains(wanted) || ModeNow() == wanted) return;
        SetMode(wanted, now == "battery" ? "on battery" : "on the power adapter");
    }

    /// A mode change seen by the event, the check or after Pathweft's own change.
    private void ModeEvent()
    {
        string before = mode, now = ReadMode();
        if (now == before) return;
        mode = now;
        if (before != null) { deferredSource = null; log.Write($"Laptop: the power mode is now {now ?? "unknown"}."); }
        Entered(before, now);
    }

    private string ReadMode() => LenovoCapabilities.ModeId(io.ZoneGet("GetSmartFanMode"));

    /// The mode now. A change first seen here is handled like any other, so nothing that follows a change is skipped.
    private string ModeNow() { ModeEvent(); return mode; }

    /// What follows a mode change: the preset in Custom mode, the new mode's own limits on the older interface, Windows' power mode.
    private void Entered(string before, string now)
    {
        if (aiMode is { Active: true }) Guard("Balance with games", () => aiMode.Reconcile(now, Source()));
        slowAt = 0; // the limits and switches can differ in the new mode
        if (now != "custom")
        {
            bool ours = applied != null;
            applied = null;
            if (ours && now != null) limits.Restore(LenovoCapabilities.ModeRaw(now));
        }
        else if (config.KeepPreset && before != now && has.Preset != null && config.ActivePreset is { } preset)
        {
            if (Holder() is string holder) Failed("", new LaptopException($"The preset waits: {holder} is running and writes its own."));
            else Apply(preset);
        }
        if (config.WindowsMode && now != null && Holder() == null) SetWindows(now);
    }

    private static readonly Dictionary<string, Guid> Overlays = new()
    {
        ["efficiency"] = Guid.Parse("961cc777-2547-4f9d-8174-7d86181b8a7a"), ["balanced"] = Guid.Empty, ["performance"] = Guid.Parse("ded574b5-45a0-4f42-8737-46345c09c238"),
    };

    private void SetWindows(string forMode)
    {
        if (io.Do("the power state", h => h.SystemPower()).Saver) return; // battery saver owns Windows' power mode
        var overlay = Overlays[config.Windows[forMode]];
        io.Do("Windows' power mode", h => { h.SetWindowsMode(overlay, overlay, overlay); return true; });
        log.Write("Laptop: Windows' power mode set to " + config.Windows[forMode] + ".");
    }

    /// The other tool that writes the same settings on the same events, or null (LN-08).
    private string Holder()
    {
        if (toolsAt == 0 || polled || Stopwatch.GetElapsedTime(toolsAt) >= ToolCheck)
        {
            tools = host.Tools();
            toolsAt = Stopwatch.GetTimestamp();
            if (tools.Length > 0) hadHolder = true;
        }
        return tools.FirstOrDefault();
    }

    /// LN-03/04/08 (#262): once per closing of Legion Toolkit or Vantage, re-evaluates enabled automatic policy.
    private void CheckHolder()
    {
        if (Holder() != null || !hadHolder) return;
        hadHolder = false;
        string pendingSource = deferredSource;
        deferredSource = null;
        if (pendingSource != null && config.SourceRule && Source() == pendingSource)
        {
            string wanted = pendingSource switch { "adapter" => config.AdapterMode, "battery" => config.BatteryMode, _ => null };
            if (wanted != null && has.Modes.Contains(wanted) && ModeNow() != wanted)
                SetMode(wanted, pendingSource == "battery" ? "on battery" : "on the power adapter");
        }
        if (config.KeepPreset && has.Preset != null && ModeNow() == "custom" && config.ActivePreset is { } preset && applied?.Id != preset.Id)
            Apply(preset);
        if (config.WindowsMode && mode != null) SetWindows(mode);
    }

    // --- changes ---

    private void SetMode(string wanted, string why)
    {
        if (!has.Modes.Contains(wanted)) throw new LaptopException("This laptop has no such power mode.");
        if (wanted is "performance" or "extreme" or "custom" && !config.AllowOnBattery && io.Do("the power state", h => h.SystemPower()).Line != PowerLine.Mains)
            throw new LaptopException("This mode needs the power adapter. Allow on battery turns it on anyway.");
        string before = ModeNow();
        // Firmware that ignores these two changes made directly (PowerModeFeature.SetStateAsync).
        string through = before == "quiet" && wanted == "performance" && has.Machine.BiosIs("J2CN") ? "balance"
            : before == "custom" && wanted != "custom" && has.Machine.BiosIs("K1CN") ? wanted switch { "quiet" => "performance", "balance" => "quiet", "performance" => "balance", _ => null }
            : null;
        if (through != null)
        {
            io.ZoneSet("SetSmartFanMode", LenovoCapabilities.ModeRaw(through));
            Thread.Sleep(polled ? 10 : 500);
        }
        io.ZoneSet("SetSmartFanMode", LenovoCapabilities.ModeRaw(wanted));
        Thread.Sleep(polled ? 10 : 100);
        string now = ReadMode();
        for (int i = 0; i < 5 && now != wanted; i++) { Thread.Sleep(polled ? 10 : 100); now = ReadMode(); }
        // Refused, perhaps halfway through the detour: what follows the mode it is in now still happens.
        if (now != wanted) { ModeEvent(); throw new LaptopException($"The laptop stayed in {now ?? "its mode"}."); }
        mode = now;
        deferredSource = null;
        log.Write($"Laptop: power mode set to {wanted} ({why}).");
        lastError = null;
        Entered(before, now);
    }

    /// LN-03: writes the preset; the laptop is in Custom mode.
    private void Apply(LaptopPreset preset)
    {
        applied = ("", [], []); // from here on something of ours may be in the firmware
        List<string> failed;
        var unverified = new List<string>();
        try { failed = limits.Apply(preset.Values, () => ReadMode() != "custom"); }
        catch (LaptopException) { ModeEvent(); throw; } // left Custom: the new mode's own limits go back
        void Step(string name, Action action)
        {
            try { action(); }
            catch (Exception ex) when (LenovoIo.Failed(ex) || ex is Cooler.CoolerException or RequestException) { failed.Add(name); log.Write($"Laptop: {name} failed: {ex.Message}"); }
        }
        bool? fullBefore = limits.FullSpeed();
        if (fullBefore is bool full)
        {
            if (full != preset.FullSpeed) Step("full_speed", () => limits.FullSpeed(preset.FullSpeed));
            if (!failed.Contains("full_speed"))
            {
                bool? fullAfter = limits.FullSpeed();
                if (fullAfter == null) unverified.Add("full_speed");
                else if (fullAfter != preset.FullSpeed) failed.Add("full_speed");
            }
        }
        else if (preset.FullSpeed) unverified.Add("full_speed");
        bool live = true;
        if (!preset.FullSpeed && preset.FanTable != null && fanRows.Length > 0)
        {
            Step("fan_table", () => live = fanTable(preset.FanTable, LenovoLimits.PlatformFanMinimum(has)));
            if (!failed.Contains("fan_table"))
            {
                if (!live) unverified.Add("fan_table");
                else
                {
                    int[] actualTable = null;
                    try { actualTable = io.Do("the fan table", _ => fans.Table()); }
                    catch (Exception ex) when (LenovoIo.Failed(ex)) { }
                    if (actualTable == null) unverified.Add("fan_table");
                    else if (!actualTable.SequenceEqual(preset.FanTable)) failed.Add("fan_table");
                }
            }
        }
        if (ReadMode() != "custom") { ModeEvent(); throw new LaptopException("The laptop left Custom mode while the preset was being applied."); }
        limits.Verify(preset.Values, failed, unverified);
        applied = (preset.Id, [.. failed.Distinct()], [.. unverified.Distinct()]);
        lastError = applied.Value.Failed.Length > 0 ? "The laptop refused part of the preset." : null;
        log.Write("Laptop: the preset was applied" + (applied.Value.Failed.Length > 0 ? ", without " + string.Join(", ", applied.Value.Failed) : "") + (live ? "." : "; its fan table waits while the fans follow the cooler."));
    }

    /// The discrete card is told 5 s after its mode changed, and up to five times while it is still there although it should be off
    /// (AbstractDGPUNotify.cs, HybridModeFeature.EnsureDGPUEjectedIfNeededAsync).
    private void CardChanged()
    {
        cardTries = 0;
        graphicsNotify ??= new GraphicsNotify(io);
        graphicsNotify.Reset();
        cardDue = After(polled ? TimeSpan.FromMilliseconds(200) : TimeSpan.FromSeconds(5));
    }

    private void SettleCard()
    {
        graphicsNotify ??= new GraphicsNotify(io);
        graphicsNotify.Step(++cardTries, out bool retry);
        if (retry) cardDue = After(polled ? TimeSpan.FromMilliseconds(200) : TimeSpan.FromSeconds(5));
    }

    private object HandleAiMode(bool? on, string game, bool hasGame)
    {
        Detect();
        if (has == null) return new { ok = false, state = "unsupported" };
        aiMode ??= new AiMode(io);
        if (on.HasValue && on.Value != config.AiMode)
        {
            var next = config.Clone();
            next.AiMode = on.Value;
            Commit(next);
        }
        var power = Power();
        var (ok, subMode, state) = aiMode.Apply(on ?? config.AiMode, game, ReadMode(), power.Source, updateGame: hasGame);
        return new { ok, supported = aiMode.IsSupported(), on = aiMode.Enabled, sub_mode = subMode, state };
    }

    /// LN-13: temporarily releases Fn lock while a chosen modifier key is held; restores it on release or 3 s after the last renewal.
    private void HandleFnHold(bool down)
    {
        Detect();
        if (has == null) return;
        var fnLock = features.FirstOrDefault(f => f.Id == "fn_lock");
        if (fnLock == null) return;
        if (!down) { ReleaseFnHold(); return; }
        if (Holder() != null && !fnHeld) return;
        fnHoldDue = After(polled ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(3));
        if (fnHeld) return;
        try
        {
            if (fnLock.Get() != "on") return;
            // Before the write: one that times out may have worked, and the release then puts it back.
            fnHeld = true;
            fnReleaseTries = 0;
            try { File.WriteAllText(HeldMark, ""); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            fnLock.Set("off");
        }
        catch (Exception ex) when (LenovoIo.Failed(ex)) { }
    }

    /// There while Pathweft holds Fn lock off.
    private string HeldMark => path + ".fn-held";

    private void ReleaseFnHold()
    {
        fnHoldDue = 0;
        if (!fnHeld) return;
        fnHeld = false;
        // Also while the toolkit runs by now: it was Pathweft that turned it off.
        var fnLock = features.FirstOrDefault(f => f.Id == "fn_lock");
        try { fnLock?.Set("on"); }
        catch (Exception ex) when (LenovoIo.Failed(ex))
        {
            if (++fnReleaseTries >= 5) { Failed("turning Fn lock back on", ex); return; }
            fnHeld = true;
            fnHoldDue = After(TimeSpan.FromSeconds(1));
            return;
        }
        try { File.Delete(HeldMark); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private bool TryCommit(LaptopConfig next)
    {
        try { next.Save(path); config = next; return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Failed("saving the laptop settings", ex); return false; }
    }

    private void Commit(LaptopConfig next, string sideEffect = null)
    {
        try { next.Save(path); config = next; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Failed("saving the laptop settings", ex);
            string msg = sideEffect != null
                ? $"{sideEffect}, but the laptop settings could not be written: {ex.Message}."
                : $"The laptop settings could not be written: {ex.Message}. Nothing was changed.";
            throw new LaptopSaveException(msg);
        }
    }

    // --- the service's power events ---

    private void TryAdd(Action action)
    {
        try { work.Add(action); } catch (InvalidOperationException) { } // stopping
    }

    public void PowerChanged() { if (thread != null) TryAdd(() => { aiCheck = 0; if (Automatic) sourceDue = After(SourceSettle); }); }
    public void Suspend() { if (thread != null) TryAdd(() => StopScreenIfRunning()); }
    public void Resume() { if (thread != null) TryAdd(() =>
    {
        // The firmware can come back with its own values, so no preset counts as being in it until it is written again.
        if (applied is { } a) applied = ("", a.Failed, a.Unverified);
        if (Automatic) resumeDue = After(polled ? TimeSpan.Zero : TimeSpan.FromSeconds(3));
    }); }

    /// After sleep the preset and the four-zone keyboard are written again.
    private void Resumed()
    {
        keyboard?.Forget();
        if (Holder() != null) return;
        if (keyboard?.Kind == "zones" && config.ZonePresets != null) keyboard.Send(config.ZonePresets.ToSend());
        if (config.KeepPreset && has.Preset != null && ModeNow() == "custom" && config.ActivePreset is { } preset && applied?.Id != preset.Id) Apply(preset);
        sourceDue = After(TimeSpan.Zero);
    }

    public void Dispose()
    {
        stopped = true;
        work.CompleteAdding();
        thread?.Join(TimeSpan.FromSeconds(6));
    }
}
