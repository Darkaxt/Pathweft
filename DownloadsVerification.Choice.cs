#if DEBUG
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

// docs/DOWNLOADS-PROGRAMS.md, "Waiting for a choice of files": a file is its number, not its place in the answer (#768, #769, #770).
internal static partial class DownloadsVerification
{
    static async Task VerifyChoiceNumbersAsync(Action<bool, string> check)
    {
        string scratch = Path.Combine(Path.GetTempPath(), "pathweft-dl-choice-" + Guid.NewGuid().ToString("N")), outDir = Path.Combine(scratch, "out");
        Directory.CreateDirectory(outDir);
        try
        {
            var client = new DownloadsClient(scratch);
            client.Enabled = true;
            var (me, key) = new AllowedPrograms(client).Allow(null, "Chooser", @"C:\Made up\made-up.exe", outDir);
            var command = new DownloadProgramsCommand(client, ("made-up.exe", @"C:\Made up\made-up.exe"));

            // One torrent of three files that waits; the service gives the chosen ones their numbers.
            int[] chosen = null;
            bool unread = false;
            var said = new List<string>();
            int[] There() => unread ? [1] : chosen ?? [1, 2, 3];
            JsonElement Json(object o) => JsonSerializer.SerializeToElement(o);
            object Submission() => new
            {
                id = "sub-1", key = "k", program = me.Id, name = "Chooser", folder = outDir, created = 1, state = chosen == null ? "choose_files" : "downloading",
                files = There().Select(n => new { number = n, url = "magnet:?xt=urn:btih:00", name = $"{n}.bin", state = unread ? "waiting" : chosen == null ? "choose_files" : "downloading", size = 4, done = 0, source = "s", file = n, path = Path.Combine(outDir, $"{n}.bin") }).ToArray(),
            };
            client.ResolverOverrideForVerification = (method, args) =>
            {
                var a = Json(args ?? new { });
                int[] files = a.TryGetProperty("files", out var given) && given.ValueKind == JsonValueKind.Array ? [.. given.EnumerateArray().Select(n => n.GetInt32())] : [];
                switch (method)
                {
                    case "pathweft.checkOptions": return Task.FromResult(Json(new { errors = new { } }));
                    case "pathweft.programStatus": return Task.FromResult(Json(new { submission = Submission() }));
                    case "pathweft.programTake":
                        chosen = [.. a.GetProperty("take")[0].GetProperty("files").EnumerateArray().Select(n => n.GetInt32())];
                        said.Add("take " + string.Join(",", chosen));
                        return Task.FromResult(Json(new { submission = Submission(), errors = Array.Empty<string>() }));
                    case "pathweft.programDownloads":
                        if (unread && files.Length > 0) return Task.FromResult(Json(new { refused = "not_ready", message = "Its files could not be read; ask again" }));
                        int[] there = There();
                        if (files.Except(there).Any()) return Task.FromResult(Json(new { refused = "unknown_submission", message = $"File {files.Except(there).First()} was not chosen." }));
                        return Task.FromResult(Json(new { downloads = there.Where(n => files.Length == 0 || files.Contains(n)).Select(n => new { number = n, id = "0000000000000001", whole = true, shared = false, with = Array.Empty<int>() }).ToArray(), own = new[] { "0000000000000001" } }));
                    case "pathweft.programChange":
                        said.Add(a.GetProperty("action").GetString() + " " + string.Join(",", files));
                        return Task.FromResult(Json(new { submission = Submission(), errors = Array.Empty<string>() }));
                    default: return Task.FromResult(Json(new { }));
                }
            };
            client.RpcReadOverrideForVerification = (_, _) => Task.FromResult<JsonElement?>(Json(Array.Empty<string>()));
            client.RpcWriteOverrideForVerification = (method, args) => { said.Add(method + " " + args[0]); return Task.FromResult<JsonElement?>(Json("OK")); };
            async Task<JsonObject> Change(int[] files, bool take)
            {
                chosen = null;
                said.Clear();
                var o = new JsonObject
                {
                    ["protocol"] = 1, ["request"] = "change", ["full"] = true, ["program"] = new JsonObject { ["name"] = "Chooser", ["key"] = key }, ["review"] = "never",
                    ["submission"] = "sub-1", ["options"] = new JsonObject { ["download_limit_kb"] = 20 },
                };
                if (files.Length > 0) o["files"] = new JsonArray([.. files.Select(n => JsonValue.Create(n))]);
                if (take) o["take"] = new JsonArray(new JsonObject { ["source"] = "s", ["files"] = new JsonArray(3) });
                var (_, text) = await command.AnswerAsync(JsonSerializer.SerializeToUtf8Bytes(o)).WaitAsync(TimeSpan.FromSeconds(60));
                return JsonNode.Parse(text)!.AsObject();
            }

            // The third file, chosen and limited in one request: it is the only one in the list then, and still number 3.
            var third = await Change([3], take: true);
            check((string)third["state"] == "ok" && third["errors"]!.AsArray().Count == 0 && said.SequenceEqual(["take 3", "aria2.changeOption 0000000000000001"]),
                $"#770 a file that is chosen and gets an option in one request keeps its number: {string.Join("; ", said)} {third.ToJsonString()}");
            var both = await Change([1, 3], take: true);
            check((string)both["state"] == "ok" && both["errors"]!.AsArray() is { Count: 1 } one && (int)one[0]["number"] == 1 && said.SequenceEqual(["take 3", "aria2.changeOption 0000000000000001"]),
                $"#770 a number that the same request did not choose is an error of its own, and the other gets its option: {string.Join("; ", said)} {both.ToJsonString()}");
            var none = await Change([4], take: true);
            check((string)none["state"] == "refused" && said.Count == 0, $"#770 a number that is not there is refused before anything is chosen: {string.Join("; ", said)} {none.ToJsonString()}");

            unread = true;
            var early = await Change([1], take: false);
            check((string)early["reason"] == "not_ready" && said.Count == 0, $"#769 while its files could not be read a number changes nothing: {string.Join("; ", said)} {early.ToJsonString()}");
            var whole = await Change([], take: false);
            check((string)whole["state"] == "ok" && said.SequenceEqual(["aria2.changeOption 0000000000000001"]), $"#769 without numbers the torrent is meant: {string.Join("; ", said)} {whole.ToJsonString()}");
        }
        finally
        {
            try { Directory.Delete(scratch, true); } catch (IOException) { }
        }
        await VerifyLargeHeldChoiceAsync(check);
        await VerifyTorBoxCandidateChoiceAsync(check);
    }

