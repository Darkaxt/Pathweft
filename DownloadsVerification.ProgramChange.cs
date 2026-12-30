#if DEBUG
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

// docs/DOWNLOADS-PARITY.md, step 3: a made-up program with a key uses TorBox, the folder of the settings and a sign-in, and changes, moves,
// starts and deletes its downloads. What reaches beyond them needs the owner.
internal static partial class DownloadsVerification
{
    static async Task RunProgramChangesAsync(DownloadsClient client, LinksFixture web, string profile, int fixturePort, Action<bool, string> check)
    {
        string outDir = Path.Combine(profile, "program-changes"), elsewhere = Path.Combine(profile, "program-default");
        Directory.CreateDirectory(outDir); Directory.CreateDirectory(elsewhere);
        var list = new AllowedPrograms(client);
        var command = new DownloadProgramsCommand(client, ("made-up.exe", @"C:\Made up\made-up.exe"));
        var (me, key) = list.Allow(null, "Changer", @"C:\Made up\made-up.exe", outDir);
        var before = client.ReadSettings();
        int reviews = 0;
        DownloadChangeWindow shown = null;
        void Close() => DownloadChangeWindow.ShownForVerification = w => { reviews++; shown = w; return Task.CompletedTask; };
        void Apply() => DownloadChangeWindow.ShownForVerification = w => { reviews++; shown = w; return w.ApplyForVerification(); };
        string Rows() => string.Join(" | ", shown?.RowsForVerification ?? []);
        async Task<(int Exit, JsonObject Say)> Ask(string request, JsonObject more)
        {
            var o = new JsonObject { ["protocol"] = 1, ["request"] = request, ["full"] = true, ["program"] = new JsonObject { ["name"] = "Changer", ["key"] = key } };
            foreach (var (name, value) in more.ToArray()) { more.Remove(name); o[name] = value; }
            var (exit, text) = await command.AnswerAsync(JsonSerializer.SerializeToUtf8Bytes(o)).WaitAsync(TimeSpan.FromSeconds(90));
            return (exit, JsonNode.Parse(text)!.AsObject());
        }
        static string Of(JsonObject say, string name) => say[name]?.ToString();
        static string Id(JsonObject say) => say["submission"]?["id"]?.ToString();
        static string State(JsonObject say) => say["submission"]?["state"]?.ToString();
        static bool Clean(JsonObject say) => say["errors"] is not JsonArray { Count: > 0 };
        async Task<DownloadItem[]> Mine() => [.. ((await client.ListAllAsync()) ?? []).Where(i => i.Name.StartsWith("change-", StringComparison.Ordinal))];
        async Task<string> Gid(string name) => (await Mine()).FirstOrDefault(i => i.Name == name)?.Gid;
        async Task<string> Queue() => string.Join(",", (await Mine()).Where(i => i.Status == "waiting").Select(i => i.Name["change-".Length..^4]));
        Task<bool> Is(string name, string status) => WaitUntilAsync(async () => (await Mine()).Any(i => i.Name == name && i.Status == status), TimeSpan.FromSeconds(20));
        async Task<string> Submit(string name)
        {
            var a = await Ask("submit", new() { ["key"] = name, ["folder"] = outDir, ["links"] = new JsonArray($"http://127.0.0.1:{fixturePort}/atonce/{name}"), ["options"] = new JsonObject { ["name"] = name } });
            if (a.Exit != 0) throw new InvalidOperationException($"{name} was not taken: {a.Say.ToJsonString()}");
            return Id(a.Say);
        }
        Close();
        try
        {
            client.UpdateSettings(s => (s.MaxConcurrent, s.ConcurrentBelowKbps) = (1, 0));
            await WaitUntilAsync(async () => await client.PlacesByNumberAsync() == 1, TimeSpan.FromSeconds(10));

            // --- PROG-19, Contract 6: the queue ---
            string one = await Submit("change-one.bin");
            bool runs = await Is("change-one.bin", "active");
            string two = await Submit("change-two.bin"), three = await Submit("change-three.bin");
            await WaitUntilAsync(async () => await Queue() == "two,three", TimeSpan.FromSeconds(15));
            await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/atonce/change-mine.bin", new() { ["dir"] = outDir, ["out"] = "change-mine.bin" });
            string four = await Submit("change-four.bin");
            bool lined = await WaitUntilAsync(async () => await Queue() == "two,three,mine,four", TimeSpan.FromSeconds(15));
            var never = await Ask("change", new() { ["submission"] = four, ["queue"] = "top", ["review"] = "never" });
            var closed = await Ask("change", new() { ["submission"] = four, ["queue"] = "top" });
            check(runs && lined && Of(never.Say, "state") == "needs_owner" && Of(closed.Say, "state") == "declined" && reviews == 1 && Rows().Contains("Goes before waiting downloads that are not its own", StringComparison.Ordinal) && await Queue() == "two,three,mine,four",
                $"PROG-19 a place before a download of the owner is asked for, and closed nothing has moved: {await Queue()}; {Rows()}; {never.Say.ToJsonString()}");
            var past = await Ask("change", new() { ["submission"] = three, ["queue"] = "top" });
            check(past.Exit == 0 && Clean(past.Say) && reviews == 1 && await Queue() == "three,two,mine,four", $"PROG-19 before its own downloads it moves without a word: {await Queue()} {past.Say.ToJsonString()}");
            Apply();
            var asked = await Ask("change", new() { ["submission"] = four, ["queue"] = "top" });
            check(asked.Exit == 0 && Clean(asked.Say) && reviews == 2 && await Queue() == "four,three,two,mine", $"PROG-19 with the owner's word it goes first: {await Queue()} {asked.Say.ToJsonString()}");
            string twoGid = await Gid("change-two.bin"), mineGid = await Gid("change-mine.bin");
            await client.MoveInQueueAsync(await client.ListAllAsync(), [mineGid, twoGid], "top");
            string top = await Queue();
            await client.MoveInQueueAsync(await client.ListAllAsync(), [mineGid, twoGid], "bottom");
            string bottom = await Queue();
            await client.MoveInQueueAsync(await client.ListAllAsync(), [mineGid, twoGid], "down");
            string stays = await Queue();
            await client.MoveInQueueAsync(await client.ListAllAsync(), [mineGid, twoGid], "up");
            check(top == "two,mine,four,three" && bottom == "four,three,two,mine" && stays == bottom && await Queue() == "four,two,mine,three", $"DL-25 several that are moved together keep their order, also at the end: {top}; {bottom}; {stays}; {await Queue()}");

            // #629: they move in one step, so a lost answer or a call that never went out leaves no half of it.
            client.SilentForVerification = m => m == "aria2.changePosition";
            List<(string Gid, string Error)> cut, step, lost;
            string afterCut, afterStep;
            try
            {
                cut = await client.MoveInQueueAsync(await client.ListAllAsync(), [mineGid, twoGid], "top");
                afterCut = await Queue();
                step = await client.MoveInQueueAsync(await client.ListAllAsync(), [mineGid, twoGid], "down");
                afterStep = await Queue();
            }
            finally { client.SilentForVerification = null; }
            client.OfflineForVerification = m => m == "aria2.changePosition";
            try { lost = await client.MoveInQueueAsync(await client.ListAllAsync(), [mineGid, twoGid], "bottom"); }
            finally { client.OfflineForVerification = null; }
            check(cut.Count == 0 && afterCut == "two,mine,four,three" && step.Select(e => e.Gid).SequenceEqual([twoGid, mineGid]) && afterStep == "four,two,mine,three" && lost.Select(e => e.Gid).SequenceEqual([twoGid, mineGid]) && await Queue() == afterStep,
                $"DL-25 a lost answer at an end of the queue is looked up, of one step both are told, and what was not sent moved nothing: {afterCut} ({cut.Count}); {afterStep} ({step.Count}); {await Queue()} ({lost.Count})");

            // --- starting at once ---
            Close();
            var early = await Ask("change", new() { ["submission"] = three, ["start"] = "now", ["review"] = "never" });
            var start = await Ask("change", new() { ["submission"] = four, ["start"] = "now" });
            check(Of(early.Say, "state") == "needs_owner" && start.Exit == 0 && Clean(start.Say) && reviews == 2 && await Is("change-four.bin", "active") && await Is("change-one.bin", "waiting"),
                $"PROG-19 the first of the queue starts at once in place of one of its own; one behind a download of the owner is asked for: {start.Say.ToJsonString()} {early.Say.ToJsonString()}");

            // --- PROG-18: options, each on its own ---
            string gid = await Gid("change-two.bin"), run = await Gid("change-four.bin");
            var set = await Ask("change", new() { ["submission"] = two, ["options"] = new JsonObject { ["cookies"] = "a=b", ["headers"] = new JsonArray("X-One: 1"), ["download_limit_kb"] = 20, ["referer"] = "http://files.example/page" } });
            var head = await Ask("change", new() { ["submission"] = two, ["options"] = new JsonObject { ["headers"] = new JsonArray("X-Two: 2") } });
            var now = await client.GetOptionsAsync(gid);
            var clear = await Ask("change", new() { ["submission"] = two, ["options"] = new JsonObject { ["cookies"] = "", ["referer"] = "" } });
            var then = await client.GetOptionsAsync(gid);
            check(set.Exit == 0 && head.Exit == 0 && clear.Exit == 0 && Clean(set.Say) && Clean(head.Say) && Clean(clear.Say) && reviews == 2 && now.GetValueOrDefault("header")?.Split('\n').Order().SequenceEqual(["Cookie: a=b", "X-Two: 2"]) == true && now.GetValueOrDefault("referer") == "http://files.example/page"
                && then.GetValueOrDefault("header") == "X-Two: 2" && string.IsNullOrEmpty(then.GetValueOrDefault("referer")) && then.GetValueOrDefault("max-download-limit") is "20K" or "20480",
                $"PROG-18, PROG-19 a changed option leaves the others, a header the cookies and the other way round: {now.GetValueOrDefault("header")?.Replace("\n", ", ")} then {then.GetValueOrDefault("header")}, limit {then.GetValueOrDefault("max-download-limit")}; {set.Say.ToJsonString()}");
            var live = await Ask("change", new() { ["submission"] = four, ["options"] = new JsonObject { ["connections"] = 2 } });
            check(live.Exit == 0 && Clean(live.Say) && (await client.GetOptionsAsync(run)).GetValueOrDefault("split") == "2" && await Is("change-four.bin", "active"), "PROG-19 a running download takes an option and runs on: " + live.Say.ToJsonString());
            var wrong = await Ask("change", new() { ["submission"] = two, ["options"] = new JsonObject { ["connections"] = 99 } });
            var name = await Ask("change", new() { ["submission"] = two, ["options"] = new JsonObject { ["name"] = "other.bin" } });
            var nothing = await Ask("change", new() { ["submission"] = two });
            var number = await Ask("change", new() { ["submission"] = two, ["files"] = new JsonArray(2), ["queue"] = "up" });
            check(Of(wrong.Say, "reason") == "bad_option" && name.Exit == 2 && nothing.Exit == 2 && Of(number.Say, "state") == "refused", $"PROG-18 a wrong option, one that cannot change, no change and a wrong number are refused: {wrong.Say.ToJsonString()} {name.Say.ToJsonString()} {nothing.Say.ToJsonString()} {number.Say.ToJsonString()}");

            // --- cancel and delete ---
            string file = Path.Combine(outDir, "change-four.bin");
            bool there = await WaitUntilAsync(() => Task.FromResult(File.Exists(file) && File.Exists(file + ".aria2")), TimeSpan.FromSeconds(15));
            var keep = await Ask("cancel", new() { ["submission"] = four, ["delete_files"] = true, ["review"] = "never" });
            var no = await Ask("cancel", new() { ["submission"] = four, ["delete_files"] = true });
            bool still = File.Exists(file) && File.Exists(file + ".aria2") && await Gid("change-four.bin") == run;
            Apply();
            var gone = await Ask("cancel", new() { ["submission"] = four, ["delete_files"] = true });
            check(there && still && Of(keep.Say, "state") == "needs_owner" && Of(no.Say, "state") == "declined" && Rows().Contains("Deletes what was downloaded", StringComparison.Ordinal) && gone.Exit == 0 && Clean(gone.Say) && State(gone.Say) == "cancelled"
                && gone.Say["deleted"]!.AsArray().Select(p => (string)p).Contains(file, StringComparer.OrdinalIgnoreCase) && !File.Exists(file) && !File.Exists(file + ".aria2") && await Gid("change-four.bin") == null,
                $"PROG-19 deleting is asked each time; closed, the row and its files stay, and with the owner's word they go: {gone.Say.ToJsonString()}");
            var plain = await Ask("cancel", new() { ["submission"] = one });
            check(plain.Exit == 0 && plain.Say["deleted"] == null && File.Exists(Path.Combine(outDir, "change-one.bin")) && reviews == 4, "PROG-07 cancel alone keeps what was downloaded: " + plain.Say.ToJsonString());
            // The same file in a second submission: one download. For the same program it is still its own.
            string twin = Id((await Ask("submit", new() { ["key"] = "twin", ["folder"] = outDir, ["links"] = new JsonArray($"http://127.0.0.1:{fixturePort}/atonce/change-two.bin"), ["options"] = new JsonObject { ["name"] = "change-two.bin" } })).Say);
            Close();
            string pair = (await Mine()).Single(i => i.Name.StartsWith("change-two", StringComparison.Ordinal)).Gid, pairFile = Path.Combine(outDir, "change-two.bin");
            async Task<string> Behind(string submission, string by = null)
            {
                var more = new JsonObject { ["submission"] = submission };
                if (by != null) more["program"] = new JsonObject { ["name"] = "Other", ["key"] = by };
                return (await Ask("status", more)).Say["submission"]?["files"]?[0]?["download"]?.ToString();
            }
            var mineToo = await Ask("pause", new() { ["submission"] = two, ["review"] = "never" });
            var onAgain = await Ask("resume", new() { ["submission"] = two, ["review"] = "never" });
            check(await Behind(two) == pair && await Behind(twin) == pair && mineToo.Exit == 0 && Clean(mineToo.Say) && onAgain.Exit == 0, $"Contract 6 two submissions of one program have one download, and it is the program's own: {mineToo.Say.ToJsonString()}");

            // Another program has it too: every form of a request asks, and what one lets go of runs on for the other.
            var (_, otherKey) = list.Allow(null, "Other", @"C:\Made up\other.exe", outDir);
            string mate = Id((await Ask("submit", new() { ["program"] = new JsonObject { ["name"] = "Other", ["key"] = otherKey }, ["key"] = "mate", ["folder"] = outDir, ["links"] = new JsonArray($"http://127.0.0.1:{fixturePort}/atonce/change-two.bin"), ["options"] = new JsonObject { ["name"] = "change-two.bin" } })).Say);
            var queue = await client.ListAllAsync();
            if (queue.First(i => i.Gid == pair).Status != "active") await client.StartNowAsync([.. queue.Where(i => i.Gid == pair)], queue);
            bool goes = await Is("change-two.bin", "active") && await WaitUntilAsync(() => Task.FromResult(File.Exists(pairFile)), TimeSpan.FromSeconds(15));
            var bySubmission = await Ask("pause", new() { ["submission"] = two, ["review"] = "never" });
            var byOld = await Ask("pause", new() { ["full"] = false, ["submission"] = two, ["review"] = "never" });
            var byList = await Ask("pause", new() { ["downloads"] = new JsonArray(pair), ["review"] = "never" });
            check(goes && await Behind(mate, otherKey) == pair && new[] { bySubmission, byOld, byList }.All(x => Of(x.Say, "state") == "needs_owner") && await Is("change-two.bin", "active"),
                $"Contract 6 a download another program uses is stopped by no form of a request without the owner: {bySubmission.Say.ToJsonString()} {byOld.Say.ToJsonString()} {byList.Say.ToJsonString()}");
            var letGo = await Ask("cancel", new() { ["submission"] = twin, ["review"] = "never" });
            check(letGo.Exit == 0 && State(letGo.Say) == "cancelled" && await Is("change-two.bin", "active"), $"PROG-07 cancel lets go of this submission's part, and the download runs on: {letGo.Say.ToJsonString()}");
            Apply();
            var stay = await Ask("cancel", new() { ["downloads"] = new JsonArray(pair), ["delete_files"] = true });
            check(stay.Exit == 0 && stay.Say["deleted"]!.AsArray().Count == 0 && stay.Say["kept"]!.AsArray().Any(k => string.Equals((string)k["path"], pairFile, StringComparison.OrdinalIgnoreCase)) && File.Exists(pairFile),
                $"Contract 6 files that several submissions use stay with the owner's word too, and the answer says so: {stay.Say.ToJsonString()}");
            Close();

            // --- PROG-18: a sign-in for the site ---
            int was = reviews;
            JsonObject Signed(string review) => new() { ["key"] = "sign", ["folder"] = outDir, ["links"] = new JsonArray(web.At("/programs/signed.bin")), ["options"] = new JsonObject { ["sign_in"] = new JsonObject { ["user"] = SignInFixture.User, ["password"] = SignInFixture.Password } }, ["review"] = review };
            var unsigned = await Ask("submit", Signed("never"));
            bool none = DownloadSignIns.List(client).All(s => s.Host != "127.0.0.1");
            Apply();
            var signed = await Ask("submit", Signed("ask"));
            check(Of(unsigned.Say, "state") == "needs_owner" && none && signed.Exit == 0 && reviews == was + 1 && Rows().Contains("Saves a sign-in for 127.0.0.1", StringComparison.Ordinal) && !Rows().Contains(SignInFixture.Password, StringComparison.Ordinal)
                && DownloadSignIns.List(client).Any(s => s.Host == "127.0.0.1" && s.User == SignInFixture.User) && !signed.Say.ToJsonString().Contains(SignInFixture.Password, StringComparison.Ordinal), "PROG-18 a sign-in is saved only with the owner's word, and its password is shown nowhere: " + signed.Say.ToJsonString());
            // The folder changes while the owner is asked, and the second question is closed: nothing was added, and the sign-in of before stands.
            DownloadSignIns.Save("127.0.0.1", "before", "kept", client);
            client.UpdateSettings(s => { s.Dir = outDir; s.Folders.Enabled = false; });
            await Task.Delay(2500); // the service takes changed settings within 2 s
            int seen = 0;
            DownloadChangeWindow.ShownForVerification = async w =>
            {
                if (seen++ > 0) return;
                client.UpdateSettings(s => s.Dir = elsewhere);
                await Task.Delay(2500);
                await w.ApplyForVerification();
            };
            var moved = Signed("ask"); moved["key"] = "sign-moved"; moved.Remove("folder");
            var unmoved = await Ask("submit", moved);
            check(seen == 2 && Of(unmoved.Say, "state") == "declined" && DownloadSignIns.List(client).Any(s => s.Host == "127.0.0.1" && s.User == "before") && RemoteCredentials.Read(DownloadsSecrets.SiteTarget("127.0.0.1")) == "kept",
                $"PROG-18 a refused add leaves the sign-in that was saved before: {seen} {unmoved.Say.ToJsonString()}");
            DownloadSignIns.Remove("127.0.0.1", client);

            // --- PROG-16: the folder of the settings ---
            Close();
            // The queue of the parts above would hold the only place.
            foreach (var i in await Mine()) await client.RemoveAndDeleteAsync(i.Gid, true);
            client.UpdateSettings(s => { s.Dir = elsewhere; s.Folders.Enabled = false; });
            await Task.Delay(2500); // the service takes changed settings within 2 s
            JsonObject Unplaced(string k) => new() { ["key"] = k, ["links"] = new JsonArray(web.At($"/programs/{k}.bin")), ["review"] = "never" };
            var outside = await Ask("submit", Unplaced("place-one"));
            client.UpdateSettings(s => s.Dir = outDir);
            await Task.Delay(2500);
            var trial = Unplaced("place-two"); trial["dry_run"] = true;
            var dry = await Ask("submit", trial);
            var inside = await Ask("submit", Unplaced("place-two"));
            bool placed = await WaitUntilAsync(() => Task.FromResult(File.Exists(Path.Combine(outDir, "place-two.bin"))), TimeSpan.FromSeconds(20));
            check(Of(outside.Say, "state") == "needs_owner" && Of(dry.Say, "review") == "false" && inside.Exit == 0 && placed && inside.Say["submission"]!.AsObject()["folder"] == null,
                $"PROG-16 without a folder that of the settings holds, and it needs no review only inside the program's own: {outside.Say.ToJsonString()} {dry.Say.ToJsonString()} {inside.Say.ToJsonString()}");

            // --- PROG-14, PROG-17, #856, #860: TorBox (cold site list first) ---
            RemoteCredentials.Write(web.Credential, "TorBox", TestKey);
            client.UpdateSettings(s => (s.TorBox.Enabled, s.TorBox.Use, s.MaxConcurrent) = (true, "both", 5));
            await Task.Delay(2500);
            // #860: cold service, unlisted full submit of a host link names TorBox in review; declined adds nothing, approved completes.
            Close();
            var coldDeclineReq = new JsonObject { ["protocol"] = 1, ["request"] = "submit", ["full"] = true, ["program"] = new JsonObject { ["name"] = "ColdUnlisted" }, ["key"] = "cold-decline", ["folder"] = outDir, ["links"] = new JsonArray("https://rapid-fixture.example/cold-decline.bin") };
            var (_, coldDeclineRaw) = await command.AnswerAsync(Encoding.UTF8.GetBytes(coldDeclineReq.ToJsonString())).WaitAsync(TimeSpan.FromSeconds(90));
            var coldDeclineSay = JsonNode.Parse(coldDeclineRaw)!.AsObject();
            string coldDeclineRows = Rows();
            Apply();
            var coldApproveReq = new JsonObject { ["protocol"] = 1, ["request"] = "submit", ["full"] = true, ["program"] = new JsonObject { ["name"] = "ColdUnlisted" }, ["key"] = "cold-approve", ["folder"] = outDir, ["links"] = new JsonArray("https://rapid-fixture.example/cold-approve.bin") };
            var (coldApproveExit, coldApproveRaw) = await command.AnswerAsync(Encoding.UTF8.GetBytes(coldApproveReq.ToJsonString())).WaitAsync(TimeSpan.FromSeconds(90));
            var coldApproveSay = JsonNode.Parse(coldApproveRaw)!.AsObject();
            string coldApproveId = Id(coldApproveSay);
            (int Exit, JsonObject Say) coldEnd = default;
            bool coldCame = coldApproveExit == 0 && await WaitUntilAsync(async () =>
            {
                var stReq = new JsonObject { ["protocol"] = 1, ["request"] = "status", ["full"] = true, ["submission"] = coldApproveId };
                var (ex, raw) = await command.AnswerAsync(Encoding.UTF8.GetBytes(stReq.ToJsonString())).WaitAsync(TimeSpan.FromSeconds(90));
                coldEnd = (ex, JsonNode.Parse(raw)!.AsObject());
                return State(coldEnd.Say) == "complete";
            }, TimeSpan.FromSeconds(60));
            check(Of(coldDeclineSay, "state") == "declined" && coldDeclineRows.Contains("Through TorBox, with your account", StringComparison.Ordinal)
                && coldApproveExit == 0 && coldCame && File.Exists((string)coldEnd.Say["submission"]!["files"]![0]!["path"]),
                $"#860 cold unlisted full submit discovers TorBox host, declined adds nothing, approved completes: {coldDeclineRaw} | {coldDeclineRows} | {coldApproveRaw}");
            string magnet = "magnet:?xt=urn:btih:" + MagnetHash + "&dn=Fixture+film";
            var quiet = await Ask("find", new() { ["links"] = new JsonArray(magnet) });
            var untold = await Ask("find", new() { ["links"] = new JsonArray(magnet), ["torbox"] = true, ["review"] = "never" });
            var unsent = await Ask("submit", new() { ["key"] = "film", ["folder"] = outDir, ["links"] = new JsonArray(magnet), ["torbox"] = true, ["review"] = "never" });
            list.SetRights(me.Id, r => r with { TorBox = true });
            var autoFind = await Ask("find", new() { ["links"] = new JsonArray(magnet) });
            var noTbFind = await Ask("find", new() { ["links"] = new JsonArray(magnet), ["torbox"] = false });
            var noTbSent = await Ask("submit", new() { ["key"] = "film-no-tb", ["folder"] = outDir, ["links"] = new JsonArray(magnet), ["torbox"] = false, ["review"] = "never" });
            var told = await Ask("find", new() { ["links"] = new JsonArray(magnet), ["torbox"] = true });
            check(quiet.Exit == 0 && quiet.Say["links"]![0]!["torbox_ready"] == null && Of(untold.Say, "state") == "needs_owner" && Of(unsent.Say, "state") == "needs_owner"
                && (bool?)autoFind.Say["links"]?[0]?["torbox_ready"] == true && noTbFind.Exit == 0 && noTbFind.Say["links"]![0]!["torbox_ready"] == null && Of(noTbSent.Say, "state") == "needs_owner"
                && (bool?)told.Say["links"]?[0]?["torbox_ready"] == true,
                $"TBX-1..3 omitted torbox follows the right, false disables it, true without right asks: {quiet.Say["links"]?.ToJsonString()} {autoFind.Say["links"]?.ToJsonString()} {noTbFind.Say["links"]?.ToJsonString()}");
            var sent = await Ask("submit", new() { ["key"] = "film", ["folder"] = outDir, ["links"] = new JsonArray(magnet) });
            string film = Id(sent.Say);
            (int Exit, JsonObject Say) end = default;
            bool came = await WaitUntilAsync(async () => State((end = await Ask("status", new() { ["submission"] = film })).Say) == "complete", TimeSpan.FromSeconds(60));
            check(sent.Exit == 0 && came && end.Say["submission"]!["files"]!.AsArray().Count == 2 && end.Say["submission"]!["files"]!.AsArray().All(f => File.Exists((string)f["path"])),
                "TBX-1 a magnet without torbox goes through TorBox as its two files, without the right to upload: " + end.Say?.ToJsonString());
            // TBX-4: plain submit of a file host link through TorBox: status as job, pause, resume, status as file, cancel, unchanged plain format.
            async Task<(int Exit, JsonObject Say)> Plain(JsonObject body)
            {
                body["protocol"] = 1;
                body["program"] = new JsonObject { ["name"] = "Changer", ["key"] = key };
                var (ex, raw) = await command.AnswerAsync(Encoding.UTF8.GetBytes(body.ToJsonString())).WaitAsync(TimeSpan.FromSeconds(90));
                return (ex, JsonNode.Parse(raw)!.AsObject());
            }
            static bool PlainShape(JsonObject say) => say["submission"]?["files"] is JsonArray arr && arr.Count > 0 && arr.All(f => f["source"] == null && f["torbox"] == null && f["download"] == null);
            var plainSub = await Plain(new() { ["request"] = "submit", ["key"] = "plain-tbx-1", ["folder"] = outDir, ["links"] = new JsonArray("https://rapid-fixture.example/plain-tbx.bin") });
            string plainId = Id(plainSub.Say);
            var plainPaused = await Plain(new() { ["request"] = "pause", ["submission"] = plainId });
            var plainJobStatus = await Plain(new() { ["request"] = "status", ["submission"] = plainId });
            var plainResumed = await Plain(new() { ["request"] = "resume", ["submission"] = plainId });
            (int Exit, JsonObject Say) plainEnd = default;
            bool plainDone = await WaitUntilAsync(async () => State((plainEnd = await Plain(new() { ["request"] = "status", ["submission"] = plainId })).Say) == "complete", TimeSpan.FromSeconds(60));
            var plainSub2 = await Plain(new() { ["request"] = "submit", ["key"] = "plain-tbx-2", ["folder"] = outDir, ["links"] = new JsonArray("https://rapid-fixture.example/plain-tbx-cancel.bin") });
            var plainCancelled = await Plain(new() { ["request"] = "cancel", ["submission"] = Id(plainSub2.Say) });
            check(plainSub.Exit == 0 && PlainShape(plainSub.Say) && plainPaused.Exit == 0 && State(plainJobStatus.Say) == "paused" && PlainShape(plainJobStatus.Say)
                && plainResumed.Exit == 0 && plainDone && PlainShape(plainEnd.Say) && File.Exists((string)plainEnd.Say["submission"]!["files"]![0]!["path"])
                && plainCancelled.Exit == 0 && State(plainCancelled.Say) == "cancelled" && PlainShape(plainCancelled.Say),
                $"TBX-4 plain submit/status/pause/resume/cancel through TorBox keeps plain format: {plainSub.Say.ToJsonString()} {plainEnd.Say?.ToJsonString()}");
            // #861 / #875: unlisted plain and full submit of a page resolving to a magnet resolve the page normally with zero TorBox hash lookups before review.
            int lookupsBefore = web.CacheLookups;
            Close();
            var plainMagnetReq = new JsonObject { ["protocol"] = 1, ["request"] = "submit", ["program"] = new JsonObject { ["name"] = "Stranger" }, ["key"] = "unlisted-plain-mag", ["folder"] = outDir, ["links"] = new JsonArray(web.At("/page-magnet")) };
            var (pmExit, pmRaw) = await command.AnswerAsync(Encoding.UTF8.GetBytes(plainMagnetReq.ToJsonString())).WaitAsync(TimeSpan.FromSeconds(90));
            var pmSay = JsonNode.Parse(pmRaw)!.AsObject();
            bool plainResolved = Of(pmSay, "reason") == "not_supported" && pmRaw.Contains("magnet:", StringComparison.OrdinalIgnoreCase);
            check(pmExit != 0 && plainResolved && web.CacheLookups == lookupsBefore, $"#861/#875 unlisted plain submit resolves page with zero TorBox hash lookups before review: lookups {lookupsBefore} -> {web.CacheLookups} ({pmRaw})");
            int lookupsBeforeFull = web.CacheLookups;
            Close();
            var fullMagnetReq = new JsonObject { ["protocol"] = 1, ["request"] = "submit", ["full"] = true, ["program"] = new JsonObject { ["name"] = "Stranger" }, ["key"] = "unlisted-full-mag", ["folder"] = outDir, ["links"] = new JsonArray(web.At("/page-magnet")) };
            var (fmExit, fmRaw) = await command.AnswerAsync(Encoding.UTF8.GetBytes(fullMagnetReq.ToJsonString())).WaitAsync(TimeSpan.FromSeconds(90));
            check(fmExit != 0 && web.CacheLookups == lookupsBeforeFull, $"#861/#875 unlisted full submit makes zero TorBox hash lookups before review: lookups {lookupsBeforeFull} -> {web.CacheLookups} ({fmRaw})");
            // TBX-7: unlisted submit with omitted torbox follows the setting and names TorBox in the review.
            Close();
            var unlistedReq = new JsonObject { ["protocol"] = 1, ["request"] = "submit", ["full"] = true, ["program"] = new JsonObject { ["name"] = "Stranger" }, ["key"] = "unlisted-tbx", ["folder"] = outDir, ["links"] = new JsonArray(magnet) };
            await command.AnswerAsync(Encoding.UTF8.GetBytes(unlistedReq.ToJsonString())).WaitAsync(TimeSpan.FromSeconds(90));
            check(Rows().Contains("Through TorBox, with your account", StringComparison.Ordinal), "TBX-7 unlisted submit names TorBox in review: " + Rows());
            // #862: kept find session follows current Use TorBox for setting at submit (both -> hosters -> both).
            var keptFind = await Ask("find", new() { ["links"] = new JsonArray(magnet) });
            string keptSession = (string)keptFind.Say["session"], keptSource = (string)keptFind.Say["links"]![0]!["source"];
            client.UpdateSettings(s => s.TorBox.Use = "hosters");
            await Task.Delay(2500);
            var keptOff = await Ask("submit", new() { ["key"] = "kept-862-off", ["folder"] = outDir, ["session"] = keptSession, ["take"] = new JsonArray(new JsonObject { ["source"] = keptSource }), ["review"] = "never" });
            client.UpdateSettings(s => s.TorBox.Use = "both");
            await Task.Delay(2500);
            var keptOn = await Ask("submit", new() { ["key"] = "kept-862-on", ["folder"] = outDir, ["session"] = keptSession, ["take"] = new JsonArray(new JsonObject { ["source"] = keptSource }), ["review"] = "never" });
            check(Of(keptOff.Say, "state") == "needs_owner" && keptOn.Exit == 0,
                $"#862 kept session obeys current Use TorBox for at submit: off={keptOff.Say.ToJsonString()} on={keptOn.Say.ToJsonString()}");
            // #862: plain unlisted submit whose Use TorBox for changes while review is open re-shows review without TorBox and adds once.
            web.MediaFireOnTorBox = true;
            await client.TorBoxSitesAsync();
            int guardPass = 0; bool firstHadTb = false, secondHadTb = false;
            DownloadChangeWindow.ShownForVerification = async w =>
            {
                guardPass++;
                bool hasTb = w.RowsForVerification.Any(r => r.Contains("Through TorBox", StringComparison.Ordinal));
                if (guardPass == 1)
                {
                    firstHadTb = hasTb;
                    client.UpdateSettings(s => s.TorBox.Use = "torrents");
                    await Task.Delay(2500);
                }
                else secondHadTb = hasTb;
                await w.ApplyForVerification();
            };
            var guardReq = new JsonObject { ["protocol"] = 1, ["request"] = "submit", ["program"] = new JsonObject { ["name"] = "Stranger" }, ["key"] = "plain-guard-862", ["folder"] = outDir, ["links"] = new JsonArray("https://www.mediafire.com/file/guardkey/fresh.bin/file") };
            var (guardExit, guardRaw) = await command.AnswerAsync(Encoding.UTF8.GetBytes(guardReq.ToJsonString())).WaitAsync(TimeSpan.FromSeconds(90));
            var guardSay = JsonNode.Parse(guardRaw)!.AsObject();
            web.MediaFireOnTorBox = false;
            client.UpdateSettings(s => s.TorBox.Use = "both");
            await Task.Delay(2500);
            await client.TorBoxSitesAsync();
            check(guardExit == 0 && guardPass == 2 && firstHadTb && !secondHadTb && PlainShape(guardSay),
                $"#862 plain submit route_changed re-shows review without TorBox and adds once: pass={guardPass} first={firstHadTb} second={secondHadTb} {guardRaw}");
            // #872: plain unlisted submit with Allow ticked when route changes returns not_added with the one-time grant and queues nothing.
            web.MediaFireOnTorBox = true;
            await client.TorBoxSitesAsync();
            int grantPass = 0;
            DownloadChangeWindow.ShownForVerification = async w =>
            {
                grantPass++;
                w.AllowForVerification();
                client.UpdateSettings(s => s.TorBox.Use = "torrents");
                await Task.Delay(2500);
                await w.ApplyForVerification();
            };
            var grantReq = new JsonObject { ["protocol"] = 1, ["request"] = "submit", ["program"] = new JsonObject { ["name"] = "StrangerGrant" }, ["key"] = "plain-grant-872", ["folder"] = outDir, ["links"] = new JsonArray("https://www.mediafire.com/file/grantkey/fresh.bin/file") };
            var (grantExit, grantRaw) = await command.AnswerAsync(Encoding.UTF8.GetBytes(grantReq.ToJsonString())).WaitAsync(TimeSpan.FromSeconds(90));
            var grantSay = JsonNode.Parse(grantRaw)!.AsObject();
            string grantKey = (string)grantSay["program"]?["key"];
            if (grantKey != null && list.ByKey(grantKey) is { } granted) list.Remove(granted.Id);
            web.MediaFireOnTorBox = false;
            client.UpdateSettings(s => s.TorBox.Use = "both");
            await Task.Delay(2500);
            await client.TorBoxSitesAsync();
            check(grantExit != 0 && grantPass == 1 && Of(grantSay, "state") == "refused" && Of(grantSay, "reason") == "not_added" && !string.IsNullOrEmpty(grantKey) && grantSay["submission"] == null,
                $"#872 plain route_changed with grant returns not_added with key once and no submission: {grantRaw}");
            // #874: changing only a listed program's TorBox right while its outside-folder review is open refreshes the review (plain and full).
            string outside874 = Path.Combine(profile, "outside-874");
            Directory.CreateDirectory(outside874);
            web.MediaFireOnTorBox = true;
            await client.TorBoxSitesAsync();
            foreach (bool fullMode in new[] { false, true })
            {
                list.SetRights(me.Id, r => r with { TorBox = false });
                int rPass = 0; bool rFirst = false, rSecond = false;
                DownloadChangeWindow.ShownForVerification = async w =>
                {
                    rPass++;
                    bool hasTb = w.RowsForVerification.Any(r => r.Contains("Through TorBox", StringComparison.Ordinal));
                    if (rPass == 1)
                    {
                        rFirst = hasTb;
                        list.SetRights(me.Id, r => r with { TorBox = true });
                    }
                    else rSecond = hasTb;
                    await w.ApplyForVerification();
                };
                var rReq = new JsonObject
                {
                    ["protocol"] = 1, ["request"] = "submit", ["program"] = new JsonObject { ["name"] = "Changer", ["key"] = key },
                    ["key"] = fullMode ? "right-874-full" : "right-874-plain", ["folder"] = outside874,
                    ["links"] = new JsonArray("https://www.mediafire.com/file/right874/fresh.bin/file"),
                };
                if (fullMode) rReq["full"] = true;
                var (rExit, rRaw) = await command.AnswerAsync(Encoding.UTF8.GetBytes(rReq.ToJsonString())).WaitAsync(TimeSpan.FromSeconds(90));
                check(rExit == 0 && rPass == 2 && !rFirst && rSecond,
                    $"#874 changing listed program TorBox right during open review refreshes review (full={fullMode}): pass={rPass} first={rFirst} second={rSecond} {rRaw}");
            }
            web.MediaFireOnTorBox = false;
            await client.TorBoxSitesAsync();
            // #856: identity hash of omitted torbox matches pre-update (torbox: false) for repeated keys.
            var repFirst = await Ask("submit", new() { ["key"] = "film-rep", ["folder"] = outDir, ["links"] = new JsonArray(web.At("/programs/tbx-rep.bin")), ["torbox"] = false });
            var repAgain = await Ask("submit", new() { ["key"] = "film-rep", ["folder"] = outDir, ["links"] = new JsonArray(web.At("/programs/tbx-rep.bin")) });
            check(repFirst.Exit == 0 && repAgain.Exit == 0 && (bool?)repAgain.Say["repeated"] == true && Id(repAgain.Say) == Id(repFirst.Say),
                $"#856 repeated key with omitted torbox matches prior hash: {repFirst.Say.ToJsonString()} {repAgain.Say.ToJsonString()}");

            // --- #634: starting several at once by number ---
            foreach (var i in await Mine()) await client.RemoveAndDeleteAsync(i.Gid, true);
            client.UpdateSettings(s => (s.MaxConcurrent, s.ConcurrentBelowKbps) = (2, 0));
            await WaitUntilAsync(async () => await client.PlacesByNumberAsync() == 2, TimeSpan.FromSeconds(10));
            for (int n = 1; n <= 5; n++) await Submit($"change-s{n}.bin");
            bool readyTwo = await Is("change-s1.bin", "active") && await Is("change-s2.bin", "active")
                && await Is("change-s3.bin", "waiting") && await Is("change-s4.bin", "waiting") && await Is("change-s5.bin", "waiting");
            var snap2 = await client.ListAllAsync();
            var twoErr = await client.StartNowAsync([snap2.First(i => i.Name == "change-s3.bin"), snap2.First(i => i.Name == "change-s4.bin")], snap2);
            bool swapped = await Is("change-s3.bin", "active") && await Is("change-s4.bin", "active")
                && await Is("change-s1.bin", "waiting") && await Is("change-s2.bin", "waiting");
            var snap3 = await client.ListAllAsync();
            var s5 = snap3.First(i => i.Name == "change-s5.bin");
            var threeErr = await client.StartNowAsync([snap3.First(i => i.Name == "change-s1.bin"), snap3.First(i => i.Name == "change-s2.bin"), s5], snap3);
            bool twoOfThree = await Is("change-s1.bin", "active") && await Is("change-s2.bin", "active");
            // Neither the places nor a pause may fail without a word.
            var snap4 = await client.ListAllAsync();
            DownloadItem s3 = snap4.First(i => i.Name == "change-s3.bin"), s4 = snap4.First(i => i.Name == "change-s4.bin");
            List<(string Gid, string Error)> unread, unpaused;
            client.SilentForVerification = m => m == "aria2.getGlobalOption";
            try { unread = await client.StartNowAsync([s3, s4], snap4); }
            finally { client.SilentForVerification = null; }
            client.OfflineForVerification = m => m == "aria2.pause";
            try { unpaused = await client.StartNowAsync([s3], snap4); }
            finally { client.OfflineForVerification = null; }
            check(unread.Select(e => e.Gid).SequenceEqual([s3.Gid, s4.Gid]) && unpaused is [{ } waits] && waits.Gid == s3.Gid && waits.Error.Contains("could not be paused", StringComparison.Ordinal)
                && await Is("change-s1.bin", "active") && await Is("change-s2.bin", "active") && await Is("change-s3.bin", "waiting"),
                $"DL-48 every one that did not start is told, also when the places cannot be read or no room could be made: {string.Join(" | ", unread.Concat(unpaused).Select(e => e.Error))}");
            // #644: a pause that the engine cannot write down is one, and says so.
            string unsaved = null;
            client.SilentForVerification = m => m == "aria2.saveSession";
            try { await client.PauseAsync(s4.Gid); }
            catch (DownloadUncertainOutcomeException ex) { unsaved = ex.Message; }
            finally { client.SilentForVerification = null; }
            check(unsaved?.StartsWith("It is paused, but", StringComparison.Ordinal) == true && await Is("change-s4.bin", "paused"), "DL-34 a pause that could not be saved is not told as if it were: " + unsaved);
            check(readyTwo && twoErr.Count == 0 && swapped && threeErr.Count == 1 && threeErr[0].Gid == s5.Gid && twoOfThree,
                $"DL-48 starting two by number makes room for both, and a third beyond two places is reported: {twoErr.Count}, swapped={swapped}, {threeErr.Count}");
        }
        finally
        {
            client.SilentForVerification = null;
            client.OfflineForVerification = null;
            DownloadChangeWindow.ShownForVerification = null;
            client.UpdateSettings(s => { (s.MaxConcurrent, s.ConcurrentBelowKbps, s.Dir) = (before.MaxConcurrent, before.ConcurrentBelowKbps, before.Dir); s.Folders.Enabled = before.Folders.Enabled; (s.TorBox.Enabled, s.TorBox.Use) = (before.TorBox.Enabled, before.TorBox.Use); });
            foreach (var i in await Mine()) await client.RemoveAndDeleteAsync(i.Gid, true);
            list.Remove(me.Id);
            await Task.Delay(2500);
        }
    }
}
#endif
