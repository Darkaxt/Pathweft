#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

// DL-35 to DL-39 (docs/DOWNLOADS-MIRRORS.md): one file by several addresses, at two made-up sites answered from this PC.
internal static partial class DownloadsVerification
{
    /// The link's path says what the site tells about the file and what it does: /m/file/size or -/named or unnamed/act/number.
    static string MirrorSite(string id, string name, string host, LinksFixture web) => $$"""
        // Made up for the checks.
        host({
          id: "{{id}}", name: "{{name}}", version: 1, domains: ["{{host}}"],
          async list(url) {
            const [, , file, size, named] = url.path.split("/");
            return { package: null, files: [{ page: url.href, name: named === "named" ? file : null, size: size === "-" ? null : Number(size), folder: [], gone: false }], folders: [], links: [] };
          },
          async direct(url) {
            const [, , file, size, , act, number] = url.path.split("/");
            if (act === "gone") throw pw.error("{{name}} no longer has the file");
            if (act === "wait") await pw.wait(90, "The site makes you wait");
            const at = act === "page" ? "/empty.html" : act === "half" ? "/half/" + number : "/files/" + number;
            return { url: "{{web.At("")}}" + at, headers: {}, connections: 1, name: file };
          },
        });
        """;

    static async Task RunMirrorsAsync(DownloadsClient client, LinksFixture web, string profile, string pictures, Action<bool, string> check)
    {
        string hosts = Path.Combine(client.DownloadsDir, "hosts"), outDir = Path.Combine(profile, "mirrors-out");
        Directory.CreateDirectory(hosts); Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(hosts, "mirrora.js"), MirrorSite("mirrora", "Site A", AskingHost, web));
        File.WriteAllText(Path.Combine(hosts, "mirrorb.js"), MirrorSite("mirrorb", "Site B", OtherHost, web));
        bool ready = await WaitUntilAsync(async () => (await client.HostsAsync()).Count(h => h.Id is "mirrora" or "mirrorb" && h.Problem == null) == 2, TimeSpan.FromSeconds(15));
        int size = web.Data.Length;
        string A(string rest) => $"https://{AskingHost}/m/{rest}";
        string B(string rest) => $"https://{OtherHost}/m/{rest}";
        bool Whole(string name) => Path.Combine(outDir, name) is var file && File.Exists(file) && !File.Exists(file + ".aria2") && File.ReadAllBytes(file).AsSpan().SequenceEqual(web.Data);
        async Task<DownloadItem[]> Rows(string start) => [.. ((await client.ListAllAsync()) ?? []).Where(i => i.Dir?.TrimEnd('\\') == outDir && i.Name.StartsWith(start, StringComparison.Ordinal))];
        async Task<string> Told(string start) => string.Join("; ", (await Rows(start)).Select(i => $"{i.Name} {i.Status} {i.ErrorMessage}{i.ModuleNote}"));
        string[] Files(string start) => [.. Directory.GetFiles(outDir).Select(Path.GetFileName).Where(n => n.StartsWith(start, StringComparison.Ordinal))];
        async Task<DownloadAddResult> Add(params string[] links)
        {
            var (id, found) = await DownloadAdds.LookAsync(client, links, null);
            return await DownloadAdds.AddAsync(client, id, [.. found.Links.Where(l => l.Wanted)], outDir, torBox: false, plain: false, readBack: false);
        }

        // The first is gone, the second sends a page in place of the file, the third has it.
        var dialog = DownloadAddDialog.MakeForVerification(client, outDir);
        dialog.Show();
        dialog.LinksForVerification.Text = string.Join("\n", A($"several.bin/{size}/named/gone/1"), B($"several.bin/{size}/named/page/2"), A($"several.bin/{size}/named/ok/3"));
        bool looked = await WaitUntilAsync(() => Task.FromResult(dialog.DoneForVerification && dialog.RowsForVerification.Length == 3), TimeSpan.FromSeconds(20));
        await Picture(dialog, Path.Combine(pictures, "downloads-add-mirrors.png"));
        check(ready && looked && dialog.RowsForVerification.Select(r => r.StateText).SequenceEqual(["Available", "Mirror", "Mirror"]) && dialog.RowsForVerification.All(r => r.Take)
            && dialog.SummaryForVerification.StartsWith("1 file with 2 mirrors chosen", StringComparison.Ordinal) && dialog.OutForVerification.IsEnabled,
            $"DL-35 the Add box shows three links of one file as the file and its mirrors: {dialog.SummaryForVerification}; {string.Join(", ", dialog.RowsForVerification.Select(r => r.StateText))}");
        dialog.RowsForVerification[1].Take = false;
        bool one = dialog.SummaryForVerification.StartsWith("1 file with 1 mirror chosen", StringComparison.Ordinal);
        dialog.RowsForVerification[1].Take = true;
        await dialog.AddForVerification();
        dialog.Close();
        var added = await dialog.Request.AddAsync(client);
        // Clear finished, pressed again and again meanwhile, does not take the page for a finished download.
        var clearing = new PerformancePanel { DownloadsClientInstance = client };
        clearing.BuildDownloadsForVerification();
        int pressed = 0;
        bool arrived = await WaitUntilAsync(async () =>
        {
            if (Whole("several.bin")) return true;
            await clearing.ClearFinishedForVerificationAsync();
            pressed++;
            return false;
        }, TimeSpan.FromSeconds(45));
        await Task.Delay(2500);
        check(one && added is { Gids.Count: 1, Expected: 1, Errors.Count: 0 } && arrived && pressed > 2 && Files("several").Length == 1 && (await Rows("several")).Length <= 1,
            $"DL-35, DL-36 they are one download, a gone site and one that sends a page are passed over without a click, and one whole file arrives, also while Clear finished is pressed {pressed} times: {await Told("several")}; files {string.Join(", ", Files("several"))}");

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Add(A($"waited.bin/{size}/named/wait/4"), B($"waited.bin/{size}/named/ok/5"));
        check(await WaitUntilAsync(() => Task.FromResult(Whole("waited.bin")), TimeSpan.FromSeconds(45)), $"DL-36 a site with a wait of 90 seconds is left for one without ({clock.Elapsed.TotalSeconds:0} s): {await Told("waited")}");