    static async Task VerifyTorBoxCandidateChoiceAsync(Action<bool, string> check)
    {
        string scratch = Path.Combine(Path.GetTempPath(), "pathweft-choice-candidates-" + Guid.NewGuid().ToString("N"));
        string outDir = Path.Combine(scratch, "out");
        Directory.CreateDirectory(outDir);
        try
        {
            var client = new DownloadsClient(scratch) { Enabled = true };
            const string app = @"C:\Made up\made-up.exe";
            var (me, key) = new AllowedPrograms(client).Allow(null, "Chooser", app, outDir);
            var command = new DownloadProgramsCommand(client, ("made-up.exe", app));
            int[] chosen = null;
            const long Created = 1735689600;
            List<string> writes = [];
            JsonElement Json(object o) => JsonSerializer.SerializeToElement(o);
            object Submission(string id) => new
            {
                id, key = id, program = me.Id, name = "Chooser", folder = outDir, created = Created,
                state = id == "sub-alpha" && chosen != null ? "paused" : "choose_files",
                files = (id == "sub-alpha" && chosen != null ? chosen : [1, 2]).Select(n => new
                {
                    number = n, file = n, source = "s", name = $"{n}.bin", size = 4, torbox = true, torrent_path = $"sub/{n}.bin",
                    state = id == "sub-alpha" && chosen != null ? "paused" : "choose_files",
                    choice_actor = id == "sub-alpha" && chosen != null ? null : "requesting_program",
                }).ToArray(),
            };
            client.ResolverOverrideForVerification = (method, args) =>
            {
                var a = Json(args ?? new { });
                string id = a.TryGetProperty("submission", out var named) ? named.GetString() : "";
                if (method == "pathweft.programStatus") return Task.FromResult(Json(new { submission = Submission(id) }));
                if (method == "pathweft.checkOptions") return Task.FromResult(Json(new { errors = new { } }));
                // Full status and change review read the downloads behind the submission without mutating them.
                if (method == "pathweft.programDownloads" && id is "sub-alpha" or "sub-beta"
                    && a.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array && files.GetArrayLength() == 0)
                    return Task.FromResult(Json(new { downloads = Array.Empty<object>(), own = Array.Empty<string>() }));
                if (method == "pathweft.jobs") return Task.FromResult(Json(new { jobs = Array.Empty<object>() }));
                if (method == "pathweft.state") return Task.FromResult(Json(new { notes = new { } }));
                if (method == "pathweft.captchas") return Task.FromResult(Json(Array.Empty<object>()));
                if (method == "pathweft.programTake")
                {
                    var take = a.GetProperty("take").EnumerateArray().Single();
                    chosen = [.. take.GetProperty("files").EnumerateArray().Select(n => n.GetInt32())];
                    writes.Add($"{method} {id} {take.GetProperty("source").GetString()} {string.Join(",", chosen)}");
                    return Task.FromResult(Json(new { submission = Submission(id), errors = Array.Empty<object>() }));
                }
                writes.Add(method);
                return Task.FromResult(Json(new { }));
            };
            client.RpcReadOverrideForVerification = (method, _) => method switch
            {
                "aria2.tellActive" or "aria2.tellWaiting" or "aria2.tellStopped" => Task.FromResult<JsonElement?>(Json(Array.Empty<object>())),
                _ => throw new InvalidOperationException("Unexpected candidate fixture engine read: " + method),
            };
            client.RpcWriteOverrideForVerification = (method, _) =>
            {
                writes.Add(method);
                return Task.FromResult<JsonElement?>(Json("OK"));
            };
            async Task<JsonObject> Request(string kind, string id)
            {
                var request = new JsonObject
                {
                    ["protocol"] = 1, ["request"] = kind, ["full"] = true, ["program"] = new JsonObject { ["name"] = "Chooser", ["key"] = key },
                    ["submission"] = id,
                };
                if (kind == "change")
                {
                    request["review"] = "never";
                    request["take"] = new JsonArray(new JsonObject { ["source"] = "s", ["files"] = new JsonArray(2) });
                }
                var (_, text) = await command.AnswerAsync(JsonSerializer.SerializeToUtf8Bytes(request)).WaitAsync(TimeSpan.FromSeconds(60));
                return JsonNode.Parse(text)!.AsObject();
            }
            var alphaStatus = await Request("status", "sub-alpha");
            var betaStatus = await Request("status", "sub-beta");
            var a = alphaStatus["submission"];
            var b = betaStatus["submission"];
            var take = await Request("change", "sub-alpha");
            var betaAfter = await Request("status", "sub-beta");
            var after = betaAfter["submission"];
            static bool Complete(JsonObject status) => (bool?)status["complete"] == true && status["missing"] is JsonArray { Count: 0 };
            var picked = take["submission"]?["files"] as JsonArray;
            var errors = take["errors"] as JsonArray;
            int Members(JsonNode s) => (s?["files"] as JsonArray)?.Count ?? -1;
            check(Complete(alphaStatus) && Complete(betaStatus) && Complete(betaAfter)
                && Members(a) == 2 && Members(b) == 2 && (string)a?["state"] == "choose_files"
                && (string)b?["files"]?[0]?["choice_actor"] == "requesting_program"
                && (string)take["state"] == "ok" && errors is { Count: 0 }
                && (string)take["submission"]?["state"] == "paused" && picked is { Count: 1 } && (int?)picked[0]?["file"] == 2
                && (string)after?["state"] == "choose_files" && (long?)after?["created"] == Created
                && Members(after) == 2 && writes.SequenceEqual(["pathweft.programTake sub-alpha s 2"]),
                $"#1037 full change/take sends just one explicit index and no resume: counts={Members(a)}/{Members(b)}/{picked?.Count}/{Members(after)}, errors={errors?.Count}, writes={string.Join("; ", writes)}");
        }
        finally { try { Directory.Delete(scratch, true); } catch (IOException) { } }
    }

