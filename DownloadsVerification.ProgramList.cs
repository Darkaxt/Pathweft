#if DEBUG
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using FakeControlD = FileExplorer.MainWindow.FakeControlD;

namespace FileExplorer;

// PROG-20 to PROG-25 (docs/DOWNLOADS-PARITY.md): the list, Details, CAPTCHAs, the browser's links, a blocked name and the settings for a program.
internal static partial class DownloadsVerification
{
    /// A made-up program with its key, and the review window it meets.
    sealed class ProgramCaller
    {
        readonly DownloadProgramsCommand command;
        readonly AllowedPrograms list;
        readonly string key;
        internal string Key => key;
        internal readonly string Id;
        internal int Reviews;
        internal DownloadChangeWindow Shown;
        internal ProgramCaller(DownloadsClient client, string folder)
        {
            (command, list) = (new(client, ("made-up.exe", @"C:\Made up\made-up.exe")), new(client));
            (var me, key) = list.Allow(null, "Lister", @"C:\Made up\made-up.exe", folder);
            Id = me.Id;
        }
        internal void Close() => DownloadChangeWindow.ShownForVerification = w => { Reviews++; Shown = w; return Task.CompletedTask; };
        internal void Apply() => DownloadChangeWindow.ShownForVerification = w => { Reviews++; Shown = w; return w.ApplyForVerification(); };
        internal string Rows => string.Join(" | ", Shown?.RowsForVerification ?? []);
        internal void Rights(Func<ProgramRights, ProgramRights> change) => list.SetRights(Id, change);
        internal void Remove() { DownloadChangeWindow.ShownForVerification = null; list.Remove(Id); }
        internal async Task<Said> Ask(string request, JsonObject more = null, string review = null)
        {
            var o = new JsonObject { ["protocol"] = 1, ["request"] = request, ["full"] = true, ["program"] = new JsonObject { ["name"] = "Lister", ["key"] = key } };
            foreach (var (name, value) in (more ?? []).ToArray()) { more!.Remove(name); o[name] = value; }
            if (review != null) o["review"] = review;
            var (exit, text) = await command.AnswerAsync(JsonSerializer.SerializeToUtf8Bytes(o)).WaitAsync(TimeSpan.FromSeconds(90));
            return new(exit, JsonNode.Parse(text)!.AsObject());
        }
    }

    sealed record Said(int Exit, JsonObject Say)
    {
        internal string Text => Say.ToJsonString();
        internal string Of(string name) => Say[name]?.ToString();
        internal bool Fine => Exit == 0 && Say["errors"] is not JsonArray { Count: > 0 };
        internal bool Whole => Fine && (bool?)Say["complete"] == true;
        internal JsonArray List(string name) => Say[name] as JsonArray ?? [];
        internal JsonObject Row(string name) => List("downloads").FirstOrDefault(r => (string)r["name"] == name)?.AsObject();
    }

    static async Task RunProgramListAsync(DownloadsClient client, LinksFixture web, string profile, int fixturePort, Action<bool, string> check)
    {
        string outDir = Path.Combine(profile, "program-list");
        Directory.CreateDirectory(outDir);
        var before = client.ReadSettings();
        var me = new ProgramCaller(client, outDir);
        try
        {
            client.UpdateSettings(s => { (s.MaxConcurrent, s.ConcurrentBelowKbps) = (5, 0); s.TorBox.Enabled = false; });
            await Task.Delay(2500); // the service takes changed settings within 2 s
            await ListRowsAsync(client, me, outDir, fixturePort, check);
            await ListAddressesAsync(client, web, me, outDir, check);
            await ListTrackersAsync(client, me, check);
            await ListPartialTorrentAsync(client, me, outDir, check);
            await ListAgentAsync(client, web, me, outDir, check);
            await ListCaptchaAsync(client, web, me, outDir, check);
            await ListBrowserLinksAsync(client, web, me, check);
            await ListBlockedAsync(client, web, me, outDir, check);
            await ListSettingsAsync(client, web, me, outDir, check);
        }
        finally
        {
            client.UpdateSettings(s =>
            {
                (s.MaxConcurrent, s.ConcurrentBelowKbps, s.ConnectionsPerServer, s.MaxDownloadKbps) = (before.MaxConcurrent, before.ConcurrentBelowKbps, before.ConnectionsPerServer, before.MaxDownloadKbps);
                (s.TorBox, s.ClickNLoad, s.Proxy, s.Engine) = (before.TorBox, before.ClickNLoad, before.Proxy, before.Engine);
            });
            foreach (var i in (await client.ListAllAsync() ?? []).Where(i => i.Dir?.TrimEnd('\\').StartsWith(outDir, StringComparison.OrdinalIgnoreCase) == true)) await client.RemoveAndDeleteAsync(i.Gid, true);
            me.Remove();
            await Task.Delay(2500);
        }
    }

