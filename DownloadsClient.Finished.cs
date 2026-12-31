using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace FileExplorer;

/// A file that finished downloading (DL-39). `Path`: the file itself, which can have another name than the torrent that it is all of; null
/// for several files told as one, and from an older service.
internal sealed record FinishedDownload(DateTimeOffset Time, string Name, long Size, string Dir, string Id = null, string Path = null)
{
    /// TORR-10: the torrent that TorBox fetched it of, while the service knows it.
    internal string Set { get; init; }

    static readonly TimeSpan Together = TimeSpan.FromMinutes(5);

    /// TORR-09: files of one torrent that finished one soon after the other are told as one.
    internal static FinishedDownload[] Grouped(IEnumerable<FinishedDownload> all)
    {
        var told = new List<List<FinishedDownload>>();
        var last = new Dictionary<string, List<FinishedDownload>>(StringComparer.Ordinal);
        foreach (var f in all.OrderBy(f => f.Time))
        {
            if (!DownloadFileId.TryParse(f.Id, out string gid, out _)) gid = f.Set;
            if (gid == null) { told.Add([f]); continue; }
            if (last.TryGetValue(gid, out var group) && f.Time - group[^1].Time <= Together) { group.Add(f); continue; }
            told.Add(last[gid] = [f]);
        }
        return [.. told.Select(g => g.Count == 1 ? g[0] : new FinishedDownload(g[^1].Time, $"{g.Count:N0} files of a torrent", g.Sum(f => f.Size), CommonFolder(g.Select(f => f.Dir)), g[0].Id)).OrderBy(f => f.Time)];
    }

    /// The folder all of these are in; the first one when they have none in common.
    internal static string CommonFolder(IEnumerable<string> folders)
    {
        string first = null, common = null;
        foreach (string folder in folders)
        {
            first ??= folder;
            if (common == null) { common = folder; continue; }
            while (!string.IsNullOrEmpty(common) && !DownloadsClient.WithSeparator(folder).StartsWith(DownloadsClient.WithSeparator(common), StringComparison.OrdinalIgnoreCase)) common = System.IO.Path.GetDirectoryName(common);
            if (string.IsNullOrEmpty(common)) return first;
        }
        return common ?? "";
    }
}

internal sealed partial class DownloadsClient
{
    internal static FinishedDownload ReadFinished(JsonElement f) => new(DateTimeOffset.FromUnixTimeSeconds(ParseLong(f, "time")), Str(f, "name") ?? "", ParseLong(f, "size"), Str(f, "dir") ?? "", Str(f, "id"), Str(f, "path")?.Replace('/', '\\'));

    /// What finished since then, the oldest first; null when the service gives no answer. It is not started for this.
    internal async Task<FinishedDownload[]> FinishedAsync(DateTimeOffset since, CancellationToken cancel = default)
    {
        try
        {
            var args = new { since = Math.Max(0, since.ToUnixTimeSeconds()) };
            JsonElement answer;
#if DEBUG
            if (ResolverOverrideForVerification != null) answer = await ResolverOverrideForVerification("pathweft.finished", args);
            else
#endif
            {
                int port = ResolverPort();
                if (port == 0 || ReadRpcInfo() is not { } info) return null;
                answer = (await CallRawAsync(port, info.Secret, "pathweft.finished", [args], cancel)).Value;
            }
            FinishedDownload[] all = [.. answer.GetProperty("finished").EnumerateArray().Select(ReadFinished)];
            if (all.Count(f => !DownloadFileId.TryParse(f.Id, out _, out _)) < 2) return all;
            var sets = (await ReadJobsAsync([], [], cancel)).Sets;
            return [.. all.Select(f => f.Id != null && sets.TryGetValue(f.Id, out var of) ? f with { Set = "torbox:" + of.Set.Id } : f)];
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidOperationException or KeyNotFoundException or OperationCanceledException) { return null; }
    }
}
