#if DEBUG
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

// What a program asks for with "start": "now", against an engine and a service that are made up and keep their state.
internal static partial class DownloadsVerification
{
    sealed class StartFixture
    {
        internal const string A = "0000000000000001", B = "0000000000000002", R = "0000000000000003", S = "0000000000000004";
        internal readonly Dictionary<string, (string Status, bool Held)> Rows = [];
        internal readonly List<string> Said = [];
        internal int? Places = 1;
        internal bool BySpeed;
        /// Its description comes the moment its start is asked for.
        internal string Arrives;
        /// It runs on whatever is asked.
        internal string Refuses;
        /// What the review named, when the program had to be allowed.
        internal readonly List<string> Reviewed = [];
        readonly AllowedPrograms programs;
        internal Func<string, JsonElement, object> Service = (_, _) => null;
        readonly DownloadProgramsCommand command;
        readonly string key;
        internal readonly string Program;

        internal static JsonElement Json(object o) => JsonSerializer.SerializeToElement(o);

        internal StartFixture(string scratch)
        {
            var client = new DownloadsClient(scratch) { Enabled = true };
            programs = new AllowedPrograms(client);
            var (me, given) = programs.Allow(null, "Starter", @"C:\Made up\made-up.exe", scratch);
            programs.SetRights(me.Id, r => r with { All = true });
            (Program, key) = (me.Id, given);
            command = new DownloadProgramsCommand(client, ("made-up.exe", @"C:\Made up\made-up.exe"));
            object Row(string gid) => new
            {
                gid, status = Rows[gid].Status, dir = scratch, infoHash = "00112233445566778899aabbccddeeff" + gid[8..], pathweftChoose = Rows[gid].Held ? "true" : "false",
                pathweftFiles = new { count = 3, selectedCount = 3, first = new { index = "1", path = Path.Combine(scratch, gid + ".bin"), length = "10", completedLength = "0", uris = Array.Empty<object>() } },
            };
            JsonElement With(params string[] states) => Json(Rows.Where(r => states.Contains(r.Value.Status)).Select(r => Row(r.Key)).ToArray());
            client.RpcReadOverrideForVerification = (method, args) => Task.FromResult<JsonElement?>(method switch
            {
                "aria2.tellActive" => With("active"),
                "aria2.tellWaiting" => With("waiting", "paused"),
                "aria2.tellStatus" => Json(Row((string)args[0])),
                "aria2.getGlobalOption" => Places is { } n ? Json(new Dictionary<string, string> { ["max-concurrent-downloads"] = n.ToString() }) : (JsonElement?)null,
                "aria2.getFiles" => Json(Enumerable.Range(1, 3).Select(n => new { index = n.ToString(), path = Path.Combine(scratch, n + ".bin"), length = "10", completedLength = "0", selected = "true", uris = Array.Empty<object>() }).ToArray()),
                _ => Json(Array.Empty<object>()),
            });
            client.RpcWriteOverrideForVerification = (method, args) =>
            {
                if (method == "aria2.changePosition") return Task.FromResult<JsonElement?>(Json(0));
                string gid = (string)args[0];
                Said.Add(method["aria2.".Length..] + " " + gid);
                var row = Rows[gid];
                if (method == "aria2.pause" && gid == Refuses) return Task.FromException<JsonElement?>(new InvalidOperationException("It cannot be paused now"));
                if (method == "aria2.pause") Rows[gid] = ("paused", false);
                if (method == "aria2.unpause") Rows[gid] = ("waiting", false);
                if (method != "aria2.unpauseChosen") return Task.FromResult<JsonElement?>(Json("OK"));
                bool left = row is { Status: "paused", Held: true };
                if (row.Status == "paused" && !left) Rows[gid] = ("waiting", false);
                return Task.FromResult<JsonElement?>(Json(new { gid, left }));
            };
            client.ResolverOverrideForVerification = (method, args) =>
            {
                var a = Json(args ?? new { });
                if (Service(method, a) is { } own) return Task.FromResult(Json(own));
                return Task.FromResult(Json(method switch
                {
                    "pathweft.checkOptions" => new { errors = new { } },
                    "pathweft.hold" => new { held = 0 },
                    "pathweft.programDownloads" => new { downloads = Array.Empty<object>(), own = Array.Empty<string>() },
                    "pathweft.forceStart" => Forced(a.GetProperty("id").GetString(), a.GetProperty("whole").GetBoolean()),
                    _ => (object)new { jobs = Array.Empty<object>(), notes = new { } },
                }));
            };
        }

