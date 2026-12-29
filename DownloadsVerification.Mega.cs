#if DEBUG
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace FileExplorer;

// MEGA-R1, MEGA-R4 to MEGA-R9 (docs/DOWNLOADS-MEGA.md): the whole way with a made-up Mega of this process. Nothing asks mega.nz.
internal static partial class DownloadsVerification
{
    const string MegaApi = "g.api.mega.co.nz";
    static readonly byte[] MegaFolderKey = [.. Enumerable.Repeat((byte)7, 16)], MegaFileKey = [.. Enumerable.Range(16, 16).Select(i => (byte)i)], MegaPlain = "0123456789"u8.ToArray();

    static string Url64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    static byte[] Mixed(byte[] a, byte[] b) => [.. a.Select((x, i) => (byte)(x ^ (i < b.Length ? b[i] : 0)))];
    static string MegaName(string name, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return Url64(aes.EncryptCbc(Zeroed(Encoding.UTF8.GetBytes("MEGA" + JsonSerializer.Serialize(new { n = name }))), new byte[16], PaddingMode.None));
    }

    /// The ten bytes as Mega keeps them, and the key that opens and checks them.
    static (byte[] Coded, byte[] Key) MegaFile()
    {
        byte[] nonce = [.. Enumerable.Range(0xa0, 8).Select(i => (byte)i)];
        byte[] mac = Ecb(MegaFileKey, Mixed([.. nonce, .. nonce], MegaPlain)), whole = Ecb(MegaFileKey, mac);
        byte[] ends = [.. nonce, .. Mixed(whole[..4], whole[4..8]), .. Mixed(whole[8..12], whole[12..])];
        return (Mixed(MegaPlain, Ecb(MegaFileKey, [.. nonce, .. new byte[8]])), [.. Mixed(MegaFileKey, ends), .. ends]);
    }

    /// A shared folder with this many files, the last four digits of its name.
    static string MegaFolder(int files, string place = "") => $"https://mega.nz/folder/MMMM{files:0000}#{Url64(MegaFolderKey)}{place}";

    sealed partial class LinksFixture
    {
        /// How often the list of a folder was asked for, and an account's sign-in.
        internal int MegaLists, MegaSignIns;

        async Task Mega(HttpListenerContext c, string path, string body)
        {
            string folder = c.Request.QueryString["n"];
            if (path == "/sc") { await Send(c, "0", kind: "application/json"); return; }
            var asked = JsonDocument.Parse(body).RootElement[0];
            string what = asked.GetProperty("a").GetString();
            if (folder == null) { if (what.StartsWith("us", StringComparison.Ordinal)) Interlocked.Increment(ref MegaSignIns); await Send(c, "-9", kind: "application/json"); return; }
            string key = "top00000:" + Url64(Ecb(MegaFolderKey, MegaFile().Key));
            if (what == "g")
            {
                bool address = asked.TryGetProperty("g", out _);
                await Send(c, JsonSerializer.Serialize(new[] { new Dictionary<string, object> { ["s"] = MegaPlain.Length, ["at"] = MegaName(NameOf(asked.GetProperty("n").GetString()), MegaFileKey), [address ? "g" : "x"] = At("/mega/" + asked.GetProperty("n").GetString()) } }), kind: "application/json");
                return;
            }
            Interlocked.Increment(ref MegaLists);
            object Folder(string id, string parent, string name)
            {
                byte[] own = [.. Enumerable.Range(0, 16).Select(i => (byte)(i ^ id[0]))];
                return new { h = id, p = parent, t = 1, a = MegaName(name, own), k = "top00000:" + Url64(Ecb(MegaFolderKey, own)) };
            }
            string[] places = ["top00000", "sub00000", "deep0000"];
            var files = Enumerable.Range(1, int.Parse(folder[4..])).Select(n => (object)new { h = $"m{n:0000000}", p = places[n % 3], t = 0, s = MegaPlain.Length, a = MegaName(NameOf($"m{n:0000000}"), MegaFileKey), k = key });
            await Send(c, JsonSerializer.Serialize(new object[] { new { f = new[] { Folder("top00000", "gone0000", "Shared"), Folder("sub00000", "top00000", "Season 1"), Folder("deep0000", "sub00000", "Extras") }.Concat(files), sn = "one00000000" } }), kind: "application/json");
        }

        static string NameOf(string node) => $"part {node[4..]}.bin";

        static async Task MegaContent(HttpListenerContext c)
        {
            byte[] coded = MegaFile().Coded;
            c.Response.ContentType = "application/octet-stream";
            c.Response.ContentLength64 = coded.Length;
            if (c.Request.HttpMethod != "HEAD") await c.Response.OutputStream.WriteAsync(coded);
        }
    }

