using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

// Pathweft.exe --downloads (docs/DOWNLOADS-PROGRAMS.md): another program hands links to Pathweft's downloads and follows them.
// One JSON request on the input, one JSON answer on the output. Nothing is repeated here after an unknown outcome (PROG-06).
internal sealed partial class DownloadProgramsCommand(DownloadsClient client, (string Name, string Path) caller, bool agent = false, CancellationToken stop = default)
{
    const int Ok = 0, Refused = 1, BadRequest = 2, Unavailable = 4, Uncertain = 5, MaxLinks = 256, MaxBytes = 1024 * 1024;
    static readonly string[] Schemes = ["http", "https", "ftp"];
    static readonly Dictionary<string, string[]> Members = new()
    {
        ["capabilities"] = [], ["find"] = ["links", "password"],
        ["submit"] = ["key", "folder", "links", "partial", "review", "dry_run"], ["status"] = ["submission", "key"],
        ["pause"] = ["submission", "files", "review"], ["resume"] = ["submission", "files", "review"], ["cancel"] = ["submission", "files", "review"], ["change"] = ["submission", "files", "review"],
        ["details"] = ["submission", "files", "downloads", "all", "review"], ["list"] = ["since", "review"], ["clear_finished"] = ["review"], ["drop_links"] = ["sessions", "review"], ["cancel_captcha"] = ["captcha", "review"],
        ["allow_domain"] = ["domain", "review"], ["settings"] = ["set", "reset", "do", "secrets", "programs", "review"],
    };
    /// These came with full requests and are never anything else.
    static readonly string[] AlwaysFull = ["change", "details", "list", "clear_finished", "drop_links", "cancel_captcha", "allow_domain", "settings"];
    /// What a full request may hold beside these (docs/DOWNLOADS-PARITY.md, Contract 1).
    static readonly Dictionary<string, string[]> FullMembers = new()
    {
        ["find"] = ["text", "file", "wait", "session", "from", "fresh", "forget", "torbox", "again", "review"], ["pause"] = ["downloads", "all"], ["resume"] = ["downloads", "all"], ["cancel"] = ["downloads", "all", "delete_files"],
        ["change"] = ["downloads", "all", "take", "options", "queue", "start", "priority"],
        ["submit"] = ["text", "file", "session", "take", "keep", "torrents", "password", "start", "subfolders", "options", "torbox", "choose_files", "torrent_select"],
    };
    /// What answers each request: the only way in, so PROG-26 compares this with the page and with Members.
    static readonly Dictionary<string, Func<DownloadProgramsCommand, Request, AllowedProgram, Task<JsonObject>>> Handlers = new()
    {
        ["capabilities"] = (c, ask, allowed) => c.CapabilitiesAsync(ask, allowed),
        ["find"] = (c, ask, allowed) => ask.Full ? c.FullFindAsync(ask, allowed) : c.FindAsync(ask, allowed),
        ["submit"] = (c, ask, allowed) => ask.Full ? c.FullSubmitAsync(ask, allowed) : c.SubmitAsync(ask, allowed),
        ["status"] = (c, ask, allowed) => c.StatusAsync(ask, allowed),
        ["pause"] = AnyChangeAsync, ["resume"] = AnyChangeAsync, ["cancel"] = AnyChangeAsync, ["change"] = AnyChangeAsync,
        ["details"] = (c, ask, allowed) => ask.OnList ? c.OnListAsync(ask, allowed) : c.DetailsAsync(ask, allowed),
        ["list"] = (c, ask, allowed) => c.ListAsync(ask, allowed),
        ["clear_finished"] = (c, ask, allowed) => c.ClearFinishedAsync(ask, allowed),
        ["drop_links"] = (c, ask, allowed) => c.DropLinksAsync(ask, allowed),
        ["cancel_captcha"] = (c, ask, allowed) => c.CancelCaptchaAsync(ask, allowed),
        ["allow_domain"] = (c, ask, _) => c.AllowDomainAsync(ask),
        ["settings"] = (c, ask, allowed) => c.SettingsAsync(ask, allowed),
    };
    readonly AllowedPrograms programs = new(client);

    static Task<JsonObject> AnyChangeAsync(DownloadProgramsCommand c, Request ask, AllowedProgram allowed) =>
        ask.OnList ? c.OnListAsync(ask, allowed) : ask.Full ? c.FullChangeAsync(ask, allowed) : c.ChangeAsync(ask, allowed);

