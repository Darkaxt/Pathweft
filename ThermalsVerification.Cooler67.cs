#if DEBUG
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileExplorer.Thermals;

namespace FileExplorer;

public partial class MainWindow
{
    async Task VerifyCooler67(CoolingView cooling, string data, Action<bool, string> check)
    {
        var settings = CoolerSettingsForVerification;
        var initial = (await CoolerStatusNow())?.Config;
        check(initial != null, "THERM-45/46 Cooling has settings from the fake service");
        if (initial == null) return;
        int[][] Bands((int MinTemp, int Preset)[] rows) => rows.Select(x => new[] { x.MinTemp, x.Preset }).ToArray();
        Task<CoolerAnswer> Set(object patch) => CoolerClient.SetAsync(patch, CancellationToken.None);
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string unplugged = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(data))!, "cooler-frames.log.unplugged");
        string export = Path.Combine(data, "cooler-diagnostics-verify.zip");
        try
        {
            await Set(new { lights = "smart_temp", bands = new[] { new[] { 0, 1 }, new[] { 70, 2 } }, band_hysteresis = 2 });
            await settings.RefreshAsync();
            int requests = settings.LightRequestsForVerification;
            settings.LightBandFromForVerification(1).Text = "74";
            settings.HysteresisForVerification.SelectedIndex = 4;
            await Set(new { brightness = initial.Brightness == 60 ? 65 : 60 });
            await settings.RefreshAsync();
            check(settings.LightBandsForVerification is [_, (74, 2)] && settings.HysteresisForVerification.SelectedIndex == 4,
                "THERM-45 refresh leaves the edited band and hysteresis in the draft");
            Click(settings.DiscardLightsForVerification);
            check(settings.LightRequestsForVerification == requests && settings.LightBandsForVerification is [_, (70, 2)]
                && settings.HysteresisForVerification.SelectedIndex == 2 && (await CoolerStatusNow())?.Config?.Bands is [_, (70, 2)],
                "THERM-45 Discard restores the saved lights without sending a change");
            Click(settings.AddBandForVerification);
            check(settings.LightBandsForVerification is [_, (70, 2), (75, 2)], "THERM-45 Add band copies the last preset and starts five degrees higher");
            Click(settings.RemoveBandForVerification(1));
            check(settings.LightBandsForVerification is [(0, 1), (75, 2)], "THERM-45 Remove removes the chosen band but keeps the zero band");
            settings.HysteresisForVerification.SelectedIndex = 4;
            await settings.ApplyLightsForVerification();
            var saved = (await CoolerStatusNow())?.Config;
            check(settings.LightRequestsForVerification == requests + 1 && saved is { BandHysteresis: 4, Bands: [(0, 1), (75, 2)] },
                "THERM-45 Apply sends one patch with the edited bands and hysteresis, both reported by the fake service");
            settings.LightModeForVerification.SelectedIndex = Array.FindIndex(CoolerClient.Lights, x => x.Id == "rotation");
            Click(settings.PaletteForVerification(0));
            check(settings.LightColoursForVerification is ["FF0080", "00FFFF", "8000FF"] && settings.LightRequestsForVerification == requests + 1,
                "THERM-45 Neon fills the draft swatches without sending");
            Click(settings.DiscardLightsForVerification);
            settings.LoadEmptyPaletteForVerification();
            settings.LightModeForVerification.SelectedIndex = Array.FindIndex(CoolerClient.Lights, x => x.Id == "off");
            await settings.ApplyLightsForVerification();
            check((await CoolerStatusNow())?.Config is { Lights: "off", Colours: ["FF0000", "00FF00", "0080FF"] },
                "THERM-45 an empty status palette does not prevent applying Off; the service saves a valid palette");
            VerifyCooler67PreviewAndHints(check);

            await Set(new { enabled = true });
            bool healthy = await UntilTrue(async () =>
            {
                await cooling.RefreshAsync();
                return cooling.InfoForVerification is { Connected: true, SampleReady: true, LightTemp: not null } i && string.IsNullOrEmpty(i.SensorError);
            }, 12000);
            check(healthy && !cooling.ConnectionGuideForVerification, "THERM-46 Connection guide is hidden with a healthy sample");
            File.WriteAllText(unplugged, "");
            bool offline = await UntilTrue(async () =>
            {
                await cooling.RefreshAsync();
                return cooling.InfoForVerification?.State == "no_device";
            }, 12000);
            check(offline && cooling.ConnectionGuideForVerification, "THERM-46 Connection guide is shown when the fake cooler is offline");
            await cooling.ReconnectForVerification();
            check(cooling.ResultForVerification is { } retry && (retry.Contains("No cooler was found", StringComparison.OrdinalIgnoreCase)
                || retry.Contains("Fake cooler: unplugged.", StringComparison.OrdinalIgnoreCase)),
                "THERM-46 Reconnect reports the fake service's refusal while the cooler is unplugged: " + cooling.ResultForVerification);
            await cooling.TestTemperatureForVerification();
            check(cooling.ResultForVerification?.StartsWith("Temperature test: ", StringComparison.Ordinal) == true,
                "THERM-46 Test temperature returns a sample and source from the fake service: " + cooling.ResultForVerification);
            await settings.RefreshAsync();
            settings.DiagnosticsPathForVerification = () => export;
            await settings.ExportDiagnosticsForVerification();
            bool exported = false;
            if (File.Exists(export))
            {
                using var zip = ZipFile.OpenRead(export);
                if (zip.GetEntry("diagnostics.json") is { } json)
                {
                    using var stream = json.Open();
                    using var document = JsonDocument.Parse(stream);
                    var metadata = document.RootElement;
                    exported = new[] { "app_version", "service_version", "windows_version", "cooler_state", "model", "settings" }.All(k => metadata.TryGetProperty(k, out _))
                        && HasOnlyDiagnosticSettings(metadata.GetProperty("settings")) && zip.GetEntry("service.log") != null;
                }
            }
            check(exported, "THERM-46 export writes diagnostics and the service log without identity fields in the settings");
            File.Delete(export);
            settings.DiagnosticsPathForVerification = () => null;
            await settings.ExportDiagnosticsForVerification();
            check(!File.Exists(export) && settings.ResultForVerification == "Diagnostics package exported", "THERM-46 cancelling the Save dialog writes nothing and leaves the previous result");

            await settings.KeepSettingsForVerification(false);
            bool follows = (await CoolerStatusNow())?.Config?.FollowCoolerButton == true;
            await settings.KeepSettingsForVerification(true);
            check(follows && (await CoolerStatusNow())?.Config?.FollowCoolerButton == false,
                "THERM-46 Keep settings after reconnect sends the inverse Follow the cooler's button value in both directions");

            // THERM-47: the switch off sends off and hides the timing row; on sends the shown timing; the timing changes it.
            await settings.StartStopForVerification(false, null);
            string stopOff = (await CoolerStatusNow())?.Config?.SmartStartStop;
            bool rowHidden = !settings.StartStopRowShownForVerification;
            await settings.StartStopForVerification(true, null);
            string stopOn = (await CoolerStatusNow())?.Config?.SmartStartStop;
            bool rowShown = settings.StartStopRowShownForVerification;
            await settings.StartStopForVerification(null, "delayed");
            string stopDelayed = (await CoolerStatusNow())?.Config?.SmartStartStop;
            check(stopOff == "off" && rowHidden && stopOn is "immediate" or "delayed" && rowShown && stopDelayed == "delayed",
                $"THERM-47 Smart start/stop is a switch: off sends off and hides Stops, on sends the shown timing and shows Stops, Delayed is sent: {stopOff} {stopOn} {stopDelayed}");

            // The detached settings view still has an offline snapshot when some other view deliberately disconnects.
            await settings.RefreshAsync();
            await Set(new { connection = "disconnect" });
            File.Delete(unplugged);
            await settings.ReconnectForVerification();
            bool refused = settings.ResultForVerification?.Contains("disconnected on purpose", StringComparison.OrdinalIgnoreCase) == true
                && (await CoolerStatusNow())?.State == "disconnected";
            await Set(new { connection = "connect" });
            check(refused && (await CoolerStatusNow())?.Connected == true,
                "THERM-46 a stale guide retry cannot undo a deliberate Disconnect, but explicit Connect can");
        }
        finally
        {
            settings.DiagnosticsPathForVerification = null;
            File.Delete(unplugged);
            await Set(new { enabled = initial.Enabled, lights = initial.Lights, light_speed = initial.LightSpeed, brightness = initial.Brightness,
                colours = initial.Colours, bands = Bands(initial.Bands), band_hysteresis = initial.BandHysteresis, follow_cooler_button = initial.FollowCoolerButton,
                smart_start_stop = initial.SmartStartStop });
        }
    }

    static bool HasOnlyDiagnosticSettings(JsonElement json)
    {
        static bool ExactKeys(JsonElement obj, params string[] keys) => obj.ValueKind == JsonValueKind.Object
            && obj.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(keys.Order());
        return ExactKeys(json, "enabled", "mode", "gear", "gear_levels", "gear_rpm", "fixed_rpm", "temp_source", "lights", "light_speed",
            "brightness", "colours", "bands", "band_hysteresis", "gear_light", "power_on_start", "smart_start_stop", "suspend_turn_off",
            "follow_cooler_button", "laptop_follow", "read_gpu", "update_seconds", "samples", "tuning", "schedule", "profiles")
            && ExactKeys(json.GetProperty("profiles"), "count", "active_index")
            && ExactKeys(json.GetProperty("schedule"), "enabled", "rule_count")
            && json.GetProperty("bands").EnumerateArray().All(b => ExactKeys(b, "min_temp", "preset"))
            && json.GetProperty("gear_levels").EnumerateObject().All(p => p.Name is "quiet" or "standard" or "performance" or "extreme")
            && json.GetProperty("tuning").EnumerateObject().All(p => p.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False);
    }

    static void VerifyCooler67PreviewAndHints(Action<bool, string> check)
    {
        string[] palette = ["FF0000", "00FF00", "0000FF"];
        Color[] At(string mode, long ms = 0, int brightness = 100) => LightStripPreview.SampleForVerification(mode, "fast", brightness, palette, 2, ms);
        check(At("single", brightness: 50).All(c => c == Color.FromRgb(127, 0, 0))
            && At("multi") is [var a, var b, var c, var d, var e, var f] && a == Colors.Red && b == Colors.Lime && c == Colors.Blue && a == d && b == e && c == f
            && At("rotation", 500).SequenceEqual(new[] { Colors.Lime, Colors.Blue, Colors.Black, Colors.Black, Colors.Black, Colors.Red })
            && At("smart_temp", 0, 0).SequenceEqual(new[] { Colors.Yellow, Color.FromRgb(255, 255, 63), Colors.White, Colors.Yellow, Color.FromRgb(255, 255, 63), Colors.White }),
            "THERM-45 preview renders single, multi, rotation and the temperature preset's six LEDs, including brightness scaling");
        var expected = new (int? Code, string Text)[] { (null, "Waiting for the cooler to report its top speed"), (2, "2,760 RPM"), (3, "2,760 RPM"),
            (0xA, "2,760 RPM"), (4, "3,300 RPM"), (0xC, "3,300 RPM"), (6, "4,000 RPM"), (0xE, "4,000 RPM"), (0xF, "unknown top-speed code F") };
        foreach (var (code, text) in expected)
            check(CoolerClient.PowerHint(code, true, "BS3 Pro")?.Contains(text, StringComparison.Ordinal) == true && string.IsNullOrEmpty(CoolerClient.PowerHint(code, false, "BS3 Pro")),
                "THERM-46 Pro cooler power hint: " + text);
        check(new[] { "BS2", "BS3" }.All(model => expected.All(x => CoolerClient.PowerHint(x.Code, true, model) == "This model's maximum fan speed is 3,300 RPM.")),
            "THERM-46 the non-Pro model ceiling overrides all raw power codes");
    }
}
#endif