    static async Task RunMegaAsync(DownloadsClient client, LinksFixture web, string profile, string pictures, Action<bool, string> check)
    {
        string outDir = Path.Combine(profile, "mega");
        Directory.CreateDirectory(outDir);
        var before = client.ReadSettings();
        var me = new ProgramCaller(client, outDir);
        async Task<int> Rows() => (await client.ListAllAsync())?.Count ?? -1;
        async Task<Said> Found(string link, bool fresh = false)
        {
            var said = await me.Ask("find", fresh ? new() { ["links"] = new JsonArray(link), ["fresh"] = true } : new() { ["links"] = new JsonArray(link) });
            for (int i = 0; i < 60 && (bool?)said.Say["done"] == false; i++) { await Task.Delay(500); said = await me.Ask("find", new() { ["session"] = said.Of("session") }); }
            return said;
        }
        JsonObject Give(string key, string session, bool keep, params string[] sources)
        {
            var o = new JsonObject { ["key"] = key, ["folder"] = Path.Combine(outDir, key), ["start"] = "paused", ["session"] = session, ["take"] = new JsonArray([.. sources.Select(s => new JsonObject { ["source"] = s })]) };
            if (keep) o["keep"] = true;
            return o;
        }
        static string Source(JsonNode link) => (string)link["source"];
        static string Named(JsonNode link) => (string)link["folder"] + "|" + (string)link["name"];
        me.Close();
        try
        {
            // --- 300 files: a plain find names them all, a plain submit takes none, a full one takes all; the site is asked once ---
            int rows = await Rows();
            var plain = await me.Ask("find", new() { ["full"] = false, ["links"] = new JsonArray(MegaFolder(300)) });
            var many = await me.Ask("submit", new() { ["full"] = false, ["key"] = "plain-300", ["folder"] = outDir, ["links"] = new JsonArray(MegaFolder(300)) });
            int none = await Rows();
            var all = await me.Ask("submit", new() { ["key"] = "full-300", ["folder"] = Path.Combine(outDir, "300"), ["start"] = "paused", ["links"] = new JsonArray(MegaFolder(300)) });
            string id = (string)all.Say["submission"]?["id"];
            int added = await Rows() - none;
            check(plain.Exit == 0 && plain.List("files").Count == 300 && many.Of("reason") == "too_many" && none == rows && all.Fine && added == 300 && web.MegaLists == 1 && me.Reviews == 0,
                $"MEGA-R4, MEGA-R7 a folder of 300 files: a plain find names {plain.List("files").Count}, a plain submit is refused ({many.Of("reason")}), a full one adds {added}; the site was asked {web.MegaLists} times");
            if (id != null) await me.Ask("cancel", new() { ["submission"] = id });
            else check(false, "MEGA-R4 the full submit gave no submission: " + all.Text[..Math.Min(400, all.Text.Length)]);

            // --- 501 files: never only the first part; in parts, each file once ---
            rows = await Rows();
            var over = await me.Ask("submit", new() { ["key"] = "full-501", ["folder"] = outDir, ["links"] = new JsonArray(MegaFolder(501)) });
            var first = await me.Ask("find", new() { ["full"] = false, ["links"] = new JsonArray(MegaFolder(501)) });
            check(over.Of("reason") == "too_many" && over.Of("message").Contains("\"keep\": true", StringComparison.Ordinal) && await Rows() == rows && first.List("files").Count == 500 && first.Of("note")?.Contains("501", StringComparison.Ordinal) == true,
                $"MEGA-R4 more than 500 without a choice adds nothing and says how; a plain find says that it is not all: {over.Of("message")} {first.Of("note")}");
            var part = await Found(MegaFolder(501));
            string session = part.Of("session");
            var rest = await me.Ask("find", new() { ["session"] = session, ["from"] = 500 });
            var names = part.List("links").Concat(rest.List("links")).Select(Named).ToHashSet();
            check(part.List("links").Count == 500 && (int?)part.Say["links_total"] == 501 && (int?)part.Say["next_from"] == 500 && rest.List("links").Count == 1 && rest.Say["next_from"] == null && names.Count == 501
                && names.Contains(@"Season 1\Extras|part 0500.bin") && web.MegaLists == 2, $"MEGA-R4 the list is read in parts: {part.List("links").Count} + {rest.List("links").Count} of {part.Say["links_total"]}, {names.Count} names; asked {web.MegaLists} times");
            string last = Source(rest.List("links")[0]), one = Source(part.List("links")[0]), two = Source(part.List("links")[1]);
            var a = await me.Ask("submit", Give("part-a", session, true, last));
            var same = await me.Ask("submit", Give("part-a", session, true, last));
            // #721: changing only keep on the same key must be rejected as key_used, not replayed.
            var diffKeep = await me.Ask("submit", Give("part-a", session, false, last));
            var other = await me.Ask("submit", Give("part-a", session, true, one));
            var twice = await me.Ask("submit", Give("part-b", session, true, one, last));
            var told = await me.Ask("find", new() { ["session"] = session, ["from"] = 500 });
            var b = await me.Ask("submit", Give("part-c", session, false, one, two));
            var ended = await me.Ask("find", new() { ["session"] = session });
            check(a.Fine && same.Of("repeated") == "true" && other.Of("reason") == "key_used" && diffKeep.Of("reason") == "key_used" && twice.Of("reason") == "taken_already" && twice.Of("message").Contains(((string)rest.List("links")[0]["name"])!, StringComparison.Ordinal)
                && (bool?)told.List("links")[0]["taken"] == true && (bool?)told.List("links")[0]["can_take"] == false && b.Fine && ended.Of("reason") == "session_expired" && await Rows() == rows + 3,
                $"MEGA-R4 two submissions from one list take each file once: {same.Of("repeated")}, {other.Of("reason")}, keep:{diffKeep.Of("reason")}, {twice.Of("message")}, {told.List("links").FirstOrDefault()?["taken"]}, {ended.Of("reason")}, {await Rows() - rows} rows");
            foreach (var s in new[] { a, b }) if ((string)s.Say["submission"]?["id"] is { } given) await me.Ask("cancel", new() { ["submission"] = given });

            // --- a place that is gone: all is shown, nothing is chosen ---
            rows = await Rows();
            string gone = MegaFolder(9, "/file/gone0009");
            var instead = await Found(gone);
            var untold = await me.Ask("submit", new() { ["key"] = "gone-1", ["folder"] = outDir, ["links"] = new JsonArray(gone) });
            string agent = "";
            try { agent = JsonSerializer.Serialize(await McpTools.Query("download_add", JsonDocument.Parse(JsonSerializer.Serialize(new { url = gone })).RootElement, CancellationToken.None)); }
            catch (InvalidOperationException ex) { agent = ex.Message; }
            check(instead.List("links").Count == 9 && instead.List("links").All(l => (bool?)l["chosen"] == false && (bool?)l["can_take"] == true) && instead.Of("note")?.Contains("no longer", StringComparison.Ordinal) == true
                && untold.Of("reason") == "links_gone" && agent.Contains("no longer", StringComparison.Ordinal) && await Rows() == rows,
                $"MEGA-R6 what is there instead is listed with nothing chosen, and is not added by itself: {instead.List("links").Count}, {instead.Of("note")} | {untold.Of("message")} | {agent}");
            var picked = Give("gone-2", instead.Of("session"), false, Source(instead.List("links")[0]));
            picked["start"] = "now";
            var chosen = await me.Ask("submit", picked);
            bool Arrived(string folder, int count) => Directory.Exists(folder) && Directory.GetFiles(folder, "*.bin", SearchOption.AllDirectories) is var got && got.Length == count && !Directory.GetFiles(folder, "*.aria2", SearchOption.AllDirectories).Any() && got.All(f => File.ReadAllBytes(f).AsSpan().SequenceEqual(MegaPlain));
            check(chosen.Fine && await WaitUntilAsync(() => Task.FromResult(Arrived(Path.Combine(outDir, "gone-2"), 1)), TimeSpan.FromSeconds(30)), "MEGA-R6 a file that is chosen there is added and arrives, decrypted: " + chosen.Text);

            await MegaAgentAsync(client, outDir, Rows, Arrived, check);
            await MegaAccountAsync(client, web, me, outDir, Arrived, check);
            await McpReview.Show(async _ => { await MegaAddBoxAsync(client, web, outDir, pictures, check); return true; }, CancellationToken.None);
        }
        finally
        {
            me.Remove();
            DownloadSignIns.Remove(DownloadSignIns.Mega, client);
            await DownloadSignIns.Ending;
            client.UpdateSettings(s => (s.Mega, s.Agent) = (before.Mega, before.Agent));
        }
    }

