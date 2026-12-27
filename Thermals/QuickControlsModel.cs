// QUICK-01 (docs/SPECIFICATION.md, issue 181): tile model, persistence and capability-driven state for the
// Windows 11-style quick controls panel.
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace FileExplorer.Thermals;

/// Fixed: shown as it is, and not to be chosen now.
internal sealed record QuickControlChoice(string Id, string Label, bool Selected, Func<CancellationToken, Task> ApplyAsync, bool Fixed = false);

internal sealed record QuickControlTile(
    string Id,
    string Glyph,
    string Label,
    string Subtitle,
    bool Available,
    bool Active,
    bool Unavailable,
    string UnavailableReason,
    Func<CancellationToken, Task> ToggleAsync,
    QuickControlChoice[] Choices = null,
    QuickControlLevel[] Levels = null,
    QuickControlTime Time = null,
    object Source = null, // the program its commands go to
    string Page = null, // the page of the main window with all of it
    string Says = null) // beside the name while its choices are open: what they change step by step
{
    internal bool HasChevron => Choices is { Length: > 0 };
}

internal sealed record QuickControlsLayout(string[] Order, HashSet<string> Hidden, bool HotkeyEnabled, string Hotkey);

/// Persists quick controls tile order, hidden tiles and optional global hotkey in thermals.txt (isolated by Settings.Dir).
internal static class QuickControlsConfig
{
    internal const string OrderKey = "quicktiles";
    internal const string HiddenKey = "quickhidden";
    internal const string HotkeyOnKey = "quickhotkeyon";
    internal const string HotkeyKey = "quickhotkey";
    internal const string HotkeyDefault = "Ctrl+Alt+Shift+Q";

    internal static readonly string[] DefaultOrder =
    [
        "cooler.auto", "cooler.mode", "cooler.smart", "cooler.lights", "cooler.rtss", "cooler.laptop",
        "pathweft.readout", "pathweft.alerts", "pathweft.controld", "pathweft.protect",
        "laptop.mode", "laptop.preset", "laptop.charging", "laptop.graphics", "laptop.overdrive", "laptop.keyboard", "laptop.fn_lock", "laptop.win_key", "laptop.touchpad",
        "sound.microphone", "sound.speakers",
        "display.rate", "display.off",
        "ambient.lights", "ambient.screen", "ambient.awake",
    ];

    internal static QuickControlsLayout Read()
    {
        var map = ReadMap();
        string[] order = map.TryGetValue(OrderKey, out var o)
            ? o.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : DefaultOrder;
        if (order.Length == 0) order = DefaultOrder;
        var hidden = map.TryGetValue(HiddenKey, out var h)
            ? new HashSet<string>(h.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hotkeyOn = map.TryGetValue(HotkeyOnKey, out var on) && on == "1";
        string hotkey = map.TryGetValue(HotkeyKey, out var hk) && CoolerHotkeys.Parse(hk) != null ? hk : HotkeyDefault;
        return new(order, hidden, hotkeyOn, hotkey);
    }

    internal static void SaveLayout(IEnumerable<string> order, IEnumerable<string> hidden)
    {
        string orderVal = string.Join(",", order.Distinct(StringComparer.OrdinalIgnoreCase));
        string hiddenVal = string.Join(",", hidden.Distinct(StringComparer.OrdinalIgnoreCase));
        ThermalsSettings.Set((OrderKey, string.IsNullOrEmpty(orderVal) ? null : orderVal),
            (HiddenKey, string.IsNullOrEmpty(hiddenVal) ? null : hiddenVal));
    }

    static Dictionary<string, string> ReadMap()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string[] lines;
        try { lines = File.ReadAllLines(ThermalsSettings.FilePath); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException) { return values; }
        foreach (var line in lines)
            if (!line.StartsWith('#') && line.IndexOf('=') is int at and > 0)
                values[line[..at].Trim()] = line[(at + 1)..].Trim();
        return values;
    }
}

