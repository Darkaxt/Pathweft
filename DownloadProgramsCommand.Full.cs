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
    const int MaxFullLinks = 500, MaxShownFiles = 100, MaxNamed = 10;
    /// What is new since 1.1.290; an old program reads it in the answer to capabilities.
    static readonly string[] Can = ["full", "sessions", "take", "text", "torrent_files", "metalink_files", "options", "start", "subfolders", "magnets", "default_folder", "torbox", "torbox_auto", "choose_files", "torrent_choice", "change", "delete_files", "sign_in", "details", "list", "downloads", "again", "clear_finished", "browser_links", "captchas", "allow_domain", "settings", "from", "keep", "fresh", "torrent_paths", "torrent_select", "magnet_files", "file_ids", "file_priority"];
    static readonly string[] FileTypes = [".torrent", ".metalink", ".meta4", ".dlc", ".ccf", ".rsdf"];
    static readonly string[] OptionNames = ["name", "connections", "download_limit_kb", "upload_limit_kb", "referer", "user_agent", "cookies", "headers", "checksum", "seed_ratio", "seed_minutes", "max_peers", "piece_order", "sign_in"];
    /// Given once, with submit.
    static readonly string[] OnceOptions = ["name", "checksum", "sign_in"];
    static readonly string[] Starts = ["now", "next", "paused"], TorrentWays = ["save", "start"];
    const string UploadWhy = "A torrent sends to others while it runs, and this program may not do that without asking.", TorBoxWhy = "It wants to use your TorBox account, and this program may not do that without asking.";

    static JsonObject FullCapabilities(IEnumerable<DownloadHost> hosts, AllowedProgram allowed) => new()
    {
        ["version"] = typeof(DownloadProgramsCommand).Assembly.GetName().Version?.ToString(3), ["allowed"] = allowed != null, ["folders"] = Array(allowed?.Folders ?? []),
        ["rights"] = new JsonObject { ["torbox"] = allowed?.Rights.TorBox == true, ["upload"] = allowed?.Rights.Upload == true, ["all"] = allowed?.Rights.All == true },
        ["max_links"] = MaxFullLinks, ["mirrors"] = true, ["schemes"] = Array([.. Schemes, "sftp", "magnet"]), ["files"] = Array(FileTypes), ["can"] = Array(Can),
        ["hosts"] = new JsonArray([.. hosts.Select(h => new JsonObject { ["name"] = h.Name, ["sites"] = h.Sites, ["version"] = h.Version, ["origin"] = h.Origin, ["problem"] = string.IsNullOrEmpty(h.Problem) ? null : h.Problem })]),
    };

    /// TBX-1..3, TBX-7: omitted torbox uses TorBox when the program has the right, or on submit when unlisted (reviewed anyway).
    static bool UseTorBox(bool? asked, AllowedProgram allowed, bool unlistedToo = false) =>
        asked ?? (allowed == null ? unlistedToo : allowed.Rights.TorBox);

    /// #860, #861, TBX-3: fetch TorBox's site list only when the program has the right, is unlisted, or explicitly asked torbox: true.
    static bool FetchTorBoxSites(bool? asked, AllowedProgram allowed) =>
        asked == true || (asked == null && (allowed == null || allowed.Rights.TorBox));

    // --- find (PROG-13, PROG-14) ---

    async Task<JsonObject> FullFindAsync(Request ask, AllowedProgram allowed)
    {
        if (ask.Forget)
        {
            var (ended, waits) = await client.EndListAsync(ask.Session, allowed?.Name ?? ask.Program);
            if (!waits) return new JsonObject { ["session"] = ask.Session, ["forgotten"] = ended };
            // Contract 9: a web page has sent it, and to forget it is to drop it.
            if (ask.Program == null) throw new BadRequestException("program.name is missing: a web page has sent these links, and they wait for an answer.");
            ask.Sessions = [ask.Session];
            var told = await DropLinksAsync(ask, allowed);
            return told.Also("session", ask.Session).Also("forgotten", ((JsonArray)told["dropped"]).Count > 0);
        }
        if (ask.Again != null) return await AgainAsync(ask, allowed);
        if (ask.TorBox == true && allowed?.Rights.TorBox != true)
        {
            using var open = OnlyReview(ask, "find\n" + ask.Program, TorBoxWhy);
            await ReviewAsync(ask, $"{ask.Program}: ask your TorBox account what it has of these?", [.. GivenRows(ask)], TorBoxWhy, null, _ => Task.FromResult(new DownloadChangeWindow.Outcome("Confirmed", "The account is asked this once.", null)));
        }
        string id = ask.Session ?? await LookAsync(ask, FetchTorBoxSites(ask.TorBox, allowed), UseTorBox(ask.TorBox, allowed));
        return await FoundAsync(ask, id);
    }

    async Task<JsonObject> FoundAsync(Request ask, string id)
    {
        var found = await KeptAsync(id, ask.Wait);
        return new JsonObject { ["session"] = id, ["done"] = found.Done, ["checked"] = found.Checked, ["total"] = found.Total, ["note"] = found.Note }.AddAll(Shown(found, ask.From));
    }

    Task<string> LookAsync(Request ask, bool sites, bool lookup) => client.ResolveAsync(Given(ask), ask.File == null ? [] : [Readable(ask.File)], ask.Password, torbox: sites, fresh: ask.Fresh, lookup: lookup);

    /// What was given, without the keys in it.
    static IEnumerable<string> GivenRows(Request ask)
    {
        if (ask.File != null) return ["From the file " + ask.File];
        var given = ask.Links.Length > 0 ? ask.Links : [.. ask.Typed.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Where(t => t.Contains(':'))];
        var rows = given.Take(MaxNamed).Select(l => l.Split('#')[0]);
        return given.Length > MaxNamed ? rows.Append($"and {given.Length - MaxNamed} more") : rows;
    }

    static string Given(Request ask) => ask.Typed ?? string.Join("\n", ask.Links);

    static string Readable(string file) => System.IO.File.Exists(file) ? file : throw new Refusal(Refused, "refused", "nothing_found", "The file is not there.");

    /// The list of a session, which ends half an hour after it was made or once its links were added.
    async Task<ResolvedList> KeptAsync(string session, bool wait)
    {
        try { return wait ? await client.ResolvedAsync(session) : await client.ResolveStatusAsync(session); }
        catch (InvalidOperationException) { throw new Refusal(Refused, "refused", "session_expired", "This list of links is no longer kept; look at the links again."); }
    }

    /// At most MaxFullLinks of the list, from this one on; `chosen` is about all of it.
    static JsonObject Shown(ResolvedList found, int from)
    {
        // As the box ticks them at first: all that is there, a file with mirrors counted once.
        var chosen = ResolvedLink.FilesOf(found.Links.Where(l => l.Ticked));
        int next = Math.Min(from, found.Links.Length) + MaxFullLinks;
        return new JsonObject
        {
            ["links"] = new JsonArray([.. found.Links.Skip(from).Take(MaxFullLinks).Select(l => new JsonObject
            {
                ["source"] = l.Source, ["package"] = l.Package, ["folder"] = l.Folder.Length > 0 ? l.Folder : null, ["name"] = l.Name, ["url"] = l.Url, ["kind"] = l.Kind, ["host"] = l.Host, ["size"] = l.Size,
                ["found"] = l.State, ["detail"] = l.Detail, ["retry_at"] = l.RetryAt, ["can_take"] = l.Wanted && !l.Taken, ["chosen"] = l.Ticked, ["taken"] = l.Taken, ["mirror"] = l.Mirror, ["torbox"] = l.TorBox != "no",
                // Whether it has it ready: only an answer of the account can say, and of a site's link not even that.
                ["torbox_ready"] = l.Ready,
                ["files"] = l.Files == null ? null : new JsonArray([.. l.Files.Select(f => new JsonObject { ["number"] = f.Index, ["path"] = f.Path, ["size"] = f.Size })]),
            })]),
            ["links_total"] = found.Links.Length, ["next_from"] = next < found.Links.Length ? next : null,
            ["chosen"] = new JsonObject { ["count"] = chosen.Length, ["size"] = chosen.Sum(l => l.Size ?? 0), ["unknown_sizes"] = chosen.Count(l => l.Size == null) },
        };
    }

    // --- submit (PROG-15) ---

    async Task<JsonObject> FullSubmitAsync(Request ask, AllowedProgram allowed)
    {
        var order = new ProgramOrder(allowed?.Id ?? "", allowed?.Name ?? ask.Program, ask.Key, Identity(ask), ask.Folder ?? "");
        if (await KnownAsync(order) is { } before) return ask.DryRun ? new JsonObject { ["dry_run"] = true, ["review"] = false, ["message"] = "This was submitted before; the same request answers with it." } : Told(before, repeated: true);
        var at = ask.Folder == null ? null : new[] { ask.Folder };
        string why = Why(ask, allowed, at, false, false);
        // A trial asks no site; what is not known without one reads as a review.
        if (ask.DryRun) return Trial(ask, allowed, why);

        IDisposable open = why == null ? null : OnlyReview(ask, order.Name + "\n" + order.Key, why);
        string id = ask.Session;
        try
        {
            bool exact = ask.Plan.TorrentSelect != null;
            id ??= await LookAsync(ask, FetchTorBoxSites(ask.TorBox, allowed), !exact && UseTorBox(ask.TorBox, allowed) && allowed?.Rights.TorBox == true);
            var found = await KeptAsync(id, wait: true);
            var take = exact ? ExactTorrentTake(ask, found) : ask.Take ?? Everything(ask, found);
            string site = ask.SignIn == null ? null : SiteOf(found, take);
            for (int again = 0; ; again++)
            {
                if (allowed != null && again > 0) allowed = Still(ask);
                // First with what the program may do. A link list is taken without its torrents then, when its files have other addresses.
                bool upload = allowed?.Rights.Upload == true, asks = false;
                var plan = ask.Plan with { TorBox = UseTorBox(ask.TorBox, allowed, unlistedToo: true) };
                var look = await client.SubmissionAddAsync(order, id, take, plan, upload);
                if (look.Refused == "needs_upload" && !upload) look = await client.SubmissionAddAsync(order, id, take, plan, upload = asks = true);
                Taken(look);
                if (look.Submission != null) return Told(look, repeated: true); // another request with this key was first
                if (allowed != null)
                {
                    allowed = Still(ask); // PROG-09: the owner may have changed the list meanwhile
                    asks = upload && !allowed.Rights.Upload;
                }
                why = Why(ask, allowed, look.Folders, look.TorBox.Length > 0, asks);
                if (why == null)
                {
                    var added = await AddAsync(order, default);
                    // Contract 5 / #862: a folder rule or TorBox route has changed since; it is looked at again.
                    if (added.Refused is "folder_changed" or "route_changed" && again < 3) continue;
                    return Told(Taken(added));
                }
                open ??= OnlyReview(ask, order.Name + "\n" + order.Key, why);
                var (rows, count) = Rows(ask, found, take, upload, look);
                if (site != null) rows.Add($"Saves a sign-in for {site}, as {ask.SignIn.Value.User}");
                try { return await ReviewAddAsync(ask, allowed, order, Around(look.Folders), rows, count, why, AddAsync); }
                catch (Refusal no) when (no.Reason is "folder_changed" or "route_changed" && !no.Gives && again < 3) { }

                async Task<ProgramAnswer> AddAsync(ProgramOrder o, CancellationToken cancel)
                {
                    // The download needs it from its first request on; an add that was refused or cancelled leaves what was saved before unless superseded.
                    (string rev, Action back) = site == null ? (null, null) : SaveSignIn(site, ask.SignIn.Value);
                    bool keep = false;
                    try
                    {
                        using var checkCancel = CancellationTokenSource.CreateLinkedTokenSource(cancel, stop);
                        var checkedAccount = site == null ? null : await DownloadSignIns.CheckAfterSaveAsync(site, rev, client, checkCancel.Token);
                        checkCancel.Token.ThrowIfCancellationRequested();
                        string signTrouble = DownloadSignIns.TroubleOf(checkedAccount);
                        var added = await client.SubmissionAddAsync(o, id, take, plan, upload, look.Folders, ask.Keep, cancel, look.TorBox);
                        keep = added.Refused == null;
                        if (keep && string.IsNullOrEmpty(added.AccountTrouble) && !string.IsNullOrEmpty(signTrouble))
                            added = added.WithAccountTrouble(signTrouble);
                        return added;
                    }
                    catch (DownloadUncertainOutcomeException) { keep = true; throw; }
                    finally { if (!keep) back?.Invoke(); }
                }
            }
        }
        finally
        {
            open?.Dispose();
            // A session of the program's own stays: after a review that was closed it may choose again.
            if (id != null && ask.Session == null) _ = client.ForgetResolveAsync(id);
        }
    }

    /// Saves a sign-in; the rollback puts back what was there before only if this revision is still saved.
    (string Revision, Action Rollback) SaveSignIn(string site, (string User, string Password) sign)
    {
        try { return DownloadSignIns.SaveWithRollback(site, sign.User, sign.Password, client); }
        catch (System.ComponentModel.Win32Exception ex) { throw new IOException("Credential Manager refused the sign-in: " + ex.Message); }
    }

    /// The one site a sign-in is for, as in the Add box.
    static string SiteOf(ResolvedList found, ProgramTake[] take)
    {
        var sites = ResolvedLink.SitesOf(found.Links.Where(l => take.Any(t => t.Source == l.Source)));
        return sites.Length == 1 ? sites[0] : throw new Refusal(Refused, "refused", "bad_option", sites.Length == 0 ? "sign_in: these links are on no site." : "sign_in: these links are on several sites; submit them one site at a time.");
    }

    /// Why the owner is asked, null when the program may do all of it. Folders: null while they are not known.
    static string Why(Request ask, AllowedProgram a, string[] folders, bool torBox, bool uploads)
    {
        if (a == null) return string.Join(" ", new[] { "This program is not on the list of allowed programs.", torBox ? TorBoxWhy : null, uploads ? UploadWhy : null }.OfType<string>());
        var all = new[]
        {
            folders?.All(a.Covers) == false ? folders.Length == 1 ? "This folder is outside the folders the program may use." : "Not all of these folders are among those the program may use." : null,
            // Contract 6: a place before downloads that are not the program's own.
            ask.Plan.Start == "next" && !a.Rights.All ? "It wants to go before the other downloads that wait." : null,
            ask.SignIn != null && !a.Rights.All ? "It wants to save a sign-in for a site." : null,
            torBox && !a.Rights.TorBox ? TorBoxWhy : null, uploads ? UploadWhy : null,
        }.OfType<string>().ToArray();
        return all.Length == 0 ? null : string.Join(" ", all);
    }

    JsonObject Trial(Request ask, AllowedProgram allowed, string why)
    {
        if (why == null && ask.Folder == null && !PossibleFolders().All(allowed.Covers)) why = "The folder follows the type of the file, and not all folders it can be are among those the program may use.";
        if (why == null && UseTorBox(ask.TorBox, allowed) && !allowed.Rights.TorBox) why = "If TorBox takes any of this: " + TorBoxWhy;
        bool files = ask.Links.Length > 0 && !ask.Plan.Torrents && !ask.Links.Any(l => l.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase));
        if (why == null && !allowed.Rights.Upload && !files) why = "If a torrent is among the files: " + UploadWhy;
        return new() { ["dry_run"] = true, ["review"] = why != null, ["message"] = why ?? "Nothing would be asked." };
    }

    /// PROG-16: the download folder and those of its rules by file type. A rule that leads out of it is not followed by the service either.
    string[] PossibleFolders()
    {
        var s = client.ReadSettings();
        var rules = s.Folders.Enabled ? s.Folders.Rules.Select(r => r.Dir?.Trim()).Where(d => !string.IsNullOrEmpty(d)) : [];
        return [.. rules.Select(d => DownloadsClient.FullOrNull(Path.IsPathFullyQualified(d) ? d : Path.Combine(s.Dir, d))).OfType<string>().Append(s.Dir).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// The folder that holds all of these, for the owner to allow; null when there is none.
    static string Around(string[] folders)
    {
        string at = folders.FirstOrDefault();
        while (at != null && !folders.All(f => (f.TrimEnd('\\') + "\\").StartsWith(at.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))) at = Path.GetDirectoryName(at);
        return at;
    }

    static ProgramTake[] ExactTorrentTake(Request ask, ResolvedList found)
    {
        var links = ask.Take == null ? found.Links : found.Links.Where(l => l.Source == ask.Take[0].Source).ToArray();
        if (links is not [{ Kind: "torrent" or "magnet", Source.Length: > 0 } link] || !link.Wanted || link.NoFile || link.Taken)
            throw new Refusal(Refused, "refused", "not_supported", "torrent_select needs one available magnet or .torrent source.");
        if (link.Kind == "magnet" && Request.HasMagnetSelection(link.Url))
            throw new BadRequestException("torrent_select cannot be combined with a magnet's so= selection.");
        return [new ProgramTake(link.Source, []) { Whole = false }];
    }

    /// Without a choice: all that is there, with its mirrors, and every file of a torrent or a link list (PROG-04 holds).
    static ProgramTake[] Everything(Request ask, ResolvedList found)
    {
        var gone = found.Links.Where(Missing).ToArray();
        var all = found.Links.Where(l => l.Ticked && !l.NoFile).ToArray();
        if (Instead(found) && (!ask.Partial || all.Length == 0)) throw NotThere(found);
        if (gone.Length > 0 && (!ask.Partial || all.Length == 0))
            throw new Refusal(Refused, "refused", "links_gone", gone.All(l => l.ListFrom != null) ? "Nothing was added: the site gives the list of files only later; retry_at says when." : $"Nothing was added: {gone.Length} of {found.Links.Length} found are gone or lead to no file.", Links(gone));
        if (all.Length == 0) throw new Refusal(Refused, "refused", "nothing_found", "Nothing was added: " + (found.Note ?? "these links lead to no file."));
        // MEGA-R4: never only the first part.
        if (all.Length > MaxFullLinks) throw new Refusal(Refused, "refused", "too_many", $"Nothing was added: these links lead to {all.Length:N0} files, and {MaxFullLinks} is the most for one submission. Look at them with find, then submit them in parts, with session, take and \"keep\": true.");
        return [.. all.Select(l => new ProgramTake(l.Source, ask.Plan.Choose ? [] : [.. (l.Files ?? []).Select(f => f.Index)]) { Whole = !ask.Plan.Choose })];
    }

    /// What the review shows, and how many files that is.
    static (List<string> Rows, int Count) Rows(Request ask, ResolvedList found, ProgramTake[] take, bool upload, ProgramAnswer look)
    {
        var chosen = take.Select(t => (Link: found.Links.First(l => l.Source == t.Source), t.Files)).ToArray();
        var files = ResolvedLink.FilesOf(chosen, c => c.Link).ToArray();
        var rows = look.Folders.Take(MaxNamed).Select(FolderRow).ToList();
        if (look.Folders.Length > MaxNamed) rows.Add($"and {look.Folders.Length - MaxNamed} more folders");
        if (ask.File != null) rows.Add("From the file " + ask.File);
        if (ask.Plan.Start == "next") rows.Add("Goes before the other downloads that wait");
        if (ask.Plan.Start == "paused") rows.Add("Added paused");
        foreach (var c in files.Where(c => look.TorBox.Contains(c.Link.Source))) rows.Add($"Through TorBox, with your account: {c.Link.ShownName}");
        if (upload)
            foreach (var c in files.Where(c => c.Link.Kind is "torrent" or "metalink" or "magnet" && !look.TorBox.Contains(c.Link.Source))) rows.Add($"May upload: {c.Link.ShownName} {(c.Link.Kind == "metalink" ? "is a link list; what comes of it as a torrent sends" : "is a torrent and sends")} to others while it runs");
        if (ask.Plan.TorrentSelect is { } selector)
        {
            var link = chosen[0].Link;
            rows.Add($"Only this torrent member: {selector.Path}" + (selector.Size is { } size ? $" (expected: {size} bytes)" : ""));
            rows.Add($"From: {link.ShownName}");
            return (rows, 1);
        }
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
            if (numbers.Length == 0)
            {
                (known, count) = (known + inside.Sum(f => f.Size), count + 1);
                each.Add($"{link.ShownName}: {inside.Length} files, held until the program says which");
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
        if (ask.Take == null && Instead(found)) rows.Add("Left out: " + found.Note);
        return (rows, count);
    }

    /// "A repeated key" (docs/DOWNLOADS-PARITY.md): what was asked, as a hash. A file adds its content; once it is gone `?` stands there, and the service
    /// goes by the rest.
    static string Identity(Request ask)
    {
        var said = new JsonObject
        {
            ["session"] = ask.Take == null ? null : new JsonArray([.. ask.Take.Select(t => new JsonArray(t.Source, new JsonArray([.. (t.Files ?? []).Select(n => (JsonNode)n)])))]),
            ["links"] = ask.Links.Length == 0 ? null : Array(ask.Links), ["text"] = ask.Typed, ["partial"] = ask.Take == null && ask.Partial, ["file"] = ask.File?.ToLowerInvariant(),
            ["folder"] = ask.Folder?.ToLowerInvariant(), ["torbox"] = ask.Plan.TorBox, ["choose_files"] = ask.Plan.Choose, ["torrents"] = ask.Plan.Torrents, ["start"] = ask.Plan.Start, ["subfolders"] = ask.Plan.Subfolders, ["password"] = ask.Password, ["sign_in"] = ask.SignIn is { } sign ? new JsonArray(sign.User, sign.Password) : null,
            ["options"] = ask.Plan.Options == null ? null : new JsonObject(ask.Plan.Options.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => KeyValuePair.Create(o.Key, (JsonNode)o.Value))),
        };
        // #721: non-default keep changes retention, without altering old default fingerprints.
        if (ask.Keep) said["keep"] = true;
        if (ask.Plan.TorrentSelect is { } selector) said["torrent_select"] = selector.ToJson();
        string content = "-";
        if (ask.File != null)
            try { using var s = System.IO.File.OpenRead(ask.File); content = Convert.ToHexString(SHA256.HashData(s)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { content = "?"; }
        return "full:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(said.ToJsonString()))) + ":" + content;
    }

    sealed partial class Request
    {
        /// Saved for the site of the links before they are added (OPT-9).
        internal (string User, string Password)? SignIn;

        void ReadFull(JsonElement e)
        {
            ReadList(e);
            if (Kind == "settings") ReadSettings(e);
            (Typed, File, Session) = (Text(e, "text", MaxBytes), Text(e, "file", 32767), Text(e, "session", 100));
            (Forget, Keep, Fresh) = (Flag(e, "forget"), Flag(e, "keep"), Flag(e, "fresh"));
            if (e.TryGetProperty("from", out var at) && (at.ValueKind != JsonValueKind.Number || !at.TryGetInt32(out From) || From < 0)) throw new BadRequestException("from must be a number from 0.");
            Wait = !e.TryGetProperty("wait", out _) || Flag(e, "wait");
            bool torrents = OneOf(e, "torrents", TorrentWays) == "start";
            string start = OneOf(e, "start", Starts);
            TorBox = OptFlag(e, "torbox");
            Plan = new(torrents, start, Flag(e, "subfolders"), Options(e, Kind == "change"), TorBox == true, Flag(e, "choose_files"));
            if (File != null)
            {
                if (!Path.IsPathFullyQualified(File) || DownloadsClient.FullOrNull(File) is not { } full) throw new BadRequestException("file must be a full path.");
                File = FileTypes.Contains(Path.GetExtension(full).ToLowerInvariant()) ? full : throw new Refusal(Refused, "refused", "not_supported", "file must be one of: " + string.Join(", ", FileTypes) + ".");
            }
            if (Kind is "find" or "submit")
            {
                int given = new[] { Links.Length > 0, !string.IsNullOrWhiteSpace(Typed), File != null, Session != null, Again != null }.Count(x => x);
                if (given != 1) throw new BadRequestException("Give one of links, text, file and session, or again with find.");
                if (Forget && Session == null) throw new BadRequestException("forget needs a session.");
                if (Fresh && (Session != null || Again != null)) throw new BadRequestException("fresh goes with what is looked up first.");
                if ((Keep || e.TryGetProperty("from", out _)) && (Session == null || Forget)) throw new BadRequestException(Keep ? "keep goes with session and take." : "from goes with a session that is read.");
                if (Kind == "find" && Plan.TorBox && (Session != null || Program == null)) throw new BadRequestException("torbox goes with what is looked up first, and with program.name.");
            }
            if (e.TryGetProperty("options", out var o)) Given = [.. o.EnumerateObject().Select(m => m.Name)];
            if (Kind == "change") ReadChange(e);
            Delete = Flag(e, "delete_files");
            if (Kind != "submit") return;
            ReadTake(e);
            if (e.TryGetProperty("torrent_select", out var selector)) ReadTorrentSelect(e, selector);
            if (Given.Contains("sign_in")) SignIn = ReadSignIn(o.GetProperty("sign_in"));
            if (Session != null != (Take != null)) throw new BadRequestException("session and take go together.");
        }

        /// The first one stands for none.
        static string OneOf(JsonElement e, string name, string[] choices) => Text(e, name, 40) is not { } s ? choices[0] : choices.Contains(s) ? s : throw new BadRequestException($"{name} must be one of: {string.Join(", ", choices)}.");

        void ReadTake(JsonElement e)
        {
            if (!e.TryGetProperty("take", out _)) return;
            Take = [.. Items(e, "take", MaxFullLinks, JsonValueKind.Object).Select(TakeOne)];
            if (Take.Length == 0) throw new Refusal(Refused, "refused", "nothing_chosen", "Choose at least one link.");
            if (Take.Select(t => t.Source).Distinct().Count() != Take.Length) throw new BadRequestException("take names a source twice.");
        }

        void ReadTorrentSelect(JsonElement request, JsonElement select)
        {
            if (request.EnumerateObject().GroupBy(m => m.Name).Any(g => g.Count() > 1) || select.ValueKind != JsonValueKind.Object)
                throw new BadRequestException("Give one torrent_select object and do not repeat request members.");
            Only(select, ["path", "size"], "torrent_select.");
            if (select.EnumerateObject().GroupBy(m => m.Name).Any(g => g.Count() > 1))
                throw new BadRequestException("torrent_select members cannot be repeated.");
            string path = Text(select, "path", MaxBytes);
            if (string.IsNullOrEmpty(path) || path.Any(c => c is '\\' or ':' || char.IsControl(c)) || path.Split('/').Any(s => s is "" or "." or ".."))
                throw new BadRequestException("torrent_select.path must be an exact torrent-relative path with / separators.");
            long? size = null;
            if (select.TryGetProperty("size", out var expected))
            {
                if (expected.ValueKind != JsonValueKind.Number || !expected.TryGetInt64(out long bytes) || bytes < 0)
                    throw new BadRequestException("torrent_select.size must be a nonnegative integer in bytes.");
                size = bytes;
            }
            if (request.TryGetProperty("take", out var choices) && choices.EnumerateArray().Any(t => t.EnumerateObject().GroupBy(m => m.Name).Any(g => g.Count() > 1)))
                throw new BadRequestException("take members cannot be repeated with torrent_select.");
            if (Plan.Choose || Take?.Any(t => t.Files.Length != 0 || t.Whole) == true)
                throw new BadRequestException("torrent_select cannot be combined with choose_files or numeric or whole-torrent choices.");
            if (Session != null ? Take?.Length != 1 : File != null ? !Path.GetExtension(File).Equals(".torrent", StringComparison.OrdinalIgnoreCase) : !SingleMagnet())
                throw new BadRequestException("torrent_select needs one magnet link or .torrent file, or session with take naming one torrent source.");
            Plan = Plan with { TorrentSelect = new(path, size) };
        }

        bool SingleMagnet()
        {
            string link = Links.Length == 1 ? Links[0] : Links.Length == 0 ? Typed?.Trim() : null;
            if (string.IsNullOrEmpty(link) || link.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
                !link.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) || !Uri.TryCreate(link, UriKind.Absolute, out _)) return false;
            if (HasMagnetSelection(link)) throw new BadRequestException("torrent_select cannot be combined with a magnet's so= selection.");
            return true;
        }

        internal static bool HasMagnetSelection(string link)
        {
            const string prefix = "magnet:?";
            return link?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true &&
                link[prefix.Length..].Split('#', 2)[0].Split('&').Any(pair => Uri.UnescapeDataString(pair.Split('=', 2)[0]).Equals("so", StringComparison.OrdinalIgnoreCase));
        }

        static (string, string) ReadSignIn(JsonElement s)
        {
            if (s.ValueKind != JsonValueKind.Object) throw new BadRequestException("options.sign_in must be an object.");
            Only(s, ["user", "password"], "options.sign_in.");
            return Text(s, "user", 256)?.Trim() is { Length: > 0 } user && Text(s, "password", 256) is { Length: > 0 } password ? (user, password) : throw new BadRequestException("options.sign_in needs user and password.");
        }

        /// PROG-18: the options of the Add box and of Details, by their names there.
        static Dictionary<string, string> Options(JsonElement e, bool change)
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
            if (change) built = Cleared(o, built);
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