    /// 65 files through the agents' tools: one more than goes without a review.
    static async Task MegaAgentAsync(DownloadsClient client, string outDir, Func<Task<int>> rows, Func<string, int, bool> arrived, Action<bool, string> check)
    {
        string folder = Path.Combine(outDir, "agent");
        client.UpdateSettings(s => s.Agent = new() { Enabled = true, Dir = folder });
        int before = await rows(), meanwhile = -1, reviews = 0;
        // More than 64 are reviewed, and what is reviewed goes where the call says, else into the usual folder.
        object ask = new { url = MegaFolder(65), folder };
        var listed = await ToolAsync("find_download_links", new { text = MegaFolder(65) });
        int count = listed.GetProperty("packages").EnumerateArray().Sum(p => p.GetProperty("files").GetArrayLength());
        DownloadChangeWindow.ShownForVerification = async _ => { reviews++; meanwhile = await rows(); };
        string closed = (await ToolAsync("download_add", ask)).GetRawText();
        int after = await rows();
        string shown = "";
        DownloadChangeWindow.ShownForVerification = w => { reviews++; shown = string.Join(" | ", w.RowsForVerification); return w.ApplyForVerification(); };
        string applied = (await ToolAsync("download_add", ask)).GetRawText();
        bool came = await WaitUntilAsync(() => Task.FromResult(arrived(folder, 65)), TimeSpan.FromSeconds(120));
        check(count == 65 && listed.GetProperty("count").GetInt32() == 65 && reviews == 2 && meanwhile == before && closed.Contains("Declined", StringComparison.Ordinal) && after == before && shown.Contains("65", StringComparison.Ordinal) && came,
            $"MEGA-R4 an agent gets the whole list of 65, a review of all of them, and nothing before Apply: {count} listed, {reviews} reviews, {meanwhile - before} and {after - before} added before, arrived {came}; {shown} {applied[..Math.Min(200, applied.Length)]}");

        // #719: find_download_links over 500 directs callers to download_request without "full": true, and that call works.
        string bigUrl = MegaFolder(505);
        var bigListed = await ToolAsync("find_download_links", new { text = bigUrl });
        string bigNote = bigListed.TryGetProperty("note", out var bn) ? bn.GetString() ?? "" : "";
        var reqFind1 = await ToolAsync("download_request", new { request = new { request = "find", text = bigUrl } });
        string reqSession = reqFind1.GetProperty("session").GetString();
        int nextFrom = reqFind1.GetProperty("next_from").GetInt32();
        var reqFind2 = await ToolAsync("download_request", new { request = new { request = "find", session = reqSession, from = nextFrom } });
        int secondCount = reqFind2.GetProperty("links").GetArrayLength();
        await ToolAsync("download_request", new { request = new { request = "find", session = reqSession, forget = true } });
        check(!bigNote.Contains("\"full\": true", StringComparison.Ordinal) && bigNote.Contains("next_from", StringComparison.Ordinal) && reqFind1.GetProperty("state").GetString() == "ok" && nextFrom == 500 && reqFind2.GetProperty("state").GetString() == "ok" && secondCount == 5,
            $"MEGA-R4 find_download_links >500 note matches download_request without full: {bigNote} | next_from={nextFrom}, second={secondCount}");
    }