internal sealed record QuickControlsSnapshot(
    CoolerInfo Cooler,
    ThermalsSettings.Values Thermals,
    bool ControlDAvailable,
    bool ControlDOn,
    bool ProtectAvailable,
    bool ProtectOn,
    HardwareReading Reading,
    int? BatteryPercent,
    bool BatteryCharging,
    LaptopInfo Laptop = null,
    bool RtssNotRunning = false,
    string RtssStatusText = null,
    bool HasMicrophone = false,
    bool MicrophoneMuted = false,
    bool HasSpeakers = false,
    bool SpeakersMuted = false,
    Ambient.AmbientState Ambient = null,
    bool AmbientSilent = false,
    bool AmbientEnded = false);

/// Builds the capability-filtered tile list and executes every tile action through Pathweft's existing paths.
internal sealed partial class QuickControlsController
{
    // Verification hooks: never touch real services, hardware or hotkeys during checks.
    internal Func<CancellationToken, Task<CoolerInfo>> CoolerStatusAsync { get; set; }
    internal Func<object, CancellationToken, Task<CoolerAnswer>> CoolerSetAsync { get; set; }
    internal Func<CancellationToken, Task<bool?>> ProtectStatusAsync { get; set; }
    internal Func<bool, CancellationToken, Task<bool>> ProtectEnableAsync { get; set; }
    internal Func<HardwareReading> ReadingProvider { get; set; }
    internal Func<(int? Percent, bool Charging)> BatteryProvider { get; set; }
    internal Func<bool?> ControlDHasTokenProvider { get; set; }
    internal Action<bool> ControlDSetAction { get; set; }

    internal QuickControlsSnapshot Current { get; private set; }
    internal string LastError { get; private set; }

    private bool? protect;
    private long? protectReadAt;

