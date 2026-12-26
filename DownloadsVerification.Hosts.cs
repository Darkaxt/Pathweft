#if DEBUG
using System.IO;
using System.Windows.Controls;
using FileExplorer.Preview;

namespace FileExplorer;

// HOST-01, HOST-02, HOST-04, HOST-05 (docs/DOWNLOADS-HOSTS.md): a host file put in the folder of the running service, whose CAPTCHA the
// downloads panel shows. The host is made up and answered from this PC; no CAPTCHA provider is reached.
internal static partial class DownloadsVerification
{
    const string AskingHost = "captcha-fixture.example";
    const string OtherHost = "other-fixture.example";
    const string AskedPicture = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    static async Task RunHostsAsync(DownloadsClient client, LinksFixture web, string profile, string pictures, Action<bool, string> check)
    {
        string folder = Path.Combine(client.DownloadsDir, "hosts"), outDir = Path.Combine(profile, "hosts-out");
        Directory.CreateDirectory(folder); Directory.CreateDirectory(outDir);
        async Task<DownloadItem> Row() => ((await client.ListAllAsync()) ?? []).FirstOrDefault(i => i.Name == "asked.bin");
        bool Whole() => Path.Combine(outDir, "asked.bin") is var file && File.Exists(file) && !File.Exists(file + ".aria2") && File.ReadAllBytes(file).AsSpan().SequenceEqual(web.Data);

        File.WriteAllText(Path.Combine(folder, "fixture.js"), $$"""
            // Made up for the checks.
            host({
              id: "fixture", name: "Fixture host", version: 1, domains: ["{{AskingHost}}", "{{OtherHost}}"],
              async list(url) { return { package: null, files: [{ page: url.href, name: url.path.endsWith("named") ? null : url.path.endsWith("asked") || url.path.endsWith("1") ? "asked.bin" : url.path.split("/").pop() + ".bin", size: {{web.Data.Length}}, folder: [], gone: false }], folders: [], links: [] }; },
              async direct(url) {
                if (url.path.endsWith("hang")) await new Promise(() => {});
                if (url.path.endsWith("/free")) return { url: (await pw.get("https://{{AskingHost}}/named")).text.trim(), headers: {}, connections: 1, name: "free.bin" };
                const single = ["once", "named"].find(n => url.path.endsWith("/" + n));
                if (single) return { url: (await pw.get("https://{{AskingHost}}/" + single)).text.trim(), headers: {}, connections: 1, name: null };
                const text = await pw.captcha({ kind: "image", page: url.href, image: "https://{{AskingHost}}/picture.png" });
                const answer = await pw.post("https://{{AskingHost}}/answer", { text });
                if (!answer.ok) throw pw.error("Fixture host did not take the answer");
                return { url: answer.text.trim(), headers: {}, connections: 1, name: "asked.bin" };
              },
            });
            """);
        File.WriteAllText(Path.Combine(folder, "broken.js"), "// Made up for the checks.\nhost({ id: \"broken\", ");
        DownloadHost[] hosts = [];
        bool listed = await WaitUntilAsync(async () => (hosts = await client.HostsAsync()).Any(h => h.Id == "fixture"), TimeSpan.FromSeconds(15));
        check(listed && hosts.Single(h => h.Id == "fixture") is { Script: true, Origin: "folder", Version: 1, Problem: null } && hosts.Count(h => h.Origin == "folder" && h.Problem != null) == 1
            && new[] { "1fichier", "datanodes", "filekeeper", "multiup" }.All(id => hosts.Any(h => h.Id == id && h.Script && h.Origin == "built-in" && h.Problem == null)) && hosts.Any(h => h.Name == "Pixeldrain" && !h.Script),
            "HOST-01/HOST-02 a host file put in the folder works at once, a damaged one is named with its reason, and the built-in ones stay: " + string.Join("; ", hosts.Where(h => h.Script || h.Problem != null).Select(h => $"{h.Id} {h.Origin} {h.Problem}")));

        var (id, found) = await DownloadAdds.LookAsync(client, [$"https://{AskingHost}/f/1"], null);
        check(found.Links is { Length: 1 } && found.Links[0].Name == "asked.bin" && (await client.CaptchasAsync()).Length == 0, "HOST-05 listing a link asks for no CAPTCHA: " + Shape(found.Links));
        await client.AddResolvedAsync(id, found.Links, outDir, subfolders: false, torBox: false);

        var panel = new PerformancePanel { DownloadsClientInstance = client };
        panel.BuildDownloadsForVerification();
        async Task<bool> Asked() => await WaitUntilAsync(async () => { await panel.RefreshDownloadsAsync(); return panel.CaptchaPanelForVerification.Shown != null; }, TimeSpan.FromSeconds(20));
        bool asked = await Asked();
        var captcha = panel.CaptchaPanelForVerification;
        check(asked && captcha.TitleForVerification == "Fixture host · asked.bin" && captcha.BodyForVerification is DockPanel && (await Row())?.ModuleNote == DownloadsClient.CaptchaNote && panel.DownloadsCardTextForVerification == DownloadsClient.CaptchaNote,
            $"HOST-05 the row, the Downloads entry and the panel show the waiting CAPTCHA with host and file: {captcha.TitleForVerification}");

        await captcha.SettleAsync(null);
        DownloadItem row = null;
        bool failed = await WaitUntilAsync(async () => (row = await Row())?.Status == "error", TimeSpan.FromSeconds(15));
        check(failed && captcha.Shown == null && (row.ErrorMessage + row.ModuleNote).Contains("The CAPTCHA was not answered", StringComparison.Ordinal), $"HOST-05 closing the panel stops the download and says why: {row?.Status} {row?.ErrorMessage}{row?.ModuleNote}");

        if (row != null) await client.UnpauseAsync(row.Gid);
        bool again = await Asked();
        check(again, "HOST-05 Try again asks anew");
        await captcha.SettleAsync("AB12");
        check(await WaitUntilAsync(() => Task.FromResult(Whole()), TimeSpan.FromSeconds(20)) && (await client.CaptchasAsync()).Length == 0, "HOST-04/HOST-05 once answered, the download goes on and arrives whole");

        var (hangId, hang) = await DownloadAdds.LookAsync(client, [$"https://{AskingHost}/f/hang"], null);
        await client.AddResolvedAsync(hangId, hang.Links, outDir, subfolders: false, torBox: false);
        bool ended = await WaitUntilAsync(async () => (row = ((await client.ListAllAsync()) ?? []).FirstOrDefault(i => i.Name == "hang.bin"))?.Status == "error", TimeSpan.FromSeconds(30));
        check(ended && (row.ErrorMessage + row.ModuleNote).Contains("took too long", StringComparison.Ordinal), $"HOST-01 a host file that waits for nothing is stopped and says so: {row?.Status} {row?.ErrorMessage}{row?.ModuleNote}");

        var (onceId, once) = await DownloadAdds.LookAsync(client, [$"https://{AskingHost}/f/named\nhttps://{AskingHost}/f/once"], null);
        await client.AddResolvedAsync(onceId, once.Links, outDir, subfolders: false, torBox: false);
        bool Arrived(string name) => Path.Combine(outDir, name) is var file && File.Exists(file) && !File.Exists(file + ".aria2") && File.ReadAllBytes(file).AsSpan().SequenceEqual(web.Data);
        bool single = await WaitUntilAsync(() => Task.FromResult(Arrived("from-answer.bin") && Arrived("once.bin")), TimeSpan.FromSeconds(60));
        var rows = string.Join("; ", ((await client.ListAllAsync()) ?? []).Where(i => i.Dir?.TrimEnd('\\') == outDir).Select(i => $"{i.Name} {i.Status} {i.ErrorMessage}{i.ModuleNote}"));
        check(single && web.Gates("/named/1/f") == 1 && web.Gates("/named") == 1, $"HOST-13 an address that works for one request is the download's own, which also takes its name from that answer: {web.Gates("/named/1/f")} requests; {rows}");
        check(web.Gates("/once/2/f") == 1 && web.Gates("/once") == 2 && web.OnceStart > 0, $"HOST-13 one cut off on the way goes on with a new address where it stopped: from {web.OnceStart}, {web.Gates("/once")} addresses, {web.Gates("/once/2/f")} requests");

        // One place for downloads, and a CAPTCHA nobody answers.
        int places = client.ReadSettings().MaxConcurrent; client.UpdateSettings(s => s.MaxConcurrent = 1);
        var (heldId, held) = await DownloadAdds.LookAsync(client, [$"https://{AskingHost}/f/held\nhttps://{AskingHost}/f/next\nhttps://{OtherHost}/f/free"], null);
        await Task.Delay(2500); // the service reads a changed settings file within 2 s
        await client.AddResolvedAsync(heldId, held.Links, outDir, subfolders: false, torBox: false);
        bool free = await WaitUntilAsync(() => Task.FromResult(Arrived("free.bin")), TimeSpan.FromSeconds(40));
        var open = await client.CaptchasAsync();
        check(free && open is [{ File: "held.bin" }], $"HOST-15 a CAPTCHA that waits for the user holds no place: another site's file arrives meanwhile, and its own site is not asked for the next one: {free} {string.Join(",", open.Select(o => o.File))}");
        foreach (var i in ((await client.ListAllAsync()) ?? []).Where(i => i.Name is "held.bin" or "next.bin")) await client.PauseAsync(i.Gid);
        client.UpdateSettings(s => s.MaxConcurrent = places);

        pictures = Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") ?? pictures;
        await CaptchaLineAsync(pictures, check);
        await CaptchaQuietAsync(check);
        if (Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_CAPTCHA_LIVE") == "1") await CaptchaLiveAsync(pictures, check);
        CaptchaPages(check);
        File.Delete(Path.Combine(folder, "fixture.js")); File.Delete(Path.Combine(folder, "broken.js"));
        check(await WaitUntilAsync(async () => (await client.HostsAsync()).All(h => h.Origin != "folder"), TimeSpan.FromSeconds(15)), "HOST-02 a host file taken away is gone from the list");
    }

    /// Several at once: one panel, the others in line; a row brings its own to the front.
    static async Task CaptchaLineAsync(string pictures, Action<bool, string> check)
    {
        string scratch = Path.Combine(Path.GetTempPath(), "pathweft-captcha-" + Guid.NewGuid().ToString("N"));
        var calls = new List<string>();
        var client = new DownloadsClient(scratch)
        {
            ResolverOverrideForVerification = (method, args) =>
            {
                calls.Add(method + " " + System.Text.Json.JsonSerializer.Serialize(args));
                return Task.FromResult(System.Text.Json.JsonDocument.Parse("""{ "accepted": true }""").RootElement.Clone());
            }
        };
        CaptchaAsk Ask(int n) => new($"cap-{n}", $"job-{n}", "Fixture host", $"file {n}.bin", "image", null, $"https://{AskingHost}/f/{n}", null, false, AskedPicture);
        int finished = 0;
        var panel = new CaptchaPanel(() => client, () => finished++);
        var window = new System.Windows.Window { Width = 900, Height = 600, Content = new Grid { Children = { panel } } };
        HiddenTrialPresentation.Prepare(window);
        window.Show();
        try
        {
            panel.Show([Ask(1), Ask(2), Ask(3)]);
            await Picture(window, Path.Combine(pictures, "downloads-captcha.png"));
            bool first = panel.Shown?.Id == "cap-1" && panel.TitleForVerification == "Fixture host · file 1.bin · 2 more" && panel.ActualWidth is > 300 and < 500;
            bool fetched = panel.ShowJob("job-3") && panel.Shown?.Id == "cap-3" && !panel.ShowJob("job-9");
            await panel.SettleAsync("x");
            bool next = panel.Shown?.Id == "cap-1";
            panel.Show([Ask(1), Ask(2), Ask(3)]); // the service still lists the one just answered
            bool kept = panel.TitleForVerification == "Fixture host · file 1.bin · 1 more";
            panel.Show([Ask(2)]);
            bool gone = panel.Shown?.Id == "cap-2";
            await panel.SettleAsync(null);
            var digits = new CaptchaPanel(() => client, () => { });
            digits.Show([Ask(4) with { Kind = "text", ImageData = null, Text = "4821" }]);
            check(digits.BodyForVerification is DockPanel { Children: [_, TextBlock { Text: "4821" }] }, "HOST-05 digits a page writes as text are shown for the user to type");
            check(first && fetched && next && kept && gone && panel.Shown == null && panel.Visibility == System.Windows.Visibility.Collapsed && finished == 2
                && calls.SequenceEqual(["pathweft.captchaAnswer {\"id\":\"cap-3\",\"answer\":\"x\"}", "pathweft.captchaCancel {\"id\":\"cap-2\"}"]),
                $"HOST-05 several CAPTCHAs wait in line in one panel: {first} {fetched} {next} {kept} {gone} {finished} {string.Join("; ", calls)}");
        }
        finally { window.Close(); }
    }

    /// HOST-14: Cloudflare's checks run out of sight, one at a time; the user gets only those that ask for a click. No web page here: the check is a stand-in.
    static async Task CaptchaQuietAsync(Action<bool, string> check)
    {
        var calls = new List<string>(); var client = new DownloadsClient(Path.Combine(Path.GetTempPath(), "pathweft-quiet-" + Guid.NewGuid().ToString("N")))
        {
            ResolverOverrideForVerification = (method, args) => { calls.Add(method + " " + System.Text.Json.JsonSerializer.Serialize(args)); return Task.FromResult(System.Text.Json.JsonDocument.Parse("""{ "accepted": true }""").RootElement.Clone()); }
        };
        CaptchaAsk Ask(string id, string kind = "turnstile", bool invisible = false) => new(id, "job-" + id, "Fixture host", id + ".bin", kind, "1x00000000000000000000AA", $"https://{AskingHost}/f/{id}", null, invisible, null);
        var started = new List<(string Id, Action<string> Answer, Action ToUser)>(); int ended = 0, changed = 0; void Count() => changed++;
        CaptchaQuiet.StartForVerification = (ask, answer, toUser) => { started.Add((ask.Id, answer, toUser)); return new Ending(() => ended++); };
        CaptchaQuiet.Changed += Count;
        var firstOwner = new System.Windows.Window(); var secondOwner = new System.Windows.Window();
        bool firstClosed = false, secondClosed = false;
        try
        {
            CaptchaQuiet.Attach(firstOwner); CaptchaQuiet.Attach(secondOwner);
            CaptchaAsk[] all = [Ask("q1"), Ask("q2"), Ask("box", "hcaptcha"), Ask("go", invisible: true)];
            string Shown(CaptchaAsk[] asks) => string.Join(",", CaptchaQuiet.ForUser(client, asks).Select(a => a.Id));
            string first = Shown(all), same = Shown(all);
            bool one = started.Count == 1 && started[0].Id == "q1" && CaptchaQuiet.Busy("job-q1") && !CaptchaQuiet.Busy("job-q2");
            started[0].Answer("token-1");
            bool sent = await WaitUntilAsync(() => Task.FromResult(changed == 1), TimeSpan.FromSeconds(5)) && calls.SequenceEqual(["pathweft.captchaAnswer {\"id\":\"q1\",\"answer\":\"token-1\"}"]) && ended == 1;
            string second = Shown(all); // the service still lists the one just answered
            bool next = started.Count == 2 && started[1].Id == "q2";
            started[1].ToUser();
            string needed = Shown(all[1..]);
            CaptchaAsk late = Ask("q3");
            string third = Shown([late]); Shown([]); // its download was removed
            bool left = started.Count == 3 && ended == 3 && !CaptchaQuiet.Busy("job-q3");
            started[2].Answer("token-3");
            check(first == "box,go" && same == first && one && sent && second == first && next && needed == "q2,box,go" && changed == 2 && third == "" && left && calls.Count == 1,
                $"HOST-14 Cloudflare's checks run one after the other out of sight, and only those that need a click come to the user: {first}|{same}|{second}|{needed}|{third} {one} {sent} {next} {left} {changed} {ended} {string.Join("; ", calls)}");

            Shown([late]); var retired = started[^1];
            int beforeClose = ended;
            firstOwner.Close(); firstClosed = true;
            var panel = new CaptchaPanel(() => client, () => { });
            var manual = Ask("text", "text") with { Text = "4821" };
            panel.Show([manual]);
            client.ResolverOverrideForVerification = (_, _) => throw new IOException("Simulated pending list timeout");
            var unknown = await client.CaptchasForUserAsync().WaitAsync(TimeSpan.FromSeconds(5));
            panel.Show(unknown);
            check(unknown == null && panel.Shown == manual && ended == beforeClose && CaptchaQuiet.Busy(late.Job),
                "HOST-14/15 the second window keeps the quiet check and a pending question across a failed list read");

            Shown([]); Shown([late]); // same question id, different check run
            int beforeCallback = changed;
            retired.Answer("retired-token"); retired.ToUser();
            check(changed == beforeCallback && CaptchaQuiet.Busy(late.Job) && Shown([late]) == "",
                "HOST-14 callbacks from a retired check cannot affect a new check with the same id");
            started[^1].ToUser();
            check(changed == beforeCallback + 1 && Shown([late]) == late.Id,
                "HOST-14 the remaining window can still receive the question outside Downloads");
            Shown([Ask("last")]); beforeClose = ended;
            secondOwner.Close(); secondClosed = true;
            check(!CaptchaQuiet.Busy("job-last") && ended == beforeClose + 1, "HOST-14 only the last owner stops the shared check");
        }
        finally
        {
            if (!firstClosed) firstOwner.Close();
            if (!secondClosed) secondOwner.Close();
            CaptchaQuiet.Changed -= Count; CaptchaQuiet.StartForVerification = null; CaptchaQuiet.Stop();
        }
        var small = CaptchaPanel.Wanted(Ask("t"), false); var box = CaptchaPanel.Wanted(Ask("h", "hcaptcha"), false); var open = CaptchaPanel.Wanted(Ask("h", "hcaptcha"), true);
        check(small.Height < 150 && box.Height < 160 && box.Width < 340 && open.Height > 600, $"HOST-14 the panel has the size of the provider's box, and room for a picture question only while one is open: {small}, {box}, {open}");
    }

    sealed class Ending(Action end) : IDisposable { public void Dispose() => end(); }

    /// By hand only, because it goes online: the providers' own published test keys, whose boxes are made for this and guard nothing.
    static async Task CaptchaLiveAsync(string pictures, Action<bool, string> check)
    {
        // Out of sight in the real window: the key that always passes, then the one that always asks for a click.
        foreach (var (key, passes) in new[] { ("1x00000000000000000000AA", true), ("3x00000000000000000000FF", false) })
        {
            string sent = null; int changed = 0; void Count() => changed++;
            var client = new DownloadsClient(Path.Combine(Path.GetTempPath(), "pathweft-quiet-" + Guid.NewGuid().ToString("N"))) { ResolverOverrideForVerification = (_, args) => { sent = System.Text.Json.JsonSerializer.Serialize(args); return Task.FromResult(System.Text.Json.JsonDocument.Parse("""{ "accepted": true }""").RootElement.Clone()); } };
            CaptchaAsk ask = new("live-" + key, "j", "Fixture host", "f", "turnstile", key, "https://captcha-fixture.example/f/1", null, false, null);
            CaptchaQuiet.Changed += Count;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            CaptchaQuiet.ForUser(client, [ask]);
            bool ended = await WaitUntilAsync(() => Task.FromResult(changed > 0), TimeSpan.FromSeconds(40));
            CaptchaQuiet.Changed -= Count;
            bool toUser = CaptchaQuiet.ForUser(client, [ask]).Length == 1;
            check(ended && passes == (sent != null) && toUser == !passes, $"HOST-14 live, out of sight, {(passes ? "the test key that passes answers by itself" : "the test key that wants a click goes to the user")}: {clock.ElapsedMilliseconds} ms, token {sent != null}, to the user {toUser}");
            CaptchaQuiet.Stop();
        }
        var panel = new CaptchaPanel(() => null, () => { });
        var shell = new System.Windows.Window { Width = 900, Height = 720, Content = new Grid { Background = MainWindow.Tint(), Children = { panel } } };
        HiddenTrialPresentation.Prepare(shell); shell.Show();
        try
        {
            foreach (var (kind, key) in new[] { ("turnstile", "3x00000000000000000000FF"), ("hcaptcha", "10000000-ffff-ffff-ffff-000000000001"), ("recaptcha2", "6LeIxAcTAAAAAJcZVRqyHh71UMIEGNQ_MXjiZKhI") })
            {
                panel.Show([new("p-" + kind, "j", "Fixture host", "file.bin", kind, key, "https://captcha-fixture.example/f/1", null, false, null)]);
                var view = (Microsoft.Web.WebView2.Wpf.WebView2)panel.BodyForVerification;
                await WaitUntilAsync(async () => view.CoreWebView2 != null && await view.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('iframe,input[name$=response],textarea[name$=response]').length") is not ("0" or "null"), TimeSpan.FromSeconds(25));
                await Task.Delay(3000); // for the picture only
                string fits = await view.CoreWebView2.ExecuteScriptAsync("[innerWidth,innerHeight,document.documentElement.scrollWidth,document.documentElement.scrollHeight].join()");
                using (var file = File.Create(Path.Combine(pictures, $"captcha-panel-{kind}.png"))) await view.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, file);
                double small = panel.ActualHeight;
                await view.CoreWebView2.ExecuteScriptAsync("var q=document.createElement('iframe');q.style.cssText='position:absolute;top:10px;left:10px;width:300px;height:60px';document.body.appendChild(q);0");
                bool grown = await WaitUntilAsync(() => Task.FromResult(panel.ActualHeight > 600), TimeSpan.FromSeconds(5));
                await view.CoreWebView2.ExecuteScriptAsync("q.remove();0");
                bool back = await WaitUntilAsync(() => Task.FromResult(panel.ActualHeight == small), TimeSpan.FromSeconds(5));
                check(small < 160 && grown && back && fits.Trim('"').Split(',').Select(int.Parse).ToArray() is [var w, var h, var sw, var sh] && sw <= w && sh <= h, $"HOST-14 live panel of {kind}: {small} high, page {fits}, grows for a question {grown}, back {back}");
            }
        }
        finally { panel.Show([]); shell.Close(); }
        foreach (var (kind, key) in new[] { ("turnstile", "1x00000000000000000000AA"), ("hcaptcha", "10000000-ffff-ffff-ffff-000000000001"), ("recaptcha2", "6LeIxAcTAAAAAJcZVRqyHh71UMIEGNQ_MXjiZKhI") })
        {
            string answer = null, problem = null;
            using var page = new CaptchaPage(new("c", "j", "Fixture host", "f", kind, key, "https://captcha-fixture.example/f/1", null, false, null), t => answer = t, w => problem = w);
            var window = new System.Windows.Window { Width = 446, Height = 640, Content = page.View };
            HiddenTrialPresentation.Prepare(window);
            window.Show();
            try
            {
                _ = page.OpenAsync();
                string boxes = "0";
                bool there = await WaitUntilAsync(async () => problem != null || page.View.CoreWebView2 != null && (boxes = await page.View.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('iframe,input[name$=response],textarea[name$=response]').length")) is not ("0" or "null") && (kind != "turnstile" || answer != null), TimeSpan.FromSeconds(25));
                await Task.Delay(1500); // for the picture only
                if (page.View.CoreWebView2 is { } core) { using var file = File.Create(Path.Combine(pictures, $"captcha-{kind}.png")); await core.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, file); }
                check(there && problem == null && (kind != "turnstile" || answer?.Length > 0), $"HOST-05 live test box of {kind}: parts {boxes}, answered {answer != null}, {problem}");
            }
            finally { window.Close(); }
        }
    }

    static void CaptchaPages(Action<bool, string> check)
    {
        CaptchaAsk Ask(string kind, string key = "10000000-ffff-ffff-ffff-000000000001", string page = "https://captcha-fixture.example/f/1?a=b#c", string action = null, bool invisible = false) => new("c", "j", "Fixture host", "f", kind, key, page, action, invisible, null);
        string v2 = CaptchaPage.Html(Ask("recaptcha2")), v3 = CaptchaPage.Html(Ask("recaptcha3", action: "download")), h = CaptchaPage.Html(Ask("hcaptcha", invisible: true)), t = CaptchaPage.Html(Ask("turnstile", action: "get"));
        check(v2.Contains("class=\"g-recaptcha\"") && !v2.Contains("id=\"go\" disabled") && v3.Contains("action: \"download\"") && v3.Contains("id=\"go\" disabled") && h.Contains("data-size=\"invisible\"") && h.Contains("id=\"go\" disabled") && t.Contains("data-action=\"get\"")
            && CaptchaPage.Address(Ask("hcaptcha").Page) == "https://captcha-fixture.example/f/1?a=b",
            "HOST-05 each kind has its box, at the host's own address, and one without a box waits for Continue");
        check(CaptchaPage.Html(Ask("other")) == null && CaptchaPage.Html(Ask("recaptcha2", key: "\"><script>")) == null && CaptchaPage.Html(Ask("recaptcha2", page: "file:///x")) == null && !CaptchaPage.Html(Ask("turnstile", action: "\"><script>")).Contains("\"><script>"),
            "HOST-05 a key, address or kind that is none is refused, so a host page cannot put its own code in the panel");
    }
}
#endif
