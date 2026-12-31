#if DEBUG
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

// docs/DOWNLOADS-PROGRAMS.md: a made-up program uses the command: allowed, not allowed, declined, removed, repeated, after a restart.
internal static partial class DownloadsVerification
{
    static async Task RunProgramsAsync(DownloadsClient client, LinksFixture web, string profile, int fixturePort, int byparrPort, Action<bool, string> check)
    {
        string staging = Path.Combine(profile, "programs-out"), other = Path.Combine(profile, "programs-other");
        var list = new AllowedPrograms(client);
        var command = new DownloadProgramsCommand(client, ("made-up.exe", @"C:\Made up\made-up.exe"));
        string slow = $"http://127.0.0.1:{fixturePort}/slow.bin";
        async Task<(int Exit, JsonObject Say)> Raw(byte[] request, DownloadProgramsCommand from = null)
        {
            var (exit, text) = await (from ?? command).AnswerAsync(request).WaitAsync(TimeSpan.FromSeconds(60)); // a review that is not answered must not stop the checks
            return (exit, JsonNode.Parse(text)!.AsObject());
        }
        Task<(int Exit, JsonObject Say)> Ask(object request) => Raw(JsonSerializer.SerializeToUtf8Bytes(request));
        object Submit(string key, string[] urls, string programKey = null, string folder = null, bool partial = false, string review = "ask", bool dry = false) =>
            programKey == null ? new { protocol = 1, request = "submit", program = new { name = "Example" }, key, folder = folder ?? staging, links = urls, partial, review, dry_run = dry }
                : new { protocol = 1, request = "submit", program = new { name = "Example", key = programKey }, key, folder = folder ?? staging, links = urls, partial, review, dry_run = dry };
        Task<(int Exit, JsonObject Say)> On(string request, string submission, string programKey = null, int[] files = null)
        {
            var o = new JsonObject { ["protocol"] = 1, ["request"] = request, ["program"] = programKey == null ? new JsonObject { ["name"] = "Example" } : new JsonObject { ["name"] = "Example", ["key"] = programKey }, ["submission"] = submission };
            if (files != null) o["files"] = JsonSerializer.SerializeToNode(files);
            return Raw(Encoding.UTF8.GetBytes(o.ToJsonString()));
        }
        static string Of(JsonObject say, string name) => say[name]?.ToString();
        static string Id(JsonObject say) => say["submission"]?["id"]?.ToString();
        static string State(JsonObject say) => say["submission"]?["state"]?.ToString();
        async Task<bool> Reaches(string id, string state, string programKey = null, int seconds = 25) => await WaitUntilAsync(async () => State((await On("status", id, programKey)).Say) == state, TimeSpan.FromSeconds(seconds));
        async Task<int> Count() => (await client.ListAllAsync())?.Count ?? -1;
        bool Whole(string folder, string name) => Path.Combine(folder, name) is var f && File.Exists(f) && !File.Exists(f + ".aria2") && File.ReadAllBytes(f).AsSpan().SequenceEqual(web.Data);

        int reviews = 0;
        DownloadChangeWindow shown = null;
        DownloadChangeWindow.ShownForVerification = w => { reviews++; shown = w; return Task.CompletedTask; };
        try
        {
            // --- PROG-01, PROG-02, PROG-11: the request ---
            var bad = new[] { "", "[]", "{\"protocol\":2,\"request\":\"capabilities\"}", "{\"protocol\":1,\"request\":\"capabilities\",\"extra\":1}", "{\"protocol\":1,\"request\":\"submit\",\"program\":{\"name\":\"Example\"},\"key\":\"k\",\"folder\":\"out\",\"links\":[\"https://a.example/1\"]}", "{\"protocol\":1,\"request\":\"find\",\"links\":\"https://a.example/1\"}" };
            var answers = new List<(int Exit, JsonObject Say)>();
            foreach (string b in bad) answers.Add(await Raw(Encoding.UTF8.GetBytes(b)));
            check(answers.All(a => a.Exit == 2 && Of(a.Say, "state") == "bad_request" && Of(a.Say, "message")?.Length > 0), "PROG-01 a request that is empty, no object, of another protocol, with an unknown member, a wrong type or a short folder is not carried out: " + string.Join("; ", answers.Select(a => $"{a.Exit} {Of(a.Say, "message")}")));
            var can = await Raw([0xEF, 0xBB, 0xBF, .. "{\"protocol\":1,\"request\":\"capabilities\"}\r\n"u8]);
            check(can.Exit == 0 && Of(can.Say, "allowed") == "false" && can.Say["hosts"]!.AsArray().Any(h => (string)h["name"] == "Pixeldrain") && (int)can.Say["max_files"] == 256, "PROG-02 capabilities also with a byte order mark: version, limits and sites");
            int before = await Count();
            var found = await Ask(new { protocol = 1, request = "find", links = new[] { web.At("/share/") } });
            check(found.Exit == 0 && string.Join("; ", found.Say["files"]!.AsArray().Select(f => $"{f["name"]} {f["found"]} {f["size"]}")) == $"a.bin online {web.Data.Length}; gone.bin offline ; b.bin online {web.Data.Length}" && await Count() == before, "PROG-02 find names the files of a page and adds nothing: " + found.Say["files"]?.ToJsonString());
            var magnet = await Ask(Submit("m", ["magnet:?xt=urn:btih:" + MagnetHash]));
            var dry = await Ask(Submit("dry", [web.At("/files/one.zip")], dry: true));
            check(magnet.Exit == 1 && Of(magnet.Say, "reason") == "not_supported" && dry.Exit == 0 && Of(dry.Say, "review") == "true" && reviews == 0 && await Count() == before, "PROG-03, PROG-11 a magnet is not taken; a trial says that a review would open and adds nothing");

            // --- PROG-08: the review ---
            string[] pair = [web.At("/programs/one.bin"), web.At("/programs/two.bin")];
            var never = await Ask(Submit("set-1", pair, review: "never"));
            var declined = await Ask(Submit("set-1", pair));
            check(never.Exit == 1 && Of(never.Say, "state") == "needs_owner" && declined.Exit == 1 && Of(declined.Say, "state") == "declined" && reviews == 1 && await Count() == before && list.List().Length == 0
                && shown.AllowsForVerification && shown.OriginForVerification.Contains("Example") && shown.RowsForVerification[0].Contains(@"C:\Made up\made-up.exe") && shown.RowsForVerification.Any(r => r.Contains(staging)) && shown.RowsForVerification.Count(r => r.Contains("/programs/")) == 2,
                "PROG-08 without a review nothing is added; the review names the program, what started it, the folder and each file, and closing it adds nothing: " + string.Join(" | ", shown?.RowsForVerification ?? []));
            // Two requests with the same key at the same moment: one window.
            var release = new TaskCompletionSource();
            DownloadChangeWindow.ShownForVerification = async w => { reviews++; await release.Task; await w.ApplyForVerification(); };
            var first = Ask(Submit("set-1", pair));
            await WaitUntilAsync(() => Task.FromResult(reviews == 2), TimeSpan.FromSeconds(20));
            var second = await Ask(Submit("set-1", pair));
            release.SetResult();
            var once = await first;
            string onceId = Id(once.Say);
            var status = await On("status", onceId);
            check(second.Exit == 1 && Of(second.Say, "state") == "needs_owner" && once.Exit == 0 && once.Say["program"] == null && reviews == 2 && await Reaches(onceId, "complete") && Whole(staging, "one.bin") && Whole(staging, "two.bin") && list.List().Length == 0,
                $"PROG-08 a second request while the review is open opens no other one; Apply adds this one submission only: {second.Say.ToJsonString()} {once.Say.ToJsonString()}");

            // --- PROG-09: a program that makes a new folder for each job ---
            string jobs = Path.Combine(profile, "programs-jobs"), job = Path.Combine(jobs, "0123456789abcdef", ".work", "a1b2c3d4e5f60718293a");
            string[] offered = null;
            DownloadChangeWindow.ShownForVerification = w => { reviews++; w.AllowForVerification(); offered = w.FoldersForVerification; return w.ApplyForVerification(); };
            var jobOne = await Ask(Submit("job-1", [web.At("/programs/one.bin")], folder: job));
            string jobKey = jobOne.Say["program"]?["key"]?.ToString();
            int jobAsked = reviews;
            var jobTwo = await Ask(Submit("job-2", [web.At("/programs/two.bin")], jobKey, folder: Path.Combine(jobs, "0a1b2c3d4e5f60718293", ".work", "x")));
            check(jobOne.Exit == 0 && jobTwo.Exit == 0 && reviews == jobAsked && offered[0] == "shown" && offered[1] == jobs && offered[2] == job && offered.Contains(Path.GetDirectoryName(job)) && list.List() is [{ } pj] && pj.Folders.SequenceEqual([jobs]),
                "PROG-09 the folder offered is the one above a job's own, so the next job is not asked about: " + string.Join(" | ", offered ?? []) + " " + jobTwo.Say.ToJsonString());
            check(AllowedPrograms.Lasting(@"D:\Staging\set-42") == @"D:\Staging\set-42" && AllowedPrograms.Around(@"D:\Staging\set-42").SequenceEqual([@"D:\Staging\set-42", @"D:\Staging"])
                && AllowedPrograms.Around(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "x")).Length == 2 && AllowedPrograms.Lasting(@"D:\a1b2c3d4e5f60718293a") == @"D:\a1b2c3d4e5f60718293a",
                "PROG-09 an ordinary folder is offered as it is; a drive, Windows and the user's own folder are never offered");
            var narrow = new AllowedPrograms(Path.Combine(profile, "allowed-narrow.json"));
            var (one, _) = narrow.Allow(null, "Example", "x.exe", job);
            check(narrow.Allow(one, "Example", "x.exe", jobs).Program.Folders.SequenceEqual([jobs]), "PROG-09 a wider folder takes the place of those inside it");
            string userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string users = Path.GetDirectoryName(userHome);
            bool refused = false;
            try { narrow.SetFolders(one.Id, _ => [userHome]); } catch (IOException) { refused = true; }
            check(refused && narrow.List().Single().Folders.SequenceEqual([jobs]) && AllowedPrograms.Around(userHome).Length == 0
                && AllowedPrograms.Lasting(users) == null && !(one with { Folders = [userHome] }).Covers(userHome)
                && !FolderPattern.Covers(Path.Combine(users, Path.GetFileName(userHome) + "*"), userHome)
                && FolderPattern.Covers(Path.Combine(profile, "programs-j*", "*"), job),
                "PROG-08/12: no lasting permission for protected roots; a narrow nested pattern still works");
            // --- PROG-12: folder patterns ---
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string[] wrong = [@"Job-*", @"D:\*", @"D:\a*", @"D:\Staging", @"D:\Staging\Job-?*", @"D:\Staging\..\Job-*", windows + @"\*", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\*", @"\\?\D:\Job-*", ""];
            var taken = wrong.Where(t => FolderPattern.Read(t) is not { Pattern: null, Problem.Length: > 0 }).ToArray();
            check(taken.Length == 0 && FolderPattern.Read(" \"D:/Staging/Job-*\\\" ").Pattern == @"D:\Staging\Job-*" && FolderPattern.Read(@"D:\Job-*").Pattern != null, "PROG-12 a pattern that is too wide or no folder is refused in words: " + string.Join(" | ", taken));
            string any = Path.Combine(profile, "programs-j*"), far = Path.Combine(profile, "programs-far"), link = Path.Combine(profile, "programs-jlink");
            Directory.CreateDirectory(far);
            using (var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{far}\"") { CreateNoWindow = true, UseShellExecute = false })) made!.WaitForExit(10_000);
            bool linked = Directory.Exists(link);
            check(FolderPattern.Covers(any, jobs) && FolderPattern.Covers(any, job) && FolderPattern.Covers(any.ToUpperInvariant(), Path.Combine(profile, "programs-jnew", "x")) && FolderPattern.Covers(Path.Combine(jobs, "*", ".work"), job)
                && !FolderPattern.Covers(any, far) && !FolderPattern.Covers(any, profile) && !FolderPattern.Covers(any, jobs + @"\..\programs-far") && !FolderPattern.Covers(Path.Combine(profile, "*", "x"), jobs) && linked && !FolderPattern.Covers(any, link) && !FolderPattern.Covers(any, link + @"\x"),
                $"PROG-12 a pattern covers the folders it matches and what is inside them, not their neighbours, and neither .. nor a link leads out (link made: {linked})");
            if (linked) Directory.Delete(link);
            list.SetFolders(list.List()[0].Id, _ => [any]);
            var jobThree = await Ask(Submit("job-3", [web.At("/programs/two.bin")], jobKey, folder: Path.Combine(profile, "programs-jnext", "0a1b", "y")));
            check(jobThree.Exit == 0 && reviews == jobAsked, "PROG-12 a job in a new folder the pattern matches is added without a review: " + jobThree.Say.ToJsonString());
            list.Remove(list.List()[0].Id);

