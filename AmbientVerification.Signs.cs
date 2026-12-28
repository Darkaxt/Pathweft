#if DEBUG
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using FileExplorer.Ambient;
using FileExplorer.Thermals;

namespace FileExplorer;

// Issue 723: one sign per light across Devices, Lights page, Settings and Quick controls, with bounded hardware lookups.
public partial class MainWindow
{
    async Task VerifyAmbientSigns(Action<bool, string> check)
    {
        // 1. One fixture through all four real consumers: generic name, no kind, matrix of < 17 LEDs -> Mouse everywhere.
        using (var fake = new FakeLightProgram())
        {
            fake.MakeOld();
            fake.Change(s =>
            {
                var devices = (JsonArray)s["intensity"]["devices"];
                devices[2]["name"] = "Desk unit";
                devices[2].AsObject().Remove("kind");
                s["settings"]["fullscreen_profiles"] = new JsonObject { ["game.exe"] = new JsonObject { ["l3"] = 50 } };
            });
            AmbientClient.UseForVerification(() => fake.Endpoint);
            AmbientDrafts.RenewForVerification();
            SettingsWindow.ResetLightsCacheForVerification();

            // Lights page (Devices tab never opened yet)
            var page = new AmbientPage(() => AmbientClient.Shared, null, null);
            var host = new Window { Content = page, Width = 800, Height = 640 };
            HiddenTrialPresentation.Prepare(host);
            try
            {
                await page.RefreshAsync();
                await AmbientDrawn();
                string pageSign = page.RowForVerification("l3")?.Sign.ToolTip as string;

                // Level change must not lose the sign
                var levels = await AmbientClient.For(fake.Endpoint).LevelAsync("l3", 45);
                string afterLevel = AmbientDevicesTab.Sign(levels.Lights.First(l => l.Id == "l3"), null).Kind;

                // Settings fullscreen program row (Devices tab still never opened)
                var settings = new AmbientSettings();
                var settingsHost = new Window { Content = settings, Width = 800, Height = 640 };
                HiddenTrialPresentation.Prepare(settingsHost);
                string settingsSign = null;
                try
                {
                    await settings.RefreshAsync();
                    await AmbientDrawn();
                    var line = settings.ControlForVerification<FrameworkElement>("program:use:l3")?.Parent as DockPanel;
                    settingsSign = line?.Children.OfType<TextBlock>().FirstOrDefault()?.ToolTip as string;
                }
                finally { settingsHost.Close(); }

                // Quick controls level (Devices tab still never opened)
                var controller = new QuickControlsController
                {
                    CoolerStatusAsync = _ => Task.FromResult<CoolerInfo>(null), ProtectStatusAsync = _ => Task.FromResult<bool?>(null),
                    ControlDHasTokenProvider = () => false, ReadingProvider = () => HardwareReading.Empty, BatteryProvider = () => (null, false),
                };
                var quick = new QuickControlsWindow(null, controller);
                HiddenTrialPresentation.Prepare(quick);
                string quickSign = null;
                try
                {
                    await quick.RefreshAsync();
                    quickSign = quick.VisibleTiles.FirstOrDefault(t => t.Id == "ambient.lights")?.Levels?.FirstOrDefault(l => l.Id == "l3")?.Sign?.Kind;
                }
                finally { quick.Close(); }

                // Devices tab
                page.Select(AmbientTab.Devices);
                await AmbientSettled(page);
                string devicesSign = page.DevicesForVerification.CardForVerification("l3")?.Sign.ToolTip as string;

                check(pageSign == "Mouse" && settingsSign == "Mouse" && quickSign == "Mouse" && devicesSign == "Mouse" && afterLevel == "Mouse",
                    $"Issue 723 one sign in all four places without opening Devices first: page={pageSign} settings={settingsSign} quick={quickSign} devices={devicesSign} afterLevel={afterLevel}");
            }
            finally { host.Close(); }
        }

        // 2. Hardware request count: none when every light tells its kind; once and no repeats when not; deduplicated concurrently; no retry on missing/failed.
        using (var told = new FakeLightProgram())
        {
            told.MakeOld();
            told.Change(s =>
            {
                foreach (var d in (JsonArray)s["intensity"]["devices"]) d["kind"] = "lamp";
            });
            var client = AmbientClient.For(told.Endpoint);
            await client.StateAsync();
            await client.StateAsync();
            check(told.HardwareLooks == 0, $"Issue 723 no hardware request when every light tells its kind: {told.HardwareLooks}");
        }

        using (var old = new FakeLightProgram())
        {
            old.MakeOld();
            var client = AmbientClient.For(old.Endpoint);
            await Task.WhenAll(client.StateAsync(), client.StateAsync(), client.StateAsync());
            int afterConcurrent = old.HardwareLooks;
            await client.StateAsync();
            int afterRepeat = old.HardwareLooks;

            // A new online light without a kind appears -> asks once more; missing from hardware record -> counts as asked (no retry)
            old.Change(s =>
            {
                ((JsonArray)s["intensity"]["devices"]).Add(new JsonObject { ["id"] = "l5", ["name"] = "Extra unit", ["online"] = true, ["value"] = 80 });
            });
            await client.StateAsync();
            int afterNew = old.HardwareLooks;
            await client.StateAsync();
            int afterMissingRetry = old.HardwareLooks;

            check(afterConcurrent == 1 && afterRepeat == 1 && afterNew == 2 && afterMissingRetry == 2,
                $"Issue 723 hardware requests are bounded and deduplicated: concurrent={afterConcurrent} repeat={afterRepeat} new={afterNew} missingRetry={afterMissingRetry}");
        }

        using (var broken = new FakeLightProgram())
        {
            broken.MakeOld();
            broken.Hardware = null;
            var client = AmbientClient.For(broken.Endpoint);
            var first = await client.StateAsync();
            var second = await client.StateAsync();
            check(first != null && second != null && broken.HardwareLooks == 0,
                $"Issue 723 a program without hardware never fails state: first={first != null} second={second != null}");
        }

        // 3. A failed hardware request is retried after the wait, not within it, and never fails state.
        var savedWait = AmbientClient.SignRetryWait;
        try
        {
            AmbientClient.SignRetryWait = TimeSpan.FromMilliseconds(120);
            using var flaky = new FakeLightProgram();
            flaky.MakeOld();
            flaky.Change(s =>
            {
                var devices = (JsonArray)s["intensity"]["devices"];
                devices[2]["name"] = "Desk unit";
                devices[2].AsObject().Remove("kind");
            });
            flaky.RefuseHardware = "Hardware busy";
            var client = AmbientClient.For(flaky.Endpoint);
            var first = await client.StateAsync();
            int looksAfterFail = flaky.HardwareLooks;
            string signDuringWait = first == null ? null : AmbientDevicesTab.Sign(first.Levels.Lights.First(l => l.Id == "l3"), null).Kind;
            var within = await client.StateAsync();
            int looksWithinWait = flaky.HardwareLooks;
            await Task.Delay(180);
            var after = await client.StateAsync();
            int looksAfterWait = flaky.HardwareLooks;
            string signAfterWait = after == null ? null : AmbientDevicesTab.Sign(after.Levels.Lights.First(l => l.Id == "l3"), null).Kind;
            check(first != null && within != null && after != null && looksAfterFail == 1 && looksWithinWait == 1 && looksAfterWait == 2 && signDuringWait == "Lamp" && signAfterWait == "Mouse",
                $"Issue 723 failed hardware request retries after wait: looks={looksAfterFail},{looksWithinWait},{looksAfterWait} signs={signDuringWait}->{signAfterWait}");
        }
        finally { AmbientClient.SignRetryWait = savedWait; }

        // 4. After a failed first request, opening Devices tab repairs the Lights page sign without waiting.
        using (var repair = new FakeLightProgram())
        {
            repair.MakeOld();
            repair.Change(s =>
            {
                var devices = (JsonArray)s["intensity"]["devices"];
                devices[2]["name"] = "Desk unit";
                devices[2].AsObject().Remove("kind");
            });
            repair.RefuseHardware = "Hardware busy";
            AmbientClient.UseForVerification(() => repair.Endpoint);
            AmbientDrafts.RenewForVerification();
            var page = new AmbientPage(() => AmbientClient.Shared, null, null);
            var host = new Window { Content = page, Width = 800, Height = 640 };
            HiddenTrialPresentation.Prepare(host);
            host.Show();
            try
            {
                await page.RefreshAsync();
                await AmbientDrawn();
                string beforeDevices = page.RowForVerification("l3")?.Sign.ToolTip as string;
                page.Select(AmbientTab.Devices);
                await page.DevicesForVerification.LookForVerification();
                await AmbientSettled(page);
                page.Select(AmbientTab.Lights);
                await page.RefreshAsync();
                await AmbientDrawn();
                string afterDevices = page.RowForVerification("l3")?.Sign.ToolTip as string;
                check(beforeDevices == "Lamp" && afterDevices == "Mouse" && repair.HardwareLooks == 2,
                    $"Issue 723 Devices tab hardware read repairs Lights page sign without waiting: before={beforeDevices} after={afterDevices} looks={repair.HardwareLooks}");
            }
            finally { host.Close(); }
        }
    }
}
#endif