    sealed class BadRequestException(string message) : Exception(message);
    /// An answer that is not "ok".
    sealed class Refusal(int exit, string state, string reason, string message, JsonNode links = null) : Exception(message)
    {
        internal int Exit => exit;
        internal string Reason => reason;
        internal bool Gives => program != null;
        JsonObject program;
        internal JsonObject Answer => new JsonObject { ["protocol"] = 1, ["state"] = state }.Also("reason", reason).Also("message", Message).Also("links", links).Also("program", program);
        /// The key of a program that was allowed although nothing was added.
        internal Refusal Give(JsonObject given) { program = given; return this; }
        internal Refusal As(string other) => new Refusal(exit, state, other, Message, links).Give(program);
    }

    internal static bool Handles(string[] args) => args.Length == 1 && args[0] == "--downloads";

    internal static int Run()
    {
        Settings.Load();
#if DEBUG
        McpReview.UseVerification();
#endif
        try
        {
            using var output = CommandLine.Open(-11, "CONOUT$");
            var (exit, answer) = new DownloadProgramsCommand(DownloadsClient.Shared, Parent()).AnswerAsync(ReadRequest(Console.OpenStandardInput())).GetAwaiter().GetResult();
            output.WriteLine(answer);
            // A session that ends at its site; the program has its answer already.
            DownloadSignIns.Ending.Wait(TimeSpan.FromSeconds(20));
            return exit;
        }
        finally { McpReview.Shutdown(); }
    }

    static byte[] ReadRequest(Stream input)
    {
        using var all = new MemoryStream();
        var part = new byte[64 * 1024];
        for (int n; all.Length <= MaxBytes && (n = input.Read(part)) > 0;) all.Write(part, 0, n);
        return all.ToArray();
    }

    internal async Task<(int Exit, string Answer)> AnswerAsync(byte[] request)
    {
        Request ask = null;
        try
        {
            if (request.Length > MaxBytes) throw new BadRequestException("The request is larger than 1 MB.");
            var bytes = request.AsMemory(request.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0);
            try { using var doc = JsonDocument.Parse(bytes); ask = Request.Read(doc.RootElement); }
            catch (JsonException ex) { throw new BadRequestException(ex.Message); }
            if (!client.Enabled && ask.Kind != "settings") throw new Refusal(Unavailable, "unavailable", null, "Downloads is off in Pathweft (Settings, Downloads).");
            var allowed = programs.ByKey(ask.ProgramKey);
            if (ask.ProgramKey != null && allowed == null && ask.Kind != "capabilities")
                throw new Refusal(Refused, "refused", "not_allowed", "This program is not, or no longer, on Pathweft's list of allowed programs. Without its key it can ask again.");
            if (!Handlers.TryGetValue(ask.Kind, out var handle)) throw new BadRequestException("Nothing answers this request: " + ask.Kind + ".");
            var answer = await handle(this, ask, allowed);
            return (Ok, Leaving(new JsonObject { ["protocol"] = 1, ["state"] = "ok" }.AddAll(answer)));
        }
        catch (Refusal no) { return (no.Exit, Leaving(no.Answer)); }
        catch (BadRequestException ex) { return Not(BadRequest, "bad_request", ex.Message); }
        catch (JsonException) when (ask is { Full: true } && ask.Kind != "submit") { return Not(Uncertain, "uncertain", "The answer of the downloads service was not understood; the outcome is unknown. Look at the list before you ask again."); }
        catch (JsonException) { return Not(Uncertain, "uncertain", "The answer of the downloads service was not understood. Send the same request again with the same key; nothing is added twice."); }
        // Only a submission has a key that makes it safe to repeat; for the others the message itself says what is known (#645).
        catch (DownloadUncertainOutcomeException ex) when (ask is { Full: true } && ask.Kind != "submit") { return Not(Uncertain, "uncertain", ex.Message + " Look at the list before you ask again."); }
        catch (DownloadUncertainOutcomeException) { return Not(Uncertain, "uncertain", "The answer of the downloads service was lost. Send the same request again with the same key; nothing is added twice."); }
        catch (IOException ex) { return Not(Unavailable, "unavailable", ex.Message); }
        catch (InvalidOperationException ex) { return Not(Unavailable, "unavailable", ex.Message); }

        (int, string) Not(int exit, string state, string message) => (exit, Leaving(new Refusal(exit, state, null, message).Answer));
        // Contract 8 for every full answer; the older ones stay as they were.
        string Leaving(JsonObject told) => (ask?.Full == true ? Safe(told) : told).ToJsonString();
    }

