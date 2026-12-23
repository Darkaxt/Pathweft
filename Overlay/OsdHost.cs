// Ported from Lenovo Legion Toolkit OsdController / FpsSensorController
// (https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit at ab16eb1b).
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Threading;
using FileExplorer.Automations;
using FileExplorer.Thermals;
using Microsoft.Win32;

namespace FileExplorer.Overlay;

/// OSD-01, OSD-03: hosts the on-screen display in Pathweft's helper (Agent.cs).
/// Always started in the helper (with no window, timer or game source until needed);
/// polls the hardware service and ETW frames only while visible and the display is on.
internal sealed class OsdHost : NativeWindow, IDisposable
{
    private const int HotkeyId = 0x504F;
    private const int WmHotkey = 0x0312;
    private const int WmPowerBroadcast = 0x0218;
    private const int PbtPowerSettingChange = 0x8013;
    private static readonly Guid GuidConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    private static readonly HashSet<string> FrameBlacklist = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "taskmgr", "ApplicationFrameHost", "System", "svchost", "csrss", "wininit", "services",
        "lsass", "winlogon", "smss", "spoolsv", "SearchIndexer", "SearchUI", "RuntimeBroker", "dwm",
        "ctfmon", "audiodg", "fontdrvhost", "taskhost", "taskhostw", "conhost", "sihost",
        "StartMenuExperienceHost", "ShellExperienceHost", "Pathweft"
    };

    internal static OsdHost Current { get; private set; }
    internal static void Start() { if (Current == null) { Current = new OsdHost(); Current.Begin(); } }
    internal static void Stop() { Current?.Dispose(); Current = null; }

    /// Shows or hides the display from any Pathweft process ("Run now" in Settings, the command line); false without a helper.
    internal static bool Request(bool show)
    {
        if (Current is { } here) { if (show) here.ShowOverlay(); else here.HideOverlay(); return true; }
        if (!EventWaitHandle.TryOpenExisting(Agent.RequestEventName(show ? "OsdShow" : "OsdHide"), out var signal)) return false;
        using (signal) return signal.Set();
    }

    /// Whether this shortcut can still be registered. Asked by the Settings window, which runs in another process than the
    /// host; the host holds only the shortcut that is saved, so ask before saving a new one.
    internal static bool ShortcutFree(string text)
    {
        if (!ThermalsHost.LaunchesForVerificationOff || CoolerHotkeys.Parse(text) is not { } key) return true;
        if (!RegisterHotKey(IntPtr.Zero, HotkeyId, key.Modifiers | 0x4000, key.Key)) return false;
        UnregisterHotKey(IntPtr.Zero, HotkeyId);
        return true;
    }

    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer poll;
    private readonly CancellationTokenSource stop = new();
    private ThermalsSettingsWatcher osdWatcher;
    private ThermalsSettingsWatcher thermalsWatcher;
    private ProcessEventSource gameSource;
    private OsdConfig config = new();
    private OsdWindow window;
    private IntPtr powerNotify;
    private readonly List<(EventWaitHandle Signal, RegisteredWaitHandle Wait)> requests = [];
    private bool hotkeyRegistered;
    private bool displayOn = true;
    private bool gameRunning;
    private bool fahrenheit;
    private bool? manualOverride;
    private int? trackedPid;
    private long lastFrameStartStamp;
    private long lastTopmostStamp;
    private bool busy;
    private bool disposed;

#if DEBUG
    internal bool ShouldShowForVerification => ShouldShow;
    internal void ApplyForVerification() => Apply();
    internal void SetGameRunningForVerification(bool running) { gameRunning = running; SyncVisibility(); }
    internal void SimulateMoveForVerification(string display, OsdPosition pos) => SaveMovedPosition(display, pos);
