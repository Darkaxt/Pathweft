#if DEBUG
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

// DL-48: how many downloads run at once, by number or by speed, set on the Downloads page and in Settings.
internal static partial class DownloadsVerification
{
    /// The Downloads page in a window that is only drawn.
    static (PerformancePanel Panel, Window Window) DownloadsPageShown(DownloadsClient client)
    {
        var panel = new PerformancePanel { DownloadsClientInstance = client };
        panel.BuildDownloadsForVerification();
        var page = panel.DownloadsPageForVerification;
        (page.Parent as Panel)?.Children.Remove(page);
        var window = new Window { Width = 1500, Height = 620 };
        HiddenTrialPresentation.Prepare(window);
        window.Content = new Grid { Background = MainWindow.Tint(), Children = { page } };
        window.Show();
        return (panel, window);
    }

    /// One stored value behind the page and Settings: what is chosen in one is shown in the other.
    static async Task AtOnceInBothPlacesAsync(DownloadsClient client, DownloadsSettingsView view, Action<bool, string> check)
    {
        var (panel, window) = DownloadsPageShown(client);
        try
        {
            DownloadsAtOnce page = panel.AtOnceForVerification, settings = view.AtOnceForVerification;
            Task<bool> Both(string mode, string value) => WaitUntilAsync(() => Task.FromResult(page.ShownForVerification == (mode, value) && settings.ShownForVerification == (mode, value)), TimeSpan.FromSeconds(5));
            string Shown() => $"page {page.ShownForVerification}, Settings {settings.ShownForVerification}";
            check(await Both("By number", "4") && page.ValuesForVerification.Length == 16, "DL-48 the page and Settings show the stored number: " + Shown());
            page.ChooseForVerification(null, "7");
            check(await Both("By number", "7") && client.ReadSettings() is { MaxConcurrent: 7, ConcurrentBelowKbps: 0 }, "DL-48 a number chosen on the page is saved and Settings shows it: " + Shown());
            settings.ChooseForVerification(1, null);
            check(await Both("By speed", "Until 5 MB/s") && client.ReadSettings() is { MaxConcurrent: 7, ConcurrentBelowKbps: 5120 }, "DL-48 By speed chosen in Settings is saved and the page shows it: " + Shown());
            page.ChooseForVerification(null, "Until 25 MB/s");
            check(await Both("By speed", "Until 25 MB/s") && client.ReadSettings().ConcurrentBelowKbps == 25600, "DL-48 another speed chosen on the page: " + Shown());
            using (var stored = JsonDocument.Parse(File.ReadAllText(client.SettingsPath)))
                check(stored.RootElement.GetProperty("concurrent_below_kbps").GetInt32() == 25600 && stored.RootElement.GetProperty("unknown_future_field").GetProperty("keep").GetBoolean(), "DL-48 the speed is in the file the service reads, and the rest of it is kept");
            page.ChooseForVerification(0, null);
            check(await Both("By number", "7") && client.ReadSettings() is { MaxConcurrent: 7, ConcurrentBelowKbps: 0 }, "DL-48 By number again has the number from before: " + Shown());
            using (new FileStream(client.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                page.ChooseForVerification(null, "2");
                bool told = await WaitUntilAsync(() => Task.FromResult(!string.IsNullOrEmpty(panel.DownloadsMessageForVerification)), TimeSpan.FromSeconds(15));
                check(told && await Both("By number", "7"), $"DL-48 a choice that could not be saved says so and does not stay: {panel.DownloadsMessageForVerification}; {Shown()}");
            }
        }
        finally { window.Close(); }
    }

    /// The service does it: a further one starts only while all together are too slow, and going back to a number is in force at once.
    static async Task RunAtOnceAsync(DownloadsClient client, string profile, int fixturePort, string pictures, Action<bool, string> check)
    {
        string outDir = Path.Combine(profile, "atonce-out");
        Directory.CreateDirectory(outDir);
        var before = client.ReadSettings();
        var (panel, window) = DownloadsPageShown(client);
        var gids = new List<string>();
        try
        {
            async Task<int> Running() => ((await client.ListAllAsync()) ?? []).Count(i => gids.Contains(i.Gid) && i.Status == "active");
            async Task<string> EngineNumber() => (await client.GetGlobalOptionAsync()) is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty("max-concurrent-downloads", out var n) ? n.GetString() : null;
            // Each gives about 128 KB/s, so two of them pass 200 KB/s.
            client.UpdateSettings(s => (s.MaxConcurrent, s.ConcurrentBelowKbps) = (3, 200));
            await panel.AtOnceForVerification.LoadAsync();
            check(panel.AtOnceForVerification.ShownForVerification == ("By speed", "Until 200 KB/s"), "DL-48 a speed of one's own is among the choices: " + panel.AtOnceForVerification.ShownForVerification);
            bool alone = await WaitUntilAsync(async () => await EngineNumber() == "1", TimeSpan.FromSeconds(10));
            for (int i = 0; i < 4; i++)
                gids.Add(await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/atonce/{i}.bin", new Dictionary<string, string> { ["dir"] = outDir, ["split"] = "1" }));
            await Task.Delay(5000);
            int first = await Running();
            bool second = await WaitUntilAsync(async () => await Running() == 2, TimeSpan.FromSeconds(20));
            await panel.RefreshDownloadsAsync();
            await Picture(window, Path.Combine(pictures, "downloads-at-once.png"));
            await Task.Delay(14000); // longer than the wait after a start
            int stays = await Running();
            check(alone && first == 1 && second && stays == 2, $"DL-48 by speed one starts, a second while it is too slow alone, and no third once both reach the speed (engine starts with 1: {alone}; {first}, {second}, {stays})");

            panel.AtOnceForVerification.ChooseForVerification(0, null);
            bool three = await WaitUntilAsync(async () => await Running() == 3 && await EngineNumber() == "3", TimeSpan.FromSeconds(12));
            check(three, $"DL-48 back to a number, that many run ({await Running()}, engine {await EngineNumber()})");
        }
        finally
        {
            window.Close();
            foreach (string gid in gids) if (!string.IsNullOrEmpty(gid)) await client.RemoveAndDeleteAsync(gid, deleteFiles: true);
            client.UpdateSettings(s => (s.MaxConcurrent, s.ConcurrentBelowKbps) = (before.MaxConcurrent, before.ConcurrentBelowKbps));
            await Task.Delay(2500); // the service takes changed settings within 2 s
        }
    }
}
#endif
