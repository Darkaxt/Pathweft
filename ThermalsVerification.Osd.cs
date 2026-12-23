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
    static void VerifyOsd238(Action<bool, string> check)
    {
        // OSD-01: OsdSettings atomic round-trip and damaged file preservation.
        var original = OsdSettings.Read();
        try
        {
            var custom = new OsdConfig { Enabled = false, Style = "panel", Locked = true, FontSize = 16, Opacity = 0.75, RefreshMs = 2000, Items = ["fps", "cpu.temp", "gpu.temp"] };
            OsdSettings.Write(custom);
            var read = OsdSettings.Read();
            check(read.Style == "panel" && read.FontSize == 16 && read.RefreshMs == 2000 && read.Items.SequenceEqual(["fps", "cpu.temp", "gpu.temp"]),
                "OSD-01 OsdSettings persists and reloads osd.json");

            File.WriteAllText(OsdSettings.FilePath, "{damaged json");
            var recovered = OsdSettings.Read();
            check(recovered.Style == "bar" && File.Exists(OsdSettings.FilePath + ".bad"),
                "OSD-01 damaged osd.json falls back to defaults and keeps osd.json.bad");
            try { File.Delete(OsdSettings.FilePath + ".bad"); } catch { }
        }
        finally { OsdSettings.Write(original); }

        // OSD-01: OsdWindow styles, no activation, display clamping, all values missing.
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
            check(win.RenderedTextsForVerification.Length == 3 && win.RenderedTextsForVerification.All(t => t.Contains("--")),
                "OSD-01 all values missing renders placeholders without error");

            var (cx, cy) = OsdWindow.ClampRectForVerification(2500, 1500, 200, 40, new Rect(0, 0, 1920, 1080));
            check(cx == 1720 && cy == 1040, "OSD-01 moved or removed display clamps overlay back into view");
        }
        finally { win.Close(); }

        // OSD-02: Celsius/Fahrenheit display conversion, sensor parsing, and unavailable sensor filtering.
        check(ThermalsMetrics.Temp(20, fahrenheit: false) == "20°C" && ThermalsMetrics.Temp(20, fahrenheit: true) == "68°F",
            "OSD-02 temperature unit switches display between Celsius and Fahrenheit");

        using (var doc = JsonDocument.Parse("{\"cpu_temp\":55,\"cpu_p_clock\":5100,\"cpu_e_clock\":3900,\"gpu_clock\":2250,\"gpu_mem_load\":48,\"ram_temp\":42,\"board_temp\":37,\"gpu\":\"nvidia:0:Test\",\"gpus\":[{\"key\":\"nvidia:0:Test\",\"name\":\"Test GPU\"}]}"))
        {
            var r = HardwareReading.Parse(doc.RootElement);
            check(r.CpuPClock == 5100 && r.CpuEClock == 3900 && r.GpuClock == 2250 && r.GpuMemLoad == 48 && r.RamTemp == 42 && r.BoardTemp == 37 && r.Gpu == "nvidia:0:Test" && r.Gpus.Length == 1,
                "OSD-02 HardwareReading parses extended clocks, VRAM usage, memory/board temps and GPU identity");
            var avail = OsdMetrics.Available(r, includeAllWhenUnknown: false);
            check(avail.Any(m => m.Id == "cpu.pclock") && avail.Any(m => m.Id == "board.temp") && !avail.Any(m => m.Id == "cpu.voltage"),
                "OSD-02 values the PC does not report are not offered");
        }

        // OSD-01: automation steps osd.show and osd.hide.
        check(AutomationSteps.Of("osd.show") != null && AutomationSteps.Of("osd.hide") != null,
            "OSD-01 osd.show and osd.hide automation steps are registered");
    }
}
#endif
