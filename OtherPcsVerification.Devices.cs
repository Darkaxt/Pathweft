#if DEBUG
using System.Drawing;
using System.IO;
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

        await Task.CompletedTask;
    }
}
#endif
