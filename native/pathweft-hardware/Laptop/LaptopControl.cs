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
    private readonly string path;
    private readonly bool polled;
    private readonly Func<int[], bool> fanTable;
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
    private long nextDetect, toolsAt, sourceDue, nextTick, resumeDue, cardDue;
    private int cardTries;
    private string[] tools = [];
    private string mode, source, lastError, settlingSource;
    private readonly HashSet<string> restart = [];
    /// The preset now in the firmware: its id and the limits the firmware refused; null when none of Pathweft's is.
    private (string Id, string[] Failed)? applied;
    private IDisposable watch;

    private readonly object answerSync = new();
    private object answer;
    private long answerAt;

    /// host is null for a console instance without a fake. fanTable hands a fan table to the cooler control (THERM-24), which writes it,
    /// or keeps it for later while the laptop fans follow the cooler (false).
    public LaptopControl(string directory, ServiceLog log, ILenovoHost host, Cooler.ILaptopFirmware fans, Func<int[], bool> fanTable, bool polled)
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
        thread = new Thread(Loop) { IsBackground = true, Name = "Laptop control" };
        thread.Start();
    }

    private bool Automatic => config.KeepPreset || config.SourceRule || config.WindowsMode || config.Zones != null;

    private void Loop()
    {
        // The automatic parts need the laptop at service start; otherwise it is first looked at when somebody asks.
        if (Automatic) Guard("starting", () => { Detect(); Tick(start: true); });
        while (!stopped)
        {
            try
            {
                int wait = !Automatic && cardDue == 0 ? Timeout.Infinite : polled ? 100 : 1000;
                if (work.TryTake(out var action, wait)) action();
                if (stopped) break;
                if (Automatic || cardDue != 0) Guard("the laptop's automatic settings", () => Tick(start: false));
            }
            catch (InvalidOperationException) when (work.IsAddingCompleted) { break; }
        }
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
        if (!Automatic) return;
        Detect();
        if (has == null) return;
        if (watch == null && !polled && (config.KeepPreset || config.WindowsMode) && Stopwatch.GetTimestamp() >= nextWatch)
        {
            nextWatch = After(DetectRetry); // when Windows does not register the event, the 30 s check below still sees the change
            watch = io.Do("the power mode event", h => h.WatchMode(() => { if (!stopped) TryAdd(() => Guard("the power mode", ModeEvent)); }));
        }
        if (Due(ref resumeDue)) Resumed();
        bool settled = Due(ref sourceDue);
        if (start || settled || polled || SourceChanged()) CheckSource(start || settled);
        if (start && keyboard.Kind == "zones" && config.Zones != null && Holder() == null) keyboard.Send(config.Zones);
        if (start || polled || Due(ref modeCheck)) { modeCheck = After(TimeSpan.FromSeconds(30)); ModeEvent(); }
        else if (modeCheck == 0) modeCheck = After(TimeSpan.FromSeconds(30));
    }
    private long modeCheck, nextWatch;

    private bool lastAc = true;
    private bool SourceChanged()
    {
        bool ac = host.SystemPower().Ac;
        bool changed = ac != lastAc;
        lastAc = ac;
        return changed;
    }

    /// adapter, low_wattage (an adapter that cannot run the laptop at full power) or battery (Power.IsPowerAdapterConnectedAsync).
    private string Source()
    {
        if (!io.Do("the power state", h => h.SystemPower()).Ac) return "battery";
        bool Good(string method) { try { return io.ZoneGet(method) == 1; } catch (Exception ex) when (LenovoIo.Failed(ex) && ex is not TimeoutException) { return true; } }
        return Good("IsACFitForOC") && Good("GetPowerChargeMode") ? "adapter" : "low_wattage";
    }

    /// LN-04: acts once per change, after the same source was seen twice a second apart (a plug that is still settling reports
    /// low wattage first).
    private void CheckSource(bool settled)
    {
        string now = Source();
        source = now;
        if (now == config.LastSource) { settlingSource = null; return; }
        if (!settled && settlingSource == now) return; // waiting for the second look
        if (settlingSource != now)
        {
            settlingSource = now;
            sourceDue = After(polled ? TimeSpan.FromMilliseconds(200) : SourceSettle);
            return;
        }
        settlingSource = null;
        config.LastSource = now;
        Save();
        string wanted = !config.SourceRule ? null : now switch { "adapter" => config.AdapterMode, "battery" => config.BatteryMode, _ => null };
        if (wanted == null) return;
        if (Holder() is string holder) { Failed("", new LaptopException($"The mode for the power source was not set: {holder} is running.")); return; }
        if (!has.Modes.Contains(wanted) || ModeNow() == wanted) return;
        SetMode(wanted, now == "battery" ? "on battery" : "on the power adapter");
    }

    /// A mode change seen by the event, the check or after Pathweft's own change.
    private void ModeEvent()
    {
        string before = mode, now = ReadMode();
        if (now == before) return;
        mode = now;
        if (before != null) log.Write($"Laptop: the power mode is now {now ?? "unknown"}.");
        Entered(before, now);
    }

    private string ReadMode() => LenovoCapabilities.ModeId(io.ZoneGet("GetSmartFanMode"));

    /// The mode now. A change first seen here is handled like any other, so nothing that follows a change is skipped.
    private string ModeNow() { ModeEvent(); return mode; }

    /// What follows a mode change: the preset in Custom mode, the new mode's own limits on the older interface, Windows' power mode.
    private void Entered(string before, string now)
    {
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
        }
        return tools.FirstOrDefault();
    }

    // --- changes ---

    private void SetMode(string wanted, string why)
    {
        if (!has.Modes.Contains(wanted)) throw new LaptopException("This laptop has no such power mode.");
        if (wanted is "performance" or "extreme" or "custom" && !config.AllowOnBattery && !io.Do("the power state", h => h.SystemPower()).Ac)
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
        log.Write($"Laptop: power mode set to {wanted} ({why}).");
        lastError = null;
        Entered(before, now);
    }

    /// LN-03: writes the preset; the laptop is in Custom mode.
    private void Apply(LaptopPreset preset)
    {
        applied = ("", []); // from here on something of ours may be in the firmware
        List<string> failed;
        try { failed = limits.Apply(preset.Values, () => ReadMode() != "custom"); }
        catch (LaptopException) { ModeEvent(); throw; } // left Custom: the new mode's own limits go back
        void Step(string name, Action action)
        {
            try { action(); }
            catch (Exception ex) when (LenovoIo.Failed(ex) || ex is Cooler.CoolerException or RequestException) { failed.Add(name); log.Write($"Laptop: {name} failed: {ex.Message}"); }
        }
        if (limits.FullSpeed() is bool full && full != preset.FullSpeed) Step("full_speed", () => limits.FullSpeed(preset.FullSpeed));
        bool live = true;
        if (!preset.FullSpeed && preset.FanTable != null && fanRows.Length > 0) Step("fan_table", () => live = fanTable(preset.FanTable));
        if (ReadMode() != "custom") { ModeEvent(); throw new LaptopException("The laptop left Custom mode while the preset was being applied."); }
        applied = (preset.Id, [.. failed]);
        lastError = failed.Count > 0 ? "The laptop refused part of the preset." : null;
        log.Write("Laptop: the preset was applied" + (failed.Count > 0 ? ", without " + string.Join(", ", failed) : "") + (live ? "." : "; its fan table waits while the fans follow the cooler."));
    }

    /// The discrete card is told 5 s after its mode changed, and up to five times while it is still there although it should be off
    /// (AbstractDGPUNotify.cs, HybridModeFeature.EnsureDGPUEjectedIfNeededAsync).
    private void CardChanged()
    {
        cardTries = 0;
        cardDue = After(polled ? TimeSpan.FromMilliseconds(200) : TimeSpan.FromSeconds(5));
    }

    private void SettleCard()
    {
        if (LenovoFeatures.Card(io) is not { } card) return;
        bool present = io.Do("the graphics cards", h => h.DiscretePresent(card.Vendor, card.Device));
        io.ZoneSet("NotifyDGPUStatus", present ? 1 : 0, "Status");
        int wanted = io.ZoneGet("GetIGPUModeStatus");
        bool off = wanted == 1 || wanted == 2 && !io.Do("the power state", h => h.SystemPower()).Ac;
        if (present && off && ++cardTries < 5) cardDue = After(polled ? TimeSpan.FromMilliseconds(200) : TimeSpan.FromSeconds(5));
    }

    private void Save()
    {
        try { config.Save(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Failed("saving the laptop settings", ex); }
    }

    // --- the service's power events ---

    private void TryAdd(Action action)
    {
        try { work.Add(action); } catch (InvalidOperationException) { } // stopping
    }

    public void PowerChanged() { if (thread != null) TryAdd(() => { if (Automatic) sourceDue = After(SourceSettle); }); }
    public void Resume() { if (thread != null) TryAdd(() =>
    {
        // The firmware can come back with its own values, so no preset counts as being in it until it is written again.
        if (applied is { } a) applied = ("", a.Failed);
        if (Automatic) resumeDue = After(polled ? TimeSpan.Zero : TimeSpan.FromSeconds(3));
    }); }

    /// After sleep the preset and the four-zone keyboard are written again.
    private void Resumed()
    {
        keyboard?.Forget();
        if (Holder() != null) return;
        if (keyboard?.Kind == "zones" && config.Zones != null) keyboard.Send(config.Zones);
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
