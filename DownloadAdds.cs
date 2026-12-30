using System.IO;

namespace FileExplorer;

/// What an add did: the ids the service gave, each source it refused, whether an outcome is unknown, and how many ids could be read back.
internal sealed record DownloadAddResult(int Expected, List<string> Gids, List<(string Source, string Error)> Errors, bool Unknown, int Verified, string AccountTrouble = null, DownloadJoin[] Torrents = null)
{
    /// Confirmed = read back; Accepted = the service took it, not read back; Partly applied; Unknown; Not applied (DL-08).
    internal string State => Gids.Count == Expected && Errors.Count == 0 ? (Verified == Gids.Count ? "Confirmed" : "Accepted")
        : Gids.Count > 0 ? "Partly applied" : Unknown ? "Unknown" : "Not applied";

    /// named: whether each error says which link or file it is about.
    internal string Detail(bool named, string into = "")
    {
        string errors = string.Join("; ", Errors.Select(e => named && e.Source.Length > 0 ? e.Source + ": " + e.Error : e.Error));
        string count = $"{Gids.Count}" + (Gids.Count == Expected ? "" : $" of {Expected}") + (Expected == 1 ? " download" : " downloads") + into;
        return State switch
        {
            "Confirmed" => $"Added {count}.",
            "Accepted" => $"The service accepted {count}; {Verified} could be read back.",
            "Partly applied" => $"Added {count}" + (Unknown ? " (some outcomes unknown)" : "") + ": " + errors,
            _ => errors,
        };
    }
}

// DL-08, DL-13: adds without the Add box (Download here, Add torrent, MCP): everything is looked at first, as in the box.
internal static class DownloadAdds
{
    /// The finished list of what the links and files lead to.
    internal static async Task<(string Id, ResolvedList List)> LookAsync(DownloadsClient client, IEnumerable<string> links, string file, string password = null, CancellationToken cancel = default, bool torbox = true, bool? lookup = null)
    {
        string id = await client.ResolveAsync(string.Join("\n", links ?? []), file == null ? [] : [file], password, cancel, torbox, lookup: lookup);
        try { return (id, await client.ResolvedAsync(id, null, cancel)); }
        catch (OperationCanceledException) { _ = client.ForgetResolveAsync(id); throw; }
    }

    /// Adds what is there; the ids are read back when asked for (DL-08).
    internal static async Task<DownloadAddResult> AddAsync(DownloadsClient client, string id, ResolvedLink[] links, string folder, bool torBox, bool plain, bool readBack, CancellationToken cancel = default)
    {
        DownloadAddResult result;
        try { result = await client.AddResolvedAsync(id, links, folder, subfolders: false, torBox, plain, cancel); }
        catch (DownloadUncertainOutcomeException ex) { return new(links.Length, [], [("", ex.Message)], true, 0); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException) { return new(links.Length, [], [("", ex.Message)], false, 0); }
        int verified = 0;
        if (readBack)
            foreach (string gid in result.Gids)
                if (await client.TellStatusAsync(gid, cancel) != null) verified++;
        return result with { Verified = verified };
    }

    /// Download here and Add torrent: the file's contents into this folder (null: the Settings folder).
    internal static async Task<DownloadAddResult> AddFileAsync(DownloadsClient client, string file, string folder)
    {
        try
        {
            var (id, list) = await LookAsync(client, null, file);
            var links = list.Links.Where(l => l.Ticked).ToArray();
            if (links.Length == 0) return new(1, [], [(file, (list.Links.Any(l => l.Wanted) ? null : list.Links.FirstOrDefault()?.Detail) ?? list.Note ?? "Nothing to download in this file")], false, 0);
            return await AddAsync(client, id, links, folder, torBox: true, plain: false, readBack: false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException) { return new(1, [], [(file, ex.Message)], false, 0); }
    }
}
