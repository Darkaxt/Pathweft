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
            // #467: changing the number in one place and the mode in the other does not overwrite either field.
            page.ChooseForVerification(null, "6");
            settings.ChooseForVerification(1, null);
            check(await Both("By speed", "Until 25 MB/s") && client.ReadSettings() is { MaxConcurrent: 6, ConcurrentBelowKbps: 25600 }, "DL-48 changing number in one place and mode in the other keeps both: " + Shown());
            page.ChooseForVerification(0, null);
            await Both("By number", "6");

            // #467: a value changed while a save runs is not lost.
            var held = new DownloadsSettings { MaxConcurrent = 5, ConcurrentBelowKbps = 0 };
            var gate = new TaskCompletionSource<bool>();
            var firstStarted = new TaskCompletionSource<bool>();
            int calls = 0;
            DownloadsAtOnce slowA = null, slowB = null;
            slowA = new(() => Task.FromResult(new DownloadsSettings { MaxConcurrent = held.MaxConcurrent, ConcurrentBelowKbps = held.ConcurrentBelowKbps }), async change =>
            {
                if (Interlocked.Increment(ref calls) == 1) { firstStarted.TrySetResult(true); await gate.Task; }
                change(held);
                return true;
            });
            slowB = new(() => Task.FromResult(new DownloadsSettings { MaxConcurrent = held.MaxConcurrent, ConcurrentBelowKbps = held.ConcurrentBelowKbps }), change =>
            {
                change(held);
                return Task.FromResult(true);
            });
            slowA.Show(held);
            slowB.Show(held);
            slowA.ChooseForVerification(null, "8");
            await firstStarted.Task;
            slowB.ChooseForVerification(1, null);
            gate.TrySetResult(true);
            bool bothKept = await WaitUntilAsync(() => Task.FromResult(held.MaxConcurrent == 8 && held.ConcurrentBelowKbps > 0), TimeSpan.FromSeconds(5));
            check(bothKept, $"DL-48 a value changed while a save runs is not lost (max={held.MaxConcurrent}, kbps={held.ConcurrentBelowKbps})");

            using (new FileStream(client.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                page.ChooseForVerification(null, "2");
                bool told = await WaitUntilAsync(() => Task.FromResult(!string.IsNullOrEmpty(panel.DownloadsMessageForVerification)), TimeSpan.FromSeconds(15));
                check(told && await Both("By number", "6"), $"DL-48 a choice that could not be saved says so and does not stay: {panel.DownloadsMessageForVerification}; {Shown()}");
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
            // Changing number -> speed starts nothing by the old number.
            client.UpdateSettings(s => (s.MaxConcurrent, s.ConcurrentBelowKbps) = (3, 0));
            await Task.Delay(2500);
            // Each gives about 128 KB/s, so two of them pass 200 KB/s.
            client.UpdateSettings(s => s.ConcurrentBelowKbps = 200);
            await panel.AtOnceForVerification.LoadAsync();
            check(panel.AtOnceForVerification.ShownForVerification == ("By speed", "Until 200 KB/s"), "DL-48 a speed of one's own is among the choices: " + panel.AtOnceForVerification.ShownForVerification);
            await Task.Delay(2500);
            for (int i = 0; i < 4; i++)
                gids.Add(await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/atonce/{i}.bin", new Dictionary<string, string> { ["dir"] = outDir, ["split"] = "1" }));
            await Task.Delay(5000);
            int first = await Running();
            bool second = await WaitUntilAsync(async () => await Running() == 2, TimeSpan.FromSeconds(20));
            await panel.RefreshDownloadsAsync();
            await Picture(window, Path.Combine(pictures, "downloads-at-once.png"));
            await Task.Delay(14000); // longer than the wait after a start
            int stays = await Running();
            check(first == 1 && second && stays == 2, $"DL-48 by speed one starts (not the old number), a second while it is too slow alone, and no third once both reach the speed ({first}, {second}, {stays})");

            // Two small ones by hand, one of them paused: both come, and what ran and what waited stays as it was.
            async Task<string[]> With(string status) => [.. ((await client.ListAllAsync()) ?? []).Where(i => gids.Contains(i.Gid) && i.Status == status).Select(i => i.Gid)];
            async Task<bool> Select(params string[] ids)
            {
                var list = panel.DownloadsListForVerification;
                return await WaitUntilAsync(async () =>
                {
                    await panel.RefreshDownloadsAsync();
                    list.SelectedItems.Clear();
                    foreach (var row in list.Items.OfType<DownloadRow>().Where(r => ids.Contains(r.Gid) && (r.Item.Status is "waiting" or "paused")).ToArray()) list.SelectedItems.Add(row);
                    return list.SelectedItems.Count == ids.Length;
                }, TimeSpan.FromSeconds(10));
            }
            string[] ran = await With("active"), waited = await With("waiting");
            string[] small = new string[2];
            for (int i = 0; i < 2; i++)
            {
                small[i] = await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/small.bin", new Dictionary<string, string> { ["dir"] = outDir, ["out"] = $"atonce-small{i}.bin", ["pause"] = i == 0 ? "true" : "false" });
                gids.Add(small[i]);
            }
            bool chosen = await Select(small);
            await panel.ForceStartSelectedAsync();
            bool bothCame = await WaitUntilAsync(async () => (await With("complete")).Intersect(small).Count() == 2, TimeSpan.FromSeconds(20));
            await Task.Delay(5000);
            check(chosen && bothCame && (await With("active")).Order().SequenceEqual(ran.Order()) && (await With("waiting")).SequenceEqual(waited),
                $"DL-48 by speed Force start brings a paused and a waiting one, and nothing takes their places while the others are fast enough (selected {chosen}, came {bothCame}, {ran.Length} running before, {(await With("active")).Length} after)");

            panel.AtOnceForVerification.ChooseForVerification(0, null);
            bool three = await WaitUntilAsync(async () => await Running() == 3, TimeSpan.FromSeconds(12));
            check(three, $"DL-48 back to a number, that many run ({await Running()})");

            // #473: by number, Force start does nothing and says so when the engine's number cannot be read.
            string[] stillWaiting = await With("waiting"), running = await With("active");
            bool found = stillWaiting.Length > 0 && await Select(stillWaiting[0]);
            string earlier = panel.DownloadsMessageForVerification;
            client.SilentForVerification = m => m == "aria2.getGlobalOption";
            try { await panel.ForceStartSelectedAsync(); } finally { client.SilentForVerification = null; }
            string saidSo = panel.DownloadsMessageForVerification;
            check(found && !string.IsNullOrEmpty(saidSo) && saidSo != earlier && (await With("waiting")).SequenceEqual(stillWaiting) && (await With("active")).Order().SequenceEqual(running.Order()),
                $"DL-48 Force start by number changes nothing and says so when the engine does not tell its number (a waiting one {found}): {saidSo}");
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
