using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

// Full requests (docs/DOWNLOADS-PARITY.md): what the Add box can do, for another program. A list of links is looked at once, named by a session,
// and links and files are chosen from it by their source.
internal sealed partial class DownloadProgramsCommand
{
    const int MaxFullLinks = 500, MaxShownFiles = 100;
    /// What is new since 1.1.290; an old program reads it in the answer to capabilities.
    static readonly string[] Can = ["full", "sessions", "take", "text", "torrent_files", "metalink_files", "options", "start", "subfolders"];
    static readonly string[] FileTypes = [".torrent", ".metalink", ".meta4", ".dlc", ".ccf", ".rsdf"];
    static readonly string[] OptionNames = ["name", "connections", "download_limit_kb", "upload_limit_kb", "referer", "user_agent", "cookies", "headers", "checksum", "seed_ratio", "seed_minutes", "max_peers", "piece_order"];
    const string UploadWhy = "A torrent sends to others while it runs, and this program may not do that without asking.";

    static JsonObject FullCapabilities(IEnumerable<DownloadHost> hosts, AllowedProgram allowed) => new()
    {
        ["version"] = typeof(DownloadProgramsCommand).Assembly.GetName().Version?.ToString(3), ["allowed"] = allowed != null, ["folders"] = Array(allowed?.Folders ?? []),
        ["rights"] = new JsonObject { ["torbox"] = allowed?.Rights.TorBox == true, ["upload"] = allowed?.Rights.Upload == true, ["all"] = allowed?.Rights.All == true },
        ["max_links"] = MaxFullLinks, ["mirrors"] = true, ["schemes"] = Array([.. Schemes, "sftp", "magnet"]), ["files"] = Array(FileTypes), ["can"] = Array(Can),
        ["hosts"] = new JsonArray([.. hosts.Select(h => new JsonObject { ["name"] = h.Name, ["sites"] = h.Sites, ["problem"] = string.IsNullOrEmpty(h.Problem) ? null : h.Problem })]),
    };

    // --- find (PROG-13, PROG-14) ---

    async Task<JsonObject> FullFindAsync(Request ask)
    {
        if (ask.Forget)
        {
            await client.ForgetResolveAsync(ask.Session);
            return new JsonObject { ["session"] = ask.Session, ["forgotten"] = true };
        }
        string id = ask.Session ?? await client.ResolveAsync(Given(ask), ask.File == null ? [] : [Readable(ask.File)], ask.Password);
        var found = await KeptAsync(id, ask.Wait);
        return new JsonObject { ["session"] = id, ["done"] = found.Done, ["checked"] = found.Checked, ["total"] = found.Total, ["note"] = found.Note }.AddAll(Shown(found));
    }

    static string Given(Request ask) => ask.Typed ?? string.Join("\n", ask.Links);

    static string Readable(string file) => System.IO.File.Exists(file) ? file : throw new Refusal(Refused, "refused", "nothing_found", "The file is not there.");

    /// The list of a session, which ends half an hour after it was made or once its links were added.
    async Task<ResolvedList> KeptAsync(string session, bool wait)
    {
        try { return wait ? await client.ResolvedAsync(session) : await client.ResolveStatusAsync(session); }
        catch (InvalidOperationException) { throw new Refusal(Refused, "refused", "session_expired", "This list of links is no longer kept; look at the links again."); }
    }

    static JsonObject Shown(ResolvedList found)
    {
        // As the box ticks them at first: all that is there, a file with mirrors counted once.
        var chosen = ResolvedLink.FilesOf(found.Links.Where(l => l.Wanted));
        return new JsonObject
        {
            ["links"] = new JsonArray([.. found.Links.Select(l => new JsonObject
            {
                ["source"] = l.Source, ["package"] = l.Package, ["folder"] = l.Folder.Length > 0 ? l.Folder : null, ["name"] = l.Name, ["url"] = l.Url, ["kind"] = l.Kind, ["host"] = l.Host, ["size"] = l.Size,
                ["found"] = l.State, ["detail"] = l.Detail, ["retry_at"] = l.RetryAt, ["can_take"] = l.Wanted, ["mirror"] = l.Mirror, ["torbox"] = l.TorBox != "no",
                ["files"] = l.Files == null ? null : new JsonArray([.. l.Files.Select(f => new JsonObject { ["number"] = f.Index, ["path"] = f.Path, ["size"] = f.Size })]),
            })]),
            ["chosen"] = new JsonObject { ["count"] = chosen.Length, ["size"] = chosen.Sum(l => l.Size ?? 0), ["unknown_sizes"] = chosen.Count(l => l.Size == null) },
        };
    }

