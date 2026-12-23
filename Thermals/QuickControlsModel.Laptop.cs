using System.IO;
using System.Text.Json;

namespace FileExplorer.Thermals;

// LN-09 (docs/LENOVO.md): the laptop's tiles in the quick controls panel (QUICK-01), with the same requests as the Laptop page, and
// the display tiles any PC has.
internal sealed partial class QuickControlsController
{
    internal Func<CancellationToken, Task<LaptopInfo>> LaptopStatusAsync { get; set; }
    internal Func<object, CancellationToken, Task<LaptopAnswer>> LaptopSetAsync { get; set; }
    internal Func<object, CancellationToken, Task<LaptopAnswer>> LaptopPresetAsync { get; set; }
    private bool noLaptop;

    /// Null without a laptop or an answer. A PC that has no laptop controls is asked once.
    private async Task<LaptopInfo> RefreshLaptopAsync(CancellationToken cancel)
    {
        if (noLaptop) return null;
        try
        {
            var laptop = await (LaptopStatusAsync != null ? LaptopStatusAsync(cancel) : LaptopClient.StatusAsync(cancel));
            if (laptop is { Supported: false, Error: null }) noLaptop = true;
            return laptop is { Supported: true } ? laptop : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException or TimeoutException or JsonException) { return null; }
    }

    private async Task SendLaptopAsync(object fields, bool preset, CancellationToken cancel)
    {
        var answer = preset ? await (LaptopPresetAsync ?? LaptopClient.PresetAsync)(fields, cancel) : await (LaptopSetAsync ?? LaptopClient.SetAsync)(fields, cancel);
        LastError = answer == null ? "The hardware service did not confirm the change."
            : answer.NeedsRestart ? "The graphics mode changes when you restart the PC." : answer.Done ? null : answer.Message ?? answer.Outcome;
    }

    private static readonly (string Tile, string Glyph, string Label, string Feature, string On, string Off)[] LaptopSwitches =
    [
        ("laptop.charging", "\uE83F", "Charging", "charging", "conservation", "normal"), ("laptop.graphics", "\uE950", "Graphics mode", "graphics", null, null),
        ("laptop.overdrive", "\uEC4A", "Overdrive", "overdrive", "on", "off"), ("laptop.fn_lock", "\uE72E", "Fn lock", "fn_lock", "on", "off"),
        ("laptop.win_key", "\uE72E", "Lock Windows key", "win_key_lock", "on", "off"), ("laptop.touchpad", "\uEFA5", "Lock touchpad", "touchpad_lock", "on", "off"),
    ];

