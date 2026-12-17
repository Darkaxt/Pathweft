// THERM-42: Lenovo Fn+Q takeover, after THRM's Legion Fn+Q plugin (https://github.com/TIANLI0/THRM at 695dfb5,
// internal/plugins/fnqpowermode and internal/coreapp/plugins_hotkeys.go). The laptop's power mode (Fn+Q) is read from the
// firmware (LENOVO_GAMEZONE_DATA GetSmartFanMode) and, when the owner turns the takeover on, each mode picks a cooler gear.
// Like THRM, a WMI event (LENOVO_GAMEZONE_SMART_FAN_MODE_EVENT) reports a change at once, with a poll every 30 s as a safety
// net, or every 2 s when the event cannot be registered. Pathweft only reads the power mode; it never sets it.
using System.Management;

namespace Pathweft.Hardware.Cooler;

internal sealed class LenovoFnQ : IDisposable
{
    /// THRM's names for the mapped mode (raw - 1); 255 (Custom) maps to 254, THRM's GodMode.
    public static readonly string[] ModeNames = ["Quiet", "Balance", "Performance", "Extreme", "GodMode"];

    public static string ModeName(int raw) => (raw - 1) switch
    {
        0 => "Quiet",
        1 => "Balance",
        2 => "Performance",
        223 => "Extreme",
        254 => "GodMode",
        _ => "Unknown",
    };

    private readonly ILaptopFirmware firmware;
    private readonly ServiceLog log;
    private readonly Action<int> changed;
    private readonly bool events;
    private readonly object sync = new();
    private Thread thread;
    private ManualResetEventSlim stop;
    private ManagementEventWatcher watcher;
    private int lastRaw = -1;
    private string error;

    /// events: whether to register the firmware's WMI event (the real firmware); a stand-in is polled only.
    public LenovoFnQ(ILaptopFirmware firmware, ServiceLog log, Action<int> changed, bool events)
    {
        this.firmware = firmware;
        this.log = log;
        this.changed = changed;
        this.events = events;
    }

    public bool Running { get { lock (sync) return thread != null; } }
    public int Raw { get { lock (sync) return lastRaw; } }
    public string Error { get { lock (sync) return error; } }

    /// THRM's host check: a Lenovo firmware with the power mode interface.
    public bool Supported
    {
        get
        {
            try { return firmware.Supported && firmware.PowerMode() > 0; }
            catch (Exception ex) when (ex is ManagementException or InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or IOException or System.Text.Json.JsonException) { return false; }
        }
    }

    public void Start()
    {
        lock (sync)
        {
            if (thread != null) return;
            stop = new ManualResetEventSlim();
            lastRaw = -1;
            error = null;
            var signal = stop;
            thread = new Thread(() => Loop(signal)) { IsBackground = true, Name = "Lenovo Fn+Q" };
            thread.Start();
        }
    }

    public void Stop()
    {
        Thread t;
        lock (sync)
        {
            t = thread;
            thread = null;
            stop?.Set();
        }
        t?.Join(TimeSpan.FromSeconds(5));
    }

    private void Loop(ManualResetEventSlim signal)
    {
        var wake = new AutoResetEvent(false);
        TimeSpan every = TimeSpan.FromSeconds(2);
        ManagementEventWatcher w = null;
        if (events)
        {
            try
            {
                w = new ManagementEventWatcher(new ManagementScope(@"root\WMI"), new WqlEventQuery("SELECT * FROM LENOVO_GAMEZONE_SMART_FAN_MODE_EVENT"));
                w.EventArrived += (_, _) => wake.Set();
                w.Start();
                every = TimeSpan.FromSeconds(30);
            }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                w?.Dispose();
                w = null;
                Fail("the power mode event could not be registered: " + ex.Message);
            }
        }
        lock (sync) watcher = w;
        try
        {
            while (true)
            {
                Read();
                if (WaitHandle.WaitAny([signal.WaitHandle, wake], every) == 0) return;
            }
        }
        finally
        {
            lock (sync) watcher = null;
            if (w != null) { try { w.Stop(); } catch (ManagementException) { } w.Dispose(); }
            wake.Dispose();
        }
    }

    private void Read()
    {
        int raw;
        try { raw = firmware.PowerMode(); }
        catch (Exception ex) when (ex is ManagementException or InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or IOException or System.Text.Json.JsonException)
        {
            Fail("reading the power mode failed: " + ex.Message);
            return;
        }
        lock (sync)
        {
            error = null;
            if (raw == lastRaw) return;
            lastRaw = raw;
        }
        log.Write($"Cooler: the laptop's power mode is {ModeName(raw)}.");
        changed(raw);
    }

    private void Fail(string message)
    {
        lock (sync)
        {
            if (error == message) return;
            error = message;
        }
        log.Write("Cooler: Fn+Q: " + message);
    }

    public void Dispose() => Stop();
}