            // --- PROG-09, PROG-10: allowed ---
            DownloadChangeWindow.ShownForVerification = w => { reviews++; w.AllowForVerification(); return w.ApplyForVerification(); };
            var allowed = await Ask(Submit("set-2", [web.At("/programs/three.bin")]));
            string key = allowed.Say["program"]?["key"]?.ToString();
            string file = Path.Combine(client.DownloadsDir, "allowed-programs.json");
            check(allowed.Exit == 0 && key?.StartsWith("pwp_", StringComparison.Ordinal) == true && !File.ReadAllText(file).Contains(key) && list.List() is [{ Name: "Example" } p1] && p1.Folders.SequenceEqual([staging]), "PROG-09 allowing gives the program its key once and Pathweft keeps only its hash");
            int asked = reviews;
            DownloadChangeWindow.ShownForVerification = w => { reviews++; w.Close(); return Task.CompletedTask; };
            var free = await Ask(Submit("set-3", [web.At("/programs/four.bin"), web.At("/programs/gone.bin")], key, partial: true));
            var all = await Ask(Submit("set-4", [web.At("/programs/five.bin"), web.At("/programs/gone.bin")], key));
            check(free.Exit == 0 && reviews == asked && free.Say["submission"]!["files"]!.AsArray().Count == 1 && all.Exit == 1 && Of(all.Say, "reason") == "links_gone" && all.Say["links"]!.AsArray().Count == 1 && await Reaches(Id(free.Say), "complete", key) && Whole(staging, "four.bin") && !File.Exists(Path.Combine(staging, "five.bin")),
                "PROG-04, PROG-10 the allowed program adds without a review; a gone link holds back the whole set unless it says partial: " + all.Say.ToJsonString());
            var page = await Ask(Submit("set-page", [web.At("/programs/five.bin"), web.At("/empty.html")], key));
            check(page.Exit == 1 && Of(page.Say, "reason") == "links_gone" && Of(page.Say, "message") == "Nothing was added: 1 of 2 links leads to no file." && (string)page.Say["links"]![0]!["url"] == web.At("/empty.html") && !File.Exists(Path.Combine(staging, "five.bin")), "PROG-04 a page without a file is named and never saved as one: " + page.Say.ToJsonString());
            var outside = await Ask(Submit("set-5", [web.At("/programs/six.bin")], key, folder: other));
            var escape = await Ask(Submit("set-6", [web.At("/programs/six.bin")], key, folder: staging + @"\..\programs-other"));
            check(Of(outside.Say, "state") == "declined" && Of(escape.Say, "state") == "declined" && reviews == asked + 2 && !Directory.Exists(other), "PROG-10 a folder outside its folders opens the review, also through ..");

