#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileExplorer.Thermals;

namespace FileExplorer;

// LN-01..LN-11 (docs/LENOVO.md) in the thermals scenario. Every service instance here runs on the recorded fake firmware
// (--laptop-host-fake): the checks read its state file and its log of WMI calls, driver codes and keyboard reports.
public partial class MainWindow
{
    static string LaptopHostFake(string root) => Path.Combine(root, "laptop-host.json");

    /// A laptop with everything: the current firmware interface, battery, both cards, lights and a per-key keyboard.
    static JsonObject LaptopFixture()
    {
        JsonObject Range(long id, int normal, int min, int max, int step) => new() { ["IDs"] = id, ["DefaultValue"] = normal, ["MinValue"] = min, ["MaxValue"] = max, ["Step"] = step };
        var lists = new JsonArray();
        foreach (var (id, values) in new (long, int[])[] { (0x0107FF00, [20, 28, 56, 96]), (0x0201FF00, [0, 10, 20]), (0x0202FF00, [60, 70, 80, 90]) })
            foreach (int v in values) lists.Add(new JsonObject { ["IDs"] = id, ["Value"] = v });
        var supported = new JsonArray();
        foreach (long id in new long[] { 0x00030000, 0x00070000, 0x00100000, 0x001A0000, 0x03010001, 0x03010002, 0x04020000, 0x06040000 }) supported.Add(new JsonObject { ["IDs"] = id });
        return new JsonObject
        {
            ["machine"] = new JsonObject { ["type"] = "TEST", ["model"] = "Legion Test 16ABC8", ["bios"] = "ZZCN10WW" },
            ["power"] = new JsonObject { ["ac"] = true, ["saver"] = false, ["battery"] = true },
            ["tools"] = new JsonArray(), ["discrete"] = false,
            ["energy"] = new JsonObject { ["charge"] = 0, ["night"] = 0x01, ["settings"] = 0 },
            ["lights"] = new JsonObject { ["length"] = 960, ["brightness"] = 5, ["profile"] = 2, ["logo"] = 1 },
            ["wmi"] = new JsonObject
            {
                ["IsSupportSmartFan"] = 7, ["GetSmartFanMode"] = 2, ["IsACFitForOC"] = 1, ["GetPowerChargeMode"] = 1,
                ["IsSupportDisableWinKey"] = 1, ["GetWinKeyStatus"] = 0, ["IsSupportDisableTP"] = 1, ["GetTPStatus"] = 0,
                ["IsSupportGSync"] = 1, ["GetGSyncStatus"] = 0, ["IsSupportIGPUMode"] = 1, ["GetIGPUModeStatus"] = 0, ["GetDGPUHWId"] = @"PCI\VEN_10DE&DEV_0001",
                ["feature.00070000"] = 0x10007, ["feature.00090000"] = 4, ["feature.00030000"] = 0, ["feature.00100000"] = 0, ["feature.001A0000"] = 1,
                ["feature.03010001"] = 0, ["feature.03010002"] = 1, ["feature.04020000"] = 0,
                ["feature.01020000"] = 60, ["feature.01010000"] = 100, ["feature.01070000"] = 28, ["feature.01040000"] = 95, ["feature.02010000"] = 10, ["feature.02020000"] = 70, ["feature.02030000"] = 85,
                ["light.3"] = new JsonArray(1, 0), ["light.4"] = new JsonArray(0, 2), ["light.5"] = new JsonArray(0, 0),
            },
            ["rows"] = new JsonObject
            {
                ["LENOVO_CAPABILITY_DATA_00"] = supported,
                ["LENOVO_CAPABILITY_DATA_01"] = new JsonArray(Range(0x0102FF00, 60, 30, 140, 1), Range(0x0101FF00, 110, 50, 190, 5), Range(0x0107FF00, 56, 0, 0, 0), Range(0x0104FF00, 95, 80, 100, 1), Range(0x0201FF00, 10, 0, 0, 0), Range(0x0202FF00, 70, 0, 0, 0), Range(0x0203FF00, 85, 75, 87, 1)),
                ["LENOVO_DISCRETE_DATA"] = lists,
                ["LENOVO_LIGHTING_DATA"] = new JsonArray(Light(3, 1, 0), Light(4, 1, 1), Light(5, 1, 0)),
            },
        };
        static JsonObject Light(int id, int control, int type) => new() { ["Lighting_ID"] = id, ["Control_Interface"] = control, ["Lighting_Type"] = type };
    }

    /// One service instance of its own on a fake laptop.
    sealed class LaptopTrial : IDisposable
    {
        readonly Process service;
        internal string File { get; }
        internal string Data { get; }
        internal NetworkClient Pipe { get; }

