#if DEBUG
using System.IO;
using System.Text.Json;
using System.Windows;
using FileExplorer.Automations;
using FileExplorer.Overlay;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    void VerifyOsd238(Action<bool, string> check)
    {
        // OSD-01: OsdSettings atomic round-trip, LastDisplay persistence, and damaged file preservation.
        var original = OsdSettings.Read();
        try
        {
            var custom = new OsdConfig { Enabled = false, Style = "panel", Locked = true, FontSize = 16, Opacity = 0.75, RefreshMs = 2000, LastDisplay = "\\\\.\\DISPLAY2", Items = ["fps", "cpu.temp", "gpu.temp"] };
            OsdSettings.Write(custom);
            var read = OsdSettings.Read();
            check(read.Style == "panel" && read.FontSize == 16 && read.RefreshMs == 2000 && read.LastDisplay == "\\\\.\\DISPLAY2" && read.Items.SequenceEqual(["fps", "cpu.temp", "gpu.temp"]),
                "OSD-01 OsdSettings persists and reloads osd.json including LastDisplay");

            File.WriteAllText(OsdSettings.FilePath, "{damaged json");
            var recovered = OsdSettings.Read();
            check(recovered.Style == "bar" && File.Exists(OsdSettings.FilePath + ".bad"),
                "OSD-01 damaged osd.json falls back to defaults and keeps osd.json.bad");
            try { File.Delete(OsdSettings.FilePath + ".bad"); } catch { }
        }
        finally { OsdSettings.Write(original); }

        // OSD-01: OsdWindow styles, no activation, visual reuse, pixel clamping on a second display at another scale, all values missing.
        var win = new OsdWindow();
        try
        {
            win.ApplyConfig(new OsdConfig { Locked = true, Style = "bar", Items = ["fps", "cpu.temp", "gpu.temp"] });
            const int NoActivate = 0x08000000, ToolWindow = 0x00000080, Layered = 0x00080000, Transparent = 0x00000020;
            int lockedStyle = win.ExStyleForVerification;
            check(!win.ShowActivated && (lockedStyle & (NoActivate | ToolWindow | Layered | Transparent)) == (NoActivate | ToolWindow | Layered | Transparent),
                "OSD-01 locked overlay has WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW, WS_EX_LAYERED and WS_EX_TRANSPARENT");

            win.ApplyConfig(new OsdConfig { Locked = false, Style = "panel", Items = ["fps", "cpu.temp", "gpu.temp"] });
            check((win.ExStyleForVerification & Transparent) == 0, "OSD-01 unlocked overlay clears WS_EX_TRANSPARENT");

            win.UpdateReading(HardwareReading.Empty, null, OsdFrameSample.Empty, fahrenheit: false);
            check(win.RowVisualCountForVerification == 3 && win.RenderedTextsForVerification.Length == 3 && win.RenderedTextsForVerification.All(t => t.Contains("--")),
                "OSD-01 all values missing renders placeholders and reuses row visuals");

            var busy = HardwareReading.Empty with { CpuTemp = 71, GpuTemp = 64 };
            foreach (string style in new[] { "bar", "panel" })
            {
                win.ApplyConfig(new OsdConfig { Locked = true, Style = style, Items = ["fps", "fps.low", "fps.ms", "cpu.temp", "gpu.temp"] });
                win.UpdateReading(busy, null, new OsdFrameSample(118, 87, 8.5), fahrenheit: false);
                LoosePicture((FrameworkElement)win.Content, style == "bar" ? 640 : 220, "osd-" + style);
            }

            // Second display at physical pixels (1920, 0, 2560x1440) e.g. 150% DPI scale.
            var (cx, cy) = OsdWindow.ClampPixelsForVerification(4600, 1500, 300, 60, 1920, 0, 2560, 1440);
            check(cx == 4180 && cy == 1380, "OSD-01 second display at another scale clamps overlay in physical pixels");
        }
        finally { win.Close(); }

        // OSD-01: dragging does not hide a display shown by hand; game-only mode responds to already-running game state.
        var savedCfg = OsdSettings.Read();
        try
        {
            OsdSettings.Write(new OsdConfig { Enabled = false, OnlyInGames = false });
            using var host = new OsdHost();
            host.ApplyForVerification();
            host.ShowOverlay();
            Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            check(host.ShouldShowForVerification, "OSD-01 ShowOverlay shows display even when Enabled is off");
            host.SimulateMoveForVerification("\\\\.\\DISPLAY2", new OsdPosition(120, 80));
            host.ApplyForVerification();
            check(host.ShouldShowForVerification && OsdSettings.Read().LastDisplay == "\\\\.\\DISPLAY2",
                "OSD-01 dragging saves display and position without hiding a manually shown overlay");

            OsdSettings.Write(new OsdConfig { Enabled = true, OnlyInGames = true });
            host.ApplyForVerification();
            host.SetGameRunningForVerification(false); // a game may really run on this PC
            check(!host.ShouldShowForVerification, "OSD-01 OnlyInGames hides overlay when no game is running");
            host.SetGameRunningForVerification(true);
            check(host.ShouldShowForVerification, "OSD-01 OnlyInGames shows overlay when a game is running");
        }
        finally { OsdSettings.Write(savedCfg); }

        // OSD-02: Celsius/Fahrenheit display conversion, sensor parsing, and unavailable sensor filtering (cooler only when connected).
        check(ThermalsMetrics.Temp(20, fahrenheit: false) == "20°C" && ThermalsMetrics.Temp(20, fahrenheit: true) == "68°F",
            "OSD-02 temperature unit switches display between Celsius and Fahrenheit");

        using (var doc = JsonDocument.Parse("{\"cpu_temp\":55,\"cpu_p_clock\":5100,\"cpu_e_clock\":3900,\"gpu_clock\":2250,\"gpu_mem_load\":48,\"ram_temp\":42,\"board_temp\":37,\"gpu\":\"nvidia:0:Test\",\"gpus\":[{\"key\":\"nvidia:0:Test\",\"name\":\"Test GPU\"}]}"))
        {
            var r = HardwareReading.Parse(doc.RootElement);
            check(r.CpuPClock == 5100 && r.CpuEClock == 3900 && r.GpuClock == 2250 && r.GpuMemLoad == 48 && r.RamTemp == 42 && r.BoardTemp == 37 && r.Gpu == "nvidia:0:Test" && r.Gpus.Length == 1,
                "OSD-02 HardwareReading parses extended clocks, VRAM usage, memory/board temps and GPU identity");
            var noCooler = OsdMetrics.Available(r, hasConnectedCooler: false, includeAllWhenUnknown: false);
            var withCooler = OsdMetrics.Available(r, hasConnectedCooler: true, includeAllWhenUnknown: false);
            check(noCooler.Any(m => m.Id == "cpu.pclock") && noCooler.Any(m => m.Id == "board.temp") && !noCooler.Any(m => m.Id == "cpu.voltage") && !noCooler.Any(m => m.Id == "fan.cooler") && withCooler.Any(m => m.Id == "fan.cooler"),
                "OSD-02 values the PC does not report are not offered and cooler fan requires a connected cooler");
        }

        // OSD-01: automation steps osd.show and osd.hide.
        check(AutomationSteps.Of("osd.show") != null && AutomationSteps.Of("osd.hide") != null,
            "OSD-01 osd.show and osd.hide automation steps are registered");
    }

    static async Task VerifyFramesService238Async(string framesFake, Action<bool, string> check)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var selftest = await HardwareClient.Shared.RequestAsync("frames_selftest", null, cts.Token);
        bool Bool(string name) => selftest is { } r && r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        check(Bool("batch_ok") && Bool("stale_ok"), "OSD-03 uneven batches give expected FPS/1% low/ms and stale frames return null");
        check(Bool("gen_dropped") && Bool("timed_out") && Bool("restarted") && Bool("leftover_ok"),
            "OSD-03 old generation dropped, idle timeout clears active, restart works, leftover session stopped");

        string logPath = framesFake + ".log";
        await HardwareClient.FramesStartAsync(4321, cts.Token);
        var active = await HardwareClient.FramesAsync(cts.Token);
        await HardwareClient.FramesStopAsync(cts.Token);
        var stopped = await HardwareClient.FramesAsync(cts.Token);
        string log = File.Exists(logPath) ? File.ReadAllText(logPath) : "";
        check(active is { Active: true } && stopped is { Active: false } && log.Contains("leftover_stop") && log.Contains("start 4321") && log.Contains("stop"),
            "OSD-03 fake service trace logs leftover_stop, start, stop and reports active state");
    }
}
#endif