            // --- PROG-03: the same key ---
            int rows = await Count();
            var repeat = await Ask(Submit("set-3", [web.At("/programs/four.bin"), web.At("/programs/gone.bin")], key, partial: true));
            var changed = await Ask(Submit("set-3", [web.At("/programs/seven.bin")], key));
            check(repeat.Exit == 0 && Of(repeat.Say, "repeated") == "true" && Id(repeat.Say) == Id(free.Say) && changed.Exit == 1 && Of(changed.Say, "reason") == "key_used" && await Count() == rows, "PROG-03 the same request again is the same submission, other links under the key are refused");

            // --- PROG-05, PROG-07: pause, restart, resume, cancel ---
            var run = await Ask(Submit("set-7", [slow, web.At("/programs/eight.bin")], key));
            string runId = Id(run.Say);
            bool loading = await Reaches(runId, "downloading", key);
            var paused = await On("pause", runId, key, [1]);
            bool held = await Reaches(runId, "paused", key);
            await client.StopAsync(); await client.StartAsync();
            var kept = await On("status", runId, key);
            await On("resume", runId, key);
            bool done = await Reaches(runId, "complete", key, 40);
            var end = await On("status", runId, key);
            var byKey = await Ask(new { protocol = 1, request = "status", program = new { name = "Example", key }, key = "set-7" });
            check(loading && paused.Exit == 0 && held && kept.Exit == 0 && kept.Say["submission"]!["files"]!.AsArray().Count == 2 && done && end.Say["submission"]!["files"]!.AsArray().All(f => (string)f["state"] == "complete" && File.Exists((string)f["path"])) && Id(byKey.Say) == runId,
                $"PROG-05, PROG-07 one file is paused, the service restarts, the submission is still known, goes on and ends whole: {loading} {held} {done} {kept.Say.ToJsonString()} {end.Say.ToJsonString()}");
            var stop = await Ask(Submit("set-8", [slow + "?again"], key));
            await Reaches(Id(stop.Say), "downloading", key);
            var cancelled = await On("cancel", Id(stop.Say), key);
            check(cancelled.Exit == 0 && await Reaches(Id(stop.Say), "cancelled", key), "PROG-07 cancel ends the program's own download: " + cancelled.Say.ToJsonString());

