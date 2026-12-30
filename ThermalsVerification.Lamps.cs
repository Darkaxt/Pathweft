#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using FileExplorer.Thermals;
using Pathweft.Hardware.Lamps;

namespace FileExplorer;

// LN-16 (docs/LENOVO.md): verification checks for Dynamic Lighting (HID LampArray) service and Settings, Lights page.
public partial class MainWindow
{
    sealed class LampsTrial : IDisposable
    {
        readonly Process service;
        internal string File { get; }
        internal string Data { get; }
        internal NetworkClient Pipe { get; }

        internal LampsTrial(string root, string exe, string name, JsonObject state, Action<string> seed = null)
        {
            string folder = Path.Combine(root, "lamps-" + name), pipe = "Pathweft.Verify.Lamps." + Guid.NewGuid().ToString("N");
            Data = Path.Combine(folder, "data");
            File = Path.Combine(folder, "lamps-fake.json");
            Directory.CreateDirectory(Data);
            string readings = Path.Combine(folder, "readings.jsonl");
            System.IO.File.WriteAllText(readings, "{\"cpu_temp\":50,\"fans\":[]}\n");
            if (state != null) System.IO.File.WriteAllText(File, state.ToJsonString());
            seed?.Invoke(Data);
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string a in new[] { "run", "--console", "--pipe", pipe, "--data", Data, "--fixture", readings }) start.ArgumentList.Add(a);
            if (state != null) { start.ArgumentList.Add("--lamps-fake"); start.ArgumentList.Add(File); }
            service = Process.Start(start)!;
            service.OutputDataReceived += (_, _) => { };
            service.ErrorDataReceived += (_, _) => { };
            service.BeginOutputReadLine();
            service.BeginErrorReadLine();
            Pipe = new NetworkClient(pipe, "hardware service");
        }

        internal async Task WaitReadyAsync()
        {
            bool ready = await UntilTrue(async () =>
            {
                try { return await Pipe.RequestAsync("health", new { }, CancellationToken.None) != null; }
                catch (InvalidOperationException) { return false; }
            }, 10000);
            if (!ready) throw new InvalidOperationException("Fake hardware service did not start.");
        }

        internal string[] LogLines() => System.IO.File.Exists(File + ".log") ? SharedLines(File + ".log") : [];