    static async Task MegaAccountAsync(DownloadsClient client, LinksFixture web, ProgramCaller me, string outDir, Func<string, int, bool> arrived, Action<bool, string> check)
    {
        const string Hidden = "made-up-word-7731";
        me.Rights(r => r with { All = true });
        // Mega does not know it: said at the sign-in, files go on without it, and it is not asked for each file.
        var saved = await me.Ask("settings", new() { ["secrets"] = new JsonObject { ["sign_ins"] = new JsonArray(new JsonObject { ["host"] = "https://www.mega.co.nz/login", ["user"] = "someone@mail.example", ["password"] = Hidden }) } });
        int asked = web.MegaSignIns;
        var state = await client.StateAsync();
        var read = await me.Ask("settings");
        string row = read.Say["secrets"]?["sign_ins"]?.ToJsonString() ?? read.Text;
        check(saved.Exit == 0 && asked > 0 && state.Accounts?.GetValueOrDefault(DownloadSignIns.Mega)?.Contains("does not know", StringComparison.Ordinal) == true && row.Contains("\"mega.nz\"", StringComparison.Ordinal) && row.Contains("\"needs_attention\":true", StringComparison.Ordinal)
            && !(saved.Text + read.Text + File.ReadAllText(client.SettingsPath)).Contains(Hidden, StringComparison.Ordinal), $"MEGA-R1 a sign-in Mega refuses is said where it is, once for every name of the site, without its password: {row}");
        var files = await me.Ask("submit", new() { ["key"] = "signed", ["folder"] = Path.Combine(outDir, "signed"), ["links"] = new JsonArray(MegaFolder(6)) });
        bool came = await WaitUntilAsync(() => Task.FromResult(arrived(Path.Combine(outDir, "signed"), 6)), TimeSpan.FromSeconds(40));
        int quiet = web.MegaSignIns;
        var again = await me.Ask("settings", new() { ["do"] = new JsonArray("check_sign_ins") });
        // The made-up files fit their keys: none may end as damaged.
        string[] misfits = [.. (await client.ListAllAsync() ?? []).Where(i => i.Status == "error").Select(i => i.Name + ": " + i.Problem)];
        check(misfits.Length == 0, "MEGA-R8 every file that arrived fits its key: " + string.Join("; ", misfits.Take(3)));
        string submitTrouble = files.Say["account_trouble"]?.ToString() ?? "";
        string sourceLine = new DownloadSource("mega.nz", "https://mega.nz/file/demo", [], false).Line("https://mega.nz/file/demo", withAccount: true);
        check(submitTrouble.Contains("Settings, Downloads", StringComparison.Ordinal) && submitTrouble.Contains("needs attention", StringComparison.Ordinal)
            && sourceLine.Contains("with your account", StringComparison.Ordinal),
            $"MEGA-R1 submit reports sign-in attention with Settings path and Details formats account use: {submitTrouble} | {sourceLine}");
        check(files.Fine && came && quiet == asked && web.MegaSignIns > quiet && again.Text.Contains("does not know", StringComparison.Ordinal),
            $"MEGA-R1 its files go on without the account and do not ask with it again; a check does: arrived {came}, asked {asked}, {quiet}, {web.MegaSignIns}; {again.Say["did"]?.ToJsonString()}");
        await MegaRound4Async(client, me, outDir, check);
        await me.Ask("settings", new() { ["secrets"] = new JsonObject { ["sign_ins"] = new JsonArray(new JsonObject { ["host"] = "mega.nz", ["password"] = null }) } });
        await DownloadSignIns.Ending;
        state = await client.StateAsync();
        check(DownloadSignIns.List(client).All(s => s.Host != DownloadSignIns.Mega) && !DownloadsSecrets.Saved(DownloadsSecrets.SiteTarget(DownloadSignIns.Mega)) && state.Accounts?.ContainsKey(DownloadSignIns.Mega) != true, "MEGA-R1 taken away, nothing of it is left and nothing needs attention");

        var set = await me.Ask("settings", new() { ["set"] = new JsonObject { ["mega.allWait"] = true, ["mega.largeNeedPaid"] = true, ["mega.folderMinutes"] = 0, ["mega.damaged"] = "again_delete" } });
        var wrong = await me.Ask("settings", new() { ["set"] = new JsonObject { ["mega.folderMinutes"] = 61 } });
        check(set.Fine && client.ReadSettings().Mega is { AllWait: true, LargeNeedPaid: true, FolderMinutes: 0, Damaged: "again_delete" } && wrong.Of("reason") == "bad_option", $"MEGA-R7 to MEGA-R9 a program with the right for it changes the four settings: {set.Say["changed"]?.ToJsonString()} {wrong.Of("reason")}");
        client.UpdateSettings(s => s.Mega = new());
    }