    async Task<JsonObject> CapabilitiesAsync(Request ask, AllowedProgram allowed)
    {
        var hosts = await client.HostsAsync();
        if (ask.Full) return FullCapabilities(hosts, allowed);
        return new JsonObject
        {
            ["version"] = typeof(DownloadProgramsCommand).Assembly.GetName().Version?.ToString(3), ["allowed"] = allowed != null,
            ["folders"] = Array(allowed?.Folders ?? []), ["max_files"] = MaxLinks, ["mirrors"] = true, ["schemes"] = Array(Schemes), ["can"] = Array(Can),
            ["hosts"] = new JsonArray([.. hosts.Where(h => string.IsNullOrEmpty(h.Problem)).Select(h => new JsonObject { ["name"] = h.Name, ["sites"] = h.Sites })]),
        };
    }

    async Task<JsonObject> FindAsync(Request ask, AllowedProgram allowed)
    {
        var (id, found) = await DownloadAdds.LookAsync(client, ask.Links, null, ask.Password, torbox: FetchTorBoxSites(null, allowed), lookup: UseTorBox(null, allowed));
        await client.ForgetResolveAsync(id);
        var files = found.Links.Where(l => !l.Mirror).ToArray();
        // MEGA-R4: no list was longer before.
        string more = files.Length > MaxFullLinks ? $"These are the first {MaxFullLinks} of {files.Length:N0} files; a full request (\"full\": true) reads the rest." : null;
        return new JsonObject
        {
            ["files"] = new JsonArray([.. files.Take(MaxFullLinks).Select(l => new JsonObject
            {
                ["url"] = l.Url, ["name"] = l.Name, ["folder"] = l.Folder.Length > 0 ? l.Folder : null, ["size"] = l.Size, ["found"] = l.State, ["host"] = l.Host, ["detail"] = l.Detail, ["retry_at"] = l.RetryAt,
            }.Also("chosen", l.Chosen ? null : false))]),
            ["note"] = more == null ? found.Note : string.Join(" ", new[] { found.Note, more }.OfType<string>()),
        };
    }

    async Task<JsonObject> SubmitAsync(Request ask, AllowedProgram allowed)
    {
        string print = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", ask.Links) + "\n\n" + ask.Folder.ToLowerInvariant())));
        var order = new ProgramOrder(allowed?.Id ?? "", allowed?.Name ?? ask.Program, ask.Key, print, ask.Folder);
        // PROG-03: a repeated request asks no site and no owner.
        if (await KnownAsync(order) is { } before) return ask.DryRun ? Dry(false, "This was submitted before; the same request answers with it.") : Told(before, repeated: true);
        string why = Why(allowed);
        if (ask.DryRun) return Dry(why != null, why ?? "Nothing would be asked.");

        // The review's place is taken before the sites are asked, so a second request learns at once that one is open.
        var open = why == null ? null : OnlyReview(ask, order.Name + "\n" + order.Key, why);
        string id = null;
        try
        {
            for (int again = 0; ; again++)
            {
                if (allowed != null && again > 0) allowed = Still(ask);
                bool torBox = UseTorBox(null, allowed, unlistedToo: true);
                (id, var found) = await DownloadAdds.LookAsync(client, ask.Links, null, torbox: FetchTorBoxSites(null, allowed), lookup: allowed?.Rights.TorBox == true);
                var files = Files(ask, found);
                bool Foreign(ResolvedLink l) => !DownloadsAgent.IsDirectScheme(l.Url) || l.Host == null || (!torBox && McpTools.OnlyTorBox(l));
                var foreign = files.Where(Foreign).ToArray();
                if (foreign.Length > 0) throw new Refusal(Refused, "refused", "not_supported", "Nothing was added: Pathweft itself cannot download these links.", Links(foreign));
                // The mirrors go along; they are no files of the submission (DL-35).
                int[] numbers = [.. found.Links.Where(l => files.Contains(l) || l.Mirror && l.Ticked && !l.NoFile && !Foreign(l)).Select(l => l.Id)];
                // PROG-09: the owner may have changed the list while the sites were asked.
                if (allowed != null) { why = Why(allowed = Still(ask)); torBox = UseTorBox(null, allowed, unlistedToo: true); }
                int[] torboxFiles = torBox ? [.. files.Select((l, i) => (l, i)).Where(x => x.l.TorBox != "no").Select(x => x.i)] : [];
                if (why == null) return Told(Taken(await client.ProgramAddAsync(order, id, numbers, torBox)));
                open ??= OnlyReview(ask, order.Name + "\n" + order.Key, why);
                try { return await ReviewSubmitAsync(ask, allowed, order, id, numbers, files, found, why, torBox, torboxFiles); }
                catch (Refusal no) when (no.Reason == "route_changed")
                {
                    if (no.Gives || again >= 3) throw no.As("not_added");
                    _ = client.ForgetResolveAsync(id);
                    id = null;
                }
            }
        }
        finally
        {
            open?.Dispose();
            if (id != null) _ = client.ForgetResolveAsync(id);
        }

        string Why(AllowedProgram a) => a == null ? "This program is not on the list of allowed programs." : !a.Covers(ask.Folder) ? "This folder is outside the folders the program may use." : null;
        static JsonObject Dry(bool review, string message) => new() { ["dry_run"] = true, ["review"] = review, ["message"] = message };
    }