        object Forced(string id, bool whole)
        {
            if (id == Arrives) Rows[id] = ("paused", true);
            if (!BySpeed) return new { started = false, left = false };
            Said.Add("forceStart " + id + (whole ? " whole" : ""));
            if (Rows[id].Held && !whole) return new { started = false, left = true };
            Rows[id] = ("active", false);
            return new { started = true, left = false };
        }

        /// The request as a program sends it, and its answer.
        internal async Task<JsonObject> ChangeAsync(JsonObject more, params (string Gid, string Status, bool Held)[] rows)
        {
            Rows.Clear();
            foreach (var (gid, status, held) in rows) Rows[gid] = (status, held);
            Said.Clear();
            var o = new JsonObject { ["protocol"] = 1, ["request"] = "change", ["full"] = true, ["program"] = new JsonObject { ["name"] = "Starter", ["key"] = key }, ["review"] = "never", ["start"] = "now" };
            foreach (var (name, value) in more) o[name] = value?.DeepClone();
            var (_, text) = await command.AnswerAsync(JsonSerializer.SerializeToUtf8Bytes(o)).WaitAsync(TimeSpan.FromSeconds(60));
            return JsonNode.Parse(text)!.AsObject();
        }

        internal Task<JsonObject> StartAsync(string[] gids, params (string Gid, string Status, bool Held)[] rows) =>
            ChangeAsync(new JsonObject { ["downloads"] = new JsonArray([.. gids.Select(g => JsonValue.Create(g))]) }, rows);

        /// The same request from a program without the right for the whole list; its review is accepted.
        internal async Task<JsonObject> ReviewedStartAsync(string[] gids, params (string Gid, string Status, bool Held)[] rows)
        {
            Reviewed.Clear();
            var (before, here) = (DownloadChangeWindow.ShownForVerification, McpReview.HereForVerification);
            programs.SetRights(Program, r => r with { All = false });
            DownloadChangeWindow.ShownForVerification = w => { Reviewed.AddRange(w.RowsForVerification); return w.ApplyForVerification(); };
            // The checks have the application already; the review would start one of its own.
            McpReview.HereForVerification = true;
            try
            {
                return await ChangeAsync(new JsonObject { ["downloads"] = new JsonArray([.. gids.Select(g => JsonValue.Create(g))]), ["review"] = "ask" }, rows);
            }
            finally
            {
                (DownloadChangeWindow.ShownForVerification, McpReview.HereForVerification) = (before, here);
                programs.SetRights(Program, r => r with { All = true });
            }
        }

        internal string Told(JsonObject answer) => $"{string.Join("; ", Said)} | {string.Join(", ", Rows.Select(r => $"{r.Key[^1]} {r.Value.Status}{(r.Value.Held ? " held" : "")}"))} | {answer["errors"]?.ToJsonString() ?? answer.ToJsonString()}";
    }

    static bool ErrorsAre(JsonObject answer, params (string Id, string Part)[] wanted) =>
        answer["errors"] is JsonArray errors && errors.Count == wanted.Length && wanted.All(w => errors.Any(e => (string)e["download"] == w.Id && ((string)e["message"]).Contains(w.Part, StringComparison.Ordinal)));

