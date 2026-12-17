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
internal sealed class ThermalsHost : IDisposable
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
    readonly StabilityWatcher stability = new();
    readonly ThrmObserver thrm = new();
    readonly CancellationTokenSource stop = new();
    readonly SustainedAlert cpuAlert = new(), gpuAlert = new();
    ThermalsSettings.Values settings = ThermalsSettings.Read();
    ThermalsSettingsWatcher watcher;
    NotifyIcon tray;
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
    internal readonly List<string> NoticesForVerification = [];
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
        watcher = new ThermalsSettingsWatcher(Apply);
        stability.Logged += ev => dispatcher.InvokeAsync(() => OnStabilityEvent(ev));
        thrm.Changed += () => dispatcher.InvokeAsync(() => form?.Show());
        _ = Task.Run(() => thrm.RunAsync(stop.Token));
        _ = Task.Run(() => stability.Start(TimeSpan.FromDays(7))).ContinueWith(_ => dispatcher.InvokeAsync(OnStabilityLoaded), TaskScheduler.Default);
        Apply();
        poll.Start();
        Poll();
    }

    // thermals.txt changed (Settings in Pathweft's window, the readout's menu, a drag): follow it at once.
    void Apply()
    {
        if (disposed) return;
        settings = ThermalsSettings.Read();
        if (settings.Alerts && tray == null)
        {
            tray = new NotifyIcon { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!), Text = "Pathweft thermals", ContextMenuStrip = menu };
            tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleFlyout(); };
            tray.Visible = LaunchesForVerificationOff;
        }
        else if (!settings.Alerts && tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
        if (settings.Readout && form == null) { form = new ReadoutForm(this); form.Show(); }
        else if (!settings.Readout && form != null) { form.Close(); form.Dispose(); form = null; }
        form?.ApplySettings();
        UpdateTray();
        poll.Enabled = settings.Readout || settings.Alerts;
        // Neither the readout nor the alerts, and nothing else for the helper to do: it ends itself (its sign-in entry too).
        if (!settings.Readout && !settings.Alerts) Agent.RetireIfUnwanted();
    }

    async void Poll()
    {
        if (busy || disposed) return;
        busy = true;
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            HardwareSnapshot now = null;
            try { now = await HardwareClient.SnapshotAsync(cancel.Token); }
            catch (Exception error) when (error is InvalidOperationException or OperationCanceledException) { }
            if (!disposed) Accept(now);
            if (!disposed && settings.Alerts && settings.AlertDrives && DateTime.UtcNow - drivesRead >= DrivesEvery) { drivesRead = DateTime.UtcNow; await CheckDrives(); }
        }
        finally { busy = false; }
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
        foreach (var e in fresh) Notify(DriveAlerts.Title, DriveAlerts.Text(e), ToolTipIcon.Warning);
        if (last != settings.DrivesNotified)
            try { ThermalsSettings.Set("drivesnotified", last.ToString(System.Globalization.CultureInfo.InvariantCulture)); settings = settings with { DrivesNotified = last }; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void Accept(HardwareSnapshot now)
    {
        snapshot = now;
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
        string text = Status is { } status ? "Pathweft thermals\n" + status : $"Pathweft thermals\nCPU {ThermalsMetrics.Temp(r.CpuTemp)}  {ThermalsMetrics.Percent(r.CpuLoad)}\nGPU {ThermalsMetrics.Temp(r.GpuTemp)}  {ThermalsMetrics.Percent(r.GpuLoad)}";
        tray.Text = text.Length > 127 ? text[..127] : text;
    }

    /// THERM-43: the cooler hotkeys' notices use the readout's tray icon when there is one.
    internal void NotifyFromHotkey(string title, string text) => Notify(title, text, ToolTipIcon.None);

    void Notify(string title, string text, ToolTipIcon icon)
    {
#if DEBUG
        NoticesForVerification.Add(title + " | " + text);
#endif
        if (LaunchesForVerificationOff) tray?.ShowBalloonTip(10_000, title, text, icon);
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
            Notify("Stability events", fresh.Length == 1 ? $"{fresh[0].Title} at {fresh[0].Time.ToLocalTime():g}." : $"{fresh.Length} since the last notice; the newest: {fresh[0].Title} at {fresh[0].Time.ToLocalTime():g}.", ToolTipIcon.Error);
        MarkNotified();
    }

    void OnStabilityEvent(StabilityEvent ev)
    {
        if (disposed) return;
        if (settings.Alerts && settings.AlertStability && ev.Serious && DateTime.Now - lastStabilityNotice > TimeSpan.FromMinutes(10))
        {
            lastStabilityNotice = DateTime.Now;
            Notify("Stability event", $"{ev.Title} at {ev.Time.ToLocalTime():g}.", ToolTipIcon.Error);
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
        bool light = ReadoutNative.LightTheme();
        menu.Items.Clear();
        menu.Renderer = light ? new ToolStripProfessionalRenderer() : new DarkMenuRenderer();
        Info(snapshot is { MaxCpu: not null } or { MaxGpu: not null }
            ? $"Maximum: CPU {ThermalsMetrics.Temp(snapshot.MaxCpu)} · GPU {ThermalsMetrics.Temp(snapshot.MaxGpu)}" + (snapshot.MaxSince is { } since ? $" since {since.ToLocalTime():t}" : "")
            : "Maximum: --");
        Info(snapshot?.LastSpike is { } spike ? $"Last spike: {spike.Time.ToLocalTime():g} · {spike.ReasonText} ({ThermalsMetrics.Temp(spike.Temp)})" : "No spikes recorded");
        var open = OpenStabilityEvents();
        if (open.Length > 0) Info($"{open.Length} new stability event{(open.Length == 1 ? "" : "s")} · {open[0].Title}");
        if (snapshot is { Stale: false } s && s.Reading.CpuTemp == null) Info("CPU temperature needs the PawnIO driver");
        if (Status is { } status) Info(status);
        CoolerItems();
        menu.Items.Add(new ToolStripSeparator());
        Item("Details", ToggleFlyout);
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
        if (!light) foreach (ToolStripItem item in menu.Items) item.ForeColor = Color.White;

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
        flyout.ShowNear(anchor);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        poll.Stop(); poll.Dispose();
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

/// THERM-05: the borderless per-pixel-alpha strip on the taskbar, left of the notification area.
internal sealed class ReadoutForm : Form
{
    // Shell windows that cover the whole screen without being a full-screen app.
    static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "ForegroundStaging", "MultitaskingViewFrame",
    };
    sealed record Line(ThermalsDevice Device, ThermalsMetric[] Fields);
    sealed record Block(float LabelX, Line[] Lines, float[] ColumnRights, float[] ColumnWidths);

    readonly ThermalsHost host;
    readonly System.Windows.Forms.Timer placement = new() { Interval = 250 };
    readonly ToolTip tip = new();
    readonly ReadoutNative.WinEventDelegate onForeground;
    IntPtr foregroundHook;
    Rectangle taskbar;
    int dpi = 96;
    bool needsLayout = true, light = ReadoutNative.LightTheme(), hover, dragging, dragMoved;
    int dragStartCursor, dragStartLeft;
    Size size;
    Point pos;
    Font labelFont, valueFont;
    List<Block> blocks = [];
    Color? surface;

    static readonly StringFormat LeftFormat = MakeFormat(StringAlignment.Near), RightFormat = MakeFormat(StringAlignment.Far);

    internal ReadoutForm(ThermalsHost host)
    {
        this.host = host;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Text = "Pathweft thermals";
        AccessibleName = "CPU, GPU and cooler readout";
        AccessibleRole = AccessibleRole.Indicator;
        onForeground = (_, _, _, _, _, _, _) => UpdatePlacement();
        placement.Tick += (_, _) => UpdatePlacement();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= ReadoutNative.WS_EX_LAYERED | ReadoutNative.WS_EX_TOOLWINDOW | ReadoutNative.WS_EX_NOACTIVATE | ReadoutNative.WS_EX_TOPMOST;
            return cp;
        }
    }
    protected override bool ShowWithoutActivation => true;

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        UpdatePlacement();
        // Clicking the taskbar raises it above us: topmost again at once instead of at the next timer tick.
        foregroundHook = ReadoutNative.SetWinEventHook(ReadoutNative.EVENT_SYSTEM_FOREGROUND, ReadoutNative.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, onForeground, 0, 0, 0);
        placement.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        placement.Stop(); placement.Dispose();
        if (foregroundHook != IntPtr.Zero) ReadoutNative.UnhookWinEvent(foregroundHook);
        tip.Dispose(); labelFont?.Dispose(); valueFont?.Dispose();
        base.OnFormClosed(e);
    }

    internal void ApplySettings() { needsLayout = true; UpdatePlacement(); Show(); }

    /// A new reading (or the cooler, or the stability dot): the tooltip and the picture.
    internal new void Show()
    {
        if (IsDisposed) return;
        // Verification draws the strip (SnapshotForVerification) without putting it on the taskbar.
        if (!Visible && !IsHandleCreated) { if (ThermalsHost.LaunchesForVerificationOff) base.Show(); return; }
        light = ReadoutNative.LightTheme();
        var r = host.Reading; var cooler = host.Cooler;
        string text = $"CPU  {ThermalsMetrics.Temp(r.CpuTemp)}  {ThermalsMetrics.Percent(r.CpuLoad)}\nGPU  {ThermalsMetrics.Temp(r.GpuTemp)}  {ThermalsMetrics.Percent(r.GpuLoad)}\n{cooler.Name}  {cooler.Detail}";
        if (host.Status is { } status) text += "\n" + status;
        if (tip.GetToolTip(this) != text) tip.SetToolTip(this, text);
        AccessibleDescription = text;
        Render();
    }

    // ------------------------------------------------------------------ placement

    void UpdatePlacement()
    {
        if (IsDisposed || !IsHandleCreated) return;
        IntPtr tray = ReadoutNative.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero || !ReadoutNative.GetWindowRect(tray, out var rc)) { Visible = false; return; }
        var bar = rc.ToRectangle();
        var monitor = Screen.FromRectangle(bar).Bounds;
        int barDpi = (int)ReadoutNative.GetDpiForWindow(tray);
        if (barDpi == 0) barDpi = 96;
        bool relayout = needsLayout || barDpi != dpi || bar.Height != taskbar.Height;
        taskbar = bar;
        if (relayout) { dpi = barDpi; needsLayout = false; Relayout(); }
        // An auto-hidden taskbar or a full-screen game or video: out of the way, as the taskbar is.
        if (Rectangle.Intersect(bar, monitor).Height < Px(20) || FullscreenActive(monitor)) { Visible = false; return; }
        var next = new Point(dragging ? pos.X : ComputeX(tray), bar.Top + (bar.Height - size.Height) / 2);
        var tint = ReadoutNative.SurfaceColor(tray, dpi, light, surface);
        bool changed = tint != surface;
        surface = tint;
        if (relayout || next != pos || changed) { pos = next; Render(); }
        // Our own menu overlaps us: don't jump above it.
        if (!host.Menu.Visible) ReadoutNative.SetWindowPos(Handle, ReadoutNative.HWND_TOPMOST, 0, 0, 0, 0, ReadoutNative.SWP_NOMOVE | ReadoutNative.SWP_NOSIZE | ReadoutNative.SWP_NOACTIVATE);
        Visible = true;
    }

    int ComputeX(IntPtr tray)
    {
        Rectangle? notify = null;
        IntPtr area = ReadoutNative.FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        if (area != IntPtr.Zero && ReadoutNative.GetWindowRect(area, out var nr)) notify = nr.ToRectangle();
        return Place(taskbar, notify, host.Settings.OffsetFromRight, size.Width, dpi, ReadoutNative.TaskbarStrips(taskbar, Handle));
    }

    /// Left of the notification area (the ^, language and clock block), or the dragged offset from the right edge.
    /// Not dragged, it also steps left of strips other programs keep on the taskbar (owner 2026-12-14: the readout
    /// covered the LLM Coordinator status strip, which sits at the same place).
    internal static int Place(Rectangle taskbar, Rectangle? notify, int? offsetFromRight, int width, int dpi, IReadOnlyList<Rectangle> occupied = null)
    {
        int Px(int v) => (int)Math.Round(v * dpi / 96.0);
        int x = offsetFromRight is int offset ? taskbar.Right - Px(offset) - width
            : notify is { } nr && nr.Right > nr.Left && nr.Left > taskbar.Left + taskbar.Width / 2 ? nr.Left - width - Px(8)
            : taskbar.Right - width - Px(260);
        // each step moves left past one strip, so it ends after at most one pass per strip
        for (bool moved = offsetFromRight is null && occupied is { Count: > 0 }; moved;)
        {
            moved = false;
            foreach (var o in occupied)
                if (o.Left < x + width && o.Right > x) { x = o.Left - width - Px(8); moved = true; }
        }
        return Math.Clamp(x, taskbar.Left, Math.Max(taskbar.Left, taskbar.Right - width));
    }

    bool FullscreenActive(Rectangle monitor)
    {
        IntPtr fg = ReadoutNative.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == Handle || ShellClasses.Contains(ReadoutNative.ClassName(fg))) return false;
        if (!ReadoutNative.GetWindowRect(fg, out var r)) return false;
        return r.Left <= monitor.Left && r.Top <= monitor.Top && r.Right >= monitor.Right && r.Bottom >= monitor.Bottom;
    }

    // ------------------------------------------------------------------ drawing

    int Px(int v) => (int)Math.Round(v * dpi / 96.0);
    float Px(float v) => v * dpi / 96f;

    /// One line per device with a chosen metric, two lines per block, blocks side by side; each column is as wide as its
    /// metric's widest text, so the values never jitter.
    void Relayout()
    {
        var s = host.Settings;
        labelFont?.Dispose(); valueFont?.Dispose();
        labelFont = new Font("Segoe UI", Px(s.FontSize - 1f), FontStyle.Regular, GraphicsUnit.Pixel);
        valueFont = new Font("Segoe UI Semibold", Px((float)s.FontSize), FontStyle.Regular, GraphicsUnit.Pixel);
        var lines = Enum.GetValues<ThermalsDevice>()
            .Select(d => new Line(d, ThermalsMetrics.All.Where(m => m.Device == d && s.Metrics.Contains(m.Id)).ToArray()))
            .Where(l => l.Fields.Length > 0).ToList();
        if (lines.Count == 0) lines.Add(new Line(ThermalsDevice.Cpu, [ThermalsMetrics.All[0]]));
        using var probe = new Bitmap(1, 1);
        using var g = Graphics.FromImage(probe);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        float pad = Px(8f), gap = Px(7f), blockGap = Px(14f), x = pad;
        blocks = [];
        foreach (var pair in lines.Chunk(2))
        {
            float labelX = x;
            x += pair.Max(l => Glyph(l.Device) ? Px(14f) : Measure(g, ThermalsMetrics.Label(l.Device), labelFont));
            int columns = pair.Max(l => l.Fields.Length);
            var widths = new float[columns]; var rights = new float[columns];
            for (int c = 0; c < columns; c++)
            {
                int col = c;
                widths[c] = pair.Where(l => col < l.Fields.Length).Max(l => Measure(g, l.Fields[col].Template, valueFont));
                x += gap + widths[c];
                rights[c] = x;
            }
            blocks.Add(new Block(labelX, pair, rights, widths));
            x += blockGap;
        }
        x -= blockGap;
        size = new Size((int)Math.Ceiling(x + pad), Math.Max(Px(24), taskbar.Height));
    }

    static bool Glyph(ThermalsDevice d) => d is ThermalsDevice.Cpu or ThermalsDevice.Gpu or ThermalsDevice.Cooler;
    static float Measure(Graphics g, string text, Font font) => g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic).Width;

    void Render()
    {
        if (!IsHandleCreated || size.Width <= 0 || size.Height <= 0 || labelFont == null) return;
        using var bitmap = Draw();
        ReadoutNative.UpdateLayered(Handle, bitmap, pos);
    }

    Bitmap Draw()
    {
        var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        // Alpha 1 is invisible but keeps the whole strip clickable (alpha 0 would let clicks through).
        g.Clear(Color.FromArgb(1, 0, 0, 0));
        var bounds = new RectangleF(0, Px(4f), size.Width, Math.Max(1, size.Height - 2 * Px(4f)));
        if (surface is { } tint)
        {
            using var fill = new SolidBrush(tint);
            using var outline = Rounded(bounds, Px(4f));
            g.FillPath(fill, outline);
        }
        if (hover || dragging)
        {
            float inset = Math.Max(Px(2f), (size.Height - Px(40f)) / 2);
            using var path = surface != null ? Rounded(bounds, Px(4f)) : Rounded(new RectangleF(Px(1f), inset, size.Width - Px(2f), size.Height - 2 * inset), Px(5f));
            using var brush = new SolidBrush(light ? Color.FromArgb(22, 0, 0, 0) : Color.FromArgb(24, 255, 255, 255));
            g.FillPath(brush, path);
        }
        float rowOffset = Px(host.Settings.FontSize * 0.667f);
        foreach (var block in blocks)
            for (int i = 0; i < block.Lines.Length; i++)
                DrawLine(g, block, block.Lines[i], block.Lines.Length == 1 ? size.Height / 2f : size.Height / 2f + (i == 0 ? -rowOffset : rowOffset));
        // New serious stability events: a small red dot; the menu and the flyout say what they are.
        if (host.OpenStabilityEvents().Any(e => e.Serious))
        {
            float d = Px(6f);
            using var dot = new SolidBrush(Color.FromArgb(0xd0, 0x3b, 0x3b));
            g.FillEllipse(dot, size.Width - d - Px(3f), Px(6f), d, d);
        }
        return bitmap;
    }

    void DrawLine(Graphics g, Block block, Line line, float centerY)
    {
        float rowH = Px(host.Settings.FontSize + 4f), top = centerY - rowH / 2;
        Color text = light ? Color.FromArgb(255, 26, 26, 26) : Color.White;
        Color dim = light ? Color.FromArgb(150, 0, 0, 0) : Color.FromArgb(165, 255, 255, 255);
        if (Glyph(line.Device)) DrawGlyph(g, line.Device, new RectangleF(block.LabelX, centerY - Px(7f), Px(14f), Px(14f)), text);
        else
        {
            using var dimBrush = new SolidBrush(dim);
            string label = ThermalsMetrics.Label(line.Device);
            g.DrawString(label, labelFont, dimBrush, new RectangleF(block.LabelX, top, Measure(g, label, labelFont) + Px(4f), rowH), LeftFormat);
        }
        var reading = host.Reading; int? cooler = host.CoolerPercent;
        for (int c = 0; c < line.Fields.Length; c++)
        {
            var metric = line.Fields[c];
            using var brush = new SolidBrush(ValueColor(host.Settings, metric, reading, light) ?? text);
            var rect = new RectangleF(block.ColumnRights[c] - block.ColumnWidths[c] - Px(4f), top, block.ColumnWidths[c] + Px(4f), rowH);
            g.DrawString(metric.Format(reading, cooler), valueFont, brush, rect, RightFormat);
        }
    }

    /// The warn or hot colour of a CPU or GPU temperature past its threshold; null keeps the text colour.
    internal static Color? ValueColor(ThermalsSettings.Values settings, ThermalsMetric metric, HardwareReading reading, bool light)
    {
        if (settings.Thresholds(metric.Id) is not var (warn, hot) || ThermalsMetrics.Raw(metric, reading) is not { } v) return null;
        if (v >= hot) return light ? Color.FromArgb(196, 43, 28) : Color.FromArgb(255, 107, 107);
        if (v >= warn) return light ? Color.FromArgb(157, 93, 0) : Color.FromArgb(255, 200, 61);
        return null;
    }

    // Small monochrome device marks at the taskbar's DPI (taskbar-thermals DeviceGlyphs.cs).
    static void DrawGlyph(Graphics g, ThermalsDevice device, RectangleF bounds, Color color)
    {
        var saved = g.Save();
        g.TranslateTransform(bounds.X, bounds.Y);
        g.ScaleTransform(bounds.Width / 16f, bounds.Height / 16f);
        using var pen = new Pen(color, 1.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(color);
        if (device == ThermalsDevice.Cpu)
        {
            g.DrawRectangle(pen, 3.5f, 3.5f, 9, 9);
            g.DrawRectangle(pen, 6, 6, 4, 4);
            foreach (float p in new[] { 5f, 8f, 11f })
            {
                g.DrawLine(pen, p, 1, p, 3.5f); g.DrawLine(pen, p, 12.5f, p, 15);
                g.DrawLine(pen, 1, p, 3.5f, p); g.DrawLine(pen, 12.5f, p, 15, p);
            }
        }
        else if (device == ThermalsDevice.Gpu)
        {
            g.DrawRectangle(pen, 2, 4, 12, 8);
            g.DrawLine(pen, 1, 2, 1, 14);
            g.DrawLine(pen, 4, 12, 4, 14);
            g.DrawLine(pen, 6, 12, 6, 14);
            g.DrawEllipse(pen, 6, 5.8f, 4.4f, 4.4f);
            g.DrawLine(pen, 12, 6, 12, 10);
        }
        else
        {
            g.TranslateTransform(8, 8);
            for (int blade = 0; blade < 3; blade++)
            {
                using var path = new GraphicsPath();
                path.AddBezier(1.3f, -0.6f, 7, -7, -0.5f, -9, -1.2f, -3);
                path.AddBezier(-1.2f, -3, -1.5f, -1, -0.4f, -0.5f, 1.3f, -0.6f);
                g.FillPath(brush, path);
                g.RotateTransform(120);
            }
            g.FillEllipse(brush, -1.5f, -1.5f, 3, 3);
        }
        g.Restore(saved);
    }

    static StringFormat MakeFormat(StringAlignment alignment)
    {
        var f = (StringFormat)StringFormat.GenericTypographic.Clone();
        f.Alignment = alignment;
        f.LineAlignment = StringAlignment.Center;
        f.FormatFlags |= StringFormatFlags.NoWrap;
        return f;
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

#if DEBUG
    /// Verification: the strip as it would draw a reading at a scale and theme, without a taskbar.
    internal Bitmap SnapshotForVerification(int scaleDpi, bool lightTheme, Color? tint = null)
    {
        dpi = scaleDpi; light = lightTheme; surface = tint;
        taskbar = new Rectangle(0, 0, 1920, Px(48));
        Relayout();
        return Draw();
    }
    internal Size SizeForVerification => size;
    internal void DragForVerification(int fromX, int toX)
    {
        pos.X = fromX; dragging = true; dragMoved = true; pos.X = ClampX(toX); dragging = false;
        SaveOffset();
    }
#endif

    int ClampX(int x) => Math.Clamp(x, taskbar.Left, Math.Max(taskbar.Left, taskbar.Right - size.Width));

    void SaveOffset() => ThermalsSettings.Set("offset", (int)Math.Round((taskbar.Right - pos.X - size.Width) * 96.0 / dpi));

    // ------------------------------------------------------------------ mouse

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Render(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Render(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        dragging = true; dragMoved = false;
        dragStartCursor = Cursor.Position.X; dragStartLeft = pos.X;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!dragging) return;
        int x = ClampX(dragStartLeft + Cursor.Position.X - dragStartCursor);
        // A few pixels of jitter during a click are not a drag.
        if (!dragMoved && Math.Abs(x - dragStartLeft) < Px(4)) return;
        if (x == pos.X) return;
        dragMoved = true;
        pos.X = x;
        ReadoutNative.SetWindowPos(Handle, ReadoutNative.HWND_TOPMOST, pos.X, pos.Y, 0, 0, ReadoutNative.SWP_NOSIZE | ReadoutNative.SWP_NOACTIVATE);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && dragging)
        {
            dragging = false;
            if (dragMoved)
            {
                try { SaveOffset(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                Render();
            }
            else { Render(); host.ToggleFlyout(); }
        }
        else if (e.Button == MouseButtons.Right)
        {
            // Without the foreground the menu would not close on a click elsewhere.
            ReadoutNative.SetForegroundWindow(Handle);
            host.Menu.Show(Cursor.Position);
        }
    }
}

/// The dark menu of taskbar-thermals (Back 43, Hot 65, Line 75).
internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    internal DarkMenuRenderer() : base(new DarkColors()) => RoundedEdges = false;

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Color.White : Color.FromArgb(170, 170, 170);
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        using var pen = new Pen(Color.White, Math.Max(1.5f, r.Height / 9f));
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawLines(pen, [
            new PointF(r.Left + r.Width * 0.18f, r.Top + r.Height * 0.52f),
            new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.76f),
            new PointF(r.Left + r.Width * 0.84f, r.Top + r.Height * 0.26f)]);
    }

    sealed class DarkColors : ProfessionalColorTable
    {
        static readonly Color Back = Color.FromArgb(43, 43, 43), Hot = Color.FromArgb(65, 65, 65), Line = Color.FromArgb(75, 75, 75);
        public override Color ToolStripDropDownBackground => Back;
        public override Color ImageMarginGradientBegin => Back;
        public override Color ImageMarginGradientMiddle => Back;
        public override Color ImageMarginGradientEnd => Back;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hot;
        public override Color MenuItemSelected => Hot;
        public override Color MenuItemSelectedGradientBegin => Hot;
        public override Color MenuItemSelectedGradientEnd => Hot;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Back;
        public override Color CheckBackground => Back;
        public override Color CheckSelectedBackground => Hot;
        public override Color CheckPressedBackground => Hot;
    }
}