#endif

    internal OsdHost()
    {
        poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        poll.Tick += (_, _) => _ = PollAsync();
    }

    private void Begin()
    {
        CreateHandle(new CreateParams { Caption = "Pathweft OSD host", Parent = new IntPtr(-3) });
        Guid guid = GuidConsoleDisplayState;
        powerNotify = RegisterPowerSettingNotification(Handle, ref guid, 0);
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        fahrenheit = ThermalsSettings.Read().Fahrenheit;
        osdWatcher = OsdSettings.Watch(Apply);
        thermalsWatcher = new ThermalsSettingsWatcher(() => fahrenheit = ThermalsSettings.Read().Fahrenheit);
        Listen("OsdShow", ShowOverlay);
        Listen("OsdHide", HideOverlay);
        Apply();
    }

    private void Listen(string request, Action act)
    {
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, Agent.RequestEventName(request));
        requests.Add((signal, ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => act(), null, -1, false)));
    }

    internal void ShowOverlay() => dispatcher.BeginInvoke(() => { manualOverride = true; SyncVisibility(); });
    internal void HideOverlay() => dispatcher.BeginInvoke(() => { manualOverride = false; SyncVisibility(); });
    internal void ToggleOverlay() => dispatcher.BeginInvoke(() =>
    {
        bool visible = window is { IsVisible: true };
        manualOverride = !visible;
        SyncVisibility();
    });

    private void Apply()
    {
        if (disposed) return;
        var prev = config;
        config = OsdSettings.Read();
        // Reset manual override only when Enabled or OnlyInGames changed (never when dragging saves a position).
        if (config.Enabled != prev.Enabled || config.OnlyInGames != prev.OnlyInGames)
            manualOverride = null;
        poll.Interval = TimeSpan.FromMilliseconds(config.RefreshMs);
        BindHotkey();
        SyncGameSource();
        SyncVisibility();
    }

    private void BindHotkey()
    {
        if (hotkeyRegistered) { UnregisterHotKey(Handle, HotkeyId); hotkeyRegistered = false; }
        if (!config.Enabled || string.IsNullOrWhiteSpace(config.Shortcut)) return;
        if (CoolerHotkeys.Parse(config.Shortcut) is { } key)
            hotkeyRegistered = RegisterHotKey(Handle, HotkeyId, key.Modifiers | 0x4000, key.Key);
    }

    private void SyncGameSource()
    {
        bool needGame = config.Enabled && config.OnlyInGames;
        if (needGame && gameSource == null)
        {
            var gameStarted = new AutomationPart("game.started", []);
            gameSource = new ProcessEventSource();
            gameSource.Start([gameStarted, new AutomationPart("game.stopped", [])], sig =>
            {
                bool running = sig.Kind == "game.started";
                dispatcher.BeginInvoke(() =>
                {
                    gameRunning = running;
                    SyncVisibility();
                });
            });
            // A game already running when the display starts gives no edge event: seed from Holds().
            gameRunning = gameSource.Holds(gameStarted) == true;
        }
        else if (!needGame && gameSource != null)
        {
            gameSource.Dispose();
            gameSource = null;
            gameRunning = false;
        }
    }

    private bool ShouldShow => !disposed && displayOn && (manualOverride ?? (config.Enabled && (!config.OnlyInGames || gameRunning)));

    private void SaveMovedPosition(string display, OsdPosition pos)
    {
        OsdSettings.Update(c =>
        {
            var positions = new Dictionary<string, OsdPosition>(c.Positions, StringComparer.OrdinalIgnoreCase) { [display] = pos };
            return c with { LastDisplay = display, Positions = positions };
        });
    }

    private void SyncVisibility()
    {
        if (ShouldShow)
        {
            window ??= new OsdWindow(SaveMovedPosition);
            window.ApplyConfig(config);
            if (!window.IsVisible && ThermalsHost.LaunchesForVerificationOff) window.Show();
            if (!poll.IsEnabled) { poll.Start(); _ = PollAsync(); }
        }
        else
        {
            poll.Stop();
            window?.Hide();
            _ = StopFramesAsync();
        }
    }

    private async Task PollAsync()
    {
        if (busy || disposed || !ShouldShow) return;
        busy = true;
        try
        {
            if (window != null && (lastTopmostStamp == 0 || Stopwatch.GetElapsedTime(lastTopmostStamp) >= TimeSpan.FromSeconds(3)))
            {
                lastTopmostStamp = Stopwatch.GetTimestamp();
                window.EnsureTopmost();
            }

            var snap = await HardwareClient.SnapshotAsync(stop.Token);
            var reading = snap is { Stale: false } s ? s.Reading : HardwareReading.Empty;
            int? cooler = snap is { Stale: false, Cooler: { State: CoolerState.Connected } c } ? c.Percent : null;
            var frames = OsdFrameSample.Empty;
            if (OsdMetrics.AnyNeedsFrames(config.Items))
                frames = await PollFramesAsync(stop.Token);
            else if (trackedPid != null)
                await StopFramesAsync();

            if (!disposed && window != null)
                window.UpdateReading(reading, cooler, frames, fahrenheit);
        }
        catch (OperationCanceledException) { }
        catch { /* Hardware service unavailable: keep last or "--" */ }
        finally { busy = false; }
    }

    private async Task<OsdFrameSample> PollFramesAsync(CancellationToken cancel)
    {
        int? pid = ForegroundPid();
        if (pid == null)
        {
            if (trackedPid != null) await StopFramesAsync();
            return OsdFrameSample.Empty;
        }
        if (trackedPid != pid)
        {
            trackedPid = pid;
            lastFrameStartStamp = Stopwatch.GetTimestamp();
            await HardwareClient.FramesStartAsync(pid.Value, cancel);
        }
        var sample = await HardwareClient.FramesAsync(cancel);
        if (sample is { Active: false } && (lastFrameStartStamp == 0 || Stopwatch.GetElapsedTime(lastFrameStartStamp) >= TimeSpan.FromSeconds(5)))
        {
            lastFrameStartStamp = Stopwatch.GetTimestamp();
            await HardwareClient.FramesStartAsync(pid.Value, cancel);
        }
        return sample is { } f ? new OsdFrameSample(f.Fps, f.Low, f.Ms) : OsdFrameSample.Empty;
    }

    private async Task StopFramesAsync()
    {
        if (trackedPid == null) return;
        trackedPid = null;
        try { await HardwareClient.FramesStopAsync(CancellationToken.None); }
        catch { }
    }

    private static int? ForegroundPid()
    {
        try
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid is 0 or 4) return null;
            using var proc = Process.GetProcessById((int)pid);
            if (proc.HasExited || string.IsNullOrEmpty(proc.ProcessName) || FrameBlacklist.Contains(proc.ProcessName))
                return null;
            return (int)pid;
        }
        catch { return null; }
    }

    private void OnDisplayChanged(object sender, EventArgs e) => dispatcher.BeginInvoke(() => window?.EnsureOnScreen());

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && (int)m.WParam == HotkeyId) ToggleOverlay();
        else if (m.Msg == WmPowerBroadcast && (int)m.WParam == PbtPowerSettingChange && m.LParam != IntPtr.Zero)
        {
            var setting = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(m.LParam);
            if (setting.PowerSetting == GuidConsoleDisplayState)
            {
                displayOn = setting.Data != 0;
                dispatcher.BeginInvoke(SyncVisibility);
            }
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        poll.Stop();
        stop.Cancel();
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        foreach (var (signal, wait) in requests) { wait.Unregister(null); signal.Dispose(); }
        osdWatcher?.Dispose();
        thermalsWatcher?.Dispose();
        gameSource?.Dispose();
        if (hotkeyRegistered) { UnregisterHotKey(Handle, HotkeyId); hotkeyRegistered = false; }
        if (powerNotify != IntPtr.Zero) { UnregisterPowerSettingNotification(powerNotify); powerNotify = IntPtr.Zero; }
        _ = StopFramesAsync();
        window?.Close();
        window = null;
        DestroyHandle();
        stop.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POWERBROADCAST_SETTING
    {
        public Guid PowerSetting;
        public uint DataLength;
        public byte Data;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
}