    // --- submit (PROG-15) ---

    async Task<JsonObject> FullSubmitAsync(Request ask, AllowedProgram allowed)
    {
        var order = new ProgramOrder(allowed?.Id ?? "", allowed?.Name ?? ask.Program, ask.Key, Identity(ask), ask.Folder);
        if (await KnownAsync(order) is { } before) return ask.DryRun ? Dry(false, "This was submitted before; the same request answers with it.") : Told(before, repeated: true);
        string why = Why(allowed);
        // A trial asks no site; what is not known without one reads as a review.
        if (ask.DryRun) return why != null ? Dry(true, why) : allowed.Rights.Upload || ask.Links.Length > 0 && !ask.Plan.Torrents ? Dry(false, "Nothing would be asked.") : Dry(true, "If a torrent is among the files: " + UploadWhy);

        var open = why == null ? null : OnlyReview(ask, order.Name + "\n" + order.Key, why);
        string id = ask.Session;
        try
        {
            id ??= await client.ResolveAsync(Given(ask), ask.File == null ? [] : [Readable(ask.File)], ask.Password);
            var found = await KeptAsync(id, wait: true);
            var take = ask.Take ?? Everything(ask, found);
            // First with what the program may do. A link list is taken without its torrents then, when its files have other addresses.
            bool upload = allowed?.Rights.Upload == true, asks = false;
            var answer = await client.SubmissionAddAsync(order, id, take, ask.Plan, upload, check: true);
            if (answer.Refused == "needs_upload" && !upload) answer = await client.SubmissionAddAsync(order, id, take, ask.Plan, upload = asks = true, check: true);
            Taken(answer);
            if (answer.Submission != null) return Told(answer, repeated: true); // another request with this key was first
            if (allowed != null)
            {
                why = Why(allowed = Still(ask)); // PROG-09: the owner may have changed the list meanwhile
                asks = upload && !allowed.Rights.Upload;
            }
            if (asks) why = why == null ? UploadWhy : why + " " + UploadWhy;
            if (why == null) return Told(Taken(await client.SubmissionAddAsync(order, id, take, ask.Plan, upload, check: false)));
            open ??= OnlyReview(ask, order.Name + "\n" + order.Key, why);
            var (rows, count) = Rows(ask, found, take, upload);
            return await ReviewAddAsync(ask, allowed, order, rows, count, why, (o, cancel) => client.SubmissionAddAsync(o, id, take, ask.Plan, upload, check: false, cancel));
        }
        finally
        {
            open?.Dispose();
            // A session of the program's own stays: after a review that was closed it may choose again.
            if (id != null && ask.Session == null) _ = client.ForgetResolveAsync(id);
        }

        // Contract 6: a place before downloads that are not the program's own.
        string Why(AllowedProgram a) => a == null ? "This program is not on the list of allowed programs." : !a.Covers(ask.Folder) ? "This folder is outside the folders the program may use."
            : ask.Plan.Start == "next" && !a.Rights.All ? "It wants to go before the other downloads that wait." : null;
        static JsonObject Dry(bool review, string message) => new() { ["dry_run"] = true, ["review"] = review, ["message"] = message };
    }

    /// Without a choice: all that is there, with its mirrors, and every file of a torrent or a link list (PROG-04 holds).
    static ProgramTake[] Everything(Request ask, ResolvedList found)
    {
        var gone = found.Links.Where(Missing).ToArray();
        var all = found.Links.Where(l => l.Wanted && !l.NoFile).ToArray();
        if (gone.Length > 0 && (!ask.Partial || all.Length == 0))
            throw new Refusal(Refused, "refused", "links_gone", gone.All(l => l.ListFrom != null) ? "Nothing was added: the site gives the list of files only later; retry_at says when." : $"Nothing was added: {gone.Length} of {found.Links.Length} found are gone or lead to no file.", Links(gone));
        if (all.Length == 0) throw new Refusal(Refused, "refused", "nothing_found", "Nothing was added: " + (found.Note ?? "these links lead to no file."));
        return [.. all.Select(l => new ProgramTake(l.Source, [.. (l.Files ?? []).Select(f => f.Index)]))];
    }