    /// #786: places are worked out before a paused download is touched. #766: a torrent whose files come meanwhile is left alone.
    static async Task VerifyStartOfSeveralAsync(Action<bool, string> check)
    {
        const string A = StartFixture.A, B = StartFixture.B, R = StartFixture.R;
        string scratch = Path.Combine(Path.GetTempPath(), "pathweft-dl-several-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var f = new StartFixture(scratch);
            var one = await f.StartAsync([A, B], (A, "paused", false), (B, "paused", false));
            check(f.Rows[A].Status == "waiting" && f.Rows[B].Status == "paused" && f.Said.SequenceEqual(["unpauseChosen " + A]) && ErrorsAre(one, (B, "it cannot start now")),
                "#786 two paused and one place: the second was never resumed: " + f.Told(one));
            f.Places = null;
            var unread = await f.StartAsync([A, B], (A, "paused", false), (B, "paused", false));
            check(f.Said.Count == 0 && f.Rows.Values.All(r => r.Status == "paused") && ErrorsAre(unread, (A, ""), (B, "")), "#786 with the number unreadable nothing changes: " + f.Told(unread));
            f.Places = 1;
            f.BySpeed = true;
            var speed = await f.StartAsync([A, B], (A, "paused", false), (B, "paused", false));
            check(f.Rows.Values.All(r => r.Status == "active") && f.Said.SequenceEqual(["forceStart " + A, "forceStart " + B]) && ErrorsAre(speed), "#786 by speed both start: " + f.Told(speed));
            f.BySpeed = false;

            var held = await f.StartAsync([A, B], (A, "paused", true), (B, "paused", false), (R, "active", false));
            string[] room = ["unpauseChosen " + B, "pause " + R, "unpauseChosen " + R];
            check(f.Rows[A] == ("paused", true) && f.Said.SequenceEqual(room) && ErrorsAre(held, (A, DownloadsClient.ChooseFirst)), "CHO-2 of two, the one that waits for a choice stays and takes no place: " + f.Told(held));
            f.Arrives = A;
            var came = await f.StartAsync([A, B], (A, "paused", false), (B, "paused", false), (R, "active", false));
            check(f.Rows[A] == ("paused", true) && f.Said.SequenceEqual(["unpauseChosen " + A, .. room]) && ErrorsAre(came, (A, DownloadsClient.ChooseFirst)),
                "#766 one whose files come after the list was read stays too, and its place goes to the next: " + f.Told(came));
            var late = await f.StartAsync([A], (A, "waiting", false), (R, "active", false));
            check(f.Rows[A] == ("paused", true) && f.Said.SequenceEqual(["unpauseChosen " + A]) && ErrorsAre(late, (A, DownloadsClient.ChooseFirst)), "#766 named alone, but not seen waiting for a choice, it stays and nothing makes room: " + f.Told(late));
            f.Arrives = null;
            var mine = await f.StartAsync([A], (A, "paused", true));
            check(f.Rows[A] == ("waiting", false) && f.Said.SequenceEqual(["unpause " + A]) && ErrorsAre(mine), "CHO-2 the one row that was named alone and seen waiting starts whole: " + f.Told(mine));
            await OverTheNumberAsync(f, check);
        }
        finally
        {
            try { Directory.Delete(scratch, true); } catch (IOException) { }
        }
    }

    /// #786: after the change from by speed two run where one may. Both make room for the first that is started.
    static async Task OverTheNumberAsync(StartFixture f, Action<bool, string> check)
    {
        const string A = StartFixture.A, B = StartFixture.B, R = StartFixture.R, S = StartFixture.S;
        string[] both = ["unpauseChosen " + A, "pause " + S, "unpauseChosen " + S, "pause " + R, "unpauseChosen " + R];
        var alone = await f.StartAsync([A], (A, "paused", false), (R, "active", false), (S, "active", false));
        check(f.Said.SequenceEqual(both) && f.Rows[A].Status == "waiting" && ErrorsAre(alone), "#786 two run at number 1: both make room for the one that is started: " + f.Told(alone));
        var two = await f.StartAsync([A, B], (A, "paused", false), (B, "paused", false), (R, "active", false), (S, "active", false));
        check(f.Said.SequenceEqual(both) && f.Rows[B] == ("paused", false) && ErrorsAre(two, (B, "it cannot start now")), "#786 two run at number 1: of two only the first starts, and the second is not touched: " + f.Told(two));

        // What the review names is what is paused then; the one that waits for a choice needs no room in either.
        string[] Named() => [.. f.Reviewed.Where(r => r.StartsWith("Has to wait for it: ", StringComparison.Ordinal)).Select(r => r["Has to wait for it: ".Length..].Replace(".bin", "")).Order()];
        string[] Paused() => [.. f.Said.Where(s => s.StartsWith("pause ", StringComparison.Ordinal)).Select(s => s["pause ".Length..]).Order()];
        var reviewed = await f.ReviewedStartAsync([A, B], (A, "paused", false), (B, "paused", false), (R, "active", false), (S, "active", false));
        check(Named().SequenceEqual([R, S]) && Paused().SequenceEqual([R, S]), $"#786 the review names both that are paused then ({string.Join(" | ", f.Reviewed)}): " + f.Told(reviewed));
        f.Places = 2;
        var choice = await f.ReviewedStartAsync([A, B], (A, "paused", true), (B, "paused", false), (R, "active", false), (S, "active", false));
        check(Named().SequenceEqual([S]) && Paused().SequenceEqual([S]), $"#786 at the number one makes room, and none for a torrent that waits for a choice ({string.Join(" | ", f.Reviewed)}): " + f.Told(choice));
        f.Places = 3;
        var under = await f.StartAsync([A, B], (A, "paused", false), (B, "paused", false), (R, "active", false), (S, "active", false));
        check(f.Said.SequenceEqual(["unpauseChosen " + A, "unpauseChosen " + B, "pause " + S, "unpauseChosen " + S]) && ErrorsAre(under), "#786 below the number the first takes the free place and one makes room for the second: " + f.Told(under));

        f.Places = 1;
        f.Refuses = S;
        var stuck = await f.StartAsync([A], (A, "paused", false), (R, "active", false), (S, "active", false));
        check(f.Said.SequenceEqual(both[..2]) && f.Rows[R].Status == "active" && ErrorsAre(stuck, (A, S)), "#786 when one of them cannot be paused, no other is, and the message names it: " + f.Told(stuck));
        f.Refuses = null;
    }

