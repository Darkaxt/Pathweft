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
    }
}
#endif