        internal LaptopTrial(string root, string exe, string name, JsonObject state, Action<string> seed = null)
        {
            string folder = Path.Combine(root, "laptop-" + name), pipe = "Pathweft.Verify.Laptop." + Guid.NewGuid().ToString("N");
            Data = Path.Combine(folder, "data"); File = Path.Combine(folder, "host.json");
            Directory.CreateDirectory(Data);
            string readings = Path.Combine(folder, "readings.jsonl"), fans = Path.Combine(folder, "fans.json");
            System.IO.File.WriteAllText(readings, "{\"cpu_temp\":50,\"fans\":[]}\n");
            System.IO.File.WriteAllText(fans, LaptopState(255, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10], cpuPoints: [40, 45, 50, 55, 60, 65, 70, 75, 80, 90], gpuPoints: [35, 40, 45, 50, 55, 60, 65, 70, 75, 85]));
            if (state != null) System.IO.File.WriteAllText(File, state.ToJsonString());
            seed?.Invoke(Data);
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string a in new[] { "run", "--console", "--pipe", pipe, "--data", Data, "--fixture", readings, "--laptop-fake", fans }) start.ArgumentList.Add(a);
            if (state != null) { start.ArgumentList.Add("--laptop-host-fake"); start.ArgumentList.Add(File); }
            service = Process.Start(start)!;
            service.OutputDataReceived += (_, _) => { }; service.ErrorDataReceived += (_, _) => { };
            service.BeginOutputReadLine(); service.BeginErrorReadLine();
            Pipe = new NetworkClient(pipe, "hardware service");
        }

        internal string[] Log => System.IO.File.Exists(File + ".log") ? SharedLines(File + ".log") : [];
        internal JsonObject State() { for (int i = 0; ; i++) try { return (JsonObject)JsonNode.Parse(System.IO.File.ReadAllText(File)); } catch (Exception ex) when (ex is IOException or JsonException && i < 40) { Thread.Sleep(20); } }
        internal async Task Change(Action<JsonObject> change) { var s = State(); change(s); await WriteFixture(File, s.ToJsonString()); }

        internal async Task<JsonElement> Ask(string op, object fields = null)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            for (int i = 0; ; i++)
            {
                if (await Pipe.RequestAsync(op, fields, limit.Token) is { } answer) return answer;
                await Task.Delay(300, limit.Token); // the service is still starting; an absent pipe is asked again after its pause
            }
        }
        internal async Task<LaptopInfo> Status() => LaptopInfo.Parse(await Ask("laptop_status", new { fresh = true }));
        internal async Task<LaptopAnswer> Set(object fields) => LaptopAnswer.Parse(await Ask("laptop_set", fields));
        internal async Task<LaptopAnswer> Preset(object fields) => LaptopAnswer.Parse(await Ask("laptop_preset", fields));

        public void Dispose()
        {
            Pipe.Dispose();
            try { service.StandardInput.Close(); if (!service.WaitForExit(15000)) service.Kill(true); } catch (InvalidOperationException) { }
            service.Dispose();
        }
    }

    async Task VerifyLaptopAsync(string root, string exe, Action<bool, string> check)
    {
        var absent = NetworkClient.AbsentFor;
        NetworkClient.AbsentFor = TimeSpan.FromMilliseconds(200);
        try
        {
            await VerifyLaptopAbsent(root, exe, check);
            await VerifyLaptopModes(root, exe, check);
            await VerifyLaptopBattery(root, exe, check);
            await VerifyLaptopSwitches(root, exe, check);
            await VerifyLaptopPresets(root, exe, check);
            await VerifyLaptopAutomatic(root, exe, check);
            await VerifyLaptopS231(root, exe, check);
            await VerifyModes238PipeAsync(root, exe, check);
            await VerifyLaptopOlder(root, exe, check);
            await VerifyLaptopKeyboards(root, exe, check);
            await VerifyLaptopFollow(root, check);
            await VerifyLaptopView(root, check);
            await VerifyLaptopTiles(check);
            await VerifyMove238Async(root, check);
        }
        finally { NetworkClient.AbsentFor = absent; }
    }

    /// LN-23: the battery block of Lenovo's driver, through the service: number 1 is empty and left out.
    static async Task VerifyLaptopBattery(string root, string exe, Action<bool, string> check)
    {
        var state = LaptopFixture();
        state["energy"]["battery"] = new JsonArray(new JsonObject { ["temperature_c"] = 31.5, ["manufactured"] = "2024-03-15", ["first_used"] = "2024-06-01" }, new JsonObject());
        using var t = new LaptopTrial(root, exe, "battery", state);
        var blocks = FileExplorer.Battery.BatteryReader.ParseLenovoBlocks(await t.Ask("laptop_battery"));
        check(blocks is [{ TemperatureC: 31.5, Manufactured: "2024-03-15", FirstUsed: "2024-06-01" }], "LN-23 the service reads the battery's temperature and dates from Lenovo's driver and leaves an empty one out");
    }

    static async Task VerifyLaptopAbsent(string root, string exe, Action<bool, string> check)
    {
        using (var none = new LaptopTrial(root, exe, "none", null))
        {
            var info = await none.Status();
            bool refused = false;
            try { await none.Set(new { mode = "quiet" }); } catch (InvalidOperationException) { refused = true; }
            check(!info.Supported && info.Error == null && refused, "LN-01 a console instance without the fake reports no laptop and takes no change");
        }
        var other = LaptopFixture();
        other["wmi"] = new JsonObject();
        using var pc = new LaptopTrial(root, exe, "other-pc", other);
        var absent = await pc.Status();
        var answer = await pc.Set(new { mode = "quiet" });
        check(!absent.Supported && absent.Error == null && answer.Outcome == "refused" && pc.Log.Length == 0, "LN-01 a PC without the gaming interface has no laptop controls, and nothing is written");
    }

    static async Task VerifyLaptopModes(string root, string exe, Action<bool, string> check)
    {
        var state = LaptopFixture();
        state["machine"]["bios"] = "J2CN10WW"; state["wmi"]["GetSmartFanMode"] = 1;
        using (var t = new LaptopTrial(root, exe, "modes", state))
        {
            var info = await t.Status();
            check(info.Supported && info.Modes.SequenceEqual(["quiet", "balance", "performance", "custom"]) && info.Mode == "quiet" && info.Source == "adapter" && t.Log.Length == 0,
                "LN-01, LN-11 reading the laptop lists its modes and state and writes nothing: " + string.Join(",", info.Modes) + " " + t.Log.Length);
            var done = await t.Set(new { mode = "performance" });
            check(done.Outcome == "applied" && done.Info.Mode == "performance" && t.Log.SequenceEqual(["LENOVO_GAMEZONE_DATA.SetSmartFanMode Data=2", "LENOVO_GAMEZONE_DATA.SetSmartFanMode Data=3"]),
                "LN-02 Quiet to Performance goes through Balance on the firmware that needs it, and the mode is read back: " + string.Join("; ", t.Log));
            await t.Set(new { mode = "quiet" });
            await t.Change(s => s["power"]["ac"] = false);
            int before = t.Log.Length;
            var refused = await t.Set(new { mode = "custom" });
            bool untouched = refused.Outcome == "refused" && refused.Message.Contains("power adapter") && t.Log.Length == before;
            await t.Set(new { allow_on_battery = true });
            var allowed = await t.Set(new { mode = "custom" });
            check(untouched && allowed.Outcome == "applied" && allowed.Info is { Mode: "custom", Source: "battery" }, "LN-02 Custom is refused on battery with the reason, and works with Allow on battery: " + refused.Message);
            await t.Change(s => s["wmi"]["GetSmartFanMode"] = 2);
            check((await t.Status()).Mode == "balance", "LN-02 a mode changed with Fn+Q is shown at the next read");
        }
        state = LaptopFixture();
        state["machine"]["bios"] = "K1CN10WW"; state["wmi"]["GetSmartFanMode"] = 255;
        using var k = new LaptopTrial(root, exe, "modes-custom", state);
        await k.Set(new { mode = "balance" });
        check(k.Log.SequenceEqual(["LENOVO_GAMEZONE_DATA.SetSmartFanMode Data=1", "LENOVO_GAMEZONE_DATA.SetSmartFanMode Data=2"]), "LN-02 leaving Custom goes through another mode on the firmware that needs it: " + string.Join("; ", k.Log));
    }

    static async Task VerifyLaptopSwitches(string root, string exe, Action<bool, string> check)
    {
        using var t = new LaptopTrial(root, exe, "switches", LaptopFixture());
        var info = await t.Status();
        string[] expected = ["charging", "night_charging", "usb_power", "instant_boot", "flip_to_start", "fn_lock", "win_key_lock", "touchpad_lock", "overdrive", "graphics", "fnq_custom", "logo_light", "port_lights", "power_light"];
        check(info.Features.Select(f => f.Id).Order().SequenceEqual(expected.Order()) && info.Features.All(f => f.State != null), "LN-05 the laptop's switches are found: " + string.Join(",", info.Features.Select(f => f.Id + "=" + f.State)));
        var wrong = new List<string>();
        foreach (var f in info.Features)
            foreach (string value in f.States.Append(f.State))
            {
                var answer = await t.Set(new { feature = f.Id, value });
                if (answer.Outcome != "applied" || answer.Info.Feature(f.Id).State != value) wrong.Add($"{f.Id}={value}: {answer.Outcome} {answer.Message} {answer.Info?.Feature(f.Id)?.State}");
            }
        check(wrong.Count == 0, "LN-05 every switch takes each of its states and reads it back: " + string.Join("; ", wrong));
        async Task<string> Sent(string feature, string value)
        {
            int mark = t.Log.Length;
            await t.Set(new { feature, value });
            return string.Join("; ", t.Log[mark..].Where(l => l.StartsWith("energy", StringComparison.Ordinal))); // the graphics mode's follow-up comes on its own time
        }
        await t.Set(new { feature = "charging", value = "normal" }); await t.Set(new { feature = "usb_power", value = "off" });
        string conservation = await Sent("charging", "conservation"), rapid = await Sent("charging", "rapid"), usb = await Sent("usb_power", "always"), lockOn = await Sent("fn_lock", "on");
        check(conservation == "energy 831020F8 8; energy 831020F8 3" && rapid == "energy 831020F8 5; energy 831020F8 7" && usb == "energy 831020E8 A; energy 831020E8 13" && lockOn == "energy 831020E8 E",
            $"LN-05 the energy driver gets the toolkit's codes: {conservation} | {rapid} | {usb} | {lockOn}");
        string again = await Sent("fn_lock", "on");
        check(again == "", "LN-05 a switch already set like that is not written again");
        var discrete = await t.Set(new { feature = "graphics", value = "discrete" });
        bool pending = discrete.NeedsRestart && discrete.Info.Feature("graphics").Restart;
        var back = await t.Set(new { feature = "graphics", value = "hybrid" });
        check(pending && !back.Info.Feature("graphics").Restart, "LN-05 the discrete graphics mode asks for a restart; going back before it clears that");
        int notify = t.Log.Length;
        await t.Set(new { feature = "graphics", value = "integrated" });
        bool told = await UntilTrue(() => Task.FromResult(t.Log[notify..].Any(l => l == "LENOVO_GAMEZONE_DATA.NotifyDGPUStatus Status=0")), 4000);
        check(told && t.Log[notify..].Contains("LENOVO_GAMEZONE_DATA.SetIGPUModeStatus mode=1"), "LN-05 Integrated only switches the card off and tells the firmware once it is gone");
        var bad = await t.Set(new { feature = "graphics", value = "turbo" });
        var unknown = await t.Set(new { feature = "warp", value = "on" });
        check(bad.Outcome == "refused" && unknown.Outcome == "refused", "LN-05 an unknown switch or state is refused: " + bad.Message);
        // A firmware call that hangs: the other operations keep answering, and the laptop's own come back afterwards.
        await t.Change(s => s["hang_ms"] = 6500);
        using var second = new NetworkClient(t.Pipe.PipeName, "hardware service");
        var slow = Task.Run(async () => { try { await t.Set(new { feature = "overdrive", value = "off" }); return "answered"; } catch (InvalidOperationException ex) { return ex.Message; } });
        await Task.Delay(500);
        var clock = Stopwatch.StartNew();
        bool healthy = await second.RequestAsync("health", null, CancellationToken.None) != null;
        long took = clock.ElapsedMilliseconds;
        string outcome = await slow;
        await t.Change(s => s.Remove("hang_ms"));
        bool recovered = await UntilTrue(async () => { try { return (await t.Status()).Feature("overdrive")?.State != null; } catch (InvalidOperationException) { return false; } }, 30000);
        check(healthy && took < 2000 && recovered, $"LN-11 a firmware call that hangs leaves the other operations answering ({took} ms) and the laptop's recover: {outcome}");
        string log = string.Join("\n", SharedLines(Path.Combine(t.Data, "service.log")));
        check(log.Contains("Laptop: charging set to conservation") && !log.Contains("Legion Test") && !log.Contains("ZZCN"), "LN-10, LN-11 each change is in the service log by name, without the laptop's model or firmware");
    }

    static async Task VerifyLaptopPresets(string root, string exe, Action<bool, string> check)
    {
        var state = LaptopFixture();
        state["wmi"]["GetSmartFanMode"] = 255;
        using var t = new LaptopTrial(root, exe, "presets", state);
        var info = await t.Status();
        check(info.PresetsSupported && info.Limits.Select(l => l.Id).SequenceEqual(["cpu_long", "cpu_short", "cpu_tau", "cpu_temp", "gpu_boost", "gpu_tgp", "gpu_temp"]) && info.Limits.First(l => l.Id == "gpu_tgp").Steps.SequenceEqual([60, 70, 80, 90])
            && info.Limits.First(l => l.Id == "cpu_long") is { Value: 60, Min: 30, Max: 140, Default: 60 } && info.Fans.Length == 2 && info.FanTable != null && info.Config.Presets.Length == 0,
            "LN-03 the limits the firmware lists are offered with its ranges and steps: " + string.Join(",", info.Limits.Select(l => l.Id)));
        int mark = t.Log.Length;
        var saved = await t.Preset(new { action = "save", preset = new { name = "Test", values = new Dictionary<string, int> { ["cpu_long"] = 999, ["cpu_short"] = 113, ["gpu_tgp"] = 84, ["warp"] = 5 }, fan_table = new[] { 2, 2, 3, 4, 5, 6, 7, 8, 9, 10 }, full_speed = false } });
        var p = saved.Info?.Config.ActivePreset;
        check(saved.Outcome == "saved" && p is { Name: "Test" } && p.Values["cpu_long"] == 140 && p.Values["cpu_short"] == 115 && p.Values["gpu_tgp"] == 80 && !p.Values.ContainsKey("warp") && t.Log.Length == mark,
            "LN-03 a saved preset keeps within the firmware's ranges and steps, and saving writes nothing to the laptop: " + JsonSerializer.Serialize(p?.Values));
        var applied = await t.Preset(new { action = "apply", id = p.Id });
        string[] sent = t.Log[mark..];
        check(applied.Outcome == "applied" && applied.Info.PresetState == "applied"
            && sent.Contains($"LENOVO_OTHER_METHOD.SetFeatureValue IDs={0x01020000} value=140") && sent.Contains($"LENOVO_OTHER_METHOD.SetFeatureValue IDs={0x02020000} value=80") && sent.Contains($"LENOVO_OTHER_METHOD.SetFeatureValue IDs={0x01070000} value=56")
            && applied.Info.FanTable.SequenceEqual([2, 2, 3, 4, 5, 6, 7, 8, 9, 10]), "LN-03 applying writes each limit (the firmware's default for one the preset leaves out) and the fan table: " + string.Join("; ", sent));
        await t.Change(s => s["fail"] = new JsonArray("feature.02030000"));
        var partly = await t.Preset(new { action = "apply" });
        check(partly.Outcome == "failed" && partly.Info.PresetState == "partial" && partly.Info.PresetFailed.SequenceEqual(["gpu_temp"]), "LN-03 a limit the firmware refuses is named and the others are applied: " + string.Join(",", partly.Info.PresetFailed));
        await t.Change(s => s.Remove("fail"));
        await t.Change(s => s["tools"] = new JsonArray("Lenovo Legion Toolkit"));
        mark = t.Log.Length;
        var held = await t.Preset(new { action = "apply" });
        var hand = await t.Set(new { feature = "overdrive", value = "off" });
        check(held.Outcome == "refused" && held.Message.Contains("Lenovo Legion Toolkit") && hand.Outcome == "applied" && t.Log.Length == mark + 1, "LN-08 while the toolkit runs Apply waits and says why, and a switch set by hand still works: " + held.Message);
        await t.Change(s => { s["tools"] = new JsonArray(); s["wmi"]["GetSmartFanMode"] = 2; });
        var outside = await t.Preset(new { action = "apply" });
        check(outside.Outcome == "refused" && outside.Info.PresetState == "outside_custom", "LN-03 a preset is not written outside Custom mode: " + outside.Message);
        // The toolkit's file, with its older name for the burst time, a power above the range and fan levels below the platform's lowest.
        string toolkit = "{\"ActivePresetId\":\"b\",\"Presets\":{\"a\":{\"Name\":\"Second\",\"CPULongTermPowerLimit\":{\"Value\":45}},\"b\":{\"Name\":\"Test\",\"CPULongTermPowerLimit\":{\"Value\":65,\"Min\":0,\"Max\":500},\"CPUPL1Tau\":{\"Value\":20},"
            + "\"GPUConfigurableTGP\":{\"Value\":150},\"CPUPeakPowerLimit\":null,\"FanTable\":{\"FSS0\":0,\"FSS1\":2,\"FSS2\":3,\"FSS3\":4,\"FSS4\":5,\"FSS5\":6,\"FSS6\":7,\"FSS7\":8,\"FSS8\":9,\"FSS9\":10},\"FanFullSpeed\":true}}}";
        var imported = await t.Preset(new { action = "import", text = toolkit });
        var names = imported.Info.Config.Presets;
        check(imported.Outcome == "saved" && names.Select(x => x.Name).SequenceEqual(["Test", "Test 2", "Second"]) && names[1] is { FullSpeed: true } two && two.Values["cpu_long"] == 65 && two.Values["cpu_tau"] == 20 && !two.Values.ContainsKey("gpu_tgp")
            && two.FanTable == null && imported.Message.Contains("gpu_tgp=150") && imported.Message.Contains("fan table"), "MODE-02 the toolkit's presets are imported, the active one first; what the firmware does not allow is named and left out: " + imported.Message);
        var broken = await t.Preset(new { action = "import", text = "{" });
        await t.Preset(new { action = "choose", id = names[2].Id });
        var deleted = await t.Preset(new { action = "delete", id = names[2].Id });
        check(broken.Outcome == "refused" && deleted.Info.Config.Presets.Length == 2 && deleted.Info.Config.ActivePreset?.Name == "Test", "LN-03 a damaged file is refused; deleting the chosen preset chooses another");
    }

    static async Task VerifyLaptopAutomatic(string root, string exe, Action<bool, string> check)
    {
        using (var t = new LaptopTrial(root, exe, "automatic", LaptopFixture()))
        {
            await t.Preset(new { action = "save", preset = new { name = "Keep", values = new { cpu_long = 77 }, fan_table = new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 } } });
            var keep = await t.Set(new { keep_preset = true });
            int mark = t.Log.Length;
            string written = $"LENOVO_OTHER_METHOD.SetFeatureValue IDs={0x01020000} value=77";
            bool quiet = keep.Outcome == "saved" && mark == 0;
            await t.Change(s => s["wmi"]["GetSmartFanMode"] = 255);
            bool entered = await UntilTrue(() => Task.FromResult(t.Log[mark..].Contains(written)), 5000);
            string last = $"LENOVO_OTHER_METHOD.SetFeatureValue IDs={0x02030000} value=85"; // of the seven of a preset
            entered &= await UntilTrue(() => Task.FromResult(t.Log[mark..].Contains(last)), 5000);
            check(quiet && entered, "LN-03 Keep my preset applied writes the preset when Fn+Q enters Custom, and nothing before");
            mark = t.Log.Length;
            await Task.Delay(1000);
            bool once = t.Log.Length == mark;
            await t.Ask("laptop_resume");
            bool resumed = await UntilTrue(() => Task.FromResult(t.Log[mark..].Contains(written)), 5000);
            check(once && resumed, "LN-03 the preset is written once, and again after sleep");
            // LN-04: the power source.
            var rule = await t.Set(new { source_rule = true, adapter_mode = "performance", battery_mode = "quiet" });
            bool still = rule.Info.Mode == "custom";
            await t.Change(s => s["power"]["ac"] = false);
            bool battery = await UntilTrue(async () => (await t.Status()).Mode == "quiet", 5000);
            await t.Set(new { mode = "balance" });
            await Task.Delay(1200);
            bool byHand = (await t.Status()).Mode == "balance";
            await t.Change(s => { s["power"]["ac"] = true; s["wmi"]["IsACFitForOC"] = 0; });
            await Task.Delay(1500);
            var low = await t.Status();
            await t.Change(s => s["wmi"]["IsACFitForOC"] = 1);
            bool adapter = await UntilTrue(async () => (await t.Status()).Mode == "performance", 5000);
            check(still && battery && byHand && low is { Mode: "balance", Source: "low_wattage" } && adapter,
                $"LN-04 the mode follows the power source when it changes, leaves a mode set by hand alone, and ignores a low-wattage charger: {still} {battery} {byHand} {low.Mode} {low.Source} {adapter}");
            var windows = await t.Set(new { windows_mode = true });
            bool now = t.State()["windows"]?.GetValue<string>() == "ded574b5-45a0-4f42-8737-46345c09c238";
            await t.Set(new { mode = "quiet" });
            bool follows = t.State()["windows"].GetValue<string>() == "961cc777-2547-4f9d-8174-7d86181b8a7a";
            await t.Change(s => s["power"]["saver"] = true);
            await t.Set(new { mode = "balance" });
            check(windows.Done && now && follows && t.State()["windows"].GetValue<string>() == "961cc777-2547-4f9d-8174-7d86181b8a7a", "LN-04 Windows' power mode follows the laptop's and battery saver is left alone");
            await t.Change(s => { s["power"]["saver"] = false; s["tools"] = new JsonArray("Lenovo Legion Toolkit"); });
            mark = t.Log.Length;
            await t.Change(s => s["power"]["ac"] = false);
            await Task.Delay(1500);
            await t.Change(s => s["wmi"]["GetSmartFanMode"] = 255);
            await Task.Delay(1000);
            var held = await t.Status();
            check(t.Log.Length == mark && held.Error != null && held.PresetState == "held", "LN-08 while the toolkit runs nothing is written automatically and the tab says so: " + held.Error);
        }
        // Damaged settings: the defaults, the file kept, the firmware untouched although Custom mode is on.
        var custom = LaptopFixture();
        custom["wmi"]["GetSmartFanMode"] = 255;
        using var damaged = new LaptopTrial(root, exe, "damaged", custom, data => File.WriteAllText(Path.Combine(data, "laptop.json"), "{\"keep_preset\":true,"));
        var info = await damaged.Status();
        check(info.Supported && !info.Config.KeepPreset && File.Exists(Path.Combine(damaged.Data, "laptop.json.bad")) && damaged.Log.Length == 0, "LN-03 a damaged settings file is kept beside the defaults and nothing is written to the firmware");
    }

    /// The first Custom interface: LENOVO_CPU_METHOD and LENOVO_GPU_METHOD, whose limits stay in force outside Custom.
    static async Task VerifyLaptopOlder(string root, string exe, Action<bool, string> check)
    {
        var state = LaptopFixture();
        var wmi = (JsonObject)state["wmi"]; var rows = (JsonObject)state["rows"];
        wmi["IsSupportSmartFan"] = 5; wmi["GetSmartFanMode"] = 255; wmi.Remove("feature.00090000"); wmi["Get_Legion_Device_Support_Feature"] = 0; wmi["Fan_Get_FullSpeed"] = 0;
        foreach (string gone in new[] { "LENOVO_CAPABILITY_DATA_00", "LENOVO_CAPABILITY_DATA_01", "LENOVO_DISCRETE_DATA" }) rows.Remove(gone);
        wmi["CPU_Get_LongTerm_PowerLimit"] = new JsonObject { ["CurrentLongTerm_PowerLimit"] = 55, ["MinLongTerm_PowerLimit"] = 35, ["MaxLongTerm_PowerLimit"] = 90, ["step"] = 5 };
        wmi["CPU_Get_Default_PowerLimit"] = new JsonObject { ["DefaultLongTermPowerlimit"] = 55, ["DefaultShortTermPowerlimit"] = 80 };
        rows["LENOVO_DEFAULT_VALUE_IN_DIFFERENT_MODE_DATA"] = new JsonArray(new JsonObject { ["mode"] = 2, ["DefaultLongTermPowerlimit"] = 45 });
        using var t = new LaptopTrial(root, exe, "older", state);
        var info = await t.Status();
        check(info.PresetsSupported && info.Limits is [{ Id: "cpu_long", Value: 55, Min: 35, Max: 90, Step: 5, Default: 55 }], "LN-03 the older firmware interface gives its limits too: " + string.Join(",", info.Limits.Select(l => l.Id)));
        await t.Preset(new { action = "save", preset = new { name = "Old", values = new { cpu_long = 72 } } });
        await t.Preset(new { action = "apply" });
        bool written = t.Log.Contains("LENOVO_CPU_METHOD.CPU_Set_LongTerm_PowerLimit value=70");
        await t.Set(new { mode = "balance" });
        check(written && t.Log[^1] == "LENOVO_CPU_METHOD.CPU_Set_LongTerm_PowerLimit value=45", "LN-03 on the older interface leaving Custom puts the new mode's own limits back: " + string.Join("; ", t.Log));
        await t.Set(new { mode = "custom" }); await t.Preset(new { action = "apply" });
        int mark = t.Log.Length;
        await t.Change(s => s["wmi"]["GetSmartFanMode"] = 2);
        await t.Status();
        check(t.Log[mark..].SequenceEqual(["LENOVO_CPU_METHOD.CPU_Set_LongTerm_PowerLimit value=45"]), "LN-03 and so does leaving it with Fn+Q while no automatic part is on: " + string.Join("; ", t.Log[mark..]));
    }

    static async Task VerifyLaptopKeyboards(string root, string exe, Action<bool, string> check)
    {
        using (var t = new LaptopTrial(root, exe, "keys", LaptopFixture()))
        {
            var k = (await t.Status()).Keyboard;
            var set = await t.Set(new { keyboard = new { brightness = 9, profile = 4, logo = false } });
            var wrong = await t.Set(new { keyboard = new { brightness = 12 } });
            check(k is { Kind: "keys", Brightness: 5, Profile: 2, Logo: true } && set.Info.Keyboard is { Brightness: 9, Profile: 4, Logo: false } && wrong.Outcome == "refused"
                && t.Log.Select(l => l[..14]).SequenceEqual(["hid 07CEC00309", "hid 07C8C00304", "hid 07A6C00300"]), "LN-06 the per-key keyboard's brightness, profile and logo are set and read back: " + string.Join("; ", t.Log.Select(l => l[..Math.Min(16, l.Length)])));
        }
        var zones = LaptopFixture();
        zones["lights"] = new JsonObject { ["length"] = 33 };
        using (var t = new LaptopTrial(root, exe, "zones", zones))
        {
            bool unset = (await t.Status()).Keyboard is { Kind: "zones", Zones: null };
            var set = await t.Set(new { keyboard = new { effect = "wave_right", speed = 3, brightness = 1 } });
            await t.Set(new { keyboard = new { effect = "static", colours = new[] { "FF0000", "00ff00", "0000FF", "102030" } } });
            string[] sent = t.Log.Where(l => l.StartsWith("hid ", StringComparison.Ordinal)).ToArray();
            check(unset && set.Info.Keyboard.Zones is { Effect: "wave_right", Speed: 3 } && t.Log[0] == "LENOVO_GAMEZONE_DATA.SetLightControlOwner Data=1"
                && sent.SequenceEqual(["hid CC16040301FFFFFFFFFFFFFFFFFFFFFFFF00010000000000000000000000000000", "hid CC16010001FF000000FF000000FF10203000000000000000000000000000000000"]),
                "LN-06 the four-zone keyboard gets the toolkit's 33-byte reports after its light is taken over: " + string.Join("; ", t.Log));
        }
        var white = LaptopFixture();
        white["lights"] = new JsonObject(); white["energy"]["white_caps"] = 5; white["energy"]["white"] = 3;
        using var w = new LaptopTrial(root, exe, "white", white);
        var level = (await w.Status()).Keyboard;
        var off = await w.Set(new { keyboard = new { level = 0 } });
        check(level is { Kind: "white", Level: 1, Levels: 2 } && off.Info.Keyboard.Level == 0 && w.Log.SequenceEqual(["energy 83102144 23"]), "LN-06 the white backlight's levels are read and set through the driver: " + string.Join("; ", w.Log));
    }

    /// LN-03 with THERM-24 on the scenario's own service: a preset applied while the fans follow the cooler.
    static async Task VerifyLaptopFollow(string root, Action<bool, string> check)
    {
        int[] Table() => JsonNode.Parse(File.ReadAllText(LaptopFake(root)))["table"].AsArray().Select(v => v.GetValue<int>()).ToArray();
        await WriteFixture(LaptopFake(root), LaptopState(255, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]));
        await CoolerClient.SetAsync(new { enabled = true, mode = "fixed", rpm = 3600, laptop_follow = true }, CancellationToken.None);
        bool following = await UntilTrue(async () => (await CoolerStatusNow())?.Laptop?.State == "following", 30000);
        int[] live = Table(), wanted = [1, 1, 2, 2, 3, 4, 5, 6, 7, 8];
        await LaptopClient.SetAsync(new { mode = "custom" }, CancellationToken.None);
        await LaptopClient.PresetAsync(new { action = "save", preset = new { name = "Follow", values = new { cpu_long = 60 }, fan_table = wanted } }, CancellationToken.None);
        var applied = await LaptopClient.PresetAsync(new { action = "apply" }, CancellationToken.None);
        await Task.Delay(1500);
        bool kept = Table().SequenceEqual(live) && !live.SequenceEqual(wanted);
        await CoolerClient.SetAsync(new { laptop_follow = false }, CancellationToken.None);
        bool after = await UntilTrue(() => Task.FromResult(Table().SequenceEqual(wanted)), 15000);
        check(following && applied?.Outcome == "applied" && kept && after, $"LN-03 a preset applied while the laptop fans follow the cooler leaves their live table alone, and its own applies when following ends: {following} {applied?.Outcome} {applied?.Message} {string.Join(",", live)} {string.Join(",", Table())}");
        await CoolerClient.SetAsync(new { enabled = false, mode = "curve" }, CancellationToken.None);
    }

    async Task VerifyLaptopView(string root, Action<bool, string> check)
    {
        DisplayActions.RatesForVerification = (60, [60, 120, 240]);
        var view = new LaptopView { ChooseForVerification = (_, _) => 0, AskForVerification = (_, _) => "Evening" };
        // Off the visible tree: the view is exercised directly and drawn into pictures for the captures.
        void Lay(double width) { view.Measure(new Size(width, 1400)); view.Arrange(new Rect(0, 0, width, 1400)); view.UpdateLayout(); }
        static void Click(ButtonBase b) { if (b is CheckBox c) c.IsChecked = c.IsChecked != true; b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }
        await view.RefreshAsync(); Lay(1100);
        string[] expected = ["charging", "usb_power", "fn_lock", "overdrive", "graphics", "logo_light", "keyboard", "refresh_rate", "displays_off"];
        check(expected.All(id => view.ControlForVerification(id) != null) && view.ModeForVerification("custom").Tag as string == "on" && view.ModeForVerification("extreme").Visibility == Visibility.Collapsed,
            "LN-08 the Laptop page shows the modes and the switches this laptop has");
        check(SettingsWindow.UnlikeButtonsForVerification(view) is { Length: 0 }, "#896 the Laptop page's buttons look like the others in Settings: " + string.Join(", ", SettingsWindow.UnlikeButtonsForVerification(view)));
        Click(view.ModeForVerification("balance")); await view.LastSend;
        check(view.InfoForVerification.Mode == "balance" && view.ModeForVerification("balance").Tag as string == "on" && view.ResultForVerification == "Applied" && !view.ButtonForVerification("Apply").IsEnabled,
            "LN-02, LN-08 a click on a mode sets it and shows it read back; Apply waits for Custom mode");
        var overdrive = (CheckBox)view.ControlForVerification("overdrive");
        bool was = overdrive.IsChecked == true;
        Click(overdrive); await view.LastSend;
        check(view.InfoForVerification.Feature("overdrive").State == (was ? "off" : "on") && overdrive.IsChecked != was, "LN-05 a switch on the page is written once and shows the state read back");
        var graphics = (ComboBox)view.ControlForVerification("graphics");
        graphics.SelectedItem = graphics.Items.Cast<LaptopView.Choice>().First(c => c.Id == "discrete"); await view.LastSend;
        bool later = view.RestartsForVerification == 0 && view.ResultForVerification == "Applies after a restart" && view.ChipsForVerification.Contains("A restart is pending");
        view.ChooseForVerification = (_, buttons) => Array.IndexOf(buttons, "Restart now") is var r and >= 0 ? r : 0;
        graphics.SelectedItem = graphics.Items.Cast<LaptopView.Choice>().First(c => c.Id == "hybrid"); await view.LastSend;
        check(later && view.RestartsForVerification == 1, "LN-05 a change that needs a restart offers Later first and restarts only when asked to");
        Click(view.ModeForVerification("custom")); await view.LastSend;
        view.ChooseForVerification = (_, _) => 0;
        Click(view.ButtonForVerification("New preset")); await UntilTrue(() => Task.FromResult(view.InfoForVerification.Config.ActivePreset?.Name == "Evening"), 5000); await view.LastSend;
        view.LimitForVerification("cpu_long").Value = 90; view.FanTableForVerification.Move(4, 9);
        bool edited = view.ButtonForVerification("Save").Visibility == Visibility.Visible && view.FanTableForVerification.Levels[4] <= view.FanTableForVerification.Levels[5];
        await view.RefreshAsync();
        bool keptEdit = view.LimitForVerification("cpu_long").Value == 90;
        // Issue 258: another preset becomes the active one while this one has unsaved changes.
        await LaptopClient.PresetAsync(new { action = "save", preset = new { name = "Night", values = new Dictionary<string, int> { ["cpu_long"] = 70 } } }, CancellationToken.None);
        await view.RefreshAsync();
        bool draftStays = view.LimitForVerification("cpu_long").Value == 90 && view.PresetChipsForVerification.Contains("Active: Night") && view.PresetChipsForVerification.Contains("Not saved");
        view.AskForVerification = (_, _) => "Dusk";
        Click(view.ButtonForVerification("Rename")); await UntilTrue(() => Task.FromResult(view.InfoForVerification.Config.Presets.Any(p => p.Name == "Dusk")), 5000); await view.LastSend;
        bool renamed = view.LimitForVerification("cpu_long").Value == 90 && view.PresetChipsForVerification.Contains("Not saved") && view.InfoForVerification.Config.Presets.First(p => p.Name == "Dusk").Values.GetValueOrDefault("cpu_long") != 90;
        view.AskForVerification = (_, _) => "Evening";
        Click(view.ButtonForVerification("Rename")); await UntilTrue(() => Task.FromResult(view.InfoForVerification.Config.Presets.Any(p => p.Name == "Evening")), 5000); await view.LastSend;
        check(draftStays && renamed, $"LN-03 (#258) unsaved changes stay with their preset when another becomes active, and Rename keeps them: stays {draftStays}, renamed {renamed}");
        Click(view.ButtonForVerification("Apply"));
        bool applied = await UntilTrue(() => Task.FromResult(view.InfoForVerification.PresetState == "applied" && view.InfoForVerification.Config.ActivePreset.Values["cpu_long"] == 90), 6000);
        check(view.InfoForVerification.Config.Presets.First(p => p.Name == "Night").Values["cpu_long"] == 70, "LN-03 (#258) and saving them leaves the other preset as it was");
        check(edited && keptEdit && applied && view.InfoForVerification.Limits.First(l => l.Id == "cpu_long").Value == 90, "LN-03 an edited limit survives the page's refresh, and Apply saves it and writes it to the laptop");
        await VerifyLaptopPlans240(view, check);
        Lay(340);
        var page = (FrameworkElement)view.Content;
        double right = new[] { "charging", "graphics", "refresh_rate", "displays_off" }.Max(id => { var c = view.ControlForVerification(id); return c.TransformToAncestor(view).Transform(new Point(c.ActualWidth, 0)).X; });
        check(page.ActualWidth <= 340 && right <= 340, $"LN-08 in the smallest Settings window nothing runs past the edge: page {page.ActualWidth:0}, controls to {right:0}");
        LaptopPicture(view, 340, 1400, "laptop-narrow");
        await VerifyLaptopRowsAsync(check);
        await VerifyLaptopSettings(check);
        check(view.FanTableForVerification.Describe(4).Contains("RPM"), "LN-03 the fan table says each step's temperatures and speeds: " + view.FanTableForVerification.Describe(4));
        var rate = (ComboBox)view.ControlForVerification("refresh_rate");
        rate.SelectedItem = rate.Items.Cast<LaptopView.Choice>().First(c => c.Id == "240");
        Click((Button)view.ControlForVerification("displays_off")); await Task.Delay(800);
        check(DisplayActions.CallsForVerification.Contains("rate 240") && DisplayActions.CallsForVerification.Contains("displays off"), "LN-07 the refresh rate and Turn off displays act in Pathweft's own process: " + string.Join(", ", DisplayActions.CallsForVerification));
    }

    /// LN-08: the page is a category of Settings, listed because the service found a laptop; Thermals has no Laptop tab.
    async Task VerifyLaptopSettings(Action<bool, string> check)
    {
        SpecialKeyStore.Write(new(true, []));
        var settings = new SettingsWindow(this); HiddenTrialPresentation.Prepare(settings);
        try
        {
            settings.Show(); await settings.LaptopOfferForVerification; settings.Body.Visibility = Visibility.Visible;
            bool listed = settings.LaptopListedForVerification;
            settings.SelectLaptopForVerification();
            bool filled = await UntilTrue(() => Task.FromResult(settings.LaptopViewForVerification is { IsVisible: true, InfoForVerification: not null }), 8000);
            await Dispatcher.InvokeAsync(settings.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var view = settings.LaptopViewForVerification;
            check(listed && filled && view.ControlForVerification("charging") is { IsVisible: true } && view.ActualWidth > 0 && settings.CategoryScroll.ScrollableHeight > 0,
                $"LN-08 Settings lists Laptop on a laptop with the controls and shows them in its own page: listed {listed}, filled {filled}");
            CaptureNetwork("settings-laptop", settings.Root); WholePagePicture(settings, "settings-laptop-whole");
            SpecialKeyStore.Write(new(false, []));
        }
        finally { settings.Close(); }
    }

    static void LaptopPicture(FrameworkElement view, int width, int height, string name, Color? behind = null)
    {
        string dir = Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE");
        if (string.IsNullOrEmpty(dir)) return;
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen()) dc.DrawRectangle(new SolidColorBrush(behind ?? Color.FromRgb(0x14, 0x17, 0x1E)), null, new Rect(0, 0, width, height));
        // The view itself, not a VisualBrush of it: a brush stays attached and lays the view out again, unbounded, on its next layout.
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(back); bitmap.Render(view);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(dir);
        using var file = File.Create(Path.Combine(dir, name + ".png")); png.Save(file);
    }

    static async Task VerifyLaptopTiles(Action<bool, string> check)
    {
        var sent = new List<string>();
        var info = await LaptopClient.StatusAsync(CancellationToken.None, fresh: true);
        var controller = new QuickControlsController
        {
            CoolerStatusAsync = _ => Task.FromResult<CoolerInfo>(null), ProtectStatusAsync = _ => Task.FromResult<bool?>(null), ControlDHasTokenProvider = () => false,
            LaptopStatusAsync = _ => Task.FromResult(info),
            LaptopSetAsync = (f, _) => { sent.Add(JsonSerializer.Serialize(f)); return Task.FromResult(new LaptopAnswer("applied", null, info)); },
            LaptopPresetAsync = (f, _) => { sent.Add(JsonSerializer.Serialize(f)); return Task.FromResult(new LaptopAnswer("applied", null, info)); },
        };
        var layout = new QuickControlsLayout(["pathweft.alerts"], [], false, null);
        QuickControlTile[] Tiles(QuickControlsSnapshot s) => controller.BuildTiles(s, layout, false);
        var snap = await controller.RefreshAsync(null, CancellationToken.None);
        var tiles = Tiles(snap);
        check(tiles[0].Id == "pathweft.alerts" && new[] { "laptop.mode", "laptop.preset", "laptop.charging", "laptop.graphics", "laptop.overdrive", "laptop.fn_lock", "laptop.win_key", "laptop.touchpad", "laptop.keyboard", "display.rate", "display.off" }.All(id => tiles.Count(t => t.Id == id) == 1) && sent.Count == 0,
            "LN-09 the laptop's tiles join a saved layout at its end and showing them sends nothing: " + string.Join(",", tiles.Select(t => t.Id)));
        await tiles.First(t => t.Id == "laptop.mode").Choices.First(c => c.Id == "quiet").ApplyAsync(CancellationToken.None);
        await tiles.First(t => t.Id == "laptop.charging").ToggleAsync(CancellationToken.None);
        check(sent.SequenceEqual(["{\"mode\":\"quiet\"}", "{\"feature\":\"charging\",\"value\":\"conservation\"}"]), "LN-09 a tile and a choice send one request each, as the tab does: " + string.Join(" ", sent));
        info = LaptopInfo.None;
        var bare = Tiles(await controller.RefreshAsync(null, CancellationToken.None));
        check(!bare.Any(t => t.Id.StartsWith("laptop.", StringComparison.Ordinal)) && bare.Any(t => t.Id == "display.off"), "LN-09 a PC without the controls has no laptop tiles; Turn off displays stays");
    }

    // LN-10 through the MCP server process of VerifyMcp, whose reviews are answered Apply; a second one answers Cancel.
    static async Task VerifyLaptopMcp(string root, Func<string, object, Task<JsonElement>> call, Func<JsonElement, (bool Error, JsonElement Data, string Text)> result, Action<bool, string> check)
    {
        static object Set(object fields) => new { name = "set_laptop", arguments = fields };
        static string Said(JsonElement a) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("state", out var s) ? s.GetString() : null;
        var got = result(await call("tools/call", new { name = "get_laptop", arguments = new { } }));
        check(!got.Error && got.Data.GetProperty("supported").GetBoolean() && got.Data.GetProperty("switches").GetArrayLength() > 10 && !got.Text.Contains("Legion Test") && !got.Text.Contains("ZZCN") && !got.Text.Contains("\"TEST\""),
            "LN-10 get_laptop answers the controls without the model, type or firmware");
        string before = got.Data.GetProperty("mode").GetString();
        var declined = result(await DeclineCoolerMcp67(root, Set(new { mode = before == "quiet" ? "balance" : "quiet" })));
        bool same = (await LaptopClient.StatusAsync(CancellationToken.None, fresh: true)).Mode == before;
        var confirmed = result(await call("tools/call", Set(new { @switch = "win_key_lock", value = "on" })));
        var nothing = result(await call("tools/call", Set(new { @switch = "win_key_lock", value = "on" })));
        var both = result(await call("tools/call", Set(new { mode = "quiet", preset = "Evening" })));
        check(Said(declined.Data) == "Declined" && same && Said(confirmed.Data) == "Confirmed" && Said(nothing.Data) == "Nothing to change" && both.Error
            && (await LaptopClient.StatusAsync(CancellationToken.None, fresh: true)).Feature("win_key_lock").State == "on",
            $"LN-10 set_laptop changes nothing until Apply, then confirms what it read back: {Said(declined.Data)} {Said(confirmed.Data)} {Said(nothing.Data)} {both.Error}");
        await LaptopClient.SetAsync(new { feature = "win_key_lock", value = "off" }, CancellationToken.None);
    }
}
#endif
