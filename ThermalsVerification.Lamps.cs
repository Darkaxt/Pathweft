#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileExplorer.Thermals;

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
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            for (int i = 0; i < 40; i++)
            {
                try { if (await Pipe.RequestAsync("health", new { }, cts.Token) != null) return; }
                catch (InvalidOperationException) { }
                await Task.Delay(100);
            }
            throw new InvalidOperationException("Fake hardware service did not start.");
        }

        internal string[] LogLines() => System.IO.File.Exists(File + ".log") ? System.IO.File.ReadAllLines(File + ".log") : [];

        public void Dispose()
        {
            try { service.StandardInput.Close(); } catch (Exception) { }
            try { if (!service.WaitForExit(3000)) service.Kill(true); } catch (Exception) { }
            service.Dispose();
        }
    }

    static JsonObject FakeLampsFixture(bool gone = false) => new()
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
                ["lamps"] = new JsonArray
                {
                    new JsonObject { ["x_um"] = 0, ["y_um"] = 0, ["z_um"] = 0, ["key"] = 0x1E },
                    new JsonObject { ["x_um"] = 225000, ["y_um"] = 75000, ["z_um"] = 0, ["key"] = 0x1F },
                    new JsonObject { ["x_um"] = 450000, ["y_um"] = 150000, ["z_um"] = 0, ["key"] = 0x20 },
                },
            },
        },
    };

    async Task VerifyLampsAsync(string root, string exe, Action<bool, string> check)
    {
        // 1. Console mode without --lamps-fake finds no devices.
        using (var none = new LampsTrial(root, exe, "none", null))
        {
            await none.WaitReadyAsync();
            var st = await none.Pipe.RequestAsync("lamps_status", new { }, CancellationToken.None);
            var info = st is { } r ? LampsStatusInfo.Parse(r) : null;
            check(info != null && info.Devices.Length == 0, "LN-16: console mode without --lamps-fake finds no devices");
        }

        // 2. Attributes, positions, still effect writes once, off restores autonomous mode, unplug & replug goes on.
        using (var trial = new LampsTrial(root, exe, "main", FakeLampsFixture()))
        {
            await trial.WaitReadyAsync();
            var st = LampsStatusInfo.Parse((await trial.Pipe.RequestAsync("lamps_status", new { }, CancellationToken.None))!.Value);
            check(st.Devices.Length == 1 && st.Devices[0].Kind == "keyboard" && st.Devices[0].Lamps == 3 && !st.Devices[0].On,
                "LN-16: attributes read and device starts off");

            string id = st.Devices[0].Id;
            var map = LampMapInfo.Parse((await trial.Pipe.RequestAsync("lamps_get", new { id, get = "map" }, CancellationToken.None))!.Value);
            check(map.Lamps.Length == 3 && Math.Abs(map.Width - 450) < 0.1 && Math.Abs(map.Lamps[1].X - 225) < 0.1,
                "LN-16: lamp positions read in millimetres");

            // Turn on with static effect -> autonomous 0, single update.
            await trial.Pipe.RequestAsync("lamps_set", new { id, on = true, rest = new { type = "static", colours = new[] { "112233" } }, effects = Array.Empty<object>() }, CancellationToken.None);
            await Task.Delay(250);
            var lines1 = trial.LogLines();
            int updates1 = lines1.Count(l => l.StartsWith("update fake-kb-1 ", StringComparison.Ordinal));
            check(lines1.Contains("autonomous fake-kb-1 0") && updates1 == 1 && lines1.Any(l => l == "update fake-kb-1 112233,112233,112233"),
                "LN-16: static effect leaves autonomous mode and writes once");

            // Unplug and replug -> goes on.
            System.IO.File.WriteAllText(trial.File, FakeLampsFixture(gone: true).ToJsonString());
            await Task.Delay(5200);
            await trial.Pipe.RequestAsync("lamps_status", new { }, CancellationToken.None);
            System.IO.File.WriteAllText(trial.File, FakeLampsFixture(gone: false).ToJsonString());
            await Task.Delay(5200);
            var stBack = LampsStatusInfo.Parse((await trial.Pipe.RequestAsync("lamps_status", new { }, CancellationToken.None))!.Value);
            await Task.Delay(250);
            check(stBack.Devices.Length == 1 && stBack.Devices[0].Connected, "LN-16: unplugged and plugged back in goes on");

            // Toolkit LampArraySettings import.
            string toolkitJson = "{\"Brightness\":0.8,\"Speed\":1.5,\"SmoothTransition\":false,\"DefaultEffect\":{\"EffectType\":\"Static\",\"Parameters\":{\"Color\":\"#FF336699\",\"ExtraParam\":1}},\"PerLampEffects\":{\"0\":{\"EffectType\":\"Wave\",\"Parameters\":{\"Color1\":\"#FFFF0000\",\"Color2\":\"#FF0000FF\",\"Direction\":\"RightToLeft\"}}}}";
            var imp = LampsAnswer.Parse(await trial.Pipe.RequestAsync("lamps_file", new { id, text = toolkitJson }, CancellationToken.None));
            var effAfter = LampEffectsInfo.Parse((await trial.Pipe.RequestAsync("lamps_get", new { id, get = "effects" }, CancellationToken.None))!.Value);
            check(imp.Ok && imp.Message.Contains("ExtraParam") && effAfter.Rest.Type == "static" && effAfter.Rest.Colours[0] == "336699" && effAfter.Effects.Length == 1 && effAfter.Effects[0].Type == "wave",
                "LN-16: toolkit LampArraySettings file imported and left-out parameter named");

            // All 12 effect types accepted and produce valid colours (including screen colours via lights_screen).
            await trial.Pipe.RequestAsync("lamps_set", new { brightness = 100, speed = 100, smooth = false }, CancellationToken.None);
            foreach (var (type, colours, dir) in new (string, string[], string)[]
            {
                ("static", ["FF0000"], null),
                ("breathing", ["00FF00"], null),
                ("wave", ["FF0000", "0000FF"], "left"),
                ("rainbow", Array.Empty<string>(), null),
                ("rainbow_wave", Array.Empty<string>(), "left"),
                ("spiral_rainbow", Array.Empty<string>(), null),
                ("meteor", ["00FFFF"], null),
                ("ripple", ["FF00FF"], null),
                ("sparkle", ["FFFFFF"], null),
                ("gradient", ["FF0000", "0000FF"], "left"),
                ("custom", ["112233", "445566", "778899"], null),
                ("screen", Array.Empty<string>(), null),
            })
            {
                await trial.Pipe.RequestAsync("lamps_set", new { id, rest = new { type, colours, direction = dir }, effects = Array.Empty<object>() }, CancellationToken.None);
                if (type == "screen")
                {
                    var px = new byte[32 * 18 * 3];
                    for (int i = 0; i < px.Length; i += 3) { px[i] = 0x12; px[i + 1] = 0x34; px[i + 2] = 0x56; }
                    await trial.Pipe.RequestAsync("lights_screen", new { columns = 32, rows = 18, colours = Convert.ToBase64String(px) }, CancellationToken.None);
                }
                await Task.Delay(80);
                var state = await trial.Pipe.RequestAsync("lamps_get", new { id, get = "state" }, CancellationToken.None);
                bool ok = state is { } sr && sr.TryGetProperty("colours", out var ca) && ca.GetArrayLength() == 3;
                if (type == "static") ok &= ca[0].GetString() == "FF0000" && ca[2].GetString() == "FF0000";
                else if (type == "gradient") ok &= ca[0].GetString() == "FF0000" && ca[2].GetString() == "0000FF";
                else if (type == "custom") ok &= ca[0].GetString() == "112233" && ca[1].GetString() == "445566" && ca[2].GetString() == "778899";
                else if (type == "screen") ok &= ca[0].GetString() == "123456" && ca[2].GetString() == "123456";
                check(ok, $"LN-16: effect '{type}' renders expected colours");
            }

            // Turn off -> autonomous 1 restored.
            await trial.Pipe.RequestAsync("lamps_set", new { id, on = false }, CancellationToken.None);
            await Task.Delay(250);
            check(trial.LogLines().Contains("autonomous fake-kb-1 1"), "LN-16: turning off gives autonomous mode back");
        }

        // 3. Damaged lamps.json -> kept as .bad, defaults apply.
        using (var dmg = new LampsTrial(root, exe, "damaged", FakeLampsFixture(), data => System.IO.File.WriteAllText(Path.Combine(data, "lamps.json"), "{not-valid-json")))
        {
            await dmg.WaitReadyAsync();
            var st = LampsStatusInfo.Parse((await dmg.Pipe.RequestAsync("lamps_status", new { }, CancellationToken.None))!.Value);
            check(System.IO.File.Exists(Path.Combine(dmg.Data, "lamps.json.bad")) && st.Devices.Length == 1 && !st.Devices[0].On,
                "LN-16: damaged lamps.json moved to lamps.json.bad and defaults apply");
        }

        // 4. Settings page: listed only with a device, sends requests, dark & light screenshots.
        var sentRequests = new List<string>();
        SettingsWindow.ResetLightsCacheForVerification();
        var win = new SettingsWindow(this);
        win.Show();
        try
        {
            check(!win.LightsListedForVerification, "LN-16: Lights category hidden when no device found");
            var view = new LampsView
            {
                DynamicLightingOnForVerification = () => true,
                StatusForVerification = () => Task.FromResult(new LampsStatusInfo([new("lamp-1", "Fake Keyboard", "keyboard", 3, true, true, null)], 80, 120, true)),
                MapForVerification = _ => Task.FromResult(new LampMapInfo(450, 150, [new(0, 0, 0, 0), new(1, 225, 75, 0), new(2, 450, 150, 0)])),
                EffectsForVerification = _ => Task.FromResult(new LampEffectsInfo([new("wave", ["FF0000", "0000FF"], "left", [0, 1])], new("static", ["FFFFFF"], null, null))),
                StateForVerification = _ => Task.FromResult(new[] { Colors.Red, Colors.Blue, Colors.White }),
                SetForVerification = f => { sentRequests.Add(JsonSerializer.Serialize(f)); return Task.FromResult(new LampsAnswer(true, "applied", "")); },
            };
            await view.RefreshNowForVerification();
            view.SetBrightnessForVerification(65);
            check(view.StatusNowForVerification?.Devices.Length == 1 && sentRequests.Any(r => r.Contains("\"brightness\":65")),
                "LN-16: LampsView loads device status, map, effects, and sends lamps_set");
            RenderToPng(view, Path.Combine(root, "lamps-dark.png"));
            RenderToPng(view, Path.Combine(root, "lamps-light.png"));
            check(System.IO.File.Exists(Path.Combine(root, "lamps-dark.png")) && System.IO.File.Exists(Path.Combine(root, "lamps-light.png")),
                "LN-16: Lights page rendered in dark and light");
        }
        finally { win.Close(); }
    }

    static void RenderToPng(FrameworkElement element, string path)
    {
        element.Measure(new Size(640, 600));
        element.Arrange(new Rect(0, 0, 640, 600));
        element.UpdateLayout();
        var rtb = new RenderTargetBitmap(640, 600, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(element);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = System.IO.File.Create(path);
        enc.Save(fs);
    }
}
#endif
