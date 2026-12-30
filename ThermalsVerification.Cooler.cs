#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    static async Task<bool> CoolerUntil(Func<Task<bool>> done, int ms = 12000)
    {
        var clock = Stopwatch.StartNew();
        while (!await done()) { if (clock.ElapsedMilliseconds > ms) return false; await Task.Delay(200); }
        return true;
    }

    static string[] CoolerFrames(string coolerLog) { try { return SharedLines(coolerLog); } catch (IOException) { return []; } }

    static bool CoolerHas(IEnumerable<string> frames, string cmd, string payload) => frames.Any(f => f.Contains($"\"cmd\":\"{cmd}\"") && f.Contains($"\"payload\":\"{payload}"));

    static async Task CoolerPower(string what)
    {
        using var c = new CancellationTokenSource(10000);
        await HardwareClient.Shared.RequestAsync("cooler_power", new { @event = what }, c.Token);
    }

    async Task VerifyCooler(string root, string coolerLog, ThermalsHost host, CancellationTokenSource stopThrm, Task thrmServing, Action<bool, string> check)
    {
        var cooling = performance.CoolingViewForVerification;
        var coolerSettings = CoolerSettingsForVerification;
        await VerifyCoolerImportAndConnect(root, coolerLog, host, stopThrm, thrmServing, cooling, coolerSettings, check);
        await VerifyCoolerGearAndLights(root, coolerLog, cooling, check);
        await VerifyCoolerLaptopFans(root, coolerLog, host, cooling, coolerSettings, check);
        await VerifyCoolerLearning(cooling, check);
        await VerifyCoolerSensorsAndNoise(root, cooling, coolerSettings, check);
        await VerifyCoolerSafetyRampAndStall(root, coolerLog, check);
        await VerifyCoolerSafetyPowerAndButton(coolerLog, check);
        await VerifyCoolerSafetyEdgeCases(root, coolerLog, check);
        await VerifyCoolerTabUi(cooling, coolerSettings, check);
    }

    async Task VerifyCoolerImportAndConnect(string root, string coolerLog, ThermalsHost host, CancellationTokenSource stopThrm, Task thrmServing, CoolingView cooling, CoolingView coolerSettings, Action<bool, string> check)
    {
        var off = await CoolerStatusNow();
        check(off is { Enabled: false, State: "off", Config: { Profiles.Length: > 0 } }, "THERM-14 cooler_status answers; cooler control is off by default: " + off?.State);
        string refused = null;
        try { await CoolerClient.SetAsync(new { enabled = true }, CancellationToken.None); } catch (InvalidOperationException e) { refused = e.Message; }
        check(refused?.Contains("THRM is running") == true && (await CoolerStatusNow())?.Enabled == false, "THERM-17 turning control on while THRM runs is refused and changes nothing: " + refused);

        // THERM-18: THRM's settings from a fixture copy; control stays off.
        string thrmConfig = Path.Combine(root, "thrm-config.json");
        File.WriteAllText(thrmConfig, """
            {"autoControl":true,"customSpeedEnabled":false,"customSpeedRPM":2100,"manualGear":"强劲","manualLevel":"中",
             "activeFanCurveProfileId":"performance","tempSource":"max","tempUpdateRate":1,"tempSampleCount":1,
             "fanCurveProfiles":[{"id":"performance","name":"Performance","curve":[{"temperature":30,"rpm":1700},{"temperature":70,"rpm":2200},{"temperature":90,"rpm":2600},{"temperature":100,"rpm":3000}]},
                                 {"id":"quiet","name":"Quiet","curve":[{"temperature":30,"rpm":1300},{"temperature":90,"rpm":2000}]}],
             "smartControl":{"learning":false,"learnedOffsetsByProfile":{"performance":[0,40,60,0]},"learnedOffsets":[5,6],"filterTransientSpike":false,"targetTemp":72,
                             "targetTempByProfile":{"performance":72,"quiet":60},"learningBiasByProfile":{"quiet":"quiet"},"noiseWeight":4,
                             "noiseProfile":[{"rpm":1000,"db":20},{"rpm":1500,"db":20.5},{"rpm":2000,"db":21},{"rpm":2500,"db":31},{"rpm":3000,"db":31.5},{"rpm":3500,"db":32}]},
             "disableGpuMonitoring":false,"cpuSensor":"cpu/Test CPU/CPU Package",
             "lightStrip":{"mode":"smart_temp","brightness":80,"smartTempBands":[{"minTemp":0,"preset":1},{"minTemp":80,"preset":3}]},
             "timeCurveSchedule":{"enabled":false,"rules":[{"id":"night","name":"Night","enabled":true,"weekdays":[5,1,1,8],"startTime":"22:00","endTime":"07:00","curveProfileId":"quiet"}]},
             "gearLight":true,"powerOnStart":true,"smartStartStop":"immediate","suspendTurnOff":false}
            """);
        Environment.SetEnvironmentVariable("PATHWEFT_VERIFY_THRM_CONFIG", thrmConfig);
        await coolerSettings.ImportForVerification();
        var imported = await CoolerStatusNow();
        var cfg = imported?.Config;
        check(imported is { Enabled: false } && cfg is { Mode: "curve", ActiveProfile: "performance", Gear: "performance", Lights: "smart_temp", Brightness: 80, GearLight: true, PowerOnStart: true, SmartStartStop: "immediate", Imported: not null }
            && cfg.Profiles.Length == 2 && cfg.Active.Points.Length == 4 && cfg.Active.Offsets.SequenceEqual([0, 40, 60, 0]) && coolerSettings.ResultForVerification?.StartsWith("Saved") == true
            && coolerSettings.ChipsForVerification.Any(c => c.StartsWith("THRM settings imported ")) && !cooling.ChipsForVerification.Any(c => c.StartsWith("THRM settings imported")),
            "THERM-18, THERM-34 Import THRM settings (Settings, Thermals, Cooler) brings the curves with their learned offsets, the gear, lights and options, control stays off, and the import chip shows in the settings, not on the tab: "
            + coolerSettings.ResultForVerification + " / " + string.Join(", ", coolerSettings.ChipsForVerification));
        check(cfg?.Schedule is { Enabled: false, Rules: [{ Id: "night", Name: "Night", Enabled: true, Start: "22:00", End: "07:00", Profile: "quiet" } night] } && night.Weekdays.SequenceEqual([1, 5]),
            "THERM-32 Import THRM settings brings THRM's schedule (timeCurveSchedule), its days deduplicated and sorted: " + string.Join(" ", cfg?.Schedule.Rules.Select(x => $"{x.Id}|{x.Name}|{string.Join(",", x.Weekdays)}|{x.Start}|{x.End}|{x.Profile}") ?? []));
        {
            // THERM-31: THRM's per-curve targets and bias, its global offsets for a curve missing from the per-curve map, the
            // noise profile and the sensor choice come along.
            JsonElement Profile(string id) => cfg.Raw.GetProperty("profiles").EnumerateArray().First(p => p.GetProperty("id").GetString() == id);
            int? Target(string id) => Profile(id).TryGetProperty("target_temp", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
            string BiasOf(string id) => Profile(id).TryGetProperty("bias", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var tuning = cfg.Raw.GetProperty("tuning");
            bool noise = tuning.GetProperty("noise_profile").GetArrayLength() == 6 && tuning.GetProperty("noise_weight").GetInt32() == 4;
            var quiet = cfg.Profiles.First(p => p.Id == "quiet");
            check(Target("performance") == 72 && Target("quiet") == 60 && BiasOf("quiet") == "quiet" && cfg.TargetTemp == 72 && cfg.LearningBias == "balanced"
                && quiet.Offsets.SequenceEqual([5, 6]) && noise && cfg.CpuSensors.SequenceEqual(["cpu/Test CPU/CPU Package"]) && cfg.ReadGpu && cfg.GpuSensor == null,
                $"THERM-31 Import THRM settings brings each curve's target (72 and 60 °C) and bias, the global learned offsets for the curve missing from the per-curve map ({string.Join(",", quiet.Offsets)}), the noise profile and the CPU sensor");
            // The later checks follow the readings' own CPU temperature (the fixture's .temp file changes only that).
            await CoolerClient.SetAsync(new { cpu_sensors = Array.Empty<string>() }, CancellationToken.None);
        }

        // THRM closes; Pathweft takes the cooler (THERM-14 connect, THERM-15 replay, THERM-16 the curve at 90 °C).
        stopThrm.Cancel(); await thrmServing;
        await CoolerUntil(async () => (await CoolerStatusNow())?.ThrmRunning == false);
        await CoolerClient.SetAsync(new { enabled = true }, CancellationToken.None);
        CoolerInfo live = null;
        bool connected = await CoolerUntil(async () => (live = await CoolerStatusNow()) is { State: "connected", CommandedRpm: 2600, CurrentRpm: 2600 });
        string[] frames = [];
        bool Sent(string cmd, string payload = "") => frames.Any(f => f.Contains($"\"cmd\":\"{cmd}\"") && f.Contains($"\"payload\":\"{payload}"));
        // The startup replay continues after the status reads connected (each command waits for the cooler's answer).
        await CoolerUntil(() => { frames = CoolerFrames(coolerLog); return Task.FromResult(Sent("21", "280A") && Sent("48", "01") && Sent("0C", "01") && Sent("0D") && Sent("44")); });
        check(connected && live.Model == "BS2 Pro" && live.ControlTemp == 90 && Sent("21", "280A") && Sent("48", "01") && Sent("0C", "01") && Sent("0D") && Sent("44"),
            $"THERM-16 with THRM closed Pathweft drives the fake cooler: BS2 Pro, curve at 90 °C → 2,600 RPM, replaying gear light, power-on start, smart start/stop and the light preset ({frames.Length} frames): " + live?.State);
        check(!Sent("46", "01"), "THERM-30 a light strip the cooler reports on (its 0x45 answer) is not switched on again at connect: no 46 01 among the connect frames");
        {
            // THERM-30: Device information, THRM's device read (the fake answers an initialized controller with made-up identity).
            await RefreshCoolingForVerification();
            bool button = coolerSettings.DeviceButtonShownForVerification;
            await coolerSettings.DeviceForVerificationAsync(false);
            string[] rows = coolerSettings.DeviceRowsForVerification;
            check(button && rows.Contains("Model: BS2 Pro") && rows.Contains("Firmware: 1.0.2.0 (THRM firmware 7)") && rows.Contains("Setup state: initialized")
                && rows.Contains("Device ID: FA:4E:00:00:00:01") && rows.Contains("Identity marker: 10203040506070") && rows.Contains("Controller tier: 3")
                && rows.Contains("Gears it can select: 1 to 4") && rows.Contains("Work state: fixed gear 2") && rows.Contains("Lights: On")
                && rows.Any(r => r.StartsWith("Gear speeds: ")) && rows.Contains("Serial number: FAKE-0001") && rows.Contains("Product name: Fake Cooler")
                && !rows.Any(r => r.StartsWith("Not answered") || r.StartsWith("Could not read")),
                "THERM-30 the Cooling tab's Device information shows what the cooler reported at connect (firmware 1.0.2.0 with THRM firmware 7, setup state, device ID, identity, tier, gears, work state, lights, HID strings): " + string.Join(" | ", rows));
            int before = CoolerFrames(coolerLog).Length;
            await coolerSettings.DeviceForVerificationAsync(true);
            rows = coolerSettings.DeviceRowsForVerification;
            check(CoolerFrames(coolerLog)[before..].Any(f => f.Contains("\"cmd\":\"01\"")) && rows.Contains("Work state: auto/realtime") && rows.Any(r => r.StartsWith("Now: Speed set by Pathweft")),
                "THERM-30 Refresh reads the cooler again (01 sent) and shows its work state now, under Pathweft's realtime control: " + string.Join(" | ", rows));
        }
        bool readout = await CoolerUntil(() => Task.FromResult(host.Cooler is { FromPathweft: true, Rpm: 2600 }));
        check(readout && host.Cooler.Name == "BS2 Pro", "THERM-16 the readout's fan speed comes from Pathweft's own cooler control once it drives the cooler: " + host.Cooler?.Rpm);
    }

    async Task VerifyCoolerTabUi(CoolingView cooling, CoolingView coolerSettings, Action<bool, string> check)
    {
        OpenThermals("page");
        await CoolerUntil(() => Task.FromResult(performance.Selected == PerformancePanel.Thermals));
        performance.ThermalsTabForVerification(3);
        await RefreshCoolingForVerification(); await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        var chips = cooling.ChipsForVerification;
        check(chips.Contains("Connected") && chips.Contains("BS2 Pro") && chips.Contains($"Fan {2600:N0} RPM") && chips.Contains("Curve at 90°C") && cooling.ChartForVerification.PointCount == 4
            && cooling.ChartForVerification.Live == (90, 2600) && cooling.ProfilePickerShownForVerification && cooling.GearsEnabledForVerification.All(e => e),
            "THERM-19 the Cooling tab shows the cooler, its speed, the curve with the live point, the curve picker and the gears: " + string.Join(", ", chips));
        check(cooling.ConnectionButtonForVerification == "Disconnect" && coolerSettings.FollowButtonShownForVerification
            && coolerSettings.KeepSettingsLabelForVerification == "Keep settings after reconnect",
            "THERM-29 the Cooling tab offers Disconnect for the connected cooler and Settings, Thermals, Cooler offers Keep settings after reconnect: " + cooling.ConnectionButtonForVerification);
        {
            var back = performance.ThermalsHeadingForVerification;
            Rect backRect = back.TransformToAncestor(this).TransformBounds(new Rect(back.RenderSize)), captionRect = CaptionButtons.TransformToAncestor(this).TransformBounds(new Rect(CaptionButtons.RenderSize));
            var link = cooling.SettingsLinkForVerification;
            double linkRight = link == null ? 0 : link.TransformToAncestor(cooling).Transform(new Point(link.ActualWidth, 0)).X;
            var tab = performance.ThermalsTabForVerificationElement;
            Rect tabRect = tab.TransformToAncestor(this).TransformBounds(new Rect(tab.RenderSize));
            string brightness = coolerSettings.BrightnessTextForVerification;
            check(!backRect.IntersectsWith(captionRect) && backRect.Top >= captionRect.Bottom && tabRect.Top >= backRect.Bottom && link != null && cooling.ActualWidth - linkRight < 4 && brightness is null or [.., '%'] && BackToFilesShown(),
                $"THERM-19, THERM-34 the System analysis heading sits below the caption buttons ({backRect} vs {captionRect}), the tabs on their own row below it ({tabRect}), Cooler settings at the right ({linkRight:0} of {cooling.ActualWidth:0}), the settings' brightness shows its percent ({brightness ?? "lights off"}) and the caption's History button is Back to files (issue 112)");
        }
        CaptureNetwork("thermals-cooling");
        performance.ThermalsTabForVerification(0);
        HistoryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        check(performance.Selected < 0 && performance.IsVisible && !performance.Analysis.IsVisible && PaneArea.IsVisible && HistoryShown(),
            "Issue 112 the caption's Back to files leaves Thermals for the files, keeps the performance cards and is History again");
    }
}
#endif