    // #1016 PACK-4: full status of a 15,000-file held torrent keeps every file's choose_files state and metadata, and change take selects one by number.
    static async Task VerifyLargeHeldChoiceAsync(Action<bool, string> check)
    {
        const int Many = 15_000, Chosen = 8_000, Small = 100;
        string scratch = Path.Combine(Path.GetTempPath(), "pathweft-dl-pack-" + Guid.NewGuid().ToString("N")), outDir = Path.Combine(scratch, "out");
        Directory.CreateDirectory(outDir);
        try
        {
            var client = new DownloadsClient(scratch);
            client.Enabled = true;
            var (me, key) = new AllowedPrograms(client).Allow(null, "Chooser", @"C:\Made up\made-up.exe", outDir);
            var command = new DownloadProgramsCommand(client, ("made-up.exe", @"C:\Made up\made-up.exe"));

            int[] chosen = null;
            var said = new List<string>();
            IEnumerable<int> There() => chosen ?? Enumerable.Range(1, Many);
            JsonElement Json(object o) => JsonSerializer.SerializeToElement(o);
            object Submission() => new
            {
                id = "sub-pack", key = "k-pack", program = me.Id, name = "Chooser", folder = outDir, created = 1, state = chosen == null ? "choose_files" : "downloading",
                files = There().Select(n => new
                {
                    number = n, url = "magnet:?xt=urn:btih:00", name = $"n{n}.bin", torrent_path = $"n{n}.bin",
                    state = chosen == null ? "choose_files" : "downloading", size = Small, done = 0, source = "s", file = n, torbox = false,
                    path = Path.Combine(outDir, "Set", $"n{n}.bin"),
                }).ToArray(),
            };
            client.ResolverOverrideForVerification = (method, args) =>
            {
                var a = Json(args ?? new { });
                switch (method)
                {
                    case "pathweft.programStatus": return Task.FromResult(Json(new { submission = Submission() }));
                    case "pathweft.programTake":
                        chosen = [.. a.GetProperty("take")[0].GetProperty("files").EnumerateArray().Select(n => n.GetInt32())];
                        said.Add("take " + string.Join(",", chosen));
                        return Task.FromResult(Json(new { submission = Submission(), errors = Array.Empty<string>() }));
                    case "pathweft.programDownloads":
                        return Task.FromResult(Json(new { downloads = There().Select(n => new { number = n, id = "0000000000000001", whole = true, shared = false, with = Array.Empty<int>() }).ToArray(), own = new[] { "0000000000000001" } }));
                    case "pathweft.captchas": return Task.FromResult(Json(Array.Empty<object>()));
                    case "pathweft.jobs": return Task.FromResult(Json(new { jobs = Array.Empty<object>() }));
                    case "pathweft.state": return Task.FromResult(Json(new { notes = new { } }));
                    default: throw new InvalidOperationException("Unexpected resolver RPC in the held torrent fixture.");
                }
            };
            client.RpcReadOverrideForVerification = (method, _) => method switch
            {
                "aria2.tellActive" or "aria2.tellWaiting" or "aria2.tellStopped" => Task.FromResult<JsonElement?>(Json(Array.Empty<object>())),
                _ => throw new InvalidOperationException("Unexpected engine read in the held torrent fixture."),
            };
            client.RpcWriteOverrideForVerification = (_, _) => throw new InvalidOperationException("Unexpected engine write in the held torrent fixture.");
            async Task<(int Exit, JsonObject Answer)> AskAsync(JsonObject o)
            {
                var (exit, text) = await command.AnswerAsync(JsonSerializer.SerializeToUtf8Bytes(o)).WaitAsync(TimeSpan.FromSeconds(60));
                return (exit, JsonNode.Parse(text)!.AsObject());
            }
            static string Outcome(int exit, JsonObject answer) => $"exit={exit}, state={answer["state"]}, reason={answer["reason"]}";

            // Status is read-only and its request schema has no review member.
            var (statusExit, status) = await AskAsync(new JsonObject
            {
                ["protocol"] = 1, ["request"] = "status", ["full"] = true, ["program"] = new JsonObject { ["name"] = "Chooser", ["key"] = key },
                ["submission"] = "sub-pack",
            });
            var listed = status["submission"]?["files"] as JsonArray;
            var missing = status["missing"] as JsonArray;
            bool allListed = statusExit == 0 && (string)status["state"] == "ok" && (bool?)status["complete"] == true && missing is { Count: 0 }
                && (string)status["submission"]?["state"] == "choose_files" && listed is { Count: Many };
            int? mismatch = null;
            for (int i = 0; allListed && i < Many; i++)
            {
                int n = i + 1;
                var f = listed![i]!.AsObject();
                string expected = $"n{n}.bin";
                allListed = (int?)f["number"] == n && (int?)f["file"] == n && (string)f["name"] == expected && (string)f["torrent_path"] == expected
                    && (int?)f["size"] == Small && (string)f["state"] == "choose_files" && (string)f["source"] == "s" && (bool?)f["torbox"] == false;
                if (!allListed) mismatch = n;
            }
            var knownGaps = new[] { "submission_downloads", "downloads", "notes", "captchas" };
            string missingNames = missing == null ? "not reported" : string.Join(", ", missing.Select(n =>
                n is JsonValue v && v.TryGetValue<string>(out string label) && knownGaps.Contains(label) ? label : "unknown"));
            check(allListed, $"#1016 full status of 15,000 held files keeps every file's choose_files state, number, name, torrent_path and size ({Outcome(statusExit, status)}, complete={status["complete"]}, missing=[{missingNames}], count={listed?.Count}, first mismatch={mismatch})");

            var (takeExit, taken) = await AskAsync(new JsonObject
            {
                ["protocol"] = 1, ["request"] = "change", ["full"] = true, ["program"] = new JsonObject { ["name"] = "Chooser", ["key"] = key }, ["review"] = "never",
                ["submission"] = "sub-pack", ["take"] = new JsonArray(new JsonObject { ["source"] = "s", ["files"] = new JsonArray(Chosen) }),
            });
            var after = taken["submission"]?["files"] as JsonArray;
            var only = after is { Count: 1 } ? after[0]!.AsObject() : null;
            var errors = taken["errors"] as JsonArray;
            bool tookOne = takeExit == 0 && (string)taken["state"] == "ok" && errors is { Count: 0 } && said.SequenceEqual([$"take {Chosen}"])
                && (string)taken["submission"]?["state"] == "downloading" && only != null
                && (int?)only["number"] == Chosen && (int?)only["file"] == Chosen && (string)only["name"] == $"n{Chosen}.bin" && (string)only["torrent_path"] == $"n{Chosen}.bin"
                && (int?)only["size"] == Small && (string)only["state"] == "downloading" && (string)only["source"] == "s" && (bool?)only["torbox"] == false;
            check(tookOne, $"#1016 change take on 15,000 held files selects only file {Chosen} ({Outcome(takeExit, taken)}, errors={errors?.Count}, count={after?.Count}, invocations={string.Join("; ", said)})");
        }
        finally
        {
            try { Directory.Delete(scratch, true); } catch (IOException) { }
        }
    }