            // --- PROG-05: links renewed under another id ---
            var renewed = await Ask(Submit("set-9", ["https://www.mediafire.com/file/programkey/fresh.bin/file"], key));
            check(renewed.Exit == 0 && await Reaches(Id(renewed.Say), "complete", key, 60) && web.ProgramPages == 2, "PROG-05 a link asked for again half way stays the program's file: " + renewed.Say.ToJsonString());
            var settings = client.ReadSettings();
            (bool was, string url) = (settings.Byparr.Enabled, settings.Byparr.Url);
            settings.Byparr.Enabled = true; settings.Byparr.Url = $"http://127.0.0.1:{byparrPort}";
            client.WriteSettings(settings);
            await Task.Delay(2500); // the service takes a changed settings file within 2 s
            var behind = await Ask(Submit("set-10", [$"http://127.0.0.1:{fixturePort}/protected.bin?programs"], key));
            check(behind.Exit == 0 && await Reaches(Id(behind.Say), "complete", key, 40), "PROG-04 a file behind a site's bot check is found with Byparr's cookies: " + behind.Say.ToJsonString());
            var again = await Ask(Submit("set-guarded", [$"http://127.0.0.1:{fixturePort}/guarded.bin?programs"], key));
            check(again.Exit == 0 && await Reaches(Id(again.Say), "complete", key, 40) && (await client.ListAllAsync())?.Any(i => i.Name.Contains("guarded.bin") && i.ModuleNote.Contains("Through Byparr")) == true, "PROG-05 a file added again through Byparr stays the program's file: " + again.Say.ToJsonString());
            settings.Byparr.Enabled = was; settings.Byparr.Url = url;
            client.WriteSettings(settings);

