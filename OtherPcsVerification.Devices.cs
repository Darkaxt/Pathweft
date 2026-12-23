#if DEBUG
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using FileExplorer.Automations;
using FileExplorer.Thermals;

namespace FileExplorer;

// PC-10 to PC-22 (docs/OTHER-PCS.md).
public partial class MainWindow
{
    async Task CheckDevicesPcsAsync(string root, Action<bool, string> check)
    {
        // PC-14: three-state power (mains, battery, unknown) + charging only when battery says Charging.
        {
            var mains = WindowEventSource.ParsePowerStatus(true, 1, 1, 80);
            var battery = WindowEventSource.ParsePowerStatus(true, 0, 1, 80);
            var unknownCode = WindowEventSource.ParsePowerStatus(true, 255, 1, 80);
            var unknownFail = WindowEventSource.ParsePowerStatus(false, 1, 1, 80);
            check(mains.Line == WindowEventSource.PowerLine.Mains
                && battery.Line == WindowEventSource.PowerLine.Battery
                && unknownCode.Line == WindowEventSource.PowerLine.Unknown
                && unknownFail.Line == WindowEventSource.PowerLine.Unknown,
                "PC-14: power parser separates mains, battery and unknown (code 255 or failed read)");

            var last = WindowEventSource.PowerLine.Mains;
            string e1 = WindowEventSource.NextPowerEvent(ref last, WindowEventSource.PowerLine.Unknown);
            string e2 = WindowEventSource.NextPowerEvent(ref last, WindowEventSource.PowerLine.Mains);
            string e3 = WindowEventSource.NextPowerEvent(ref last, WindowEventSource.PowerLine.Battery);
            check(e1 == null && e2 == null && e3 == "power.battery",
                "PC-14: mains -> unknown -> mains fires nothing, mains -> battery fires power.battery");

            var (_, notChg) = QuickControlsController.ReadBatteryFrom(BatteryChargeStatus.High, 0.80f);
            var (_, chg) = QuickControlsController.ReadBatteryFrom(BatteryChargeStatus.High | BatteryChargeStatus.Charging, 0.80f);
            var (noBatPct, noBatChg) = QuickControlsController.ReadBatteryFrom(BatteryChargeStatus.NoSystemBattery, 1.0f);
            check(!notChg && chg && noBatPct == null && !noBatChg,
                "PC-14: charging is shown only when the battery reports Charging");
        }

        // PC-15: laptop events fire only between two known states; failed detection retries with growing waits.
        {
            string lastGraphics = null;
            bool f1 = LaptopEventSource.ObserveState(ref lastGraphics, "hybrid");
            bool f2 = LaptopEventSource.ObserveState(ref lastGraphics, null);
            bool f3 = LaptopEventSource.ObserveState(ref lastGraphics, "hybrid");
            bool f4 = LaptopEventSource.ObserveState(ref lastGraphics, "discrete");
            check(!f1 && !f2 && !f3 && f4 && lastGraphics == "discrete",
                "PC-15: missing graphics reading keeps last known state and does not fire on recovery");

            var unsupported = new LaptopInfo(false, [], null, null, [], [], [], [], null, null, null, null, null);
            var failed = new LaptopInfo(false, [], null, null, [], [], [], [], null, null, "WMI unavailable", null, null);
            var dStop = LaptopEventSource.NextDelay(unsupported, 1);
            var dFail1 = LaptopEventSource.NextDelay(failed, 1);
            var dFail3 = LaptopEventSource.NextDelay(failed, 3);
            check(dStop == null && dFail1 is { } w1 && dFail3 is { } w3 && w3 > w1,
                "PC-15: conclusive unsupported stops, detection failure retries with growing waits");
        }

        // PC-16: event editor offers only events and values this PC can have.
        {
            var prevLaptop = AutomationDevices.Laptop;
            try
            {
                AutomationDevices.Laptop = new LaptopInfo(
                    Supported: true,
                    Modes: ["quiet", "balance"],
                    Mode: "balance",
                    Source: "adapter",
                    Tools: [],
                    Features: [],
                    Limits: [],
                    Fans: [],
                    Keyboard: null,
                    Config: null,
                    Error: null,
                    PresetError: null,
                    CapabilityNote: null);
                check(LaptopEventSource.HasModes() && !LaptopEventSource.HasPresets() && !LaptopEventSource.HasGraphics(),
                    "PC-16: capability gates hide unsupported preset and graphics triggers while keeping modes");
                check(LaptopEventSource.ModeChoices().Length == 2 && LaptopEventSource.GraphicsChoices().Length == 0,
                    "PC-16: mode and graphics choices reflect only values this PC supports");
            }
            finally { AutomationDevices.Laptop = prevLaptop; }
        }

        // PC-17: temperature, sensor readiness and PawnIO state are three separate facts.
        {
            using var dWithTempNoPawn = JsonDocument.Parse("""{"has_cpu_temp":true,"sensor_ready":true,"pawnio":false,"pawnio_state":"unknown"}""");
            var h1 = HardwareHealth.Parse(dWithTempNoPawn.RootElement);
            var (lbl1, ok1) = h1.CpuTempChip();

            using var dMissingStopped = JsonDocument.Parse("""{"has_cpu_temp":false,"sensor_ready":true,"pawnio":false,"pawnio_state":"stopped"}""");
            var h2 = HardwareHealth.Parse(dMissingStopped.RootElement);
            var (lbl2, ok2) = h2.CpuTempChip();

            using var dMissingUnknown = JsonDocument.Parse("""{"has_cpu_temp":false,"sensor_ready":true,"pawnio":false,"pawnio_state":"unknown"}""");
            var h3 = HardwareHealth.Parse(dMissingUnknown.RootElement);
            var (lbl3, ok3) = h3.CpuTempChip();

            using var dLegacy = JsonDocument.Parse("""{"pawnio":false}""");
            var h4 = HardwareHealth.Parse(dLegacy.RootElement);
            var (lbl4, ok4) = h4.CpuTempChip();

            check(ok1 && lbl1 == "CPU temperature"
                && !ok2 && lbl2.Contains("PawnIO", StringComparison.Ordinal)
                && !ok3 && !lbl3.Contains("PawnIO", StringComparison.Ordinal)
                && !ok4 && !lbl4.Contains("PawnIO", StringComparison.Ordinal),
                "PC-17: present CPU temp is never denied; missing temp names PawnIO only when service says so");
        }

        // PC-18: spike with missing or damaged stored temperature is left out.
        {
            using var dGood = JsonDocument.Parse("""{"t":"2026-12-23T01:00:00Z","reason":"jump","before":45,"temp":72,"top":[]}""");
            using var dZero = JsonDocument.Parse("""{"t":"2026-12-23T01:00:00Z","reason":"jump","before":0,"temp":72,"top":[]}""");
            using var dMissing = JsonDocument.Parse("""{"t":"2026-12-23T01:00:00Z","reason":"jump","before":45,"top":[]}""");
            check(HardwareSpike.Parse(dGood.RootElement) != null
                && HardwareSpike.Parse(dZero.RootElement) == null
                && HardwareSpike.Parse(dMissing.RootElement) == null,
                "PC-18: spikes with missing or invalid stored temperatures are rejected");
        }

        // PC-19: RTSS reports "RTSS is not running" and backs off to 30 seconds, or checks at once on Refresh.
        {
            string fakeMap = "Pathweft-PC19-missing-" + Guid.NewGuid().ToString("N");
            using var pub = new RtssPublisher(fakeMap);
            var settings = ThermalsSettings.Read() with { Rtss = true, RtssInterval = 1000 };
            pub.Update(1000, settings, 2200);
            pub.Update(5000, settings, 2200);
            pub.Update(29000, settings, 2200);
            int probesBefore30s = pub.ProbeCountForVerification;
            pub.Update(32000, settings, 2200);
            int probesAfter30s = pub.ProbeCountForVerification;
            pub.RefreshNow();
            pub.Update(33000, settings, 2200);
            int probesAfterRefresh = pub.ProbeCountForVerification;
            check(pub.NotRunning && pub.StatusText == "RTSS is not running" && probesBefore30s == 1 && probesAfter30s == 2 && probesAfterRefresh == 3,
                "PC-19: missing RTSS marks NotRunning, probes at most every 30 s, and probes at once on Refresh");
        }

        // PC-11: CoolerInfo parses unit_choice_needed, units_count and opaque unit rows.
        {
            using var doc = JsonDocument.Parse("""{"enabled":true,"state":"choose_unit","units_count":2,"unit_choice_needed":true,"units":[{"id":"a1b2c3d4","model":"BS2 Pro","transport":"usb"},{"id":"e5f60718","model":"BS2 Pro","transport":"usb"}]}""");
            var info = CoolerInfo.Parse(doc.RootElement);
            check(info.UnitChoiceNeeded && info.UnitsCount == 2 && info.Units.Length == 2
                && CoolerClient.StateText(info.State) == "Choose a cooler",
                "PC-11: cooler_status exposes unit choice state and opaque unit list");
        }

        // PC-20: stability watcher distinguishes Ready (none), Partial and Unreadable.
        {
            var prevEvents = StabilityWatcher.FixtureEvents;
            var prevStatus = StabilityWatcher.FixtureStatus;
            try
            {
                StabilityWatcher.FixtureEvents = [];
                StabilityWatcher.FixtureStatus = StabilityStatus.Ready;
                using var wNone = new StabilityWatcher();
                wNone.Start(TimeSpan.FromDays(7));

                StabilityWatcher.FixtureStatus = StabilityStatus.Partial;
                using var wPart = new StabilityWatcher();
                wPart.Start(TimeSpan.FromDays(7));

                StabilityWatcher.FixtureStatus = StabilityStatus.Unreadable;
                using var wDenied = new StabilityWatcher();
                wDenied.Start(TimeSpan.FromDays(7));

                check(wNone.Status == StabilityStatus.Ready && wNone.Available
                    && wPart.Status == StabilityStatus.Partial && wPart.Available
                    && wDenied.Status == StabilityStatus.Unreadable && !wDenied.Available,
                    "PC-20: stability events distinguish none (Ready), only a part (Partial) and not readable (Unreadable)");
            }
            finally
            {
                StabilityWatcher.FixtureEvents = prevEvents;
                StabilityWatcher.FixtureStatus = prevStatus;
            }
        }

        // PC-22: taskbar readout stays away on side, hidden or too-narrow taskbars.
        {
            var monitor = new Rectangle(0, 0, 1920, 1080);
            var strip = new Size(220, 40);
            bool bottomOk = ReadoutForm.FitsTaskbar(new Rectangle(0, 1032, 1920, 48), monitor, strip, 96);
            bool sideNo = ReadoutForm.FitsTaskbar(new Rectangle(0, 0, 62, 1080), monitor, strip, 96);
            bool hiddenBottomNo = ReadoutForm.FitsTaskbar(new Rectangle(0, 1078, 1920, 48), monitor, strip, 96);
            bool hiddenSideNo = ReadoutForm.FitsTaskbar(new Rectangle(-60, 0, 62, 1080), monitor, strip, 96);
            bool narrowNo = ReadoutForm.FitsTaskbar(new Rectangle(0, 1032, 180, 48), monitor, strip, 96);
            check(bottomOk && !sideNo && !hiddenBottomNo && !hiddenSideNo && !narrowNo,
                "PC-22: taskbar readout fits normal bottom bar and stays away on side, hidden or too-narrow bars");
        }

        // PC-21: a fake pipe answering "unknown op" for cooler_status is probed once, then once more after Refresh.
        {
            string pipeName = "Pathweft-PC21-" + Guid.NewGuid().ToString("N");
            int coolerRequests = 0;
            using var stopPipe = new CancellationTokenSource();
            var server = Task.Run(async () =>
            {
                while (!stopPipe.IsCancellationRequested)
                {
                    try
                    {
                        using var srv = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                        await srv.WaitForConnectionAsync(stopPipe.Token);
                        using var reader = new StreamReader(srv, Encoding.UTF8, false, 4096, leaveOpen: true);
                        using var writer = new StreamWriter(srv, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
                        while (await reader.ReadLineAsync(stopPipe.Token) is string line)
                        {
                            using var req = JsonDocument.Parse(line);
                            string op = req.RootElement.TryGetProperty("op", out var o) ? o.GetString() : "";
                            if (op == "cooler_status") Interlocked.Increment(ref coolerRequests);
                            await writer.WriteLineAsync("""{"ok":false,"error":"unknown op"}""");
                        }
                    }
                    catch (OperationCanceledException) { break; }
                    catch (IOException) { }
                }
            });
            try
            {
                var client = new NetworkClient(pipeName, "pc21-fake");
                bool refused = false;
                async Task Probe(bool force)
                {
                    if (force) refused = false;
                    if (refused) return;
                    try { await client.RequestAsync("cooler_status", null, CancellationToken.None); }
                    catch (InvalidOperationException ex) when (ex.InnerException == null && string.Equals(ex.Message, "unknown op", StringComparison.OrdinalIgnoreCase)) { refused = true; }
                }
                await Probe(false);
                await Probe(false);
                await Probe(false);
                int beforeRefresh = Volatile.Read(ref coolerRequests);
                await Probe(true);
                int afterRefresh = Volatile.Read(ref coolerRequests);
                check(refused && beforeRefresh == 1 && afterRefresh == 2,
                    "PC-21: unknown op suppresses repeated cooler_status probes until Refresh");
            }
            finally { stopPipe.Cancel(); try { await server; } catch { } }
        }

        // PC-11: real hardware service process with --cooler-fake and <log>.units.
        {
            string exe = Path.Combine(AppContext.BaseDirectory, "pathweft-hardwared.exe");
            if (File.Exists(exe))
            {
                string dir = Path.Combine(root, "pc11");
                Directory.CreateDirectory(dir);
                string data = Path.Combine(dir, "data");
                Directory.CreateDirectory(data);
                string fixture = Path.Combine(dir, "fixture.jsonl");
                File.WriteAllText(fixture, """{"cpu_temp":55,"gpu_temp":50}""" + "\n");
                string coolerLog = Path.Combine(dir, "cooler.log");
                string unitsFile = coolerLog + ".units";
                string pipeName = "Pathweft-PC11-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(unitsFile, "unit-a 1002\n");

                var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var a in new[] { "run", "--console", "--pipe", pipeName, "--data", data, "--fixture", fixture, "--step-ms", "200", "--cooler-fake", coolerLog })
                    start.ArgumentList.Add(a);
                using var proc = Process.Start(start);
                if (proc != null)
                {
                    proc.BeginOutputReadLine(); proc.BeginErrorReadLine();
                    var client = new NetworkClient(pipeName, "pc11-service");
                    async Task<CoolerInfo> Status()
                    {
                        using var c = new CancellationTokenSource(3000);
                        try { return await client.RequestAsync("cooler_status", null, c.Token) is { } r ? CoolerInfo.Parse(r) : null; }
                        catch { return null; }
                    }
                    try
                    {
                        CoolerInfo st = null;
                        for (int i = 0; i < 40 && (st = await Status()) == null; i++) await Task.Delay(150);
                        using (var c = new CancellationTokenSource(3000))
                            await client.RequestAsync("cooler_set", new { enabled = true }, c.Token);
                        for (int i = 0; i < 30 && ((st = await Status())?.State != "connected"); i++) await Task.Delay(150);
                        string cfgText = File.Exists(Path.Combine(data, "cooler.json")) ? File.ReadAllText(Path.Combine(data, "cooler.json")) : "";
                        check(st?.State == "connected" && !st.UnitChoiceNeeded && cfgText.Contains("unit-a", StringComparison.OrdinalIgnoreCase),
                            "PC-11a: one unit without saved identity auto-binds and saves SelectedUnit without asking");

                        // (b) A out, only B in -> choose_unit, nothing sent to B
                        File.WriteAllText(unitsFile, "unit-b 1002\n");
                        File.WriteAllText(coolerLog, "");
                        using (var c = new CancellationTokenSource(3000))
                            await client.RequestAsync("cooler_set", new { connection = "disconnect" }, c.Token);
                        using (var c = new CancellationTokenSource(3000))
                            await client.RequestAsync("cooler_set", new { connection = "connect" }, c.Token);
                        for (int i = 0; i < 20 && ((st = await Status())?.State != "choose_unit"); i++) await Task.Delay(150);
                        string logB = File.Exists(coolerLog) ? File.ReadAllText(coolerLog) : "";
                        check(st?.State == "choose_unit" && st.UnitChoiceNeeded && !logB.Contains("unit-b", StringComparison.OrdinalIgnoreCase),
                            "PC-11b: A out and only B present enters choose_unit and sends no report to B");

                        // (c) A and B present with B first -> only A gets reports
                        File.WriteAllText(unitsFile, "unit-b 1002\nunit-a 1002\n");
                        File.WriteAllText(coolerLog, "");
                        using (var c = new CancellationTokenSource(3000))
                            await client.RequestAsync("cooler_set", new { connection = "connect" }, c.Token);
                        for (int i = 0; i < 30 && ((st = await Status())?.State != "connected"); i++) await Task.Delay(150);
                        string logAB = File.Exists(coolerLog) ? File.ReadAllText(coolerLog) : "";
                        check(st?.State == "connected" && logAB.Contains("unit-a", StringComparison.OrdinalIgnoreCase) && !logAB.Contains("unit-b", StringComparison.OrdinalIgnoreCase),
                            "PC-11c: with B first and A second, only chosen unit A receives reports");

                        // (d) cooler_unit selects B -> B receives reports
                        File.WriteAllText(coolerLog, "");
                        using (var c = new CancellationTokenSource(3000))
                            await client.RequestAsync("cooler_unit", new { id = "unit-b" }, c.Token);
                        for (int i = 0; i < 30 && ((st = await Status())?.State != "connected"); i++) await Task.Delay(150);
                        string logSelB = File.Exists(coolerLog) ? File.ReadAllText(coolerLog) : "";
                        check(st?.State == "connected" && logSelB.Contains("unit-b", StringComparison.OrdinalIgnoreCase),
                            "PC-11d: cooler_unit switches control to B");
                    }
                    finally
                    {
                        try { proc.StandardInput.Close(); } catch { }
                        if (!proc.WaitForExit(5000)) try { proc.Kill(true); } catch { }
                    }
                }
            }
        }

        await Task.CompletedTask;
    }
}
#endif