    static async Task ListRowsAsync(DownloadsClient client, ProgramCaller me, string outDir, int fixturePort, Action<bool, string> check)
    {
        const string Secret = "geheim77";
        string torrent = Path.Combine(outDir, "list.torrent");
        WriteMultiFileTorrent(torrent, $"http://127.0.0.1:{FreePort()}/{Secret}/announce?passkey={Secret}", "list-pack", [("a.bin", 16384), ("b.bin", 32768)]);
        string slow = await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/atonce/list-slow.bin?token={Secret}", new() { ["dir"] = outDir, ["out"] = "list-slow.bin", ["header"] = "Cookie: s=" + Secret });
        string pack = await client.AddTorrentFileAsync(torrent, new() { ["dir"] = outDir });
        async Task<DownloadItem> Now(string gid) => (await client.ListAllAsync())?.FirstOrDefault(i => i.Gid == gid);
        await WaitUntilAsync(async () => await Now(slow) is { Status: "active", DownloadSpeed: > 0 } && (await Now(pack))?.Status == "active", TimeSpan.FromSeconds(20));

        me.Close();
        var never = await me.Ask("list", review: "never");
        var closed = await me.Ask("list");
        int asked = me.Reviews;
        me.Rights(r => r with { All = true });
        var list = await me.Ask("list", new() { ["since"] = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds() });
        check(never.Of("state") == "needs_owner" && closed.Of("state") == "declined" && asked == 1 && list.Whole && me.Reviews == 1 && list.Row("list-slow.bin") is { } row && (string)row["state"] == "active" && ((string)row["status"])?.Length > 0 && (long)row["size"] > 0
            && list.Say["totals"]?["active"]?.GetValue<int>() >= 2 && list.Say["totals"]?["schedule"] != null && list.Say["finished"] is JsonArray && list.Say["captchas"] is JsonArray && list.Say["browser_links"] is JsonArray,
            $"PROG-20, PROG-23 the whole list is shown with the owner's word or his right for it, as the page shows it: {never.Of("state")} {closed.Of("state")} {Limit(list.Text, 900)}");

        var both = await me.Ask("details", new() { ["downloads"] = new JsonArray(slow, pack) });
        JsonObject web = both.List("downloads").FirstOrDefault(d => (string)d["id"] == slow)?.AsObject(), files = both.List("downloads").FirstOrDefault(d => (string)d["id"] == pack)?.AsObject();
        string[] parts = [.. DownloadProgramsCommand.DetailPartsForVerification], missing = [.. parts.Where(p => web?.ContainsKey(p) != true && files?.ContainsKey(p) != true)];
        check(both.Whole && missing.Length == 0 && (bool?)web?["complete"] == true && (bool?)files?["complete"] == true && web["link"] == null && ((string)web["link_note"])?.Length > 0 && web["servers"] is JsonArray { Count: > 0 } && files["file_list"] is JsonArray { Count: 2 }
            && ((string)files["link"])?.StartsWith("magnet:?xt=urn:btih:", StringComparison.Ordinal) == true && files["trackers"] is JsonArray { Count: 1 } && (bool?)web["options"]?["cookies_set"] == true,
            $"PROG-20 Details has every tab; missing: {string.Join(",", missing)}; servers {web?["servers"]?.ToJsonString()}; {Limit(both.Text, 1500)}");
        check(!list.Text.Contains(Secret, StringComparison.Ordinal) && !both.Text.Contains(Secret, StringComparison.Ordinal), "Contract 8 neither shows a token of an address, a cookie or a tracker's key");

        Said holed;
        DownloadProgramsCommand.LostPartForVerification = pack + ".options";
        try { holed = await me.Ask("details", new() { ["downloads"] = new JsonArray(slow, pack) }); }
        finally { DownloadProgramsCommand.LostPartForVerification = null; }
        bool Complete(string gid) => (bool?)holed.List("downloads").FirstOrDefault(d => (string)d["id"] == gid)?["complete"] == true;
        check(holed.Exit == 0 && (bool?)holed.Say["complete"] == false && string.Join(",", holed.List("missing").Select(m => (string)m)) == pack + ".options" && Complete(slow) && !Complete(pack),
            $"Contract 7 a tab that could not be read makes the whole answer incomplete, by its row: {holed.Say["complete"]} {holed.Say["missing"]?.ToJsonString()}");

        // --- what the page does with rows, for one, for several and for all ---
        me.Rights(r => r with { All = false });
        var hands = await me.Ask("pause", new() { ["downloads"] = new JsonArray(slow) }, "never");
        var shut = await me.Ask("pause", new() { ["downloads"] = new JsonArray(slow) });
        bool runs = (await Now(slow))?.Status == "active";
        me.Apply();
        int was = me.Reviews;
        var paused = await me.Ask("pause", new() { ["downloads"] = new JsonArray(slow) });
        bool rests = await WaitUntilAsync(async () => (await Now(slow))?.Status == "paused", TimeSpan.FromSeconds(15));
        check(hands.Of("state") == "needs_owner" && shut.Of("state") == "declined" && runs && paused.Fine && rests && me.Reviews == was + 1 && me.Rows.Contains("list-slow.bin", StringComparison.Ordinal) && !me.Rows.Contains(Secret, StringComparison.Ordinal),
            $"PROG-21 a download of the owner is paused only with his word, and the review names it: {hands.Of("state")} {shut.Of("state")} {me.Rows} {Limit(paused.Text, 400)}");
        me.Rights(r => r with { All = true });
        was = me.Reviews;
        var limited = await me.Ask("change", new() { ["downloads"] = new JsonArray(slow), ["options"] = new JsonObject { ["download_limit_kb"] = 30 } });
        var chosen = await me.Ask("change", new() { ["downloads"] = new JsonArray(pack), ["files"] = new JsonArray(2) });
        bool one = await WaitUntilAsync(async () => string.Join(",", (await client.GetFilesAsync(pack)).Where(f => f.Selected).Select(f => f.Index)) == "2", TimeSpan.FromSeconds(15));
        var resumed = await me.Ask("resume", new() { ["downloads"] = new JsonArray(slow) });
        var gone = await me.Ask("pause", new() { ["downloads"] = new JsonArray("0000000000000000") });
        check(limited.Fine && chosen.Fine && one && resumed.Fine && await WaitUntilAsync(async () => (await Now(slow))?.Status == "active", TimeSpan.FromSeconds(15)) && (await client.GetOptionsAsync(slow)).GetValueOrDefault("max-download-limit") is "30K" or "30720"
            && gone.Of("reason") == "unknown_download" && me.Reviews == was, $"PROG-21 with the right for it, options, files and resuming go without a window: {Limit(limited.Text, 300)} {Limit(chosen.Text, 300)} {gone.Text}");
        var all = await me.Ask("pause", new() { ["all"] = true });
        bool still = await WaitUntilAsync(async () => (await client.ListAllAsync())?.All(i => i.Status is not ("active" or "waiting")) == true, TimeSpan.FromSeconds(15));
        var on = await me.Ask("resume", new() { ["all"] = true });
        check(all.Fine && still && on.Exit == 0 && await WaitUntilAsync(async () => (await Now(slow))?.Status == "active", TimeSpan.FromSeconds(20)), $"PROG-21 pause and resume of all: {Limit(all.Text, 200)} {Limit(on.Text, 400)}");

        // #645: what is known of a pause of all that was not saved, or not made, reaches the program; there is no key to repeat it with.
        client.SilentForVerification = m => m == "aria2.saveSession";
        var unsaved = await me.Ask("pause", new() { ["all"] = true });
        client.SilentForVerification = null;
        bool stopped = await WaitUntilAsync(async () => (await Now(slow))?.Status == "paused", TimeSpan.FromSeconds(15));
        client.SilentForVerification = m => m == "aria2.pauseAll";
        var lost = await me.Ask("pause", new() { ["all"] = true });
        client.SilentForVerification = null;
        await me.Ask("resume", new() { ["all"] = true });
        check(stopped && unsaved.Of("state") == "uncertain" && unsaved.Of("message").Contains("could not write that down", StringComparison.Ordinal) && lost.Of("state") == "uncertain"
            && !(unsaved.Text + lost.Text).Contains("same key", StringComparison.Ordinal) && await WaitUntilAsync(async () => (await Now(slow))?.Status == "active", TimeSpan.FromSeconds(20)),
            $"PROG-21, #645 a pause of all that is not saved or not answered says so: {unsaved.Text} {lost.Text}");

        // #619: without that right "all" are those that were there when it was asked.
        me.Rights(r => r with { All = false });
        string late = null;
        DownloadChangeWindow.ShownForVerification = async w =>
        {
            (me.Reviews, me.Shown) = (me.Reviews + 1, w);
            late = await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/atonce/list-late.bin", new() { ["dir"] = outDir, ["out"] = "list-late.bin" });
            await WaitUntilAsync(async () => (await Now(late))?.Status == "active", TimeSpan.FromSeconds(15));
            await w.ApplyForVerification();
        };
        var these = await me.Ask("pause", new() { ["all"] = true });
        bool asSeen = await WaitUntilAsync(async () => (await Now(slow))?.Status == "paused" && (await Now(pack))?.Status == "paused", TimeSpan.FromSeconds(15));
        check(these.Fine && asSeen && (await Now(late))?.Status == "active" && these.List("arrived_later").Select(i => (string)i).SequenceEqual([late]) && !me.Rows.Contains("list-late.bin", StringComparison.Ordinal),
            $"PROG-21, Contract 6 one that came while the owner was asked is left alone and named: {me.Rows} {Limit(these.Text, 600)}");
        await client.RemoveAndDeleteAsync(late, true);
        foreach (string gid in new[] { slow, pack }) await client.ResumeAsync(gid);

        // --- finished ones ---
        string small = await client.AddUriAsync($"http://127.0.0.1:{fixturePort}/slow.bin", new() { ["dir"] = outDir, ["out"] = "list-small.bin" });
        bool done = await WaitUntilAsync(async () => (await Now(small))?.Status == "complete", TimeSpan.FromSeconds(60));
        me.Rights(r => r with { All = false });
        me.Close();
        var kept = await me.Ask("clear_finished");
        bool there = await Now(small) != null;
        string named = me.Rows;
        me.Rights(r => r with { All = true });
        var clear = await me.Ask("clear_finished");
        check(done && kept.Of("state") == "declined" && there && named.Contains("list-small.bin", StringComparison.Ordinal) && clear.Fine && (int)clear.Say["cleared"] >= 1 && await Now(small) == null && File.Exists(Path.Combine(outDir, "list-small.bin")) && await Now(slow) != null,
            $"PROG-21 finished ones leave the list, their files stay: {named} {clear.Text}");
        was = me.Reviews;
        me.Apply();
        me.Rights(r => r with { All = false });
        var own = await me.Ask("submit", new() { ["key"] = "list-own", ["folder"] = outDir, ["links"] = new JsonArray($"http://127.0.0.1:{fixturePort}/atonce/list-own.bin"), ["start"] = "paused" });
        string mine = null;
        await WaitUntilAsync(async () => (mine = (await client.ListAllAsync())?.FirstOrDefault(i => i.Name == "list-own.bin")?.Gid) is { Length: 16 }, TimeSpan.FromSeconds(15));
        bool free = own.Exit == 0 && me.Reviews == was;
        var delete = await me.Ask("cancel", new() { ["downloads"] = new JsonArray(slow, mine), ["delete_files"] = true });
        check(free && delete.Fine && me.Reviews == was + 1 && me.Rows.Contains("Deletes what was downloaded", StringComparison.Ordinal) && me.Rows.Contains("list-slow.bin", StringComparison.Ordinal) && me.Rows.Contains("list-own.bin", StringComparison.Ordinal) && await Now(slow) == null && await Now(mine) == null && !File.Exists(Path.Combine(outDir, "list-slow.bin")), $"PROG-21, Contract 6 deleting files of the owner's download is asked for: {me.Rows} {delete.Text}");
    }

