using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace FileExplorer.Thermals;

/// THERM-05..08 (docs/THERMALS.md): the taskbar readout, its menu, the alerts and the stability notices, in the Pathweft
/// helper (Agent.cs). It reads the hardware service once a second (it never opens a sensor itself) and THRM's pipe for
/// the cooler (read only). Ported from taskbar-thermals OverlayForm.cs (MIT); its 10 min / 1 h / 24 h panel became
/// the flyout with the shared time windows (ThermalsFlyout). Everything follows thermals.txt at once.
internal sealed partial class ThermalsHost : IDisposable
{
    internal static ThermalsHost Current { get; private set; }
    internal static void Start() { if (Current == null) { Current = new ThermalsHost(); Current.Begin(); } }
    internal static void Stop() { Current?.Dispose(); Current = null; }
#if DEBUG
    // Verification: a console instance's scratch data folder instead of the installed service's.
    internal static string SpikeLogPath => Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_DATA") is { Length: > 0 } data ? Path.Combine(data, "spikes.csv")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Pathweft", "services", "hardware", "spikes.csv");
    // Verification: launches (Task Manager, Explorer, Pathweft, the panel) are recorded here instead of happening.
    internal static List<string> LaunchesForVerification;
    static bool Intercepted(string what) { if (LaunchesForVerification == null) return false; LaunchesForVerification.Add(what); return true; }
#else
    internal static string SpikeLogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Pathweft", "services", "hardware", "spikes.csv");
    static bool Intercepted(string what) => false;
#endif
    // Requests to the running Pathweft window (MainWindow.OpenFromOutside).
    internal const string SettingsRequest = MainWindow.ThermalsRequest + "settings", PageRequest = MainWindow.ThermalsRequest + "page";

    readonly System.Windows.Threading.Dispatcher dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
    readonly System.Windows.Forms.Timer poll = new() { Interval = 1000 };
    readonly ContextMenuStrip menu = new() { ShowImageMargin = false, ShowCheckMargin = true };
    readonly RtssPublisher rtss = new();
    readonly HwinfoPublisher hwinfo = new();
    double? batteryTemperature;
    long nextBattery;
    bool batteryBusy;
    readonly AccentSettle accentSettle = new();
    long nextAccentAttempt;
    bool accentBusy;
    bool suspended;
    readonly StabilityWatcher stability = new();
    readonly ThrmObserver thrm = new();
    readonly CancellationTokenSource stop = new();
    readonly SustainedAlert cpuAlert = new(), gpuAlert = new();
    ThermalsSettings.Values settings = ThermalsSettings.Read();
    ThermalsSettingsWatcher watcher;
    NotifyIcon tray;
    EventWaitHandle quickControls; // set by the window's icon (TRAY-01)
    RegisteredWaitHandle quickWait;
    ReadoutForm form;
    ThermalsFlyout flyout;
    HardwareSnapshot snapshot;
    bool busy, stabilityLoaded, disposed;
    DateTime lastStabilityNotice = DateTime.MinValue;
    // THERM-37: the drives' media error counts are read from the service every 10 minutes while the alerts are on.
    internal static TimeSpan DrivesEvery = TimeSpan.FromMinutes(10);
    DateTime drivesRead = DateTime.MinValue;

    internal ThermalsSettings.Values Settings => settings;
    internal HardwareReading Reading => snapshot is { Stale: false } s ? s.Reading : HardwareReading.Empty;
    internal string Status => snapshot == null ? "Hardware service not running" : snapshot.Stale ? "Reading is stale" : null;
    internal int? CoolerPercent => Cooler is { State: CoolerState.Connected } c ? c.Percent : null;
    /// Pathweft's own cooler control when it drives the cooler (THERM-19), else what THRM reports (THERM-09).
    internal CoolerSnapshot Cooler => snapshot is { Stale: false, Cooler: { } own } ? own : thrm.Current;
    internal StabilityWatcher Stability => stability;
    internal ReadoutForm Readout => form;
    internal NotifyIcon Tray => tray;
