#if DEBUG
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    async Task VerifyCoolerLaptopFans(string root, string coolerLog, ThermalsHost host, CoolingView cooling, CoolingView coolerSettings, Action<bool, string> check)
    {
        // THERM-24: the laptop's own fans follow the cooler, in proportion to each top speed, only in Custom mode.
        string fake = LaptopFake(root);
        JsonElement Laptop() { try { return JsonDocument.Parse(SharedText(fake)).RootElement.Clone(); } catch (Exception e) when (e is IOException or JsonException) { return default; } }
        int[] Table() => Laptop() is { ValueKind: JsonValueKind.Object } l ? l.GetProperty("table").EnumerateArray().Select(x => x.GetInt32()).ToArray() : [];
        int Writes() => Laptop() is { ValueKind: JsonValueKind.Object } l ? l.GetProperty("writes").GetInt32() : -1;
        async Task Put(int mode, int[] table, int[] cpuPoints = null, int[] gpuPoints = null)
        {
            int writes = Writes();
            for (int i = 0; i < 20; i++)
            {
                try { File.WriteAllText(fake, LaptopState(mode, table, writes, cpuPoints, gpuPoints)); return; }
                catch (IOException) { await Task.Delay(50); }
            }
        }
        bool Is(int[] want) => Table().SequenceEqual(want);
        int[] Flat(int level) => [.. Enumerable.Repeat(level, 8), Math.Max(3, level), Math.Max(5, level)];
        await RefreshCoolingForVerification(); await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        var option = coolerSettings.LaptopFollowForVerification;
        var before = await CoolerStatusNow();
        check(option.Visibility == Visibility.Visible && option.IsChecked == false && before?.Laptop is { Supported: true, State: "off" } && Writes() == 0,
            "THERM-24 Settings, Thermals, Cooler offers Laptop fans follow the cooler, off by default, and nothing is written to the laptop's fans: " + before?.Laptop?.State);
        // 2,600 of the cooler's 4,000 RPM top gear = 65%: 3,315 of 5,100 RPM, nearest to level 7 (3,200).
        await CoolerClient.SetAsync(new { laptop_follow = true }, CancellationToken.None);
        CoolerInfo now = null;
        bool six = await CoolerUntil(async () => Is(Flat(7)) && (now = await CoolerStatusNow())?.Laptop is { State: "following", Level: 7 });
        string frame = SharedLines(fake + ".log").LastOrDefault();
        check(six && frame == "01000A000000" + string.Concat(Enumerable.Repeat("0700", 10)) + new string('0', 2 * 38),
            "THERM-24 on, the cooler at 2,600 of its 4,000 RPM top (65%) sets the laptop fans to level 7 (the nearest to 65% of 5,100 RPM), as the 64-byte firmware table with its length field 10: " + string.Join(",", Table()) + " " + frame);
        // The owner's example: 80% of the cooler's top gives 80% of the laptop fans' top (4,080 of 5,100: nearest level 9, 4,400 RPM).
        await CoolerClient.SetAsync(new { mode = "fixed", rpm = 3200 }, CancellationToken.None);
        check(await CoolerUntil(() => Task.FromResult(Is(Flat(9)))), "THERM-24 the cooler at 3,200 RPM (80% of 4,000) puts the laptop fans at level 9 (4,400 RPM, the nearest to 80% of 5,100): " + string.Join(",", Table()));
        // The owner's case: the cooler at 90% (4,590 of 5,100) stays on level 9 (4,400), not the top level (5,100);
        // at 97% (4,947) the top level is the nearest.
        await CoolerClient.SetAsync(new { rpm = 3600 }, CancellationToken.None);
        check(await CoolerUntil(async () => (await CoolerStatusNow()) is { CommandedRpm: 3600, Laptop: { State: "following", Level: 9 } }) && Is(Flat(9)),
            "THERM-24 the cooler at 3,600 RPM (90%) keeps the laptop fans at level 9 (4,400 RPM), not full speed: " + string.Join(",", Table()));
        await CoolerClient.SetAsync(new { rpm = 3880 }, CancellationToken.None);
        check(await CoolerUntil(() => Task.FromResult(Is(Flat(10)))), "THERM-24 the cooler at 3,880 RPM (97%) puts the laptop fans at level 10 (5,100 RPM): " + string.Join(",", Table()));
        // S207: the top is the ceiling the cooler reports on its power (THRM's reading of the status): on the strong ceiling
        // (no PD charger) 3,300 RPM, so 2,600 RPM is 79% (4,018 of 5,100: level 9), and the readout says 79%.
        File.WriteAllText(coolerLog + ".ceiling", "4");
        await CoolerClient.SetAsync(new { rpm = 2600 }, CancellationToken.None);
        CoolerInfo strong = null;
        bool ceiling = await CoolerUntil(async () => Is(Flat(9)) && (strong = await CoolerStatusNow()) is { TopRpm: 3300, CommandedRpm: 2600 });
        bool percent = await CoolerUntil(() => Task.FromResult(host.Cooler is { FromPathweft: true, Rpm: 2600, Percent: 79 }));
        await RefreshCoolingForVerification();
        check(ceiling && percent && cooling.ChipsForVerification.Contains($"Top {3300:N0} RPM"),
            "THERM-24 on the cooler's strong ceiling its top is 3,300 RPM: 2,600 RPM is 79%, the laptop fans take level 9, the readout says 79% and the Cooling tab says Top 3,300 RPM: "
            + string.Join(",", Table()) + " top " + strong?.TopRpm + " readout " + host.Cooler?.Percent + "% " + string.Join(", ", cooling.ChipsForVerification));
        File.Delete(coolerLog + ".ceiling");
        await CoolerClient.SetAsync(new { rpm = 2650 }, CancellationToken.None);
        check(await CoolerUntil(async () => Is(Flat(7)) && (await CoolerStatusNow()) is { TopRpm: 4000 }, 20000),
            "THERM-24 back on the overclock ceiling the top is 4,000 RPM again and 2,650 RPM (66%) gives level 7: " + string.Join(",", Table()));
        // Slowing down waits a few seconds; the firmware's minimum stays at the hot end.
        await CoolerClient.SetAsync(new { rpm = 800 }, CancellationToken.None);
        check(await CoolerUntil(() => Task.FromResult(Is(Flat(1))), 20000) && Is([1, 1, 1, 1, 1, 1, 1, 1, 3, 5]),
            "THERM-24 the cooler at 800 RPM brings the laptop fans to level 1, keeping the firmware's minimum of 3 and 5 at the two hottest points: " + string.Join(",", Table()));
        // THERM-25: the cooler disconnects: the laptop's own table comes back at once and the Cooling tab says so; when the
        // cooler returns the laptop fans follow it again.
        File.WriteAllText(coolerLog + ".unplugged", "");
        CoolerInfo lost = null;
        bool restored = await CoolerUntil(async () => Is([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]) && (lost = await CoolerStatusNow())?.Laptop is { State: "cooler_lost" }, 30000);
        await RefreshCoolingForVerification();
        check(restored && lost.State != "connected" && coolerSettings.ChipsForVerification.Contains("Laptop fans on their own curve") && !cooling.ChipsForVerification.Any(c => c.StartsWith("Laptop fans")),
            "THERM-25, THERM-34 when the cooler disconnects the laptop's own fan table comes back (not the lowest level) and Settings, Thermals, Cooler (not the tab) says the laptop fans are on their own curve: "
            + string.Join(",", Table()) + " " + lost?.State + " " + string.Join(", ", coolerSettings.ChipsForVerification));
        File.Delete(coolerLog + ".unplugged");
        check(await CoolerUntil(async () => Is(Flat(1)) && (await CoolerStatusNow()) is { State: "connected", Laptop.State: "following" }, 45000),
            "THERM-25 when the cooler comes back the laptop fans follow it again: " + string.Join(",", Table()));
        // Outside Custom mode nothing is written; the table returns when Custom does.
        await Put(2, Table());
        bool waits = await CoolerUntil(async () => (await CoolerStatusNow())?.Laptop is { State: "needs_custom", PowerMode: 2 });
        await RefreshCoolingForVerification();
        int writesOutside = Writes();
        await Task.Delay(1500);
        check(waits && Writes() == writesOutside && coolerSettings.ChipsForVerification.Contains("Laptop fans need Custom mode"),
            "THERM-24 in Balance mode Pathweft writes nothing and Settings, Thermals, Cooler says the laptop fans need Custom mode: " + string.Join(", ", coolerSettings.ChipsForVerification));
        await Put(255, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
        check(await CoolerUntil(() => Task.FromResult(Is(Flat(1)))), "THERM-24 back in Custom mode (Lenovo's preset written meanwhile) Pathweft writes its table again: " + string.Join(",", Table()));
        // Another program rewrites the table while Custom stays on: Pathweft puts its own back.
        await Put(255, [2, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
        check(await CoolerUntil(() => Task.FromResult(Is(Flat(1))), 20000), "THERM-24 when another program rewrites the fan table Pathweft applies its own again within seconds: " + string.Join(",", Table()));
        // Off: the table found before following started comes back.
        await CoolerClient.SetAsync(new { laptop_follow = false }, CancellationToken.None);
        check(await CoolerUntil(() => Task.FromResult(Is([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]))) && (await CoolerStatusNow())?.Laptop is { State: "off" },
            "THERM-24 turning the option off writes back the laptop's earlier fan table: " + string.Join(",", Table()));
        await CoolerClient.SetAsync(new { mode = "curve" }, CancellationToken.None);
        await CoolerUntil(async () => (await CoolerStatusNow()) is { CommandedRpm: 2600 });
        // S207 (the owner's GPU at 56 °C with its fan at full speed): on the curve each laptop fan follows its own chip. Fan 1's
        // points (its CPU sensor) rise from 30 to 100 °C, fan 2's (a cool GPU) stay at 30 °C. At each point the level nearest
        // to the curve's speed there as a share of 4,000 RPM on 5,100: 30 °C 1,700 RPM level 3, 40 °C 1,825 level 4,
        // 50 °C 1,950 level 4, 60 °C 2,075 level 5, 70 °C 2,200 level 6, 80 °C 2,400 level 7, 90 °C 2,600 level 7,
        // 100 °C 3,000 level 8; the GPU fan's 30 °C asks only level 3.
        await Put(255, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10], [30, 40, 50, 60, 70, 80, 90, 90, 100, 100], [30, 30, 30, 30, 30, 30, 30, 30, 30, 30]);
        await CoolerClient.SetAsync(new { laptop_follow = true }, CancellationToken.None);
        CoolerInfo chipInfo = null;
        bool byChip = await CoolerUntil(async () => Is([3, 4, 4, 5, 6, 7, 7, 7, 8, 8]) && (chipInfo = await CoolerStatusNow())?.Laptop is { State: "following", PerChip: true });
        await RefreshCoolingForVerification();
        check(byChip && coolerSettings.ChipsForVerification.Contains("Laptop fans by temperature, levels 3–8"),
            "THERM-24 on the curve each step of the one fan table takes the faster of the CPU's and the GPU's points: the table rises with fan 1's CPU points (3,4,4,5,6,7,7,7,8,8) while the cool GPU asks only level 3, and Settings, Thermals, Cooler says Laptop fans by temperature: "
            + string.Join(",", Table()) + " " + string.Join(", ", coolerSettings.ChipsForVerification));
        await CoolerClient.SetAsync(new { laptop_follow = false }, CancellationToken.None);
        check(await CoolerUntil(() => Task.FromResult(Is([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]))), "THERM-24 off again, the laptop's earlier fan table is back: " + string.Join(",", Table()));

        // THERM-42 (THRM's Legion Fn+Q takeover): the fake firmware's power mode changes; with the takeover on, the mode's
        // gear is chosen (automatic control off); off, a mode change leaves the cooler alone. Only the stand-in firmware.
        var fnqStart = await CoolerStatusNow();
        string gearBefore = fnqStart?.Config?.Gear ?? "standard";
        var levelsBefore = fnqStart?.Config?.GearLevels.ToDictionary(p => p.Key, p => p.Value) ?? [];
        await Put(2, Table());
        await RefreshCoolingForVerification(); await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        check(coolerSettings.FnQForVerification.Visibility == Visibility.Visible && coolerSettings.FnQForVerification.IsChecked == false
            && fnqStart?.Raw.GetProperty("fnq").GetProperty("running").GetBoolean() == false,
            "THERM-42 a Lenovo laptop with the power mode interface offers Fn+Q picks the cooler gear, off by default, and the mode isn't read: " + fnqStart?.Raw.GetProperty("fnq"));
        await CoolerClient.SetAsync(new { fnq = new { enabled = true, take_over = true } }, CancellationToken.None);
        bool reading = await CoolerUntil(async () => (await CoolerStatusNow())?.FnQMode == "Balance");
        await Put(1, Table());
        CoolerInfo fnqQuiet = null;
        bool toQuiet = await CoolerUntil(async () => (fnqQuiet = await CoolerStatusNow()) is { Config: { Mode: "gear", Gear: "quiet" } }, 15000);
        await CoolerClient.SetAsync(new { fnq = new { mapping = new Dictionary<string, object> { ["Performance"] = new { gear = "extreme", level = "high" } } } }, CancellationToken.None);
        await Put(3, Table());
        CoolerInfo performance = null;
        bool toExtreme = await CoolerUntil(async () => (performance = await CoolerStatusNow()) is { Config: { Mode: "gear", Gear: "extreme" } c } && c.GearLevels.GetValueOrDefault("extreme") == "high", 15000);
        await RefreshCoolingForVerification(); await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        check(reading && toQuiet && toExtreme && coolerSettings.FnQForVerification.IsChecked == true
            && (coolerSettings.FnQChoiceForVerification("Performance").SelectedItem as CoolingView.Choice)?.Id == "extreme/high",
            $"THERM-42 with the takeover on, Fn+Q to Quiet picks the quiet gear and, mapped to Extreme high, Performance picks it (automatic control off): {fnqQuiet?.Config?.Mode} {fnqQuiet?.Config?.Gear} / {performance?.Config?.Gear}");
        await CoolerClient.SetAsync(new { fnq = new { enabled = false, take_over = false } }, CancellationToken.None);
        await CoolerUntil(async () => (await CoolerStatusNow())?.Raw.GetProperty("fnq").GetProperty("running").GetBoolean() == false);
        await Put(1, Table());
        await Task.Delay(3000);
        check((await CoolerStatusNow())?.Config?.Gear == "extreme", "THERM-42 turned off, a power mode change leaves the cooler's gear alone");
        await CoolerClient.SetAsync(new { mode = "curve" }, CancellationToken.None);
        foreach (var (gear, level) in levelsBefore) await CoolerClient.SetAsync(new { gear, level }, CancellationToken.None);
        await CoolerClient.SetAsync(new { gear = gearBefore }, CancellationToken.None);
        await Put(255, Table());
    }
}
#endif
