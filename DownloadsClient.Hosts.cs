using System.IO;
using System.Text.Json;

namespace FileExplorer;

/// A CAPTCHA a file host asks for before a download (HOST-05). Kind: recaptcha2, recaptcha3, hcaptcha, turnstile, image or text.
internal sealed record CaptchaAsk(string Id, string Job, string Host, string File, string Kind, string SiteKey, string Page, string Action, bool Invisible, string ImageData, string Text = null);

/// One file host the downloads service knows (HOST-03). Origin: built-in, folder or update; Script: a host file rather than built into the service; Sites: how many sites one file stands for (HOST-08).
internal sealed record DownloadHost(string Id, string Name, int Version, string Origin, bool Script, string Problem, int Sites = 1);

// HOST-03, HOST-05 (docs/DOWNLOADS-HOSTS.md): the service's calls for file hosts and their CAPTCHAs.
internal sealed partial class DownloadsClient
{
    internal const string CaptchaNote = "Answer the CAPTCHA", CheckNote = "Checking";

    /// The CAPTCHAs that wait for an answer, the first one first; null when the service does not answer.
    internal async Task<CaptchaAsk[]> CaptchasAsync(CancellationToken cancel = default)
    {
        try
        {
            var r = await CallOptionsRpcAsync("pathweft.captchas", null, cancel);
            var asks = r.EnumerateArray().Select(c => new CaptchaAsk(Str(c, "id"), Str(c, "job"), Str(c, "name"), Str(c, "file") ?? "", Str(c, "kind"), Str(c, "siteKey"), Str(c, "page"), Str(c, "action"),
                c.TryGetProperty("invisible", out var i) && i.ValueKind == JsonValueKind.True, Str(c, "imageData"), Str(c, "text"))).ToArray();
            return asks.Any(a => string.IsNullOrEmpty(a.Id) || string.IsNullOrEmpty(a.Kind)) ? null : asks;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException) { return null; }
    }

    /// HOST-14: those the user has to answer. Cloudflare's checks run out of sight first and come here only when they need a click.
    internal Task<CaptchaAsk[]> CaptchasForUserAsync() => Preview.CaptchaQuiet.ReadForUserAsync(this);

    internal async Task<bool> AnswerCaptchaAsync(string id, string answer) =>
        (await CallOptionsRpcAsync("pathweft.captchaAnswer", new { id, answer }, CancellationToken.None)).GetProperty("accepted").GetBoolean();

    /// False: it was answered or replaced meanwhile, and nothing has changed.
    internal async Task<bool> CancelCaptchaAsync(string id) =>
        (await CallOptionsRpcAsync("pathweft.captchaCancel", new { id }, CancellationToken.None)).TryGetProperty("cancelled", out var done) && done.ValueKind == JsonValueKind.True;

    internal async Task<DownloadHost[]> HostsAsync(CancellationToken cancel = default) =>
        [.. (await CallOptionsRpcAsync("pathweft.hosts", null, cancel)).EnumerateArray().Select(h =>
            new DownloadHost(Str(h, "id"), Str(h, "name"), (int)ParseLong(h, "version"), Str(h, "origin"), Str(h, "kind") == "script", Str(h, "problem"), (int)Math.Max(1, ParseLong(h, "sites"))))];

    /// How many host files changed.
    internal async Task<int> UpdateHostsAsync(CancellationToken cancel = default) => (int)ParseLong(await CallOptionsRpcAsync("pathweft.updateHosts", null, cancel), "updated");
}
