using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

/// Who submits what (PROG-03). Program: the allowed program's id, empty for one without a key.
internal sealed record ProgramOrder(string Program, string Name, string Key, string Fingerprint, string Folder);

/// A link that is taken, by its source, and of a torrent or a link list the numbers of its files. Whole: nothing was chosen, so all of its files
/// are meant, also those that are known only once it is opened.
internal sealed record ProgramTake(string Source, int[] Files)
{
    internal bool Whole { get; init; }
}

/// How the files of a submission are added: torrents behind links are started, each package gets a folder; Start is now, next or paused.
/// TorBox: what it takes goes through the owner's account. Choose: files that are not named yet wait until they are.
internal sealed record ProgramPlan(bool Torrents, string Start, bool Subfolders, Dictionary<string, string> Options, bool TorBox = false, bool Choose = false, ProgramTorrentSelect TorrentSelect = null);

internal sealed record ProgramTorrentSelect(string Path, long? Size)
{
    internal JsonObject ToJson() => new JsonObject { ["path"] = Path }.Also("size", Size);
}

/// A file of a submission and the download behind it. Whole: all that the submission has of that download was asked for. Shared: another program
/// or the owner has it too. With: the unfinished files of the same download that were not asked for. Apart: a file of a torrent that only this
/// submission has, so it is paused, resumed and deleted without anybody else noticing.
/// File: its number inside the torrent, 0 for a download of its own.
internal sealed record ProgramDownload(int Number, string Id, bool Whole, bool Shared, int[] With, bool Apart, int File);

/// What the service says about a submission: its record, or why it refused.
internal sealed record ProgramAnswer(JsonObject Submission, string Refused, string Message, JsonNode Errors, bool Repeated = false)
{
    /// The allowed program it belongs to; empty when it was made without a key.
    internal string Program => (string)Submission?["program"] ?? "";
    /// What else was said, of a look before an add or a change.
    internal JsonObject More { get; init; }
    string[] Texts(string name) => [.. (More?[name]?.AsArray() ?? []).Select(t => (string)t)];
    internal string[] Folders => Texts("folders");
    /// The sources that would go through TorBox.
    internal string[] TorBox => Texts("torbox");
    internal string[] Own => Texts("own");
    internal ProgramDownload[] Downloads => [.. (More?["downloads"]?.AsArray() ?? []).Select(d => new ProgramDownload((int)d["number"], (string)d["id"], (bool)d["whole"], (bool)d["shared"], [.. (d["with"]?.AsArray() ?? []).Select(n => (int)n)], (bool?)d["apart"] == true, (int?)d["file"] ?? 0))];
    /// Those of the whole list that more than one has a hand in.
    internal string[] Shared => Texts("shared");
    /// MEGA-R1: why the saved site account was not used for this add, if any.
    internal string AccountTrouble => (string)More?["account_trouble"];

    internal ProgramAnswer WithAccountTrouble(string trouble)
    {
        var more = More?.DeepClone().AsObject() ?? new JsonObject();
        more["account_trouble"] = trouble;
        return this with { More = more };
    }
}

// docs/DOWNLOADS-PROGRAMS.md: the service's calls for submissions of other programs.
internal sealed partial class DownloadsClient
{
    static ProgramAnswer Submission(JsonElement e)
    {
        var o = JsonNode.Parse(e.GetRawText())!.AsObject();
        var submission = o["submission"]?.AsObject();
        var errors = o["errors"];
        o.Remove("submission"); o.Remove("errors");
        return new(submission, (string)o["refused"], (string)o["message"], errors, (bool?)o["repeated"] == true) { More = o };
    }

    static object Args(ProgramOrder o, string id = null, int[] links = null) => new { program = o.Program, name = o.Name, key = o.Key, fingerprint = o.Fingerprint, folder = o.Folder, id, links };

    /// The submission this order was given for before; neither a submission nor a refusal when there is none.
    internal async Task<ProgramAnswer> ProgramFindAsync(ProgramOrder order, CancellationToken cancel = default) =>
        Submission(await CallLinksAsync("pathweft.programFind", Args(order), false, cancel));