        await Add(A($"nowhere.bin/{size}/named/gone/6"), B($"nowhere.bin/{size}/named/gone/7"));
        bool failed = await WaitUntilAsync(async () => (await Rows("nowhere")) is [{ Status: "error" }], TimeSpan.FromSeconds(30));
        string said = await Told("nowhere");
        check(failed && said.Contains("Site A no longer has the file") && said.Contains("Site B no longer has the file"), "DL-36 with none left the row fails and names what each site said: " + said);

        // DL-44, DL-45: the table and Details, in a window that is only drawn. Clear finished can have taken the row of
        // several.bin in the moment it was done, so they look at one like it.
        await Add(A($"shown.bin/{size}/named/gone/1"), B($"shown.bin/{size}/named/page/2"), A($"shown.bin/{size}/named/ok/3"));
        bool there = await WaitUntilAsync(async () => Whole("shown.bin") && (await Rows("shown")) is [{ Status: "complete" }], TimeSpan.FromSeconds(45));
        check(there, "DL-44 the download the table and Details are checked with has arrived: " + await Told("shown"));
        var panel = new PerformancePanel { DownloadsClientInstance = client };
        panel.BuildDownloadsForVerification();
        await panel.RefreshDownloadsAsync();
        var list = panel.DownloadsListForVerification;
        async Task<string[]> Mirrors(string name)
        {
            list.SelectedItem = list.Items.OfType<DownloadRow>().First(r => r.Name == name);
            panel.ShowMirrorsTabForVerification();
            await panel.RefreshDownloadDetailsAsync();
            return [.. panel.MirrorRowsForVerification.Select(r => $"{r.Site}: {r.StateText}")];
        }
        string Source(string name) => list.Items.OfType<DownloadRow>().First(r => r.Name == name).SourceText;
        string[] gone = await Mirrors("nowhere.bin"), left = await Mirrors("waited.bin"), first = await Mirrors("shown.bin");
        check(Source("shown.bin") == "Site A +2" && Source("waited.bin") == "Site B +1" && panel.MirrorsTabShownForVerification,
            $"DL-44 the table names the site in use and how many mirrors there are: {Source("shown.bin")}, {Source("waited.bin")}");
        check(first is [_, _, "Site A: Gave the file"] && first[0] == "Site A: Site A no longer has the file" && left[0].StartsWith("Site A: ", StringComparison.Ordinal) && left[0].EndsWith("0:01:30", StringComparison.Ordinal) && left[1] == "Site B: Gave the file"
            && gone.SequenceEqual(["Site A: Site A no longer has the file", "Site B: Site B no longer has the file"]) && panel.MirrorRowsForVerification[0].Link == A($"shown.bin/{size}/named/gone/1"),
            $"DL-45 Details lists each address with what it did: {string.Join(" | ", first.Concat(left).Concat(gone))}");
        string Said(string state, long seconds, string said) => DownloadMirrorRow.Of(new DownloadItem("job-example", "a.zip", "waiting", 0, 0, 0, 0, "", [], "", "", false, "", From: new("a", "", [new("a", "", state, seconds, said)])))[0].StateText;
        string[] waits = [Said("wait", 2 * 86400 + 3 * 3600, "Busy"), Said("wait", 86400, ""), Said("wait", 65, ""), Said("next", 0, "a is busy (503)"), Said("next", 0, ""), Said("failed", 0, "www.a: Gone"), Said("failed", 0, "a: a is gone")];
        check(waits.SequenceEqual(["Busy · 2 days 3:00:00", "Makes you wait · 1 day 0:00:00", "Makes you wait · 0:01:05", "a is busy (503)", "Next", "Gone", "A is gone"]), "DL-45, DL-46 a mirror's wait names its days, drops a repeated site prefix, and the next one says why it waits: " + string.Join("; ", waits));
        string Again(long seconds, string note = "a is busy (503)") { var r = new DownloadRow(); r.Update(new DownloadItem("job-example", "a.zip", "waiting", 0, 0, 0, 0, "", [], "", "", false, note, Again: seconds), null); return r.StatusText; }
        string[] agains = [Again(5), Again(61), Again(900), Again(3 * 3600), Again(3 * 86400), Again(60, "TorBox is busy (next try in 5 min)"), Again(0)];
        check(agains.SequenceEqual(["Waiting (a is busy (503), tries again in under a minute)", "Waiting (a is busy (503), tries again in 2 min)", "Waiting (a is busy (503), tries again in 15 min)", "Waiting (a is busy (503), tries again in 3 h)",
            "Waiting (a is busy (503), tries again in 3 days)", "Waiting (TorBox is busy (next try in 5 min))", "Waiting (a is busy (503))"]), "DL-46 a waiting row says when it is tried again: " + string.Join("; ", agains));
        check(DownloadSource.Of("https://name:secret@www.example.com/a.zip") is { Site: "example.com", Link: "https://example.com/a.zip" or "https://www.example.com/a.zip" }
            && DownloadSource.Of("not an address") == null
            && DownloadSource.Shown("https://name:secret@host.example/") == "https://host.example/"
            && !DownloadSource.Shown("magnet:?xt=urn:btih:0123456789abcdef&tr=https%3A%2F%2Fname%3Asecret%40tracker.example%2Fannounce").Contains("secret", StringComparison.Ordinal)
            && DownloadSource.Shown("https://name:secret@tracker.example/announce?next=https%3A%2F%2Fuser%3Apass%40other.example%2Fann") is var cleanTracker
            && !cleanTracker.Contains("secret", StringComparison.Ordinal) && !cleanTracker.Contains("pass", StringComparison.Ordinal),
            "DL-44 a sign-in inside an address or its query is not shown");
        var window = new Window { Width = 1500, Height = 620 };
        HiddenTrialPresentation.Prepare(window);
        var shownPage = (FrameworkElement)list.Parent; (shownPage.Parent as Panel)?.Children.Remove(shownPage);
        window.Content = new Grid { Background = MainWindow.Tint(), Children = { shownPage } };
        window.Show();
        await Mirrors("shown.bin");
        await Picture(window, Path.Combine(pictures, "downloads-mirrors.png"));
        window.Close();