    /// DL-25, #778: Force start by number pauses a running torrent to make room, while that gets its description and waits for a choice of its files.
    static async Task VerifyMakingRoomAsync(Action<bool, string> check)
    {
        const string One = "0000000000000001", Room = "0000000000000002";
        string scratch = Path.Combine(Path.GetTempPath(), "pathweft-dl-room-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var client = new DownloadsClient(scratch);
            client.Enabled = true;
            JsonElement Json(object o) => JsonSerializer.SerializeToElement(o);
            object Row(string gid, string status, bool held) => new
            {
                gid, status, dir = scratch, infoHash = "00112233445566778899aabbccddeeff00112233", pathweftChoose = held ? "true" : "false",
                pathweftFiles = new { count = 1, selectedCount = 1, first = new { index = "1", path = Path.Combine(scratch, gid + ".bin"), length = "10", completedLength = "0", uris = Array.Empty<object>() } },
            };
            client.ResolverOverrideForVerification = (method, _) => Task.FromResult(Json(method switch
            {
                "pathweft.forceStart" => new { started = false, left = false },
                "pathweft.hold" => new { held = 0 },
                _ => (object)new { jobs = Array.Empty<object>(), notes = new { } },
            }));
            // answer: what the engine says to the pause; then: what the paused row and the started one are afterwards.
            async Task<(string[] Said, List<(string Gid, string Error)> Errors)> StartAsync(Exception answer, (string Status, bool Held) then, string started, bool cameBefore = false)
            {
                var said = new List<string>();
                var rows = new Dictionary<string, (string Status, bool Held)> { [One] = cameBefore ? ("paused", true) : ("waiting", false), [Room] = ("active", false) };
                client.RpcReadOverrideForVerification = (method, args) => Task.FromResult<JsonElement?>(method switch
                {
                    "aria2.getGlobalOption" => Json(new Dictionary<string, string> { ["max-concurrent-downloads"] = "1" }),
                    "aria2.tellStatus" => Json(Row((string)args[0], rows[(string)args[0]].Status, rows[(string)args[0]].Held)),
                    _ => Json(Array.Empty<object>()),
                });
                client.RpcWriteOverrideForVerification = (method, args) =>
                {
                    said.Add($"{method} {args[0]}");
                    if (method == "aria2.changePosition") return Task.FromResult<JsonElement?>(Json(0));
                    if (method == "aria2.unpauseChosen")
                    {
                        var row = rows[(string)args[0]];
                        bool left = row is { Status: "paused", Held: true };
                        if (row.Status == "paused" && !left) rows[(string)args[0]] = ("waiting", false);
                        return Task.FromResult<JsonElement?>(Json(new { gid = (string)args[0], left }));
                    }
                    if (method == "aria2.pause")
                    {
                        (rows[Room], rows[One]) = (then, (started, false));
                        if (answer != null) return Task.FromException<JsonElement?>(answer);
                    }
                    return Task.FromResult<JsonElement?>(Json("OK"));
                };
                DownloadItem one = DownloadsClient.ParseItemForVerification(Json(Row(One, "waiting", false))), runner = DownloadsClient.ParseItemForVerification(Json(Row(Room, "active", false)));
                var errors = await client.StartNowAsync([one], [one, runner]);
                return ([.. said.Where(s => !s.StartsWith("aria2.changePosition", StringComparison.Ordinal))], errors);
            }
            string Told((string[] Said, List<(string Gid, string Error)> Errors) r) => string.Join("; ", r.Said) + " | " + string.Join("; ", r.Errors.Select(e => e.Gid + ": " + e.Error));
            string[] asked = ["aria2.unpauseChosen " + One], pausedOnly = [.. asked, "aria2.pause " + Room], takenBack = [.. pausedOnly, "aria2.unpauseChosen " + Room];

            var refused = await StartAsync(new InvalidOperationException("It cannot be paused now"), ("paused", true), "active");
            check(refused.Said.SequenceEqual(pausedOnly) && refused.Errors.Count == 0, "#778 a torrent that waits for a choice by the time it is paused to make room is not started: " + Told(refused));
            var runs = await StartAsync(new InvalidOperationException("It cannot be paused now"), ("active", false), "waiting");
            check(runs.Said.SequenceEqual(pausedOnly) && runs.Errors is [var no] && no.Gid == One && no.Error.Contains("could not be paused", StringComparison.Ordinal), "#778 a pause that was refused is not taken back, and no room is told: " + Told(runs));
            var lost = await StartAsync(new DownloadUncertainOutcomeException("The answer was lost"), ("paused", true), "active");
            check(lost.Said.SequenceEqual(pausedOnly), "#778 with the answer lost, one that waits for a choice is not started: " + Told(lost));
            var lostPaused = await StartAsync(new DownloadUncertainOutcomeException("The answer was lost"), ("paused", false), "active");
            check(lostPaused.Said.SequenceEqual(takenBack), "#778 with the answer lost, one that is only paused goes on: " + Told(lostPaused));
            var came = await StartAsync(null, ("paused", true), "active");
            check(came.Said.SequenceEqual(pausedOnly) && came.Errors.Count == 0, "#778 one whose files come after the pause waits for the choice: " + Told(came));
            var room = await StartAsync(null, ("paused", false), "active");
            check(room.Said.SequenceEqual(takenBack) && room.Errors.Count == 0, "DL-25 one that made room goes on by itself: " + Told(room));
            var early = await StartAsync(null, ("paused", false), "active", cameBefore: true);
            check(early.Said.SequenceEqual(asked) && early.Errors is [var first] && first == (One, DownloadsClient.ChooseFirst), "#778 one whose files came since the list was read is not started with all of them: " + Told(early));
        }
        finally
        {
            try { Directory.Delete(scratch, true); } catch (IOException) { }
        }
    }
}
#endif