internal static class ReadoutNative
{
    internal const int WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    internal static readonly IntPtr HWND_TOPMOST = new(-1);
    internal const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, EVENT_SYSTEM_FOREGROUND = 0x3;

    internal static bool LightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int v && v != 0;
    }

    /// StartAllBack's separated tray segment draws its own surface under the tray: the readout matches it. Only the two
    /// layout values are read (LegacyTaskbar, TaskbarOneSegment); the ordinary taskbar needs no surface (null).
    internal static Color? SurfaceColor(IntPtr taskbar, int dpi, bool light, Color? previous)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\StartIsBack");
        if (key?.GetValue("LegacyTaskbar") is not int legacy || legacy != 1 || key.GetValue("TaskbarOneSegment") is not int one || one != 0) return null;
        return TryReadTrayBackground(taskbar, dpi, out var color) ? color : previous ?? (light ? Color.FromArgb(0xf9, 0xf9, 0xf9) : Color.FromArgb(0x1f, 0x1f, 0x1f));
    }

    /// Three empty tray-margin pixels, never an image or another window's contents; only while the pointer is away
    /// from the tray, its overflow is closed and the points belong to the taskbar.
    static bool TryReadTrayBackground(IntPtr taskbar, int dpi, out Color color)
    {
        color = default;
        var notify = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        if (notify == IntPtr.Zero || !GetWindowRect(notify, out var bounds) || !GetCursorPos(out var cursor)) return false;
        var area = bounds.ToRectangle();
        bool overflow = IsWindowVisible(FindWindow("NotifyIconOverflowWindow", null)) || IsWindowVisible(FindWindow("TopLevelWindowForOverflowXamlIsland", null));
        if (area.Width <= 0 || area.Height <= 0 || overflow || area.Contains(cursor.X, cursor.Y)) return false;
        int x = bounds.Left + (int)Math.Round(4f * dpi / 96f);
        var points = new[] { 1, 2, 3 }.Select(n => new POINT { X = x, Y = bounds.Top + (bounds.Bottom - bounds.Top) * n / 4 }).ToArray();
        if (points.Any(p => GetAncestor(WindowFromPoint(p), 2) != taskbar)) return false;
        IntPtr dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return false;
        try
        {
            var pixels = points.Select(p => GetPixel(dc, p.X, p.Y)).ToArray();
            if (pixels.Any(p => p == uint.MaxValue)) return false;
            static int Median(IEnumerable<int> channel) => channel.Order().ElementAt(1);
            color = Color.FromArgb(Median(pixels.Select(p => (int)(p & 255))), Median(pixels.Select(p => (int)((p >> 8) & 255))), Median(pixels.Select(p => (int)((p >> 16) & 255))));
            return true;
        }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }

    internal static string ClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    /// The premultiplied picture onto the layered window at its position (copied row by row through a DIB section).
    internal static void UpdateLayered(IntPtr hwnd, Bitmap bitmap, Point pos)
    {
        int w = bitmap.Width, h = bitmap.Height;
        IntPtr screen = GetDC(IntPtr.Zero), memory = CreateCompatibleDC(screen);
        var header = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        IntPtr dib = CreateDIBSection(memory, ref header, 0, out IntPtr bits, IntPtr.Zero, 0), old = IntPtr.Zero;
        try
        {
            if (dib == IntPtr.Zero) return;
            var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var row = new byte[w * 4];
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    Marshal.Copy(row, 0, bits + y * w * 4, row.Length);
                }
            }
            finally { bitmap.UnlockBits(data); }
            old = SelectObject(memory, dib);
            var dst = new POINT { X = pos.X, Y = pos.Y }; var src = new POINT();
            var extent = new SIZE { Cx = w, Cy = h };
            var blend = new BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(hwnd, screen, ref dst, ref extent, memory, ref src, 0, ref blend, 2);
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(memory, old);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left, Top, Right, Bottom; public readonly Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom); }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int Cx, Cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
    internal delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindow(string className, string windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string windowName);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] internal static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventDelegate proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] internal static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] static extern bool IsWindowVisible(IntPtr hwnd);
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] static extern bool EnumWindows(EnumWindowsProc proc, IntPtr param);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    static readonly HashSet<string> NotStrips = new(StringComparer.Ordinal) { "Button", "tooltips_class32", "#32768", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

    /// Small always-on-top tool windows other programs keep on the taskbar (status strips such as the LLM Coordinator's),
    /// not Pathweft's own windows, the Start button, tooltips or menus.
    internal static List<Rectangle> TaskbarStrips(Rectangle taskbar, IntPtr own)
    {
        var strips = new List<Rectangle>();
        uint self = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            if (h == own || !IsWindowVisible(h)) return true;
            long ex = GetWindowLongPtr(h, -20).ToInt64();
            if ((ex & (WS_EX_TOPMOST | WS_EX_TOOLWINDOW)) != (WS_EX_TOPMOST | WS_EX_TOOLWINDOW)) return true;
            if (!GetWindowRect(h, out var rc)) return true;
            var r = rc.ToRectangle();
            if (r.Width <= 0 || r.Width >= taskbar.Width / 3 || r.Top < taskbar.Top - 4 || r.Bottom > taskbar.Bottom + 4 || r.Right <= taskbar.Left || r.Left >= taskbar.Right) return true;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == self || NotStrips.Contains(ClassName(h))) return true;
            strips.Add(r);
            return true;
        }, IntPtr.Zero);
        return strips;
    }
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref POINT dstPoint, ref SIZE size, IntPtr src, ref POINT srcPoint, int key, ref BLENDFUNCTION blend, int flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER header, uint usage, out IntPtr bits, IntPtr section, uint offset);
}