    /// The program as the list has it now.
    AllowedProgram Still(Request ask) => programs.ByKey(ask.ProgramKey) ?? throw new Refusal(Refused, "refused", "not_allowed", "The program was removed from Pathweft's list of allowed programs meanwhile; nothing was added.");

    async Task<ProgramAnswer> KnownAsync(ProgramOrder order)
    {
        var known = await client.ProgramFindAsync(order);
        return known.Refused != null ? throw new Refusal(Refused, "refused", known.Refused, known.Message) : known.Submission == null ? null : known;
    }

    /// PROG-04: what will be added, or why nothing is.
    static ResolvedLink[] Files(Request ask, ResolvedList found)
    {
        var gone = found.Links.Where(Missing).ToArray();
        var files = found.Links.Where(l => l.Ticked && !l.Mirror && !l.NoFile).ToArray();
        if (Instead(found) && (!ask.Partial || files.Length == 0)) throw NotThere(found);
        if (gone.Length > 0 && (!ask.Partial || files.Length == 0))
            throw new Refusal(Refused, "refused", "links_gone", gone.All(l => l.ListFrom != null) ? "Nothing was added: the site gives the list of files only later; retry_at says when." : $"Nothing was added: {gone.Length} of {found.Links.Length} {(found.Links.Length == 1 ? "link" : "links")} {(gone.All(l => l.State == "offline") ? gone.Length == 1 ? "is gone" : "are gone" : gone.Length == 1 ? "leads to no file" : "lead to no file")}.", Links(gone));
        if (files.Length == 0) throw new Refusal(Refused, "refused", "nothing_found", "Nothing was added: " + (found.Note ?? "these links lead to no file."));
        if (files.Length > MaxLinks) throw new Refusal(Refused, "refused", "too_many", $"These links lead to {files.Length} files; {MaxLinks} is the most for one submission.");
        return files;
    }

    /// Gone, or an address with no file behind it: a page, an error, a site that does not answer.
    static bool Missing(ResolvedLink l) => l.State == "offline" || l.NoFile;

    /// MEGA-R6: a linked place in a shared folder is gone, and the list has the whole folder instead, of which nothing is taken without a choice.
    static bool Instead(ResolvedList found) => found.Links.Any(l => !l.Chosen);
    static Refusal NotThere(ResolvedList found) => new(Refused, "refused", "links_gone", "Nothing was added: " + (found.Note ?? "a linked place in a shared folder is gone."), Links(found.Links.Where(Missing)));