    /// #785: a choice of files that failed never lets the rest of the request work on the files the torrent had before.
    static async Task VerifyFailedChoiceAsync(Action<bool, string> check)
    {
        const string A = StartFixture.A, B = StartFixture.B, R = StartFixture.R;
        string scratch = Path.Combine(Path.GetTempPath(), "pathweft-dl-failed-choice-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var f = new StartFixture(scratch);
            JsonObject Limit() => new() { ["download_limit_kb"] = 20 };
            foreach (bool bySpeed in new[] { false, true })
            {
                f.BySpeed = bySpeed;
                f.Service = (method, _) => method == "pathweft.chooseFiles" ? throw new IOException("The choice could not be written down") : null;
                foreach (var (file, why) in new[] { (4, "no file of that number"), (2, "could not be written down") })
                {
                    var told = await f.ChangeAsync(new JsonObject { ["downloads"] = new JsonArray(JsonValue.Create(A)), ["files"] = new JsonArray(JsonValue.Create(file)), ["options"] = Limit(), ["queue"] = "top" }, (A, "paused", true), (R, "active", false));
                    check(f.Said.Count == 0 && f.Rows[A] == ("paused", true) && f.Rows[R] == ("active", false) && ErrorsAre(told, (A, why)), $"#785 change with file {file}, whose choice fails, does nothing else{(bySpeed ? " by speed" : "")}: " + f.Told(told));
                }

                // A submission of two torrents: the choice in the first fails, the second goes on.
                object Submission() => new
                {
                    id = "sub-1", key = "k", program = f.Program, name = "Starter", folder = scratch, created = 1, state = "choose_files",
                    files = Enumerable.Range(1, 4).Select(n => new { number = n, url = "magnet:?xt=urn:btih:00", name = $"{n}.bin", state = n < 4 ? "choose_files" : "paused", size = 4, done = 0, source = n < 4 ? "s" : "t", file = n < 4 ? n : 0, path = Path.Combine(scratch, $"{n}.bin") }).ToArray(),
                };
                f.Service = (method, _) => method switch
                {
                    "pathweft.programStatus" => new { submission = Submission() },
                    "pathweft.programTake" => new { submission = Submission(), errors = new[] { new { source = "s", message = "The choice could not be written down" } } },
                    "pathweft.programDownloads" => new { downloads = Enumerable.Range(1, 4).Select(n => new { number = n, id = n < 4 ? A : B, whole = true, shared = false, with = Array.Empty<int>() }).ToArray(), own = new[] { A, B } },
                    _ => (object)null,
                };
                var take = await f.ChangeAsync(new JsonObject { ["submission"] = "sub-1", ["take"] = new JsonArray(new JsonObject { ["source"] = "s", ["files"] = new JsonArray(JsonValue.Create(2)) }), ["options"] = Limit() }, (A, "paused", true), (B, "paused", false));
                check(f.Rows[A] == ("paused", true) && f.Said.SequenceEqual(["changeOption " + B, bySpeed ? "forceStart " + B : "unpauseChosen " + B])
                    && take["errors"] is JsonArray { Count: 1 } only && (string)only[0]["source"] == "s", $"#785 take that could not be written leaves its torrent alone, and the other one starts{(bySpeed ? " by speed" : "")}: " + f.Told(take));
            }
        }
        finally
        {
            try { Directory.Delete(scratch, true); } catch (IOException) { }
        }
    }
}
#endif