    private async Task RefreshProtectAsync(CancellationToken cancel)
    {
        if (protectReadAt is long last && Environment.TickCount64 - last < 30_000) return;
        protectReadAt = Environment.TickCount64;
        protect = null;
        try
        {
            if (ProtectStatusAsync != null) protect = await ProtectStatusAsync(cancel);
            else if (await NetworkClient.Shared.RequestAsync("protect_list", null, cancel) is { } r)
                protect = !r.TryGetProperty("on", out var on) || on.ValueKind != JsonValueKind.False;
        }
        // A failed read is retried after 5 s instead of being kept for 30 s (audit nit N15).
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException or TimeoutException or JsonException) { protectReadAt = Environment.TickCount64 - 25_000; }
    }

    internal async Task<QuickControlsSnapshot> RefreshAsync(ThermalsHost host, CancellationToken cancel)
    {
        LastError = null;
        CoolerInfo cooler = null;
        try { cooler = await (CoolerStatusAsync ?? CoolerClient.StatusAsync)(cancel); }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException or TimeoutException or JsonException) { }

        await RefreshProtectAsync(cancel);
        var laptop = await RefreshLaptopAsync(cancel);
        await RefreshAmbientAsync();

        var thermals = ThermalsSettings.Read();
        bool hasControlDToken = ControlDHasTokenProvider?.Invoke() ?? ControlDApi.HasToken;
        bool controlDAvailable = hasControlDToken || Settings.ControlD;
        var reading = ReadingProvider?.Invoke() ?? host?.Reading ?? HardwareReading.Empty;
        var (batPct, batChg) = BatteryProvider?.Invoke() ?? ReadBattery();
        var (hasMic, micMuted, hasSpk, spkMuted) = await Task.Run(() =>
        {
            bool hm = Automations.AutomationSound.HasMicrophone();
            bool mm = hm && Automations.AutomationSound.IsMicrophoneMuted() == true;
            bool hs = Automations.AutomationSound.HasSpeakers();
            bool sm = hs && Automations.AutomationSound.IsSpeakersMuted() == true;
            return (hm, mm, hs, sm);
        }, cancel).ConfigureAwait(false);

        Current = new(cooler, thermals, controlDAvailable, Settings.ControlD, protect.HasValue, protect == true, reading, batPct, batChg, laptop, host?.RtssNotRunning == true, host?.RtssStatusText, hasMic, micMuted, hasSpk, spkMuted, ambient, ambientSilent, ambientEnded);
        return Current;
    }

    internal QuickControlTile[] BuildTiles(QuickControlsSnapshot s, QuickControlsLayout layout, bool includeHidden)
    {
        var all = new List<QuickControlTile>();
        if (s != null)
        {
            AddCoolerTiles(all, s);

            // Pathweft tiles
            all.Add(new QuickControlTile(
                "pathweft.readout", "\uE9D2", "Taskbar readout",
                s.Thermals.Readout ? "On" : "Off",
                Available: true, Active: s.Thermals.Readout, Unavailable: false, UnavailableReason: null,
                ToggleAsync: _ => { ThermalsSettings.Set("readout", !s.Thermals.Readout); return Task.CompletedTask; }));

            all.Add(new QuickControlTile(
                "pathweft.alerts", "\uEA8F", "Thermal alerts",
                s.Thermals.Alerts ? "On" : "Off",
                Available: true, Active: s.Thermals.Alerts, Unavailable: false, UnavailableReason: null,
                ToggleAsync: _ => { ThermalsSettings.Set("alerts", !s.Thermals.Alerts); return Task.CompletedTask; }));

            if (s.ControlDAvailable)
            {
                all.Add(new QuickControlTile(
                    "pathweft.controld", "\uE774", "Control D",
                    s.ControlDOn ? "On" : "Off",
                    Available: true, Active: s.ControlDOn, Unavailable: false, UnavailableReason: null,
                    ToggleAsync: _ =>
                    {
                        bool next = !s.ControlDOn;
                        if (ControlDSetAction != null) ControlDSetAction(next);
                        else { Settings.ControlD = next; Settings.Save(); ControlDCollector.Apply(); }
                        return Task.CompletedTask;
                    }));
            }

            if (s.ProtectAvailable)
            {
                all.Add(new QuickControlTile(
                    "pathweft.protect", "\uEA18", "Firewall Protect",
                    s.ProtectOn ? "On" : "Off",
                    Available: true, Active: s.ProtectOn, Unavailable: false, UnavailableReason: null,
                    ToggleAsync: async ct =>
                    {
                        bool next = !s.ProtectOn;
                        try
                        {
                            if (ProtectEnableAsync != null) await ProtectEnableAsync(next, ct);
                            else await NetworkClient.Shared.RequestAsync("protect_enable", new { on = next }, ct);
                        }
                        finally { protectReadAt = null; }
                    }));
            }
        }

        if (s != null) AddLaptopTiles(all, s);
        if (s != null) AddSoundTiles(all, s);
        if (s != null) AddAmbientTiles(all, s);
        AddAutomationTiles(all);

        // Order according to layout.Order, appending any new tiles in their natural order.
        var byId = all.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<QuickControlTile>();
        foreach (var id in layout.Order)
            if (byId.Remove(id, out var t) && (includeHidden || !layout.Hidden.Contains(t.Id)))
                ordered.Add(t);
        foreach (var t in all)
            if (byId.Remove(t.Id, out _) && (includeHidden || !layout.Hidden.Contains(t.Id)))
                ordered.Add(t);
        return ordered.ToArray();
    }

    // KEY-03: Microphone and speakers tiles on any PC, using snapshot state read off the UI thread.
    // The microphone on-screen notice is shown by the Core Audio mute callback, never duplicated here.
    private void AddSoundTiles(List<QuickControlTile> all, QuickControlsSnapshot s)
    {
        if (s.HasMicrophone)
        {
            all.Add(new QuickControlTile(
                "sound.microphone", s.MicrophoneMuted ? "\uE74F" : "\uE720", "Microphone",
                s.MicrophoneMuted ? "Muted" : "On",
                Available: true, Active: !s.MicrophoneMuted, Unavailable: false, UnavailableReason: null,
                ToggleAsync: _ =>
                {
                    LastError = Automations.AutomationSound.SetMicrophoneMuted(!s.MicrophoneMuted);
                    return Task.CompletedTask;
                }));
        }
        if (s.HasSpeakers)
        {
            all.Add(new QuickControlTile(
                "sound.speakers", s.SpeakersMuted ? "\uE74F" : "\uE767", "Speakers",
                s.SpeakersMuted ? "Muted" : "On",
                Available: true, Active: !s.SpeakersMuted, Unavailable: false, UnavailableReason: null,
                ToggleAsync: _ =>
                {
                    LastError = Automations.AutomationSound.SetSpeakersMuted(!s.SpeakersMuted);
                    return Task.CompletedTask;
                }));
        }
    }

    // The cooler's tiles (QUICK-01), split from BuildTiles (audit issue 215).
    private void AddCoolerTiles(List<QuickControlTile> all, QuickControlsSnapshot s)
    {
        var c = s.Cooler;
        bool coolerPresent = c != null && (c.Connected || c.ThrmRunning || c.Config is { Enabled: true });
        bool thrmOwned = c?.ThrmRunning == true;
        string thrmReason = thrmOwned ? "Unavailable: THRM is controlling the cooler" : null;

        if (coolerPresent && c.Config is { } cfg)
        {
            bool autoOn = cfg.Mode == "curve";
            all.Add(new QuickControlTile(
                "cooler.auto", "\uE945", "Auto cooler",
                thrmOwned ? "THRM" : autoOn ? "Curve" : "Manual",
                Available: true, Active: autoOn && !thrmOwned, Unavailable: thrmOwned, UnavailableReason: thrmReason,
                ToggleAsync: ct => SetCoolerAsync(new { mode = autoOn ? "gear" : "curve" }, ct)));

            // Mode chevron: Fan curve, Gear, Fixed speed + curves/gears.
            var modeChoices = new List<QuickControlChoice>
            {
                new("mode:curve", "Fan curve", cfg.Mode == "curve", ct => SetCoolerAsync(new { mode = "curve" }, ct)),
                new("mode:gear", "Gear", cfg.Mode == "gear", ct => SetCoolerAsync(new { mode = "gear" }, ct)),
                new("mode:fixed", "Fixed speed", cfg.Mode == "fixed", ct => SetCoolerAsync(new { mode = "fixed" }, ct)),
            };
            if (cfg.Profiles is { Length: > 0 })
                foreach (var p in cfg.Profiles)
                {
                    string pid = p.Id;
                    modeChoices.Add(new("profile:" + pid, "Curve: " + p.Name, cfg.Mode == "curve" && cfg.ActiveProfile == pid,
                        ct => SetCoolerAsync(new { mode = "curve", profile = pid }, ct)));
                }
            int gearLimit = Math.Clamp(c.GearLimit ?? CoolerClient.Gears.Length, 1, CoolerClient.Gears.Length);
            for (int i = 0; i < gearLimit; i++)
            {
                string g = CoolerClient.Gears[i];
                modeChoices.Add(new("gear:" + g, "Gear: " + CoolerClient.GearNames[i], cfg.Mode == "gear" && cfg.Gear == g,
                    ct => SetCoolerAsync(new { mode = "gear", gear = g }, ct)));
            }
            string modeSub = thrmOwned ? "THRM" : cfg.Mode switch
            {
                "curve" => cfg.Active?.Name ?? "Curve",
                "gear" => CoolerClient.GearName(cfg.Gear),
                "fixed" => $"{cfg.FixedRpm:N0} RPM",
                _ => cfg.Mode,
            };
            all.Add(new QuickControlTile(
                "cooler.mode", "\uE9D9", "Cooler mode", modeSub,
                Available: true, Active: !thrmOwned, Unavailable: thrmOwned, UnavailableReason: thrmReason,
                ToggleAsync: ct => SetCoolerAsync(new { mode = cfg.Mode == "curve" ? "gear" : "curve" }, ct),
                Choices: modeChoices.ToArray()));

            bool smartOn = !string.Equals(cfg.SmartStartStop, "off", StringComparison.OrdinalIgnoreCase);
            var smartChoices = new[]
            {
                new QuickControlChoice("off", "Off", cfg.SmartStartStop == "off", ct => SetCoolerAsync(new { smart_start_stop = "off" }, ct)),
                new QuickControlChoice("immediate", "At once", cfg.SmartStartStop == "immediate", ct => SetCoolerAsync(new { smart_start_stop = "immediate" }, ct)),
                new QuickControlChoice("delayed", "Delayed", cfg.SmartStartStop == "delayed", ct => SetCoolerAsync(new { smart_start_stop = "delayed" }, ct)),
            };
            if (!c.IsBs1) all.Add(new QuickControlTile(
                "cooler.smart", "\uE7E8", "Smart stop",
                thrmOwned ? "THRM" : cfg.SmartStartStop switch { "immediate" => "At once", "delayed" => "Delayed", _ => "Off" },
                Available: true, Active: smartOn && !thrmOwned, Unavailable: thrmOwned, UnavailableReason: thrmReason,
                ToggleAsync: ct => SetCoolerAsync(new { smart_start_stop = smartOn ? "off" : "delayed" }, ct),
                Choices: smartChoices));

            bool lightsOn = !string.Equals(cfg.Lights, "off", StringComparison.OrdinalIgnoreCase);
            var lightChoices = CoolerClient.Lights.Select(l =>
                new QuickControlChoice(l.Id, l.Name, cfg.Lights == l.Id, ct => SetCoolerAsync(new { lights = l.Id }, ct))).ToArray();
            if (c.Model is "BS2 Pro" or "BS3 Pro") all.Add(new QuickControlTile(
                "cooler.lights", "\uE706", "Cooler lights",
                thrmOwned ? "THRM" : CoolerClient.LightName(cfg.Lights),
                Available: true, Active: lightsOn && !thrmOwned, Unavailable: thrmOwned, UnavailableReason: thrmReason,
                ToggleAsync: ct => SetCoolerAsync(new { lights = lightsOn ? "off" : "smart_temp" }, ct),
                Choices: lightChoices));

            all.Add(new QuickControlTile(
                "cooler.rtss", "\uE7F4", "RTSS overlay",
                !s.Thermals.Rtss ? "Off" : s.RtssNotRunning ? (s.RtssStatusText ?? "RTSS is not running") : "On",
                Available: true, Active: s.Thermals.Rtss && !s.RtssNotRunning, Unavailable: false, UnavailableReason: null,
                ToggleAsync: _ => { ThermalsSettings.Set("rtss", !s.Thermals.Rtss); return Task.CompletedTask; }));

            if (c.Laptop is { Supported: true } laptop)
            {
                bool laptopUnavailable = thrmOwned || laptop.OtherWriter;
                string laptopReason = thrmOwned ? thrmReason : laptop.OtherWriter ? "Unavailable: another fan controller is running" : null;
                all.Add(new QuickControlTile(
                    "cooler.laptop", "\uE7F8", "Laptop fans",
                    laptopUnavailable ? "Unavailable" : cfg.LaptopFollow ? "Following" : "Off",
                    Available: true, Active: cfg.LaptopFollow && !laptopUnavailable, Unavailable: laptopUnavailable, UnavailableReason: laptopReason,
                    ToggleAsync: ct => SetCoolerAsync(new { laptop_follow = !cfg.LaptopFollow }, ct)));
            }
        }
    }

    internal async Task SetCoolerAsync(object fields, CancellationToken cancel)
    {
        var answer = await (CoolerSetAsync ?? CoolerClient.SetAsync)(fields, cancel);
        if (answer == null) { LastError = "The hardware service did not confirm the change."; return; }
        if (answer.Outcome is not ("applied" or "saved")) LastError = answer.Outcome ?? "Refused";
    }

    internal static string FormatFooter(QuickControlsSnapshot s)
    {
        if (s == null) return "";
        var parts = new List<string>();
        if (s.Cooler is { Connected: true, CurrentRpm: int rpm })
            parts.Add($"Cooler {rpm.ToString("N0", CultureInfo.CurrentCulture)} RPM");
        if (s.Reading.CpuTemp is double cpu) parts.Add($"CPU {cpu:0}°C");
        if (s.Reading.GpuTemp is double gpu) parts.Add($"GPU {gpu:0}°C");
        if (s.BatteryPercent is int bat) parts.Add(s.BatteryCharging ? $"Battery {bat}% (charging)" : $"Battery {bat}%");
        return parts.Count > 0 ? string.Join("  ·  ", parts) : "No live readings";
    }

    static (int? Percent, bool Charging) ReadBattery()
    {
        try
        {
            var status = System.Windows.Forms.SystemInformation.PowerStatus;
            return ReadBatteryFrom(status.BatteryChargeStatus, status.BatteryLifePercent);
        }
        catch { return (null, false); }
    }

    /// PC-14: charging is shown only when the battery itself reports Charging (not merely AC online).
    internal static (int? Percent, bool Charging) ReadBatteryFrom(System.Windows.Forms.BatteryChargeStatus chargeStatus, float lifePercent)
    {
        if (chargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)
            || chargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.Unknown))
            return (null, false);
        int pct = (int)Math.Round(Math.Clamp(lifePercent, 0f, 1f) * 100);
        bool charging = chargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.Charging);
        return (pct, charging);
    }
}