    async Task<JsonObject> ReviewSubmitAsync(Request ask, AllowedProgram allowed, ProgramOrder order, string id, int[] numbers, ResolvedLink[] files, ResolvedList found, string why, bool torBox, int[] torboxFiles)
    {
        long size = files.Sum(l => l.Size ?? 0);
        var rows = new List<string> { FolderRow(ask.Folder) };
        if (torBox)
            foreach (var l in files.Where(l => l.TorBox != "no")) rows.Add($"Through TorBox, with your account: {l.ShownName}");
        if (size > 0) rows.Add("Together: " + MainWindow.Fmt(size) + (files.Any(l => l.Size == null) ? " and files of unknown size" : ""));
        rows.AddRange(files.Select(l => (l.Size is { } s ? MainWindow.Fmt(s) + "  " : "") + l.ShownName + "  (" + l.Url + ")"));
        var mirrors = found.Links.Where(l => l.Mirror && numbers.Contains(l.Id)).ToArray();
        if (mirrors.Length > 0) rows.Add($"Mirrors, used when one of these gives no file: {mirrors.Length} at {string.Join(", ", mirrors.Select(l => l.Host).Distinct())}");
        int gone = found.Links.Count(Missing);
        if (gone > 0) rows.Add($"Left out: {gone} that {(gone == 1 ? "leads" : "lead")} to no file");
        if (Instead(found)) rows.Add("Left out: " + found.Note);
        return await ReviewAddAsync(ask, allowed, order, ask.Folder, rows, files.Length, why, (o, cancel) => client.ProgramAddAsync(o, id, numbers, torBox, cancel, torboxFiles));
    }

    static string FolderRow(string folder)
    {
        // A junction in the path: say where the files really go.
        string there = DownloadsAgent.ResolveRealDirectory(folder) is { } real ? Path.TrimEndingDirectorySeparator(Plain(real)) : folder;
        return "Folder: " + folder + (string.Equals(there, folder, StringComparison.OrdinalIgnoreCase) ? "" : " (it leads to " + there + ")");
    }

    /// The review of a submission. Apply adds it, and allows the program when the owner said so.
    async Task<JsonObject> ReviewAddAsync(Request ask, AllowedProgram allowed, ProgramOrder order, string folder, List<string> rows, int count, string why, Func<ProgramOrder, CancellationToken, Task<ProgramAnswer>> add)
    {
        // Another request with this key may have been answered while this one looked at the links.
        if (await KnownAsync(order) is { } before) return Told(before, repeated: true);

        var folders = folder == null ? [] : AllowedPrograms.Around(folder);
        // PROG-09: no agent tool changes the list of allowed programs.
        var allow = folders.Length == 0 || agent ? null : new DownloadChangeWindow.Permission($"Allow {order.Name} to download without asking", folders, AllowedPrograms.Lasting(folders), ask.Full ? allowed?.Rights ?? default(ProgramRights) : null);

        ProgramAnswer taken = null; string newKey = null; Exception failed = null;
        await ReviewAsync(ask, count == 1 ? $"{order.Name}: add download?" : $"{order.Name}: add {count} downloads?", rows, why, allow, async cancel =>
        {
            try
            {
                if (allowed != null)
                {
                    var current = Still(ask);
                    // #874: if torbox was omitted and the program's TorBox right changed while the review was open,
                    // replan before granting or adding.
                    if (ask.TorBox == null && UseTorBox(null, current, unlistedToo: true) != UseTorBox(null, allowed, unlistedToo: true))
                        throw new Refusal(Refused, "refused", "route_changed", "The TorBox right for this program has changed meanwhile; nothing was added.");
                }
                if (allow?.Given == true)
                {
                    var (program, key) = programs.Allow(allowed, order.Name, caller.Path, allow.Folder, allow.Rights);
                    (order, newKey) = (order with { Program = program.Id, Name = program.Name }, key);
                }
                taken = await add(order, cancel);
                if (taken.Refused != null) return new("Not applied", taken.Message, null);
                int bad = taken.Submission["files"]!.AsArray().Count(f => (string)f["state"] is "failed" or "uncertain");
                return bad == 0 ? new("Confirmed", count == 1 ? "Added 1 download." : $"Added {count} downloads.", null) : new("Partly applied", $"{bad} of {count} could not be added; the list of downloads has the rest.", null);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or Refusal) { failed = ex; return new(ex is DownloadUncertainOutcomeException ? "Unknown" : "Not applied", ex.Message, null); }
        });
        var given = newKey == null ? null : new JsonObject { ["name"] = order.Name, ["key"] = newKey };
        // The key is shown once, so it goes with whatever became of the files.
        if (failed is Refusal removed) throw removed;
        if (failed != null) throw new Refusal(failed is DownloadUncertainOutcomeException ? Uncertain : Refused, failed is DownloadUncertainOutcomeException ? "uncertain" : "refused", failed is DownloadUncertainOutcomeException ? null : "not_added", failed.Message).Give(given);
        if (taken.Refused != null) throw new Refusal(Refused, "refused", taken.Refused, taken.Message).Give(given);
        return Told(taken).Also("program", given);
    }

