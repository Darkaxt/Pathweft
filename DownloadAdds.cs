using System.IO;

namespace FileExplorer;

/// What an add did: the ids the service gave, each source it refused, whether an outcome is unknown, and how many ids could be read back.
internal sealed record DownloadAddResult(int Expected, List<string> Gids, List<(string Source, string Error)> Errors, bool Unknown, int Verified)
{
    /// Confirmed = read back; Accepted = the service took it, not read back; Partly applied; Unknown; Not applied (DL-08).
    internal string State => Gids.Count == Expected && Errors.Count == 0 ? (Verified == Gids.Count ? "Confirmed" : "Accepted")
        : Gids.Count > 0 ? "Partly applied" : Unknown ? "Unknown" : "Not applied";

    /// named: whether each error says which link or file it is about.
    internal string Detail(bool named, string into = "")
    {
        string errors = string.Join("; ", Errors.Select(e => named ? e.Source + ": " + e.Error : e.Error));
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

// DL-05, DL-08, DL-10, DL-11: the one way links and a .torrent or .metalink file are added, for the menus, the Downloads view and MCP.
internal static class DownloadAdds
{
    internal static async Task<DownloadAddResult> AddAsync(DownloadsClient client, IReadOnlyCollection<string> urls, string torrent, Dictionary<string, string> options, bool readBack, CancellationToken cancel = default)
    {
        var gids = new List<string>();
        var errors = new List<(string, string)>();
        bool unknown = false;
        async Task Add(string source, Func<Task<string>> add)
        {
            try
            {
                string gid = await add();
                if (!string.IsNullOrEmpty(gid)) gids.Add(gid);
                else errors.Add((source, client.LastError ?? "no id returned"));
            }
            catch (DownloadUncertainOutcomeException ex) { unknown = true; errors.Add((source, ex.Message)); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException or UnauthorizedAccessException) { errors.Add((source, ex.Message)); }
        }
        foreach (string url in urls) await Add(url, () => client.AddUriAsync(url, options, cancel));
        if (torrent != null) await Add(torrent, () => client.AddTorrentFileAsync(torrent, options, cancel));
        int verified = 0;
        if (readBack)
            foreach (string gid in gids)
                if (await client.TellStatusAsync(gid, cancel) != null) verified++;
        if (gids.Count > 0) DownloadProgressWatcher.NotifyChanged();
        return new(urls.Count + (torrent != null ? 1 : 0), gids, errors, unknown, verified);
    }
}
