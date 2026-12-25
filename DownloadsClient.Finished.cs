using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace FileExplorer;

/// A file that finished downloading (DL-39).
internal sealed record FinishedDownload(DateTimeOffset Time, string Name, long Size, string Dir);

internal sealed partial class DownloadsClient
{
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
            return [.. answer.GetProperty("finished").EnumerateArray().Select(f => new FinishedDownload(DateTimeOffset.FromUnixTimeSeconds(ParseLong(f, "time")), Str(f, "name") ?? "", ParseLong(f, "size"), Str(f, "dir") ?? ""))];
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidOperationException or KeyNotFoundException or OperationCanceledException) { return null; }
    }
}
