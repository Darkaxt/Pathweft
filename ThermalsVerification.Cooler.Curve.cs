#if DEBUG
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Threading;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    async Task VerifyCoolerLearning(CoolingView cooling, Action<bool, string> check)
    {
        // THERM-26: learning. The fixture holds 90 °C, above the 72 °C target: once steady, the 90 °C point's offset rises
        // (THRM's step, at most 80 RPM a time); Forget learned clears it; off, the curve's own speed returns.
        await RefreshCoolingForVerification(); await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        check(cooling.LearningForVerification.IsChecked == false && !cooling.ChipsForVerification.Any(c => c.StartsWith("Learn")),
            "THERM-26 learning follows the imported setting (off) and shows no learning chip: " + string.Join(", ", cooling.ChipsForVerification));
        await CoolerClient.SetAsync(new { learning = true }, CancellationToken.None);
        CoolerInfo learnt = null;
        bool learned = await CoolerUntil(async () => (learnt = await CoolerStatusNow()) is { LearnedAt: not null, Config.Active.Offsets: { Length: 4 } lo } && lo[2] > 60, 40000);
        await RefreshCoolingForVerification(); await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        int[] learntOffsets = learnt?.Config?.Active.Offsets ?? [];
        int[][] learntPoints = learnt?.Config?.Active.Points ?? [];
        bool rising = learntOffsets.Length == learntPoints.Length
            && Enumerable.Range(1, Math.Max(0, learntPoints.Length - 1)).All(i => learntPoints[i - 1][1] + learntOffsets[i - 1] <= learntPoints[i][1] + learntOffsets[i]);
        check(learned && learntOffsets[2] - 60 is > 0 and <= 80 && rising
            && cooling.ChipsForVerification.Any(c => c.StartsWith("Learned ") && c.EndsWith(" of 4 points")) && cooling.ForgetLearnedShownForVerification,
            "THERM-26 with learning on, a steady 90 °C above the 72 °C target raises the 90 °C point's offset by at most 80 RPM, the curve stays non-decreasing, and the Cooling tab shows Learned and Forget learned: "
            + string.Join(",", learntOffsets) + " " + string.Join(", ", cooling.ChipsForVerification));
        // THERM-44: the learned adjustments as numbers, one chip per adjusted point, as the curve the tab shows.
        var shownCurve = cooling.InfoForVerification?.Config?.Active;
        string[] expectedChips = shownCurve == null ? [] : Enumerable.Range(0, Math.Min(shownCurve.Points.Length, shownCurve.Offsets.Length)).Where(i => shownCurve.Offsets[i] != 0)
            .Select(i => $"{shownCurve.Points[i][0]}°C {(shownCurve.Offsets[i] > 0 ? "+" : "−")}{Math.Abs(shownCurve.Offsets[i]).ToString("N0", CultureInfo.CurrentCulture)} RPM").ToArray();
        check(expectedChips.Length > 0 && cooling.LearnedChipsForVerification.SequenceEqual(expectedChips),
            "THERM-44 the curve's toolbar shows each learned adjustment as a number, by its temperature: " + string.Join(", ", cooling.LearnedChipsForVerification));
        await CoolerClient.SetAsync(new { reset_learning = true, learning = false }, CancellationToken.None);
        var cleared = await CoolerStatusNow();
        check(cleared?.Config is { Learning: false } clearedCfg && clearedCfg.Active.Offsets.All(x => x == 0) && await CoolerUntil(async () => (await CoolerStatusNow()) is { CommandedRpm: 2600 }, 20000),
            "THERM-26 Forget learned clears the curve's offsets and with learning off the cooler runs the curve's own 2,600 RPM again: " + string.Join(",", cleared?.Config?.Active.Offsets ?? []));
    }

    async Task VerifyCoolerSensorsAndNoise(string root, CoolingView cooling, CoolingView coolerSettings, Action<bool, string> check)
    {
        // THERM-31: the target picker, the Sensors panel, the CPU sensors' average, the GPU sensor, Read the graphics card off,
        // the CPU error and the noise profile's gain on slower learning steps.
        string temps = Path.Combine(root, "thermals-fixture.jsonl") + ".temp";
        await RefreshCoolingForVerification(); await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        string pickedTarget = cooling.TargetForVerification;
        await CoolerClient.SetAsync(new { target_temp = 70 }, CancellationToken.None);
        var retargeted = await CoolerStatusNow();
        int? activeTarget = retargeted?.Config?.Raw.GetProperty("profiles").EnumerateArray().First(p => p.GetProperty("id").GetString() == "performance").GetProperty("target_temp").GetInt32();
        await CoolerClient.SetAsync(new { target_temp = 72 }, CancellationToken.None);
        check(pickedTarget == "72" && retargeted?.Config?.TargetTemp == 70 && activeTarget == 70,
            $"THERM-31 the curve toolbar's target picker shows the curve's 72 °C, and a new target is the active curve's own: {pickedTarget} / {retargeted?.Config?.TargetTemp} / {activeTarget}");
        await coolerSettings.SensorsForVerificationAsync();
        string[] rows = coolerSettings.CpuSensorRowsForVerification, cards = coolerSettings.GpuCardsForVerification;
        var follows = await CoolerStatusNow();
        check(rows.Length == 3 && rows.Contains("cpu/Test CPU/Core #2") && cards.SequenceEqual(["auto", "nvidia:0:Test GPU"])
            && follows?.ControlSource == "Hottest of CPU package and GPU core" && cooling.ChipsForVerification.Contains("Curve follows Hottest of CPU package and GPU core"),
            $"THERM-31 the Sensors panel lists the CPU sensors and the graphics cards, and the Cooling tab says what the curve follows: {string.Join(", ", rows)} / {string.Join(", ", cards)} / {follows?.ControlSource}");
        await CoolerClient.SetAsync(new { cpu_sensors = new[] { "cpu/Test CPU/Core #1", "cpu/Test CPU/Core #2" } }, CancellationToken.None);
        CoolerInfo averaged = null;
        bool average = await CoolerUntil(async () => (averaged = await CoolerStatusNow()) is { ControlTemp: 88 }, 15000);
        check(average && averaged.ControlSource == "Hottest of CPU: average of 2 sensors and GPU core",
            $"THERM-31 two chosen CPU sensors (84 and 91 °C) are averaged and rounded to 88 °C, above the GPU's 86 °C: {averaged?.ControlTemp} / {averaged?.ControlSource}");
        await CoolerClient.SetAsync(new { gpu_sensor = "gpu/Test GPU/GPU Hot Spot" }, CancellationToken.None);
        CoolerInfo hotspot = null;
        bool byHotspot = await CoolerUntil(async () => (hotspot = await CoolerStatusNow()) is { ControlTemp: 95 }, 15000);
        check(byHotspot && hotspot.ControlSource == "Hottest of CPU: average of 2 sensors and GPU: GPU Hot Spot",
            $"THERM-31 the chosen GPU sensor (hot spot, 95 °C) replaces the GPU core temperature: {hotspot?.ControlTemp} / {hotspot?.ControlSource}");
        // Audit 1.1.240 (issue 85): a chosen CPU sensor that is gone gives the package, and the label says so.
        await CoolerClient.SetAsync(new { cpu_sensors = new[] { "cpu/Test CPU/Gone" }, gpu_sensor = "auto" }, CancellationToken.None);
        CoolerInfo gone = null;
        bool packaged = await CoolerUntil(async () => (gone = await CoolerStatusNow()) is { ControlTemp: 90, ControlSource: "Hottest of CPU package and GPU core" }, 15000);
        check(packaged, $"THERM-31 a chosen CPU sensor that no longer exists falls back to the CPU package, and the curve's source says CPU package: {gone?.ControlTemp} / {gone?.ControlSource}");
        // Audit 1.1.240 (issue 87): another temperature to follow starts smoothing and the spike filter afresh. Settled at 60 °C
        // with five-sample smoothing and the spike filter on, switching to the 95 °C hot spot gives 95 at once; with the old
        // histories kept it would be held at 60 as a spike and then climb through smoothed values in between.
        File.WriteAllText(temps, "60 50");
        bool cooled = await CoolerUntil(async () => (await CoolerStatusNow()) is { ControlTemp: 60 }, 15000);
        await CoolerClient.SetAsync(new { cpu_sensors = Array.Empty<string>(), filter_spikes = true, samples = 5 }, CancellationToken.None);
        bool settled = cooled && await CoolerUntil(async () => (await CoolerStatusNow()) is { ControlTemp: 60 }, 15000);
        await Task.Delay(4000);
        await CoolerClient.SetAsync(new { gpu_sensor = "gpu/Test GPU/GPU Hot Spot" }, CancellationToken.None);
        var seen = new List<int>();
        var switchWatch = Stopwatch.StartNew();
        while (switchWatch.ElapsedMilliseconds < 10000)
        {
            if ((await CoolerStatusNow())?.ControlTemp is int ct && (seen.Count == 0 || seen[^1] != ct)) seen.Add(ct);
            if (seen.Count > 0 && seen[^1] == 95) break;
            await Task.Delay(150);
        }
        check(settled && seen.LastOrDefault() == 95 && seen.All(v => v is 60 or 95),
            "THERM-31 switching the sensor the curve follows restarts the smoothing and spike filter: from a settled 60 °C straight to the hot spot's 95 °C: " + string.Join(",", seen));
        // Audit 1.1.240 round 2 (issues 85-87): with the settings unchanged, the automatic GPU sensor moving from the core to
        // the hot spot (as when the core sensor is gone) is named as such and also restarts the smoothing: 60 straight to 95.
        await CoolerClient.SetAsync(new { gpu_sensor = "auto" }, CancellationToken.None);
        bool resettled = await CoolerUntil(async () => (await CoolerStatusNow()) is { ControlTemp: 60, ControlSource: "Hottest of CPU package and GPU core" }, 15000);
        await Task.Delay(4000);
        File.WriteAllText(temps, "60 95 gpu/Test GPU/GPU Hot Spot");
        var autoSeen = new List<int>();
        CoolerInfo autoHot = null;
        var autoWatch = Stopwatch.StartNew();
        while (autoWatch.ElapsedMilliseconds < 10000)
        {
            autoHot = await CoolerStatusNow();
            if (autoHot?.ControlTemp is int ct && (autoSeen.Count == 0 || autoSeen[^1] != ct)) autoSeen.Add(ct);
            if (autoSeen.Count > 0 && autoSeen[^1] == 95) break;
            await Task.Delay(150);
        }
        check(resettled && autoSeen.LastOrDefault() == 95 && autoSeen.All(v => v is 60 or 95) && autoHot?.ControlSource == "Hottest of CPU package and GPU: GPU Hot Spot",
            "THERM-31 when the automatic GPU sensor becomes the hot spot the curve's source names it and the smoothing restarts, 60 straight to 95: "
            + string.Join(",", autoSeen) + " / " + autoHot?.ControlSource);
        File.WriteAllText(temps, "60 50");
        await CoolerClient.SetAsync(new { filter_spikes = false, samples = 1 }, CancellationToken.None);
        // Audit 1.1.240 (issue 85): the GPU source with Read the graphics card off follows the CPU at once, even while the
        // last reading still holds a GPU value, and a missing CPU temperature is then named.
        File.WriteAllText(temps, "0 50");
        await CoolerClient.SetAsync(new { temp_source = "gpu" }, CancellationToken.None);
        bool byGpu = await CoolerUntil(async () => (await CoolerStatusNow()) is { ControlTemp: 50, ControlSource: "GPU core", SensorError: null }, 15000);
        await CoolerClient.SetAsync(new { read_gpu = false }, CancellationToken.None);
        var offAtOnce = await CoolerStatusNow();
        CoolerInfo offMissing = null;
        bool named = await CoolerUntil(async () => (offMissing = await CoolerStatusNow()) is { SensorError: "The CPU temperature cannot be read" }, 15000);
        check(byGpu && offAtOnce?.ControlSource == "CPU package" && named,
            $"THERM-31 with the GPU source, turning Read the graphics card off follows the CPU package at once and names the missing CPU temperature: {byGpu} / {offAtOnce?.ControlSource} / {offMissing?.SensorError}");
        await CoolerClient.SetAsync(new { temp_source = "max", read_gpu = true }, CancellationToken.None);
        File.Delete(temps);
        await CoolerUntil(async () => (await CoolerStatusNow()) is { ControlTemp: 90 }, 15000);
        await CoolerClient.SetAsync(new { cpu_sensors = Array.Empty<string>(), gpu_sensor = "auto" }, CancellationToken.None);
        File.WriteAllText(temps, "0 50");
        CoolerInfo noCpu = null;
        bool cpuMissing = await CoolerUntil(async () => (noCpu = await CoolerStatusNow()) is { SensorError: "The CPU temperature cannot be read", ControlTemp: 50 }, 15000);
        await RefreshCoolingForVerification();
        check(cpuMissing && noCpu.ControlSource == "GPU core" && cooling.ChipsForVerification.Contains("The CPU temperature cannot be read"),
            $"THERM-31 a reading without a CPU temperature is named on the Cooling tab, and the curve follows and names the GPU: {noCpu?.SensorError} / {noCpu?.ControlTemp} / {noCpu?.ControlSource}");
        File.Delete(temps);
        await CoolerClient.SetAsync(new { read_gpu = false }, CancellationToken.None);
        CoolerInfo cpuOnly = null;
        bool unread = await CoolerUntil(async () => (cpuOnly = await CoolerStatusNow()) is { ControlTemp: 90, ControlSource: "CPU package" } c && c.Sensors is { Gpu.Length: 0, SelectedGpu: null }, 15000);
        await CoolerClient.SetAsync(new { read_gpu = true }, CancellationToken.None);
        check(unread, $"THERM-31 with Read the graphics card off no GPU values are read and the curve follows the CPU package: {cpuOnly?.ControlTemp} / {cpuOnly?.ControlSource} / {cpuOnly?.Sensors?.Gpu.Length}");
        await CoolerUntil(async () => (await CoolerStatusNow()) is { CommandedRpm: 2600 }, 20000);

        // The noise profile: at 60 °C, 7 °C below the 72 °C target's band, the first slower step on a two-point curve is
        // THRM's 0.05 × 7 / 0.008 = 43.75 RPM times the profile's gain where the fan runs (2,250 RPM: local slope 11 dB per
        // 1,500 RPM over the average 12 dB per 2,500 RPM = 1.53), so 67 RPM instead of 44.
        var created = await CoolerClient.CurveAsync(new { name = "Noise test", points = new[] { new[] { 30, 1500 }, new[] { 90, 3000 } }, activate = true }, CancellationToken.None);
        File.WriteAllText(temps, "60 50");
        // The thermal response filter falls from the earlier hot readings with a 14 s time constant; learning starts once the
        // fan has settled at the curve's speed, so the check measures the first noise-weighted step, not the filter's start.
        CoolerInfo settledAt = null;
        bool noiseSettled = await CoolerUntil(async () => (settledAt = await CoolerStatusNow()) is { ControlTemp: 60, CommandedRpm: int rpm } && Math.Abs(rpm - 2250) <= 49, 120000);
        check(noiseSettled, $"THERM-31 the fan settles at the noise test curve's 2,250 RPM before learning starts: {settledAt?.ControlTemp} / {settledAt?.CommandedRpm}");
        await CoolerClient.SetAsync(new { learning = true }, CancellationToken.None);
        CoolerInfo quieter = null;
        bool stepped = await CoolerUntil(async () => (quieter = await CoolerStatusNow())?.Config?.Active is { Offsets: { Length: 2 } o } && o[1] != 0, 60000);
        int[] noiseOffsets = quieter?.Config?.Active.Offsets ?? [];
        check(stepped && noiseOffsets[1] == -67,
            "THERM-31 the imported noise profile makes the first slower learning step 67 RPM where slowing saves more noise than on average (44 RPM without it): " + string.Join(",", noiseOffsets));
        await CoolerClient.SetAsync(new { learning = false, reset_learning = true }, CancellationToken.None);
        File.Delete(temps);
        if (created?.Profile is string noiseCurve) await CoolerClient.CurveAsync(new { profile = noiseCurve, delete = true }, CancellationToken.None);
        await CoolerClient.SetAsync(new { profile = "performance" }, CancellationToken.None);
        await CoolerUntil(async () => (await CoolerStatusNow()) is { CommandedRpm: 2600 }, 20000);
    }
}
#endif
