using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

/// Who submits what (PROG-03). Program: the allowed program's id, empty for one without a key.
internal sealed record ProgramOrder(string Program, string Name, string Key, string Fingerprint, string Folder);

/// A link that is taken, by its source, and of a torrent or a link list the numbers of its files.
internal sealed record ProgramTake(string Source, int[] Files);

/// How the files of a submission are added: torrents behind links are started, each package gets a folder; Start is now, next or paused.
internal sealed record ProgramPlan(bool Torrents, string Start, bool Subfolders, Dictionary<string, string> Options);

/// What the service says about a submission: its record, or why it refused.
internal sealed record ProgramAnswer(JsonObject Submission, string Refused, string Message, JsonNode Errors, bool Repeated = false)
{
    /// The allowed program it belongs to; empty when it was made without a key.
    internal string Program => (string)Submission?["program"] ?? "";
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
        return new(submission, (string)o["refused"], (string)o["message"], errors, (bool?)o["repeated"] == true);
    }

    static object Args(ProgramOrder o, string id = null, int[] links = null) => new { program = o.Program, name = o.Name, key = o.Key, fingerprint = o.Fingerprint, folder = o.Folder, id, links };

    /// The submission this order was given for before; neither a submission nor a refusal when there is none.
    internal async Task<ProgramAnswer> ProgramFindAsync(ProgramOrder order, CancellationToken cancel = default) =>
        Submission(await CallLinksAsync("pathweft.programFind", Args(order), false, cancel));

    internal async Task<ProgramAnswer> ProgramAddAsync(ProgramOrder order, string resolveId, int[] links, CancellationToken cancel = default)
    {
        var answer = Submission(await CallLinksAsync("pathweft.programAdd", Args(order, resolveId, links), true, cancel));
        DownloadProgressWatcher.NotifyChanged();
        return answer;
    }

    /// PROG-15: links and files chosen from a finished list. check: only says why it would be refused, if so.
    internal async Task<ProgramAnswer> SubmissionAddAsync(ProgramOrder o, string session, ProgramTake[] take, ProgramPlan plan, bool upload, bool check, CancellationToken cancel = default)
    {
        var answer = Submission(await CallLinksAsync("pathweft.submissionAdd", new { program = o.Program, name = o.Name, key = o.Key, fingerprint = o.Fingerprint, folder = o.Folder, id = session,
            take = take.Select(t => new { source = t.Source, files = t.Files }).ToArray(), torrents = plan.Torrents ? "start" : null, start = plan.Start, subfolders = plan.Subfolders, options = plan.Options, upload, check }, !check, cancel));
        if (!check) DownloadProgressWatcher.NotifyChanged();
        return answer;
    }

    internal async Task<ProgramAnswer> ProgramStatusAsync(string submission, string program = null, string key = null, CancellationToken cancel = default) =>
        Submission(await CallLinksAsync("pathweft.programStatus", new { submission, program, key }, false, cancel));

    internal async Task<ProgramAnswer> ProgramChangeAsync(string submission, string action, int[] files, CancellationToken cancel = default) =>
        Submission(await CallLinksAsync("pathweft.programChange", new { submission, action, files }, true, cancel));
}