    static async Task MegaAddBoxAsync(DownloadsClient client, LinksFixture web, string outDir, string pictures, Action<bool, string> check)
    {
        var box = DownloadAddDialog.MakeForVerification(client, outDir);
        box.Show();
        box.LinksForVerification.Text = MegaFolder(600);
        bool looked = await WaitUntilAsync(() => Task.FromResult(box.DoneForVerification && box.RowsForVerification.Length == 600), TimeSpan.FromSeconds(30));
        await box.Dispatcher.InvokeAsync(box.UpdateLayout, DispatcherPriority.ApplicationIdle);
        var view = box.ListForVerification;
        string[] Headings() => [.. ((ListCollectionView)view.ItemsSource).Groups.Cast<CollectionViewGroup>().Select(g => (DownloadLinkHeading)g.Name).Select(h => h.Title + (h.Path.Length > 0 ? " (" + h.Path + ")" : "")).Order(StringComparer.Ordinal)];
        int drawn = Enumerable.Range(0, view.Items.Count).Count(i => view.ItemContainerGenerator.ContainerFromIndex(i) is ListViewItem) + Drawn(view).Count(t => t.StartsWith("part ", StringComparison.Ordinal));
        string[] headings = looked ? Headings() : [];
        check(looked && headings.SequenceEqual([@"Extras (Shared\Season 1\Extras)", @"Season 1 (Shared\Season 1)", "Shared"]) && drawn < 200 && box.RowsForVerification.All(r => r.Take) && box.SearchForVerification.Visibility == Visibility.Visible,
            $"MEGA-R4 600 files stand under their folders, and only those in view are drawn ({drawn}): {string.Join("; ", headings)}; {box.SummaryForVerification}");
        await Picture(box, Path.Combine(pictures, "downloads-mega-box.png"));

        // All and None work on what the search shows, the count is of all.
        box.SearchForVerification.Text = "part 059";
        int shows = view.Items.Count;
        box.AllForVerification = false;
        int left = box.RowsForVerification.Count(r => r.Take);
        await Picture(box, Path.Combine(pictures, "downloads-mega-box-search.png"));
        string summary = box.SummaryForVerification;
        box.SearchForVerification.Text = "";
        check(shows == 10 && left == 590 && summary.StartsWith("590 files chosen", StringComparison.Ordinal) && view.Items.Count == 600 && box.AllForVerification == false, $"MEGA-R4 a search narrows the list, and All works on what it shows: {shows} shown, {left} still chosen; {summary}");

        // A second look asks the site, and what was chosen stays.
        int asked = web.MegaLists;
        box.AgainForVerification.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        bool again = await WaitUntilAsync(() => Task.FromResult(web.MegaLists == asked + 1 && box.DoneForVerification && box.RowsForVerification.Length == 600), TimeSpan.FromSeconds(30));
        check(again && box.RowsForVerification.Count(r => r.Take) == 590 && box.RowsForVerification.Where(r => !r.Take).All(r => r.Name.Contains("part 059", StringComparison.Ordinal)), $"MEGA-R7 Look again asks the site and keeps what was chosen: asked {web.MegaLists - asked} times, {box.RowsForVerification.Count(r => r.Take)} chosen");
        // #713: replacing the input in the same box with a missing-child fallback resets old ticks, then keeps explicit choices within that fallback.
        box.LinksForVerification.Text = MegaFolder(9);
        bool nine = await WaitUntilAsync(() => Task.FromResult(box.DoneForVerification && box.RowsForVerification.Length == 9), TimeSpan.FromSeconds(20));
        bool allNineTicked = nine && box.RowsForVerification.All(r => r.Take);
        box.LinksForVerification.Text = MegaFolder(9, "/folder/gone0009");
        bool fallback = await WaitUntilAsync(() => Task.FromResult(box.DoneForVerification && box.RowsForVerification.Length == 9 && box.SummaryForVerification.Contains("no longer", StringComparison.Ordinal)), TimeSpan.FromSeconds(20));
        bool noneTicked = fallback && box.RowsForVerification.All(r => !r.Take && r.CanTake);
        if (noneTicked) box.RowsForVerification[0].Take = true;
        int beforeFallbackAgain = web.MegaLists;
        box.AgainForVerification.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        bool fallbackAgain = await WaitUntilAsync(() => Task.FromResult(web.MegaLists == beforeFallbackAgain + 1 && box.DoneForVerification && box.RowsForVerification.Length == 9), TimeSpan.FromSeconds(20));
        bool keptExplicit = fallbackAgain && box.RowsForVerification.Count(r => r.Take) == 1 && box.RowsForVerification[0].Take;
        check(allNineTicked && noneTicked && keptExplicit, $"MEGA-R6 same-box transition into fallback resets ticks and keeps explicit choices within it: nine={allNineTicked}, none={noneTicked}, kept={keptExplicit}");
        box.Close();

        var other = DownloadAddDialog.MakeForVerification(client, outDir);
        other.Show();
        other.LinksForVerification.Text = MegaFolder(9, "/folder/gone0009");
        bool shown = await WaitUntilAsync(() => Task.FromResult(other.DoneForVerification && other.RowsForVerification.Length == 9), TimeSpan.FromSeconds(20));
        await Picture(other, Path.Combine(pictures, "downloads-mega-gone.png"));
        check(shown && other.RowsForVerification.All(r => !r.Take && r.CanTake) && other.SummaryForVerification.Contains("no longer", StringComparison.Ordinal), $"MEGA-R6 the box lists what is there instead with nothing chosen and says why: {other.SummaryForVerification}");
        other.Close();

        // Closing the Add box during a held siteCheck rolls back to the former sign-in, leaves Request null, and throws nothing.
        DownloadSignIns.Save("mega.nz", "box-former@mail.example", "box-former-pw", client);
        await DownloadSignIns.Ending;
        var closeBox = DownloadAddDialog.MakeForVerification(client, outDir);
        closeBox.Show();
        closeBox.LinksForVerification.Text = MegaFolder(1);
        bool oneReady = await WaitUntilAsync(() => Task.FromResult(closeBox.DoneForVerification && closeBox.RowsForVerification.Length == 1), TimeSpan.FromSeconds(20));
        closeBox.SignInUserForVerification.Text = "box-new@mail.example";
        closeBox.SignInPassForVerification.Password = "box-new-pw";
        var usual = client.ResolverOverrideForVerification;
        var held = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ResolverOverrideForVerification = (method, args) =>
        {
            if (method == "pathweft.siteCheck") { checkEntered.TrySetResult(); return held.Task; }
            return Task.FromResult(JsonDocument.Parse("""{"cancelled":true,"waits":false}""").RootElement.Clone());
        };
        Exception closeErr = null;
        try
        {
            Task addTask = closeBox.AddForVerification();
            await checkEntered.Task;
            closeBox.Close();
            held.TrySetResult(JsonDocument.Parse("""{"ok":true,"kind":"Free"}""").RootElement.Clone());
            try { await addTask; }
            catch (Exception ex) { closeErr = ex; }
            await DownloadSignIns.Ending;
        }
        finally
        {
            client.ResolverOverrideForVerification = usual;
        }
        string boxUser = DownloadSignIns.List(client).FirstOrDefault(s => s.Host == DownloadSignIns.Mega)?.User;
        string boxPw = RemoteCredentials.Read(DownloadsSecrets.SiteTarget(DownloadSignIns.Mega));
        check(oneReady && closeErr == null && closeBox.Request == null && boxUser == "box-former@mail.example" && boxPw == "box-former-pw",
            $"#709 closing Add box during held siteCheck rolls back sign-in with no Request or error: ready={oneReady}, err={closeErr?.Message}, req={closeBox.Request != null}, user={boxUser}");

        // Normal Add with a sign-in keeps both Request and the saved sign-in.
        var okBox = DownloadAddDialog.MakeForVerification(client, outDir);
        okBox.Show();
        okBox.LinksForVerification.Text = MegaFolder(1);
        bool okReady = await WaitUntilAsync(() => Task.FromResult(okBox.DoneForVerification && okBox.RowsForVerification.Length == 1), TimeSpan.FromSeconds(20));
        okBox.SignInUserForVerification.Text = "box-ok@mail.example";
        okBox.SignInPassForVerification.Password = "box-ok-pw";
        client.ResolverOverrideForVerification = (method, args) =>
            Task.FromResult(JsonDocument.Parse(method == "pathweft.siteCheck" ? """{"ok":true,"kind":"Free"}""" : """{"cancelled":true,"waits":false}""").RootElement.Clone());
        try { await okBox.AddForVerification(); await DownloadSignIns.Ending; }
        finally { client.ResolverOverrideForVerification = usual; okBox.Close(); }
        string okUser = DownloadSignIns.List(client).FirstOrDefault(s => s.Host == DownloadSignIns.Mega)?.User;
        string okPw = RemoteCredentials.Read(DownloadsSecrets.SiteTarget(DownloadSignIns.Mega));
        check(okReady && okBox.Request != null && okUser == "box-ok@mail.example" && okPw == "box-ok-pw",
            $"#709 normal Add with sign-in keeps Request and saved sign-in: ready={okReady}, req={okBox.Request != null}, user={okUser}");
        DownloadSignIns.Remove("mega.nz", client);
        await DownloadSignIns.Ending;
    }