    /// Contract 8: what opens an address stays in the service, whichever full answer the address is in.
    static async Task ListAddressesAsync(DownloadsClient client, LinksFixture web, ProgramCaller me, string outDir, Action<bool, string> check)
    {
        const string Mark = "made-up-mark-7731";
        string open = web.At("/files/list-signed.bin"), signed = open + "?sig=" + Mark, gone = web.At("/gone/list-gone.bin"), hash = "magnet:?xt=urn:btih:" + MagnetHash;
        var find = await me.Ask("find", new() { ["links"] = new JsonArray(signed, hash + "&dn=Fixture+film&tr=" + Uri.EscapeDataString($"http://127.0.0.1/{Mark}/announce") + "&x.private=1") });
        var refused = await me.Ask("submit", new() { ["key"] = "signed-1", ["folder"] = outDir, ["links"] = new JsonArray(signed, gone + "?sig=" + Mark) });
        var sent = await me.Ask("submit", new() { ["key"] = "signed-2", ["folder"] = outDir, ["links"] = new JsonArray(signed), ["start"] = "paused" });
        string id = (string)sent.Say["submission"]?["id"], gid = null;
        Said status = null;
        bool works = await WaitUntilAsync(async () =>
        {
            status = await me.Ask("status", new() { ["submission"] = id });
            gid = (string)status.Say["submission"]?["files"]?[0]?["download"];
            return gid != null && (await client.GetStatusDetailAsync(gid))?.FirstUri?.Contains(Mark, StringComparison.Ordinal) == true;
        }, TimeSpan.FromSeconds(20));
        var details = await me.Ask("details", new() { ["submission"] = id });
        var again = await me.Ask("find", new() { ["again"] = gid ?? "none" });
        var cancel = await me.Ask("cancel", new() { ["submission"] = id });
        var before = await me.Ask("find", new() { ["full"] = false, ["links"] = new JsonArray(signed) });
        string[] Urls(JsonNode list) => [.. (list as JsonArray ?? []).Select(l => (string)l["url"])];
        string[] found = Urls(find.Say["links"]);
        Said[] all = [find, refused, sent, status, details, again, cancel];
        check(all.All(a => !a.Text.Contains(Mark, StringComparison.Ordinal)) && found.Length == 2 && found.Contains(open) && found.Any(u => u.StartsWith(hash, StringComparison.OrdinalIgnoreCase)) && refused.Of("reason") == "links_gone" && Urls(refused.Say["links"]).SequenceEqual([gone])
            && new[] { sent, status, cancel }.All(a => a.Exit == 0 && Urls(a.Say["submission"]?["files"]).SequenceEqual([open])) && details.List("downloads").Count == 1 && again.Exit == 0 && Urls(again.Say["links"]).SequenceEqual([open]),
            $"Contract 8 no full answer holds the query of an address or a magnet's tracker: {string.Join(" ", all.Select(a => Limit(a.Text, 500)))}");
        check(found.Any(u => u.StartsWith(hash, StringComparison.OrdinalIgnoreCase) && u.EndsWith("&x.private=1", StringComparison.Ordinal)) && find.Text.Contains("x.private=1", StringComparison.Ordinal) && !find.Text.Contains("announce", StringComparison.Ordinal),
            $"Contract 8 a private torrent's magnet still says that it is private, without its tracker: {Limit(find.Text, 600)}");
        check(works && before.Exit == 0 && Urls(before.Say["files"]).SequenceEqual([signed]), $"Contract 1, Contract 8 the download itself keeps its whole address, and so does an answer from before full requests: {works} {Limit(before.Text, 300)}");
    }