            // --- PROG-07, PROG-09: other programs, removal ---
            var stranger = await On("status", runId);
            var guess = await On("status", "sub-0", key);
            int asks = reviews;
            var touch = await On("cancel", onceId);
            check(Of(stranger.Say, "reason") == "not_allowed" && Of(guess.Say, "reason") == "unknown_submission" && Of(touch.Say, "state") == "declined" && reviews == asks + 1, "PROG-07 a submission answers only its own program; changing one made without a key opens the review");
            list.Remove(list.List()[0].Id);
            var late = await Ask(Submit("set-11", [web.At("/programs/nine.bin")], key));
            var lateStatus = await On("status", runId, key);
            check(Of(late.Say, "reason") == "not_allowed" && Of(lateStatus.Say, "reason") == "not_allowed" && !File.Exists(Path.Combine(staging, "nine.bin")), "PROG-09 a removed program is refused at once, also for its earlier submissions");
            File.WriteAllText(file, "{ damaged");
            check(list.List().Length == 0 && list.ByKey(key) == null, "PROG-09 a damaged list allows nobody");
            File.Delete(file);
            client.Enabled = false;
            var off = await Ask(new { protocol = 1, request = "capabilities" });
            client.Enabled = true;
            check(off.Exit == 4 && Of(off.Say, "state") == "unavailable", "PROG-01 with Downloads off the answer is unavailable");
        }
        finally { DownloadChangeWindow.ShownForVerification = null; }
        await ProgramProcessAsync(client, check);
    }

    /// The command as another program starts it: Pathweft.exe with the request on its input.
    static async Task ProgramProcessAsync(DownloadsClient client, Action<bool, string> check)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--downloads") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8 };
        start.Environment["PATHWEFT_PROFILE"] = client.ProfileDir;
        using var p = System.Diagnostics.Process.Start(start)!;
        await p.StandardInput.WriteAsync("{\"protocol\":1,\"request\":\"capabilities\"}");
        p.StandardInput.Close();
        string text = await p.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(60));
        await p.WaitForExitAsync();
        check(p.ExitCode == 0 && text.Trim().Split('\n').Length == 1 && JsonNode.Parse(text)?["state"]?.ToString() == "ok", $"PROG-01 the command answers one line when another program starts it (exit {p.ExitCode}): {text[..Math.Min(200, text.Length)]}");
    }

    /// The review as it is drawn, off the screen: the app's own buttons, the folder under the switch, gone after Apply unless something failed.
    static async Task ReviewWindowAsync(string pictures, Action<bool, string> check)
    {
        foreach (bool good in new[] { true, false })
        {
            DownloadChangeWindow w = null;
            bool closed = false, during = true;
            string folder = @"D:\Staging\0123456789abcdef\.work\a1b2c3d4e5f60718293a";
            DownloadChangeWindow.ShownForVerification = async shown =>
            {
                w = shown;
                w.ShowActivated = false; w.ShowInTaskbar = false; w.Topmost = false; w.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual; w.Left = w.Top = -10000;
                w.Closed += (_, _) => closed = true;
                HiddenTrialPresentation.Prepare(w);
                w.Show();
                w.AllowForVerification();
                await w.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                if (good) await Picture(w, Path.Combine(pictures, "downloads-program-review.png"));
                await w.ApplyForVerification();
                during = closed;
                await w.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            };
            var allow = new DownloadChangeWindow.Permission("Allow Example to download without asking", AllowedPrograms.Around(folder), AllowedPrograms.Lasting(folder));
            var said = await DownloadChangeWindow.Ask("Downloads for a program — Pathweft", "Example: add 2 downloads?", ["Started by made-up.exe", "Folder: " + folder, "1.2 GB  set.part1.rar"],
                _ => Task.FromResult(new DownloadChangeWindow.Outcome(good ? "Confirmed" : "Not applied", good ? "Added 2 downloads." : "The service did not answer.", null)), CancellationToken.None, "Asked by a program that calls itself Example", allow);
            check(!during && closed == good && said.State == (good ? "Confirmed" : "Not applied") && allow.Given && allow.Folder == @"D:\Staging", $"PROG-08 Apply closes the review when it went through and leaves it open when it did not: {good} {closed} {allow.Folder}");
            if (!closed) w.Close();
        }
        DownloadChangeWindow.ShownForVerification = null;
        int made = 0; // each row is a download of its own
        DownloadItem Row(string status, long speed = 0) => new("g" + ++made, "x", status, 0, 0, speed, 0, "", [], "", "", false, "");
        check(PerformancePanel.DownloadsLine([Row("error"), Row("error"), Row("waiting")]) == "2 failed · 1 waiting" && PerformancePanel.DownloadsLine([Row("complete")]) == "Idle" && PerformancePanel.DownloadsLine([]) == "No downloads"
            && PerformancePanel.DownloadsLine([Row("active", 2048), Row("error"), Row("waiting")]) is var busy && busy.EndsWith("/s · 1 failed"), "DL-13 the card says what failed and what waits instead of Idle");
    }

    /// Settings, Downloads: the section shows only while a program is allowed.
    static async Task ProgramsSectionAsync(DownloadsClient client, SettingsWindow settings, DownloadsSettingsView view, Action<bool, string> check)
    {
        bool hidden = view.ProgramsForVerification.Length == 0;
        var list = new AllowedPrograms(client);
        list.Allow(null, "Example", @"C:\Made up\example.exe", @"C:\DownloadsTest\Example");
        await view.RefreshAsync();
        var shown = view.ProgramsForVerification;
        if (Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") is { Length: > 0 }) MainWindow.WholePagePicture(settings, "settings-whole-Downloads-programs");
        view.PressForVerification(@"Example may no longer use C:\DownloadsTest\Example");
        var noFolder = view.ProgramsForVerification;
        const string pattern = @"C:\DownloadsTest\Job-*";
        string said = null;
        int turn = 0;
        view.AskPatternForVerification = wrong => { said ??= wrong; return ++turn switch { 1 => @"C:\*", 2 => pattern, _ => null }; };
        view.PressForVerification("Add a folder pattern Example may use");
        view.PressForVerification("Add a folder pattern Example may use");
        check(turn == 3 && said?.StartsWith("It would open too much", StringComparison.Ordinal) == true && view.ProgramsForVerification.SequenceEqual(["Example", pattern]) && list.List()[0].Folders.SequenceEqual([pattern]),
            "PROG-12 a pattern typed in Settings is asked for again while it is too wide, and then listed; a closed question changes nothing: " + said);
        view.AskPatternForVerification = null;
        if (Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") is { Length: > 0 }) MainWindow.WholePagePicture(settings, "settings-whole-Downloads-pattern");
        view.PressForVerification("Remove Example from the allowed programs");
        check(hidden && shown.SequenceEqual(["Example", @"C:\DownloadsTest\Example"]) && noFolder.SequenceEqual(["Example"]) && view.ProgramsForVerification.Length == 0 && list.List().Length == 0,
            "PROG-09 Settings lists the allowed programs with their folders only while there is one, and Remove takes both away: " + string.Join("; ", shown));
    }
}
#endif