    /// The part "Mega" of Settings, Downloads, with a service that is not there.
    static async Task MegaSectionAsync(DownloadsClient client, SettingsWindow settings, DownloadsSettingsView view, Action<bool, string> check)
    {
        var usual = client.ResolverOverrideForVerification;
        string answer = "{}", code = null;
        client.ResolverOverrideForVerification = (method, args) =>
        {
            if (method != "pathweft.siteCheck") return usual != null ? usual(method, args) : Task.FromResult(JsonDocument.Parse("{}").RootElement.Clone());
            var sent = JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement;
            code = sent.TryGetProperty("code", out var c) ? c.GetString() : null;
            return Task.FromResult(JsonDocument.Parse(answer).RootElement.Clone());
        };
        try
        {
            await view.RefreshStateAsync();
            string without = view.MegaForVerification;
            DownloadSignIns.Save("mega.io", "someone@mail.example", "made-up", client);
            await DownloadSignIns.Ending;
            answer = """{"ok":false,"code":true,"message":"Mega asks for the code of your authenticator app"}""";
            await view.CheckMegaForVerification();
            string asks = view.MegaForVerification;
            bool shown = view.MegaCodeShownForVerification;
            answer = """{"ok":true,"kind":"Pro I","paid":true,"until":1830000000,"cycle":"M","traffic":{"most":1099511627776,"left":699511627776,"used":400000000000,"reserved":99511627776,"usable":600000000000},"shared":{"percent":25,"reserved":1073741824}}""";
            await view.CheckMegaForVerification("123456");
            string says = view.MegaForVerification;
            check(without.StartsWith("No account", StringComparison.Ordinal) && asks.Contains("authenticator", StringComparison.Ordinal) && shown && code == "123456" && !view.MegaCodeShownForVerification
                && says.StartsWith("someone@mail.example", StringComparison.Ordinal) && says.Contains("Pro I, paid by the month, until ", StringComparison.Ordinal)
                && says.Contains("can be used (", StringComparison.Ordinal) && says.Contains("left before reservations), of 1", StringComparison.Ordinal) && says.Contains("25 %", StringComparison.Ordinal),
                "MEGA-R1 Settings asks for the code and then shows the account: " + says.Replace("\n", " / "));
            if (Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") is { Length: > 0 })
            {
                await settings.Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.ApplicationIdle);
                MainWindow.WholePagePicture(settings, "settings-whole-Downloads-mega");
            }
            answer = """{"ok":true,"kind":"Free","traffic":null}""";
            await view.CheckMegaForVerification();
            check(view.MegaForVerification.Contains("Traffic: not known", StringComparison.Ordinal), "MEGA-R1 a figure that was not sent is not 0: " + view.MegaForVerification.Replace("\n", " / "));
            answer = """{"ok":true,"kind":"Pro I","paid":true,"traffic":{"most":1099511627776,"left":null,"used":null,"reserved":null,"usable":null},"shared":{"percent":25,"reserved":null}}""";
            await view.CheckMegaForVerification();
            string partial = view.MegaForVerification;
            answer = """{"ok":true,"kind":"Pro I","paid":true,"traffic":{"most":1099511627776,"left":699511627776,"used":400000000000,"reserved":null,"usable":null}}""";
            await view.CheckMegaForVerification();
            string partialUsed = view.MegaForVerification;
            check(partial.Contains("in all; how much is left is not known", StringComparison.Ordinal) && partial.Contains("reserved amount not known", StringComparison.Ordinal)
                && partialUsed.Contains("left of 1", StringComparison.Ordinal) && partialUsed.Contains("reserved by running transfers: not known", StringComparison.Ordinal),
                "MEGA-R1 partial traffic and shared figures stay readable and not known: " + partial.Replace("\n", " / ") + " | " + partialUsed.Replace("\n", " / "));

            // Two quick saves (same user, new password) with a delayed first check: the newer check runs and wins, and a save from another client clears stale answers.
            var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstCheck = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondCheck = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            int checkCall = 0;
            client.ResolverOverrideForVerification = (method, args) =>
            {
                if (method != "pathweft.siteCheck") return usual != null ? usual(method, args) : Task.FromResult(JsonDocument.Parse("{}").RootElement.Clone());
                if (Interlocked.Increment(ref checkCall) == 1) { firstStarted.TrySetResult(); return firstCheck.Task; }
                return secondCheck.Task;
            };
            string rev1 = DownloadSignIns.Save("mega.nz", "someone@mail.example", "first-pw", client);
            Task check1 = view.CheckMegaForVerification();
            await firstStarted.Task;
            string rev2 = DownloadSignIns.Save("mega.nz", "someone@mail.example", "second-pw", client);
            Task check2 = view.CheckMegaForVerification();
            secondCheck.SetResult(JsonDocument.Parse(JsonSerializer.Serialize(new { ok = true, kind = "Pro II", paid = true, revision = rev2 })).RootElement.Clone());
            await check2;
            firstCheck.SetResult(JsonDocument.Parse(JsonSerializer.Serialize(new { ok = true, kind = "Free", paid = false, revision = rev1 })).RootElement.Clone());
            await check1;
            string latest = view.MegaForVerification;
            var otherClient = new DownloadsClient(client.ProfileDir);
            DownloadSignIns.Save("mega.nz", "other@mail.example", "third-pw", otherClient);
            await DownloadSignIns.Ending;
            await view.RefreshStateAsync();
            string cleared = view.MegaForVerification;
            check(latest.Contains("Pro II", StringComparison.Ordinal) && !latest.Contains("Free", StringComparison.Ordinal)
                && cleared.StartsWith("other@mail.example", StringComparison.Ordinal) && !cleared.Contains("Pro II", StringComparison.Ordinal),
                $"MEGA-R1 late check does not overwrite newer save and save from another client clears stale UI: {latest.Replace("\n", " / ")} | {cleared.Replace("\n", " / ")}");

            var (allWait, large, minutes, damaged) = view.MegaBoxesForVerification;
            bool first = allWait.IsChecked == false && large.IsChecked == false && minutes.Text == "5" && client.ReadSettings().Mega is { Damaged: "keep" };
            allWait.IsChecked = true;
            allWait.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            minutes.Text = "99";
            minutes.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            damaged.SelectedIndex = damaged.Items.Count - 1;
            check(first && minutes.Text == "60" && client.ReadSettings().Mega is { AllWait: true, LargeNeedPaid: false, FolderMinutes: 60, Damaged: "again_delete" }, $"MEGA-R7 to MEGA-R9 the four settings are off or as in the original at first, and are saved: {JsonSerializer.Serialize(client.ReadSettings().Mega)}");
            DownloadSignIns.Remove("mega.nz", client);
            await DownloadSignIns.Ending;
            await view.RefreshStateAsync();
            check(view.MegaForVerification.StartsWith("No account", StringComparison.Ordinal) && !view.MegaCodeShownForVerification, "MEGA-R1 without the sign-in the account is gone from the page");
        }
        finally { client.ResolverOverrideForVerification = usual; }
    }

