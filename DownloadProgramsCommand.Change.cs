using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

// Full requests on a submission (docs/DOWNLOADS-PARITY.md, PROG-19): what Details, the queue and "Remove and delete files" do on the page. What
// reaches beyond the program's own downloads is worked out before anything changes (Contract 6).
internal sealed partial class DownloadProgramsCommand
{
    async Task<JsonObject> FullChangeAsync(Request ask, AllowedProgram allowed)
    {
        if (ask.Plan.Options is { } options && await client.CheckOptionsAsync(options, "download") is { Count: > 0 } wrong)
            throw new Refusal(Refused, "refused", "bad_option", string.Join(" ", wrong.Select(w => $"{w.Key}: {w.Value}")));
        var a = Taken(await client.ProgramStatusAsync(ask.Submission));
        Own(a, allowed);
        await KnownAsync(ask);
        var beyond = await BeyondAsync(ask, a);
        bool keyed = a.Program.Length > 0;
        if (keyed && (allowed.Rights.All || beyond.Count == 0)) return await ChangeNowAsync(ask);

        return await AskedOfAsync(ask, allowed, a, beyond, () => ChangeNowAsync(ask));
    }

    /// Asks for a change of a submission, in whichever form it was requested.
    Task<JsonObject> AskedOfAsync(Request ask, AllowedProgram allowed, ProgramAnswer a, List<string> beyond, Func<Task<JsonObject>> act)
    {
        string why = string.Join(" ", new[]
        {
            a.Program.Length > 0 ? null : "This submission was made without a key.",
            ask.Delete ? "It deletes files, and that is asked each time." : beyond.Count > 0 ? "It reaches more than this program's own downloads." : null,
        }.OfType<string>());
        string heading = ask.Delete ? "delete its downloads and their files" : ask.Kind + " its downloads";
        return AskedAsync(ask, allowed, ask.Submission, heading, why, [.. ChangeRows(ask, a)], beyond, async () => await BeyondAsync(ask, Taken(await client.ProgramStatusAsync(ask.Submission))), act);
    }

    /// Asks the owner, naming what is touched, and does it on Apply. `again` works out once more what it reaches; null when that can't change.
    async Task<JsonObject> AskedAsync(Request ask, AllowedProgram allowed, string what, string heading, string why, List<string> rows, List<string> beyond, Func<Task<List<string>>> again, Func<Task<JsonObject>> act)
    {
        using var open = OnlyReview(ask, what, why);
        JsonObject done = null; Exception failed = null;
        await ReviewAsync(ask, $"{ask.Program}: {heading}?", [.. rows, .. beyond], why, null, async cancel =>
        {
            try
            {
                if (allowed != null) Still(ask);
                // Only what the window has named: another download may have come before or beside these since.
                if (again != null && (await again()).Except(beyond).Any())
                    throw new Refusal(Refused, "refused", "changed_meanwhile", "The list of downloads has changed meanwhile and this would reach more than was shown; nothing was changed.");
                done = await act();
                return ReviewOutcome(ask.Kind, done);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or Refusal) { failed = ex; return new(ex is DownloadUncertainOutcomeException ? "Unknown" : "Not applied", ex.Message, null); }
        });
        if (failed != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed);
        return done;
    }

    internal static DownloadChangeWindow.Outcome ReviewOutcome(string action, JsonObject result)
    {
        if (result["errors"] is not JsonArray { Count: > 0 } errors) return new("Accepted", "It was accepted.", null);
        string state = action == "resume" ? "Completed with holds or errors" : "Partly applied";
        return new(state, $"{errors.Count} could not be done: " + (string)errors[0]["message"], null);
    }

    /// The service refuses a number that is not there or not chosen, or that means nothing while the files of a torrent could not be read (CHO-2).
    async Task KnownAsync(Request ask)
    {
        if (ask.Files.Length > 0) Taken(await client.ProgramDownloadsAsync(ask.Submission, ask.Files));
    }

