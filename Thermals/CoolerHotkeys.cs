// THERM-43: the cooler's hotkeys, after THRM's (https://github.com/TIANLI0/THRM at 695dfb5, internal/coreapp/plugins_hotkeys.go
// and internal/hotkey): one shortcut steps to the next gear (each gear keeps its level), one turns automatic control on or off
// and one steps to the next curve. They run in Pathweft's helper while "Cooler hotkeys" is on (Settings → Thermals; off by
// default) and every change goes to the hardware service as the Cooling tab's would.
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FileExplorer.Thermals;

internal sealed class CoolerHotkeys : NativeWindow, IDisposable
{
    internal const string GearKey = "hotkeygear", AutoKey = "hotkeyauto", CurveKey = "hotkeycurve";
    /// THRM's default shortcuts.
    internal const string GearDefault = "Ctrl+Alt+Shift+M", AutoDefault = "Ctrl+Alt+Shift+A", CurveDefault = "Ctrl+Alt+Shift+C";
    internal enum HotkeyAction { Gear = 1, Auto = 2, Curve = 3 }

    internal static CoolerHotkeys Current { get; private set; }
    internal static void Start() { if (Current == null) { Current = new CoolerHotkeys(); Current.Begin(); } }
    internal static void Stop() { Current?.Dispose(); Current = null; }

    // Verification: stand-ins for the service and the notices; a check never registers a real hotkey.
    internal Func<CancellationToken, Task<CoolerInfo>> StatusForVerification;
    internal Func<object, CancellationToken, Task<CoolerAnswer>> SetForVerification;
    internal Action<string, string> NoticeForVerification;

    ThermalsSettingsWatcher watcher;
    readonly List<int> registered = [];
    bool disposed;

    internal CoolerHotkeys() { }

    void Begin()
    {
        CreateHandle(new CreateParams { Caption = "Pathweft cooler hotkeys", Parent = new IntPtr(-3) }); // HWND_MESSAGE
        watcher = new ThermalsSettingsWatcher(Bind);
        Bind();
    }

    /// thermals.txt changed: the shortcuts are registered again (none while the setting is off).
    void Bind()
    {
        if (disposed) return;
        foreach (int id in registered) UnregisterHotKey(Handle, id);
        registered.Clear();
        var v = ThermalsSettings.Read();
        if (!v.CoolerHotkeys) return;
        foreach (var (action, text) in new[] { (HotkeyAction.Gear, v.HotkeyGear), (HotkeyAction.Auto, v.HotkeyAuto), (HotkeyAction.Curve, v.HotkeyCurve) })
        {
            if (Parse(text) is not { } key) continue;
            if (RegisterHotKey(Handle, (int)action, key.Modifiers | NoRepeat, key.Key)) registered.Add((int)action);
            else Notice("Cooler hotkeys", $"{text} is taken by another program; pick another shortcut in Settings → Thermals.");
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && Enum.IsDefined(typeof(HotkeyAction), (int)m.WParam)) _ = RunAsync((HotkeyAction)(int)m.WParam); // WM_HOTKEY
        base.WndProc(ref m);
    }

