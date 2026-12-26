#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FakeControlD = FileExplorer.MainWindow.FakeControlD;

namespace FileExplorer;

// DL-32: downloads that need a name Control D blocks, with a made-up site, log and Control D. The blocked names end in .invalid, which
// no DNS server knows.
internal static partial class DownloadsVerification
{
    const string BlockedNames = "blocked-fixture.invalid";

    static async Task RunBlockedAsync(DownloadsClient client, LinksFixture web, string profile, string pictures, Action<bool, string> check)
    {
        string folder = Path.Combine(client.DownloadsDir, "hosts"), outDir = Path.Combine(profile, "blocked-out");
        Directory.CreateDirectory(folder); Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(folder, "blockedfixture.js"), $$"""
            // Made up for the checks.
            host({
              id: "blockedfixture", name: "Blocked fixture", version: 1, domains: ["{{AskingHost}}"],
              async list(url) { return { package: null, files: [{ page: url.href, name: url.path.split("/").pop() + ".bin", size: {{web.Data.Length}}, folder: [], gone: false }], folders: [], links: [] }; },
              async direct(url) {
                const name = url.path.split("/").pop();
                const at = (await pw.get("https://{{AskingHost}}/gate/" + name)).text.trim();
                if (name === "slow") { try { await pw.get(at); } catch (e) { throw pw.retry(5, "Busy"); } }
                return { url: at, headers: {}, connections: 1, name: name + ".bin" };
              },
            });
            """);
        var realTarget = ControlDApi.TokenTarget; var realApi = ControlDApi.ApiBase; var realAnalytics = ControlDApi.AnalyticsBase;
        bool realOn = Settings.ControlD, realManual = ControlDCollector.Manual; string realEndpoint = Settings.ControlDEndpoint;
        using var fake = new FakeControlD();
        ControlDApi.TokenTarget = "Pathweft/ControlD/Test/" + Guid.NewGuid().ToString("N");
        ControlDApi.ApiBase = new Uri(fake.Base + "api/"); ControlDApi.AnalyticsBase = instance => new Uri(fake.Base + "analytics/" + instance + "/");
        ControlDCollector.Manual = true;
        int asked = 0, reviews = 0, pauseAttempts = 0, resumeAttempts = 0;
        client.Blocks.BeforeChangeForVerification = (change, name) =>
        {
            if (change == "pause" && name.StartsWith("slow.", StringComparison.Ordinal) && Interlocked.Increment(ref pauseAttempts) == 1)
                throw new IOException("Simulated pause refusal before dispatch");
            if (change == "resume" && name.StartsWith("ads.", StringComparison.Ordinal) && Interlocked.Increment(ref resumeAttempts) == 1)
                throw new IOException("Simulated resume refusal before dispatch");
        };
        DownloadBlocks.HasAddressForVerification = name => Task.FromResult(name.StartsWith("slow.", StringComparison.Ordinal)
            || name.StartsWith("ads.", StringComparison.Ordinal) && web.Allowed && ++asked > 1);
        ControlDChangeWindow.ShownForVerification = window => { reviews++; web.Allowed = true; return window.ApplyForVerification(); };
        var window = new Window { Width = 1240, Height = 620 };
        try
        {
            RemoteCredentials.Write(ControlDApi.TokenTarget, "Control D", FakeControlD.Token);
            Settings.ControlD = true; Settings.ControlDEndpoint = "fixturehome";
            ControlDCollector.StoreAccount(new("fixture", [new("fixturehome", "Home PC"), new("fixturephone", "Phone")]));
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            ControlDDecision Said(long ago, string endpoint, string name, int action, string trigger, string value) => new((now - ago) * 1000, endpoint, $"{name}.{BlockedNames}", "A", action, trigger, value, "", "", "fixtureprofile");
            using (var store = ControlDStore.Open())
            {
                store.Save((0, "fixturehome", now - 3600, now + 1), [Said(20, "fixturehome", "ads", 0, "filter", "ads_small"), Said(400, "fixturehome", "ads", 1, "default", ""), Said(20, "fixturehome", "mal", 0, "filter", "malware"),
                    Said(20, "fixturehome", "fine", 1, "default", ""), Said(300, "fixturehome", "fine", 0, "filter", "ads_small"), Said(20, "fixturehome", "slow", 0, "service", "example_social"), Said(20, "fixturehome", "plain", 0, "filter", "nrd")], false, now);
                store.Save((0, "fixturephone", now - 3600, now + 1), [Said(20, "fixturephone", "none", 0, "filter", "ads_small")], false, now);
            }
            check(await WaitUntilAsync(async () => (await client.HostsAsync()).Any(h => h.Id == "blockedfixture"), TimeSpan.FromSeconds(15)), "DL-32 the made-up site is there");
            string[] names = ["ads", "mal", "fine", "none", "slow"];
            var (id, found) = await DownloadAdds.LookAsync(client, [string.Join("\n", names.Select(n => $"https://{AskingHost}/f/{n}"))], null);
            await client.AddResolvedAsync(id, found.Links, outDir, subfolders: false, torBox: false);
            string plain = await client.AddUriAsync($"http://plain.{BlockedNames}/plain.bin", new() { ["dir"] = outDir, ["max-tries"] = "1" });

            var panel = new PerformancePanel { DownloadsClientInstance = client };
            panel.BuildDownloadsForVerification();
            var rows = panel.DownloadsListForVerification;
            DownloadRow Row(string name) => rows.Items.OfType<DownloadRow>().FirstOrDefault(r => r.Name == name + ".bin");
            string Text(string name) => Row(name)?.StatusText ?? "";
            async Task<bool> Until(Func<bool> there, int seconds = 30) => await WaitUntilAsync(async () => { await panel.RefreshDownloadsAsync(); return there(); }, TimeSpan.FromSeconds(seconds));
            bool shown = await Until(() => Text("ads").StartsWith("Blocked", StringComparison.Ordinal) && Text("mal").StartsWith("Blocked", StringComparison.Ordinal) && Text("slow").StartsWith("Blocked", StringComparison.Ordinal) && Row("fine")?.Item.Status == "waiting" && Text("fine").Contains("tries again") && Row("none")?.Item.Status == "waiting" && Text("none").Contains("tries again"));
            string all = string.Join("; ", names.Append("plain").Select(n => $"{n}: {Text(n)}"));
            check(shown && Text("ads") == "Blocked by Control D (Filter: Ads small)" && Text("mal") == "Blocked by Control D as malware (Filter: Malware)", "DL-32 a blocked name is named on the row with its filter, malware too: " + all);
            check(Text("fine").StartsWith("Waiting (", StringComparison.Ordinal) && Text("none").StartsWith("Waiting (", StringComparison.Ordinal) && !all.Contains(BlockedNames), "DL-32, DL-46 a name that was allowed last, or that only another device was refused, is not called blocked and is tried again: " + all);
            check(await Until(() => Row("slow")?.Item.Status == "paused") && Volatile.Read(ref pauseAttempts) >= 2,
                $"DL-32 a refused pause is retried and stops the waiting job: {Row("slow")?.Item.Status}, attempts {pauseAttempts}");
            check(await Until(() => Text("plain") == "Blocked by Control D (Filter: New Registered Domains)", 60), "DL-32 a plain link of the engine too: " + Text("plain"));

            int before = names.Sum(web.Gates);
            await Task.Delay(6500); await panel.RefreshDownloadsAsync(); // longer than the five seconds the site named
            check(names.Sum(web.Gates) == before && web.Gates("ads") == 1, $"DL-32 no second request before the rule: {before}, {names.Sum(web.Gates)}");

            Settings.ControlD = false; await panel.RefreshDownloadsAsync();
            check(!Text("ads").StartsWith("Blocked", StringComparison.Ordinal) && Text("ads").Length > 0, "DL-32 with Control D off the row says nothing of a block: " + Text("ads"));
            Settings.ControlD = true;
            check(await Until(() => Text("ads").StartsWith("Blocked", StringComparison.Ordinal)), "DL-32 and with it on it says what blocks it again");

            HiddenTrialPresentation.Prepare(window);
            var page = (FrameworkElement)rows.Parent; (page.Parent as Panel)?.Children.Remove(page); window.Content = new Grid { Background = MainWindow.Tint(), Children = { page } }; window.Show();
            rows.SelectedItem = Row("ads"); await panel.RefreshDownloadsAsync();
            check(panel.AllowShownForVerification, "DL-32 a blocked row offers Allow");
            await Picture(window, Path.Combine(Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") ?? pictures, "downloads-blocked.png"));
            rows.SelectedItem = Row("none"); check(!panel.AllowShownForVerification, "DL-32 another row without an address does not");
            rows.SelectedItem = Row("ads");
            await panel.AllowBlockedDownloadAsync();
            (int Do, int Status, int? Group, string Comment) rule; lock (fake.Rules) fake.Rules.TryGetValue("ads." + BlockedNames, out rule);
            check(reviews == 1 && fake.Writes == 1 && rule is { Do: 1, Status: 1 } && Text("ads") == "Allowed in Control D, waiting for the new address" && web.Gates("ads") == 1, $"DL-32 Allow opens the review for that name, and the row waits for its address: {reviews}, {fake.Writes}, {Text("ads")}, {web.Gates("ads")}");
            string arrived = Path.Combine(outDir, "ads.bin");
            check(await Until(() => File.Exists(arrived) && !File.Exists(arrived + ".aria2") && File.ReadAllBytes(arrived).AsSpan().SequenceEqual(web.Data), 40)
                && Volatile.Read(ref resumeAttempts) >= 2 && web.Gates("ads") == 2 && Text("mal").StartsWith("Blocked", StringComparison.Ordinal),
                $"DL-32 after a refused resume, the tracked download still goes on and arrives: {Text("ads")}, asked {web.Gates("ads")}, {Text("mal")}");
            await client.PauseAsync(Row("slow").Gid).WaitAsync(TimeSpan.FromSeconds(15));
            client.Blocks.Allow("slow." + BlockedNames);
            check(await Until(() => Text("slow").Contains("resume when ready", StringComparison.Ordinal)) && Row("slow").Item.Status == "paused",
                "DL-32 a manual pause stays in the user's control even after the rule is allowed");
        }
        finally
        {
            window.Close();
            client.Blocks.BeforeChangeForVerification = null;
            DownloadBlocks.HasAddressForVerification = null; ControlDChangeWindow.ShownForVerification = null;
            try { RemoteCredentials.Delete(ControlDApi.TokenTarget); } catch (System.ComponentModel.Win32Exception) { }
            ControlDApi.TokenTarget = realTarget; ControlDApi.ApiBase = realApi; ControlDApi.AnalyticsBase = realAnalytics; ControlDCollector.Manual = realManual;
            Settings.ControlD = realOn; Settings.ControlDEndpoint = realEndpoint;
            foreach (var row in (await client.ListAllAsync() ?? []).Where(i => i.Dir?.TrimEnd('\\').Equals(outDir, StringComparison.OrdinalIgnoreCase) == true)) await client.RemoveAndDeleteAsync(row.Gid, false);
            File.Delete(Path.Combine(folder, "blockedfixture.js"));
        }
    }
}
#endif