    static JsonObject[] FilesOf(ProgramAnswer a) => [.. a.Submission["files"]!.AsArray().Select(f => f.AsObject())];
    /// By the number of a file; it is not its place in the list.
    static Dictionary<int, JsonObject> Numbered(ProgramAnswer a) => FilesOf(a).ToDictionary(f => (int)f["number"]);
    static string Shown(JsonObject file) => (string)file["name"] ?? ((string)file["url"])?.Split('#')[0];
    static bool Ended(JsonObject file) => (string)file["state"] is "complete" or "cancelled";

    static IEnumerable<string> ChangeRows(Request ask, ProgramAnswer a)
    {
        if ((string)a.Submission["folder"] is { Length: > 0 } folder) yield return "Folder: " + folder;
        if (ask.Queue != null) yield return "Place in the queue: " + ask.Queue;
        if (ask.StartNow) yield return "Starts at once";
        if (ask.Priority != null) yield return "Priority inside the torrent: " + ask.Priority;
        if (ask.Plan?.Options != null) yield return "Changes its options: " + string.Join(", ", ask.Given.Select(o => o.Replace('_', ' ')));
        var files = Numbered(a);
        foreach (var t in ask.Take ?? [])
            yield return $"Fetches {t.Files.Length} {(t.Files.Length == 1 ? "file" : "files")} of {Shown(files.Values.FirstOrDefault(f => (string)f["source"] == t.Source) ?? new JsonObject { ["name"] = t.Source })}";
        var named = Reached(ask, files).Select(n => files[n]).ToArray();
        foreach (var f in named.Take(MaxShownFiles)) yield return $"{Shown(f)}: {(string)f["state"]}";
        if (named.Length > MaxShownFiles) yield return $"and {named.Length - MaxShownFiles} more";
    }

    /// The numbers of the files a request is about.
    static int[] Reached(Request ask, Dictionary<int, JsonObject> files) =>
        [.. files.Keys.Order().Where(n => ask.OfFiles && (ask.Files.Length == 0 || ask.Files.Contains(n)) || ask.Take?.Any(t => t.Source == (string)files[n]["source"]) == true)];

    /// The downloads behind these files. Where the request names none, all are asked for: then the number of a torrent whose files are not read
    /// yet means the torrent.
    async Task<ProgramAnswer> BehindAsync(Request ask, int[] numbers) => Taken(await client.ProgramDownloadsAsync(ask.Submission, ask.Files.Length > 0 ? numbers : []));

    /// Contract 6, as the review shows it: empty when only the program's own downloads are touched.
    async Task<List<string>> BeyondAsync(Request ask, ProgramAnswer a)
    {
        var rows = new List<string>();
        var files = Numbered(a);
        int[] numbers = [.. Reached(ask, files).Where(n => ask.Delete || !Ended(files[n]))];
        if (ask.Delete) rows.Add("Deletes what was downloaded of these files; they don't go to the Recycle Bin");
        // Without the files, cancel only lets go of this submission's part: whoever else uses the download keeps it.
        if (numbers.Length == 0 || ask.Kind == "cancel" && !ask.Delete) return rows;
        var reached = await BehindAsync(ask, numbers);
        var touched = numbers.ToHashSet();
        var behind = reached.Downloads.Where(d => touched.Contains(d.Number)).ToArray();
        // As the list decides it: several submissions of one program are its own.
        var own = reached.Own.ToHashSet();
        // Options and a place are the whole download's, also of a file that is its own.
        foreach (var d in behind.Where(d => !own.Contains(d.Id) && !(d.Apart && ask.Kind != "change")).DistinctBy(d => d.Id)) rows.Add("Also used by you or by another program: " + Shown(files[d.Number]));
        if (ask.Queue == null && !ask.StartNow) return rows;
        var ids = behind.Where(d => ask.Files.Length == 0 || ask.Files.Contains(d.Number)).Select(d => d.Id).ToHashSet();
        // A choice in this same request ends the wait of what it chooses in, and of nothing else.
        var chosen = behind.Where(d => ask.Take?.Any(t => t.Source == (string)files[d.Number]["source"] && (int?)(files[d.Number]["list_file"] ?? files[d.Number]["file"]) is { } inside && t.Files.Contains(inside)) == true).Select(d => d.Id).ToHashSet();
        await PassedAsync(ask, await WholeListAsync(), ids, own, rows, chosen, alone: ask.Take == null && ids.Count == 1);
        return rows;
    }