    /// What the review shows, and how many files that is.
    static (List<string> Rows, int Count) Rows(Request ask, ResolvedList found, ProgramTake[] take, bool upload)
    {
        var chosen = take.Select(t => (Link: found.Links.First(l => l.Source == t.Source), t.Files)).ToArray();
        var files = ResolvedLink.FilesOf(chosen, c => c.Link).ToArray();
        var rows = new List<string> { FolderRow(ask.Folder) };
        if (ask.File != null) rows.Add("From the file " + ask.File);
        if (ask.Plan.Start == "next") rows.Add("Goes before the other downloads that wait");
        if (ask.Plan.Start == "paused") rows.Add("Added paused");
        if (upload)
            foreach (var c in files.Where(c => c.Link.Kind is "torrent" or "metalink")) rows.Add($"May upload: {c.Link.ShownName} {(c.Link.Kind == "torrent" ? "is a torrent and sends" : "is a link list; what comes of it as a torrent sends")} to others while it runs");
        long known = 0; int unknown = 0, count = 0;
        var each = new List<string>();
        foreach (var (link, numbers) in files)
        {
            if (link.Files is not { Length: > 0 } inside)
            {
                (known, unknown, count) = (known + (link.Size ?? 0), unknown + (link.Size == null ? 1 : 0), count + 1);
                each.Add((link.Size is { } s ? MainWindow.Fmt(s) + "  " : "") + link.ShownName + "  (" + link.Url + ")");
                continue;
            }
            var mine = inside.Where(f => numbers.Contains(f.Index)).ToArray();
            (known, count) = (known + mine.Sum(f => f.Size), count + mine.Length);
            each.Add($"{link.ShownName}: {mine.Length} of {inside.Length} {(inside.Length == 1 ? "file" : "files")}");
            each.AddRange(mine.Take(MaxShownFiles).Select(f => "    " + MainWindow.Fmt(f.Size) + "  " + f.Path));
            if (mine.Length > MaxShownFiles) each.Add($"    and {mine.Length - MaxShownFiles} more");
        }
        if (known > 0) rows.Add("Together: " + MainWindow.Fmt(known) + (unknown > 0 ? " and files of unknown size" : ""));
        rows.AddRange(each);
        int mirrors = chosen.Length - files.Length;
        if (mirrors > 0) rows.Add($"Mirrors, used when one of these gives no file: {mirrors}");
        int gone = ask.Take == null ? found.Links.Count(Missing) : 0;
        if (gone > 0) rows.Add($"Left out: {gone} that {(gone == 1 ? "leads" : "lead")} to no file");
        return (rows, count);
    }

