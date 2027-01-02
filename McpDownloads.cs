using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace FileExplorer;

// DL-08 (#225, #226, #239, #243): MCP read/write tools and definitions for Pathweft's downloads service.
internal static partial class McpTools
{
    internal static DownloadsClient McpDownloadsClient = DownloadsClient.Shared;
    static readonly string[] DownloadTools = ["downloads_list", "download_status", "find_download_links", "download_add", "download_pause", "download_resume", "download_remove", "downloads_set_limits", "download_request"];
    static readonly Dictionary<string, string[]> DownloadAllowed = new()
    {
        ["downloads_list"] = [], ["download_status"] = ["id"],
        ["find_download_links"] = ["text", "file", "password"],
        ["download_add"] = ["url", "urls", "torrent", "folder"],
        ["download_pause"] = ["id", "all"], ["download_resume"] = ["id", "all", "start_candidate"],
        ["download_remove"] = ["id", "delete_files"],
        ["downloads_set_limits"] = ["id", "max_download_kbps", "max_upload_kbps"],
        ["download_request"] = ["request"]
    };

    static Task<object> QueryDownload(string tool, JsonElement value, CancellationToken cancel)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new ArgumentException("Invalid arguments");
        var allowed = DownloadAllowed[tool];
        if (value.EnumerateObject().Select(x => x.Name).FirstOrDefault(x => !allowed.Contains(x)) is { } unknown)
            throw new ArgumentException("Unknown argument: " + unknown);
        var arguments = new Arguments(value);
        return tool switch
        {
            "downloads_list" => DownloadsList(cancel),
            "download_status" => DownloadStatus(arguments, cancel),
            "find_download_links" => FindDownloadLinks(arguments, cancel),
            "download_add" => DownloadAdd(arguments, cancel),
            "download_pause" => DownloadPause(arguments, cancel),
            "download_resume" => DownloadResume(arguments, cancel),
            "download_remove" => DownloadRemove(arguments, cancel),
            "download_request" => DownloadRequest(value, cancel),
            _ => DownloadsSetLimits(arguments, cancel)
        };
    }

    // #243: keep downloads tool definitions in McpDownloads.cs so McpTools.cs stays below the size ratchet.
    static object DownloadDefinition(string name)
    {
        string desc = name switch
        {
            "downloads_list" => "Lists downloads in Pathweft's downloads service (id, name, status, size, done, speeds, folder; of a torrent its chosen files, each with an id of its own, size, done and state). A torrent is in the list once. Read-only; answers that Downloads is off when disabled.",
            "download_status" => "Detailed status of one download, or of one file of a torrent, by id (files, sizes, speeds, error, module note). Read-only.",
            "find_download_links" => "Lists the files that links lead to, without downloading: direct links, pages, public shares of file hosts (Google Drive, MediaFire, Pixeldrain, GoFile, Dropbox, OneDrive, GitHub releases and others), folder listings and DLC/CCF/RSDF containers, with name, size and whether each is there. Takes up to 3 minutes.",
            "download_add" => "Adds links or magnet links, or a .torrent, .metalink or container file, to Pathweft's downloads service; pages and shares are resolved to their files as find_download_links does. Goes through the owner's review window unless Agent downloads is on and the links are HTTP(S)/FTP, lead to at most 64 files and go into the agent folder. A torrent that is in the list already gets the files it does not have; joined says how many were added and how many were there.",
            "download_pause" => "Asks the owner to pause one download or one file of a torrent (id) or all downloads (all: true). Nothing changes until Apply.",
            "download_resume" => "Asks the owner to resume one download or one file of a torrent (id) or all downloads (all: true). With all, torrents whose files are still to be chosen stay waiting; errors says how many. For a held TorBox candidate, start_candidate: true and its exact id ask the owner to start just that file before its program chooses. Nothing changes until Apply.",
            "download_remove" => "Asks the owner to remove a download, or one file of a torrent, by id (optionally deleting its files with delete_files: true). Nothing changes until Apply.",
            "downloads_set_limits" => "Asks the owner to set global or per-download (id) speed limits in KB/s (0 = no limit); those of a torrent hold for all its files. Nothing changes until Apply.",
            "download_request" => "Everything else the Downloads page can do, as one full request of Pathweft.exe --downloads (docs/DOWNLOADS-PROGRAMS.md in Darkaxt/Pathweft, Full requests). request.request is one of: capabilities, find (links, text, file or session; again; from for the next 500 of a long list; fresh), submit (key, and links, text, file or session with take: [{source, files}]; folder, start, torrents, torbox, choose_files, options; or torrent_select for one exact member of one magnet or .torrent, with no second choice; keep to submit a long list in parts), status, details, list, change (submission or downloads; take, files, options, queue: top/up/down/bottom, start: now, priority of files inside a torrent: high/normal/low), pause, resume, cancel (delete_files), clear_finished, drop_links, cancel_captcha, allow_domain, settings (set, reset, do). protocol, full and program are filled in. Reading is free; every change waits for the owner's Apply. For plain links into the agent folder use download_add.",
            _ => null
        };
        if (desc == null) return null;
        bool isWrite = name is "download_add" or "download_pause" or "download_resume" or "download_remove" or "downloads_set_limits" or "download_request";
        return new
        {
            name,
            description = desc,
            inputSchema = new
            {
                type = "object",
                properties = DownloadAllowed[name].ToDictionary(x => x, x => (object)(x switch
                {
                    "id" => new { type = "string", maxLength = 64, description = "Download id; <id>#<number> is one file of a torrent" },
                    "url" => new { type = "string", maxLength = 8192, description = "HTTP(S), FTP, SFTP or magnet URL" },
                    "urls" => new { type = "array", minItems = 1, maxItems = 64, items = new { type = "string", maxLength = 8192 }, description = "List of URLs or magnet links" },
                    "torrent" => new { type = "string", maxLength = 32767, description = "Absolute path to a .torrent, .metalink, .dlc, .ccf or .rsdf file" },
                    "file" => new { type = "string", maxLength = 32767, description = "Absolute path to a .torrent, .metalink, .dlc, .ccf or .rsdf file" },
                    "text" => new { type = "string", maxLength = 65536, description = "Links, or any text with links in it" },
                    "password" => new { type = "string", maxLength = 256, description = "Password of a protected share" },
                    "folder" => new { type = "string", maxLength = 32767, description = "Absolute local or UNC path" },
                    "request" => new
                    {
                        type = "object", description = "The full request. torrent_select is for submit only; use one magnet or .torrent and no other file selection.",
                        properties = new { torrent_select = new
                        {
                            type = "object", additionalProperties = false, required = new[] { "path" },
                            properties = new
                            {
                                path = new { type = "string", minLength = 1, description = "Exact case-sensitive torrent_path with / separators" },
                                size = new { type = "integer", minimum = 0, maximum = long.MaxValue, description = "Optional expected size in bytes" }
                            }
                        } }
                    },
                    "all" or "delete_files" => new { type = "boolean" },
                    "start_candidate" => new { type = "boolean", description = "Ask the owner to start this single held TorBox candidate before its program chooses; requires one exact candidate id and Apply" },
                    "max_download_kbps" or "max_upload_kbps" => new { type = "integer", minimum = 0, description = "Speed limit in KB/s (0 = no limit)" },
                    _ => new { type = "string" }
                })),
                required = name == "download_request" ? new[] { "request" } : name is "download_status" or "download_remove" ? new[] { "id" } : Array.Empty<string>(),
                additionalProperties = false
            },
            annotations = new { readOnlyHint = !isWrite, destructiveHint = isWrite, idempotentHint = !isWrite, openWorldHint = name is "find_download_links" or "download_request" }
        };
    }

    /// PROG-28: the same command as for programs, without a key: every change is the owner's to allow.
    static async Task<object> DownloadRequest(JsonElement value, CancellationToken cancel)
    {
        if (!value.TryGetProperty("request", out var given) || given.ValueKind != JsonValueKind.Object) throw new ArgumentException("request must be an object.");
        var request = JsonNode.Parse(given.GetRawText())!.AsObject();
        foreach (string filled in new[] { "protocol", "full", "program" })
            if (request.ContainsKey(filled)) throw new ArgumentException($"request.{filled} is filled in by Pathweft.");
        (request["protocol"], request["full"], request["program"]) = (1, true, new JsonObject { ["name"] = "An agent" });
        var (_, answer) = await new DownloadProgramsCommand(McpDownloadsClient, default, agent: true, stop: cancel).AnswerAsync(JsonSerializer.SerializeToUtf8Bytes(request));
        return JsonNode.Parse(answer);
    }

    static object DownloadsOff() => new
    {
        enabled = false,
        status = "Downloads is off in Pathweft (Settings > Downloads)."
    };

    static async Task<object> DownloadsList(CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        var listResult = await McpDownloadsClient.ListAllPagedAsync(cancel)
            ?? throw new InvalidOperationException(McpDownloadsClient.LastError ?? "The Pathweft downloads service is not running.");
        var state = await DownloadStateForDisplayAsync(cancel);
        var rows = DownloadRows(state == null ? listResult.Items : listResult.Items.Select(state.WithSelection).ToList());
        string status = $"{rows.Length} download{(rows.Length == 1 ? "" : "s")}." + (listResult.Complete ? "" : " List incomplete: " + listResult.Error);
        return new { enabled = true, complete = listResult.Complete, status, count = rows.Length, rows };
    }

    static async Task<DownloadsState> DownloadStateForDisplayAsync(CancellationToken cancel)
    {
        try { return await McpDownloadsClient.StateAsync(cancel); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { return null; }
    }

    static async Task<object> DownloadStatus(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string id = arguments.Text("id", required: true, max: 64);
        var set = DownloadSets.IsSet(id) ? await DownloadSetAsync(id, cancel) : default;
        var item = set.Item ?? await McpDownloadsClient.TellStatusAsync(DownloadFileItems.GidOf(id), cancel)
            ?? throw new InvalidOperationException(McpDownloadsClient.LastError ?? $"Download {id} was not found.");
        item = (await DownloadStateForDisplayAsync(cancel))?.WithSelection(item) ?? item;
        if (DownloadFileItems.IsFile(id)) item = DownloadFileItems.Find([item], id, out string why) ?? throw new InvalidOperationException(why);
        return new
        {
            enabled = true,
            id = item.Gid,
            name = item.Name,
            status = item.Status,
            phase = item.DisplayPhase,
            tries_again_in = item.TriesAgainIn,
            size = item.TotalLength,
            done = item.CompletedLength,
            down_speed = item.DownloadSpeed,
            up_speed = item.UploadSpeed,
            folder = item.Dir,
            with_account = item.WithAccount,
            files = item.Files,
            torrent_files = set.Members != null ? DownloadSets.Listed(set.Members) : DownloadFileItems.Listed(item),
            error_code = string.IsNullOrEmpty(item.ErrorCode) ? null : item.ErrorCode,
            error = string.IsNullOrEmpty(item.Problem) ? null : item.Problem,
            note = DownloadSets.CandidateNote(item, item.HasDeadline ? item.ModuleNote ?? item.Unpack : item.Unpack ?? item.ModuleNote)
        };
    }

    static async Task<object> DownloadReviewWrite(string title, string summary, string[] rows, Func<CancellationToken, Task<DownloadChangeWindow.Outcome>> apply, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        var (outcome, timedOut) = await McpReview.Show(token => DownloadChangeWindow.Ask(title, summary, rows, apply, token), cancel);
        if (outcome == null)
        {
            string why = timedOut ? "No answer within 10 minutes; nothing was changed." : "Cancelled by the owner; nothing was changed.";
            return McpReview.Answer("Declined", why, rows, null);
        }
        return McpReview.Answer(outcome.State, outcome.Detail, rows, outcome.After);
    }

    // #226: "0", "100K" and the byte count "102400" are the same limit.
    static bool LimitMatches(string got, string sent)
    {
        if (got == sent) return true;
        if (!long.TryParse(got, out long bytes)) return false;
        if (sent == "0") return bytes == 0;
        return sent.EndsWith('K') && long.TryParse(sent[..^1], out long k) && bytes == k * 1024;
    }

    static DownloadChangeWindow.Outcome RequireEnabledAtApply() =>
        McpDownloadsClient.Enabled ? null : new DownloadChangeWindow.Outcome("Not applied", "Downloads was turned off before Apply.", null);

    static async Task<object> DownloadAdd(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string single = arguments.Text("url", max: 8192);
        string[] urls = arguments.Paths("urls", 64);
        string torrent = arguments.Text("torrent", max: 32767);
        string rawFolder = arguments.Text("folder", max: 32767);
        string folder = rawFolder != null ? FullPath(rawFolder) : null;
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(single)) list.Add(single.Trim());
        if (urls != null) list.AddRange(urls.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()));
        if (torrent != null) torrent = FullPath(torrent);
        if (list.Count == 0 && torrent == null) throw new ArgumentException("Give url, urls or torrent.");

        // DL-11: read the agent-folder setting at the moment of each call. Direct add applies only when
        // enabled, all links are http/https/ftp (no magnet, no torrent/metalink), and the folder is absent
        // or resolves inside the agent folder.
        var settings = McpDownloadsClient.ReadSettings();
        string targetDir = null;
        bool direct = settings.Agent?.Enabled == true && torrent == null && list.Count > 0 && list.All(DownloadsAgent.IsDirectScheme)
            && DownloadsAgent.IsInsideAgentFolder(rawFolder, DownloadsAgent.EffectiveDir(settings), out targetDir);

        // DL-13: what the links lead to, looked at before anybody is asked.
        var (id, found) = await DownloadAdds.LookAsync(McpDownloadsClient, list, torrent, null, cancel);
        var wanted = found.Links.Where(l => l.Ticked).ToArray();
        var files = ResolvedLink.FilesOf(wanted);
        if (files.Length == 0) throw new InvalidOperationException("Nothing to download: " + ((found.Links.Any(l => l.Wanted) ? null : found.Links.FirstOrDefault()?.Detail) ?? found.Note ?? "no links found"));
        // Without a review nothing goes through TorBox, and a page cannot bring a whole site.
        if (direct && files.Length <= 64 && wanted.All(l => DownloadsAgent.IsDirectScheme(l.Url) && l.Host != null && !OnlyTorBox(l)))
            return await DownloadAddDirectAsync(id, wanted, targetDir, cancel);

        var rows = new List<string>();
        foreach (var l in files.Take(200)) rows.Add((l.Size is { } size ? MainWindow.Fmt(size) + "  " : "") + l.ShownName + "  (" + l.Url + ")" + (l.TorBox != "no" ? "  through TorBox" : ""));
        if (files.Length > 200) rows.Add($"and {files.Length - 200} more");
        if (wanted.Length > files.Length) rows.Add($"Mirrors, used when one of these gives no file: {wanted.Length - files.Length} at {string.Join(", ", wanted.Except(files).Select(l => l.Host).Distinct())}");
        int gone = found.Links.Count(l => !l.Wanted);
        if (gone > 0) rows.Add($"Left out: {gone} that are gone");
        if (found.Note != null) rows.Add(found.Note);
        rows.AddRange(await JoinRowsAsync(wanted, cancel));
        if (folder != null) rows.Add("Folder: " + folder);

        return await DownloadReviewWrite("Add download — Pathweft", files.Length == 1 ? "Add download?" : $"Add {files.Length} downloads?", rows.ToArray(), async ct =>
        {
            if (RequireEnabledAtApply() is { } off) return off;
            var added = await DownloadAdds.AddAsync(McpDownloadsClient, id, wanted, folder, torBox: true, plain: false, readBack: true, ct);
            string accountTrouble = string.IsNullOrEmpty(added.AccountTrouble) ? null : PerformancePanel.AccountAttentionText(added.AccountTrouble);
            string detail = added.Detail(named: true) + JoinedText(added) + (accountTrouble == null ? "" : " " + accountTrouble);
            return new DownloadChangeWindow.Outcome(added.State, detail, new { ids = added.Gids.ToArray(), joined = JoinedTold(added), verified = added.Verified, errors = added.Errors.Select(e => e.Source + ": " + e.Error).ToArray(), account_trouble = accountTrouble });
        }, cancel);
    }

    /// No resolver of Pathweft's own: only TorBox could fetch it.
    internal static bool OnlyTorBox(ResolvedLink l) => l.TorBox != "no" && l.State == "unknown" && l.Size == null;

    /// DL-13: the same list the Add box shows, read-only.
    static async Task<object> FindDownloadLinks(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string text = arguments.Text("text", max: 65536), file = arguments.Text("file", max: 32767);
        if (string.IsNullOrWhiteSpace(text) && file == null) throw new ArgumentException("Give text or file.");
        var (id, found) = await DownloadAdds.LookAsync(McpDownloadsClient, text == null ? [] : [text], file == null ? null : FullPath(file), arguments.Text("password", max: 256), cancel);
        _ = McpDownloadsClient.ForgetResolveAsync(id);
        const int most = 500;
        string more = found.Links.Length > most ? $"These are the first {most} of {found.Links.Length:N0} files; download_request reads the rest (start a new find with the same input, then call find with its session and next_from as from; do not pass full)." : null;
        return new
        {
            enabled = true, count = found.Links.Length, note = more == null ? found.Note : string.Join(" ", new[] { found.Note, more }.OfType<string>()),
            packages = found.Links.Take(most).GroupBy(l => l.Package).Select(g => new
            {
                name = g.Key,
                files = g.Select(l => new { name = l.Name, folder = l.Folder.Length > 0 ? l.Folder : null, size = l.Size, state = l.State, host = l.Host, url = l.Url, detail = l.Detail, torbox = l.TorBox == "no" ? null : l.TorBox, mirror = l.Mirror ? true : (bool?)null, chosen = l.Chosen ? (bool?)null : false })
            })
        };
    }

    // DL-11: direct add into the agent folder without the review window. Never logs URLs (DL-09).
    static async Task<object> DownloadAddDirectAsync(string id, ResolvedLink[] files, string targetDir, CancellationToken cancel)
    {
        Directory.CreateDirectory(targetDir);
        // A link to a .torrent or .metalink is saved as a file: following it would start a torrent without the review.
        var added = await DownloadAdds.AddAsync(McpDownloadsClient, id, files, targetDir, torBox: false, plain: true, readBack: true, cancel);
        string accountTrouble = string.IsNullOrEmpty(added.AccountTrouble) ? null : PerformancePanel.AccountAttentionText(added.AccountTrouble);
        return new
        {
            enabled = true, applied_without_review = true, state = added.State,
            detail = (added.Gids.Count > 0 ? "Applied without review. " : "") + added.Detail(named: false, " into " + targetDir) + (accountTrouble == null ? "" : " " + accountTrouble),
            folder = targetDir, ids = added.Gids.ToArray(), verified = added.Verified, errors = added.Errors.Select(e => e.Error).ToArray(),
            account_trouble = accountTrouble
        };
    }

    static async Task<object> DownloadPause(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string id = arguments.Text("id", max: 64);
        bool all = arguments.Flag("all");
        if (string.IsNullOrEmpty(id) && !all) throw new ArgumentException("Give id or all: true.");
        if (!all && DownloadFileItems.IsFile(id)) return await DownloadFileChange("pause", id, false, cancel);
        if (!all && DownloadSets.IsSet(id)) return await DownloadSetChange("pause", id, false, cancel);
        string label = all ? "Pause all downloads" : $"Pause download {id}";
        return await DownloadReviewWrite("Pause download — Pathweft", label + "?", [label], async ct =>
        {
            if (RequireEnabledAtApply() is { } off) return off;
            try
            {
                var r = all ? await McpDownloadsClient.PauseAllAsync(ct) : await McpDownloadsClient.PauseAsync(id, ct);
                if (r == null) return new DownloadChangeWindow.Outcome("Not applied", McpDownloadsClient.LastError ?? "The service did not answer.", null);
                var after = all ? null : await McpDownloadsClient.TellStatusAsync(id, ct);
                bool done = after?.Status == "paused";
                return new DownloadChangeWindow.Outcome(done ? "Confirmed" : "Accepted", done ? label + "." : label + " was accepted; the new state was not read back yet.", new { paused = all ? "all" : id, status = after?.Status });
            }
            catch (DownloadUncertainOutcomeException ex) { return new DownloadChangeWindow.Outcome("Unknown", ex.Message, null); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { return new DownloadChangeWindow.Outcome("Not applied", ex.Message, null); }
        }, cancel);
    }

    static async Task<object> DownloadResume(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string id = arguments.Text("id", max: 64);
        bool all = arguments.Flag("all");
        if (string.IsNullOrEmpty(id) && !all) throw new ArgumentException("Give id or all: true.");
        if (arguments.Flag("start_candidate"))
        {
            if (all || !DownloadsClient.IsJob(id)) throw new ArgumentException("Starting a candidate requires one exact candidate id and cannot use all.");
            var candidate = await McpDownloadsClient.EngineStatusAsync(id, cancel);
            if (candidate is not { ProgramCandidates: 1, Status: "paused", Set: not null, Chooses: not null })
                throw new InvalidOperationException("This file is not a held TorBox candidate; look at the list again.");
            string name = DownloadSource.Shown(candidate.Name);
            return await DownloadReviewWrite("Start one TorBox candidate — Pathweft",
                $"Start only {name} before the requesting program chooses? Other files stay on hold. This does not submit a choice for the program.",
                [$"{name} ({id})", candidate.ModuleNote ?? ""], async ct =>
                {
                    if (RequireEnabledAtApply() is { } off) return off;
                    try
                    {
                        await McpDownloadsClient.StartCandidateAsync(id, candidate.Chooses, ct);
                        return new DownloadChangeWindow.Outcome("Accepted", "Only the named candidate was released.", new { id });
                    }
                    catch (DownloadUncertainOutcomeException ex) { return new DownloadChangeWindow.Outcome("Unknown", ex.Message, null); }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException) { return new DownloadChangeWindow.Outcome("Not applied", ex.Message, null); }
                }, cancel);
        }
        if (!all && DownloadFileItems.IsFile(id)) return await DownloadFileChange("resume", id, false, cancel);
        if (!all && DownloadSets.IsSet(id)) return await DownloadSetChange("resume", id, false, cancel);
        string label = all ? "Resume all downloads" : $"Resume download {id}";
        return await DownloadReviewWrite("Resume download — Pathweft", label + "?", [label], async ct =>
        {
            if (RequireEnabledAtApply() is { } off) return off;
            try
            {
                string[] errors = all ? await McpDownloadsClient.ResumeAllAsync(ct) : [];
                string now = all ? null : await McpDownloadsClient.ResumeAsync(id, ct); // a failed one gets a new id
                var after = all ? null : await McpDownloadsClient.TellStatusAsync(now, ct);
                bool done = after?.Status is "active" or "waiting" or "complete";
                if (all && errors.Length > 0)
                    return new DownloadChangeWindow.Outcome("Completed with holds or errors", "Resume all finished; see which downloads could not be started.", new { errors });
                return new DownloadChangeWindow.Outcome(done ? "Confirmed" : "Accepted", done ? label + "." : label + " was accepted; the new state was not read back yet.", new { resumed = all ? "all" : id, id = now, status = after?.Status, errors });
            }
            catch (DownloadUncertainOutcomeException ex) { return new DownloadChangeWindow.Outcome("Unknown", ex.Message, null); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { return new DownloadChangeWindow.Outcome("Not applied", ex.Message, null); }
        }, cancel);
    }

    static async Task<object> DownloadRemove(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string id = arguments.Text("id", required: true, max: 64);
        bool deleteFiles = arguments.Flag("delete_files");
        if (DownloadFileItems.IsFile(id)) return await DownloadFileChange("remove", id, deleteFiles, cancel);
        if (DownloadSets.IsSet(id)) return await DownloadSetChange("remove", id, deleteFiles, cancel);
        string label = deleteFiles ? $"Remove download {id} and delete its files" : $"Remove download {id}";
        return await DownloadReviewWrite("Remove download — Pathweft", label + "?", [label], async ct =>
        {
            if (RequireEnabledAtApply() is { } off) return off;
            try
            {
                var res = await McpDownloadsClient.RemoveAndDeleteAsync(id, deleteFiles, ct);
                var kept = (res.Kept ?? []).Select(k => new { path = k.Path, reason = k.Reason }).ToArray();
                object after = new { removed = res.Removed ? id : null, stopped = res.Stopped, deleted = res.Deleted, kept, failed = res.Failed.Select(f => new { path = f.Path, error = f.Error }).ToArray(), uncertain = res.Uncertain };
                bool filesDone = !deleteFiles || (res.Error == null && res.Failed.Length == 0 && kept.Length == 0);
                bool changed = res.Removed || res.Stopped || res.Deleted.Length > 0;
                string detail = res.Error ?? label + ".";
                if (res.Uncertain) return new DownloadChangeWindow.Outcome(changed ? "Partly applied" : "Unknown", detail, after);
                if (res.Removed && filesDone) return new DownloadChangeWindow.Outcome("Confirmed", detail, after);
                if (changed) return new DownloadChangeWindow.Outcome("Partly applied", detail, after);
                return new DownloadChangeWindow.Outcome("Not applied", res.Error ?? "Could not remove download.", after);
            }
            catch (DownloadUncertainOutcomeException ex) { return new DownloadChangeWindow.Outcome("Unknown", ex.Message, null); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { return new DownloadChangeWindow.Outcome("Not applied", ex.Message, null); }
        }, cancel);
    }

    static async Task<object> DownloadsSetLimits(Arguments arguments, CancellationToken cancel)
    {
        if (!McpDownloadsClient.Enabled) return DownloadsOff();
        string id = arguments.Text("id", max: 64);
        int? down = arguments.Has("max_download_kbps") ? arguments.Integer("max_download_kbps", 0, 0, int.MaxValue) : null;
        int? up = arguments.Has("max_upload_kbps") ? arguments.Integer("max_upload_kbps", 0, 0, int.MaxValue) : null;
        if (down == null && up == null) throw new ArgumentException("Give max_download_kbps and/or max_upload_kbps.");
        if (DownloadFileItems.IsFile(id)) throw new ArgumentException($"A speed limit is the whole torrent's: give {DownloadFileItems.GidOf(id)}.");
        if (DownloadSets.IsSet(id)) throw new ArgumentException("TorBox fetches each of its files as a download of its own: give the id of one.");
        var opts = new Dictionary<string, string>();
        var rows = new List<string>();
        if (down is int d)
        {
            opts[id == null ? "max-overall-download-limit" : "max-download-limit"] = d == 0 ? "0" : $"{d}K";
            rows.Add((id == null ? "Global download limit: " : $"Download {id} limit: ") + (d == 0 ? "No limit" : $"{d} KB/s"));
        }
        if (up is int u)
        {
            opts[id == null ? "max-overall-upload-limit" : "max-upload-limit"] = u == 0 ? "0" : $"{u}K";
            rows.Add((id == null ? "Global upload limit: " : $"Upload {id} limit: ") + (u == 0 ? "No limit" : $"{u} KB/s"));
        }
        return await DownloadReviewWrite("Set download limits — Pathweft", "Change download speed limits?", rows.ToArray(), async ct =>
        {
            if (RequireEnabledAtApply() is { } off) return off;
            try
            {
                var r = id == null ? await McpDownloadsClient.ChangeGlobalOptionAsync(opts, ct) : await McpDownloadsClient.ChangeOptionAsync(id, opts, ct);
                if (r == null) return new DownloadChangeWindow.Outcome("Not applied", McpDownloadsClient.LastError ?? "The service did not answer.", null);
                var readBack = id == null ? await McpDownloadsClient.GetGlobalOptionAsync(ct) : await McpDownloadsClient.GetOptionAsync(id, ct);
                bool confirmed = readBack is { ValueKind: System.Text.Json.JsonValueKind.Object } rb
                    && opts.All(o => rb.TryGetProperty(o.Key, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String && LimitMatches(v.GetString(), o.Value));
                return new DownloadChangeWindow.Outcome(confirmed ? "Confirmed" : "Accepted", confirmed ? "Limits updated." : "The service accepted the limits; they could not be read back.", new { id, options = opts, confirmed });
            }
            catch (DownloadUncertainOutcomeException ex) { return new DownloadChangeWindow.Outcome("Unknown", ex.Message, null); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { return new DownloadChangeWindow.Outcome("Not applied", ex.Message, null); }
        }, cancel);
    }
}

// DL-08 (#226, #239): review window for MCP download write tools. Scrollable details; Apply/Cancel always visible.
internal sealed class DownloadChangeWindow : Window
{
    internal sealed record Outcome(string State, string Detail, object After)
    {
        // Confirmed = read back; Accepted = the service took it, not read back; Partly applied; Unknown; Not applied.
        internal string Tone => State is "Confirmed" or "Accepted" ? "NetworkAllowed" : State is "Partly applied" or "Completed with holds or errors" or "Unknown" ? "TransferWarn" : "RiskHigh";
    }
    /// PROG-08: what the owner may allow beside this one change, off until he turns it on, and the folder it holds for.
    internal sealed class Permission(string text, string[] folders, string folder, ProgramRights? rights = null)
    {
        internal string Text => text;
        internal string[] Folders => folders;
        internal string Folder = folder;
        internal bool Given;
        /// PROG-23: null where the request knows nothing of rights.
        internal ProgramRights? Rights = rights;
    }
    readonly Func<CancellationToken, Task<Outcome>> applyAction;
    readonly CheckBox allow;
    readonly ComboBox allowFolder;
    readonly StackPanel allowRights = new() { Margin = new Thickness(22, 4, 0, 0), Visibility = Visibility.Collapsed };
    CancellationToken expiry;
    readonly StackPanel result = new() { Margin = new Thickness(0, 10, 0, 0) };
    readonly Button apply = new() { Content = "Apply", MinHeight = 34, MinWidth = 110, Margin = new Thickness(0, 0, 8, 0) };
    readonly Button cancel = new() { Content = "Cancel", MinHeight = 34, MinWidth = 92, IsCancel = true, IsDefault = true };
    internal Outcome Result { get; private set; }
    internal Task Applying { get; private set; } = Task.CompletedTask;
#if DEBUG
    internal static Func<DownloadChangeWindow, Task> ShownForVerification;
    internal bool AllowsForVerification => allow != null;
    internal string OriginForVerification { get; private set; }
    internal string[] RowsForVerification { get; private set; }
    internal string[] FoldersForVerification => allowFolder == null ? [] : [allowFolder.IsVisible || allowFolder.Visibility == Visibility.Visible ? "shown" : "hidden", (string)allowFolder.SelectedItem, .. allowFolder.Items.Cast<string>()];
    internal void AllowForVerification(string folder = null) { if (allow != null) allow.IsChecked = true; if (folder != null) allowFolder.SelectedItem = folder; }
    internal string[] RightsForVerification => allowRights.Children.Count == 0 ? [] : [allowRights.Visibility == Visibility.Visible ? "shown" : "hidden", .. allowRights.Children.OfType<CheckBox>().Where(b => b.IsChecked == true).Select(System.Windows.Automation.AutomationProperties.GetName)];
    internal void PressRightForVerification(int n)
    {
        var box = (CheckBox)allowRights.Children[n];
        box.IsChecked = box.IsChecked != true;
        box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }
    internal Task ApplyForVerification() { ApplyNow(); return Applying; }
    internal Task ExpireAndApplyForVerification() { expiry = new CancellationToken(true); ApplyNow(); return Applying; }
#endif

    internal static async Task<Outcome> Ask(string title, string heading, string[] rows, Func<CancellationToken, Task<Outcome>> applyAction, CancellationToken cancel, string origin = null, Permission permission = null)
    {
        var window = new DownloadChangeWindow(title, heading, rows, applyAction, origin ?? McpReview.Asked, permission) { expiry = cancel };
#if DEBUG
        if (ShownForVerification != null) { await ShownForVerification(window); await window.Applying; return window.Result; }
#endif
        using var closing = cancel.Register(() => window.Dispatcher.BeginInvoke(() => { if (window.Applying.IsCompleted && window.IsVisible) window.Close(); }));
        window.ShowDialog();
        await window.Applying;
        return window.Result;
    }

    DownloadChangeWindow(string title, string heading, string[] rows, Func<CancellationToken, Task<Outcome>> applyAction, string origin, Permission permission)
    {
        this.applyAction = applyAction;
#if DEBUG
        (OriginForVerification, RowsForVerification) = (origin, rows);
#endif
        Title = title; Width = 540; MinWidth = 380;
        MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 40);
        SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; ShowInTaskbar = true; Topmost = true;
        var body = new DockPanel();
        var surface = new Border { Background = MainWindow.Tint(), Padding = new Thickness(20), Child = body };
        Content = surface;

        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = heading, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        top.Children.Add(McpReview.Origin(origin));
        DockPanel.SetDock(top, Dock.Top);
        body.Children.Add(top);

        var bottom = new StackPanel();
        if (permission != null)
        {
            allow = new CheckBox { Content = new TextBlock { Text = permission.Text, TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 14, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(allow, permission.Text);
            // The folder, with everything in it: shown once the switch is on.
            allowFolder = new ComboBox { ItemsSource = permission.Folders, SelectedItem = permission.Folder, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed, ToolTip = "This folder and everything in it" };
            allowFolder.SetResourceReference(StyleProperty, "PreviewClipCombo");
            System.Windows.Automation.AutomationProperties.SetName(allowFolder, "Folder the program may use, with everything in it");
            allowFolder.SelectionChanged += (_, _) => permission.Folder = (string)allowFolder.SelectedItem;
            allow.Checked += (_, _) => { permission.Given = true; allowFolder.Visibility = allowRights.Visibility = Visibility.Visible; };
            allow.Unchecked += (_, _) => { permission.Given = false; allowFolder.Visibility = allowRights.Visibility = Visibility.Collapsed; };
            bottom.Children.Add(allow);
            bottom.Children.Add(allowFolder);
            if (permission.Rights is { } given)
            {
                foreach (var one in RightBoxes(given, change => permission.Rights = change(permission.Rights ?? default))) allowRights.Children.Add(one);
                bottom.Children.Add(allowRights);
            }
        }
        bottom.Children.Add(result);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        McpReview.Style(apply, cancel);
        apply.Click += (_, _) => ApplyNow();
        cancel.Click += (_, _) => Close();
        buttons.Children.Add(apply); buttons.Children.Add(cancel);
        bottom.Children.Add(buttons);
        DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.Add(bottom);

        // #239: bounded ScrollViewer so long batches never push Apply/Cancel off-screen.
        var list = new StackPanel();
        foreach (string line in rows)
            list.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) });
        var scroll = new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height * 0.45)
        };
        body.Children.Add(scroll);

        AuxiliaryWindows.Prepare(this, surface);
        Loaded += (_, _) => cancel.Focus();
        Closing += (_, e) => { if (!Applying.IsCompleted) e.Cancel = true; };
    }

    /// The three switches of a program (PROG-23), here and in Settings.
    internal static CheckBox[] RightBoxes(ProgramRights now, Action<Func<ProgramRights, ProgramRights>> set)
    {
        var boxes = ProgramRights.Texts.Select(t => new CheckBox { Content = new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 4, 0, 0) }.Does("owner:rights")).ToArray();
        (boxes[0].IsChecked, boxes[1].IsChecked, boxes[2].IsChecked) = (now.TorBox, now.Upload, now.All);
        for (int i = 0; i < boxes.Length; i++)
        {
            int n = i;
            System.Windows.Automation.AutomationProperties.SetName(boxes[n], ProgramRights.Texts[n]);
            boxes[n].Click += (_, _) => Set(n, boxes[n].IsChecked == true);
        }
        return boxes;
        void Set(int n, bool on) => set(r => n switch { 0 => r with { TorBox = on }, 1 => r with { Upload = on }, _ => r with { All = on } });
    }

    void ApplyNow()
    {
        if (!apply.IsEnabled || Result != null) return;
        Applying = ApplyAsync();
    }

    async Task ApplyAsync()
    {
        apply.IsEnabled = false;
        if (allow != null) allow.IsEnabled = allowFolder.IsEnabled = allowRights.IsEnabled = false;
        try
        {
            // #226: the request expired (no answer in time, or the caller left): nothing is dispatched.
            Result = expiry.IsCancellationRequested
                ? new Outcome("Not applied", "The request expired before Apply; nothing was changed.", null)
                : await applyAction(CancellationToken.None);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException)
        {
            Result = new Outcome("Not applied", ex.Message, null);
        }
        result.Children.Clear();
        result.Children.Add(MaintenanceDialogParts.Callout(Result.State + ": " + Result.Detail, Result.Tone));
        McpReview.Finish(this, apply, cancel, Result.State is "Confirmed" or "Accepted");
    }
}