    /// Whom a place in the queue or a start at once pushes back. chosen: the downloads whose files this request chooses first. alone: the one
    /// download that was named, which starts whole.
    async Task PassedAsync(Request ask, List<DownloadItem> list, HashSet<string> ids, HashSet<string> own, List<string> rows, HashSet<string> chosen, bool alone)
    {
        if (ask.Queue != null && DownloadsClient.PassesOthers(list, ids, own, ask.Queue)) rows.Add("Goes before waiting downloads that are not its own");
        if (!ask.StartNow) return;
        // As the start itself: of several, one that waits for a choice stays, and by number so does one that gets no place (#793).
        var starting = list.Where(i => ids.Contains(i.Gid) && CanStart(i) && (alone || chosen.Contains(i.Gid) || !DownloadsClient.WaitsForChoice(i))).ToArray();
        DownloadItem[] displaced = [];
        // By speed none has to wait for it.
        if (starting.Length > 0 && client.ReadSettings().ConcurrentBelowKbps <= 0)
        {
            var plan = DownloadsClient.PlanStartByNumber(starting, list, await client.PlacesByNumberAsync() ?? 0);
            starting = [.. plan.Where(s => s.CanStart).Select(s => s.Target)];
            displaced = [.. plan.SelectMany(s => s.Displace)];
        }
        if (DownloadsClient.PassesOthers(list, starting.Select(i => i.Gid).ToHashSet(), own, "top")) rows.Add("Starts before waiting downloads that are not its own");
        foreach (var i in displaced.Where(i => !own.Contains(i.Gid))) rows.Add("Has to wait for it: " + Public(i.Name));
    }

    /// Contract 7: nothing is changed on half a list.
    async Task<List<DownloadItem>> WholeListAsync() => await client.ListAllPagedAsync() is { } list && list.Complete ? list.Items
        : throw new IOException($"The list of downloads could not be read whole ({client.LastError ?? "the service did not answer"}); nothing was changed.");

    static bool CanStart(DownloadItem i) => i.Status is "waiting" or "paused" && !i.Returning && !DownloadsClient.IsJob(i.Gid);

    /// What could not be done, by the number of the file.
    sealed class Failures
    {
        internal readonly JsonArray List = [];
        internal void Add(IEnumerable<int> numbers, string message) { foreach (int n in numbers) List.Add(new JsonObject { ["number"] = n, ["message"] = message }); }
        internal void AddAll(JsonNode errors) { if (errors is JsonArray all) foreach (var e in all) List.Add(e.DeepClone()); }
    }

    async Task<JsonObject> ChangeNowAsync(Request ask)
    {
        // Before anything is changed: the choice of files below comes first, and these numbers mean what they meant before it.
        if (ask.Delete || ask.Kind == "change") await KnownAsync(ask);
        if (ask.Delete) return await DeleteFilesAsync(ask);
        if (ask.Kind != "change") return Told(Taken(await client.ProgramChangeAsync(ask.Submission, ask.Kind, ask.Files)));
        var failures = new Failures();
        // A link whose choice failed stays as it was: the rest of the request would be for the files it had before (#785).
        HashSet<string> notChosen = [];
        if (ask.Take != null)
        {
            var errors = Taken(await client.ProgramTakeAsync(ask.Submission, ask.Take)).Errors;
            failures.AddAll(errors);
            notChosen.UnionWith((errors as JsonArray ?? []).OfType<JsonObject>().Select(e => (string)e["source"]));
        }
        if (ask.OfFiles)
        {
            var files = Numbered(Taken(await client.ProgramStatusAsync(ask.Submission)));
            int[] all = ask.Files.Length > 0 ? [.. ask.Files.Distinct()] : [.. files.Keys.Order()];
            var open = all.Where(n => files.TryGetValue(n, out var f) && !Ended(f)).ToArray();
            // Named one by one, a finished file is a mistake worth telling; with all of them it is just left as it is.
            if (ask.Files.Length > 0)
            {
                failures.Add(all.Where(n => !files.ContainsKey(n)), "It was not chosen");
                failures.Add(all.Where(files.ContainsKey).Except(open), "It is finished or was cancelled");
            }
            var stay = files.Where(f => notChosen.Contains((string)f.Value["source"])).Select(f => f.Key).ToHashSet();
            open = [.. open.Where(n => !stay.Contains(n))];
            if (open.Length > 0) await ChangeDownloadsAsync(ask, open, stay, failures);
        }
        return Told(Taken(await client.ProgramStatusAsync(ask.Submission)) with { Errors = failures.List });
    }

