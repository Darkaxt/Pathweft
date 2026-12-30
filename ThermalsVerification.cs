#if DEBUG
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FileExplorer.Thermals;

namespace FileExplorer;

// THERM-01..12 verification (specialist scenario "thermals"): the hardware service in console mode with a fixture
// reading sequence on a test pipe and a scratch data folder, a fake THRM pipe, fixture stability events, and the readout,
// its menu, the alerts, the flyout, the Performance widget and page, Settings and get_thermals against them. Nothing
// is installed or started on the host; launches, balloons and the taskbar strip are intercepted (ThermalsHost).
public partial class MainWindow
{
    sealed class FakeThrm
    {
        internal readonly ConcurrentQueue<string> Requests = new();
        internal async Task Serve(string name, CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                var server = new NamedPipeServerStream(name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                try { await server.WaitForConnectionAsync(stop); }
                catch (OperationCanceledException) { server.Dispose(); break; }
                _ = Handle(server, stop);
            }
        }
        async Task Handle(NamedPipeServerStream pipe, CancellationToken stop)
        {
            using (pipe)
                try
                {
                    using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, true);
                    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
                    if (await reader.ReadLineAsync(stop) is not string first) return;
                    Requests.Enqueue(first);
                    await writer.WriteLineAsync("{\"isResponse\":true,\"success\":true,\"data\":{\"connected\":true,\"productId\":\"0x1004\",\"currentData\":{\"currentRpm\":2000}}}");
                    await Task.Delay(300, stop);
                    await writer.WriteLineAsync("{\"isEvent\":true,\"type\":\"fan-data-update\",\"data\":{\"currentRpm\":3000}}");
                    while (await reader.ReadLineAsync(stop) is string more) Requests.Enqueue(more);
                }
                catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    internal async Task VerifyThermals194(string root, Action<bool, string> check)
    {
        VerifyThermalsLearning40(check);
        VerifyRtss48(check);
        VerifyOsd238(check);
        await VerifyTuning240Async(check);
        await VerifyBattery237Async(check);
        await VerifyAboutAndHwinfo237Async(check);
        await VerifyKeysAndNotices238Async(check);
        await VerifyGraphics238Async(check);
        await VerifyModes238Async(check);
        await VerifyFirmware54Async(check);
        string exe = Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_EXE"), pipe = Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_PIPE"),
            data = Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_HARDWARE_DATA"), thrmPipe = Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_THRM_PIPE");
        if (!File.Exists(exe) || string.IsNullOrEmpty(pipe) || string.IsNullOrEmpty(data) || string.IsNullOrEmpty(thrmPipe))
        { check(false, "THERM the thermals scenario needs the hardware service executable, a test pipe, a data folder and a THRM test pipe"); return; }
        performance.AutomaticIo = false; Settings.Stats = 2; ApplyStats(); SetSinglePane(true); SetActive(Left);
        await S1Verification.Navigate(Left, root);
        async Task Settle() => await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        async Task<bool> Until(Func<bool> done, int ms = 6000)
        {
            var clock = Stopwatch.StartNew();
            while (!done()) { if (clock.ElapsedMilliseconds > ms) return false; await Task.Delay(100); await Settle(); }
            return true;
        }
        // Pipe reads are awaited, never blocked on: the UI thread must stay free.
        async Task<bool> UntilAsync(Func<Task<bool>> done, int ms = 6000)
        {
            var clock = Stopwatch.StartNew();
            while (!await done()) { if (clock.ElapsedMilliseconds > ms) return false; await Task.Delay(100); await Settle(); }
            return true;
        }
        void Capture(string name, System.Drawing.Bitmap bitmap)
        {
            string dir = Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE");
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir); bitmap.Save(Path.Combine(dir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }

        // Fixtures: the readings (CPU 50 for a second, a 12 °C rise within 0.6 s, then a full reading at CPU 90 / GPU 86,
        // which repeats), the stability events and the thermals settings, all before anything starts.
        string fixture = Path.Combine(root, "thermals-fixture.jsonl");
        var lines = new List<string>();
        for (int i = 0; i < 5; i++) lines.Add("{\"cpu_temp\":50,\"cpu_load\":10,\"gpu_temp\":45,\"gpu_load\":5,\"fans\":[]}");
        foreach (int t in new[] { 52, 58, 62 }) lines.Add("{\"cpu_temp\":" + t + ",\"cpu_load\":60,\"gpu_temp\":50,\"gpu_load\":20,\"fans\":[]}");
        lines.Add("{\"cpu_temp\":90,\"cpu_load\":40,\"cpu_power\":65,\"cpu_clock\":4800,\"soc_voltage\":1.1,\"core_voltage\":1.25,\"gpu_temp\":86,\"gpu_hotspot\":95,"
            + "\"gpu_load\":70,\"gpu_power\":220,\"gpu_mem_clock\":10000,\"gpu_mem_temp\":80,\"ram_used\":17179869184,\"ram_total\":34359738368,"
            + "\"net_down\":1000000,\"net_up\":200000,\"disk_read\":5000000,\"disk_write\":1000000,\"fans\":[{\"name\":\"CPU fan\",\"rpm\":1200,\"max\":5100},{\"name\":\"GPU fan\",\"rpm\":2550,\"max\":5100},{\"name\":\"System fan\",\"rpm\":900}],"
            + "\"parts\":[{\"kind\":\"cpu_core\",\"name\":\"Core #1\",\"temp\":88},{\"kind\":\"cpu_core\",\"name\":\"Core #2\",\"temp\":91},{\"kind\":\"memory\",\"name\":\"Memory 1\",\"temp\":45},"
            + "{\"kind\":\"storage\",\"name\":\"Test drive\",\"temp\":40},{\"kind\":\"storage\",\"name\":\"Test USB drive\",\"temp\":52,\"bus\":\"usb\"},"
            + "{\"kind\":\"storage\",\"name\":\"\",\"temp\":36},{\"kind\":\"storage\",\"name\":\"Test bridged drive\",\"temp\":null,\"bus\":\"usb\"},{\"kind\":\"board\",\"name\":\"Board\",\"temp\":38}],"
            + "\"cpu_sensors\":[{\"key\":\"cpu/Test CPU/CPU Package\",\"name\":\"CPU Package\",\"temp\":90},{\"key\":\"cpu/Test CPU/Core #1\",\"name\":\"Core #1\",\"temp\":84},"
            + "{\"key\":\"cpu/Test CPU/Core #2\",\"name\":\"Core #2\",\"temp\":91}],"
            + "\"gpu_sensors\":[{\"key\":\"gpu/Test GPU/GPU Core\",\"name\":\"GPU Core\",\"temp\":86},{\"key\":\"gpu/Test GPU/GPU Hot Spot\",\"name\":\"GPU Hot Spot\",\"temp\":95}],"
            + "\"gpus\":[{\"key\":\"nvidia:0:Test GPU\",\"name\":\"Test GPU\"}],\"gpu\":\"nvidia:0:Test GPU\"}");
        File.WriteAllLines(fixture, lines);
        var now = DateTimeOffset.Now;
        StabilityWatcher.FixtureEvents =
        [
            new(1, now.AddHours(-1), StabilityKind.Whea, 17, false),
            new(2, now.AddHours(-2), StabilityKind.Whea, 19, true),
            new(3, now.AddHours(-3), StabilityKind.UnexpectedShutdown, 0, true),
            new(4, now.AddHours(-4), StabilityKind.BugCheck, 0, true),
            new(5, now.AddDays(-10), StabilityKind.Whea, 18, true),
        ];
        ThermalsView.Verifying = true;
        ThermalsHost.LaunchesForVerification = [];
        ThermalsSettings.Set(("readout", "1"), ("alerts", "1"), ("alertseconds", "5"), ("metrics", string.Join(",", ThermalsMetrics.All.Select(m => m.Id))));

        var errors = new StringBuilder();
        string coolerLog = Path.Combine(root, "cooler-frames.log");
        // THERM-24: the fake Lenovo firmware (Custom mode, two fans topping at 5,100 RPM, the default table 1..10).
        File.WriteAllText(LaptopFake(root), LaptopState(255, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]));
        // THERM-32: Space Station and the cooler's device entries, and the laptop's WMI fan methods, are fixtures too. Nothing
        // answers at first: no device entries and no fan interface, so the earlier checks see only the fixture's fans.
        File.WriteAllText(FlydigiFake(root), FlydigiState(false, false, ConsoleSid, new()));
        File.WriteAllText(FanWmiFake(root), "{\"methods\":{}}");
        // LN-11: the laptop's controls are the recorded fake, and nothing here changes the desktop's displays.
        File.WriteAllText(LaptopHostFake(root), LaptopFixture().ToJsonString()); DisplayActions.CallsForVerification = [];
        // THERM-36, THERM-37: no drives until the drive checks write some.
        File.WriteAllText(DrivesFake(root), "[]");
        ThermalsHost.DrivesEvery = TimeSpan.FromSeconds(1);
        string framesFake = Path.Combine(root, "frames-fake.txt");
        Process Service()
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "run", "--console", "--pipe", pipe, "--data", data, "--fixture", fixture, "--step-ms", "200", "--cooler-fake", coolerLog, "--thrm-pipe", thrmPipe, "--laptop-fake", LaptopFake(root), "--flydigi-fake", FlydigiFake(root), "--fan-wmi-fake", FanWmiFake(root), "--drives-fake", DrivesFake(root), "--laptop-host-fake", LaptopHostFake(root), "--frames-fake", framesFake }) start.ArgumentList.Add(a);
            var p = Process.Start(start)!;
            p.OutputDataReceived += (_, _) => { }; p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (errors) errors.AppendLine(e.Data); };
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            return p;
        }
        async Task<bool> StopService(Process p)
        {
            p.StandardInput.Close();
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await p.WaitForExitAsync(wait.Token); return p.ExitCode == 0; }
            catch (OperationCanceledException) { p.Kill(true); return false; }
        }
        // THERM-33: an old, recent, malformed, future and torn timeline lines, and half an hour old fan rows, before the service
        // first starts.
        var seededTimeline = SeedTimeline(data);
        var fakeThrm = new FakeThrm();
        using var stopThrm = new CancellationTokenSource();
        var thrmServing = fakeThrm.Serve(thrmPipe, stopThrm.Token);
        var service = Service();
        var serviceStarted = DateTimeOffset.UtcNow;
        async Task<HardwareSnapshot> Snapshot() { using var c = new CancellationTokenSource(3000); try { return await HardwareClient.SnapshotAsync(c.Token); } catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { return null; } }
        HardwareSnapshot snap = null;
        bool answering = await UntilAsync(async () => (snap = await Snapshot()) is { Reading.GpuTemp: 86 }, 15000);
        check(answering, "THERM-01 the hardware service's console mode answers on the test pipe with the fixture readings" + (answering ? "" : ": " + errors + " " + HardwareClient.Shared.LastError));
        if (!answering) { await StopService(service); stopThrm.Cancel(); await thrmServing; return; }
        try
        {
            // THERM-01: every operation answers.
            var answers = new Dictionary<string, bool>();
            async Task Op(string op, object request)
            {
                using var c = new CancellationTokenSource(3000);
                try { answers[op] = await HardwareClient.Shared.RequestAsync(op, request, c.Token) is { ValueKind: JsonValueKind.Object or JsonValueKind.Array }; }
                catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { answers[op] = false; }
            }
            await Op("health", null); await Op("snapshot", null);
            await Op("history", new { metric = "cpu_temp", from = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O", CultureInfo.InvariantCulture), to = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) });
            await Op("sensors", null); await Op("spikes", new { limit = 10 }); await Op("configure", new { spike_jump = 10, spike_hot = 85 }); await Op("reset_max", null);
            check(answers.Count == 7 && answers.Values.All(v => v), "THERM-01 the service answers health, snapshot, history, sensors, spikes, configure and reset_max: " + string.Join(", ", answers.Select(a => a.Key + "=" + a.Value)));

            // THERM-02: the fields, and LibreHardwareMonitor only in the service.
            await UntilAsync(async () => (snap = await Snapshot()) is { Reading.CpuTemp: 90 });
            var r = snap.Reading;
            check(r is { CpuTemp: 90, CpuLoad: 40, CpuPower: 65, CpuClock: 4800, SocVoltage: 1.1, CoreVoltage: 1.25, GpuTemp: 86, GpuHotspot: 95, GpuLoad: 70, GpuPower: 220, GpuMemClock: 10000, GpuMemTemp: 80 }
                && r.RamUsed == 17179869184 && r.RamTotal == 34359738368 && r.NetDown == 1000000 && r.NetUp == 200000 && r.DiskRead == 5000000 && r.DiskWrite == 1000000
                && r.Fans is [{ Name: "CPU fan", Rpm: 1200 }, { Name: "GPU fan", Rpm: 2550 }, { Name: "System fan", Rpm: 900 }],
                "THERM-02 the service reports every reading field: CPU temperature, usage, power, clock and voltages, GPU temperature, hotspot, memory, usage, power and clock, RAM, network, disk and fans");
            check(!File.Exists(Path.Combine(AppContext.BaseDirectory, "LibreHardwareMonitorLib.dll")) && AppDomain.CurrentDomain.GetAssemblies().All(a => a.GetName().Name != "LibreHardwareMonitorLib"),
                "THERM-02 Pathweft itself neither ships next to nor loads LibreHardwareMonitor; only the hardware service opens sensors");

            // THERM-04: the 12 °C rise within 5 s is a jump spike, in spikes.csv with its columns and as the snapshot's last spike.
            HardwareSpike[] spikeRows = [];
            bool jumped = await UntilAsync(async () => (spikeRows = await SpikesNow()).Any(s => s is { Reason: "jump", Before: 50, Temp: 62 }));
            async Task<HardwareSpike[]> SpikesNow() { using var c = new CancellationTokenSource(3000); try { return await HardwareClient.SpikesAsync(50, c.Token) ?? []; } catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { return []; } }
            string csv = Path.Combine(data, "spikes.csv");
            string[] csvLines = File.Exists(csv) ? SharedLines(csv) : [];
            snap = await Snapshot();
            check(jumped && csvLines.Length >= 2 && csvLines[0].TrimStart('\uFEFF') == "Time,Reason,CPU °C before,CPU °C,CPU %,GPU °C,GPU %,Top CPU processes"
                && csvLines.Skip(1).Any(l => l.Contains("jump +12°C")) && snap?.LastSpike != null && spikeRows.All(s => s.Top != null),
                $"THERM-04 a 12 °C rise within 5 s is logged as a jump spike (before 50, now 62), in spikes.csv with taskbar-thermals' columns ({csvLines.Length} lines) and as the snapshot's last spike");

            // THERM-05..07: the helper's host (the readout, its menu, the alerts), started in this process with launches intercepted.
            ThermalsHost.Start();
            var host = ThermalsHost.Current;
            check(!host.Settings.Rtss && host.PollIntervalForVerification == 1000,
                $"THERM-48 audit 191: a readout/alerts host starts at the normal poll interval when RTSS is off (actual {host.PollIntervalForVerification} ms)");
            bool hostReading = await Until(() => host.Readout != null && host.Reading.CpuTemp == 90);
            check(hostReading && host.Tray == null, "THERM-05, TRAY-01 the readout follows thermals.txt and reads the service, and there is no thermals icon beside it");
            var sizes = new List<string>(); bool drawn = true;
            foreach (int dpi in new[] { 96, 144, 192 })
                foreach (bool light in new[] { false, true })
                {
                    using var bitmap = host.Readout.SnapshotForVerification(dpi, light);
                    int ink = 0;
                    for (int y = 0; y < bitmap.Height; y += 2) for (int x = 0; x < bitmap.Width; x += 2) if (bitmap.GetPixel(x, y).A > 40) ink++;
                    drawn &= ink > 40 && bitmap.Height == (int)Math.Round(48 * dpi / 96.0);
                    sizes.Add($"{dpi}{(light ? "L" : "D")} {bitmap.Width}x{bitmap.Height} ink {ink}");
                    // The strip is transparent like the taskbar it sits on; the capture puts it on that taskbar's colour.
                    using var shot = new System.Drawing.Bitmap(bitmap.Width, bitmap.Height);
                    using (var g = System.Drawing.Graphics.FromImage(shot))
                    {
                        g.Clear(light ? System.Drawing.Color.FromArgb(238, 238, 238) : System.Drawing.Color.FromArgb(28, 28, 28));
                        g.DrawImage(bitmap, 0, 0, bitmap.Width, bitmap.Height);
                    }
                    Capture($"thermals-readout-{dpi}-{(light ? "light" : "dark")}", shot);
                }
            check(drawn && host.Readout.SizeForVerification.Width > 200, "THERM-05 the readout draws every metric at 100, 150 and 200 % in the dark and light themes: " + string.Join(", ", sizes));
            using (host.Readout.SnapshotForVerification(96, false)) { }
            var bar = new System.Drawing.Rectangle(0, 0, 1920, 48);
            int left = ReadoutForm.Place(bar, new System.Drawing.Rectangle(1700, 0, 220, 48), null, 200, 96), offset = ReadoutForm.Place(bar, null, 100, 200, 96),
                noTray = ReadoutForm.Place(bar, null, null, 200, 96), leftTray = ReadoutForm.Place(bar, new System.Drawing.Rectangle(100, 0, 220, 48), null, 200, 96),
                scaled = ReadoutForm.Place(bar, null, 100, 200, 144), wide = ReadoutForm.Place(bar, null, null, 3000, 96);
            check(left == 1492 && offset == 1620 && noTray == 1460 && leftTray == 1460 && scaled == 1570 && wide == 0,
                $"THERM-05 the readout sits left of the notification area, at a dragged offset, scaled, and inside the taskbar: {left} {offset} {noTray} {leftTray} {scaled} {wide}");
            // another program's strip left of the tray (as the LLM Coordinator status), and a second one left of that
            var coordinator = new System.Drawing.Rectangle(1480, 0, 214, 48);
            int dodged = ReadoutForm.Place(bar, new System.Drawing.Rectangle(1700, 0, 220, 48), null, 200, 96, new[] { coordinator }),
                twice = ReadoutForm.Place(bar, new System.Drawing.Rectangle(1700, 0, 220, 48), null, 200, 96, new[] { coordinator, new System.Drawing.Rectangle(1200, 0, 100, 48) }),
                apart = ReadoutForm.Place(bar, new System.Drawing.Rectangle(1700, 0, 220, 48), null, 200, 96, new[] { new System.Drawing.Rectangle(400, 0, 100, 48) }),
                draggedOver = ReadoutForm.Place(bar, null, 100, 200, 96, new[] { new System.Drawing.Rectangle(1600, 0, 100, 48) });
            check(dodged == 1272 && twice == 992 && apart == 1492 && draggedOver == 1620,
                $"THERM-05 the readout steps left of other programs' taskbar strips, past each in turn, not for one elsewhere, and keeps a dragged position: {dodged} {twice} {apart} {draggedOver}");
            int width = host.Readout.SizeForVerification.Width;
            host.Readout.DragForVerification(1400, 1000);
            check(ThermalsSettings.Read().OffsetFromRight == 920 - width, $"THERM-05 a drag keeps the position as an offset from the taskbar's right edge ({ThermalsSettings.Read().OffsetFromRight}, expected {920 - width})");
            var values = ThermalsSettings.Read(); var cpuTemp = ThermalsMetrics.All[0];
            check(ReadoutForm.ValueColor(values, cpuTemp, HardwareReading.Empty with { CpuTemp = 80 }, false) == System.Drawing.Color.FromArgb(255, 200, 61)
                && ReadoutForm.ValueColor(values, cpuTemp, HardwareReading.Empty with { CpuTemp = 90 }, false) == System.Drawing.Color.FromArgb(255, 107, 107)
                && ReadoutForm.ValueColor(values, cpuTemp, HardwareReading.Empty with { CpuTemp = 90 }, true) == System.Drawing.Color.FromArgb(196, 43, 28)
                && ReadoutForm.ValueColor(values, cpuTemp, HardwareReading.Empty with { CpuTemp = 70 }, false) == null,
                "THERM-05 a CPU at 80 °C is drawn in the warn colour, at 90 °C in the hot colour, at 70 °C in the text colour");

            // THERM-06: the menu's items and actions.
            await Until(() => host.Settings.OffsetFromRight != null);
            await Until(() => host.MenuForVerification().Any(i => i.StartsWith("Maximum: CPU 90°C")));
            var menu = host.MenuForVerification();
            if (!menu.Any(i => i.StartsWith("Maximum: CPU ")))
            {
                var direct = await Snapshot();
                menu = [.. menu, $"[service max {direct?.MaxCpu}/{direct?.MaxGpu} since {direct?.MaxSince:O}, sample {direct?.Time:O}, stale {direct?.Stale}]"];
            }
            check(menu.Any(i => i.StartsWith("Maximum: CPU 90°C · GPU 86°C") && i.EndsWith(" (info)")) && menu.Any(i => i.StartsWith("Last spike: ") && i.EndsWith(" (info)"))
                && menu.Any(i => i.StartsWith("5 new stability events · ") && i.EndsWith(" (info)"))
                && new[] { "Details", "Task Manager", "Spike log", "Settings", "Reset maximum", "Reset position", "Turn off the readout" }.All(menu.Contains)
                && menu.Any(i => i.EndsWith("Start with Windows")),
                "THERM-06 the readout's menu lists the maximums, the last spike, the new stability events and its actions: " + string.Join(" | ", menu.Where(i => !i.StartsWith("Last spike"))));
            foreach (var item in new[] { "Details", "Task Manager", "Spike log", "Settings" }) host.ClickMenuForVerification(item);
            check(ThermalsHost.LaunchesForVerification.SequenceEqual(["details", "taskmgr", "spikelog", ThermalsHost.SettingsRequest]),
                "THERM-06 Details opens the panel, Task Manager, Spike log and Settings open theirs: " + string.Join(", ", ThermalsHost.LaunchesForVerification));
            // THERM-41 (THRM's tray): automatic cooler control and the curve, from stand-in cooler answers (never the service's cooler).
            {
                string Status(string mode, string active) => "{\"state\":\"connected\",\"enabled\":true,\"config\":{\"enabled\":true,\"mode\":\"" + mode + "\",\"active_profile\":\"" + active
                    + "\",\"profiles\":[{\"id\":\"quiet\",\"name\":\"Quiet\",\"points\":[[40,1000],[80,3000]]},{\"id\":\"gaming\",\"name\":\"Gaming\",\"points\":[[40,1500],[80,4000]]}]}}";
                string current = Status("curve", "quiet");
                var sent = new List<string>();
                host.CoolerStatusForVerification = _ => Task.FromResult(CoolerInfo.Parse(System.Text.Json.JsonDocument.Parse(current).RootElement));
                host.CoolerSetForVerification = (fields, _) =>
                {
                    string json = System.Text.Json.JsonSerializer.Serialize(fields);
                    lock (sent) sent.Add(json);
                    current = json.Contains("gear") ? Status("gear", "quiet") : json.Contains("gaming") ? Status("curve", "gaming") : current;
                    return Task.FromResult(new CoolerAnswer("applied", null, null));
                };
                try
                {
                    await host.RefreshCoolerForVerification();
                    var coolerMenu = host.MenuForVerification();
                    host.ClickMenuForVerification("Automatic cooler control");
                    bool setGear = await UntilAsync(() => Task.FromResult(sent.Contains("{\"mode\":\"gear\"}")), 5000);
                    await host.RefreshCoolerForVerification();
                    var afterGear = host.MenuForVerification();
                    host.ClickCoolerCurveForVerification("Gaming");
                    bool setCurve = await UntilAsync(() => Task.FromResult(sent.Contains("{\"profile\":\"gaming\"}")), 5000);
                    check(coolerMenu.Contains("[x] Automatic cooler control") && coolerMenu.Contains("Cooler curve") && setGear && afterGear.Contains("Automatic cooler control") && setCurve
                        && host.NoticesForVerification.All(n => !n.StartsWith("Cooler")),
                        "THERM-41 the tray turns automatic cooler control off (the cooler keeps its gear) and picks the curve, through the service: " + string.Join(", ", sent) + " / " + string.Join(" | ", coolerMenu));
                    current = "{\"state\":\"disconnected\",\"enabled\":true}";
                    await host.RefreshCoolerForVerification();
                    check(!host.MenuForVerification().Any(i => i.Contains("cooler control")), "THERM-41 without a connected cooler the tray shows no cooler items");
                }
                finally { host.CoolerStatusForVerification = _ => Task.FromResult<CoolerInfo>(null); host.CoolerSetForVerification = null; await host.RefreshCoolerForVerification(); }

                // THERM-43 (THRM's hotkeys): the shortcuts parse as THRM's, and each action goes to the service with a notice.
                // No hotkey is registered: the actions run directly against stand-ins.
                check(CoolerHotkeys.Parse("Ctrl+Alt+Shift+M") is { Modifiers: 7 } && CoolerHotkeys.Parse("Shift+M") == null && CoolerHotkeys.Parse("Ctrl+") == null
                    && CoolerHotkeys.Parse("Win+F9") is { Modifiers: 8 } && CoolerHotkeys.Format(true, false, false, false, System.Windows.Forms.Keys.D5) == "Ctrl+5"
                    && CoolerHotkeys.Format(true, true, false, false, System.Windows.Forms.Keys.ControlKey) == null
                    && ThermalsSettings.Read() is { CoolerHotkeys: false, HotkeyGear: "Ctrl+Alt+Shift+M", HotkeyAuto: "Ctrl+Alt+Shift+A", HotkeyCurve: "Ctrl+Alt+Shift+C" },
                    "THERM-43 the cooler hotkeys are off by default with THRM's shortcuts, which need Ctrl, Alt or Win and one key");
                string GearStatus(string mode, string gear, int? limit) => "{\"state\":\"connected\",\"enabled\":true,\"gear\":\"" + gear + "\"" + (limit is int l ? ",\"gear_limit\":" + l : "")
                    + ",\"config\":{\"enabled\":true,\"mode\":\"" + mode + "\",\"gear\":\"" + gear + "\",\"gear_levels\":{\"quiet\":\"low\",\"standard\":\"high\",\"performance\":\"medium\",\"extreme\":\"medium\"},"
                    + "\"gear_rpm\":[[1300,1700,1900],[2100,2400,2700],[2800,3000,3300],[3500,3700,4000]],\"active_profile\":\"quiet\","
                    + "\"profiles\":[{\"id\":\"quiet\",\"name\":\"Quiet\",\"points\":[[40,1000],[80,3000]]},{\"id\":\"gaming\",\"name\":\"Gaming\",\"points\":[[40,1500],[80,4000]]}]}}";
                string hotStatus = GearStatus("curve", "quiet", null);
                var hotSent = new List<string>();
                var hotNotices = new List<string>();
                using var keys = new CoolerHotkeys
                {
                    StatusForVerification = _ => Task.FromResult(CoolerInfo.Parse(System.Text.Json.JsonDocument.Parse(hotStatus).RootElement)),
                    SetForVerification = (fields, _) => { hotSent.Add(System.Text.Json.JsonSerializer.Serialize(fields)); return Task.FromResult(new CoolerAnswer("applied", null, null)); },
                    NoticeForVerification = (title, text) => hotNotices.Add(title + ": " + text),
                };
                string gearMessage = await keys.RunAsync(CoolerHotkeys.HotkeyAction.Gear);
                hotStatus = GearStatus("gear", "performance", 3);
                await keys.RunAsync(CoolerHotkeys.HotkeyAction.Gear);
                await keys.RunAsync(CoolerHotkeys.HotkeyAction.Auto);
                await keys.RunAsync(CoolerHotkeys.HotkeyAction.Curve);
                hotStatus = "{\"state\":\"disconnected\",\"enabled\":true,\"config\":{\"enabled\":true}}";
                await keys.RunAsync(CoolerHotkeys.HotkeyAction.Auto);
                check(hotSent.SequenceEqual(["{\"mode\":\"gear\",\"gear\":\"standard\"}", "{\"mode\":\"gear\",\"gear\":\"quiet\"}", "{\"mode\":\"curve\"}", "{\"profile\":\"gaming\"}"])
                    && gearMessage == $"Gear Standard, high ({2700:N0} RPM)" && hotNotices.Count == 5 && hotNotices[^1] == "Cooler: not changed: No cooler is connected.",
                    "THERM-43 the hotkeys step to the next gear keeping its level (wrapping within the cooler's gear limit), turn automatic control on and step to the next curve, and say why nothing changed without a cooler: "
                    + string.Join(", ", hotSent) + " / " + string.Join(" | ", hotNotices));
                // Audit issue 137: no answer is "not confirmed", and a change saved for later says so.
                hotStatus = GearStatus("curve", "quiet", null);
                keys.SetForVerification = (_, _) => Task.FromResult<CoolerAnswer>(null);
                await keys.RunAsync(CoolerHotkeys.HotkeyAction.Curve);
                keys.SetForVerification = (_, _) => Task.FromResult(new CoolerAnswer("saved", null, null));
                string savedMessage = await keys.RunAsync(CoolerHotkeys.HotkeyAction.Curve);
                check(hotNotices[^2].StartsWith("Cooler: not confirmed: ") && savedMessage.EndsWith("(saved; it applies while Pathweft controls a connected cooler)"),
                    "THERM-43 a hotkey change the hardware service doesn't confirm says not confirmed, and one saved for later says so: " + string.Join(" | ", hotNotices.TakeLast(2)));
            }
            var since = (await Snapshot())?.MaxSince;
            host.ClickMenuForVerification("Reset maximum");
            check(await UntilAsync(async () => (await Snapshot())?.MaxSince > since), "THERM-06 Reset maximum restarts the service's maximums");
            host.ClickMenuForVerification("Reset position");
            check(await Until(() => ThermalsSettings.Read().OffsetFromRight == null), "THERM-06 Reset position puts the readout back beside the notification area");
            bool startup = Agent.StartsWithWindows;
            host.ClickMenuForVerification("Start with Windows");
            check(Agent.StartsWithWindows == startup, "THERM-06 Start with Windows is the helper's sign-in entry; a test profile never changes it");
            var flyout = new ThermalsFlyout(host);
            HiddenTrialPresentation.Prepare(flyout);
            try
            {
                flyout.Show(); await Settle();
                await Until(() => { _ = flyout.View.RefreshForVerificationAsync(); var now = flyout.View.ChipsForVerification; return now.Contains($"BS3 Pro {3000:N0} RPM (75%)") && now.Contains("Max CPU 90°C"); });
                var chips = flyout.View.ChipsForVerification;
                check(chips.Contains("CPU 90°C") && chips.Contains("GPU 86°C") && chips.Contains("Hotspot 95°C") && chips.Contains("Max CPU 90°C") && chips.Contains($"CPU fan {1200:N0} RPM")
                    && chips.Contains($"BS3 Pro {3000:N0} RPM (75%)") && flyout.View.SeriesForVerification.Cpu > 0,
                    "THERM-06 the panel shows the current values, fans, maximums, the cooler and the history graph: " + string.Join(", ", chips));
                // The window paints the palette background, the capture takes only the content, and the hidden presentation clears the window's own.
                if (flyout.Content is System.Windows.Controls.Panel { Background: null } flyoutRoot) flyoutRoot.Background = flyout.TryFindResource("Palette.1C2029") as System.Windows.Media.Brush;
                await Settle(); flyout.UpdateLayout();
                CaptureNetwork("thermals-flyout", flyout.Content as FrameworkElement);
                var open = ((DockPanel)((DockPanel)flyout.Content).Children[0]).Children.OfType<Button>().First();
                open.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                check(ThermalsHost.LaunchesForVerification.LastOrDefault() == ThermalsHost.PageRequest && !flyout.IsVisible, "THERM-06 Open Thermals page asks Pathweft's window for the page and closes the panel");
            }
            finally { flyout.Close(); }

            // THERM-07: sustained heat (5 s set) and the stability events, each told once.
            bool hot = await Until(() => host.NoticesForVerification.Any(n => n.StartsWith("CPU is hot | ")) && host.NoticesForVerification.Any(n => n.StartsWith("GPU is hot | ")), 12000);
            await Task.Delay(2500);
            var notices = host.NoticesForVerification.ToArray();
            check(hot && notices.Count(n => n.StartsWith("CPU is hot")) == 1 && notices.Count(n => n.StartsWith("GPU is hot")) == 1 && notices.Count(n => n.StartsWith("Stability events | 4 since")) == 1,
                "THERM-07 a CPU above 88 °C and a GPU above 85 °C for the alert time, and the serious stability events, are each told once: " + string.Join(" / ", notices.Select(n => n.Split(" | ")[0])));
            var alert = new SustainedAlert(); var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
            bool[] steps = [alert.Check(t0, 90, 88, 5), alert.Check(t0.AddSeconds(4), 90, 88, 5), alert.Check(t0.AddSeconds(5), 91, 88, 5), alert.Check(t0.AddSeconds(6), 92, 88, 5),
                alert.Check(t0.AddSeconds(7), 80, 88, 5), alert.Check(t0.AddSeconds(8), 90, 88, 5), alert.Check(t0.AddSeconds(13), 90, 88, 5), alert.Check(t0.AddSeconds(14), null, 88, 5)];
            check(steps.SequenceEqual([false, false, true, false, false, false, true, false]), "THERM-07 an alert fires once after the alert time and again only after the value falls back: " + string.Join(",", steps));
            // A stale sample (after the alert counts: it resets the sustained alerts).
            host.AcceptForVerification(new HardwareSnapshot(DateTimeOffset.UtcNow.AddSeconds(-10), HardwareReading.Empty, null, null, null, null, true));
            check(host.Status == "Reading is stale" && host.Reading.CpuTemp == null, "THERM-05 a stale sample shows -- and says the reading is stale");
            await Until(() => host.Reading.CpuTemp == 90);
            host.ClickMenuForVerification("Turn off the readout");
            check(await Until(() => host.Readout == null) && !ThermalsSettings.Read().Readout, "THERM-06 Turn off the readout clears the setting and removes the strip");
            {
                // TRAY-01: one icon. The helper's stands in for the readout only while the window has none.
                bool lone = await Until(() => host.Tray != null) && !host.Tray.Visible;
                var window = TrayLink.AnnounceWindowIcon();
                bool withdrawn = await Until(() => host.Tray == null);
                window.Dispose();
                bool again = await Until(() => host.Tray != null);
                var on = host.Settings;
                check(lone && withdrawn && again && !ThermalsHost.WantsIcon(on with { Readout = true }, false) && !ThermalsHost.WantsIcon(on with { Alerts = false, Rtss = false, CoolerAccent = false }, false),
                    $"TRAY-01 the thermals icon shows only without the readout and without the window's icon: lone {lone}, beside the window's {!withdrawn}, after it {again}");
                int launched = ThermalsHost.LaunchesForVerification.Count;
                bool asked = TrayLink.ToggleQuickControls() && await Until(() => ThermalsHost.LaunchesForVerification.Skip(launched).Contains("quickcontrols"));
                check(asked && TrayLink.ThermalsRuns, "TRAY-01, QUICK-02 a click on the window's icon opens Quick controls in the helper");
            }

            // THERM-09: the cooler from the fake THRM pipe, read only.
            bool cooler = await Until(() => host.Cooler is { State: CoolerState.Connected, Rpm: 3000 });
            var requests = fakeThrm.Requests.ToArray();
            check(cooler && host.Cooler.Percent == 75 && host.Cooler.Name == "BS3 Pro" && requests.Length > 0 && requests.All(q => q.Contains("\"type\":\"GetDeviceStatus\"")),
                $"THERM-09 the cooler reads BS3 Pro at 3,000 RPM (75%) from the THRM pipe, which only receives status reads ({requests.Length})");
            var telemetry = new CoolerTelemetry();
            var unknown = telemetry.Accept("{\"isResponse\":true,\"success\":true,\"data\":{\"connected\":true,\"productId\":\"0x9999\"}}");
            var bs2 = telemetry.Accept("{\"isEvent\":true,\"type\":\"device-connected\",\"data\":{\"productId\":\"0x1002\"}}");
            var invalid = telemetry.Accept("{\"isEvent\":true,\"type\":\"fan-data-update\",\"data\":{\"currentRpm\":5001}}");
            var gone = telemetry.Accept("{\"isEvent\":true,\"type\":\"device-disconnected\"}");
            check(unknown.State == CoolerState.DifferentModel && bs2 is { State: CoolerState.WaitingForReading, Model: CoolerModel.Bs2Pro } && invalid.State == CoolerState.InvalidReading && gone.State == CoolerState.Disconnected
                && ThermalsMetrics.All.Last().Format(HardwareReading.Empty, null, false) == "--%",
                "THERM-09 another product, a BS2 Pro, an impossible speed and a disconnect are told apart; no reading shows --%");

            // THERM-10: the Performance widget, the CPU and GPU subtitles and the Thermals page.
            PerformanceCommand.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await paneModeWork; await Settle();
            await performance.ThermalsPollForVerification(); await Settle();
            check(performance.ThermalsCardShownForVerification && performance.ThermalsCardForVerification == "90°C · 86°C | CPU · GPU" && performance.ThermalsLinePointsForVerification > 0,
                "THERM-10 and THERM-27 the Performance strip's Thermals widget shows the CPU and GPU temperatures and the last minute's line: " + performance.ThermalsCardForVerification);
            await Until(() => performance.CpuSubtitleForVerification.StartsWith("90°C · ") && performance.GpuSubtitleForVerification.StartsWith("86°C · "), 4000);
            check(performance.CpuSubtitleForVerification.StartsWith("90°C · ") && performance.GpuSubtitleForVerification.StartsWith("86°C · "),
                "THERM-10 the CPU and GPU cards show their temperatures in their subtitles: " + performance.CpuSubtitleForVerification + " / " + performance.GpuSubtitleForVerification);
            await VerifyBatteryCard237Async(check);
            OpenThermals("page");
            check(await Until(() => performance.Selected == PerformancePanel.Thermals && performance.ThermalsViewForVerification != null), "THERM-06 the page request opens Performance, Thermals in Pathweft's window");
            var view = performance.ThermalsViewForVerification;
            await Until(() => { _ = view.RefreshForVerificationAsync(); return view.SpikesForVerification.Length > 0 && view.StabilityForVerification.Length == 5 && view.SeriesForVerification.Cpu > 0; });
            var spikeTable = view.SpikesForVerification; var events = view.StabilityForVerification;
            check(view.SeriesForVerification is { Cpu: > 0, Gpu: > 0 } && spikeTable.Any(s => s is { Reason: "jump +12°C", Before: "50", Cpu: "62" }),
                $"THERM-10 the page graphs the history ({view.SeriesForVerification.Cpu} CPU and {view.SeriesForVerification.Gpu} GPU points) and lists the spikes ({spikeTable.Length})");
            check(events.Count(e => e.Severity == "Listed only") == 1 && events.Count(e => e.Severity == "Serious") == 4 && events.All(e => e.New == "New")
                && events.Any(e => e.Title == "Corrected hardware error (WHEA 17)") && events.Any(e => e.Title == "Unexpected shutdown") && events.Any(e => e.Title == "Blue screen"),
                "THERM-08 the page lists the stability events, WHEA 17 only listed, the rest serious, all new: " + string.Join(", ", events.Select(e => e.Title + " " + e.Severity)));
            CaptureNetwork("thermals-page");
            view.MeasureForVerification(1); await Until(() => { _ = view.RefreshForVerificationAsync(); return view.SeriesForVerification.High > 200; });
            check(view.SeriesForVerification.High > 220, $"THERM-10 the power measure graphs watts (scale up to {view.SeriesForVerification.High})");
            view.MeasureForVerification(0);

            // THERM-19: the internal tabs; Cooling shows once the service answers cooler_status.
            await performance.ThermalsPollForVerification(); await performance.CheckCoolingForVerification(); await Settle();
            string stabilityLabel = performance.ThermalsTabLabelForVerification(2);
            check(performance.CoolingTabShownForVerification && stabilityLabel.StartsWith("Stability events · ") && stabilityLabel.EndsWith(" new")
                && performance.ThermalsTabLabelForVerification(0) == "Temperatures" && performance.ThermalsTabLabelForVerification(1) == "Components",
                "THERM-19 the Thermals page has the Temperatures, Components, Stability events and Cooling tabs; the stability tab counts the new events: " + stabilityLabel);
            performance.ThermalsTabForVerification(2); await Settle();
            check(view.TabForVerification == 1 && view.StabilityShownForVerification && !view.ChartShownForVerification && performance.ComponentsViewForVerification.Visibility != Visibility.Visible,
                "THERM-19 the Stability events tab shows only the events; the graph and spikes stay on Temperatures");
            performance.ThermalsTabForVerification(1); await Settle();
            var components = performance.ComponentsViewForVerification;
            await components.RefreshAsync(); await Settle();
            var mapBoxes = components.MapForVerification.Boxes ?? [];
            check(components.Visibility == Visibility.Visible && !view.IsVisible && mapBoxes.Count(b => b.Kind == "cpu_core") == 2 && mapBoxes.Any(b => b is { Kind: "cpu", Temp: 90 })
                && mapBoxes.Any(b => b is { Kind: "gpu", Temp: 86 }) && mapBoxes.Any(b => b is { Kind: "storage", Name: "Test drive", Temp: 40 }) && mapBoxes.Any(b => b is { Kind: "memory", Name: "Memory 1", Temp: 45 })
                && mapBoxes.Any(b => b is { Kind: "board", Temp: 38 }) && mapBoxes.Any(b => b.Kind == "gpu_memory"),
                "THERM-23 the Components tab draws the CPU with its cores, memory, GPU with its memory, the drive and the board from the readings: " + string.Join(", ", mapBoxes.Select(b => b.Kind + " " + b.Temp)));
            var driveRows = mapBoxes.Where(b => b.Kind == "storage").ToArray();
            check(driveRows.Length == 4 && driveRows.Any(b => b is { Name: "Test drive", Detail: "Drive's internal sensor" })
                && driveRows.Any(b => b is { Name: "Test bridged drive", Temp: null, Detail: "No temperature from the drive · USB" })
                && driveRows.Any(b => b is { Name: "Test USB drive", Temp: 52, Detail: "Drive's internal sensor · USB" })
                && driveRows.Any(b => b is { Name: "Drive", Temp: 36 }) && ComponentsMap.Describe(driveRows.First(b => b.Name == "Test USB drive")).Contains("internal sensor · USB")
                && ComponentsMap.DriveName("\0\u0001\u00A0 ", usb: true) == "USB drive" && ComponentsMap.DriveName(" Test\0 drive ", usb: false) == "Test drive",
                "THERM-23 each drive row says its temperature is the drive's internal sensor, marks USB drives, names an unnamed drive, and shows a drive without a reading as such: " + string.Join(", ", driveRows.Select(ComponentsMap.Describe)));
            // THERM-23: every drive and every memory module gets its row or stick, whatever the order and count (audit issues 119 and 121).
            {
                static HardwarePart Drive(string name, double? temp) => new("storage", name, temp);
                static HardwarePart Module(int n) => new("memory", "Test module " + n, 40 + n);
                ComponentsMap.Box[] Lay(params HardwarePart[] parts)
                {
                    var probe = new ComponentsMap();
                    probe.Set(new HardwareSnapshot(DateTimeOffset.UtcNow, HardwareReading.Empty with { Parts = parts }, null, null, null, null, false), null);
                    return probe.Boxes;
                }
                static bool Apart(ComponentsMap.Box[] rows) => rows.Zip(rows.Skip(1)).All(p => !p.First.Area.IntersectsWith(p.Second.Area));
                var emptyFirst = Lay(Drive("Test empty drive", null), Drive("Test drive A", 40), Drive("Test drive B", 41), Drive("Test drive C", 42), Drive("Test drive D", 43)).Where(b => b.Kind == "storage").ToArray();
                var emptyLast = Lay(Drive("Test drive A", 40), Drive("Test drive B", 41), Drive("Test drive C", 42), Drive("Test drive D", 43), Drive("Test empty drive", null)).Where(b => b.Kind == "storage").ToArray();
                var one = Lay(Module(1)).Where(b => b.Kind == "memory").ToArray();
                var five = Lay(Module(1), Module(2), Module(3), Module(4), Module(5)).Where(b => b.Kind == "memory").ToArray();
                var none = Lay().Where(b => b.Kind == "memory").ToArray();
                check(emptyFirst.Length == 5 && emptyLast.Length == 5 && emptyFirst.Any(b => b.Name == "Test drive D") && emptyLast.Any(b => b is { Name: "Test empty drive", Temp: null })
                    && Apart(emptyFirst) && emptyFirst.All(b => b.Area.Top >= 90 && b.Area.Bottom <= ComponentsMap.FansArea.Y - 30)
                    && one.Length == 1 && one[0].Temp == 41 && five.Length == 5 && Apart(five) && five.All(b => b.Area.Right <= 560)
                    && none.Length == 2 && none.All(b => b.Temp == null),
                    "THERM-23 five drives (a drive without a reading first or last) all get a row above the Fans section; one module draws one stick, five draw five in the memory slot, none draw two load sticks: "
                    + string.Join(", ", emptyFirst.Select(b => b.Name + " " + b.Area)) + " | " + string.Join(", ", five.Select(b => b.Area.ToString())));
            }
            // THERM-23: pointing at the map after its snapshot is lost finds nothing instead of throwing, and finds the board again
            // once readings return (audit issue 123).
            {
                var probe = new ComponentsMap();
                probe.Measure(new Size(1000, 600)); probe.Arrange(new Rect(0, 0, 1000, 600));
                var snapshot = new HardwareSnapshot(DateTimeOffset.UtcNow, HardwareReading.Empty with { Parts = [new HardwarePart("storage", "Test drive A", 40)] }, null, null, null, null, false);
                string lost, back;
                try
                {
                    probe.Set(snapshot, null);
                    probe.Set(null, null);
                    lost = probe.Hit(new Point(800, 110)) is null ? "none" : "a part";
                    probe.Set(snapshot, null);
                    back = probe.Hit(new Point(800, 110))?.Kind ?? "none";
                    if (probe.Hit(new Point(25, 575)) is { } background) back += " and " + background.Kind;
                }
                catch (Exception ex) { lost = back = ex.GetType().Name; }
                check(lost == "none" && back == "storage", "THERM-23, THERM-58 an empty map hit-tests to nothing, a part returns with readings and the board is no part to point at: " + lost + " / " + back);
            }
            // THERM-23: a memory module's or a drive's thresholds and resolution are never its reading (the service's own selection).
            (string, float?)[] module = [("DIMM #0", 47.5f), ("Temperature Sensor Resolution", 0.25f), ("Thermal Sensor Low Limit", null), ("Thermal Sensor High Limit", 60f),
                ("Thermal Sensor Critical Low Limit", null), ("Thermal Sensor Critical High Limit", 95f)];
            (string, float?)[] bridged = [("Composite Temperature", null), ("Warning Temperature", 88f), ("Critical Temperature", 92f)];
            (string, float?)[] nvme = [("Composite Temperature", 44f), ("Temperature #1", 46.5f), ("Temperature #2", 38f), ("Warning Temperature", 82f), ("Critical Temperature", 84f)];
            (string, float?)[] usbOwn = [("Temperature", 37f)];
            (string, float?)[] limitOnly = [("Thermal Sensor High Limit", 60f)];
            (string, float?)[] warningFirst = [("Warning Temperature", 82f), ("Temperature #1", 41f)];
            static float? watts(float? w, string part) => Pathweft.Hardware.PartSensors.Watts(w, part);
            check(new[] { 246.5f, 250f, 250.1f, 255f, 260f }.All(w => watts(w, "Example Laptop GPU") == w) && watts(259.86f, "Example Laptop GPU") == 259.9f
                && watts(593f, "Example Laptop GPU") == null && watts(600f, "Example GPU") == 600f && watts(2001f, "Example GPU") == null
                && watts(0f, "Example GPU") == null && watts(-1f, "Example GPU") == null && watts(float.NaN, "Example GPU") == null && watts(null, null) == null,
                "A laptop card's power up to 500 W is shown, a false reading while it wakes is not; other parts may go higher, and nothing or less is no reading");
            check(Pathweft.Hardware.PartSensors.Module(module) == 47.5f && Pathweft.Hardware.PartSensors.Module(limitOnly) == null
                && Pathweft.Hardware.PartSensors.Drive(bridged) == null && Pathweft.Hardware.PartSensors.Drive(nvme) == 44f && Pathweft.Hardware.PartSensors.Drive(usbOwn) == 37f
                && Pathweft.Hardware.PartSensors.Drive(warningFirst) == 41f,
                "THERM-23 one reading per memory module and per drive: the limits, the resolution and the warning and critical temperatures are never shown as a temperature");
            var fanBoxes = mapBoxes.Where(b => b.Kind is "cooler" or "fan").ToArray();
            var fansArea = ComponentsMap.FansArea;
            double fanMiddle = fanBoxes.Length == 0 ? 0 : fanBoxes.Average(b => b.Area.X + b.Area.Width / 2);
            double above = fanBoxes.Length == 0 ? 0 : fanBoxes[0].Area.Y - fansArea.Y, below = fanBoxes.Length == 0 ? 0 : fansArea.Bottom - fanBoxes[0].Area.Bottom - 40;
            check(fanBoxes.Any(b => b is { Kind: "fan", Name: "System fan" } && b.Detail == $"{900:N0} RPM") && fanBoxes.All(b => b.Name is not ("CPU fan" or "GPU fan"))
                && ComponentsMap.Speed(2000, CoolerClient.TopRpm).EndsWith("RPM · 50%")
                && Math.Abs(fanMiddle - (fansArea.X + fansArea.Width / 2)) < 1 && Math.Abs(above - below) < 1 && fanBoxes.All(b => fansArea.Contains(b.Area)),
                "THERM-23 the fans show their speed with its percent of the top speed (the cooler's 4,000 RPM top gear) and sit centred both ways in the Fans section: "
                + string.Join(", ", fanBoxes.Select(b => b.Name + " " + b.Detail + " at " + b.Area)));
            // THERM-23: the laptop's CPU and GPU fans sit on their parts, clear of the cores and the GPU memory.
            var partFans = mapBoxes.Where(b => b.Kind == "part_fan").ToArray();
            Rect PartArea(string kind) => mapBoxes.First(b => b.Kind == kind).Area;
            check(partFans.Length == 2 && partFans.Any(b => b.Name == "CPU fan" && b.Detail == $"{1200:N0} RPM · 24%" && PartArea("cpu").Contains(b.Area))
                && partFans.Any(b => b.Name == "GPU fan" && b.Detail == $"{2550:N0} RPM · 50%" && PartArea("gpu").Contains(b.Area))
                && partFans.All(f => mapBoxes.Where(b => b.Kind is "cpu_core" or "gpu_memory").All(b => !b.Area.IntersectsWith(f.Area))),
                "THERM-23 the laptop's CPU fan sits on the CPU and its GPU fan on the GPU, each with its speed and percent, clear of the cores and the GPU memory: "
                + string.Join(", ", partFans.Select(b => b.Name + " " + b.Detail + " at " + b.Area)));
            {
                // The owner's placement: the GPU fan in the free part left of the GPU memory, level with it; without cores the
                // CPU fan at the CPU block's centre.
                var gpuFanArea = partFans.FirstOrDefault(b => b.Name == "GPU fan")?.Area ?? Rect.Empty;
                var gpuChips = mapBoxes.Where(b => b.Kind == "gpu_memory").Select(b => b.Area).ToArray();
                var cpuBlock = PartArea("cpu");
                var loneFan = ComponentsMap.PartFanArea("CPU fan", cores: false).Value;
                static Point MidOf(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);
                check(!gpuFanArea.IsEmpty && gpuChips.Length > 0 && gpuFanArea.Right < gpuChips.Min(r => r.X) && gpuFanArea.Left > PartArea("gpu").X + 160
                    && Math.Abs(MidOf(gpuFanArea).Y - MidOf(gpuChips[0]).Y) <= 12 && (MidOf(loneFan) - MidOf(cpuBlock)).Length < 1 && cpuBlock.Contains(loneFan),
                    "THERM-23 the GPU fan sits left of the GPU memory, level with it, past the GPU's text; without cores the CPU fan is centred in the CPU block: "
                    + gpuFanArea + " " + loneFan + " in " + cpuBlock);
            }
            var componentsMap = components.MapForVerification;
            check(!componentsMap.LegendBounds.IsEmpty && componentsMap.BoardBounds.Contains(componentsMap.LegendBounds),
                "THERM-23 the cool-to-hot scale with its labels stays inside the board: " + componentsMap.LegendBounds + " in " + componentsMap.BoardBounds);
            VerifyShapes57(componentsMap, check);
            CaptureNetwork("thermals-components");
            performance.ThermalsTabForVerification(3); await Settle();
            var cooling = performance.CoolingViewForVerification;
            var coolerSettings = CoolerSettingsForVerification;
            await RefreshCoolingForVerification(); await Settle();
            check(cooling.Visibility == Visibility.Visible && cooling.InfoForVerification is { State: "off", Enabled: false } && cooling.ChipsForVerification.Contains("Cooler control is off"),
                "THERM-19 the Cooling tab shows the cooler control, off by default: " + string.Join(", ", cooling.ChipsForVerification));
            performance.ThermalsTabForVerification(0); await Settle();
            check(view.TabForVerification == 0 && view.ChartShownForVerification && !view.StabilityShownForVerification, "THERM-19 back on Temperatures the graph and spikes show again");
            view.MarkSeenForVerification();
            await Until(() => host.OpenStabilityEvents().Length == 0); // the readout follows thermals.txt through its watcher
            check(view.StabilityForVerification.All(e => e.New == "") && ThermalsSettings.Read().StabilityAck != null && host.OpenStabilityEvents().Length == 0,
                "THERM-08 Mark as seen stores the moment; the events before it are no longer new, in the page and the readout's menu");
            performance.Select(-1); await Settle();

            // THERM-11: Settings, Thermals and Services on the test profile.
            var settings = new SettingsWindow(this); HiddenTrialPresentation.Prepare(settings);
            try
            {
                // Audit issue 114: Cooler settings on a window that has just opened: its cards show after the first frame.
                settings.Show(); settings.SelectCooler(); await Settle(); settings.Body.Visibility = Visibility.Visible; await Settle();
                check(await Until(() => settings.CoolerInViewForVerification), "THERM-34 Cooler settings on a window that has just opened scrolls Settings, Thermals to the Cooler heading and its switch once the page shows");
                var rows = settings.ThermalsRowsForVerification.Children;
                var headings = rows.OfType<TextBlock>().Where(t => t.Visibility == Visibility.Visible).Select(t => t.Text).ToArray(); // the RTSS note is hidden
                var boxes = rows.OfType<CheckBox>().Select(b => b.Content as string).ToArray();
                ComboBox Choice(string name) => rows.OfType<Grid>().SelectMany(g => g.Children.OfType<ComboBox>()).FirstOrDefault(c => System.Windows.Automation.AutomationProperties.GetName(c) == name);
                // THERM-43: Cooler hotkeys (off) with its three shortcut boxes, before the cooler.
                var shortcutBoxes = rows.OfType<Grid>().Where(g => g is not CoolingView).SelectMany(g => g.Children.OfType<TextBox>()).Select(b => b.Text).ToArray();
                check(headings.SequenceEqual(["Taskbar readout", "On-screen display", "Temperature colours", "Spike log", "Alerts", "Cooler hotkeys", "Quick controls", "Cooler"]) && boxes.Contains("Show CPU and GPU readings on the taskbar") && boxes.Contains("Alerts in the notification area")
                    && rows.OfType<CheckBox>().Any(b => b.Content as string == "Cooler hotkeys" && b.IsChecked == false)
                    && shortcutBoxes.SequenceEqual(["Ctrl+Alt+Shift+M", "Ctrl+Alt+Shift+A", "Ctrl+Alt+Shift+C", FileExplorer.Thermals.QuickControlsConfig.HotkeyDefault])
                    && Choice("CPU hot from") is { } cpuHot && cpuHot.SelectedItem?.ToString() == "85 °C" && Choice("Text size") != null && rows.OfType<WrapPanel>().First().Children.Count == ThermalsMetrics.All.Length,
                    "THERM-11 Settings, Thermals has the readout, its values, text size, colours, spike levels and alerts: " + string.Join(", ", headings));
                var coolerView = settings.CoolerViewForVerification;
                // Audit issue 115: before the service answers, the settings layout's switch, Import and options are off.
                var unanswered = new CoolingView(settingsPage: true);
                check(!unanswered.EnableForVerification.IsEnabled && !unanswered.ImportEnabledForVerification && !unanswered.LowerEnabledForVerification,
                    "THERM-34 Settings, Thermals, Cooler keeps its switch, Import THRM settings and the options off until the hardware service answers");
                bool coolerReady = await Until(() => coolerView.EnableForVerification is { IsEnabled: true } && coolerView.ImportEnabledForVerification && coolerView.LowerEnabledForVerification);
                string coolerState = CoolerClient.StateText(coolerView.InfoForVerification?.State);
                check(coolerReady && coolerView.EnableForVerification.IsChecked == false && coolerView.ChipsForVerification.Contains(coolerState),
                    "THERM-20 Settings, Thermals has the cooler switch, off, enabled once the hardware service answers, with the cooler's state: " + coolerState);
                check(coolerView is { SettingsPageForVerification: true, ShowsLowerForVerification: true, ShowsCurveForVerification: false, ImportShownForVerification: true, SettingsLinkForVerification: null }
                    && coolerView.EnableForVerification.Parent is FrameworkElement { Parent: CoolingView switchOwner } && ReferenceEquals(switchOwner, coolerView)
                    && cooling is { SettingsPageForVerification: false, ShowsLowerForVerification: false, ShowsCurveForVerification: true, ImportShownForVerification: false } && cooling.SettingsLinkForVerification != null,
                    "THERM-34 Settings, Thermals, Cooler shows the view's own switch (audit issue 113: it follows the service like the tab's), Import THRM settings, the lights, the cooler options, Sensors, Schedules, Share curves and Device information; the Cooling tab keeps the switch, the mode and the curve with Cooler settings, without them");
                check(SettingsWindow.UnlikeButtonsForVerification(coolerView) is { Length: 0 } && SettingsWindow.UnlikeButtonsForVerification(cooling) is { Length: > 0 },
                    "#896 the cooler's buttons look like the others in Settings, and in the Thermals view as they did: " + string.Join(", ", SettingsWindow.UnlikeButtonsForVerification(coolerView)));
                CaptureNetwork("thermals-settings", settings.Content as FrameworkElement);
                var jump = Choice("A jump of");
                jump.SelectedItem = jump.Items.Cast<object>().First(c => c.ToString() == "15 °C in 5 s");
                string config = Path.Combine(data, "config.json");
                check(await Until(() => File.Exists(config) && SharedText(config).Replace(" ", "").Contains("\"spike_jump\":15")) && ThermalsSettings.Read().SpikeJump == 15,
                    "THERM-11 changing the spike jump saves it and sends it to the service (configure)");
                settings.ShowPage(SettingsWindow.SettingsPage.Thermals); await settings.RefreshHardwareService(); await Settle();
                var serviceChips = (settings.HardwareServiceChips.ItemsSource as IEnumerable<SettingsWindow.ServiceChip> ?? []).Select(c => c.Text).ToArray();
                var serviceTiles = (settings.HardwareServiceTiles.ItemsSource as IEnumerable<SettingsWindow.ServiceTile> ?? []).Select(t => t.Label).ToArray();
                check(serviceChips.Contains("Running") && serviceChips.Contains("CPU temperature") && serviceChips.Length == 3 && serviceTiles.Contains("Uptime") && serviceTiles.Contains("Samples") && serviceTiles.Contains("History on disk"),
                    "THERM-11 Settings, Services shows the hardware service's state, CPU temperature, memory, uptime, samples and history: " + string.Join(", ", serviceChips.Take(2).Concat(serviceTiles)));
                await settings.VerifyHardwareServiceReads892(check);
                // Audit issue 114: Cooler settings again, with the window open on another page.
                settings.SelectCooler();
                check(await Until(() => settings.CoolerInViewForVerification), "THERM-34 Cooler settings with Settings open on another page shows Thermals scrolled to the Cooler heading and its switch");
            }
            finally { settings.Close(); }

            // THERM-14..18, THERM-22: Pathweft's own cooler control against the fake cooler (frames into a log), never a real device.
            await VerifyCooler(root, coolerLog, host, stopThrm, thrmServing, check);
            // THERM-32: schedules, share codes, Flydigi Space Station and the laptop fan readers, on fixtures.
            await VerifySchedulesAndShare(data, check);
            await VerifyFlydigi(root, data, check);
            await VerifyLaptopFanReaders(root, data, check);
            // THERM-33: the fan speed history, the cooler event timeline and the graph's Fans measure, markers and zoom.
            await VerifyFanHistoryAndTimeline(data, seededTimeline, serviceStarted, performance.ThermalsViewForVerification, check);

            // THERM-12, THERM-21: get_thermals and the cooler tools on the --performance-mcp server, through the test pipe.
            await VerifyThermalsMcp(root, check);
            {
                int framesBefore = SharedLines(coolerLog).Length;
                string turnedOff = null;
                try { await CoolerClient.SetAsync(new { enabled = false }, CancellationToken.None); } catch (InvalidOperationException e) { turnedOff = e.Message; }
                string[] frames = [];
                CoolerInfo after = null;
                for (int i = 0; i < 30 && ((after = await CoolerStatusNow()) is not { State: "off" } || !(frames = SharedLines(coolerLog))[framesBefore..].Any(f => f.Contains("\"cmd\":\"08\"") || f.Contains("\"cmd\":\"26\""))); i++) await Task.Delay(200);
                check(turnedOff == null && after is { Enabled: false, State: "off", Model: null } && frames[framesBefore..].Any(f => f.Contains("\"cmd\":\"08\"") || f.Contains("\"cmd\":\"26\"")),
                    "THERM-15 turning control off hands the fan back to the manual gear and releases the cooler: " + (turnedOff ?? after?.State));
            }
            // THERM-28 (S208): at Windows shutdown the fan stops and the light strip goes off; the gear light keeps its setting.
            // Last on this service instance: after it the cooler stays stopped until the service restarts. Windows shuts down
            // while the light programme is still uploading slowly (a frame every 250 ms, about 5 s in all): the upload is cut
            // off and the fan is stopped within Windows' 1.5 s.
            {
                bool Has(IEnumerable<string> lines, string cmd, string payload) => lines.Any(f => f.Contains($"\"cmd\":\"{cmd}\"") && f.Contains($"\"payload\":\"{payload}"));
                File.WriteAllText(coolerLog + ".slowlights", "");
                int enableMark = SharedLines(coolerLog).Length;
                await CoolerClient.SetAsync(new { enabled = true }, CancellationToken.None);
                bool uploading = await UntilAsync(async () => (await CoolerStatusNow()) is { State: "connected" } && SharedLines(coolerLog)[enableMark..].Count(f => f.Contains("\"cmd\":\"47\"")) >= 2, 30000);
                int mark = SharedLines(coolerLog).Length;
                var shutdownClock = Stopwatch.StartNew();
                using (var c = new CancellationTokenSource(10000)) await HardwareClient.Shared.RequestAsync("cooler_power", new { @event = "shutdown" }, c.Token);
                long took = shutdownClock.ElapsedMilliseconds;
                bool stoppedInTime = Has(SharedLines(coolerLog)[mark..], "21", "0000");
                string[] down = [];
                CoolerInfo atShutdown = null;
                bool off = await UntilAsync(async () => (atShutdown = await CoolerStatusNow()) is { State: "shutdown" } && Has(down = SharedLines(coolerLog)[mark..], "21", "0000") && Has(down, "46", "00"), 10000);
                await Task.Delay(1500);
                down = SharedLines(coolerLog)[mark..];
                bool committedAfter = down.Any(f => f.Contains("\"cmd\":\"43\""));
                File.Delete(coolerLog + ".slowlights");
                check(uploading && stoppedInTime && took < 2000 && off && !committedAfter && Has(down, "44", "00") && !down.Any(f => f.Contains("\"cmd\":\"48\"")),
                    $"THERM-28 at shutdown during a slow light upload the upload is cut off and the fan stops (21 0000) within the time limit ({took} ms) and the light strip goes off (44 00, 46 00) while the gear light is left alone ({down.Length} frames): " + atShutdown?.State);
                await CoolerClient.SetAsync(new { enabled = false }, CancellationToken.None);
            }

            // THERM-36, THERM-37: the drive watch's parsers and baseline, then the console service's watch on the fake drives.
            VerifyDriveData(check);
            await VerifyDriveWatch(root, ThermalsHost.Current, (done, ms) => UntilAsync(done, ms), check);
            await VerifyFramesService238Async(framesFake, check);

            ThermalsHost.Stop();
            check(ThermalsHost.Current == null, "THERM-05 the helper's thermals end with it");

            // THERM-03: history across a restart (the 10 s tier needs a bucket boundary first).
            var wait = TimeSpan.FromSeconds(22) - (DateTimeOffset.UtcNow - serviceStarted);
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            bool stopped = await StopService(service);
            // THERM-29 (audit, issue 71): Windows' device-interface arrival notices register and are removed again (opening nothing).
            string[] serviceLines = SharedLines(Path.Combine(data, "service.log"));
            check(serviceLines.Any(l => l.Contains("device-arrival notices registered")) && serviceLines.Any(l => l.Contains("device-arrival notices removed"))
                && !serviceLines.Any(l => l.Contains("device-arrival notices are unavailable") || l.Contains("removing the device-arrival notices failed")),
                "THERM-29 the service registers for Windows' HID device-interface arrival notices and removes them when it stops");
            check(serviceLines.Any(l => l.Contains("withheld")) && !serviceLines.Any(l => l.Contains("FAKE-0001") || l.Contains("FA:4E:00:00:00:01")
                || l.Contains("FA4E00000001") || l.Contains("10203040506070")),
                "THERM-30 the service log never holds the cooler's serial number or device ID, in either form, and the link snapshot after a Refresh withholds the identity answers (audit issue 77)");
            var restart = DateTimeOffset.UtcNow;
            // Issue 110: the event file is locked while the restarted service starts, so its start cannot read it.
            var timelineLock = new FileStream(Path.Combine(data, "timeline.jsonl"), FileMode.Open, FileAccess.Read, FileShare.None);
            service = Service();
            using var fresh = new NetworkClient(pipe, "hardware service");
            HardwareSeries before = null;
            await UntilAsync(async () =>
            {
                using var c = new CancellationTokenSource(3000);
                try
                {
                    var answer = await fresh.RequestAsync("history", new { metric = "cpu_temp", from = restart.AddHours(-1).ToString("O", CultureInfo.InvariantCulture), to = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) }, c.Token);
                    before = answer is { } a ? HardwareSeries.Parse("cpu_temp", a) : null;
                }
                catch (Exception e) when (e is InvalidOperationException or OperationCanceledException or IOException) { before = null; }
                return before?.Points.Any(p => p.T < restart.ToUnixTimeMilliseconds()) == true;
            }, 15000);
            int kept = before?.Points.Count(p => p.T < restart.ToUnixTimeMilliseconds()) ?? 0;
            check(stopped && kept > 0 && before.Points.Where(p => p.T < restart.ToUnixTimeMilliseconds()).Any(p => p.Max == 90),
                $"THERM-03 the console instance stops cleanly when its input closes, and a restarted one answers the history it wrote before ({kept} points before the restart)");
            // THERM-33: the timeline outlives the restart, which is recorded as a second start, also when the file was locked
            // while the service started: the kept events are read once it unlocks and nothing of them is replaced (issue 110).
            // Issue 111: while the file cannot be read the timeline answers an error, not an empty list.
            bool lockedAnswer;
            using (var c = new CancellationTokenSource(3000))
                try { lockedAnswer = await HardwareClient.TimelineAsync(restart.AddDays(-30), DateTimeOffset.UtcNow, c.Token) == null; }
                catch (InvalidOperationException) { lockedAnswer = true; }
            check(lockedAnswer, "THERM-33 while the event file cannot be read the timeline answers an error, not an empty list of events (issue 111)");
            timelineLock.Dispose();
            {
                HardwareEvent[] restartTimeline = [];
                await UntilAsync(async () => (restartTimeline = await TimelineNow(serviceStarted.AddMinutes(-1))).Count(e => e.Key == "coreStarted") >= 2, 15000);
                check(restartTimeline.Count(e => e.Key == "coreStarted") >= 2 && restartTimeline.Any(e => e.Key == "resumeFromSleep" && e.T < restart.ToUnixTimeMilliseconds()),
                    "THERM-33 the timeline is kept on disk: a restarted service answers the restartTimeline from before it and records its own start: " + restartTimeline.Count(e => e.Key == "coreStarted"));
                string[] afterLock = SharedLines(Path.Combine(data, "timeline.jsonl"));
                check(serviceLines.Length > 0 && SharedLines(Path.Combine(data, "service.log")).Any(l => l.Contains("Timeline:"))
                    && afterLock.Count(l => l.Contains("\"coreStarted\"")) >= 2 && afterLock.Any(l => l.Contains("\"resumeFromSleep\"")) && afterLock.Any(l => l.Contains("\"curveSwitched\"")),
                    $"THERM-33 a restart that cannot read the locked event file keeps its start in memory and, once the file unlocks, merges it with the kept events instead of replacing them (issue 110): {afterLock.Length} lines");
            }

            await VerifyAccentReservationAfterRestart(coolerLog, check);
            await VerifyMaintenanceAndDebug(coolerLog, check);
            await VerifyBs1(coolerLog, check);
            await VerifyQuickControlsAsync(check);
            await VerifyLaptopAsync(root, exe, check);
            await VerifyFirmwarePipeLargeImageAsync(check);
            VerifyCoolingTests(check);
            await VerifyCoolingTestLease(data, check);

            // THERM-28 on the restarted instance: the fan stop itself takes 800 ms to be accepted and is never answered. The stop
            // still ends within its one time limit (not 800 ms plus a full answer wait) and reports what it could not do.
            {
                File.WriteAllText(coolerLog + ".slowstop", "");
                await CoolerClient.SetAsync(new { enabled = true }, CancellationToken.None);
                bool backOn = await UntilAsync(async () => (await CoolerStatusNow()) is { State: "connected" }, 30000);
                var shutdownTestOwner = await BeginCoolingTestForShutdown(check); // THERM-55: a test running at shutdown
                int stopMark = SharedLines(coolerLog).Length;
                var stopClock = Stopwatch.StartNew();
                using (var c = new CancellationTokenSource(10000)) await HardwareClient.Shared.RequestAsync("cooler_power", new { @event = "shutdown" }, c.Token);
                long stopTook = stopClock.ElapsedMilliseconds;
                CoolerInfo afterSlowStop = null;
                bool reported = await UntilAsync(async () => (afterSlowStop = await CoolerStatusNow()) is { State: "shutdown", Error: { } e } && e.Contains("failed"), 5000);
                bool stopSent = SharedLines(coolerLog)[stopMark..].Any(f => f.Contains("\"cmd\":\"21\"") && f.Contains("\"payload\":\"0000"));
                await VerifyCoolingTestShutdownAfter(shutdownTestOwner, coolerLog, stopMark, check);
                File.Delete(coolerLog + ".slowstop");
                check(backOn && stopSent && stopTook < 1500 && reported,
                    $"THERM-28 a fan stop the cooler is slow to accept and never answers still ends within the shutdown time limit ({stopTook} ms) and is reported: " + afterSlowStop?.Error);
                await CoolerClient.SetAsync(new { enabled = false }, CancellationToken.None);
            }
        }
        finally
        {
            ThermalsHost.DrivesEvery = TimeSpan.FromMinutes(10);
            ThermalsHost.Stop();
            if (!service.HasExited) await StopService(service);
            service.Dispose();
            stopThrm.Cancel(); await thrmServing;
            ThermalsHost.LaunchesForVerification = null; DisplayActions.CallsForVerification = null; ThermalsView.Verifying = false; StabilityWatcher.FixtureEvents = null;
        }
    }

    static string LaptopFake(string root) => Path.Combine(root, "laptop-fake.json");
    static string FlydigiFake(string root) => Path.Combine(root, "flydigi-fake.json");
    static string FanWmiFake(string root) => Path.Combine(root, "fan-wmi.json");
    const string ConsoleSid = "S-1-5-21-1000-2000-3000-1001";

    /// The fake Flydigi host: nodes by name with their Security value (base64 or null), present, and the live descriptor.
    static string FlydigiState(bool installed, bool running, string sid, Dictionary<string, (string Security, bool Present, string Live)> nodes, params string[] failing) => JsonSerializer.Serialize(new
    {
        service_installed = installed, service_running = running, console_sid = sid,
        nodes = nodes.ToDictionary(n => n.Key, n => (object)new { security = n.Value.Security, present = n.Value.Present, live = n.Value.Live, fail_write = failing.Contains(n.Key) }),
    });

    /// A THRM-style share code cut before its Adler-32 checksum (all the deflate data, no trailer).
    static string ShareCodeWithoutChecksum(string json)
    {
        using var packed = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(Encoding.UTF8.GetBytes(json));
        return "B2C1." + Convert.ToBase64String(packed.ToArray()[..^4]).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// Replaces a fixture the service reads while it runs, in one step (a reader never sees half a file).
    static async Task WriteFixture(string path, string text)
    {
        string temporary = path + ".new";
        File.WriteAllText(temporary, text);
        for (int i = 0; ; i++)
        {
            try { File.Move(temporary, path, true); return; }
            catch (IOException) when (i < 50) { await Task.Delay(20); }
            catch (UnauthorizedAccessException) when (i < 50) { await Task.Delay(20); }
        }
    }

    static async Task<bool> UntilTrue(Func<Task<bool>> done, int ms)
    {
        var clock = Stopwatch.StartNew();
        while (!await done()) { if (clock.ElapsedMilliseconds > ms) return false; await Task.Delay(200); }
        return true;
    }

    static string Sddl(string base64) => base64 == null ? null : new System.Security.AccessControl.RawSecurityDescriptor(Convert.FromBase64String(base64), 0).GetSddlForm(System.Security.AccessControl.AccessControlSections.All);
    static string Binary(string sddl)
    {
        var d = new System.Security.AccessControl.RawSecurityDescriptor(sddl);
        var bytes = new byte[d.BinaryLength];
        d.GetBinaryForm(bytes, 0);
        return Convert.ToBase64String(bytes);
    }

    /// THRM's share code: B2C1. and the unpadded base64url of the zlib-compressed JSON.
    static string ShareCode(string json)
    {
        using var packed = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(Encoding.UTF8.GetBytes(json));
        return "B2C1." + Convert.ToBase64String(packed.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    static JsonDocument ShareJson(string code)
    {
        string body = code["B2C1.".Length..].Replace('-', '+').Replace('_', '/');
        using var z = new System.IO.Compression.ZLibStream(new MemoryStream(Convert.FromBase64String(body + new string('=', (4 - body.Length % 4) % 4))), System.IO.Compression.CompressionMode.Decompress);
        return JsonDocument.Parse(z);
    }

    static async Task Clock(string now)
    {
        using var c = new CancellationTokenSource(5000);
        await HardwareClient.Shared.RequestAsync("cooler_clock", now == null ? new { } : new { now }, c.Token);
    }

    // THERM-32 (1) and (2): schedules and share codes against the running service, and the Cooling tab's panels.
    async Task VerifySchedulesAndShare(string data, Action<bool, string> check)
    {
        var cooling = performance.CoolingViewForVerification;
        var coolerSettings = CoolerSettingsForVerification;
        await CoolerClient.SetAsync(new { profile = "performance" }, CancellationToken.None);
        var start = (await CoolerStatusNow())?.Config;
        var perf = start?.Profiles.First(p => p.Id == "performance");
        var quietPoints = start?.Profiles.First(p => p.Id == "quiet").Points;
        async Task<CoolerConfigInfo> Active(string id) =>
            await UntilTrue(async () => (await CoolerStatusNow())?.Config?.ActiveProfile == id, 10000) ? (await CoolerStatusNow())?.Config : (await CoolerStatusNow())?.Config;
        object Rule(string name, int[] days, string from, string to, string curve, bool on = true) => new { name, enabled = on, weekdays = days, start = from, end = to, profile = curve };
        // 2026-12-16 is a Wednesday (3).
        await Clock("2026-12-16T10:00:00");
        await CoolerClient.SetAsync(new { schedule = new { enabled = true, rules = new[] { Rule("Day", [3], "09:00", "17:00", "quiet") } } }, CancellationToken.None);
        var day = await Active("quiet");
        string saved = null;
        try { using var doc = JsonDocument.Parse(SharedText(Path.Combine(data, "cooler.json"))); saved = doc.RootElement.GetProperty("active_profile").GetString(); } catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException) { }
        string[] serviceLog = SharedLines(Path.Combine(data, "service.log"));
        check(day is { ActiveProfile: "quiet", TargetTemp: 60 } && saved == "quiet" && serviceLog.Any(l => l.Contains("schedule Day made curve Quiet active")),
            $"THERM-32 a period on the same day (Wednesday 09:00 to 17:00) makes its curve active at 10:00, saved, with the curve's own target: {day?.ActiveProfile} / {day?.TargetTemp} / {saved}");
        await CoolerClient.SetAsync(new { profile = "performance" }, CancellationToken.None);
        var overridden = await Active("quiet");
        check(overridden?.ActiveProfile == "quiet", "THERM-32 while a period matches, choosing another curve is switched back at the next tick, as THRM does: " + overridden?.ActiveProfile);
        await Clock("2026-12-16T18:00:00");
        await CoolerClient.SetAsync(new { profile = "performance" }, CancellationToken.None);
        await Task.Delay(2500);
        var outside = (await CoolerStatusNow())?.Config;
        check(outside?.ActiveProfile == "performance", "THERM-32 outside every period the active curve stays as chosen: " + outside?.ActiveProfile);
        await Clock("2026-12-17T03:00:00");
        await CoolerClient.SetAsync(new { schedule = new { enabled = true, rules = new[] { Rule("Night", [3], "22:00", "07:00", "quiet") } } }, CancellationToken.None);
        var overnight = await Active("quiet");
        await Clock("2026-12-17T23:00:00");
        await CoolerClient.SetAsync(new { profile = "performance" }, CancellationToken.None);
        await Task.Delay(2500);
        var notThursday = (await CoolerStatusNow())?.Config;
        check(overnight?.ActiveProfile == "quiet" && notThursday?.ActiveProfile == "performance",
            $"THERM-32 a period from 22:00 to 07:00 on Wednesday runs overnight into Thursday 03:00, and not into Thursday 23:00: {overnight?.ActiveProfile} / {notThursday?.ActiveProfile}");
        await Clock("2026-12-19T15:00:00");
        await CoolerClient.SetAsync(new { schedule = new { enabled = true, rules = new[] { Rule("Off", [6], "00:00", "00:00", "quiet", on: false), Rule("Saturday", [6], "08:00", "08:00", "quiet"), Rule("Later", [6], "00:00", "23:59", "performance") } } }, CancellationToken.None);
        var whole = await Active("quiet");
        check(whole?.ActiveProfile == "quiet", "THERM-32 a start equal to the end matches the whole day (Saturday 15:00), the first matching period that is on wins and a period that is off is skipped: " + whole?.ActiveProfile);
        await CoolerClient.SetAsync(new { schedule = new { enabled = false, rules = new[] { new { id = (string)null, name = "", enabled = true, weekdays = new[] { 9 }, start = "25:00", end = "x", profile = "nope" } } } }, CancellationToken.None);
        var normalized = (await CoolerStatusNow())?.Config?.Schedule;
        check(normalized is { Enabled: false, Rules: [{ Name: "Period 1", Start: "00:00", End: "23:59", Profile: "quiet" } n] } && n.Id == "schedule-1" && n.Weekdays.SequenceEqual([0, 1, 2, 3, 4, 5, 6]),
            "THERM-32 a period is normalized as THRM does: id schedule-1, name Period 1, a bad start 00:00 and end 23:59, every day for no valid day, an unknown curve the active one: "
            + string.Join(" ", normalized?.Rules.Select(x => $"{x.Id}|{x.Name}|{x.Start}|{x.End}|{x.Profile}|{string.Join(",", x.Weekdays)}") ?? []));

        // The Schedules panel shows the periods; Add period and Remove change them; times typed in are sent.
        await CoolerClient.SetAsync(new { profile = "performance", schedule = new { enabled = true, rules = new[] { Rule("Evening", [1, 2, 3, 4, 5], "18:00", "23:00", "quiet") } } }, CancellationToken.None);
        await coolerSettings.SchedulesForVerificationAsync();
        string[] shown = coolerSettings.ScheduleRowsForVerification;
        Task<bool> Rows(Func<string[], bool> done) => UntilTrue(async () => { await RefreshCoolingForVerification(); return done(coolerSettings.ScheduleRowsForVerification); }, 5000);
        await coolerSettings.AddPeriodForVerificationAsync(); await Rows(x => x.Length == 2);
        string[] added = coolerSettings.ScheduleRowsForVerification;
        await coolerSettings.SetPeriodTimesForVerificationAsync(1, "6:30", "8:00"); await Rows(x => x.Length == 2 && x[1].Contains("|06:30|"));
        var timed = (await CoolerStatusNow())?.Config?.Schedule;
        await coolerSettings.RemovePeriodForVerificationAsync(0); await Rows(x => x.Length == 1);
        string[] removed = coolerSettings.ScheduleRowsForVerification;
        check(coolerSettings.ScheduleOnForVerification && shown.SequenceEqual(["Evening|1,2,3,4,5|18:00|23:00|quiet|True"]) && added.Length == 2 && added[1] == "Period 2|0,1,2,3,4,5,6|22:00|07:00|performance|True"
            && timed?.Rules is [_, { Start: "06:30", End: "08:00" }] && removed.Length == 1 && removed[0].StartsWith("Period 2|"),
            "THERM-32 the Schedules panel shows the periods, Add period adds one (every day 22:00 to 07:00, the active curve), typed times are sent and Remove removes one: "
            + string.Join(" / ", shown.Concat(added).Concat(removed)));
        // Audit issue 93: add two, remove the first, add again: each period keeps its own id and Remove takes out only its own.
        await CoolerClient.SetAsync(new { schedule = new { enabled = false, rules = Array.Empty<object>() } }, CancellationToken.None);
        await Rows(x => x.Length == 0);
        await coolerSettings.AddPeriodForVerificationAsync(); await Rows(x => x.Length == 1);
        await coolerSettings.AddPeriodForVerificationAsync(); await Rows(x => x.Length == 2);
        await coolerSettings.RemovePeriodForVerificationAsync(0); await Rows(x => x.Length == 1);
        await coolerSettings.AddPeriodForVerificationAsync(); await Rows(x => x.Length == 2);
        string[] ids = (await CoolerStatusNow())?.Config?.Schedule.Rules.Select(r => r.Id).ToArray() ?? [];
        await coolerSettings.RemovePeriodForVerificationAsync(0); await Rows(x => x.Length == 1);
        var left = (await CoolerStatusNow())?.Config?.Schedule.Rules ?? [];
        check(ids.Length == 2 && ids.Distinct().Count() == 2 && left.Length == 1 && left[0].Id == ids[1],
            "THERM-32 periods added after one was removed keep unique ids, so Remove takes out only the period it belongs to (audit issue 93): " + string.Join(", ", ids) + " → " + string.Join(", ", left.Select(r => r.Id)));
        // Audit issue 94: THRM has no limit on the number of periods (NormalizeTimeCurveScheduleConfig keeps them all), so 65 are
        // all saved, each with its own id.
        string many = null;
        try { await CoolerClient.SetAsync(new { schedule = new { enabled = false, rules = Enumerable.Range(1, 65).Select(i => Rule($"P{i}", [1], "08:00", "09:00", "quiet")).ToArray() } }, CancellationToken.None); }
        catch (InvalidOperationException e) { many = e.Message; }
        var saved65 = (await CoolerStatusNow())?.Config?.Schedule.Rules ?? [];
        check(many == null && saved65.Length == 65 && saved65.Select(r => r.Id).Distinct().Count() == 65,
            $"THERM-32 a schedule of 65 periods is saved whole, as THRM keeps every period, each with its own id (audit issue 94): {saved65.Length} saved {many}");
        // An unsaved curve edit stays with its curve when a period makes another curve active; Save curve saves it there.
        await CoolerClient.SetAsync(new { schedule = new { enabled = true, rules = new[] { Rule("Edit", [3], "09:00", "17:00", "quiet") } } }, CancellationToken.None);
        await Clock("2026-12-16T08:00:00");
        await CoolerClient.SetAsync(new { profile = "performance" }, CancellationToken.None);
        await RefreshCoolingForVerification();
        var perfBefore = (await CoolerStatusNow())?.Config?.Profiles.First(p => p.Id == "performance").Points;
        cooling.MarkCurveEditedForVerification();
        await Clock("2026-12-16T10:00:00");
        await Active("quiet");
        await RefreshCoolingForVerification();
        bool kept = cooling.DirtyForVerification && cooling.EditedProfileForVerification == "performance" && cooling.ChipsForVerification.Contains("Unsaved edit of Performance");
        await cooling.SaveCurveForVerification();
        var afterSave = (await CoolerStatusNow())?.Config;
        var perfAfter = afterSave?.Profiles.First(p => p.Id == "performance").Points;
        check(kept && perfAfter?[0][1] == Math.Min(perfBefore[0][1] + 50, perfBefore[1][1]) && afterSave.Profiles.First(p => p.Id == "quiet").Points.SelectMany(x => x).SequenceEqual(quietPoints.SelectMany(x => x)) && afterSave.ActiveProfile == "quiet",
            $"THERM-32 an unsaved curve edit is kept when a period makes another curve active, named on the Cooling tab, and Save curve saves it to the curve it was made on: {perfBefore?[0][1]} → {perfAfter?[0][1]}");
        await CoolerClient.SetAsync(new { schedule = new { enabled = false, rules = Array.Empty<object>() } }, CancellationToken.None);
        await Clock(null);
        await CoolerClient.CurveAsync(new { profile = "performance", points = perf.Points }, CancellationToken.None);
        await CoolerClient.SetAsync(new { profile = "performance" }, CancellationToken.None);

        // (2) Share codes: Show code, the round trip with unique names, THRM's own code, and every refusal.
        var before = (await CoolerStatusNow())?.Config;
        string code = await coolerSettings.ShowCodeForVerificationAsync();
        bool shape = false;
        try
        {
            using var doc = ShareJson(code);
            var j = doc.RootElement;
            shape = j.GetProperty("v").GetInt32() == 1 && j.GetProperty("a").GetString() == "performance" && j.GetProperty("p").GetArrayLength() == before.Profiles.Length
                && j.GetProperty("p")[0].GetProperty("curve")[0].TryGetProperty("temperature", out _) && !code.Contains('=') && !code.Contains('+') && !code.Contains('/');
        }
        catch (Exception e) when (e is FormatException or InvalidDataException or JsonException or KeyNotFoundException or IndexOutOfRangeException) { }
        check(code.StartsWith("B2C1.") && shape && coolerSettings.CopyEnabledForVerification,
            $"THERM-32 Show code gives every saved curve as B2C1. and unpadded base64url of zlib-compressed JSON (v 1, the active curve, each curve's points), with Copy: {code.Length} characters");
        await coolerSettings.ImportCodeForVerificationAsync(code);
        var round = (await CoolerStatusNow())?.Config;
        var copies = round?.Profiles.Where(p => before.Profiles.All(o => o.Id != p.Id)).ToArray() ?? [];
        check(copies.Length == before.Profiles.Length && copies.Select(c => c.Name).SequenceEqual(before.Profiles.Select(o => o.Name + "2"))
            && copies.Zip(before.Profiles).All(z => z.First.Points.SelectMany(x => x).SequenceEqual(z.Second.Points.SelectMany(x => x)) && z.First.Offsets.All(o => o == 0) && z.First.Id.Length == 9)
            && round.ActiveProfile == copies[Array.FindIndex(before.Profiles, o => o.Id == "performance")].Id,
            "THERM-32 importing the code back adds each curve with a new id, a unique name (a taken name gets 2), the same points, no learned adjustments, and makes the copy of its active curve active: " + string.Join(", ", copies.Select(c => c.Name)));
        // THRM's own export (Go's encoding/json field order, zlib): an empty name, an invalid curve, the active one second.
        string thrm = ShareCode("{\"v\":1,\"a\":\"night\",\"p\":[{\"id\":\"bad\",\"name\":\"Bad\",\"curve\":[{\"temperature\":30,\"rpm\":1}]},{\"id\":\"x\",\"name\":\"\",\"curve\":[{\"temperature\":30,\"rpm\":1000},{\"temperature\":80,\"rpm\":3000}]},{\"id\":\"night\",\"name\":\"Night\",\"curve\":[{\"temperature\":40,\"rpm\":1200},{\"temperature\":90,\"rpm\":2400}]}]}");
        var thrmAnswer = await CoolerClient.ImportCodeAsync(" " + thrm[..20] + "\n " + thrm[20..] + " ", CancellationToken.None);
        var fromThrm = (await CoolerStatusNow())?.Config;
        var newOnes = fromThrm?.Profiles.Where(p => round.Profiles.All(o => o.Id != p.Id)).ToArray() ?? [];
        check(newOnes.Select(p => p.Name).SequenceEqual(["Import2", "Night"]) && fromThrm.ActiveProfile == newOnes[1].Id && thrmAnswer?.Profile == newOnes[1].Id,
            "THERM-32 a THRM share code (with line breaks pasted in) imports its valid curves, an empty name as Import<n>, skips the invalid one and makes the code's active curve active: " + string.Join(", ", newOnes.Select(p => p.Name)));
        var refusals = new List<string>();
        int countBefore = fromThrm.Profiles.Length;
        const string Usable = "\"curve\":[{\"temperature\":30,\"rpm\":1000},{\"temperature\":80,\"rpm\":3000}]";
        // Audit issue 98: the standard base64 alphabet, and a code cut before its checksum, though its curves unpack.
        string standard = Enumerable.Range(0, 500).Select(i => ShareCode("{\"v\":1,\"p\":[{\"id\":\"s\",\"name\":\"S" + i + "\"," + Usable + "}]}"))
            .First(c => c.IndexOfAny(['-', '_']) > 0).Replace('-', '+').Replace('_', '/');
        string noChecksum = ShareCodeWithoutChecksum("{\"v\":1,\"p\":[{\"id\":\"u\",\"name\":\"U\"," + Usable + "}]}");
        foreach (string bad in new[] { "", "C2B1.abc", "B2C1.!!!", "B2C1." + Convert.ToBase64String(Encoding.UTF8.GetBytes("not zlib")).TrimEnd('='),
            ShareCode(new string(' ', 1_100_000)), ShareCode("{not json"), ShareCode("{\"v\":2,\"p\":[]}"), ShareCode("{\"v\":1,\"p\":[{\"id\":\"a\",\"name\":\"A\",\"curve\":[{\"temperature\":30,\"rpm\":1}]}]}"),
            standard, noChecksum })
        {
            try { await CoolerClient.ImportCodeAsync(bad, CancellationToken.None); refusals.Add("accepted"); }
            catch (InvalidOperationException e) { refusals.Add(e.Message); }
        }
        var afterRefusals = (await CoolerStatusNow())?.Config;
        check(refusals.Count == 10 && refusals.All(m => m != "accepted") && afterRefusals?.Profiles.Length == countBefore && afterRefusals.ActiveProfile == fromThrm.ActiveProfile,
            "THERM-32 an empty code, a wrong prefix, bad base64, data that does not unpack, more than 1 MiB unpacked, not JSON, version 2, a code without a usable curve, the standard base64 alphabet and a code without its checksum (audit issue 98) are each refused and change nothing: " + string.Join(" | ", refusals));
        // Audit issues 95 and 96: a code of over 64 KiB, pasted with line breaks into the paste box, imports.
        var noise = new byte[110_000];
        new Random(7).NextBytes(noise);
        string big = ShareCode("{\"v\":1,\"a\":\"big\",\"pad\":\"" + Convert.ToBase64String(noise) + "\",\"p\":[{\"id\":\"big\",\"name\":\"Big code\"," + Usable + "}]}");
        await coolerSettings.ImportCodeForVerificationAsync(string.Join("\r\n", big.Chunk(76).Select(c => new string(c))));
        var bigImported = (await CoolerStatusNow())?.Config;
        check(big.Length > 65536 && big.Length < CoolerClient.MaxShareCode && coolerSettings.PasteKeepsLinesForVerification && bigImported?.Active?.Name == "Big code",
            $"THERM-32 a share code of {big.Length:N0} characters pasted over several lines into the paste box (which keeps every line) imports (audit issues 95 and 96): {bigImported?.Active?.Name}");
        afterRefusals = bigImported ?? afterRefusals;
        foreach (var extra in afterRefusals.Profiles.Where(p => before.Profiles.All(o => o.Id != p.Id)))
            await CoolerClient.CurveAsync(new { profile = extra.Id, delete = true }, CancellationToken.None);
        await CoolerClient.SetAsync(new { profile = "performance" }, CancellationToken.None);
        await VerifyCurveActions(cooling, check);
        await VerifyCooler67(cooling, data, check);
    }

    // THERM-44 (THRM's curve profile actions, gear RPM editor and customSpeedDialog): New curve asks a name, Rename, Reset
    // curve and Delete curve confirm, an edited curve is saved, discarded or kept before another curve becomes active, the
    // gear speeds are edited and reset, and Fixed speed is confirmed. The dialogs answer through the verification hooks.
    async Task VerifyCurveActions(CoolingView cooling, Action<bool, string> check)
    {
        string asked = null;
        var questions = new List<string>();
        int answer = 0;
        cooling.AskForVerification = (title, text) => { asked = title + "|" + text; return title == "New curve" ? "Test curve" : "Renamed curve"; };
        cooling.ChooseForVerification = (question, buttons) => { questions.Add(question + " [" + string.Join("/", buttons) + "]"); return answer; };
        IEnumerable<int> Flat(int[][] points) => points?.SelectMany(x => x) ?? [];
        try
        {
            await RefreshCoolingForVerification();
            var start = (await CoolerStatusNow())?.Config;
            await cooling.NewCurveForVerification();
            var made = (await CoolerStatusNow())?.Config;
            bool created = made?.Profiles.Length == start?.Profiles.Length + 1 && made.Active?.Name == "Test curve" && Flat(made.Active.Points).SequenceEqual(Flat(start.Active.Points))
                && asked == $"New curve|Curve {start.Profiles.Length + 1}";
            await RefreshCoolingForVerification();
            await cooling.RenameCurveForVerification();
            var renamed = (await CoolerStatusNow())?.Config;
            bool renamedOk = renamed?.Active is { Name: "Renamed curve" } rn && rn.Id == made.Active.Id && asked == "Rename curve|Test curve";
            await RefreshCoolingForVerification();
            answer = 1;
            await cooling.ResetCurveForVerification();
            bool resetKept = Flat((await CoolerStatusNow())?.Config?.Active?.Points).SequenceEqual(Flat(renamed?.Active?.Points));
            answer = 0;
            await cooling.ResetCurveForVerification();
            var reset = (await CoolerStatusNow())?.Config?.Active;
            check(created && renamedOk && resetKept && Flat(reset?.Points).SequenceEqual(Flat(CoolerClient.DefaultCurve)) && cooling.CurveButtonsShownForVerification.All(x => x),
                $"THERM-44 New curve asks a name (Curve {start?.Profiles.Length + 1} offered) and makes the named copy active, Rename renames it, and Reset curve, confirmed, puts the default curve's points (cancelled, nothing changes): {made?.Active?.Name} / {renamed?.Active?.Name} / {questions.LastOrDefault()}");

            // An edited curve, then another curve: Cancel stays on the edited one, Discard drops the edit, Save saves it first.
            await RefreshCoolingForVerification();
            string otherName = renamed.Profiles.First(p => p.Id != reset.Id).Name;
            cooling.MarkCurveEditedForVerification();
            answer = 2;
            await cooling.PickCurveForVerification(otherName);
            bool stayed = cooling.PickedCurveForVerification == "Renamed curve" && cooling.DirtyForVerification && (await CoolerStatusNow())?.Config?.ActiveProfile == reset.Id;
            answer = 1;
            await cooling.PickCurveForVerification(otherName);
            var discarded = (await CoolerStatusNow())?.Config;
            bool dropped = discarded?.Active?.Name == otherName && Flat(discarded.Profiles.First(p => p.Id == reset.Id).Points).SequenceEqual(Flat(CoolerClient.DefaultCurve)) && !cooling.DirtyForVerification;
            await CoolerClient.SetAsync(new { profile = reset.Id }, CancellationToken.None);
            await RefreshCoolingForVerification();
            cooling.MarkCurveEditedForVerification();
            int edited0 = cooling.ChartForVerification.Points[0][1];
            answer = 0;
            await cooling.PickCurveForVerification(otherName);
            var savedFirst = (await CoolerStatusNow())?.Config;
            bool savedOk = savedFirst?.Active?.Name == otherName && savedFirst.Profiles.First(p => p.Id == reset.Id).Points[0][1] == edited0;
            check(stayed && dropped && savedOk && questions.Count(q => q.StartsWith("Save the changes to Renamed curve?")) == 3,
                $"THERM-44 choosing another curve with an unsaved edit asks first: Cancel keeps the edited curve, Discard drops the edit and Save saves it before switching: {stayed} {dropped} {savedOk}");
            // Audit issue 134: another curve made active elsewhere keeps the picker on the edited curve; a rename keeps the draft.
            await CoolerClient.SetAsync(new { profile = reset.Id }, CancellationToken.None);
            await RefreshCoolingForVerification();
            cooling.MarkCurveEditedForVerification();
            int draft0 = cooling.ChartForVerification.Points[0][1];
            await CoolerClient.SetAsync(new { profile = savedFirst.Profiles.First(p => p.Name == otherName).Id }, CancellationToken.None);
            await RefreshCoolingForVerification();
            bool pickerKept = cooling.PickedCurveIdForVerification == reset.Id && cooling.DirtyForVerification && cooling.ChartForVerification.Points[0][1] == draft0;
            // The other curve stays active: Rename acts on the curve shown (the edited one) and leaves the active one alone.
            string otherId = savedFirst.Profiles.First(p => p.Name == otherName).Id;
            cooling.AskForVerification = (title, text) => { asked = title + "|" + text; return "Renamed again"; };
            await cooling.RenameCurveForVerification();
            var renamedCfg = (await CoolerStatusNow())?.Config;
            bool renameKept = cooling.DirtyForVerification && cooling.ChartForVerification.Points[0][1] == draft0 && renamedCfg?.Profiles.First(p => p.Id == reset.Id).Name == "Renamed again"
                && renamedCfg.ActiveProfile == otherId && renamedCfg.Profiles.First(p => p.Id == otherId).Name == otherName;
            await cooling.SaveCurveForVerification();
            check(pickerKept && renameKept && (await CoolerStatusNow())?.Config?.Profiles.First(p => p.Id == reset.Id).Points[0][1] == draft0,
                $"THERM-44 an unsaved edit keeps the picker on its curve when another curve becomes active, survives a rename, and Save curve saves it: {pickerKept} {renameKept}");

            // Delete curve: cancelled, the curve stays; confirmed, it goes.
            await CoolerClient.SetAsync(new { profile = reset.Id }, CancellationToken.None);
            await RefreshCoolingForVerification();
            answer = 1;
            await cooling.DeleteCurveForVerification();
            bool deleteKept = (await CoolerStatusNow())?.Config?.Profiles.Any(p => p.Id == reset.Id) == true;
            answer = 0;
            await cooling.DeleteCurveForVerification();
            var afterDelete = (await CoolerStatusNow())?.Config;
            check(deleteKept && afterDelete?.Profiles.Length == start.Profiles.Length && afterDelete.Profiles.All(p => p.Id != reset.Id) && questions.Last().StartsWith("Delete the curve Renamed again?"),
                "THERM-44 Delete curve asks first: cancelled the curve stays, confirmed it is removed: " + string.Join(", ", afterDelete?.Profiles.Select(p => p.Name) ?? []));

            // Gear speeds: typed speeds are sent as THRM's gear table, a bad one is refused, Reset speeds puts the defaults back.
            await RefreshCoolingForVerification();
            int[][] table = [[1200, 1500, 1800], [2000, 2300, 2600], [2700, 2900, 3200], [3400, 3600, 3900]];
            bool filled = Enumerable.Range(0, 4).All(g => Enumerable.Range(0, 3).All(l => cooling.GearSpeedForVerification(g, l).Text == afterDelete.GearRpm[g][l].ToString(CultureInfo.InvariantCulture)));
            for (int g = 0; g < 4; g++) for (int l = 0; l < 3; l++) cooling.GearSpeedForVerification(g, l).Text = table[g][l].ToString(CultureInfo.InvariantCulture);
            await cooling.SaveSpeedsForVerification();
            bool sentTable = Flat((await CoolerStatusNow())?.Config?.GearRpm).SequenceEqual(Flat(table));
            cooling.GearSpeedForVerification(1, 2).Text = "700";
            await cooling.SaveSpeedsForVerification();
            bool refused = cooling.ResultForVerification == "Standard High: a speed from 800 to 5,000 RPM" && Flat((await CoolerStatusNow())?.Config?.GearRpm).SequenceEqual(Flat(table));
            await cooling.ResetSpeedsForVerification();
            bool defaults = Flat((await CoolerStatusNow())?.Config?.GearRpm).SequenceEqual(Flat(CoolerClient.DefaultGearRpm)) && cooling.GearSpeedForVerification(1, 2).Text == "2700";
            check(filled && sentTable && refused && defaults,
                $"THERM-44 the gear speeds editor shows each gear's Low, Medium and High speeds, Save speeds sends them, a speed below 800 RPM is refused and Reset speeds puts the defaults back: {filled} {sentTable} {refused} {defaults} {cooling.ResultForVerification}");
            // Audit issues 135 and 136: only plain digits or one thousands group are speeds, and a typed cell survives a refresh.
            bool parsing = CoolingView.ParseRpm("1200") == 1200 && CoolingView.ParseRpm(" 4,000 ") == 4000 && CoolingView.ParseRpm("4.000") == 4000 && CoolingView.ParseRpm("4\u202F000") == 4000
                && CoolingView.ParseRpm("450.0") == null && CoolingView.ParseRpm("1,2,00") == null && CoolingView.ParseRpm("12,00") == null && CoolingView.ParseRpm("") == null && CoolingView.ParseRpm("-900") == null
                && CoolingView.ParseRpm("0.900") == null && CoolingView.ParseRpm("\uFF11\uFF12\uFF13\uFF14") == null && CoolingView.ParseRpm("99999999999") == null;
            cooling.GearSpeedForVerification(0, 0).Text = "1250";
            await CoolerClient.SetAsync(new { temp_source = "cpu" }, CancellationToken.None);
            await RefreshCoolingForVerification();
            bool keptCell = cooling.GearSpeedForVerification(0, 0).Text == "1250" && cooling.GearSpeedForVerification(0, 1).Text == "1700";
            await CoolerClient.SetAsync(new { temp_source = "max" }, CancellationToken.None);
            await cooling.ResetSpeedsForVerification();
            check(parsing && keptCell && cooling.GearSpeedForVerification(0, 0).Text == "1300",
                $"THERM-44 a speed is plain digits or one thousands group (450.0 and 1,2,00 are refused), and a typed speed stays through a status refresh until Reset speeds: {parsing} {keptCell} {cooling.GearSpeedForVerification(0, 0).Text}");

            // Fixed speed: cancelled, the mode stays; confirmed, the fixed speed mode is sent.
            await CoolerClient.SetAsync(new { mode = "curve" }, CancellationToken.None);
            await RefreshCoolingForVerification();
            answer = 1;
            await cooling.PickModeForVerification("fixed");
            bool modeKept = cooling.ModeForVerification == "curve" && (await CoolerStatusNow())?.Config?.Mode == "curve";
            answer = 0;
            await cooling.PickModeForVerification("fixed");
            bool fixedOn = cooling.ModeForVerification == "fixed" && (await CoolerStatusNow())?.Config?.Mode == "fixed";
            int asks = questions.Count;
            await cooling.PickModeForVerification("curve");
            check(modeKept && fixedOn && questions.Count == asks && questions.Count(q => q.StartsWith("Run the fan at a fixed speed?")) == 2 && (await CoolerStatusNow())?.Config?.Mode == "curve",
                "THERM-44 Fixed speed asks first (automatic control turns off): cancelled the fan curve stays, confirmed the fixed speed mode is sent, and going back to the curve asks nothing");
        }
        finally
        {
            cooling.AskForVerification = null;
            cooling.ChooseForVerification = null;
            await CoolerClient.SetAsync(new { profile = "performance", mode = "curve" }, CancellationToken.None);
        }
    }

    // THERM-32 (3): Flydigi Space Station on the fixture: status, apply with backup, a new device entry, revert with and
    // without a backup, and the refusal with nobody signed in.
    async Task VerifyFlydigi(string root, string data, Action<bool, string> check)
    {
        var cooling = performance.CoolingViewForVerification;
        var coolerSettings = CoolerSettingsForVerification;
        string fake = FlydigiFake(root), backup = Path.Combine(data, "flydigi-compat-backup.json");
        const string A = "VID_37D7&PID_1002&MI_00\\8&1a2b3c4d&0&0000", B = "VID_37D7&PID_1002&MI_01\\8&1a2b3c4d&0&0001", C = "VID_37D7&PID_1003&MI_00\\9&5e6f7a8b&0&0000";
        string oldA = Binary("O:BAG:SYD:(A;;GA;;;SY)(A;;GA;;;BA)");
        string expected = new System.Security.AccessControl.RawSecurityDescriptor($"O:BAG:BAD:P(D;;GA;;;SY)(A;;GA;;;BA)(A;;GRGWGX;;;IU)(A;;GRGWGX;;;{ConsoleSid})").GetSddlForm(System.Security.AccessControl.AccessControlSections.All);
        Dictionary<string, (string Security, bool Present, string Live)> Nodes()
        {
            using var doc = JsonDocument.Parse(SharedText(fake));
            return doc.RootElement.GetProperty("nodes").EnumerateObject().ToDictionary(n => n.Name, n => (
                n.Value.GetProperty("security").ValueKind == JsonValueKind.String ? n.Value.GetProperty("security").GetString() : null,
                n.Value.GetProperty("present").GetBoolean(),
                n.Value.TryGetProperty("live", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null));
        }
        await WriteFixture(fake, FlydigiState(true, true, ConsoleSid, new() { [A] = (oldA, true, null), [B] = (null, false, null) }));
        // Turning the setting off when it is already off refreshes the status at once (nothing carries the descriptor).
        await CoolerClient.SetAsync(new { flydigi_compat = false }, CancellationToken.None);
        await RefreshCoolingForVerification();
        var running = (await CoolerStatusNow())?.Flydigi;
        check(running is { Supported: true, ServiceInstalled: true, ServiceRunning: true, Nodes: 2, Applied: 0, Present: 1 } && cooling.ChipsForVerification.Contains("Flydigi Space Station is running")
            && coolerSettings.FlydigiSettingShownForVerification && Nodes()[A].Security == oldA,
            $"THERM-32 cooler_status reports Space Station's service and the cooler's device entries, and the Cooling tab warns while the setting is off: {running?.Nodes} entries, {running?.Present} present / " + string.Join(", ", cooling.ChipsForVerification.Where(c => c.Contains("Flydigi"))));

        await CoolerClient.SetAsync(new { flydigi_compat = true }, CancellationToken.None);
        await RefreshCoolingForVerification();
        var on = await CoolerStatusNow();
        var nodes = Nodes();
        string backupText = File.Exists(backup) ? SharedText(backup) : "";
        bool remembered = false;
        try
        {
            using var b = JsonDocument.Parse(backupText);
            var entries = b.RootElement.EnumerateArray().ToDictionary(e => e.GetProperty("instanceId").GetString(), e => (e.GetProperty("hadValue").GetBoolean(), e.GetProperty("value").GetString()));
            remembered = entries.Count == 2 && entries["HID\\" + A] == (true, oldA) && entries["HID\\" + B] == (false, "");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
        check(on?.Config?.FlydigiCompat == true && on.Flydigi is { Applied: 2, Nodes: 2, Effective: false, NeedsReconnect: true } && Sddl(nodes[A].Security) == expected && Sddl(nodes[B].Security) == expected
            && remembered && !cooling.ChipsForVerification.Contains("Flydigi Space Station is running") && coolerSettings.FlydigiStateForVerification.Contains("unplug the cooler"),
            "THERM-32 the setting writes THRM's descriptor with the console user to every device entry, remembers each earlier value in THRM's backup format and says the cooler needs reconnecting: " + coolerSettings.FlydigiStateForVerification);

        // A cooler plugged into another port (a new entry) gets it within 30 s; the cooler reconnected: the rule is in force.
        string written = nodes[A].Security;
        await WriteFixture(fake, FlydigiState(true, true, ConsoleSid, new() { [A] = (written, true, Binary("D:P(D;;GA;;;SY)(A;;GA;;;BA)")), [B] = (written, false, null), [C] = (null, true, Binary("D:P(D;;GA;;;SY)(A;;GA;;;BA)")) }));
        CoolerInfo grown = null;
        bool given = await UntilTrue(async () => (grown = await CoolerStatusNow())?.Flydigi is { Applied: 3, Nodes: 3, Effective: true, NeedsReconnect: false }, 40000);
        await RefreshCoolingForVerification();
        check(given && Sddl(Nodes()[C].Security) == expected && SharedLines(Path.Combine(data, "service.log")).Any(l => l.Contains("Flydigi compatibility given to new device entries")) && coolerSettings.FlydigiStateForVerification.Contains("In force"),
            $"THERM-32 while on, a new device entry gets the descriptor within 30 s, and once the cooler is reconnected it is in force: {grown?.Flydigi?.Applied}/{grown?.Flydigi?.Nodes} / " + coolerSettings.FlydigiStateForVerification);

        await CoolerClient.SetAsync(new { flydigi_compat = false }, CancellationToken.None);
        nodes = Nodes();
        var reverted = await CoolerStatusNow();
        check(reverted?.Config?.FlydigiCompat == false && nodes[A].Security == oldA && nodes[B].Security == null && nodes[C].Security == null && !File.Exists(backup) && reverted.Flydigi is { Applied: 0 },
            "THERM-32 turning it off puts each remembered value back (removes it where there was none) and deletes the backup");

        // Without a backup (THRM set it): only a value that is exactly the descriptor is removed.
        await WriteFixture(fake, FlydigiState(true, true, ConsoleSid, new() { [A] = (written, true, null), [B] = (oldA, false, null) }));
        await CoolerClient.SetAsync(new { flydigi_compat = false }, CancellationToken.None);
        nodes = Nodes();
        check(nodes[A].Security == null && nodes[B].Security == oldA,
            "THERM-32 turning it off without a backup (THRM had set it) removes only a value that is exactly the descriptor and leaves another alone");

        // Audit issue 90: a backup that cannot be read refuses the setting (it is not taken as empty), and when the earlier values
        // cannot be saved nothing is written.
        await WriteFixture(fake, FlydigiState(true, false, ConsoleSid, new() { [A] = (oldA, true, null) }));
        File.WriteAllText(backup, "{ not a backup");
        string unreadable = null;
        try { await CoolerClient.SetAsync(new { flydigi_compat = true }, CancellationToken.None); } catch (InvalidOperationException e) { unreadable = e.Message; }
        bool keptUnreadable = Nodes()[A].Security == oldA && (await CoolerStatusNow())?.Config?.FlydigiCompat == false && SharedText(backup) == "{ not a backup";
        // An entry that says it had a value but holds none, and an entry that appears twice, are refused both ways: writing an
        // empty value back would wipe the entry's rule.
        string missingValue = JsonSerializer.Serialize(new object[] { new { instanceId = "HID\\" + A, hadValue = true } });
        string twice = JsonSerializer.Serialize(new object[] { new { instanceId = "HID\\" + A, hadValue = false, value = "" }, new { instanceId = "HID\\" + A, hadValue = true, value = oldA } });
        var damaged = new List<string>();
        foreach (string text in new[] { missingValue, twice })
        {
            File.WriteAllText(backup, text);
            try { await CoolerClient.SetAsync(new { flydigi_compat = true }, CancellationToken.None); damaged.Add("on accepted"); } catch (InvalidOperationException e) { damaged.Add(e.Message); }
            keptUnreadable &= Nodes()[A].Security == oldA && SharedText(backup) == text;
        }
        await WriteFixture(fake, FlydigiState(true, false, ConsoleSid, new() { [A] = (written, true, null) }));
        File.WriteAllText(backup, missingValue);
        try { await CoolerClient.SetAsync(new { flydigi_compat = false }, CancellationToken.None); damaged.Add("off accepted"); } catch (InvalidOperationException e) { damaged.Add(e.Message); }
        keptUnreadable &= Nodes()[A].Security == written && SharedText(backup) == missingValue && damaged.Count == 3 && damaged.All(m => m.Contains("cannot be read"));
        await WriteFixture(fake, FlydigiState(true, false, ConsoleSid, new() { [A] = (oldA, true, null) }));
        File.Delete(backup);
        Directory.CreateDirectory(backup + ".tmp");
        string unsaved = null;
        try { await CoolerClient.SetAsync(new { flydigi_compat = true }, CancellationToken.None); } catch (InvalidOperationException e) { unsaved = e.Message; }
        bool keptUnsaved = Nodes()[A].Security == oldA && (await CoolerStatusNow())?.Config?.FlydigiCompat == false && !File.Exists(backup);
        Directory.Delete(backup + ".tmp");
        check(unreadable?.Contains("cannot be read") == true && keptUnreadable && unsaved?.Contains("could not be saved") == true && keptUnsaved,
            $"THERM-32 a backup that cannot be read, remembers an entry without its value or names an entry twice refuses the setting both ways, and earlier values that cannot be saved stop it before any entry is written (audit issue 90): {unreadable} / {string.Join(" / ", damaged)} / {unsaved}");
        // Audit issue 90 (round 3): an earlier rule that is not a security descriptor (one byte here) is refused before anything
        // is remembered or written, so no backup is saved that turning it off could not put back.
        await WriteFixture(fake, FlydigiState(true, false, ConsoleSid, new() { [A] = (oldA, true, null), [B] = ("AA==", true, null) }));
        string malformed = null;
        try { await CoolerClient.SetAsync(new { flydigi_compat = true }, CancellationToken.None); } catch (InvalidOperationException e) { malformed = e.Message; }
        var afterMalformed = Nodes();
        check(malformed?.Contains("not one Pathweft can put back") == true && afterMalformed[A].Security == oldA && afterMalformed[B].Security == "AA==" && !File.Exists(backup)
            && (await CoolerStatusNow())?.Config?.FlydigiCompat == false,
            $"THERM-32 an entry whose earlier rule is not a security descriptor refuses the setting before any entry or backup is written (audit issue 90): {malformed}");

        // Audit issue 91: an entry that cannot be written is reported; turning it off with an entry that cannot be put back says so,
        // keeps that entry's earlier value and offers to put it back again.
        await WriteFixture(fake, FlydigiState(true, false, ConsoleSid, new() { [A] = (oldA, true, null), [B] = (null, false, null) }, B));
        string partialOn = null;
        try { await CoolerClient.SetAsync(new { flydigi_compat = true }, CancellationToken.None); } catch (InvalidOperationException e) { partialOn = e.Message; }
        var halfOn = await CoolerStatusNow();
        nodes = Nodes();
        await WriteFixture(fake, FlydigiState(true, false, ConsoleSid, new() { [A] = (nodes[A].Security, true, null), [B] = (nodes[B].Security, false, null) }, A));
        string partialOff = null;
        try { await CoolerClient.SetAsync(new { flydigi_compat = false }, CancellationToken.None); } catch (InvalidOperationException e) { partialOff = e.Message; }
        await RefreshCoolingForVerification();
        bool offered = coolerSettings.FlydigiUndoShownForVerification;
        bool backupKept = false;
        try { using var kept = JsonDocument.Parse(SharedText(backup)); backupKept = kept.RootElement.EnumerateArray().Any(e => e.GetProperty("instanceId").GetString() == "HID\\" + A); }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        await WriteFixture(fake, FlydigiState(true, false, ConsoleSid, new() { [A] = (Nodes()[A].Security, true, null), [B] = (Nodes()[B].Security, false, null) }));
        await coolerSettings.FlydigiUndoForVerificationAsync();
        check(partialOn?.Contains("1 could not be changed") == true && halfOn?.Config?.FlydigiCompat == true && Sddl(nodes[A].Security) == expected && nodes[B].Security == null
            && partialOff?.Contains("could not be put back") == true && offered && backupKept && Nodes()[A].Security == oldA && !File.Exists(backup) && !coolerSettings.FlydigiUndoShownForVerification,
            $"THERM-32 an entry that refuses the change is reported, and one that cannot be put back keeps its earlier value until Put the earlier rules back succeeds (audit issue 91): {partialOn} / {partialOff}");

        // Audit issues 91 and 100: with nobody signed in, turning it off is refused too, and so is a request that also changes the
        // cooler: nothing reaches the cooler.
        string carrying = Binary($"O:BAG:BAD:P(D;;GA;;;SY)(A;;GA;;;BA)(A;;GRGWGX;;;IU)(A;;GRGWGX;;;{ConsoleSid})");
        await WriteFixture(fake, FlydigiState(true, false, null, new() { [A] = (carrying, true, null) }));
        string offRefused = null;
        try { await CoolerClient.SetAsync(new { flydigi_compat = false }, CancellationToken.None); } catch (InvalidOperationException e) { offRefused = e.Message; }
        bool powerBefore = (await CoolerStatusNow())?.Config?.PowerOnStart == true;
        string coolerLog = Path.Combine(root, "cooler-frames.log");
        int frameMark = SharedLines(coolerLog).Length;
        string mixed = null;
        try { await CoolerClient.SetAsync(new { power_on_start = !powerBefore, flydigi_compat = true }, CancellationToken.None); } catch (InvalidOperationException e) { mixed = e.Message; }
        // Round 3: a connection change sent with it is refused too, before the cooler is disconnected.
        string stateBefore = (await CoolerStatusNow())?.State;
        string mixedDisconnect = null;
        try { await CoolerClient.SetAsync(new { connection = "disconnect", flydigi_compat = true }, CancellationToken.None); } catch (InvalidOperationException e) { mixedDisconnect = e.Message; }
        await Task.Delay(1000);
        bool stillConnected = stateBefore != "disconnected" && (await CoolerStatusNow())?.State != "disconnected";
        mixed = mixedDisconnect?.Contains("on its own") == true && stillConnected ? mixed : $"{mixed} / disconnect: {mixedDisconnect} ({stateBefore})";
        check(offRefused?.Contains("Nobody is signed in") == true && Nodes()[A].Security == carrying && mixed?.Contains("on its own") == true && mixedDisconnect?.Contains("on its own") == true && stillConnected
            && (await CoolerStatusNow())?.Config?.PowerOnStart == powerBefore && !SharedLines(coolerLog)[Math.Min(frameMark, SharedLines(coolerLog).Length)..].Any(f => f.Contains("\"cmd\":\"0C\"")),
            $"THERM-32 with nobody signed in, turning the setting off is refused, and a request that also changes Start with the PC is refused before anything reaches the cooler: the compatibility is changed on its own (audit issues 91 and 100): {offRefused} / {mixed}");

        await WriteFixture(fake, FlydigiState(true, false, null, new() { [A] = (oldA, true, null) }));
        string refused = null;
        try { await CoolerClient.SetAsync(new { flydigi_compat = true }, CancellationToken.None); } catch (InvalidOperationException e) { refused = e.Message; }
        var still = await CoolerStatusNow();
        check(refused?.Contains("Nobody is signed in") == true && still?.Config?.FlydigiCompat == false && Nodes()[A].Security == oldA,
            "THERM-32 with nobody signed in at the console the setting is refused and nothing is written or saved: " + refused);
        await WriteFixture(fake, FlydigiState(false, false, ConsoleSid, new()));
        await CoolerClient.SetAsync(new { flydigi_compat = false }, CancellationToken.None);
    }

    // THERM-32 (4): the laptop fan readers on the fake WMI table: THRM's order, decoding, a missing GPU fan, the 12,000 RPM
    // limit, keeping the reader that answered, the 30 s wait after three failures and giving up after three probes.
    async Task VerifyLaptopFanReaders(string root, string data, Action<bool, string> check)
    {
        string fake = FanWmiFake(root), calls = fake + ".calls";
        static string Uni(int cpu, int gpu) => $"\"1099511628900\":{(cpu & 0xff) << 8 | cpu >> 8 & 0xff},\"1099511628908\":{(gpu & 0xff) << 8 | gpu >> 8 & 0xff}";
        const string Asus = "\"AsusAtkWmi_WMNB.DSTS\":{\"1114131\":65570,\"1114132\":\"error\"}";
        const string Older = "\"LENOVO_FAN_METHOD.Fan_GetCurrentFanSpeed\":{\"0\":3300,\"1\":3200}";
        const string Current = "\"LENOVO_OTHER_METHOD.GetFeatureValue\":{\"67305473\":3100,\"67305474\":3000}";
        string Table(string methods, double skew = 0) => "{\"methods\":{" + methods + "},\"lenovo_max\":{\"1\":5100,\"2\":5000},\"skew_s\":" + skew.ToString(CultureInfo.InvariantCulture) + "}";
        async Task<string> Reader()
        {
            using var c = new CancellationTokenSource(3000);
            try { return await HardwareClient.Shared.RequestAsync("health", null, c.Token) is { } h ? HardwareClient.Text(h, "laptop_fan_reader") : null; }
            catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { return null; }
        }
        async Task<HardwareFan[]> LaptopFans()
        {
            using var c = new CancellationTokenSource(3000);
            try { return (await HardwareClient.SnapshotAsync(c.Token))?.Reading.Fans.Where(f => f.Rpm is 3456 or 2345 or 3400 or 3300 or 3200 or 3100 or 3000).ToArray() ?? []; }
            catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { return []; }
        }
        string[] Calls() { try { return SharedLines(calls); } catch (IOException) { return []; } }
        async Task<(string Reader, HardwareFan[] Fans, string[] Calls)> Fresh(string table, string want, int cpuRpm)
        {
            await WriteFixture(fake, table);
            int mark = Calls().Length;
            using (var c = new CancellationTokenSource(3000)) await HardwareClient.Shared.RequestAsync("laptop_fans_reset", null, c.Token);
            string got = null; HardwareFan[] fans = [];
            await UntilTrue(async () => (got = await Reader()) == want && (fans = await LaptopFans()) is [{ } first, ..] && first.Rpm == cpuRpm, 10000);
            return (got, fans, Calls()[Math.Min(mark, Calls().Length)..]);
        }
        static string F(HardwareFan[] fans) => string.Join(", ", fans.Select(f => $"{f.Name} {f.Rpm} max {f.Max}"));

        var uni = await Fresh(Table($"\"AcpiTest_MULong.GetSetULong\":{{{Uni(3456, 2345)}}},{Asus},{Older},{Current}"), "Uniwill WMI EC", 3456);
        check(uni.Reader == "Uniwill WMI EC" && uni.Fans is [{ Name: "CPU fan", Rpm: 3456, Max: null }, { Name: "GPU fan", Rpm: 2345 }] && uni.Calls.All(l => l.StartsWith("AcpiTest_MULong.GetSetULong ")) && SharedLines(Path.Combine(data, "service.log")).Any(l => l.Contains("Laptop fans: reading through Uniwill WMI EC.")),
            "THERM-32 with every reader available Uniwill's comes first, its EC registers read big-endian (function code 1, a read), it alone is asked and the log names it: " + F(uni.Fans));
        var asus = await Fresh(Table($"{Asus},{Older},{Current}"), "ASUS ATK WMI", 3400);
        check(asus.Reader == "ASUS ATK WMI" && asus.Fans is [{ Name: "CPU fan", Rpm: 3400 }] && asus.Calls.FirstOrDefault()?.StartsWith("AcpiTest_MULong") == true,
            "THERM-32 without Uniwill's interface ASUS's DSTS answers next (presence bit, hundreds of RPM), and a GPU fan that does not answer is left out: " + F(asus.Fans));
        var older = await Fresh(Table($"{Older},{Current}"), "Lenovo WMI", 3300);
        check(older.Reader == "Lenovo WMI" && older.Fans is [{ Name: "CPU fan", Rpm: 3300, Max: 5100 }, { Name: "GPU fan", Rpm: 3200, Max: 5000 }],
            "THERM-32 then the older Lenovo method, with each fan's maximum from Lenovo's fan table: " + F(older.Fans));
        var current = await Fresh(Table(Current), "Lenovo WMI (current)", 3100);
        check(current.Reader == "Lenovo WMI (current)" && current.Fans is [{ Name: "CPU fan", Rpm: 3100 }, { Name: "GPU fan", Rpm: 3000 }],
            "THERM-32 then the current Lenovo method (GetFeatureValue 0x04030001 and 0x04030002): " + F(current.Fans));
        // Audit issue 89: a speed of 0xFFFFFFFF is refused before it is narrowed (it must not become -1 and pass the range check).
        var wrapped = await Fresh(Table("\"LENOVO_FAN_METHOD.Fan_GetCurrentFanSpeed\":{\"0\":4294967295,\"1\":3200}," + Current), "Lenovo WMI (current)", 3100);
        check(wrapped.Reader == "Lenovo WMI (current)" && wrapped.Fans is [{ Rpm: 3100 }, { Rpm: 3000 }],
            "THERM-32 audit issue 89: a fan speed of 4,294,967,295 fails the older Lenovo read, so the current Lenovo method is used: " + wrapped.Reader + " " + F(wrapped.Fans));
        var limit = await Fresh(Table($"\"AcpiTest_MULong.GetSetULong\":{{{Uni(13000, 2345)}}},{Asus}"), "ASUS ATK WMI", 3400);
        check(limit.Reader == "ASUS ATK WMI" && limit.Fans is [{ Rpm: 3400 }], "THERM-32 a speed above 12,000 RPM fails the read, so the next reader is used: " + limit.Reader);

        // Kept: Uniwill answers, then fails; ASUS is never tried. Three failures in a row wait 30 s (the fake's clock skips ahead).
        var kept = await Fresh(Table($"\"AcpiTest_MULong.GetSetULong\":{{{Uni(3456, 2345)}}},{Asus}"), "Uniwill WMI EC", 3456);
        int failMark = Calls().Length;
        await WriteFixture(fake, Table($"\"AcpiTest_MULong.GetSetULong\":{{\"1099511628900\":\"error\"}},{Asus}"));
        bool waiting = await UntilTrue(async () => await Task.FromResult(SharedLines(Path.Combine(data, "service.log")).Any(l => l.Contains("Uniwill WMI EC failed 3 times in a row; trying again in 30 s"))), 15000);
        int waitMark = Calls().Length;
        await Task.Delay(5000);
        int duringWait = Calls().Length - waitMark;
        bool stillKept = await Reader() == "Uniwill WMI EC" && Calls()[failMark..].All(l => l.StartsWith("AcpiTest_MULong"));
        await WriteFixture(fake, Table($"\"AcpiTest_MULong.GetSetULong\":{{{Uni(3456, 2345)}}},{Asus}", skew: 31));
        bool back = await UntilTrue(async () => (await LaptopFans()) is [{ Rpm: 3456 }, { Rpm: 2345 }], 10000);
        check(kept.Reader == "Uniwill WMI EC" && waiting && duringWait == 0 && stillKept && back,
            $"THERM-32 the reader that answered is kept when it fails (ASUS is not tried), three failures in a row wait 30 s without calls ({duringWait} during the wait) and it is read again after the wait");

        // A stuck provider (each call hangs 15 s): the temperatures keep coming with fresh times, and the stuck fans are left out
        // once they are older than 12 s instead of being shown as current; they return when the provider answers again.
        string kepTable = Table($"\"AcpiTest_MULong.GetSetULong\":{{{Uni(3456, 2345)}}},{Asus}", skew: 31);
        int hangMark = Calls().Length;
        await WriteFixture(fake, kepTable.Replace("{\"methods\"", "{\"hang_ms\":15000,\"methods\""));
        await Task.Delay(1500);
        static async Task<HardwareSnapshot> SnapNow()
        {
            using var c = new CancellationTokenSource(3000);
            try { return await HardwareClient.SnapshotAsync(c.Token); } catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { return null; }
        }
        HardwareSnapshot s1, s2;
        s1 = await SnapNow();
        await Task.Delay(3000);
        s2 = await SnapNow();
        bool temperaturesGo = s1?.Time is { } t1 && s2?.Time is { } t2 && t2 - t1 >= TimeSpan.FromSeconds(2) && !s2.Stale;
        bool staleDropped = await UntilTrue(async () => (await LaptopFans()).Length == 0, 20000);
        // Audit issue 89: while a call hangs no other call starts (each hung call is 15 s, so at most two began in this time).
        int hangCalls = Calls().Length - hangMark;
        await WriteFixture(fake, kepTable);
        bool fansBack = await UntilTrue(async () => (await LaptopFans()) is [{ Rpm: 3456 }, { Rpm: 2345 }], 60000);
        check(temperaturesGo && staleDropped && fansBack && hangCalls <= 2,
            $"THERM-32 audit issue 89: a laptop fan call that hangs never holds up the temperatures ({s1?.Time:HH:mm:ss} then {s2?.Time:HH:mm:ss}, stale {s2?.Stale}), no second call starts while it hangs ({hangCalls} started), stuck fan speeds are left out once old, and they return when the provider answers");

        // Giving up: no interface answers three probes; the reader stops asking for the run.
        int noneBefore = SharedLines(Path.Combine(data, "service.log")).Count(l => l.Contains("Laptop fans: no supported fan interface"));
        await WriteFixture(fake, "{\"methods\":{}}");
        using (var c = new CancellationTokenSource(3000)) await HardwareClient.Shared.RequestAsync("laptop_fans_reset", null, c.Token);
        int probeMark = Calls().Length;
        bool gaveUp = await UntilTrue(async () => await Task.FromResult(SharedLines(Path.Combine(data, "service.log")).Count(l => l.Contains("Laptop fans: no supported fan interface")) > noneBefore), 15000);
        int afterGiveUp = Calls().Length;
        await Task.Delay(4500);
        check(gaveUp && Calls().Length == afterGiveUp && afterGiveUp - probeMark is 12 or 13 && await Reader() == null && (await LaptopFans()).Length == 0,
            $"THERM-32 when no reader answers three probes there are no laptop fans for the run and nothing more is asked ({afterGiveUp - probeMark} calls: four readers, three times)");
    }

    // Shaped like Lenovo's tables: the top two levels far apart (4,400 and 5,100 RPM).
    static readonly int[] LaptopLevelRpm = [1700, 2000, 2200, 2400, 2600, 2900, 3200, 3600, 4400, 5100];

    static string LaptopState(int mode, int[] table, int writes = 0, int[] cpuPoints = null, int[] gpuPoints = null) => JsonSerializer.Serialize(new
    {
        mode, table, writes,
        fans = new[] { new { id = 1, max = 5100, levels = LaptopLevelRpm, points = cpuPoints }, new { id = 2, max = 5100, levels = LaptopLevelRpm, points = gpuPoints } },
    });

    static async Task<CoolerInfo> CoolerStatusNow()
    {
        using var c = new CancellationTokenSource(3000);
        try { return await CoolerClient.StatusAsync(c.Token); } catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { return null; }
    }

    // THERM-14..18, THERM-22: the fake cooler (a BS2 Pro emulator writing every frame to a log) behind the console instance.
    // Reads a file the hardware service writes without locking it: File.ReadAll* denies writers and replacement, so a
    // poll made the service's config save fail with access denied (THERM-11) and could fail the fake cooler's log append.
    // THERM-34: Settings, Thermals, Cooler's view (the Cooling tab's view in its settings layout), driven beside the tab's.
    CoolingView coolerSettingsVerification;
    CoolingView CoolerSettingsForVerification => coolerSettingsVerification ??= new CoolingView(settingsPage: true);
    async Task RefreshCoolingForVerification()
    {
        await performance.CoolingViewForVerification.RefreshAsync();
        await CoolerSettingsForVerification.RefreshAsync();
    }

    static string SharedText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
    /// THERM-33: the timeline file the first service start finds: an event older than 400 days, one 10 days old and a line
    /// that is not an event, so the start drops the old one, skips the bad line and rewrites the file.
    static (long Old, long Recent, long Future, long FanRows) SeedTimeline(string data)
    {
        Directory.CreateDirectory(data);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), day = 86_400_000L;
        (long old, long recent, long future) = (now - 401 * day, now - 10 * day, now + 2 * day);
        // Issue 103: few enough bad lines that only their repair rewrites the file, and a torn last line without its end.
        File.WriteAllText(Path.Combine(data, "timeline.jsonl"), string.Join("\n",
        [
            $"{{\"t\":{old},\"kind\":\"disconnect\",\"key\":\"deviceDisconnected\"}}",
            $"{{\"t\":{recent},\"kind\":\"profile\",\"key\":\"curveSwitched\"}}",
            $"{{\"t\":{recent + 60_000},\"kind\":\"mode\",\"key\":\"smartControlOn\"}}",
            $"{{\"t\":{recent + 120_000},\"kind\":\"mode\",\"key\":\"smartControlOff\"}}",
            $"{{\"t\":{recent + 180_000},\"kind\":\"profile\",\"key\":\"curveSwitched\"}}",
            "not an event",
            $"{{\"t\":{future},\"kind\":\"resume\",\"key\":\"resumeFromSleep\"}}",
            $"{{\"t\":{recent + 240_000},\"ki",
        ]));
        // Issue 102: five minutes of 10 s fan rows from half an hour ago (cooler 1234 RPM; the laptop fans unread).
        long fanRows = (now - 30 * 60_000L) / 10_000 * 10_000;
        using (var writer = new BinaryWriter(File.Create(Path.Combine(data, "fans-10s.bin"))))
            for (int i = 0; i < 30; i++)
            {
                writer.Write(fanRows + i * 10_000L);
                foreach (float v in new[] { 1234f, 1234f, float.NaN, float.NaN, float.NaN, float.NaN }) writer.Write(v);
            }
        return (old, recent, future, fanRows);
    }

    static async Task<HardwareEvent[]> TimelineNow(DateTimeOffset from)
    {
        using var c = new CancellationTokenSource(3000);
        try { return await HardwareClient.TimelineAsync(from, DateTimeOffset.UtcNow.AddSeconds(5), c.Token) ?? []; }
        catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { return []; }
    }

    static async Task<HardwareSeries> HistoryNow(string metric, TimeSpan back)
    {
        using var c = new CancellationTokenSource(3000);
        try { return await HardwareClient.HistoryAsync(metric, DateTimeOffset.UtcNow - back, DateTimeOffset.UtcNow, c.Token); }
        catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { return null; }
    }

    // THERM-33: fan speed history and the cooler event timeline, on the fixture's fans and the fake cooler, and the Thermals
    // graph's Fans measure, markers, gaps, zoom and peaks.
    static async Task VerifyFanHistoryAndTimeline(string data, (long Old, long Recent, long Future, long FanRows) seeded, DateTimeOffset serviceStarted, ThermalsView view, Action<bool, string> check)
    {
        // The start: the seeded old event dropped by age, the bad line skipped, the file rewritten, the start recorded.
        var startup = await TimelineNow(serviceStarted.AddDays(-30));
        string fileText = SharedText(Path.Combine(data, "timeline.jsonl"));
        string[] fileLines = SharedLines(Path.Combine(data, "timeline.jsonl"));
        string Ms(long t) => t.ToString(CultureInfo.InvariantCulture);
        check(startup.Any(e => e.T == seeded.Recent && e.Key == "curveSwitched") && startup.Count(e => e.T >= seeded.Recent && e.T <= seeded.Recent + 180_000) == 4
            && startup.Any(e => e.Key == "coreStarted") && fileLines.Length > 0
            && !fileLines.Any(l => l.Contains("not an event")) && !fileLines.Any(l => l.Contains(Ms(seeded.Old))) && !fileLines.Any(l => l.Contains(Ms(seeded.Future)))
            && !fileLines.Any(l => l.Contains(Ms(seeded.Recent + 240_000))) && fileText.EndsWith('\n') && fileLines.Any(l => l.Contains("coreStarted"))
            && fileLines.All(l => l.StartsWith('{') && l.EndsWith('}')),
            "THERM-33 events are kept 400 days: at the start an event of 10 days ago is kept, one of 401 days ago is dropped; a malformed, a future and a torn line are dropped and the file rewritten whole before the start is recorded on its own line (issue 103): "
                + string.Join(", ", startup.Select(e => e.Key)));
        // Issue 102: a short range half an hour ago comes from the 10 s file, not the last 20 minutes kept in memory.
        HardwareSeries earlier;
        using (var c = new CancellationTokenSource(3000))
            earlier = await HardwareClient.HistoryAsync("cooler_rpm", DateTimeOffset.FromUnixTimeMilliseconds(seeded.FanRows - 60_000), DateTimeOffset.FromUnixTimeMilliseconds(seeded.FanRows + 300_000), c.Token);
        check(earlier is { Step: 10 } && earlier.Points.Length >= 25 && earlier.Points.All(p => p.Avg == 1234),
            $"THERM-33 a six-minute range from half an hour ago reads the 10 s fan file (issue 102): step {earlier?.Step}, {earlier?.Points.Length ?? 0} points");
        check(startup.Where(e => e.T >= serviceStarted.ToUnixTimeMilliseconds() - 60_000).Any(e => e.Key == "curveSwitched"),
            "THERM-33 the curves switched earlier in this run (by you and by a schedule) are on the timeline: " + startup.Count(e => e.Key == "curveSwitched"));

        // Control on the curve and connected; put back as it was at the end.
        var was = await CoolerStatusNow();
        await CoolerClient.SetAsync(new { enabled = true, mode = "curve" }, CancellationToken.None);
        bool connected = await UntilTrue(async () => (await CoolerStatusNow()) is { State: "connected", CurrentRpm: > 0 }, 30000);

        // (1) The fan speeds recorded with every sample and answered by history.
        HardwareSeries coolerRpm = null, cpuFan = null, gpuFan = null;
        bool recorded = await UntilTrue(async () =>
        {
            coolerRpm = await HistoryNow("cooler_rpm", TimeSpan.FromMinutes(10));
            cpuFan = await HistoryNow("cpu_fan_rpm", TimeSpan.FromMinutes(10));
            gpuFan = await HistoryNow("gpu_fan_rpm", TimeSpan.FromMinutes(10));
            return coolerRpm?.Points.Any(p => p.Avg > 0) == true && cpuFan?.Points.Any(p => p.Avg > 0) == true && gpuFan?.Points.Any(p => p.Avg > 0) == true;
        }, 15000);
        check(connected && recorded && File.Exists(Path.Combine(data, "fans-10s.bin")),
            $"THERM-33 the cooler's measured speed and the laptop's CPU and GPU fans are recorded every sample and answered by history, in their own files: {coolerRpm?.Points.Length} / {cpuFan?.Points.Length} / {gpuFan?.Points.Length} points");
        // The old history files keep their row size (7 metrics: 8 + 7 × 8 bytes).
        long tenSeconds = new FileInfo(Path.Combine(data, "history-10s.bin")).Length;
        check(tenSeconds % 64 == 0, "THERM-33 the temperature history files keep their format (64-byte rows): " + tenSeconds);

        // (2) Each event once, in order.
        var mark = DateTimeOffset.UtcNow.AddMilliseconds(-50);
        static async Task Power(string what) { using var c = new CancellationTokenSource(10000); await HardwareClient.Shared.RequestAsync("cooler_power", new { @event = what }, c.Token); }
        await CoolerClient.SetAsync(new { profile = "quiet" }, CancellationToken.None);
        await CoolerClient.SetAsync(new { profile = "performance" }, CancellationToken.None);
        await CoolerClient.SetAsync(new { mode = "gear" }, CancellationToken.None);
        await CoolerClient.SetAsync(new { mode = "curve" }, CancellationToken.None);
        await CoolerClient.SetAsync(new { connection = "disconnect" }, CancellationToken.None);
        await CoolerClient.SetAsync(new { connection = "connect" }, CancellationToken.None);
        bool reconnected = await UntilTrue(async () => (await CoolerStatusNow()) is { State: "connected" }, 30000);
        // Sleep, then both of Windows' resume notices of one wake: one resume event.
        await Power("suspend"); await Power("resume_automatic"); await Power("resume");
        bool back = await UntilTrue(async () => (await CoolerStatusNow()) is { State: "connected" }, 40000);
        var timeline = await TimelineNow(mark);
        string[] keys = timeline.Select(e => e.Key).ToArray();
        int Count(string key) => keys.Count(k => k == key);
        // The two curve switches within 3 s are one event (THRM AddEvent's dedupe against the last event).
        string[] expected = ["curveSwitched", "smartControlOff", "smartControlOn", "deviceDisconnected", "deviceConnected", "systemSuspended", "deviceDisconnected", "resumeFromSleep", "deviceConnected"];
        bool inOrder = keys.Length == expected.Length && keys.SequenceEqual(expected);
        check(reconnected && back && inOrder && timeline.Zip(timeline.Skip(1)).All(p => p.First.T <= p.Second.T)
            && timeline.All(e => e.Kind == (e.Key switch { "deviceDisconnected" => "disconnect", "systemSuspended" or "resumeFromSleep" => "resume", "curveSwitched" => "profile", _ => "mode" })),
            "THERM-33 each event is recorded once with THRM's kind, oldest first: curve switched by you, automatic control off and on, Disconnect and Connect by you, sleep with the hand-off, resume and the reconnect: "
                + string.Join(", ", keys));
        check(Count("curveSwitched") == 1 && Count("resumeFromSleep") == 1, "THERM-33 the same event within 3 s is one event (two curve switches), and a wake's two resume notices give one resume");
        var markOther = DateTimeOffset.UtcNow.AddMilliseconds(-50);
        await Power("suspend"); await Power("resume"); await Task.Delay(3500); await Power("resume_automatic");
        bool backOther = await UntilTrue(async () => (await CoolerStatusNow()) is { State: "connected" }, 40000);
        var other = await TimelineNow(markOther);
        check(backOther && other.Count(e => e.Key == "resumeFromSleep") == 1,
            "THERM-33 a wake whose notices come the other way round, 3.5 s apart, also gives one resume (issue 107): " + string.Join(", ", other.Select(e => e.Key)));

        // (3) The Thermals graph: the Fans measure, markers, zoom kept across measures and reset, peaks and averages.
        view.MeasureForVerification(3);
        var chart = view.ChartForVerification;
        await UntilTrue(async () => { await view.RefreshForVerificationAsync(); return chart.SeriesForVerification.Length == 3 && chart.MarkersForVerification.Length > 0; }, 8000);
        string[] fanSeries = chart.SeriesForVerification;
        check(fanSeries.Length == 3 && fanSeries[0].StartsWith("Cooler|NetworkAllowed|") && fanSeries[1].StartsWith("CPU fan|Accent|") && fanSeries[2].StartsWith("GPU fan|TransferWarn|")
            && fanSeries.All(s => int.Parse(s.Split('|')[2], CultureInfo.InvariantCulture) > 0) && chart.Scale.High > 0,
            "THERM-33 the Fans measure shows the cooler (green), the CPU fan (accent) and the GPU fan (orange) in RPM: " + string.Join(", ", fanSeries));
        // The earlier cooler checks leave more than 12 events in the range: the chart shows THRM's choice of them.
        var shownMarkers = chart.MarkersForVerification;
        var (rangeFrom, rangeTo) = chart.ShownForVerification;
        var inRange = (await TimelineNow(DateTimeOffset.FromUnixTimeMilliseconds(rangeFrom))).Where(e => e.T <= rangeTo).ToArray();
        var chosen = ThermalsChart.Markers(inRange);
        check(shownMarkers.Length > 0 && shownMarkers.Length <= ThermalsChart.MarkerCap && shownMarkers.Select(m => m.T).SequenceEqual(chosen.Select(e => e.T))
            && shownMarkers.Any(m => m.Key == "deviceDisconnected"),
            $"THERM-33 every measure marks the events of the range, THRM's choice of at most 12: {shownMarkers.Length} of {inRange.Length} events, " + string.Join(", ", shownMarkers.GroupBy(m => m.Key).Select(g => g.Key + " " + g.Count())));
        string[] summary = view.SummaryForVerification;
        check(summary.Length == 3 && summary.All(s => s.Contains(" peak ") && s.Contains(" · avg ") && s.EndsWith(" RPM")) && summary[1].StartsWith("CPU fan peak ") && summary[2].StartsWith("GPU fan peak "),
            "THERM-33 below the graph each series shows its peak and average: " + string.Join(" | ", summary));
        var (shownFrom, shownTo) = chart.ShownForVerification;
        long zoomFrom = mark.ToUnixTimeMilliseconds() - 30_000, zoomTo = shownTo;
        chart.ZoomTo(zoomFrom, zoomTo);
        bool zoomed = chart.Zoomed && view.ResetZoomShownForVerification && chart.ShownForVerification == (zoomFrom, zoomTo);
        var zoomRange = chart.Range;
        await Task.Delay(2500);
        view.MeasureForVerification(0);
        // Switching the measure starts its own refresh; wait for the temperature series to arrive.
        await UntilTrue(async () => { await view.RefreshForVerificationAsync(); return chart.SeriesForVerification is [var first, _] && first.StartsWith("CPU|Accent|"); }, 8000);
        // Issue 106: the refreshes while zoomed read the range the zoom was made in, so nothing of the zoom drops out.
        bool kept = chart.Zoomed && chart.ShownForVerification == (zoomFrom, zoomTo) && chart.SeriesForVerification is [var cpuLine, _] && cpuLine.StartsWith("CPU|Accent|")
            && chart.MarkersForVerification.Any(m => m.Key == "deviceDisconnected") && chart.Range == zoomRange;
        view.ResetZoomForVerification();
        bool reset = !chart.Zoomed && !view.ResetZoomShownForVerification && chart.ShownForVerification.From < zoomFrom;
        chart.ZoomTo(zoomFrom, zoomTo);
        view.RangeForVerification(1);
        await UntilTrue(async () => { await view.RefreshForVerificationAsync(); return !chart.Zoomed; }, 8000);
        bool rangeReset = !chart.Zoomed;
        view.RangeForVerification(0);
        check(zoomed && kept && reset && rangeReset && shownTo > shownFrom,
            $"THERM-33 a zoom is kept when the measure changes and the page refreshes (with the temperature series, the markers and the range it was made in), Reset zoom returns to the range and choosing another range resets it: {zoomed} / {kept} / {reset} / {rangeReset}");

        // The chart's own rules on readings it is given: gaps, the marker cap and priority, positive-only peaks.
        long t0 = DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeMilliseconds();
        var points = Enumerable.Range(0, 300).Where(i => i is < 100 or >= 160).Select(i => (t0 + i * 1000L, (double?)(i == 50 ? 0 : 1000 + i), (double?)(1000 + i))).ToArray();
        var probe = new ThermalsChart();
        HardwareEvent E(int s, string kind, string key) => new(t0 + s * 1000L, kind, key);
        HardwareEvent[] many =
        [
            .. Enumerable.Range(0, 6).Select(i => E(10 + i, "mode", "smartControlOn")),
            .. Enumerable.Range(0, 5).Select(i => E(20 + i, "profile", "curveSwitched")),
            .. Enumerable.Range(0, 4).Select(i => E(30 + i, "resume", "resumeFromSleep")),
            .. Enumerable.Range(0, 3).Select(i => E(40 + i, "disconnect", "deviceDisconnected")),
        ];
        probe.Set([new("Cooler", "NetworkAllowed", new HardwareSeries("cooler_rpm", 1, points))], many,
            DateTimeOffset.FromUnixTimeMilliseconds(t0), DateTimeOffset.FromUnixTimeMilliseconds(t0 + 300_000), "RPM");
        var gaps = probe.GapsForVerification;
        var picked = probe.MarkersForVerification;
        var stats = probe.Summary()[0];
        check(gaps is [var g] && g.Start == t0 + 99_000 && g.End == t0 + 160_000,
            "THERM-33 a stretch without readings longer than three times their spacing and 30 s is a recording gap: " + string.Join(", ", gaps.Select(x => $"{(x.Start - t0) / 1000}..{(x.End - t0) / 1000} s")));
        check(picked.Length == ThermalsChart.MarkerCap && picked.Count(m => m.Kind == "disconnect") == 3 && picked.Count(m => m.Kind == "resume") == 4
            && picked.Count(m => m.Kind == "profile") == 5 && picked.Count(m => m.Kind == "mode") == 0 && picked.Zip(picked.Skip(1)).All(p => p.First.T <= p.Second.T),
            "THERM-33 at most 12 markers, chosen as THRM does (disconnect, then sleep and resume, then curve, then mode): " + string.Join(", ", picked.GroupBy(m => m.Kind).Select(x => x.Key + " " + x.Count())));
        // Issue 104: markers at the same moment are all named under the pointer, on a span without readings too.
        var hoverProbe = new ThermalsChart();
        hoverProbe.Set([new("Cooler", "NetworkAllowed", new HardwareSeries("cooler_rpm", 1, []))], [E(100, "disconnect", "deviceDisconnected"), E(100, "resume", "systemSuspended")],
            DateTimeOffset.FromUnixTimeMilliseconds(t0), DateTimeOffset.FromUnixTimeMilliseconds(t0 + 300_000), "RPM");
        hoverProbe.Measure(new Size(600, 200)); hoverProbe.Arrange(new Rect(0, 0, 600, 200));
        string both = hoverProbe.HoverNote(600 * 100.0 / 300);
        check(both != null && both.Split(" · ").Length == 2, "THERM-33 two markers at one moment are both named on hover, on a span without readings: " + both);
        var fewer = ThermalsChart.Markers(Enumerable.Range(0, 14).Select(i => E(i, "mode", "smartControlOn")));
        check(fewer.Length == 12 && fewer[0].T == t0 + 2000, "THERM-33 within a kind the newest are kept");
        check(stats.Peak == 1299 && stats.Average is > 1000 and < 1300 && points.Count(p => p.Item2 == 0) == 1,
            $"THERM-33 the peak and average count only readings above zero (THRM summarizeHistoryPoints): peak {stats.Peak}, average {stats.Average:0.0}");
        await CoolerClient.SetAsync(new { enabled = was?.Enabled ?? true, mode = was?.Config?.Mode ?? "curve" }, CancellationToken.None);
        await UntilTrue(async () => (await CoolerStatusNow()) is { State: "connected" } || was?.Enabled == false, 30000);
        var empty = new ThermalsChart();
        empty.Set([new("GPU fan", "TransferWarn", new HardwareSeries("gpu_fan_rpm", 1, []))], [], DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow, "RPM");
        check(empty.Summary() is [{ Peak: null, Average: null }], "THERM-33 a series without readings has no data yet");
    }

    static string[] SharedLines(string path) => SharedText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();

    // THERM-12: the MCP tool, read only, against the console instance's test pipe (the child inherits it).
    static async Task VerifyThermalsMcp(string root, Action<bool, string> check)
    {
        string profile = Path.Combine(Settings.Dir, "mcp-thermals"); Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "settings.txt"), "performance.record=0\n");
        var start = new ProcessStartInfo(Program.Executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--performance-mcp"); start.Environment["PATHWEFT_PROFILE"] = profile; start.Environment["PATHWEFT_VERIFY_MCP_REVIEW"] = "apply";
        using var child = Process.Start(start)!; var errors = child.StandardError.ReadToEndAsync(); int id = 0;
        async Task<JsonElement> Call(string method, object parameters)
        {
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = ++id, method, @params = parameters })); await child.StandardInput.FlushAsync();
            using var response = JsonDocument.Parse(await child.StandardOutput.ReadLineAsync() ?? "{}"); return response.RootElement.Clone();
        }
        static (bool Error, JsonElement Data, string Text) Result(JsonElement reply)
        {
            var result = reply.GetProperty("result"); string text = result.GetProperty("content")[0].GetProperty("text").GetString();
            bool error = result.GetProperty("isError").GetBoolean();
            return (error, error ? default : JsonDocument.Parse(text).RootElement.Clone(), text);
        }
        await Call("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "Pathweft THERM-12 check", version = "1" } });
        await child.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}"); await child.StandardInput.FlushAsync();
        var tools = (await Call("tools/list", new { })).GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
        var tool = tools.FirstOrDefault(t => t.GetProperty("name").GetString() == "get_thermals");
        check(tool.ValueKind == JsonValueKind.Object && tool.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean(), "THERM-12 get_thermals is listed and read only");
        var answer = Result(await Call("tools/call", new { name = "get_thermals", arguments = new { metric = "cpu_temp", last_minutes = 10, limit = 5 } }));
        bool shaped = !answer.Error && answer.Data.GetProperty("snapshot").GetProperty("reading").GetProperty("cpu_temp").GetDouble() == 90
            && answer.Data.GetProperty("health").GetProperty("pawnio").GetBoolean() && answer.Data.GetProperty("history").GetProperty("series").ValueKind == JsonValueKind.Object
            && answer.Data.GetProperty("spikes").ValueKind is JsonValueKind.Object or JsonValueKind.Array && answer.Data.GetProperty("stability").ValueKind == JsonValueKind.Array
            && answer.Data.GetProperty("stability_available").ValueKind is JsonValueKind.True or JsonValueKind.False;
        check(shaped, "THERM-12 get_thermals answers the reading, maximums, health, a metric's history, the spikes and the stability events" + (shaped ? "" : ": " + answer.Text[..Math.Min(300, answer.Text.Length)]));
        // THERM-33: the fan speeds and the cooler events of the range.
        var fans = Result(await Call("tools/call", new { name = "get_thermals", arguments = new { metric = "cooler_rpm", last_minutes = 30, limit = 5 } }));
        bool fanShaped = !fans.Error && fans.Data.GetProperty("history").GetProperty("metric").GetString() == "cooler_rpm"
            && fans.Data.GetProperty("events") is { ValueKind: JsonValueKind.Array } ev && ev.GetArrayLength() > 0
            && ev.EnumerateArray().Any(e => e.GetProperty("event").GetString() == "Device disconnected" && e.GetProperty("kind").GetString() == "disconnect");
        check(fanShaped, "THERM-33 get_thermals answers the cooler's speed history and the cooler events of the range" + (fanShaped ? "" : ": " + fans.Text[..Math.Min(300, fans.Text.Length)]));
        var bad = Result(await Call("tools/call", new { name = "get_thermals", arguments = new { metric = "fan_rpm" } }));
        check(bad.Error && bad.Text.Contains("metric must be one of"), "THERM-12 an unknown metric is refused: " + bad.Text);

        // THERM-21: the cooler tools; set_ ones go through the review window (answered Apply here).
        JsonElement Tool(string name) => tools.FirstOrDefault(t => t.GetProperty("name").GetString() == name);
        check(Tool("get_cooler") is { ValueKind: JsonValueKind.Object } g && g.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()
            && Tool("set_cooler") is { ValueKind: JsonValueKind.Object } sc && !sc.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()
            && sc.GetProperty("inputSchema").GetProperty("properties") is var scp && scp.TryGetProperty("learning", out _) && scp.TryGetProperty("learning_bias", out _)
            && Tool("set_cooler_curve").ValueKind == JsonValueKind.Object, "THERM-21 get_cooler (read only), set_cooler (with THERM-26 learning and learning_bias) and set_cooler_curve are listed");
        string State(JsonElement data) => data.ValueKind == JsonValueKind.Object && data.TryGetProperty("state", out var st) ? st.GetString() : null;
        var cooler = Result(await Call("tools/call", new { name = "get_cooler", arguments = new { } }));
        check(!cooler.Error && cooler.Data.GetProperty("cooler").GetProperty("state").GetString() == "connected" && cooler.Data.GetProperty("cooler").GetProperty("config").GetProperty("active_profile").GetString() == "performance",
            "THERM-21 get_cooler answers the state and settings" + (cooler.Error ? ": " + cooler.Text : ""));
        var fixedSpeed = Result(await Call("tools/call", new { name = "set_cooler", arguments = new { mode = "fixed", rpm = 2200 } }));
        var status = await CoolerStatusNow();
        check(!fixedSpeed.Error && State(fixedSpeed.Data) == "Confirmed" && status is { CommandedRpm: 2200, Config.Mode: "fixed" },
            "THERM-21 set_cooler changes the mode and speed after Apply and reads them back: " + (fixedSpeed.Error ? fixedSpeed.Text : State(fixedSpeed.Data)));
        var same = Result(await Call("tools/call", new { name = "set_cooler", arguments = new { rpm = 2200 } }));
        var wrong = Result(await Call("tools/call", new { name = "set_cooler", arguments = new { gear = "turbo" } }));
        check(!same.Error && State(same.Data) == "Nothing to change" && wrong.Error && wrong.Text.Contains("gear must be one of"),
            "THERM-21 an unchanged setting is Nothing to change; an unknown gear is refused: " + wrong.Text);
        await VerifyCoolerMcp67(root, Call, Result, check);
        var curve = Result(await Call("tools/call", new { name = "set_cooler_curve", arguments = new { name = "Test curve", points = new[] { new[] { 30, 1500 }, new[] { 80, 2500 } } } }));
        var falling = Result(await Call("tools/call", new { name = "set_cooler_curve", arguments = new { profile = "performance", points = new[] { new[] { 30, 2000 }, new[] { 40, 1000 } } } }));
        status = await CoolerStatusNow();
        check(!curve.Error && State(curve.Data) == "Confirmed" && status?.Config?.Profiles.Any(p => p.Name == "Test curve" && p.Points.Length == 2) == true && falling.Error && falling.Text.Contains("never fall"),
            "THERM-21 set_cooler_curve adds a curve after Apply; a falling curve is refused before any review: " + (curve.Error ? curve.Text : State(curve.Data)));
        // Audit issue 99: an import's review shows the curves the code adds, with their points, and the curve it makes active.
        string code = ShareCode("{\"v\":1,\"a\":\"n\",\"p\":[{\"id\":\"d\",\"name\":\"Mcp day\",\"curve\":[{\"temperature\":30,\"rpm\":1000},{\"temperature\":80,\"rpm\":3000}]},{\"id\":\"n\",\"name\":\"Mcp night\",\"curve\":[{\"temperature\":40,\"rpm\":1200},{\"temperature\":90,\"rpm\":2400}]}]}");
        var imported = Result(await Call("tools/call", new { name = "set_cooler_curve", arguments = new { import_code = code } }));
        string[] reviewed = imported.Error ? [] : imported.Data.GetProperty("review").GetProperty("changes").EnumerateArray().Select(c => $"{c.GetProperty("setting").GetString()}={c.GetProperty("proposed").GetString()}").ToArray();
        status = await CoolerStatusNow();
        check(!imported.Error && State(imported.Data) == "Confirmed" && reviewed.Length == 3 && reviewed[0].StartsWith("curve Mcp day=30°C") && reviewed[1].StartsWith("curve Mcp night=40°C") && reviewed[2] == "active curve=Mcp night"
            && status?.Config?.Active?.Name == "Mcp night",
            "THERM-21/THERM-32 set_cooler_curve import_code reviews the curves it adds with their points and the curve it makes active (audit issue 99): " + string.Join(" | ", reviewed));
        foreach (var extra in status?.Config?.Profiles.Where(p => p.Name.StartsWith("Mcp ")) ?? []) await CoolerClient.CurveAsync(new { profile = extra.Id, delete = true }, CancellationToken.None);
        // Audit issue 92: the setting saved off while a device entry still carries the rule: off asked again is a change and is
        // confirmed once no entry carries it.
        const string Node = "VID_37D7&PID_1002&MI_00\\8&1a2b3c4d&0&0000";
        string old = Binary("O:BAG:SYD:(A;;GA;;;SY)(A;;GA;;;BA)"), fake = FlydigiFake(root);
        await WriteFixture(fake, FlydigiState(true, false, ConsoleSid, new() { [Node] = (old, true, null) }));
        await CoolerClient.SetAsync(new { flydigi_compat = true }, CancellationToken.None);
        using (var doc = JsonDocument.Parse(SharedText(fake)))
            await WriteFixture(fake, FlydigiState(true, false, ConsoleSid, new() { [Node] = (doc.RootElement.GetProperty("nodes").GetProperty(Node).GetProperty("security").GetString(), true, null) }, Node));
        // Audit issue 91: an Off that is saved while the entry could not be put back is Partly applied, not Not applied.
        var partly = Result(await Call("tools/call", new { name = "set_cooler", arguments = new { flydigi_compat = false } }));
        var partlyAfter = await CoolerStatusNow();
        check(!partly.Error && State(partly.Data) == "Partly applied" && partlyAfter?.Config?.FlydigiCompat == false,
            "THERM-21/THERM-32 set_cooler flydigi_compat off that is saved while an entry could not be put back answers Partly applied after the read-back (audit issue 91): " + (partly.Error ? partly.Text : State(partly.Data)));
        using (var doc = JsonDocument.Parse(SharedText(fake)))
            await WriteFixture(fake, FlydigiState(true, false, ConsoleSid, new() { [Node] = (doc.RootElement.GetProperty("nodes").GetProperty(Node).GetProperty("security").GetString(), true, null) }));
        var undo = Result(await Call("tools/call", new { name = "set_cooler", arguments = new { flydigi_compat = false } }));
        string undoBefore = undo.Error ? undo.Text : undo.Data.GetProperty("review").GetProperty("changes")[0].GetProperty("before").GetString();
        string restored;
        using (var doc = JsonDocument.Parse(SharedText(fake))) restored = doc.RootElement.GetProperty("nodes").GetProperty(Node).GetProperty("security").GetString();
        check(!undo.Error && State(undo.Data) == "Confirmed" && undoBefore.StartsWith("off, but 1 of 1") && restored == old,
            "THERM-21/THERM-32 set_cooler flydigi_compat off while an entry still carries the rule is reviewed as a change and confirmed once the entry is put back (audit issue 92): " + undoBefore);
        await WriteFixture(fake, FlydigiState(false, false, ConsoleSid, new()));
        var back = Result(await Call("tools/call", new { name = "set_cooler", arguments = new { mode = "curve" } }));
        check(!back.Error && State(back.Data) == "Confirmed", "THERM-21 set_cooler returns to the curve");
        child.StandardInput.Close(); await child.WaitForExitAsync();
        check(child.ExitCode == 0 && (await errors).Length == 0, "THERM-12 the MCP server exits cleanly");
    }
}
#endif