        // Nothing is known of these before their sites are asked for the file.
        await Add(A("later.bin/-/unnamed/ok/8"));
        await Add(B("later.bin/-/unnamed/ok/9"));
        bool joined = await WaitUntilAsync(async () => Whole("later.bin") && (await Rows("")).All(i => i.Status is "complete" or "error"), TimeSpan.FromSeconds(45));
        await Add(A("later.bin/-/unnamed/ok/10"));
        bool dropped = await WaitUntilAsync(async () => (await Rows("")).All(i => i.Status is "complete" or "error"), TimeSpan.FromSeconds(30));
        check(joined && dropped && Files("later").Length == 1 && Files("download").Length == 0 && (await Rows("later")).Length == 1 && (await Rows("download")).Length == 0,
            $"DL-38 links that turn out to be the same file end as one row and one file, also when it has finished: {await Told("later")}; files {string.Join(", ", Files("later"))}");

        await Add(A($"two.bin/{size}/named/ok/11"), B($"two.bin/{size / 2}/named/half/12"));
        bool both = await WaitUntilAsync(async () => Whole("two.bin") && (await Rows("two")).Count(i => i.Status == "complete") == 2, TimeSpan.FromSeconds(45));
        check(both && Files("two").Length == 2 && Directory.GetFiles(outDir, "two*").Select(f => new FileInfo(f).Length).Order().SequenceEqual([size / 2L, size]),
            $"DL-38 two files of one name and different sizes both arrive: {await Told("two")}; files {string.Join(", ", Files("two"))}");

        FinishedDownload[] times = [];
        async Task<bool> Once() => (times = await client.FinishedAsync(DateTimeOffset.Now.AddMinutes(-10)) ?? []).Count(f => f.Name == "several.bin") == 1 && times.Count(f => f.Name == "waited.bin") == 1;
        bool noted = await WaitUntilAsync(Once, TimeSpan.FromSeconds(10));
        var before = times.FirstOrDefault(f => f.Name == "several.bin");
        bool again = await client.StopAsync() && await client.StartAsync();
        await Task.Delay(3000);
        check(noted && again && await Once() && times.First(f => f.Name == "several.bin") == before && before.Size == size && before.Dir.TrimEnd('\\') == outDir && times.All(f => f.Name != "nowhere.bin"),
            $"DL-39 when a file finished is kept over a restart of the service, once each: {string.Join("; ", times.Select(f => $"{f.Name} {f.Size}"))}");

        foreach (string f in new[] { "mirrora.js", "mirrorb.js" }) File.Delete(Path.Combine(hosts, f));
        await WaitUntilAsync(async () => (await client.HostsAsync()).All(h => h.Origin != "folder"), TimeSpan.FromSeconds(15));
    }
}
#endif
