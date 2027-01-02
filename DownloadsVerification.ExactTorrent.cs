#if DEBUG
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

internal static partial class DownloadsVerification
{
    static async Task VerifyInitialTorrentSelectAsync(string profile, Action<bool, string> check)
    {
        const string Magnet = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567";
        const string Member = "Set/.parts/Case.bin";
        string scratch = Path.Combine(profile, "exact-torrent-command"), torrent = Path.Combine(scratch, "example.torrent");
        Directory.CreateDirectory(scratch);
        var oldClient = McpTools.McpDownloadsClient;
        var oldReview = DownloadChangeWindow.ShownForVerification;
        bool oldReviewThread = McpReview.HereForVerification;
        try
        {
            // Settings verification already runs on the application's WPF dispatcher.
            McpReview.HereForVerification = true;
            // Marker for the managed input-file path. The resolver is substituted at the RPC boundary.
            File.WriteAllText(torrent, "synthetic torrent path fixture");
            var client = McpTools.McpDownloadsClient = new DownloadsClient(scratch);
            client.Enabled = true;
            var programs = new AllowedPrograms(client);
            var (program, key) = programs.Allow(null, "Exact member", @"C:\Made up\exact.exe", scratch);
            var command = new DownloadProgramsCommand(client, ("exact.exe", @"C:\Made up\exact.exe"));
            var calls = new List<string>();
            var previews = new List<JsonElement>();
            var writes = new List<JsonElement>();
            string[] reviewed = [];
            bool apply = false, oldExactPreview = false, oldExactWrite = false;
            DownloadChangeWindow.ShownForVerification = w => { reviewed = w.RowsForVerification; return apply ? w.ApplyForVerification() : Task.CompletedTask; };
            JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
            object Submission(JsonElement payload, bool waiting) => new
            {
                id = "sub-exact", key = payload.GetProperty("key").GetString(), program = payload.GetProperty("program").GetString(),
                name = "Exact member", folder = scratch, created = 1, state = waiting ? "waiting" : "complete",
                files = new[] { new { number = 1, source = "source-1", url = Magnet, name = "Case.bin", torrent_path = waiting ? null : Member, size = 0, done = 0, state = waiting ? "waiting" : "complete" } },
            };
            client.ResolverOverrideForVerification = (method, args) =>
            {
                calls.Add(method);
                var a = Json(args);
                object reply;
                switch (method)
                {
                    case "pathweft.resolve":
                        reply = new { id = a.GetProperty("files").GetArrayLength() > 0 ? "torrent" : "magnet" };
                        break;
                    case "pathweft.resolveStatus":
                        bool local = a.GetProperty("id").GetString() == "torrent";
                        // No member list is returned to the caller, even for an already-known source.
                        reply = new { state = "done", packages = new[] { new { name = "Set", links = new[] { new { id = 1, source = "source-1", kind = local ? "torrent" : "magnet", url = local ? torrent : Magnet, state = "unknown", name = "Set" } } } } };
                        break;
                    case "pathweft.submissionAddExact":
                    case "pathweft.submissionAdd":
                        bool box = a.GetProperty("torbox").GetBoolean(), preview = a.GetProperty("check").GetBoolean();
                        if (method == "pathweft.submissionAddExact" && (preview ? oldExactPreview : oldExactWrite))
                            throw new InvalidOperationException("Unknown method: pathweft.submissionAddExact");
                        if (preview)
                        {
                            previews.Add(a);
                            reply = !box && !a.GetProperty("upload").GetBoolean()
                                ? new { refused = "needs_upload" }
                                : new { folders = new[] { scratch }, torbox = box ? new[] { "source-1" } : [] };
                        }
                        else
                        {
                            writes.Add(a);
                            reply = new { submission = Submission(a, waiting: true) };
                        }
                        break;
                    case "pathweft.programStatus": reply = new { submission = Submission(writes[^1], waiting: false) }; break;
                    case "pathweft.programFind": reply = new { }; break;
                    case "pathweft.resolveCancel": reply = new { cancelled = true, waits = false }; break;
                    case "pathweft.programDownloads": reply = new { downloads = Array.Empty<object>() }; break;
                    case "pathweft.captchas": reply = Array.Empty<object>(); break;
                    case "pathweft.jobs": reply = new { jobs = Array.Empty<object>() }; break;
                    case "pathweft.state": reply = new { notes = new { } }; break;
                    default: throw new InvalidOperationException("Unexpected exact torrent fixture RPC: " + method);
                }
                return Task.FromResult(Json(reply));
            };
            client.RpcReadOverrideForVerification = (_, _) => Task.FromResult<JsonElement?>(Json(Array.Empty<object>()));
            client.RpcWriteOverrideForVerification = (method, _) => throw new InvalidOperationException("Unexpected exact torrent engine write: " + method);

            JsonObject Submit(string token) => new()
            {
                ["request"] = "submit", ["key"] = token, ["folder"] = scratch, ["links"] = new JsonArray(Magnet),
                ["start"] = "paused", ["torrent_select"] = new JsonObject { ["path"] = Member, ["size"] = 0 },
            };
            async Task<JsonObject> Cli(JsonObject request, bool full = true)
            {
                request["protocol"] = 1;
                request["full"] = full;
                request["program"] = new JsonObject { ["name"] = "Exact member", ["key"] = key };
                if ((string)request["request"] == "submit") request["review"] = "never";
                var (_, answer) = await command.AnswerAsync(JsonSerializer.SerializeToUtf8Bytes(request));
                return JsonNode.Parse(answer).AsObject();
            }
            async Task<JsonObject> Agent(JsonObject request) => ((JsonNode)await McpTools.Query("download_request", Json(new { request }), CancellationToken.None)).AsObject();
            static string State(JsonObject answer) => (string)answer["state"];
            bool Narrow(JsonElement a) => a.GetProperty("take").GetArrayLength() == 1 &&
                a.GetProperty("take")[0].GetProperty("source").GetString() == "source-1" &&
                a.GetProperty("take")[0].GetProperty("files").GetArrayLength() == 0 && !a.GetProperty("take")[0].GetProperty("whole").GetBoolean() &&
                a.GetProperty("torrent_select").GetProperty("path").GetString() == Member;

            Action<JsonObject>[] invalid =
            [
                q => q["torrent_select"] = "Set/Case.bin", q => q["torrent_select"] = new JsonObject { ["path"] = 3 },
                q => q["torrent_select"]["path"] = "Set/../Case.bin", q => q["torrent_select"]["path"] = @"C:\Case.bin",
                q => q["torrent_select"]["size"] = -1, q => q["torrent_select"]["size"] = 0.5,
                q => q["torrent_select"]["size"] = "0", q => q["torrent_select"]["size"] = null,
                q => q["choose_files"] = true, q => q["links"] = new JsonArray(Magnet, Magnet),
                q => q["links"] = new JsonArray(Magnet + "&%73o=0"), q => q["links"] = new JsonArray("https://example.invalid/report.bin"),
                q => { q.Remove("links"); q["session"] = "magnet"; q["take"] = new JsonArray(new JsonObject { ["source"] = "source-1", ["files"] = new JsonArray(1) }); },
            ];
            foreach (var mutate in invalid)
            {
                JsonObject cli = Submit("invalid"), agent = Submit("invalid");
                mutate(cli); mutate(agent);
                check(State(await Cli(cli)) == "bad_request" && State(await Agent(agent)) == "bad_request" && calls.Count == 0,
                    "#1020 invalid or mixed exact selection does not reach either program RPC boundary: " + agent.ToJsonString());
            }
            check(State(await Cli(Submit("legacy-invalid"), full: false)) == "bad_request" && calls.Count == 0,
                "#1020 legacy submit does not accept the full-only selector");

            var denied = await Cli(Submit("denied-upload"));
            var boxRequest = Submit("denied-torbox");
            boxRequest["torbox"] = true;
            var deniedBox = await Cli(boxRequest);
            check(State(denied) == "needs_owner" && State(deniedBox) == "needs_owner" && writes.Count == 0,
                "#1020 no direct upload or TorBox submission without the corresponding right or Apply");

            programs.SetRights(program.Id, r => r with { Upload = true });
            int firstBoundary = calls.Count;
            oldExactPreview = true;
            var oldPreview = await Cli(Submit("old-preview"));
            oldExactPreview = false;
            check(State(oldPreview) == "unavailable" && writes.Count == 0 &&
                calls.Skip(firstBoundary).Where(c => c.StartsWith("pathweft.submissionAdd", StringComparison.Ordinal)).SequenceEqual(["pathweft.submissionAddExact"]),
                "#1048 an older service rejects the exact preview before any ordinary add or accepted receipt");
            var receipt = await Cli(Submit("direct"));
            var direct = writes.Single();
            var status = await Cli(new() { ["request"] = "status", ["submission"] = "sub-exact" });
            check(Narrow(direct) && Narrow(previews[^1]) && direct.GetProperty("torrent_select").GetProperty("size").GetInt64() == 0 &&
                direct.GetProperty("start").GetString() == "paused" && direct.GetProperty("upload").GetBoolean() &&
                (string)receipt["submission"]?["id"] == "sub-exact" && (string)receipt["submission"]?["state"] == "waiting" &&
                (string)status["submission"]?["files"]?[0]?["torrent_path"] == Member && !calls.Contains("pathweft.programTake"),
                "#1020 one direct magnet submit forwards the exact selection and a receipt; normal status reports the exact member without a second take");

            programs.SetRights(program.Id, r => r with { Upload = false, TorBox = true });
            var session = Submit("session"); session.Remove("links");
            session["session"] = "magnet"; session["take"] = new JsonArray(new JsonObject { ["source"] = "source-1" });
            session["torrent_select"].AsObject().Remove("size");
            int resolutions = calls.Count(c => c == "pathweft.resolve");
            var known = await Cli(session);
            check(State(known) == "ok" && Narrow(writes[^1]) && !writes[^1].GetProperty("upload").GetBoolean() &&
                !writes[^1].GetProperty("torrent_select").TryGetProperty("size", out _) && calls.Count(c => c == "pathweft.resolve") == resolutions,
                "#1020 a known session source needs neither find nor a member list, can omit size, and TorBox permission does not imply upload");

            JsonObject Local()
            {
                var q = Submit("direct"); q.Remove("links"); q["file"] = torrent; return q;
            }
            int declineBoundary = calls.Count;
            var declined = await Agent(Local());
            check(State(declined) == "declined" && writes.Count == 2 && reviewed.Any(r => r.Contains(Member) && r.Contains("0 bytes")),
                $"#1020 MCP review shows the exact .torrent member and expected size; closing adds nothing (state={State(declined)}, reason={declined["reason"]}, message={declined["message"]}, writes={writes.Count}, RPCs={string.Join(", ", calls.Skip(declineBoundary))}, rows={string.Join(" | ", reviewed)})");
            apply = true;
            DownloadChangeWindow.ShownForVerification = w => { oldExactWrite = true; return w.ApplyForVerification(); };
            int swapBoundary = calls.Count;
            var swapped = await Agent(Local());
            check(State(swapped) == "refused" && swapped["submission"] == null && writes.Count == 2 &&
                calls.Skip(swapBoundary).Where(c => c.StartsWith("pathweft.submissionAdd", StringComparison.Ordinal))
                    .SequenceEqual(["pathweft.submissionAddExact", "pathweft.submissionAddExact"]),
                $"#1048 service replacement after an exact preview and during review fails closed at Apply, with no ordinary add or accepted receipt (state={State(swapped)}, reason={swapped["reason"]}, message={swapped["message"]}, writes={writes.Count}, RPCs={string.Join(", ", calls.Skip(swapBoundary))})");
            oldExactWrite = false;
            DownloadChangeWindow.ShownForVerification = w => w.ApplyForVerification();
            var added = await Agent(Local());
            check(State(added) == "ok" && writes.Count == 3 && Narrow(writes[^1]) &&
                writes[^1].GetProperty("torrent_select").GetRawText() == previews[^1].GetProperty("torrent_select").GetRawText() &&
                writes[^1].GetProperty("fingerprint").GetString() == previews[^1].GetProperty("fingerprint").GetString() &&
                writes[^1].GetProperty("torbox_sources")[0].GetString() == "source-1" && !calls.Contains("pathweft.programTake"),
                $"#1020 applying MCP submit forwards the reviewed selector, route and fingerprint exactly once (state={State(added)}, reason={added["reason"]}, message={added["message"]}, writes={writes.Count}, previews={previews.Count})");

            var changed = Submit("direct"); changed["torrent_select"]["path"] = "Set/.parts/case.bin";
            var changedCase = await Cli(changed);
            string changedFingerprint = writes[^1].GetProperty("fingerprint").GetString();
            var resized = Submit("direct"); resized["torrent_select"]["size"] = 1;
            var changedSize = await Cli(resized);
            check(State(changedCase) == "ok" && State(changedSize) == "ok" &&
                changedFingerprint != direct.GetProperty("fingerprint").GetString() &&
                writes[^1].GetProperty("fingerprint").GetString() != direct.GetProperty("fingerprint").GetString(),
                "#1020 changing the exact case or expected size changes the request fingerprint even under the same key");

            int legacyBoundary = calls.Count;
            var numeric = Submit("numeric"); numeric.Remove("links"); numeric.Remove("torrent_select");
            numeric["session"] = "magnet"; numeric["take"] = new JsonArray(new JsonObject { ["source"] = "source-1", ["files"] = new JsonArray(3) });
            var numbers = await Cli(numeric);
            var choose = Submit("choose"); choose.Remove("torrent_select"); choose["choose_files"] = true;
            var held = await Cli(choose);
            check(State(numbers) == "ok" && writes[^2].GetProperty("take")[0].GetProperty("files")[0].GetInt32() == 3 &&
                State(held) == "ok" && writes[^1].GetProperty("choose_files").GetBoolean() && !writes[^1].TryGetProperty("torrent_select", out _) &&
                calls.Skip(legacyBoundary).Count(c => c == "pathweft.submissionAdd") == 4 && !calls.Skip(legacyBoundary).Contains("pathweft.submissionAddExact"),
                "#1020 existing numeric and interactive submissions retain their separate wire contracts");
            VerifySavedTorBoxResumeReview(check);
        }
        finally
        {
            McpTools.McpDownloadsClient = oldClient;
            DownloadChangeWindow.ShownForVerification = oldReview;
            McpReview.HereForVerification = oldReviewThread;
            Directory.Delete(scratch, recursive: true);
        }
    }

    static void VerifySavedTorBoxResumeReview(Action<bool, string> check)
    {
        const string Hold = "The saved TorBox download is on hold";
        JsonObject Result(bool mixed)
        {
            var rows = new JsonArray(new JsonObject { ["id"] = "job-held", ["state"] = "paused", ["phase"] = "remote_recovered" });
            if (mixed) rows.Add(new JsonObject { ["id"] = "job-eligible", ["state"] = "waiting" });
            return new JsonObject
            {
                ["downloads"] = rows,
                ["errors"] = new JsonArray(new JsonObject { ["download"] = "job-held", ["message"] = Hold }),
            };
        }
        foreach (bool mixed in new[] { false, true })
        {
            var outcome = DownloadProgramsCommand.ReviewOutcome("resume", Result(mixed));
            check(outcome.State == "Completed with holds or errors" && outcome.Detail == "1 could not be done: " + Hold,
                mixed ? "#1059 mixed reviewed Resume reports the hold without guessing how many changed" : "#1059 held-only reviewed Resume does not claim it was applied");
        }
        check(DownloadProgramsCommand.ReviewOutcome("pause", Result(false)).State == "Partly applied",
            "#1059 other reviewed actions retain their outcome wording");
    }
}
#endif