    /// stay: the files whose choice failed; a download that has one of them is left as it is.
    async Task ChangeDownloadsAsync(Request ask, int[] numbers, HashSet<int> stay, Failures failures)
    {
        var meant = numbers.ToHashSet();
        var behind = (await BehindAsync(ask, numbers)).Downloads;
        var found = behind.Where(d => meant.Contains(d.Number)).ToArray();
        failures.Add(numbers.Except(found.Select(d => d.Number)), "It has no download in the list");
        var untouched = behind.Where(d => stay.Contains(d.Number)).Select(d => d.Id).ToHashSet();
        found = [.. found.Where(d => !untouched.Contains(d.Id))];
        if (ask.Priority != null) await RankAsync();
        if (ask.Plan.Options == null && ask.Queue == null && !ask.StartNow) return;
        // PROG-07: a download takes options and a place as a whole.
        foreach (var d in found.Where(d => d.With.Length > 0))
            failures.Add([d.Number], $"It shares its download with {(d.With.Length == 1 ? "file" : "files")} {string.Join(", ", d.With)}, which would change too. Name {(d.With.Length == 1 ? "it" : "them")} as well, or choose the files with \"take\".");
        var downloads = found.Where(d => d.With.Length == 0).ToLookup(d => d.Id, d => d.Number);
        if (downloads.Count == 0) return;
        if (ask.Plan.Options != null)
            foreach (var d in downloads)
                await TryAsync(d, async () => { if (!await ChangeOneAsync(ask, d.Key)) throw new IOException(client.LastError ?? "The options could not be changed"); });
        if (ask.Queue == null && !ask.StartNow) return;

        var waits = downloads.SelectMany(d => d).ToArray();
        // The one download of all that were named; with files chosen in the same request it is never started whole.
        bool alone = ask.Take == null && found.Length == numbers.Length && found.DistinctBy(d => d.Id).Count() == 1;
        await TryAsync(waits, () => PlaceAsync(ask, [.. downloads.Select(d => d.Key)], alone, (id, message) => failures.Add(downloads[id], message)));

        // TORR-06: of each file by itself.
        async Task RankAsync()
        {
            failures.Add(found.Where(d => d.File == 0).Select(d => d.Number), NoPriority);
            var inside = found.Where(d => d.File > 0).ToLookup(d => $"{d.Id}#{d.File}", d => d.Number);
            if (inside.Count == 0) return;
            await TryAsync(inside.SelectMany(d => d), async () =>
            {
                foreach (var (id, error) in (await client.ChangeFilesAsync([.. inside.Select(d => d.Key)], "priority", priority: ask.Priority)).Errors) failures.Add(inside[id], error);
            });
        }

        async Task TryAsync(IEnumerable<int> of, Func<Task> act)
        {
            try { await act(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { failures.Add(of, ex.Message); }
        }
    }

    /// The place in the queue, and starting at once. alone: it is the one download that was named (CHO-2).
    async Task PlaceAsync(Request ask, HashSet<string> ids, bool alone, Action<string, string> fail)
    {
        var list = await WholeListAsync();
        var places = list.Where(i => ids.Contains(i.Gid)).ToDictionary(i => i.Gid);
        foreach (string id in ids.Where(id => !places.TryGetValue(id, out var i) || !(ask.StartNow && i.Status == "active") && !CanStart(i)))
            fail(id, "Pathweft still looks after it, or it waits for its next try; it has no place in the queue");
        var ready = places.Values.Where(CanStart).ToArray();
        if (ask.Queue != null)
        {
            foreach (var i in ready.Where(i => i.Status == "paused" && !ask.StartNow)) fail(i.Gid, "It is paused; only a waiting download can be moved");
            foreach (var (id, error) in await client.MoveInQueueAsync(list, ready.Select(i => i.Gid).ToHashSet(), ask.Queue)) fail(id, error);
        }
        if (!ask.StartNow) return;
        var errors = await client.StartNowAsync(ready, list, alone);
        // CHO-2: with all of them it is told how many torrents still wait.
        int waiting = ask.All ? errors.RemoveAll(e => e.Error == DownloadsClient.ChooseFirst) : 0;
        foreach (var (id, error) in errors) fail(id, error);
        if (waiting > 0) fail(null, DownloadsClient.StillWait(waiting));
    }

    /// CHO-2: with all of them how many torrents still wait, else each that was named.
    static void Left(Request ask, DownloadsClient.ResumedMany told, Action<string, string> fail)
    {
        if (ask.All && told.Waiting > 0) fail(null, DownloadsClient.StillWait(told));
        else foreach (string id in told.Left) fail(id, DownloadsClient.IsJob(id) ? DownloadsClient.ProgramChoiceHelp : DownloadsClient.ChooseFirst);
    }

    /// One change leaves the others as they are, also among the headers (Contract 8).
    async Task<bool> ChangeOneAsync(Request ask, string id)
    {
        var change = new Dictionary<string, string>(ask.Plan.Options, StringComparer.Ordinal);
        bool job = DownloadsClient.IsJob(id);
        if (change.TryGetValue("header", out string given))
        {
            var now = job ? await client.JobOptionsAsync(id) : await client.GetOptionsAsync(id);
            // Not known is not none: then nothing is written over.
            if (!job && now.Count == 0) return false;
            var lines = Lines(given);
            bool cookie = ask.Given.Contains("cookies") || lines.Any(IsCookie), others = ask.Given.Contains("headers");
            change["header"] = string.Join("\n", Lines(now.GetValueOrDefault("header")).Where(l => IsCookie(l) ? !cookie : !others).Concat(lines));
        }
        if (!job) return await client.ChangeOptionsAsync(id, change);
        await client.JobOptionsAsync(id, change);
        return true;

        static string[] Lines(string text) => (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        static bool IsCookie(string line) => line.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase);
    }

    const string UsedToo = "you or another submission use this download too";

    /// "Remove and delete files" of the page: only what is proven to be the download's own goes; what another uses too stays.
    async Task<JsonObject> DeleteFilesAsync(Request ask)
    {
        var files = Numbered(Taken(await client.ProgramStatusAsync(ask.Submission)));
        int[] numbers = [.. Reached(ask, files).Where(n => (string)files[n]["state"] != "cancelled")];
        var meant = numbers.ToHashSet();
        var failures = new Failures();
        JsonArray deleted = [], kept = [];
        void Keep(string path, string reason) { if (path != null) kept.Add(new JsonObject { ["path"] = path, ["reason"] = reason }); }
        string At(int n) => (string)files[n]["path"];
        ProgramDownload[] downloads = numbers.Length == 0 ? [] : [.. (await BehindAsync(ask, numbers)).Downloads.Where(d => meant.Contains(d.Number))];
        // These only leave the submission.
        var only = numbers.Except(downloads.Select(d => d.Number)).ToList();
        foreach (var d in downloads.GroupBy(d => d.Id))
        {
            int[] of = [.. d.Select(x => x.Number)];
            if (d.First() is { Shared: var shared, Whole: var whole } && (shared || !whole))
            {
                // A file of a torrent that is this submission's alone goes by itself.
                int[] alone = [.. d.Where(x => x.Apart).Select(x => x.Number)], rest = [.. of.Except(alone)];
                if (alone.Length > 0) await DeleteAloneAsync(alone);
                only.AddRange(rest);
                foreach (int n in rest) Keep(At(n), shared ? UsedToo : "other files of the same download stay");
                continue;
            }
            try
            {
                var gone = await client.RemoveAndDeleteAsync(d.Key, true);
                foreach (string path in gone.Deleted) deleted.Add(path);
                foreach (var (path, reason) in gone.Kept ?? []) Keep(path, reason);
                foreach (var (path, error) in gone.Failed) Keep(path, error);
                // Of a torrent one file can stay while another goes (#1011).
                if (gone.Removed || gone.Stopped)
                    foreach (var part in d.GroupBy(x => gone.Took(x.File)).OrderByDescending(p => p.Key))
                        await client.ProgramDeletedAsync(ask.Submission, [.. part.Select(x => x.Number)], kept: !part.Key);
                else if (of.All(n => (string)files[n]["state"] == "complete")) foreach (int n in of) Keep(At(n), "it is no longer in the list, so it is not proven to be this download's own");
                else failures.Add(of, gone.Error ?? "It could not be removed");
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { failures.Add(of, ex.Message); }
        }
        if (only.Count > 0) failures.AddAll(Taken(await client.ProgramChangeAsync(ask.Submission, "cancel", [.. only])).Errors);
        var told = Told(Taken(await client.ProgramStatusAsync(ask.Submission)) with { Errors = failures.List });
        (told["deleted"], told["kept"]) = (deleted, kept);
        return told;

        async Task DeleteAloneAsync(int[] of)
        {
            try
            {
                var errors = (Taken(await client.ProgramChangeAsync(ask.Submission, "delete", of)).Errors as JsonArray ?? []).OfType<JsonObject>().ToArray();
                failures.AddAll(new JsonArray([.. errors.Select(e => e.DeepClone())]));
                foreach (int n in of.Except(errors.Select(e => (int)e["number"])))
                    if (At(n) is { } path) { if (System.IO.File.Exists(path)) Keep(path, "it could not be deleted"); else deleted.Add(path); }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { failures.Add(of, ex.Message); }
        }
    }

    static readonly string[] Places = ["top", "up", "down", "bottom"], Priorities = ["high", "normal", "low"];
    const string NoPriority = "Only a chosen file inside a torrent has a priority; this is a download of its own, or its files are still to be chosen";

    sealed partial class Request
    {
        internal string Queue, Priority;
        internal bool StartNow, Delete;
        /// The names of the options as they were given.
        internal string[] Given = [];
        /// Beside a choice of files inside a link, which names its own.
        internal bool OfFiles => Kind != "change" || Plan.Options != null || Queue != null || StartNow || Priority != null;

        void ReadChange(JsonElement e)
        {
            ReadTake(e);
            Queue = e.TryGetProperty("queue", out _) ? OneOf(e, "queue", Places) : null;
            Priority = e.TryGetProperty("priority", out _) ? OneOf(e, "priority", Priorities) : null;
            StartNow = Text(e, "start", 10) switch { null => false, "now" => true, _ => throw new BadRequestException("start can only be now here; pause and resume are requests of their own.") };
            if (OnList)
            {
                if (Take != null) throw new BadRequestException("take goes with a submission; files chooses the files of one download.");
                if (Files.Length == 0 && !OfFiles) throw new BadRequestException("Give at least one of files, options, queue, start and priority.");
                return;
            }
            if (Take == null && !OfFiles) throw new BadRequestException("Give at least one of take, options, queue, start and priority.");
            if (Take?.Any(t => t.Files.Length == 0) == true) throw new Refusal(Refused, "refused", "nothing_chosen", "Choose at least one file of each link.");
            if (!OfFiles && Files.Length > 0) throw new BadRequestException("files goes with options, queue, start and priority; take names its own.");
        }

        /// An empty text takes an option away again, as an emptied box in Details does.
        static Dictionary<string, string> Cleared(JsonElement o, Dictionary<string, string> built)
        {
            foreach (string once in OnceOptions)
                if (o.TryGetProperty(once, out _)) throw new BadRequestException($"options.{once} is given with submit; it cannot be changed.");
            built ??= new(StringComparer.Ordinal);
            if (o.TryGetProperty("referer", out _)) built.TryAdd("referer", "");
            if (o.TryGetProperty("user_agent", out _)) built.TryAdd("user-agent", "");
            if (o.TryGetProperty("cookies", out _) || o.TryGetProperty("headers", out _)) built.TryAdd("header", "");
            return built.Count > 0 ? built : throw new BadRequestException("options holds nothing to change.");
        }
    }
}