    /// THRM handleHotkeyAction: the action, then a notice saying what changed or why nothing did.
    internal async Task<string> RunAsync(HotkeyAction action)
    {
        string message, title = "Cooler";
        try { message = await DoAsync(action); }
        catch (UnconfirmedException ex) { title = "Cooler: not confirmed"; message = ex.Message; }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException or TimeoutException or System.Text.Json.JsonException)
        { title = "Cooler: not changed"; message = ex.Message; }
        Notice(title, message);
        return message;
    }

    async Task<string> DoAsync(HotkeyAction action)
    {
        using var limit = new CancellationTokenSource(10_000);
        var info = await (StatusForVerification ?? CoolerClient.StatusAsync)(limit.Token);
        if (info is not { Config: { } cfg }) throw new InvalidOperationException("The hardware service didn't answer.");
        if (!cfg.Enabled) throw new InvalidOperationException("Pathweft doesn't control the cooler; turn it on on the Cooling tab.");
        if (!info.Connected) throw new InvalidOperationException("No cooler is connected.");
        string later = "";
        async Task Set(object fields)
        {
            var answer = await (SetForVerification ?? CoolerClient.SetAsync)(fields, limit.Token);
            // Audit issue 137: no answer means the change is not confirmed, never success; saved is not applied yet.
            if (answer == null) throw new UnconfirmedException("The hardware service didn't confirm the change; check the Cooling tab.");
            if (answer.Outcome is not ("applied" or "saved")) throw new InvalidOperationException(answer.Outcome ?? "refused");
            if (answer.Outcome == "saved") later = " (saved; it applies while Pathweft controls a connected cooler)";
        }
        switch (action)
        {
            case HotkeyAction.Gear:
            {
                // THRM getNextManualGearWithMemory: from the gear the cooler shows (its own button included), within its gear limit.
                int limitCount = Math.Clamp(info.GearLimit ?? CoolerClient.Gears.Length, 1, CoolerClient.Gears.Length);
                string current = cfg.Mode == "gear" && CoolerClient.Gears.Contains(info.Gear) ? info.Gear : cfg.Gear;
                int index = Array.IndexOf(CoolerClient.Gears, current);
                string next = CoolerClient.Gears[index >= 0 && index < limitCount ? (index + 1) % limitCount : 0];
                await Set(new { mode = "gear", gear = next });
                string level = cfg.GearLevels.GetValueOrDefault(next, "medium");
                int g = Array.IndexOf(CoolerClient.Gears, next), l = Array.IndexOf(CoolerClient.Levels, level);
                int rpm = g < cfg.GearRpm.Length && l >= 0 && l < cfg.GearRpm[g].Length ? cfg.GearRpm[g][l] : 0;
                return $"Gear {Title(next)}, {level}" + (rpm > 0 ? $" ({rpm:N0} RPM)" : "") + later;
            }
            case HotkeyAction.Auto:
            {
                bool on = cfg.Mode != "curve";
                await Set(new { mode = on ? "curve" : "gear" });
                return (on ? "Automatic control on: the cooler follows the curve" : "Automatic control off: the cooler keeps its gear") + later;
            }
            default:
            {
                if (cfg.Profiles.Length == 0) throw new InvalidOperationException("There are no curves.");
                int index = Math.Max(0, Array.FindIndex(cfg.Profiles, p => p.Id == cfg.ActiveProfile));
                var next = cfg.Profiles[(index + 1) % cfg.Profiles.Length];
                await Set(new { profile = next.Id });
                return "Curve " + next.Name + later;
            }
        }
    }

    sealed class UnconfirmedException(string message) : Exception(message);

    static string Title(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    void Notice(string title, string text)
    {
        if (NoticeForVerification != null) { NoticeForVerification(title, text); return; }
#if DEBUG
        if (ThermalsHost.LaunchesForVerification != null) return; // a check never shows a balloon
#endif
        if (ThermalsHost.Current is { } host) { host.NotifyFromHotkey(title, text); return; }
        // Without the readout's tray icon: a short-lived one carries the notice.
        var icon = new NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath), Text = "Pathweft", Visible = true };
        icon.BalloonTipClosed += (_, _) => icon.Dispose();
        icon.BalloonTipClicked += (_, _) => icon.Dispose();
        icon.ShowBalloonTip(6000, title, text, ToolTipIcon.None);
        var timer = new System.Windows.Forms.Timer { Interval = 10_000 };
        timer.Tick += (_, _) => { timer.Dispose(); icon.Dispose(); };
        timer.Start();
    }

    // ------------------------------------------------------------------ shortcuts (THRM hotkey.ParseShortcut)

    internal readonly record struct Shortcut(uint Modifiers, uint Key);

    /// "Ctrl+Alt+Shift+M": at least one of Ctrl, Alt and Win and one key; null when it isn't a shortcut.
    internal static Shortcut? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        uint mods = 0;
        Keys key = Keys.None;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= 2; break;
                case "alt": mods |= 1; break;
                case "shift": mods |= 4; break;
                case "win" or "windows": mods |= 8; break;
                default:
                    if (key != Keys.None) return null;
                    key = part.Length == 1 && char.IsDigit(part[0]) ? Keys.D0 + (part[0] - '0')
                        : Enum.TryParse(part, true, out Keys k) && k is not (Keys.None or Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin) && (k & Keys.Modifiers) == 0 ? k : Keys.None;
                    if (key == Keys.None) return null;
                    break;
            }
        }
        return key != Keys.None && (mods & (2 | 1 | 8)) != 0 ? new Shortcut(mods, (uint)key) : null;
    }

    /// The text of a pressed combination (Settings' shortcut boxes), or null while only modifiers are down.
    internal static string Format(bool ctrl, bool alt, bool shift, bool win, Keys key)
    {
        if (key is Keys.None or Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin or Keys.LControlKey or Keys.RControlKey
            or Keys.LShiftKey or Keys.RShiftKey or Keys.LMenu or Keys.RMenu) return null;
        string name = key is >= Keys.D0 and <= Keys.D9 ? ((char)('0' + (key - Keys.D0))).ToString() : key.ToString();
        string text = (ctrl ? "Ctrl+" : "") + (alt ? "Alt+" : "") + (shift ? "Shift+" : "") + (win ? "Win+" : "") + name;
        return Parse(text) != null ? text : null;
    }

    const uint NoRepeat = 0x4000;
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        watcher?.Dispose();
        if (Handle != IntPtr.Zero)
        {
            foreach (int id in registered) UnregisterHotKey(Handle, id);
            DestroyHandle();
        }
        registered.Clear();
    }
}