    private void AddLaptopTiles(List<QuickControlTile> all, QuickControlsSnapshot s)
    {
        void Add(string id, string glyph, string label, string state, bool active, Func<CancellationToken, Task> toggle, QuickControlChoice[] choices = null) =>
            all.Add(new(id, glyph, label, state, Available: true, Active: active, Unavailable: false, UnavailableReason: null, toggle, choices));
        if (s.Laptop is { } l)
        {
            Task Set(object fields, CancellationToken ct) => SendLaptopAsync(fields, false, ct);
            string next = l.Modes.Length == 0 ? null : l.Modes[(Array.IndexOf(l.Modes, l.Mode) + 1) % l.Modes.Length];
            Add("laptop.mode", LaptopClient.Modes.FirstOrDefault(m => m.Id == l.Mode).Glyph ?? "\uEC49", "Power mode", LaptopClient.ModeName(l.Mode), true, ct => Set(new { mode = next }, ct),
                l.Modes.Select(m => new QuickControlChoice(m, LaptopClient.ModeName(m), m == l.Mode, ct => Set(new { mode = m }, ct))).ToArray());
            if (l.Config is { Presets.Length: > 0 } c)
            {
                // Outside Custom mode, or while the toolkit runs, picking a preset only makes it the one to use.
                bool live = l.Mode == "custom" && l.Holder == null;
                Task Use(LaptopPresetInfo p, CancellationToken ct) => SendLaptopAsync(live
                    ? (object)new { action = "apply", id = p.Id, revision = p.Revision }
                    : new { action = "choose", id = p.Id, revision = p.Revision, write = false }, true, ct);
                bool applied = l.PresetState is "applied" or "partial";
                Add("laptop.preset", "\uE9E9", "Custom preset", c.ActivePreset.Name, applied, ct => Use(c.ActivePreset, ct),
                    c.Presets.Select(p => new QuickControlChoice(p.Id, p.Name, p.Id == c.Active, ct => Use(p, ct))).ToArray());
            }
            foreach (var (tile, glyph, label, id, on, off) in LaptopSwitches)
            {
                if (l.Feature(id) is not { State: { } state } f) continue;
                // The graphics tile switches between Hybrid and Integrated only; Discrete, which needs a restart, is in its choices.
                string flip = on != null ? state == on ? off : on : state != "hybrid" ? "hybrid" : f.States.Contains("integrated") ? "integrated" : "discrete";
                Add(tile, glyph, label, LaptopClient.StateName(id, state), on != null ? state == on : state != f.States[0], ct => Set(new { feature = id, value = flip }, ct),
                    f.States.Length > 2 ? f.States.Select(v => new QuickControlChoice(v, LaptopClient.StateName(id, v), v == state, ct => Set(new { feature = id, value = v }, ct))).ToArray() : null);
            }
            if (l.PrecisionTouchpad && DisplayActions.TouchpadLocked() is bool locked)
                Add("laptop.touchpad", "\uEFA5", "Lock touchpad", locked ? "On" : "Off", locked, _ => { DisplayActions.ToggleTouchpad(); return Task.CompletedTask; });
            if (KeyboardTile(l.Keyboard, Set) is { } keyboard) all.Add(keyboard);
        }
        if (DisplayActions.Rates() is { Rates.Length: > 1 } rates)
        {
            var (excluded, skipDynamic) = DisplayActions.LoadExcludedRates();
            bool dynSupported = DisplayActions.DynamicRateSupported();
            bool dynActive = dynSupported && DisplayActions.IsDynamicRateActive();
            Task Rate(int hz) { LastError = DisplayActions.SetRate(hz); return Task.CompletedTask; }
            Task DynamicRate() { LastError = DisplayActions.SetDynamicRate(true); return Task.CompletedTask; }
            Task Next() { LastError = DisplayActions.NextRate().Error; return Task.CompletedTask; }
            var choices = rates.Rates
                .Where(r => !excluded.Contains(r))
                .Select(r => new QuickControlChoice(r.ToString(System.Globalization.CultureInfo.InvariantCulture), r + " Hz", !dynActive && r == rates.Now, _ => Rate(r)))
                .ToList();
            if (dynSupported && !skipDynamic)
                choices.Add(new QuickControlChoice("dynamic", "Dynamic", dynActive, _ => DynamicRate()));
            int top = rates.Rates[^1];
            string state = dynActive ? "Dynamic" : rates.Now + " Hz";
            Add("display.rate", "\uE7F4", "Refresh rate", state, dynActive || rates.Now == top, _ => Next(), [.. choices]);
        }
        Add("display.off", "\uE708", "Turn off displays", "", false, async ct => { await Task.Delay(500, ct); DisplayActions.TurnOff(); });
    }

    private static QuickControlTile KeyboardTile(LaptopKeyboardInfo k, Func<object, CancellationToken, Task> set)
    {
        if (k == null) return null;
        Task Send(object fields, CancellationToken ct) => set(new { keyboard = fields }, ct);
        (string State, bool On, Func<CancellationToken, Task> Toggle, QuickControlChoice[] Choices) t = k.Kind switch
        {
            "keys" => (k.Brightness == 0 ? "Off" : $"{k.Brightness} of 9", k.Brightness > 0, ct => Send(new { brightness = k.Brightness > 0 ? 0 : 9 }, ct),
                Enumerable.Range(0, 4).Select(i => i * 3).Select(b => new QuickControlChoice("b" + b, b == 0 ? "Off" : $"Brightness {b}", b == k.Brightness, ct => Send(new { brightness = b }, ct)))
                    .Concat(Enumerable.Range(1, 6).Select(p => new QuickControlChoice("p" + p, "Profile " + p, p == k.Profile, ct => Send(new { profile = p }, ct)))).ToArray()),
            "white" => (k.Level == 0 ? "Off" : $"{k.Level} of {k.Levels}", k.Level > 0, ct => Send(new { level = k.Level > 0 ? 0 : k.Levels }, ct),
                k.Levels < 2 ? null : Enumerable.Range(0, k.Levels + 1).Select(n => new QuickControlChoice("l" + n, n == 0 ? "Off" : $"Level {n}", n == k.Level, ct => Send(new { level = n }, ct))).ToArray()),
            _ => (k.Active == 0 ? "Off" : "Preset " + k.Active, k.Active > 0, ct => Send(new { next = true }, ct),
                Enumerable.Range(0, 5).Select(p => new QuickControlChoice("z" + p, p == 0 ? "Off" : "Preset " + p, p == k.Active, ct => Send(new { preset = p }, ct))).ToArray()),
        };
        return new("laptop.keyboard", "\uE765", "Keyboard light", t.State, Available: true, Active: t.On, Unavailable: false, UnavailableReason: null, t.Toggle, t.Choices);
    }
}