    /// Round 4 (#709, #718): cross-process settings lock, conditional rollback, paused submit needing a code, and download_status with_account parity.
    static async Task MegaRound4Async(DownloadsClient client, ProgramCaller me, string outDir, Action<bool, string> check)
    {
        var other = new DownloadsClient(client.ProfileDir);
        var savedBefore = client.ReadSettings();
        // Concurrent settings updates from two client objects keep both changes.
        await Task.WhenAll(
            Task.Run(() => { for (int i = 0; i < 6; i++) client.UpdateSettings(s => s.MaxConcurrent = 7); }),
            Task.Run(() => { for (int i = 0; i < 6; i++) other.UpdateSettings(s => s.ConnectionsPerServer = 6); }));
        var merged = client.ReadSettings();
        client.UpdateSettings(s => { s.MaxConcurrent = savedBefore.MaxConcurrent; s.ConnectionsPerServer = savedBefore.ConnectionsPerServer; });
        check(merged.MaxConcurrent == 7 && merged.ConnectionsPerServer == 6,
            $"#709 concurrent settings updates across two clients keep both changes: {merged.MaxConcurrent}, {merged.ConnectionsPerServer}");

        // Conditional rollback: newer save or removal wins; uncontested rollback puts former back with a new revision.
        string revA = DownloadSignIns.Save("mega.nz", "user-a@mail.example", "pw-a", client);
        var (revB1, back1) = DownloadSignIns.SaveWithRollback("mega.nz", "user-b@mail.example", "pw-b", client);
        string revC = DownloadSignIns.Save("mega.nz", "user-c@mail.example", "pw-c", other);
        back1();
        bool newerWon = DownloadSignIns.List(client).FirstOrDefault(s => s.Host == DownloadSignIns.Mega)?.User == "user-c@mail.example"
            && DownloadSignIns.MegaRevision(client) == revC;

        var (_, back2) = DownloadSignIns.SaveWithRollback("mega.nz", "user-b2@mail.example", "pw-b2", client);
        DownloadSignIns.Remove("mega.nz", other);
        back2();
        bool removalWon = DownloadSignIns.List(client).All(s => s.Host != DownloadSignIns.Mega) && DownloadSignIns.MegaRevision(client) == null;

        string revA2 = DownloadSignIns.Save("mega.nz", "user-a@mail.example", "pw-a", client);
        var (revB3, back3) = DownloadSignIns.SaveWithRollback("mega.nz", "user-b3@mail.example", "pw-b3", client);
        back3();
        string revRestored = DownloadSignIns.MegaRevision(client);
        bool restoredFresh = DownloadSignIns.List(client).FirstOrDefault(s => s.Host == DownloadSignIns.Mega)?.User == "user-a@mail.example"
            && !string.IsNullOrEmpty(revRestored) && revRestored != revA2 && revRestored != revB3;
        var settingsOut = await me.Ask("settings");
        bool noRevLeak = !settingsOut.Text.Contains(revRestored ?? "x", StringComparison.Ordinal) && !settingsOut.Text.Contains("\"revision\"", StringComparison.Ordinal);
        check(revA != revB1 && newerWon && removalWon && restoredFresh && noRevLeak,
            $"#709 conditional rollback preserves newer save/removal, restores with new revision, and never leaks revision: newer={newerWon}, removal={removalWon}, restored={restoredFresh}, noLeak={noRevLeak}");

        // Paused submission with an explicit Mega sign-in needing a 2FA code checks once on save and returns account_trouble.
        var usual = client.ResolverOverrideForVerification;
        int siteChecks = 0;
        string codeSubDir = Path.Combine(outDir, "paused-code");
        client.ResolverOverrideForVerification = (method, args) =>
        {
            if (method == "pathweft.siteCheck")
            {
                siteChecks++;
                return Task.FromResult(JsonDocument.Parse(JsonSerializer.Serialize(new { ok = false, code = true, message = "Mega asks for the code of your authenticator app", revision = DownloadSignIns.MegaRevision(client) })).RootElement.Clone());
            }
            if (method == "pathweft.resolve") return Task.FromResult(JsonDocument.Parse("""{"id":"res-code"}""").RootElement.Clone());
            if (method == "pathweft.resolveStatus") return Task.FromResult(JsonDocument.Parse("""{"state":"done","checked":1,"total":1,"packages":[{"name":"Mega","links":[{"id":1,"source":"s1","name":"a.bin","folder":"","size":10,"state":"online","host":"mega.nz","url":"https://mega.nz/file/demo","torbox":"no","kind":"file"}]}]}""").RootElement.Clone());
            if (method == "pathweft.programFind") return Task.FromResult(JsonDocument.Parse("{}").RootElement.Clone());
            if (method == "pathweft.submissionAdd")
            {
                var sent = JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement;
                if (sent.TryGetProperty("check", out var ch) && ch.ValueKind == JsonValueKind.True)
                    return Task.FromResult(JsonDocument.Parse(JsonSerializer.Serialize(new { folders = new[] { codeSubDir }, torbox = Array.Empty<string>() })).RootElement.Clone());
                return Task.FromResult(JsonDocument.Parse(JsonSerializer.Serialize(new { submission = new { id = "sub-code", key = "paused-code", folder = codeSubDir, state = "paused", files = new[] { new { number = 1, name = "a.bin", state = "paused", with_account = false } } } })).RootElement.Clone());
            }
            return Task.FromResult(JsonDocument.Parse("""{"cancelled":true,"waits":false}""").RootElement.Clone());
        };
        try
        {
            var paused = await me.Ask("submit", new()
            {
                ["key"] = "paused-code", ["folder"] = codeSubDir, ["start"] = "paused",
                ["links"] = new JsonArray("https://mega.nz/file/demo"),
                ["options"] = new JsonObject { ["sign_in"] = new JsonObject { ["user"] = "code@mail.example", ["password"] = "pw-code" } },
            });
            string pausedTrouble = paused.Say["account_trouble"]?.ToString() ?? "";
            await DownloadSignIns.Ending;
            check(paused.Fine && siteChecks == 1 && pausedTrouble.Contains("authenticator", StringComparison.Ordinal) && pausedTrouble.Contains("Settings, Downloads", StringComparison.Ordinal),
                $"#718 paused submit with explicit Mega sign-in checks once and returns code trouble: checks={siteChecks}, trouble={pausedTrouble}");

            // Submit with sign_in cancelled while siteCheck is held rolls back to the former sign-in.
            DownloadSignIns.Save("mega.nz", "former@mail.example", "former-pw", client);
            await DownloadSignIns.Ending;
            using var cts = new CancellationTokenSource();
            var checkHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var prevOverride = client.ResolverOverrideForVerification;
            client.ResolverOverrideForVerification = (method, args) =>
            {
                if (method == "pathweft.siteCheck")
                {
                    checkHeld.TrySetResult();
                    var held = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
                    cts.Token.Register(() => held.TrySetCanceled(cts.Token));
                    return held.Task;
                }
                return prevOverride(method, args);
            };
            var cancelReq = new JsonObject
            {
                ["protocol"] = 1, ["request"] = "submit", ["full"] = true, ["program"] = new JsonObject { ["name"] = "mega-test", ["key"] = me.Key },
                ["key"] = "cancel-during-check", ["folder"] = codeSubDir, ["start"] = "paused",
                ["links"] = new JsonArray("https://mega.nz/file/demo"),
                ["options"] = new JsonObject { ["sign_in"] = new JsonObject { ["user"] = "cancelled@mail.example", ["password"] = "cancelled-pw" } },
            };
            var running = new DownloadProgramsCommand(client, default, stop: cts.Token).AnswerAsync(Encoding.UTF8.GetBytes(cancelReq.ToJsonString()));
            await checkHeld.Task;
            cts.Cancel();
            bool cancelled = false;
            try { await running; }
            catch (OperationCanceledException) { cancelled = true; }
            await DownloadSignIns.Ending;
            string afterCancelUser = DownloadSignIns.List(client).FirstOrDefault(s => s.Host == DownloadSignIns.Mega)?.User;
            string afterCancelPw = RemoteCredentials.Read(DownloadsSecrets.SiteTarget(DownloadSignIns.Mega));
            check(cancelled && afterCancelUser == "former@mail.example" && afterCancelPw == "former-pw",
                $"#709 submit cancelled during held siteCheck rolls back to former sign-in: cancelled={cancelled}, user={afterCancelUser}");
        }
        finally { client.ResolverOverrideForVerification = usual; }

        // download_status (TellStatusAsync) matches downloads_list (ListAllPagedAsync) for with_account on an active engine row.
        var rpc = client.ReadRpcInfo();
        if (rpc != null)
        {
            string fakeProfile = Path.Combine(outDir, "status-parity");
            var fakeClient = new DownloadsClient(fakeProfile) { Enabled = true };
            using var listener = new HttpListener();
            int port = FreePort();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();
            Directory.CreateDirectory(fakeClient.DownloadsDir);
            File.WriteAllText(fakeClient.RpcPath, JsonSerializer.Serialize(new { port, secret = "s", pid = rpc.Value.Pid, engine = "aria2", resolver = port }));
            const string gid = "0123456789abcdef";
            var serve = Task.Run(async () =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await listener.GetContextAsync(); }
                    catch { break; }
                    using var sr = new StreamReader(ctx.Request.InputStream);
                    var req = JsonDocument.Parse(await sr.ReadToEndAsync()).RootElement;
                    string id = req.GetProperty("id").GetString(), m = req.GetProperty("method").GetString();
                    object row = new { gid, status = "active", totalLength = "100", completedLength = "50", downloadSpeed = "10", uploadSpeed = "0", dir = outDir, files = new[] { new { path = Path.Combine(outDir, "a.bin"), length = "100" } } };
                    object res = m switch
                    {
                        "aria2.tellActive" => new[] { row },
                        "aria2.tellWaiting" or "aria2.tellStopped" => Array.Empty<object>(),
                        "aria2.tellStatus" => row,
                        "pathweft.jobs" => new { jobs = Array.Empty<object>(), notes = new { }, returning = new { }, moved = new { }, withAccount = new Dictionary<string, bool> { [gid] = true } },
                        _ => new { },
                    };
                    byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result = res }));
                    ctx.Response.ContentType = "application/json";
                    await ctx.Response.OutputStream.WriteAsync(payload);
                    ctx.Response.Close();
                }
            });
            var prevMcp = McpTools.McpDownloadsClient;
            McpTools.McpDownloadsClient = fakeClient;
            try
            {
                var listOut = await ToolAsync("downloads_list", new { });
                var statusOut = await ToolAsync("download_status", new { id = gid });
                bool listWithAccount = listOut.GetProperty("rows")[0].GetProperty("with_account").GetBoolean();
                bool statusWithAccount = statusOut.GetProperty("with_account").GetBoolean();
                check(listWithAccount && statusWithAccount, $"#718 download_status matches downloads_list for signed active engine row: list={listWithAccount}, status={statusWithAccount}");
            }
            finally
            {
                McpTools.McpDownloadsClient = prevMcp;
                listener.Stop();
                await serve;
            }
        }
    }
}
#endif