    internal async Task<ProgramAnswer> ProgramAddAsync(ProgramOrder order, string resolveId, int[] links, bool torbox = false, CancellationToken cancel = default, int[] torboxLinks = null)
    {
        var answer = Submission(await CallLinksAsync("pathweft.programAdd", new { program = order.Program, name = order.Name, key = order.Key, fingerprint = order.Fingerprint, folder = order.Folder, id = resolveId, links, torbox, torbox_links = torboxLinks }, true, cancel));
        DownloadProgressWatcher.NotifyChanged();
        return answer;
    }

    /// PROG-15: links and files chosen from a finished list. Without folders it only says why it would be refused, or which folders and what of
    /// TorBox it comes to; with them it is added, unless the folders have become others.
    internal async Task<ProgramAnswer> SubmissionAddAsync(ProgramOrder o, string session, ProgramTake[] take, ProgramPlan plan, bool upload, string[] folders = null, bool keep = false, CancellationToken cancel = default, string[] torboxSources = null)
    {
        bool check = folders == null;
        var args = new { program = o.Program, name = o.Name, key = o.Key, fingerprint = o.Fingerprint, folder = o.Folder, id = session,
            take = take.Select(t => new { source = t.Source, files = t.Files, whole = t.Whole }).ToArray(), torrents = plan.Torrents ? "start" : null, start = plan.Start, subfolders = plan.Subfolders, options = plan.Options, torbox = plan.TorBox, choose_files = plan.Choose, upload, check, folders, torbox_sources = torboxSources, keep };
        object payload = plan.TorrentSelect is { } selector
            ? JsonSerializer.SerializeToNode(args).AsObject().Also("torrent_select", selector.ToJson()) : args;
        // Use the narrow method for both calls: an older service must not reinterpret an exact choice as an ordinary add.
        string method = plan.TorrentSelect == null ? "pathweft.submissionAdd" : "pathweft.submissionAddExact";
        var answer = Submission(await CallLinksAsync(method, payload, !check, cancel));
        if (!check) DownloadProgressWatcher.NotifyChanged();
        return answer;
    }

    internal async Task<ProgramAnswer> ProgramStatusAsync(string submission, string program = null, string key = null, CancellationToken cancel = default) =>
        Submission(await CallLinksAsync("pathweft.programStatus", new { submission, program, key }, false, cancel));

    internal async Task<ProgramAnswer> ProgramChangeAsync(string submission, string action, int[] files, CancellationToken cancel = default) =>
        Submission(await CallLinksAsync("pathweft.programChange", new { submission, action, files }, true, cancel));

    /// PROG-15, PROG-19: which files of a link are fetched.
    internal async Task<ProgramAnswer> ProgramTakeAsync(string submission, ProgramTake[] take, CancellationToken cancel = default) =>
        Submission(await CallLinksAsync("pathweft.programTake", new { submission, take = take.Select(t => new { source = t.Source, files = t.Files }).ToArray() }, true, cancel));

    /// Contract 6: the downloads behind these files, or all, and which of the list are the program's own.
    internal async Task<ProgramAnswer> ProgramDownloadsAsync(string submission, int[] files, CancellationToken cancel = default) =>
        Submission(await CallLinksAsync("pathweft.programDownloads", new { submission, files }, false, cancel));

    /// Contract 6: which downloads of the list are this program's alone.
    internal async Task<string[]> ProgramOwnAsync(string program, CancellationToken cancel = default) =>
        Submission(await CallLinksAsync("pathweft.programDownloads", new { program }, false, cancel)).Own;

    /// Contract 6: which downloads of the list the owner and a submission have, or several submissions; their files stay.
    internal async Task<string[]> ProgramSharedAsync(CancellationToken cancel = default) =>
        Submission(await CallLinksAsync("pathweft.programDownloads", new { program = "" }, false, cancel)).Shared;

    /// These were taken off the list for the program; kept: what they had written stays.
    internal async Task<ProgramAnswer> ProgramDeletedAsync(string submission, int[] files, bool kept, CancellationToken cancel = default) =>
        Submission(await CallLinksAsync("pathweft.programDeleted", new { submission, files, kept }, true, cancel));

    /// The options a job hands over with its file, and with `change` these set first.
    internal async Task<Dictionary<string, string>> JobOptionsAsync(string id, Dictionary<string, string> change = null, CancellationToken cancel = default) =>
        (await CallLinksAsync("pathweft.jobOptions", new { id, options = change }, change != null, cancel)).EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.Array ? string.Join("\n", p.Value.EnumerateArray().Select(v => v.ToString())) : p.Value.ToString());
}