        public void Dispose()
        {
            try { service.StandardInput.Close(); } catch (Exception) { }
            try { if (!service.WaitForExit(3000)) service.Kill(true); } catch (Exception) { }
            service.Dispose();
        }
    }

    static JsonObject FakeLampsFixture(bool gone = false, bool fail = false, double? clock = null, int? seed = null, int writeMs = 0)
    {
        var root = new JsonObject
        {
            ["devices"] = new JsonArray
            {
                new JsonObject
                {
                    ["path"] = "fake-kb-1",
                    ["vid"] = 0x1209,
                    ["pid"] = 0x0001,
                    ["name"] = "Fake Keyboard",
                    ["kind"] = "keyboard",
                    ["width_um"] = 450000,
                    ["height_um"] = 150000,
                    ["depth_um"] = 10000,
                    ["min_interval_us"] = 1000,
                    ["gone"] = gone,
                    ["fail"] = fail,
                    ["lamps"] = new JsonArray
                    {
                        new JsonObject { ["x_um"] = 0, ["y_um"] = 0, ["z_um"] = 0, ["key"] = 0x04 },
                        new JsonObject { ["x_um"] = 225000, ["y_um"] = 75000, ["z_um"] = 0, ["key"] = 0x05 },
                        new JsonObject { ["x_um"] = 450000, ["y_um"] = 150000, ["z_um"] = 0, ["key"] = 0x06 },
                    },
                },
            },
        };
        if (clock is double c) root["clock"] = c;
        if (seed is int s) root["seed"] = s;
        if (writeMs > 0) root["write_ms"] = writeMs;
        return root;
    }

    static void VerifyHidLampReports(Action<bool, string> check)
    {
        // Reference layout from github.com/microsoft/ArduinoHidForWindows src/LampArrayReportDescriptor.h:
        // Report 4 (Multi, 51 bytes): byte 0=ID, 1=LampCount, 2=Flags, 3..18=8x uint16 LampId, 19..50=8x (R,G,B,I).
        // Report 5 (Range, 10 bytes): byte 0=ID, 1=Flags, 2..3=Start, 4..5=End, 6..9=(R,G,B,I).
        var layout = new HidLampLayout
        {
            FeatureLength = 51,
            MultiUpdateReportId = 4,
            RangeUpdateReportId = 5,
            MultiLampCount = new(8, 8),
            MultiFlags = new(16, 8),
            MultiLampId = Enumerable.Range(0, 8).Select(i => new HidField(24 + i * 16, 16)).ToArray(),
            MultiRed = Enumerable.Range(0, 8).Select(i => new HidField(152 + i * 32, 8)).ToArray(),
            MultiGreen = Enumerable.Range(0, 8).Select(i => new HidField(160 + i * 32, 8)).ToArray(),
            MultiBlue = Enumerable.Range(0, 8).Select(i => new HidField(168 + i * 32, 8)).ToArray(),
            MultiIntensity = Enumerable.Range(0, 8).Select(i => new HidField(176 + i * 32, 8)).ToArray(),
            RangeFlags = new(8, 8),
            RangeStart = new(16, 16),
            RangeEnd = new(32, 16),
            RangeRed = new(48, 8),
            RangeGreen = new(56, 8),
            RangeBlue = new(64, 8),
            RangeIntensity = new(72, 8),
        };
        var lamps = Enumerable.Range(0, 3).Select(i => new LampInfo(i, 0, 0, 0, 1, 0, 255, 255, 255, 255, true, 0)).ToArray();

        var rangeBuf = new byte[10];
        HidLampLayout.BuildRangeReport(layout, lamps[0], lamps.Length, new(0x12, 0x34, 0x56), rangeBuf);
        byte[] expectedRange = [0x05, 0x01, 0x00, 0x00, 0x02, 0x00, 0x12, 0x34, 0x56, 0xFF];
        check(rangeBuf.SequenceEqual(expectedRange), "LN-16: range update HID report matches Microsoft reference descriptor");

        var multiBuf = new byte[51];
        LampRgb[] colours = [new(0xFF, 0x00, 0x80), new(0x00, 0x00, 0x00)];
        HidLampLayout.BuildMultiReport(layout, lamps, colours, 0, 2, last: true, multiBuf);
        var expectedMulti = new byte[51];
        expectedMulti[0] = 0x04; expectedMulti[1] = 0x02; expectedMulti[2] = 0x01;
        expectedMulti[3] = 0x00; expectedMulti[4] = 0x00; expectedMulti[5] = 0x01; expectedMulti[6] = 0x00;
        expectedMulti[19] = 0xFF; expectedMulti[20] = 0x00; expectedMulti[21] = 0x80; expectedMulti[22] = 0xFF;
        check(multiBuf.SequenceEqual(expectedMulti), "LN-16: multi update HID report matches Microsoft reference descriptor");
    }

    async Task VerifyLampsAsync(string root, string exe, Action<bool, string> check)
    {
        VerifyHidLampReports(check);

        // 1. Console mode without --lamps-fake finds no devices.
        using (var none = new LampsTrial(root, exe, "none", null))
        {
            await none.WaitReadyAsync();
            var st = await none.Pipe.RequestAsync("lamps_status", new { }, CancellationToken.None);
            var info = st is { } r ? LampsStatusInfo.Parse(r) : null;
            check(info != null && info.Devices.Length == 0, "LN-16: console mode without --lamps-fake finds no devices");
        }

        // 2. Main service checks: attributes, positions, still effect, exact formulas, unplug/replug, import, refusal, concurrency, autonomous mode.
        using (var trial = new LampsTrial(root, exe, "main", FakeLampsFixture(clock: 0.5, seed: 42)))
        {
            await trial.WaitReadyAsync();
            var st = LampsStatusInfo.Parse((await trial.Pipe.RequestAsync("lamps_status", new { }, CancellationToken.None))!.Value);
            check(st.Devices.Length == 1 && st.Devices[0].Kind == "keyboard" && st.Devices[0].Lamps == 3 && !st.Devices[0].On,
                "LN-16: attributes read and device starts off");

            string id = st.Devices[0].Id;
            var map = LampMapInfo.Parse((await trial.Pipe.RequestAsync("lamps_get", new { id, get = "map" }, CancellationToken.None))!.Value);
            check(map.Lamps.Length == 3 && Math.Abs(map.Width - 450) < 0.1 && Math.Abs(map.Lamps[1].X - 225) < 0.1,
                "LN-16: lamp positions read in millimetres");

            // Refusal for unknown effect.
            var refused = LampsAnswer.Parse(await trial.Pipe.RequestAsync("lamps_set", new { id, rest = new { type = "not_an_effect", colours = new[] { "FFFFFF" } } }, CancellationToken.None));
            check(!refused.Ok && refused.Outcome == "refused", "LN-16: unknown effect type is refused");

            // Turn on with static effect -> autonomous 0, single update.
            await trial.Pipe.RequestAsync("lamps_set", new { id, on = true, smooth = false, rest = new { type = "static", colours = new[] { "112233" } }, effects = Array.Empty<object>() }, CancellationToken.None);
            bool wroteStatic = await UntilTrue(() => Task.FromResult(trial.LogLines().Contains("update fake-kb-1 112233,112233,112233")), 4000);
            int staticUpdates = trial.LogLines().Count(l => l.StartsWith("update fake-kb-1 ", StringComparison.Ordinal));
            check(wroteStatic && trial.LogLines().Contains("autonomous fake-kb-1 0") && staticUpdates == 1,
                "LN-16: static effect leaves autonomous mode and writes once");

            // Exact formula checks at t=0.5 and t=1.0 for deterministic effects.
            async Task<string[]> Shown()
            {
                var s = await trial.Pipe.RequestAsync("lamps_get", new { id, get = "state" }, CancellationToken.None);
                return s is { } sr && sr.TryGetProperty("colours", out var ca) && ca.GetArrayLength() == 3 ? [ca[0].GetString(), ca[1].GetString(), ca[2].GetString()] : [];
            }
            Task Clock(double t) => WriteFixture(trial.File, FakeLampsFixture(clock: t, seed: 42).ToJsonString());
            Task Use(string type, string[] colours, string dir = null) =>
                trial.Pipe.RequestAsync("lamps_set", new { id, brightness = 100, speed = 100, smooth = false, rest = new { type, colours, direction = dir }, effects = Array.Empty<object>() }, CancellationToken.None);
            // The lamp thread writes a moment after the answer: the expected colours are awaited, and what was last seen is reported.
            async Task<string[]> SampleAt(double t, string[] expected, string type, string[] colours, string dir = null)
            {
                await Clock(t);
                await Use(type, colours, dir);
                string[] got = [];
                await UntilTrue(async () => (got = await Shown()).SequenceEqual(expected), 3000);
                return got;
            }

            foreach (var (name, type, colours, dir, t1, exp1, t2, exp2) in new (string, string, string[], string, double, string[], double, string[])[]
            {
                ("breathing", "breathing", ["00FF00"], null, 0.5, ["00FF00", "00FF00", "00FF00"], 1.0, ["009900", "009900", "009900"]),
                ("wave right", "wave", ["FF0000", "0000FF"], "right", 0.5, ["0500F9", "EC0012", "4000BE"], 1.0, ["7F007F", "4200BC", "AF004F"]),
                ("wave up", "wave", ["FF0000", "0000FF"], "up", 0.5, ["0500F9", "EC0012", "4000BE"], 1.0, ["7F007F", "BC0042", "4F00AF"]),
                ("rainbow", "rainbow", [], null, 0.5, ["FEC004", "62FE04", "04FE81"], 1.0, ["75E902", "02E958", "02AFE9"]),
                ("rainbow_wave right", "rainbow_wave", [], "right", 0.5, ["FF0098", "00FF19", "CB00FF"], 1.0, ["CB00FF", "7FFF00", "3200FF"]),
                ("spiral_rainbow", "spiral_rainbow", [], null, 0.5, ["FF2300", "FF9900", "00DBFF"], 1.0, ["FFBC00", "CCFF00", "0042FF"]),
            })
            {
                var c1 = await SampleAt(t1, exp1, type, colours, dir);
                var c2 = await SampleAt(t2, exp2, type, colours, dir);
                check(c1.SequenceEqual(exp1) && c2.SequenceEqual(exp2),
                    $"LN-16: {name} matches toolkit formula at t={t1} and t={t2} (got {string.Join(",", c1)} / {string.Join(",", c2)})");
            }

            var gd = await SampleAt(0.5, ["FF0000", "7F007F", "0000FF"], "gradient", ["FF0000", "0000FF"], "down");
            check(gd.SequenceEqual(["FF0000", "7F007F", "0000FF"]), "LN-16: gradient down matches expected colours");

            // Random/stateful effects: meteor (00FFFF -> R=0), ripple (FF00FF -> G=0), sparkle (FFFFFF -> R=G=B).
            foreach (var (type, col, valid) in new (string, string, Func<Color, bool>)[]
            {
                ("meteor", "00FFFF", c => c.R == 0),
                ("ripple", "FF00FF", c => c.G == 0),
                ("sparkle", "FFFFFF", c => c.R == c.G && c.G == c.B),
            })
            {
                // One instance of the effect, its clock moved on: its meteors, rings and sparks must come and go.
                await Clock(0);
                await Use(type, [col]);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                bool withinColour = true;
                double at = 0;
                bool moves = await UntilTrue(async () =>
                {
                    await Clock(at += 0.1);
                    await Task.Delay(60);
                    var now = await Shown();
                    seen.Add(string.Join(",", now));
                    withinColour &= now.All(h => valid(LampsClient.ParseHex(h)));
                    return seen.Count >= 4;
                }, 30000);
                check(withinColour && moves, $"LN-16: {type} changes over time and stays within its colour ({seen.Count} different pictures)");
            }

            // Screen colours + ScreenEnded keeps last frame.
            await trial.Pipe.RequestAsync("lamps_set", new { id, rest = new { type = "screen", colours = Array.Empty<string>() }, effects = Array.Empty<object>() }, CancellationToken.None);
            var px = new byte[32 * 18 * 3];
            for (int i = 0; i < px.Length; i += 3) { px[i] = 0x12; px[i + 1] = 0x34; px[i + 2] = 0x56; }
            await trial.Pipe.RequestAsync("lights_screen", new { columns = 32, rows = 18, colours = Convert.ToBase64String(px) }, CancellationToken.None);
            bool gotScreen = await UntilTrue(async () =>
            {
                var s = await trial.Pipe.RequestAsync("lamps_get", new { id, get = "state" }, CancellationToken.None);
                return s is { } sr && sr.TryGetProperty("colours", out var ca) && ca[0].GetString() == "123456";
            }, 4000);
            check(gotScreen, "LN-16: screen effect displays colours from lights_screen");

            // lamps_status answers while a write is in progress (no deadlock).
            await WriteFixture(trial.File, FakeLampsFixture(clock: 0.5, writeMs: 700).ToJsonString());
            await trial.Pipe.RequestAsync("lamps_set", new { id, rest = new { type = "static", colours = new[] { "AABBCC" } }, effects = Array.Empty<object>() }, CancellationToken.None);
            using var pipe2 = new NetworkClient(trial.Pipe.PipeName, "hardware service");
            var sw = Stopwatch.StartNew();
            var stDuring = await pipe2.RequestAsync("lamps_status", new { }, CancellationToken.None);
            long statusMs = sw.ElapsedMilliseconds;
            async Task<LampDeviceInfo> Device() => LampsStatusInfo.Parse((await pipe2.RequestAsync("lamps_status", new { }, CancellationToken.None))!.Value).Devices[0];
            // The device is taken anew, and looked for: for five seconds no status waits for the writes then.
            int taken = trial.LogLines().Length;
            await trial.Pipe.RequestAsync("lamps_resume", new { }, CancellationToken.None);
            await UntilTrue(() => Task.FromResult(trial.LogLines()[taken..].Any(l => l.StartsWith("update ", StringComparison.Ordinal))), 4000);
            await WriteFixture(trial.File, FakeLampsFixture(clock: 0.5, writeMs: 2000).ToJsonString());
            await trial.Pipe.RequestAsync("lamps_set", new { id, rest = new { type = "static", colours = new[] { "99AABB" } }, effects = Array.Empty<object>() }, CancellationToken.None);
            await Task.Delay(200); // the write begins within one frame, and is logged when it has ended
            int wrote = trial.LogLines().Length;
            await trial.Pipe.RequestAsync("lamps_set", new { id, on = false }, CancellationToken.None);
            var during = await Device();
            bool writing = trial.LogLines().Length == wrote;
            bool free = await UntilTrue(async () => (await Device()).Held == false, 9000);
            string[] ended = trial.LogLines()[wrote..];
            check(writing && during is { On: false, Held: true } && free && ended.Length == 2 && ended[0].StartsWith("update ", StringComparison.Ordinal) && ended[1] == "autonomous fake-kb-1 1",
                $"AMB-22: a device switched off during a slow write is held until that write has ended: {writing}, {during.Held}, {string.Join("; ", ended)}");
            await trial.Pipe.RequestAsync("lamps_set", new { id, on = true }, CancellationToken.None);
            await WriteFixture(trial.File, FakeLampsFixture(clock: 0.5).ToJsonString());
            check(stDuring != null && statusMs < 3000, $"LN-16: lamps_status answers while a slow write runs ({statusMs} ms)");

            // Unplug and replug -> goes on (awaited with UntilTrue).
            await WriteFixture(trial.File, FakeLampsFixture(gone: true).ToJsonString());
            bool wentGone = await UntilTrue(async () =>
            {
                var cur = LampsStatusInfo.Parse((await trial.Pipe.RequestAsync("lamps_status", new { }, CancellationToken.None))!.Value);
                return cur.Devices.Length == 1 && !cur.Devices[0].Connected;
            }, 9000);
            await WriteFixture(trial.File, FakeLampsFixture(gone: false).ToJsonString());
            bool cameBack = await UntilTrue(async () =>
            {
                var cur = LampsStatusInfo.Parse((await trial.Pipe.RequestAsync("lamps_status", new { }, CancellationToken.None))!.Value);
                return cur.Devices.Length == 1 && cur.Devices[0].Connected;
            }, 9000);
            check(wentGone && cameBack, "LN-16: unplugged and plugged back in goes on");

            // Toolkit LampArraySettings import (decimal A,R,G,B, ';' Colors, enum numbers, CustomPattern -> static).
            string toolkitJson = "{\"Brightness\":0.8,\"Speed\":1.5,\"SmoothTransition\":false,\"DefaultEffect\":{\"EffectType\":7,\"Parameters\":{\"Colors\":\"255,255,0,0;255,0,0,255\",\"Direction\":0}},\"PerLampEffects\":{\"0\":{\"EffectType\":8,\"Parameters\":{\"0\":\"255,17,34,51\"}},\"1\":{\"EffectType\":99,\"Parameters\":{}}}}";
            var imp = LampsAnswer.Parse(await trial.Pipe.RequestAsync("lamps_file", new { id, text = toolkitJson }, CancellationToken.None));
            var effAfter = LampEffectsInfo.Parse((await trial.Pipe.RequestAsync("lamps_get", new { id, get = "effects" }, CancellationToken.None))!.Value);
            check(imp.Ok && imp.Message.Contains("99") && effAfter.Rest.Type == "gradient" && effAfter.Rest.Direction == "right"
                && effAfter.Rest.Colours.SequenceEqual(["FF0000", "0000FF"])
                && effAfter.Effects.Any(e => e.Type == "static" && e.Colours.SequenceEqual(["112233"]) && e.Lamps.SequenceEqual([0])),
                "LN-16: toolkit LampArraySettings imported with decimal A,R,G,B, enum IDs, CustomPattern as static, and unknown effect named");

            // After sleep the device may be back in its own effect: it is taken over and written again, a still picture too.
            await Use("static", ["445566"]);
            await UntilTrue(() => Task.FromResult(trial.LogLines().Contains("update fake-kb-1 445566,445566,445566")), 4000);
            int before = trial.LogLines().Length;
            await trial.Pipe.RequestAsync("lamps_resume", null, CancellationToken.None);
            bool again = await UntilTrue(() => Task.FromResult(trial.LogLines()[before..] is var l && l.Contains("autonomous fake-kb-1 0") && l.Contains("update fake-kb-1 445566,445566,445566")), 4000);
            check(again, "LN-16: after sleep a light that is on is taken over and written again");

            // Turn off -> autonomous 1 restored.
            int beforeOff = trial.LogLines().Length;
            await trial.Pipe.RequestAsync("lamps_set", new { id, on = false }, CancellationToken.None);
            bool restored = await UntilTrue(() => Task.FromResult(trial.LogLines()[beforeOff..].Contains("autonomous fake-kb-1 1")), 4000);
            check(restored, "LN-16: turning off gives autonomous mode back");
        }

        // 3. Failing device is retried and logged once.
        using (var failTrial = new LampsTrial(root, exe, "fail", FakeLampsFixture(fail: true)))
        {
            await failTrial.WaitReadyAsync();
            var st = LampsStatusInfo.Parse((await failTrial.Pipe.RequestAsync("lamps_status", new { }, CancellationToken.None))!.Value);
            await failTrial.Pipe.RequestAsync("lamps_set", new { id = st.Devices[0].Id, on = true }, CancellationToken.None);
            bool sawError = await UntilTrue(async () =>
            {
                var cur = LampsStatusInfo.Parse((await failTrial.Pipe.RequestAsync("lamps_status", new { }, CancellationToken.None))!.Value);
                return !string.IsNullOrEmpty(cur.Devices[0].Error);
            }, 5000);
            string[] svcLog = SharedLines(Path.Combine(failTrial.Data, "service.log"));
            int failLines = svcLog.Count(l => l.Contains("Retrying in", StringComparison.Ordinal));
            check(sawError && failLines == 1, $"LN-16: failing device is retried and logged once ({failLines} log lines)");
        }

        // 4. Damaged lamps.json -> kept as .bad, defaults apply.
        using (var dmg = new LampsTrial(root, exe, "damaged", FakeLampsFixture(), data => System.IO.File.WriteAllText(Path.Combine(data, "lamps.json"), "{not-valid-json")))
        {
            await dmg.WaitReadyAsync();
            var st = LampsStatusInfo.Parse((await dmg.Pipe.RequestAsync("lamps_status", new { }, CancellationToken.None))!.Value);
            check(System.IO.File.Exists(Path.Combine(dmg.Data, "lamps.json.bad")) && st.Devices.Length == 1 && !st.Devices[0].On,
                "LN-16: damaged lamps.json moved to lamps.json.bad and defaults apply");
        }

        // 5. Settings page: listed only with a device, sends requests, dark & light captures.
        var sentRequests = new List<string>();
        SettingsWindow.ResetLightsCacheForVerification();
        var win = new SettingsWindow(this);
        HiddenTrialPresentation.Prepare(win);
        win.Show();
        bool prevNative = Settings.NativeTheme;
        string prevMode = Settings.NativeMode;
        try
        {
            check(!win.LightsListedForVerification, "LN-16: Lights category hidden when no device found");
            var view = new LampsView
            {
                DynamicLightingOnForVerification = () => true,
                StatusForVerification = () => Task.FromResult(new LampsStatusInfo([new("lamp-1", "Fake Keyboard", "keyboard", 70, true, true, null)], 80, 120, true)),
                MapForVerification = _ => Task.FromResult(new LampMapInfo(280, 100, Enumerable.Range(0, 70).Select(n => new LampPointInfo(n, 10 + n % 14 * 20, 10 + n / 14 * 20, 4 + n)).ToArray())),
                EffectsForVerification = _ => Task.FromResult(new LampEffectsInfo([new("wave", ["FF0000", "0000FF"], "right", Enumerable.Range(0, 28).ToArray())], new("static", ["FFFFFF"], null, null))),
                StateForVerification = _ => Task.FromResult(Enumerable.Range(0, 70).Select(n => n < 28 ? Color.FromRgb((byte)(255 - n * 9), 0, (byte)(n * 9)) : Colors.White).ToArray()),
                SetForVerification = f => { sentRequests.Add(JsonSerializer.Serialize(f)); return Task.FromResult(new LampsAnswer(true, "applied", "")); },
            };
            await view.RefreshNowForVerification();
            view.SetBrightnessForVerification(65);
            bool sentBrightness = await UntilTrue(() => Task.FromResult(sentRequests.Any(r => r.Contains("\"brightness\":65"))), 2000);
            check(view.StatusNowForVerification?.Devices.Length == 1 && sentBrightness,
                "LN-16: LampsView loads device status, map, effects, and sends debounced lamps_set");

            await view.PollNowForVerification();
            Settings.NativeTheme = true; Settings.NativeMode = "dark"; ApplyAppearance();
            view.Measure(new Size(640, 600)); view.Arrange(new Rect(0, 0, 640, 600)); view.UpdateLayout();
            LaptopPicture(view, 640, 600, "lights-dark");

            Settings.NativeTheme = true; Settings.NativeMode = "light"; ApplyAppearance();
            view.Measure(new Size(640, 600)); view.Arrange(new Rect(0, 0, 640, 600)); view.UpdateLayout();
            LaptopPicture(view, 640, 600, "lights-light", Color.FromRgb(0xF3, 0xF3, 0xF3));
        }
        finally
        {
            Settings.NativeTheme = prevNative; Settings.NativeMode = prevMode; ApplyAppearance();
            win.Close();
        }
    }
}
#endif