    /// Windows gives a folder's real path as \\?\D:\… or \\?\UNC\server\….
    static string Plain(string real) => real.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + real[8..] : real.StartsWith(@"\\?\", StringComparison.Ordinal) ? real[4..] : real;

    async Task<JsonObject> StatusAsync(Request ask, AllowedProgram allowed)
    {
        var a = Taken(await client.ProgramStatusAsync(ask.Submission, allowed?.Id, ask.Key));
        Own(a, allowed);
        return ask.Full ? await WithRowsAsync(Told(a)) : Told(AsBefore(a));
    }

    async Task<JsonObject> ChangeAsync(Request ask, AllowedProgram allowed)
    {
        var a = Taken(await client.ProgramStatusAsync(ask.Submission));
        Own(a, allowed);
        var beyond = await BeyondAsync(ask, a);
        return a.Program.Length > 0 && (allowed.Rights.All || beyond.Count == 0) ? await NowAsync() : await AskedOfAsync(ask, allowed, a, beyond, NowAsync);

        async Task<JsonObject> NowAsync() => Told(AsBefore(Taken(await client.ProgramChangeAsync(ask.Submission, ask.Kind, ask.Files))));
    }

    /// Contract 1: a request of 1.1.290 gets its states and members, also about a submission that was made with more.
    static ProgramAnswer AsBefore(ProgramAnswer a)
    {
        if (a.Submission == null) return a;
        var s = a.Submission.DeepClone().AsObject();
        if ((string)s["state"] == "choose_files") s["state"] = "paused";
        foreach (var f in s["files"]!.AsArray().Select(f => f.AsObject()))
        {
            if ((string)f["state"] == "choose_files")
            {
                f["state"] = "paused";
                f["note"] = (string)f["choice_actor"] == "requesting_program"
                    ? ((string)f["note"] ?? DownloadsClient.ProgramChoiceHelp) + ". Ask with \"full\": true."
                    : "Its files are still to be chosen; ask with \"full\": true.";
            }
            foreach (string more in new[] { "source", "file", "list_file", "torbox", "download", "torrent_path", "priority", "choice_actor" }) f.Remove(more);
        }
        return a with { Submission = s };
    }

    /// PROG-08: shows the review; closed or unanswered it ends the request.
    async Task ReviewAsync(Request ask, string heading, List<string> rows, string why, DownloadChangeWindow.Permission allow, Func<CancellationToken, Task<DownloadChangeWindow.Outcome>> apply)
    {
        rows.Insert(0, agent ? "Asked through Pathweft's tools for agents (MCP)" : caller.Path == null ? "Started by a program that could not be read" : $"Started by {caller.Name} ({caller.Path})");
        rows.Insert(1, "Why Pathweft asks: " + why);
        var (outcome, timedOut) = await McpReview.Show(token => DownloadChangeWindow.Ask("Downloads for a program — Pathweft", heading, [.. rows], apply, token, "Asked by a program that calls itself " + ask.Program, allow), stop);
        if (outcome == null) throw new Refusal(Refused, "declined", null, timedOut ? "No answer within 10 minutes; nothing was changed." : "The owner closed the review; nothing was changed.");
    }

    /// One review at a time for a key. The name's existence is the sign, so nothing is held by a thread.
    IDisposable OnlyReview(Request ask, string what, string why)
    {
        if (!ask.MayReview) throw new Refusal(Refused, "needs_owner", null, why);
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(client.ProfileDir.ToLowerInvariant() + "\n" + what)))[..24];
        var open = new Mutex(false, @"Local\Pathweft.ProgramReview." + name, out bool first);
        if (first) return open;
        open.Dispose();
        throw new Refusal(Refused, "needs_owner", null, "A review for this is open already.");
    }

    /// PROG-07: a program's submission answers only to its key.
    static void Own(ProgramAnswer a, AllowedProgram allowed)
    {
        if (a.Program.Length > 0 && a.Program != allowed?.Id) throw new Refusal(Refused, "refused", "not_allowed", "This submission belongs to another program.");
    }

    static ProgramAnswer Taken(ProgramAnswer a) => a.Refused == null ? a : throw new Refusal(Refused, "refused", a.Refused, a.Message);

    static JsonObject Told(ProgramAnswer a, bool? repeated = null)
    {
        var s = a.Submission.DeepClone().AsObject();
        s.Remove("program"); s.Remove("name");
        if ((string)s["folder"] == "") s["folder"] = null;
        var o = new JsonObject { ["repeated"] = repeated ?? a.Repeated, ["submission"] = s };
        if (a.Errors is JsonArray errors) { o.Remove("repeated"); o["errors"] = errors.DeepClone(); }
        if (!string.IsNullOrEmpty(a.AccountTrouble)) o["account_trouble"] = PerformancePanel.AccountAttentionText(a.AccountTrouble);
        return o;
    }

    static JsonArray Array(IEnumerable<string> texts) => new([.. texts.Select(t => (JsonNode)t)]);
    static JsonArray Links(IEnumerable<ResolvedLink> links) => new([.. links.Select(l => new JsonObject { ["url"] = l.Url, ["name"] = l.Name, ["detail"] = l.Detail, ["retry_at"] = l.RetryAt })]);

    /// The program that started this command: its file, unless its number was given to another one since.
    static (string Name, string Path) Parent()
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            var info = new IntPtr[6];
            if (NtQueryInformationProcess(me.Handle, 0, info, IntPtr.Size * 6, out _) != 0) return default;
            using var parent = Process.GetProcessById((int)info[5]);
            if (parent.StartTime > me.StartTime) return default;
            return ActivityRecorder.FullPath(parent.Id) is { } path ? (Path.GetFileName(path), path) : (parent.ProcessName, null);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return default; }
    }

    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr process, int kind, IntPtr[] info, int length, out int needed);

    /// PROG-01: a request with every member known and of the right kind.
    sealed partial class Request
    {
        internal string Kind, Program, ProgramKey, Key, Folder, Password, Submission, Typed, File, Session;
        internal ProgramTake[] Take;
        internal ProgramPlan Plan;
        internal string[] Links = [];
        internal int[] Files = [];
        internal bool Partial, DryRun, MayReview = true, Full, Wait = true, Forget, Keep, Fresh;
        /// Explicit torbox flag from a full request; null when omitted.
        internal bool? TorBox;
        /// Of the list, where the answer to find begins (MEGA-R4).
        internal int From;

        internal static Request Read(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object) throw new BadRequestException("The request must be a JSON object.");
            if (!e.TryGetProperty("protocol", out var p) || p.ValueKind != JsonValueKind.Number || !p.TryGetInt32(out int version) || version != 1) throw new BadRequestException("protocol must be 1.");
            var r = new Request { Kind = Text(e, "request", 40) };
            if (r.Kind == null || !Members.TryGetValue(r.Kind, out var known)) throw new BadRequestException("request must be one of: " + string.Join(", ", Members.Keys) + ".");
            r.Full = Flag(e, "full") || AlwaysFull.Contains(r.Kind);
            Only(e, ["protocol", "request", "program", "full", .. known, .. r.Full ? FullMembers.GetValueOrDefault(r.Kind, []) : []], "");
            if (e.TryGetProperty("program", out var who))
            {
                if (who.ValueKind != JsonValueKind.Object) throw new BadRequestException("program must be an object.");
                Only(who, ["name", "key"], "program.");
                (r.Program, r.ProgramKey) = (Text(who, "name", 60)?.Trim(), Text(who, "key", 200));
                if (r.Program != null && (r.Program.Length == 0 || r.Program.Any(char.IsControl))) throw new BadRequestException("program.name must be a name.");
            }
            (r.Key, r.Password, r.Submission) = (Text(e, "key", 200), Text(e, "password", 256), Text(e, "submission", 100));
            (r.Partial, r.DryRun) = (Flag(e, "partial"), Flag(e, "dry_run"));
            r.MayReview = Text(e, "review", 10) switch { null or "ask" => true, "never" => false, _ => throw new BadRequestException("review must be ask or never.") };
            r.Files = [.. Items(e, "files", r.Full ? int.MaxValue : MaxLinks, JsonValueKind.Number).Select(n => n.TryGetInt32(out int i) && i > 0 ? i : throw new BadRequestException("files must be numbers from 1."))];
            r.Links = [.. Items(e, "links", r.Full ? MaxFullLinks : MaxLinks, JsonValueKind.String).Select(l => Link(l.GetString(), r.Full))];
            if (r.Full) r.ReadFull(e);
            r.Need(e);
            return r;
        }

        void Need(JsonElement e)
        {
            if (!Full && Kind is ("find" or "submit") && Links.Length == 0) throw new BadRequestException("links is missing.");
            if (Program == null && (Kind == "settings" ? Changes || Programs : Again != null || Kind is not ("capabilities" or "find" or "status"))) throw new BadRequestException("program.name is missing.");
            if (Kind is "pause" or "resume" or "cancel" or "change" or "details" && string.IsNullOrEmpty(Submission) != OnList) throw new BadRequestException(Full ? "Give one of submission, downloads and all." : "submission is missing.");
            if (Kind == "status" && string.IsNullOrEmpty(Submission) == string.IsNullOrEmpty(Key)) throw new BadRequestException("Give submission or key.");
            if (Kind == "status" && Key != null && ProgramKey == null) throw new BadRequestException("Only a program with a key can ask by its own key; give submission.");
            if (e.TryGetProperty("files", out _) && Files.Length == 0) throw new BadRequestException("files is empty; leave it out for all files.");
            if (Kind != "submit") return;
            if (string.IsNullOrWhiteSpace(Key)) throw new BadRequestException("key is missing.");
            string given = Text(e, "folder", 32767);
            if (given == null && Full) return; // PROG-16: the settings decide
            if (given == null || !Path.IsPathFullyQualified(given) || DownloadsClient.FullOrNull(given) is not { } full || full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal))
                throw new BadRequestException("folder must be a full path.");
            Folder = Path.TrimEndingDirectorySeparator(full);
        }

        static string Link(string link, bool full)
        {
            link = link.Trim();
            if (link.Length > 8192 || link.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) || !Uri.TryCreate(link, UriKind.Absolute, out var uri)) throw new BadRequestException("links must be web addresses.");
            return Schemes.Contains(uri.Scheme) || full && uri.Scheme is ("sftp" or "magnet") ? link : throw new Refusal(Refused, "refused", "not_supported", full ? "Only http, https, ftp, sftp and magnet links are taken." : "Only http, https and ftp links are taken.");
        }

        static void Only(JsonElement e, string[] known, string where)
        {
            if (e.EnumerateObject().Select(m => m.Name).FirstOrDefault(n => !known.Contains(n)) is { } unknown) throw new BadRequestException("Unknown member: " + where + unknown);
        }
        static string Text(JsonElement e, string name, int max)
        {
            if (!e.TryGetProperty(name, out var v)) return null;
            return v.ValueKind == JsonValueKind.String && v.GetString() is { } s && s.Length <= max ? s : throw new BadRequestException($"{name} must be a text of at most {max} characters.");
        }
        static bool Flag(JsonElement e, string name) => OptFlag(e, name) == true;
        static bool? OptFlag(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? (v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw new BadRequestException(name + " must be true or false.")) : null;
        static JsonElement[] Items(JsonElement e, string name, int max, JsonValueKind kind)
        {
            if (!e.TryGetProperty(name, out var v)) return [];
            if (v.ValueKind != JsonValueKind.Array || v.EnumerateArray().Any(i => i.ValueKind != kind)) throw new BadRequestException($"{name} must be a list.");
            return v.GetArrayLength() <= max ? [.. v.EnumerateArray()] : throw new Refusal(Refused, "refused", "too_many", $"{name}: at most {max}.");
        }
    }
}

internal static class AnswerParts
{
    internal static JsonObject Also(this JsonObject o, string name, JsonNode value) { if (value != null) o[name] = value; return o; }
    internal static JsonObject AddAll(this JsonObject o, JsonObject more)
    {
        foreach (var (name, value) in more.ToArray()) { more.Remove(name); o[name] = value; }
        return o;
    }
}