#if DEBUG
    // Verification: the last balloon's title and text, and a reading fed without the pipe.
    internal int PollIntervalForVerification => poll.Interval;
    internal readonly List<string> NoticesForVerification = [], StayingForVerification = [];
    internal void AcceptForVerification(HardwareSnapshot s) => Accept(s);
    internal string[] MenuForVerification() { BuildMenu(); return menu.Items.Cast<ToolStripItem>().Select(i => i is ToolStripSeparator ? "-" : (i is ToolStripMenuItem { Checked: true } ? "[x] " : "") + i.Text + (i.Enabled ? "" : " (info)")).ToArray(); }
    internal void ClickMenuForVerification(string text) { BuildMenu(); menu.Items.Cast<ToolStripItem>().First(i => i.Text == text).PerformClick(); }
    internal ThermalsFlyout FlyoutForVerification => flyout;
#endif

#if DEBUG
    internal static bool LaunchesForVerificationOff => LaunchesForVerification == null;
#else
    internal const bool LaunchesForVerificationOff = true;
#endif

    void Begin()
    {
        menu.Opening += (_, e) => { BuildMenu(); e.Cancel = false; _ = RefreshCoolerAsync(); };
        poll.Tick += (_, _) => Poll();
        quickControls = TrayLink.ListenForQuickControls();
        quickWait = ThreadPool.RegisterWaitForSingleObject(quickControls, (_, _) => dispatcher.InvokeAsync(() =>
        {
            if (!disposed) QuickControlsWindow.Toggle(this, new Rectangle(Cursor.Position, new Size(1, 1)));
        }), null, -1, false);
        SystemEvents.PowerModeChanged += OnPowerMode;
        watcher = new ThermalsSettingsWatcher(Apply);
        stability.Logged += ev => dispatcher.InvokeAsync(() => OnStabilityEvent(ev));
        thrm.Changed += () => dispatcher.InvokeAsync(() => form?.Show());
        _ = Task.Run(() => thrm.RunAsync(stop.Token));
        _ = Task.Run(() => stability.Start(TimeSpan.FromDays(7))).ContinueWith(_ => dispatcher.InvokeAsync(OnStabilityLoaded), TaskScheduler.Default);
        hwinfo.Clear(); // LN-25: what a crash left behind
        Apply();
        Poll();
        if (LaunchesForVerificationOff) _ = QuickControlsWindow.PrepareAsync(this);
    }

    // thermals.txt changed (Settings in Pathweft's window, the readout's menu, a drag): follow it at once.
    void Apply()
    {
        if (disposed) return;
        settings = ThermalsSettings.Read();
        if (!settings.CoolerAccent) accentSettle.Observe(Environment.TickCount64, null);
        ShowTray();
        if (settings.Readout && form == null) { form = new ReadoutForm(this); form.Show(); }
        else if (!settings.Readout && form != null) { form.Close(); form.Dispose(); form = null; }
        form?.ApplySettings();
        UpdateTray();
        UpdateRtss();
        UpdateHwinfo();
        poll.Interval = settings.Rtss ? Math.Min(settings.RtssInterval, 1000) : rtss.ReleasePending ? 250 : 1000;
        poll.Enabled = settings.Readout || settings.Alerts || settings.Rtss || settings.Hwinfo || settings.CoolerAccent || rtss.ReleasePending;
        if (!poll.Enabled) Agent.RetireIfUnwanted();
    }

    /// TRAY-01: thermals without the readout and without the window's icon still needs one place to click.
    internal static bool WantsIcon(ThermalsSettings.Values s, bool windowIcon) => !s.Readout && !windowIcon && (s.Alerts || s.Rtss || s.Hwinfo || s.CoolerAccent || s.Ambient);

    void ShowTray()
    {
        bool want = WantsIcon(settings, TrayLink.WindowIconShown);
        if (want && tray == null)
        {
            tray = new NotifyIcon { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!), Text = "Pathweft thermals", ContextMenuStrip = menu };
            tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleFlyout(); };
            tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left && settings.LightsTray) Route(MainWindow.LightsRequest); }; // AMB-54
            Ambient.AmbientTray.Attach(tray, "Pathweft thermals");
            tray.Visible = LaunchesForVerificationOff;
        }
        else if (!want && tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
    }

    internal bool RtssNotRunning => rtss.NotRunning;
    internal string RtssStatusText => rtss.StatusText;
    internal void RefreshRtss() { rtss.RefreshNow(); UpdateRtss(); }

    void UpdateRtss() => rtss.Update(Environment.TickCount64, settings,
        !suspended && Cooler is { State: CoolerState.Connected } c ? c.Rpm : null);

    void UpdateHwinfo() => hwinfo.Update(Environment.TickCount64, settings.Hwinfo && !suspended, Reading.Fans, batteryTemperature);

    /// LN-25: every 10 seconds and on its own, so a slow firmware never holds the readings up.
    async Task ReadBatteryTemperature()
    {
        if (batteryBusy || suspended || !settings.Hwinfo || Environment.TickCount64 < nextBattery) return;
        batteryBusy = true;
        nextBattery = Environment.TickCount64 + 10_000;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(16));
            var blocks = await Battery.BatteryReader.Shared.ReadLenovoBlocksAsync(limit.Token);
            batteryTemperature = blocks.FirstOrDefault(b => b.TemperatureC.HasValue)?.TemperatureC;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException or System.Text.Json.JsonException) { batteryTemperature = null; }
        finally { batteryBusy = false; }
    }

    void OnPowerMode(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is not (PowerModes.Suspend or PowerModes.Resume)) return;
        _ = dispatcher.InvokeAsync(() =>
        {
            if (disposed) return;
            suspended = e.Mode == PowerModes.Suspend;
            if (suspended) { accentSettle.Observe(Environment.TickCount64, null); UpdateRtss(); UpdateHwinfo(); }
            else if (poll.Enabled) Poll();
        });
    }

    async void Poll()
    {
        if (disposed) return;
        if (!settings.Rtss && rtss.ReleasePending)
        {
            UpdateRtss();
            if (!rtss.ReleasePending)
            {
                poll.Interval = 1000;
                if (!(settings.Readout || settings.Alerts || settings.CoolerAccent)) { poll.Stop(); Agent.RetireIfUnwanted(); }
            }
        }
        ObserveCoolerAccent();
        ShowTray(); // the window's icon came or went
        // The icon or Quick controls show the readings with only the cooler accent on, too, so it samples them as well.
        if (busy || !(settings.Readout || settings.Alerts || settings.Rtss || settings.Hwinfo || settings.CoolerAccent)) return;
        busy = true;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            HardwareSnapshot now = null;
            try { now = await HardwareClient.SnapshotAsync(cancel.Token); }
            catch (Exception error) when (error is InvalidOperationException or OperationCanceledException) { }
            _ = ReadBatteryTemperature();
            if (!disposed) Accept(now);
            if (!disposed && settings.Alerts && settings.AlertDrives && DateTime.UtcNow - drivesRead >= DrivesEvery) { drivesRead = DateTime.UtcNow; await CheckDrives(); }
        }
        finally { busy = false; }
    }

    async void ObserveCoolerAccent()
    {
        long now = Environment.TickCount64;
        string stable = accentSettle.Observe(now, settings.CoolerAccent && !suspended ? CoolerAccent.Read() : null);
        if (stable == null || accentBusy || now < nextAccentAttempt) return;
        long generation = accentSettle.Generation;
        nextAccentAttempt = now + 60_000;
        accentBusy = true;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var latest = await CoolerClient.StatusAsync(timeout.Token);
            if (!disposed && !suspended && settings.CoolerAccent && latest is { Connected: true, Config: { UsesAccent: true } cfg }
                && (cfg.AccentRgb != stable || latest.AccentReplayPending)
                && accentSettle.CanDispatch(Environment.TickCount64, CoolerAccent.Read(), stable, generation))
                await CoolerClient.PushAccentAsync(stable, timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or TimeoutException or System.Text.Json.JsonException) { }
        finally { accentBusy = false; }
    }

    /// THERM-37: one notice per rise the hardware service observed and Pathweft has not told yet (events carry increasing
    /// ids; a service whose counts were reset starts its ids again, and then everything it holds is new).
    async Task CheckDrives()
    {
        HardwareDrives drives = null;
        using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
            try { drives = await HardwareClient.DrivesAsync(cancel.Token); }
            catch (Exception error) when (error is InvalidOperationException or OperationCanceledException or IOException or System.Text.Json.JsonException) { }
        if (drives == null || disposed) return;
        long seen = settings.DrivesNotified, last = drives.LastId;
        if (last < seen) seen = 0;
        var fresh = drives.Increases.Where(e => e.Id > seen).OrderBy(e => e.Id).ToArray();
        if (settings.Alerts) foreach (var e in fresh) Notify(DriveAlerts.Title, DriveAlerts.Text(e), ToolTipIcon.Warning, stay: true);
        if (last != settings.DrivesNotified)
            try { ThermalsSettings.Set("drivesnotified", last.ToString(System.Globalization.CultureInfo.InvariantCulture)); settings = settings with { DrivesNotified = last }; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void Accept(HardwareSnapshot now)
    {
        snapshot = now;
        UpdateRtss();
        UpdateHwinfo();
        var r = Reading;
        var at = DateTime.Now;
        if (settings.Alerts && settings.AlertCpu && cpuAlert.Check(at, r.CpuTemp, settings.AlertCpuTemp, settings.AlertSeconds))
            Notify("CPU is hot", $"The CPU has been at {r.CpuTemp:0}°C, above {settings.AlertCpuTemp}°C, for {settings.AlertSeconds} s.", ToolTipIcon.Warning);
        if (settings.Alerts && settings.AlertGpu && gpuAlert.Check(at, r.GpuTemp, settings.AlertGpuTemp, settings.AlertSeconds))
            Notify("GPU is hot", $"The GPU has been at {r.GpuTemp:0}°C, above {settings.AlertGpuTemp}°C, for {settings.AlertSeconds} s.", ToolTipIcon.Warning);
        form?.Show();
        UpdateTray();
    }

    void UpdateTray()
    {
        if (tray == null) return;
        var r = Reading;
        string text = Status is { } status ? "Pathweft thermals\n" + status : $"Pathweft thermals\nCPU {ThermalsMetrics.Temp(r.CpuTemp, settings.Fahrenheit)}  {ThermalsMetrics.Percent(r.CpuLoad)}\nGPU {ThermalsMetrics.Temp(r.GpuTemp, settings.Fahrenheit)}  {ThermalsMetrics.Percent(r.GpuLoad)}";
        tray.Text = text.Length > 127 ? text[..127] : text;
    }

    /// THERM-43: the cooler hotkeys' notices, on the helper's icon when there is one.
    internal void NotifyFromHotkey(string title, string text) => Notify(title, text, ToolTipIcon.None);

    void Notify(string title, string text, ToolTipIcon icon, bool stay = false)
    {
#if DEBUG
        NoticesForVerification.Add(title + " | " + text);
        if (stay) StayingForVerification.Add(title);
#endif
        if (!LaunchesForVerificationOff) return;
        // One told once never rides on the helper's icon, which goes when the window's appears.
        if (tray != null && !stay) tray.ShowBalloonTip(10_000, title, text, icon); else TrayLink.Notice(title, text, icon, stay);
    }

    // ------------------------------------------------------------------ stability (THERM-07, THERM-08)

    internal StabilityEvent[] OpenStabilityEvents() => stabilityLoaded ? stability.Since(settings.StabilityAck) : [];

    void OnStabilityLoaded()
    {
        if (disposed) return;
        stabilityLoaded = true;
        DateTimeOffset? since = Later(settings.StabilityAck, settings.StabilityNotified);
        var fresh = stability.Since(since).Where(e => e.Serious).ToArray();
        if (settings.Alerts && settings.AlertStability && fresh.Length > 0)
            Notify("Stability events", fresh.Length == 1 ? $"{fresh[0].Title} at {fresh[0].Time.ToLocalTime():g}." : $"{fresh.Length} since the last notice; the newest: {fresh[0].Title} at {fresh[0].Time.ToLocalTime():g}.", ToolTipIcon.Error, stay: true);
        MarkNotified();
    }

    void OnStabilityEvent(StabilityEvent ev)
    {
        if (disposed) return;
        if (settings.Alerts && settings.AlertStability && ev.Serious && DateTime.Now - lastStabilityNotice > TimeSpan.FromMinutes(10))
        {
            lastStabilityNotice = DateTime.Now;
            Notify("Stability event", $"{ev.Title} at {ev.Time.ToLocalTime():g}.", ToolTipIcon.Error, stay: true);
        }
        MarkNotified();
    }

    void MarkNotified()
    {
        try { ThermalsSettings.SetTime("stabilitynotified", DateTimeOffset.Now); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        form?.Show();
    }

    static DateTimeOffset? Later(DateTimeOffset? a, DateTimeOffset? b) => a == null ? b : b == null ? a : a > b ? a : b;

    // ------------------------------------------------------------------ menu (THERM-06)

    void BuildMenu()
    {
        menu.Items.Clear();
        Info(snapshot is { MaxCpu: not null } or { MaxGpu: not null }
            ? $"Maximum: CPU {ThermalsMetrics.Temp(snapshot.MaxCpu, settings.Fahrenheit)} · GPU {ThermalsMetrics.Temp(snapshot.MaxGpu, settings.Fahrenheit)}" + (snapshot.MaxSince is { } since ? $" since {since.ToLocalTime():t}" : "")
            : "Maximum: --");
        Info(snapshot?.LastSpike is { } spike ? $"Last spike: {spike.Time.ToLocalTime():g} · {spike.ReasonText} ({ThermalsMetrics.Temp(spike.Temp, settings.Fahrenheit)})" : "No spikes recorded");
        var open = OpenStabilityEvents();
        if (open.Length > 0) Info($"{open.Length} new stability event{(open.Length == 1 ? "" : "s")} · {open[0].Title}");
        if (snapshot is { Stale: false } s && s.Reading.CpuTemp == null && s.MissingCpuTempHint is { } hint) Info(hint);
        if (Status is { } status) Info(status);
        CoolerItems();
        menu.Items.Add(new ToolStripSeparator());
        Item("Details", ToggleFlyout);
        Item("Quick controls", () => QuickControlsWindow.Toggle(this)); // QUICK-01
        Ambient.AmbientTray.AddTo(menu, () => Route(MainWindow.LightsRequest)); // AMB-54
        Item("Task Manager", OpenTaskManager);
        Item("Spike log", ShowSpikeLog).Enabled = File.Exists(SpikeLogPath);
        Item("Settings", () => Route(SettingsRequest));
        menu.Items.Add(new ToolStripSeparator());
        Item("Reset maximum", () => _ = ResetMaximum());
        Item("Reset position", () => ThermalsSettings.Set("offset", (string)null)).Enabled = settings.OffsetFromRight != null;
        var startup = new ToolStripMenuItem("Start with Windows") { Checked = Agent.StartsWithWindows, ToolTipText = "The Pathweft helper's sign-in entry (it also runs Win+E and the Start menu when they are on)" };
        startup.Click += (_, _) => Guard(() => Agent.SetStartsWithWindows(!Agent.StartsWithWindows));
        menu.Items.Add(startup);
        menu.Items.Add(new ToolStripSeparator());
        Item("Turn off the readout", () => ThermalsSettings.Set("readout", false)).Enabled = settings.Readout;
        TrayLink.Dress(menu);

        void Info(string text) => menu.Items.Add(new ToolStripMenuItem(text) { Enabled = false });
        ToolStripItem Item(string text, Action action) => menu.Items.Add(text, null, (_, _) => Guard(action));
    }

    // ------------------------------------------------------------------ cooler (THERM-41, THRM lifecycle.go initSystemTray)

    // The cooler's state as the service last answered; the menu shows it at once and is rebuilt when a fresher answer comes.
    CoolerInfo cooler;
    DateTime coolerAt;
    internal Func<CancellationToken, Task<CoolerInfo>> CoolerStatusForVerification;
    internal Func<object, CancellationToken, Task<CoolerAnswer>> CoolerSetForVerification;
    internal Task RefreshCoolerForVerification() => RefreshCoolerAsync(force: true);
    internal void ClickCoolerCurveForVerification(string name)
    {
        BuildMenu();
        var curves = menu.Items.OfType<ToolStripMenuItem>().First(i => i.Text == "Cooler curve");
        curves.DropDownItems.Cast<ToolStripItem>().First(i => i.Text == name).PerformClick();
    }

    async Task RefreshCoolerAsync(bool force = false)
    {
        if (!force && DateTime.UtcNow - coolerAt < TimeSpan.FromSeconds(3)) return;
        coolerAt = DateTime.UtcNow;
        try
        {
            using var limit = new CancellationTokenSource(3000);
            cooler = await (CoolerStatusForVerification ?? CoolerClient.StatusAsync)(limit.Token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException or TimeoutException or System.Text.Json.JsonException) { cooler = null; }
        if (!disposed && menu.Visible) BuildMenu();
    }

    /// THRM's tray: automatic control on or off (the curve, or the cooler's gear as you left it) and the active curve, while
    /// Pathweft controls a connected cooler. Each change goes to the hardware service as the Cooling tab's would.
    void CoolerItems()
    {
        if (cooler is not { Connected: true, Config: { Enabled: true } config }) return;
        menu.Items.Add(new ToolStripSeparator());
        bool automatic = config.Mode == "curve";
        var auto = new ToolStripMenuItem("Automatic cooler control") { Checked = automatic, ToolTipText = automatic ? "The cooler follows the curve; turn off to keep its gear" : "The cooler keeps its gear; turn on to follow the curve" };
        auto.Click += (_, _) => _ = SetCooler(new { mode = automatic ? "gear" : "curve" });
        menu.Items.Add(auto);
        if (config.Profiles.Length > 1)
        {
            var curves = new ToolStripMenuItem("Cooler curve");
            foreach (var p in config.Profiles)
            {
                var item = new ToolStripMenuItem(p.Name) { Checked = p.Id == config.ActiveProfile };
                string id = p.Id;
                item.Click += (_, _) => _ = SetCooler(new { profile = id });
                curves.DropDownItems.Add(item);
            }
            menu.Items.Add(curves);
        }
    }

    async Task SetCooler(object fields)
    {
        try
        {
            using var limit = new CancellationTokenSource(10_000);
            var answer = await (CoolerSetForVerification ?? CoolerClient.SetAsync)(fields, limit.Token);
            // Audit issue 137: no answer is not success; a saved change applies once Pathweft controls a connected cooler.
            if (answer == null) Notify("Cooler", "Not confirmed: " + (HardwareClient.Shared.LastError ?? "the hardware service didn't answer"), ToolTipIcon.Warning);
            else if (answer.Outcome == "saved") Notify("Cooler", "Saved; it applies while Pathweft controls a connected cooler", ToolTipIcon.Info);
            else if (answer.Outcome != "applied") Notify("Cooler", "Not changed: " + answer.Outcome, ToolTipIcon.Warning);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or IOException or TimeoutException or System.Text.Json.JsonException)
        { Notify("Cooler", "Not changed: " + ex.Message, ToolTipIcon.Warning); }
        await RefreshCoolerAsync(force: true);
    }

    static void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    internal ContextMenuStrip Menu => menu;

    async Task ResetMaximum()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { await HardwareClient.ResetMaxAsync(cancel.Token); }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException) { }
        Poll();
    }

    static void OpenTaskManager()
    {
        if (Intercepted("taskmgr")) return;
        using var _ = Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true });
    }

    static void ShowSpikeLog()
    {
        if (File.Exists(SpikeLogPath) && !Intercepted("spikelog")) { using var _ = Process.Start("explorer.exe", $"/select,\"{SpikeLogPath}\""); }
    }

    /// Settings, Thermals or the Thermals page in Pathweft's window: handed to the running window, or Pathweft is started
    /// first and then handed the request.
    internal static void Route(string request) { if (!Intercepted(request)) StartMenu.StartMenuShell.Route(request); }

    // ------------------------------------------------------------------ flyout (THERM-06)

    internal void ToggleFlyout()
    {
        if (Intercepted("details")) return;
        flyout ??= new ThermalsFlyout(this);
        if (flyout.IsVisible) { flyout.Hide(); return; }
        // The click that deactivated (and so hid) the flyout also lands here; don't reopen it at once.
        if (Environment.TickCount64 - flyout.HiddenAt < 300) return;
        var anchor = form is { Visible: true } f ? new Rectangle(f.Location, f.Size) : Rectangle.Empty;
        flyout.Chrome.Show(anchor);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        SystemEvents.PowerModeChanged -= OnPowerMode;
        rtss.Dispose();
        hwinfo.Dispose();
        poll.Stop(); poll.Dispose();
        quickWait?.Unregister(null); quickControls?.Dispose();
        TrayLink.DropNotice();
        watcher?.Dispose();
        stop.Cancel();
        form?.Close(); form?.Dispose(); form = null;
        if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
        flyout?.Close();
        stability.Dispose();
        menu.Dispose();
    }
}

/// CPU or GPU above its alert temperature for the alert time: once, until it falls back (taskbar-thermals SustainedAlert).
internal sealed class SustainedAlert
{
    DateTime? since;
    bool fired;
    internal bool Check(DateTime now, double? value, int limit, int seconds)
    {
        if (value is not { } v || v < limit) { since = null; fired = false; return false; }
        since ??= now;
        if (fired || now - since.Value < TimeSpan.FromSeconds(seconds)) return false;
        return fired = true;
    }
}