    /// #863: torrents that have not started: followed, so that their address is their tracker's; the last also with a description that cannot be read.
    static async Task ListTrackersAsync(DownloadsClient client, ProgramCaller me, Action<bool, string> check)
    {
        const string Mark = "made-up-key-8642", Address = $"http://127.0.0.1/{Mark}/announce", Seed = $"https://127.0.0.1/{Mark}/pack/";
        string hash = new('c', 40);
        JsonObject Waiting(string gid, bool isPrivate, bool known)
        {
            var row = new JsonObject
            {
                ["gid"] = gid, ["status"] = "waiting", ["dir"] = @"D:\Out", ["totalLength"] = "0", ["completedLength"] = "0",
                ["files"] = new JsonArray(new JsonObject { ["index"] = "1", ["path"] = @"D:\Out\" + gid + ".bin", ["length"] = "0", ["completedLength"] = "0", ["selected"] = "true", ["uris"] = new JsonArray(new JsonObject { ["uri"] = Address, ["status"] = "waiting" }) }),
            };
            if (known) (row["infoHash"], row["pathweftTrackers"], row["pathweftWebSeeds"]) = (hash, new JsonArray(new JsonArray(Address)), new JsonArray(Seed));
            if (isPrivate) row["pathweftPrivate"] = "true";
            return row;
        }
        var rows = new[] { Waiting("00000000000000c1", true, true), Waiting("00000000000000c2", false, true), Waiting("00000000000000c3", true, false) };
        me.Rights(r => r with { All = true });
        client.RpcReadOverrideForVerification = (method, args) => Task.FromResult<JsonElement?>(method switch
        {
            "aria2.tellWaiting" => args[0] is 0 ? JsonSerializer.SerializeToElement(rows) : JsonSerializer.SerializeToElement(Array.Empty<string>()),
            "aria2.tellStatus" => rows.FirstOrDefault(r => (string)r["gid"] == (string)args[0]) is { } row ? JsonSerializer.SerializeToElement(row) : (JsonElement?)null,
            "aria2.tellActive" or "aria2.tellStopped" or "aria2.getFiles" => JsonSerializer.SerializeToElement(Array.Empty<string>()),
            _ => null,
        });
        // The real service still names the downloads of the parts before. This engine does not have them, so the list would not be whole and `details` would refuse.
        var usual = client.ResolverOverrideForVerification;
        client.ResolverOverrideForVerification = (method, _) => Task.FromResult(JsonSerializer.SerializeToElement(method switch
        {
            "pathweft.jobs" => new JsonObject { ["jobs"] = new JsonArray(), ["notes"] = new JsonObject(), ["sources"] = new JsonObject() },
            "pathweft.state" or "pathweft.unresolved" => new JsonObject(),
            _ => (JsonNode)new JsonArray(),
        }));
        Said list, details;
        string[] copied;
        try
        {
            list = await me.Ask("list");
            details = await me.Ask("details", new() { ["downloads"] = new JsonArray([.. rows.Select(r => (JsonNode)(string)r["gid"])]) });
            copied = await Task.WhenAll(rows.Take(2).Select(async r => DownloadsClient.LinkOf(await client.GetStatusDetailAsync((string)r["gid"]))));
        }
        finally { client.RpcReadOverrideForVerification = null; client.ResolverOverrideForVerification = usual; me.Rights(r => r with { All = false }); }
        string[] links = [.. details.List("downloads").Select(d => (string)d["link"])];
        check(list.List("downloads").Count == 3 && links.Length == 3 && links[0] == $"magnet:?xt=urn:btih:{hash}&dn=00000000000000c1.bin&x.private=1" && links[1] == $"magnet:?xt=urn:btih:{hash}&dn=00000000000000c2.bin" && links[2] == null
            && !list.Text.Contains(Mark, StringComparison.Ordinal) && !details.Text.Contains(Mark, StringComparison.Ordinal),
            $"Contract 8 no answer holds the tracker of a torrent that has not started: {Limit(list.Text, 900)} {Limit(details.Text, 1500)}");
        check(copied.All(link => link.EndsWith("&tr=" + Uri.EscapeDataString(Address) + "&ws=" + Uri.EscapeDataString(Seed), StringComparison.Ordinal)) && copied[0].Contains("&x.private=1", StringComparison.Ordinal),
            "DL-26, #864 the link the owner copies of it names its tracker and its web seed: " + string.Join(" ", copied));
        // Added as a magnet: only the seed that its address does not name yet is put to it.
        string added = $"magnet:?xt=urn:btih:{hash}&ws={Uri.EscapeDataString(Seed)}";
        string whole = DownloadsClient.LinkOf(new DownloadStatusDetail("1", "f.bin", "error", "", 0, 0, 0, 0, 0, 0, "", "", false, "", 0, 0, 0, hash, 0, false, "", added, [], false, [Seed, "https://b.example/"]));
        check(whole == added + "&ws=https%3A%2F%2Fb.example%2F", "#864 a web seed is not named twice in the link the owner copies: " + whole);
    }

    /// #822: a partial torrent selection shows the size and progress of the chosen files in window, program and agent, while Details keeps the whole torrent.
    static async Task ListPartialTorrentAsync(DownloadsClient client, ProgramCaller me, string outDir, Action<bool, string> check)
    {
        const string Gid = "0000000000000822";
        string picked = Path.Combine(outDir, "Pack", "small.bin"), skipped = Path.Combine(outDir, "Pack", "large.bin");
        var compact = new JsonObject
        {
            ["gid"] = Gid, ["status"] = "paused", ["dir"] = outDir, ["totalLength"] = "10000", ["completedLength"] = "500",
            ["bittorrent"] = new JsonObject { ["info"] = new JsonObject { ["name"] = "Pack" } },
            ["pathweftFiles"] = new JsonObject
            {
                ["count"] = 2, ["selectedCount"] = 1,
                ["first"] = new JsonObject { ["index"] = "1", ["path"] = picked, ["length"] = "1000", ["completedLength"] = "500", ["uris"] = new JsonArray() },
                ["selected"] = new JsonArray(new JsonObject { ["index"] = "1", ["path"] = picked, ["length"] = "1000", ["completedLength"] = "500" }),
            },
        };
        var full = new JsonObject
        {
            ["gid"] = Gid, ["status"] = "paused", ["dir"] = outDir, ["totalLength"] = "10000", ["completedLength"] = "500",
            ["bittorrent"] = new JsonObject { ["info"] = new JsonObject { ["name"] = "Pack" } },
            ["files"] = new JsonArray(
                new JsonObject { ["index"] = "1", ["path"] = picked, ["length"] = "1000", ["completedLength"] = "500", ["selected"] = "true", ["uris"] = new JsonArray() },
                new JsonObject { ["index"] = "2", ["path"] = skipped, ["length"] = "9000", ["completedLength"] = "0", ["selected"] = "false", ["uris"] = new JsonArray() }),
        };
        me.Rights(r => r with { All = true });
        client.RpcReadOverrideForVerification = (method, args) => Task.FromResult(method switch
        {
            "aria2.tellWaiting" => args[0] is 0 ? JsonSerializer.SerializeToElement(new[] { compact }) : JsonSerializer.SerializeToElement(Array.Empty<string>()),
            "aria2.tellStatus" => (string)args[0] == Gid ? JsonSerializer.SerializeToElement(full) : (JsonElement?)null,
            "aria2.tellActive" or "aria2.tellStopped" or "aria2.getFiles" => JsonSerializer.SerializeToElement(Array.Empty<string>()),
            _ => null,
        });
        var usual = client.ResolverOverrideForVerification;
        client.ResolverOverrideForVerification = (method, _) => Task.FromResult(JsonSerializer.SerializeToElement(method switch
        {
            "pathweft.jobs" => new JsonObject { ["jobs"] = new JsonArray(), ["notes"] = new JsonObject(), ["sources"] = new JsonObject() },
            "pathweft.state" or "pathweft.unresolved" => new JsonObject(),
            _ => (JsonNode)new JsonArray(),
        }));
        DownloadItem windowRow;
        Said programList, agentList;
        DownloadStatusDetail detail;
        try
        {
            windowRow = (await client.ListAllPagedAsync())?.Items.FirstOrDefault(i => i.Gid == Gid);
            programList = await me.Ask("list");
            agentList = new(0, ((JsonNode)await McpTools.Query("download_request", JsonSerializer.SerializeToElement(new { request = new { request = "list" } }), CancellationToken.None)).AsObject());
            detail = await client.GetStatusDetailAsync(Gid);
        }
        finally { client.RpcReadOverrideForVerification = null; client.ResolverOverrideForVerification = usual; me.Rights(r => r with { All = false }); }
        var pRow = programList.List("downloads").FirstOrDefault(d => (string)d["id"] == Gid);
        var aRow = agentList.List("downloads").FirstOrDefault(d => (string)d["id"] == Gid);
        check(windowRow is { TotalLength: 1000, CompletedLength: 500 } && Math.Abs(windowRow.Progress - 50.0) < 0.1
            && (long?)pRow?["size"] == 1000 && (long?)pRow?["done"] == 500 && (double?)pRow?["progress"] == 50.0
            && (long?)aRow?["size"] == 1000 && (long?)aRow?["done"] == 500 && (double?)aRow?["progress"] == 50.0
            && detail is { TotalLength: 10000, CompletedLength: 500 },
            $"#822 partial torrent selection shows chosen size and progress in window, program and agent while Details keeps whole torrent: win={windowRow?.TotalLength}/{windowRow?.CompletedLength} prog={pRow?.ToJsonString()} agent={aRow?.ToJsonString()} detail={detail?.TotalLength}/{detail?.CompletedLength}");
    }

    /// PROG-28: an agent has the same requests; it reads freely and changes nothing without the owner.
    static async Task ListAgentAsync(DownloadsClient client, LinksFixture web, ProgramCaller me, string outDir, Action<bool, string> check)
    {
        static async Task<Said> Ask(JsonObject request) => new(0, ((JsonNode)await McpTools.Query("download_request", JsonSerializer.SerializeToElement(new { request }), CancellationToken.None)).AsObject());
        int was = me.Reviews;
        me.Close();
        var found = await Ask(new() { ["request"] = "find", ["links"] = new JsonArray(web.At("/files/agent.bin")) });
        JsonObject Submit() => new()
        {
            ["request"] = "submit", ["key"] = "agent-1", ["folder"] = outDir, ["session"] = found.Of("session"), ["start"] = "paused",
            ["take"] = new JsonArray(new JsonObject { ["source"] = (string)found.List("links")[0]["source"] }), ["options"] = new JsonObject { ["download_limit_kb"] = 50 },
        };
        var closed = await Ask(Submit());
        bool offered = me.Shown.FoldersForVerification.Length > 0;
        me.Apply();
        var added = await Ask(Submit());
        string id = (string)added.Say["submission"]?["id"], gid = null;
        me.Close();
        int asked = me.Reviews;
        await WaitUntilAsync(async () => (gid = (string)(await Ask(new() { ["request"] = "status", ["submission"] = id })).Say["submission"]?["files"]?[0]?["download"]) is { Length: 16 }, TimeSpan.FromSeconds(20));
        var all = await Ask(new() { ["request"] = "list" });
        var one = await Ask(new() { ["request"] = "details", ["downloads"] = new JsonArray(gid) });
        check(asked == was + 2 && me.Reviews == asked && closed.Of("state") == "declined" && !offered && added.Of("state") == "ok" && all.List("downloads").Any(d => (string)d["id"] == gid) && one.List("downloads")[0]["options"]?["download_limit_kb"]?.ToString() == "50",
            $"PROG-28 an agent chooses files and options and reads list and Details; adding is asked for, without the offer to allow it: {closed.Text} {added.Text} {Limit(one.Text, 600)}");
        var resume = await Ask(new() { ["request"] = "resume", ["submission"] = id });
        bool still = (await client.TellStatusAsync(gid))?.Status == "paused";
        string refused = null;
        try { await Ask(new() { ["request"] = "list", ["program"] = new JsonObject { ["name"] = "Lister" } }); } catch (ArgumentException ex) { refused = ex.Message; }
        me.Apply();
        var cancel = await Ask(new() { ["request"] = "cancel", ["submission"] = id });
        check(resume.Of("state") == "declined" && still && refused?.Contains("program", StringComparison.Ordinal) == true && cancel.Of("state") == "ok" && me.Reviews == asked + 2, $"PROG-28, DL-08 every change of an agent is the owner's, and it cannot speak as a program: {resume.Text} {refused} {cancel.Text}");
    }

    static string Limit(string text, int most) => text.Length <= most ? text : text[..most] + "…";

    static async Task ListCaptchaAsync(DownloadsClient client, LinksFixture web, ProgramCaller me, string outDir, Action<bool, string> check)
    {
        string script = Path.Combine(client.DownloadsDir, "hosts", "listfixture.js");
        Directory.CreateDirectory(Path.GetDirectoryName(script)!);
        File.WriteAllText(script, $$"""
            // Made up for the checks.
            host({
              id: "listfixture", name: "List fixture", version: 1, domains: ["{{AskingHost}}"],
              async list(url) { return { package: null, files: [{ page: url.href, name: url.path.endsWith("old") ? "list-old.bin" : "list-asked.bin", size: {{web.Data.Length}}, folder: [], gone: false }], folders: [], links: [] }; },
              async direct(url) { await pw.captcha({ kind: "image", page: url.href, image: "https://{{AskingHost}}/picture.png" }); throw pw.error("not for these checks"); },
            });
            """);
        try
        {
            await WaitUntilAsync(async () => (await client.HostsAsync()).Any(h => h.Id == "listfixture"), TimeSpan.FromSeconds(15));
            var (id, found) = await DownloadAdds.LookAsync(client, [$"https://{AskingHost}/f/list"], null);
            await client.AddResolvedAsync(id, found.Links, outDir, subfolders: false, torBox: false);
            CaptchaAsk[] asks = [];
            bool waits = await WaitUntilAsync(async () => (asks = await client.CaptchasAsync() ?? []).Any(a => a.File == "list-asked.bin"), TimeSpan.FromSeconds(20));
            string captcha = asks.FirstOrDefault(a => a.File == "list-asked.bin")?.Id;
            me.Rights(r => r with { All = true });
            var list = await me.Ask("list");
            var old = await me.Ask("cancel_captcha", new() { ["captcha"] = "0" });
            bool same = (await client.CaptchasAsync())?.Any(a => a.Id == captcha) == true;
            me.Rights(r => r with { All = false });
            me.Close();
            var shut = await me.Ask("cancel_captcha", new() { ["captcha"] = captcha });
            bool left = (await client.CaptchasAsync())?.Any(a => a.Id == captcha) == true;
            me.Apply();
            var cancel = await me.Ask("cancel_captcha", new() { ["captcha"] = captcha });
            bool ended = await WaitUntilAsync(async () => (await client.ListAllAsync())?.FirstOrDefault(i => i.Name == "list-asked.bin")?.Status == "error", TimeSpan.FromSeconds(15));
            check(waits && list.List("captchas").Any(c => (string)c["captcha"] == captcha && (string)c["file"] == "list-asked.bin") && old.Of("reason") == "captcha_gone" && same && shut.Of("state") == "declined" && left && cancel.Fine && ended && !list.Text.Contains(AskedPicture, StringComparison.Ordinal),
                $"PROG-24 a waiting CAPTCHA is listed without its picture, one that is gone cancels no other, and the right one is cancelled: {list.Say["captchas"]?.ToJsonString()} {old.Text} {cancel.Text}");
            await OlderSubmissionAsync();
        }
        finally { File.Delete(script); }

        async Task OlderSubmissionAsync()
        {
            var made = await me.Ask("submit", new() { ["full"] = false, ["key"] = "old-way", ["folder"] = outDir, ["links"] = new JsonArray($"https://{AskingHost}/f/old") });
            string sub = (string)made.Say["submission"]?["id"];
            Said now = null;
            await WaitUntilAsync(async () => (now = await me.Ask("status", new() { ["submission"] = sub })).List("captchas").Count > 0, TimeSpan.FromSeconds(20));
            var byKey = await me.Ask("status", new() { ["key"] = "old-way" });
            var plain = await me.Ask("status", new() { ["full"] = false, ["submission"] = sub });
            check(made.Exit == 0 && now.Whole && new[] { now, byKey }.All(s => s.List("downloads").Count == 1 && s.Row("list-old.bin") != null && s.List("captchas").Count == 1 && (string)s.List("captchas")[0]["file"] == "list-old.bin")
                && plain.Exit == 0 && new[] { "downloads", "captchas", "complete", "missing" }.All(n => !plain.Say.ContainsKey(n)) && plain.Say["submission"]?["files"]?[0] is JsonObject file && !file.ContainsKey("download"),
                $"PROG-20, PROG-24 a submission made without full has its downloads and CAPTCHAs in a full status, by id and by key, and its own answer is as before: {Limit(now.Text, 900)} {Limit(plain.Text, 500)}");
            foreach (var c in now.List("captchas")) await client.CancelCaptchaAsync((string)c["captcha"]);
        }
    }

    static async Task ListBrowserLinksAsync(DownloadsClient client, LinksFixture web, ProgramCaller me, Action<bool, string> check)
    {
        using var browser = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        string click = $"http://127.0.0.1:{web.ClickPort}";
        client.UpdateSettings(s => s.ClickNLoad.Enabled = true);
        bool open = await WaitUntilAsync(async () => { try { return (await browser.GetStringAsync(click + "/jdcheck.js")).Contains("jdownloader=true"); } catch (HttpRequestException) { return false; } }, TimeSpan.FromSeconds(10));
        foreach (string package in new[] { "First page", "Second page" })
            await browser.PostAsync(click + "/flash/add", new FormUrlEncodedContent(new Dictionary<string, string> { ["urls"] = web.At("/files/one.zip"), ["package"] = package, ["source"] = "https://site.example/x" }));
        me.Rights(r => r with { All = true });
        var list = await me.Ask("list");
        string first = (string)list.List("browser_links").FirstOrDefault(l => (string)l["package"] == "First page")?["session"], second = (string)list.List("browser_links").FirstOrDefault(l => (string)l["package"] == "Second page")?["session"];
        var found = await me.Ask("find", new() { ["session"] = second });
        var drop = await me.Ask("drop_links", new() { ["sessions"] = new JsonArray(first) });
        var twice = await me.Ask("drop_links", new() { ["sessions"] = new JsonArray(first) });
        bool stays = (await client.PendingAsync()).Any(p => p.Id == second);
        me.Rights(r => r with { All = false });
        me.Close();
        var shut = await me.Ask("drop_links", new() { ["sessions"] = new JsonArray(second) });
        bool still = (await client.PendingAsync()).Any(p => p.Id == second);
        check(open && first != null && found.Exit == 0 && drop.Fine && (string)drop.List("dropped").FirstOrDefault() == first && twice.List("dropped").Count == 0 && (string)twice.List("decided_before").FirstOrDefault() == first && stays && shut.Of("state") == "declined" && still,
            $"PROG-25, Contract 9 links of the browser are listed, looked up and dropped one by one, and only once: {list.Say["browser_links"]?.ToJsonString()} {Limit(found.Text, 300)} {drop.Text} {twice.Text} {shut.Text}");
        // #620: to forget a list that a web page has sent is to drop it, and that is asked for in the same way.
        JsonObject Forget() => new() { ["session"] = second, ["forget"] = true };
        var keep = await me.Ask("find", Forget());
        bool waits = (await client.PendingAsync()).Any(p => p.Id == second);
        me.Rights(r => r with { All = true });
        var forget = await me.Ask("find", Forget());
        bool gone = !(await client.PendingAsync()).Any(p => p.Id == second);
        var past = await me.Ask("find", Forget());
        check(keep.Of("state") == "declined" && waits && forget.Exit == 0 && (bool?)forget.Say["forgotten"] == true && gone && past.Exit == 0 && (bool?)past.Say["forgotten"] == false,
            $"Contract 9 forgetting links of the browser decides them, with the owner's word or his right for it: {keep.Text} {forget.Text} {past.Text}");
        await client.DropPendingAsync([second]);
    }

    static async Task ListBlockedAsync(DownloadsClient client, LinksFixture web, ProgramCaller me, string outDir, Action<bool, string> check)
    {
        var (realTarget, realApi, realAnalytics) = (ControlDApi.TokenTarget, ControlDApi.ApiBase, ControlDApi.AnalyticsBase);
        var (realOn, realManual, realEndpoint) = (Settings.ControlD, ControlDCollector.Manual, Settings.ControlDEndpoint);
        using var fake = new FakeControlD();
        ControlDApi.TokenTarget = "Pathweft/ControlD/Test/" + Guid.NewGuid().ToString("N");
        ControlDApi.ApiBase = new Uri(fake.Base + "api/"); ControlDApi.AnalyticsBase = instance => new Uri(fake.Base + "analytics/" + instance + "/");
        ControlDCollector.Manual = true;
        string name = "list." + BlockedNames;
        int reviews = 0;
        bool apply = false;
        ControlDChangeWindow.ShownForVerification = w => { reviews++; return apply ? w.ApplyForVerification() : Task.CompletedTask; };
        try
        {
            RemoteCredentials.Write(ControlDApi.TokenTarget, "Control D", FakeControlD.Token);
            Settings.ControlD = true; Settings.ControlDEndpoint = "fixturehome";
            ControlDCollector.StoreAccount(new("fixture", [new("fixturehome", "Home PC")]));
            await client.AddUriAsync($"http://{name}/list-blocked.bin", new() { ["dir"] = outDir, ["out"] = "list-blocked.bin", ["max-tries"] = "1" });
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using (var store = ControlDStore.Open()) store.Save((0, "fixturehome", now - 3600, now + 1), [new((now - 20) * 1000, "fixturehome", name, "A", 0, "filter", "ads_small", "", "", "fixtureprofile")], false, now);
            me.Rights(r => r with { All = true });
            Said list = null;
            bool blocked = await WaitUntilAsync(async () => (string)(list = await me.Ask("list")).Row("list-blocked.bin")?["blocked"]?["domain"] == name, TimeSpan.FromSeconds(60));
            var other = await me.Ask("allow_domain", new() { ["domain"] = "fine." + BlockedNames });
            var never = await me.Ask("allow_domain", new() { ["domain"] = name }, "never");
            var shut = await me.Ask("allow_domain", new() { ["domain"] = name });
            int writes = fake.Writes;
            apply = true;
            var allow = await me.Ask("allow_domain", new() { ["domain"] = name });
            (int Do, int Status, int? Group, string Comment) rule; lock (fake.Rules) fake.Rules.TryGetValue(name, out rule);
            check(blocked && other.Of("reason") == "not_blocked" && never.Of("state") == "needs_owner" && shut.Of("state") == "declined" && writes == 0 && allow.Exit == 0 && reviews == 2 && rule is { Do: 1, Status: 1 } && (bool?)allow.Say["allowed"] == true,
                $"PROG-25 a name that stops a download is allowed only in the owner's window, each time, also with all rights: {list?.Row("list-blocked.bin")?["blocked"]?.ToJsonString()} {other.Text} {never.Text} {shut.Text} {allow.Text}");
        }
        finally
        {
            ControlDChangeWindow.ShownForVerification = null;
            try { RemoteCredentials.Delete(ControlDApi.TokenTarget); } catch (System.ComponentModel.Win32Exception) { }
            (ControlDApi.TokenTarget, ControlDApi.ApiBase, ControlDApi.AnalyticsBase) = (realTarget, realApi, realAnalytics);
            (Settings.ControlD, ControlDCollector.Manual, Settings.ControlDEndpoint) = (realOn, realManual, realEndpoint);
        }
    }

    static async Task ListSettingsAsync(DownloadsClient client, LinksFixture web, ProgramCaller me, string outDir, Action<bool, string> check)
    {
        const string Hidden = "made-up-word-5519";
        me.Rights(r => default);
        me.Close();
        int was = me.Reviews;
        client.UpdateSettings(s => { s.Proxy.Address = ""; s.ConnectionsPerServer = 5; });
        var now = await me.Ask("settings");
        var engine = await client.EngineOptionsAsync();
        check(now.Whole && me.Reviews == was && now.Of("service") == "running" && now.Say["settings"]!.AsObject().Count == DownloadsRules.All.Length + 1 && now.Say["engine"]!.AsObject().Count == engine.Count(o => !DownloadsRules.OwnedOptions.ContainsKey(o.Name))
            && now.Say["engine_choices"]!.AsObject().Count == DownloadsRules.EngineChoices.Length && now.Say["programs"] == null && (int)now.Say["settings"]!["connections_per_server"]!["value"] == 5,
            $"PROG-22 every setting is read without a right, the allowed programs are not among them: {now.Say["settings"]?.ToJsonString()}");

        JsonObject Two() => new() { ["set"] = new JsonObject { ["connections_per_server"] = 7, ["max-tries"] = 9 } };
        var never = await me.Ask("settings", Two(), "never");
        var shut = await me.Ask("settings", Two());
        bool untouched = client.ReadSettings() is { ConnectionsPerServer: 5 } s0 && !s0.Engine.ContainsKey("max-tries");
        string rows = me.Rows;
        me.Apply();
        var set = await me.Ask("settings", Two());
        check(never.Of("state") == "needs_owner" && shut.Of("state") == "declined" && untouched && rows.Contains("connections_per_server: 5 → 7", StringComparison.Ordinal) && rows.Contains("max-tries: ", StringComparison.Ordinal) && set.Fine && client.ReadSettings() is { ConnectionsPerServer: 7 } s1 && s1.Engine.GetValueOrDefault("max-tries") == "9",
            $"PROG-22 a change is shown as old → new and made only with the owner's word: {rows} {set.Say["changed"]?.ToJsonString()} {set.Say["errors"]?.ToJsonString()}");
        // --- settings that are there already, with the list of programs: decided as a plain read is ---
        JsonObject Listed(JsonObject o) { o["programs"] = true; return o; }
        was = me.Reviews;
        var (readNever, sameNever) = (await me.Ask("settings", Listed([]), "never"), await me.Ask("settings", Listed(Two()), "never"));
        me.Close();
        var (readShut, sameShut) = (await me.Ask("settings", Listed([])), await me.Ask("settings", Listed(Two())));
        me.Apply();
        var (readShown, sameShown) = (await me.Ask("settings", Listed([])), await me.Ask("settings", Listed(Two())));
        check(readNever.Of("state") == "needs_owner" && sameNever.Text == readNever.Text && readShut.Of("state") == "declined" && sameShut.Text == readShut.Text && me.Reviews == was + 4 && readShown.Whole && sameShown.Whole
            && readShown.List("programs").Count > 0 && sameShown.Say["programs"]?.ToJsonString() == readShown.Say["programs"]?.ToJsonString() && sameShown.Say["changed"] is JsonArray { Count: 0 },
            $"PROG-22, PROG-23 settings that change nothing show the allowed programs only as a plain read does: {sameNever.Text} {sameShut.Text} {sameShown.Say["programs"]?.ToJsonString()}");
        was = me.Reviews;
        var same = await me.Ask("settings", Two());
        me.Rights(r => r with { All = true });
        string file = File.ReadAllText(client.SettingsPath);
        var wrong = await me.Ask("settings", new() { ["set"] = new JsonObject { ["connections_per_server"] = 99, ["max_download_kbps"] = 50 } });
        var ours = await me.Ask("settings", new() { ["set"] = new JsonObject { ["max-concurrent-downloads"] = 3 } });
        var bad = await me.Ask("settings", new() { ["set"] = new JsonObject { ["max-tries"] = "many" } });
        var unknown = await me.Ask("settings", new() { ["set"] = new JsonObject { ["no-such-thing"] = 1 } });
        var login = await me.Ask("settings", new() { ["set"] = new JsonObject { ["proxy.address"] = $"http://me:{Hidden}@proxy.example:80" } });
        check(same.Fine && same.List("changed").Count == 0 && me.Reviews == was && new[] { wrong, ours, bad, unknown, login }.All(a => a.Of("reason") == "bad_option") && ours.Text.Contains("max_concurrent", StringComparison.Ordinal) && !login.Text.Contains(Hidden, StringComparison.Ordinal) && File.ReadAllText(client.SettingsPath) == file,
            $"PROG-22 a value that is there asks nothing, a wrong one changes nothing, also not the right one beside it: {wrong.Text} {ours.Text} {bad.Text} {unknown.Text} {login.Text}");
        var reset = await me.Ask("settings", new() { ["reset"] = new JsonArray("connections_per_server", "max-tries"), ["set"] = new JsonObject { ["encryption"] = "required" }, ["programs"] = true });
        check(reset.Fine && me.Reviews == was && client.ReadSettings() is { } s2 && s2.ConnectionsPerServer == (int)DownloadsRules.Default(DownloadsRules.All.First(a => a.Id == "connections_per_server")) && !s2.Engine.ContainsKey("max-tries") && s2.Engine.GetValueOrDefault("bt-require-crypto") == "true"
            && reset.List("programs").Any(p => (string)p["name"] == "Lister") && !reset.Text.Contains("KeyHash", StringComparison.OrdinalIgnoreCase), $"PROG-22, PROG-23 with the right for it, reset and a choice of two options go at once, and the programs are shown without keys: {reset.Say["changed"]?.ToJsonString()} {reset.Say["programs"]?.ToJsonString()}");

        // --- secrets are written, never read ---
        var secret = await me.Ask("settings", new() { ["secrets"] = new JsonObject { ["proxy_password"] = Hidden, ["torbox_key"] = Hidden + "-key", ["sign_ins"] = new JsonArray(new JsonObject { ["host"] = "list.example", ["user"] = "someone", ["password"] = Hidden }) } });
        bool saved = DownloadsSecrets.Saved(DownloadsSecrets.ProxyTarget) && TorBoxKey.Saved && DownloadSignIns.List(client).Any(i => i.Host == "list.example");
        check(secret.Fine && saved && !secret.Text.Contains(Hidden, StringComparison.Ordinal) && !File.ReadAllText(client.SettingsPath).Contains(Hidden, StringComparison.Ordinal) && (bool?)secret.Say["secrets"]?["torbox_key"] == true, "PROG-22, Contract 8 a secret is saved in Credential Manager and never given back: " + secret.Say["secrets"]?.ToJsonString());
        var none = await me.Ask("settings", new() { ["secrets"] = new JsonObject { ["proxy_password"] = null, ["torbox_key"] = null, ["sign_ins"] = new JsonArray(new JsonObject { ["host"] = "list.example", ["password"] = null }) } });
        check(none.Fine && !DownloadsSecrets.Saved(DownloadsSecrets.ProxyTarget) && !TorBoxKey.Saved && DownloadSignIns.List(client).All(i => i.Host != "list.example"), "PROG-22 and null takes it away: " + none.Say["secrets"]?.ToJsonString());
        RemoteCredentials.Write(web.Credential, "TorBox", TestKey);

        // --- actions ---
        me.Close();
        was = me.Reviews;
        var account = await me.Ask("settings", new() { ["do"] = new JsonArray("check_torbox") });
        me.Rights(r => r with { TorBox = true });
        var known = await me.Ask("settings", new() { ["do"] = new JsonArray("check_torbox") });
        check(account.Of("state") == "declined" && me.Reviews == was + 1 && known.Exit == 0 && known.Say["did"]?["check_torbox"]?["ok"] != null, $"PROG-22 the account is asked only with the right for it: {account.Text} {known.Say["did"]?.ToJsonString()}");
        var again = await me.Ask("settings", new() { ["do"] = new JsonArray("restart") });
        check(again.Fine && (bool?)again.Say["did"]?["restart"]?["ok"] == true && await client.IsAliveAsync(), "PROG-22 the service is restarted: " + again.Say["did"]?.ToJsonString());

        was = me.Reviews;
        var off = await me.Ask("settings", new() { ["set"] = new JsonObject { ["enabled"] = false } });
        bool stopped = !client.Enabled && !await client.IsAliveAsync();
        var dark = await me.Ask("list");
        var read = await me.Ask("settings");
        var early = await me.Ask("settings", new() { ["set"] = new JsonObject { ["max-tries"] = 3 } });
        var refused = await me.Ask("settings", new() { ["set"] = new JsonObject { ["enabled"] = true } });
        bool stays = !client.Enabled && me.Reviews == was + 1;
        me.Apply();
        var on = await me.Ask("settings", new() { ["set"] = new JsonObject { ["enabled"] = true } });
        check(off.Fine && stopped && dark.Of("state") == "unavailable" && read.Exit == 0 && read.Of("service") == "off" && early.Of("reason") == "bad_option" && refused.Of("state") == "declined" && stays && on.Fine && client.Enabled && await client.IsAliveAsync(),
            $"PROG-22 Downloads can be turned off with the right, and turning it on is asked each time: {off.Say["changed"]?.ToJsonString()} {dark.Text} {early.Text} {refused.Text} {on.Say["errors"]?.ToJsonString()}");
    }
}
#endif