    /// "A repeated key" (docs/DOWNLOADS-PARITY.md): what was asked, as a hash. A file adds its content; once it is gone `?` stands there, and the service
    /// goes by the rest.
    static string Identity(Request ask)
    {
        var said = new JsonObject
        {
            ["session"] = ask.Take == null ? null : new JsonArray([.. ask.Take.Select(t => new JsonArray(t.Source, new JsonArray([.. (t.Files ?? []).Select(n => (JsonNode)n)])))]),
            ["links"] = ask.Links.Length == 0 ? null : Array(ask.Links), ["text"] = ask.Typed, ["file"] = ask.File?.ToLowerInvariant(),
            ["folder"] = ask.Folder.ToLowerInvariant(), ["torrents"] = ask.Plan.Torrents, ["start"] = ask.Plan.Start, ["subfolders"] = ask.Plan.Subfolders, ["password"] = ask.Password,
            ["options"] = ask.Plan.Options == null ? null : new JsonObject(ask.Plan.Options.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => KeyValuePair.Create(o.Key, (JsonNode)o.Value))),
        };
        string content = "-";
        if (ask.File != null)
            try { using var s = System.IO.File.OpenRead(ask.File); content = Convert.ToHexString(SHA256.HashData(s)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { content = "?"; }
        return "full:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(said.ToJsonString()))) + ":" + content;
    }

    sealed partial class Request
    {
        void ReadFull(JsonElement e)
        {
            (Typed, File, Session) = (Text(e, "text", MaxBytes), Text(e, "file", 32767), Text(e, "session", 100));
            Forget = Flag(e, "forget");
            Wait = !e.TryGetProperty("wait", out _) || Flag(e, "wait");
            bool torrents = Text(e, "torrents", 10) switch { null or "save" => false, "start" => true, _ => throw new BadRequestException("torrents must be start or save.") };
            string start = Text(e, "start", 10) switch { null => "now", "now" or "next" or "paused" and var s => s, _ => throw new BadRequestException("start must be now, next or paused.") };
            Plan = new(torrents, start, Flag(e, "subfolders"), Options(e));
            if (File != null)
            {
                if (!Path.IsPathFullyQualified(File) || DownloadsClient.FullOrNull(File) is not { } full) throw new BadRequestException("file must be a full path.");
                File = FileTypes.Contains(Path.GetExtension(full).ToLowerInvariant()) ? full : throw new Refusal(Refused, "refused", "not_supported", "file must be one of: " + string.Join(", ", FileTypes) + ".");
            }
            if (Kind is "find" or "submit")
            {
                int given = new[] { Links.Length > 0, !string.IsNullOrWhiteSpace(Typed), File != null, Session != null }.Count(x => x);
                if (given != 1) throw new BadRequestException("Give one of links, text, file and session.");
                if (Forget && Session == null) throw new BadRequestException("forget needs a session.");
            }
            if (Kind != "submit") return;
            if (e.TryGetProperty("take", out _)) Take = [.. Items(e, "take", MaxFullLinks, JsonValueKind.Object).Select(TakeOne)];
            if (Session != null != (Take != null)) throw new BadRequestException("session and take go together.");
            if (Take?.Length == 0) throw new Refusal(Refused, "refused", "nothing_chosen", "Choose at least one link.");
            if (Take?.Select(t => t.Source).Distinct().Count() != Take?.Length) throw new BadRequestException("take names a source twice.");
        }

        /// PROG-18: the options of the Add box and of Details, by their names there.
        static Dictionary<string, string> Options(JsonElement e)
        {
            if (!e.TryGetProperty("options", out var o)) return null;
            if (o.ValueKind != JsonValueKind.Object) throw new BadRequestException("options must be an object.");
            Only(o, OptionNames, "options.");
            string Number(string name) => !o.TryGetProperty(name, out var v) ? null : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : throw new BadRequestException($"options.{name} must be a number.");
            var headers = Items(o, "headers", 100, JsonValueKind.String).Select(h => h.GetString()).ToArray();
            if (headers.Any(h => h.Any(char.IsControl) || h.IndexOf(':') < 1)) throw new BadRequestException("options.headers must be texts like Name: value.");
            var built = new DownloadOptions
            {
                Name = Text(o, "name", 255), Connections = Number("connections"), DownloadLimit = Number("download_limit_kb"), UploadLimit = Number("upload_limit_kb"), Referer = Text(o, "referer", 8192),
                UserAgent = Text(o, "user_agent", 1024), Cookies = Text(o, "cookies", 16384), Headers = string.Join("\n", headers), Sum = Text(o, "checksum", 200), SeedRatio = Number("seed_ratio"),
                SeedMinutes = Number("seed_minutes"), MaxPeers = Number("max_peers"), PieceOrder = Text(o, "piece_order", 40),
            }.Build(out string error);
            if (built?.Values.Any(v => v.Contains('\r') || v.Contains('\0')) == true || built?.Any(b => b.Key != "header" && b.Value.Contains('\n')) == true) throw new BadRequestException("options must be single lines.");
            return error == null ? built : throw new Refusal(Refused, "refused", "bad_option", error);
        }

        static ProgramTake TakeOne(JsonElement t)
        {
            Only(t, ["source", "files"], "take.");
            string source = Text(t, "source", 100);
            if (string.IsNullOrEmpty(source)) throw new BadRequestException("take.source is missing.");
            var numbers = Items(t, "files", int.MaxValue, JsonValueKind.Number).Select(n => n.TryGetInt32(out int i) && i > 0 ? i : throw new BadRequestException("take.files must be numbers from 1."));
            return new(source, [.. numbers.Distinct().Order()]);
        }
    }
}
