// LN-24 (docs/LENOVO.md): Lenovo warranty lookup over HTTPS (pcsupport.lenovo.com, or newsupport.lenovo.com.cn for
// machines sold in China). No redirect to another host, 10 s limit, serial number never logged or placed in exceptions.
// Ported from Lenovo Legion Toolkit (ab16eb1b, Lib/Utils/Warranty/WarrantyChecker.cs).
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer.Thermals;

internal enum WarrantyOutcome { Found, NotFound, NoConnection, MissingAnswer }

internal sealed record WarrantyResult(WarrantyOutcome Outcome, DateTime? Start, DateTime? End, string Message);

internal static class LenovoWarranty
{
    internal const string GlobalHost = "pcsupport.lenovo.com";
    internal const string ChinaHost = "newsupport.lenovo.com.cn";
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    static readonly string[] ChinaProducts = ["笔记本标准服务", "消费笔记本二年全面保修送修", "Lenovo Care 智"];
    static readonly string[] ChinaExcluded = ["综合软件支持", "7*24技术支持服务", "一年一次到店体检", "专属人工 ", "硬盘不回收"];

    /// The model names Lenovo sells only in China (the toolkit's list). The language of Windows says nothing about the machine.
    internal static bool IsChineseMachine(string model) =>
        new[] { "R7000", "R9000", "Y7000", "Y9000" }.Any(m => (model ?? "").Contains(m, StringComparison.OrdinalIgnoreCase));

    /// Built locally from the machine type; never taken from the server's answer (LN-24).
    internal static Uri SupportPageUri(string machineType, bool china)
    {
        if (china) return new Uri($"https://{ChinaHost}/deviceGuarantee.html?fromsource=deviceGuarantee");
        string safe = string.IsNullOrWhiteSpace(machineType) ? "" : Uri.EscapeDataString(machineType.Trim());
        return safe.Length > 0 ? new Uri($"https://{GlobalHost}/products/{safe}") : new Uri($"https://{GlobalHost}/");
    }

    internal static async Task<WarrantyResult> LookupAsync(string serialNumber, string machineType, bool china, HttpMessageHandler handler = null, CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(serialNumber))
            return new(WarrantyOutcome.NotFound, null, null, "No serial number is available on this PC.");

        bool ownHandler = handler == null;
        handler ??= new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler, disposeHandler: ownHandler) { Timeout = Timeout };
        try
        {
            return china
                ? await LookupChinaAsync(client, serialNumber.Trim(), cancel).ConfigureAwait(false)
                : await LookupGlobalAsync(client, serialNumber.Trim(), (machineType ?? "").Trim(), cancel).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return new(WarrantyOutcome.NoConnection, null, null, "Could not connect to Lenovo's warranty service.");
        }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
        {
            return new(WarrantyOutcome.NoConnection, null, null, "Lenovo's warranty service did not answer within 10 seconds.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) // not JSON, or JSON of another shape
        {
            return new(WarrantyOutcome.MissingAnswer, null, null, "Lenovo's warranty service returned an unreadable answer.");
        }
    }

    static async Task<WarrantyResult> LookupGlobalAsync(HttpClient client, string serialNumber, string machineType, CancellationToken cancel)
    {
        var startUri = new Uri($"https://{GlobalHost}/dk/en/api/v4/upsell/redport/getIbaseInfo");
        string payload = JsonSerializer.Serialize(new { serialNumber, machineType });
        using var response = await SendSameHostAsync(client, GlobalHost, () => new HttpRequestMessage(HttpMethod.Post, startUri)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        }, cancel).ConfigureAwait(false);

        if (response == null)
            return new(WarrantyOutcome.MissingAnswer, null, null, "Lenovo's warranty service redirected to another host.");
        if (!response.IsSuccessStatusCode)
            return new(WarrantyOutcome.MissingAnswer, null, null, $"Lenovo's warranty service returned HTTP {(int)response.StatusCode}.");

        string body = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(body))
            return new(WarrantyOutcome.MissingAnswer, null, null, "Lenovo's warranty service returned an empty answer.");

        var node = JsonNode.Parse(body);
        if (node is not JsonObject obj || obj["code"] is not JsonValue codeVal || !codeVal.TryGetValue<int>(out int code))
            return new(WarrantyOutcome.MissingAnswer, null, null, "Lenovo's warranty service returned an unexpected answer.");
        if (code != 0)
            return new(WarrantyOutcome.NotFound, null, null, "No warranty was found for this laptop.");

        var all = Enumerable.Concat(
            obj["data"]?["baseWarranties"] as JsonArray ?? [],
            obj["data"]?["upgradeWarranties"] as JsonArray ?? []).OfType<JsonObject>().ToArray();

        var starts = all.Select(w => ParseDate(w["startDate"]?.ToString())).Where(d => d.HasValue).Select(d => d!.Value).ToArray();
        var ends = all.Select(w => ParseDate(w["endDate"]?.ToString())).Where(d => d.HasValue).Select(d => d!.Value).ToArray();
        if (starts.Length == 0 && ends.Length == 0)
            return new(WarrantyOutcome.NotFound, null, null, "No warranty was found for this laptop.");

        return new(WarrantyOutcome.Found, starts.Length > 0 ? starts.Min() : null, ends.Length > 0 ? ends.Max() : null, null);
    }

    static async Task<WarrantyResult> LookupChinaAsync(HttpClient client, string serialNumber, CancellationToken cancel)
    {
        var startUri = new Uri($"https://{ChinaHost}/api/drive/{Uri.EscapeDataString(serialNumber)}/drivewarrantyinfo");
        using var response = await SendSameHostAsync(client, ChinaHost, () => new HttpRequestMessage(HttpMethod.Get, startUri), cancel).ConfigureAwait(false);

        if (response == null)
            return new(WarrantyOutcome.MissingAnswer, null, null, "Lenovo's warranty service redirected to another host.");
        if (!response.IsSuccessStatusCode)
            return new(WarrantyOutcome.MissingAnswer, null, null, $"Lenovo's warranty service returned HTTP {(int)response.StatusCode}.");

        string body = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(body))
            return new(WarrantyOutcome.MissingAnswer, null, null, "Lenovo's warranty service returned an empty answer.");

        var node = JsonNode.Parse(body);
        var data = node?["data"] as JsonObject;
        if (data == null)
            return new(WarrantyOutcome.NotFound, null, null, "No warranty was found for this laptop.");

        var detail = data["detailinfo"] as JsonObject;
        var items = Enumerable.Empty<JsonObject>()
            .Concat((data["baseinfo"] as JsonArray ?? []).OfType<JsonObject>())
            .Concat((detail?["warranty"] as JsonArray ?? []).OfType<JsonObject>())
            .Concat((detail?["other"] as JsonArray ?? []).OfType<JsonObject>())
            .Concat((detail?["onsite"] as JsonArray ?? []).OfType<JsonObject>())
            .ToArray();

        DateTime? start = items
            .Where(w => string.Equals(w["ServiceProductName"]?.ToString(), ChinaProducts[0], StringComparison.Ordinal))
            .Select(w => ParseDate(w["StartDate"]?.ToString()))
            .Where(d => d.HasValue)
            .Select(d => d!.Value)
            .DefaultIfEmpty()
            .Min();
        if (start == default) start = null;

        var ends = items
            .Where(w =>
            {
                string name = w["ServiceProductName"]?.ToString() ?? "";
                return name.Length > 0
                    && ChinaProducts.Skip(1).Any(p => name.Contains(p, StringComparison.Ordinal))
                    && !ChinaExcluded.Any(ex => name.Contains(ex, StringComparison.Ordinal));
            })
            .Select(w => ParseDate(w["EndDate"]?.ToString()))
            .Where(d => d.HasValue)
            .Select(d => d!.Value)
            .ToArray();
        DateTime? end = ends.Length > 0 ? ends.Max() : null;

        if (start == null && end == null)
            return new(WarrantyOutcome.NotFound, null, null, "No warranty was found for this laptop.");

        return new(WarrantyOutcome.Found, start, end, null);
    }

    static async Task<HttpResponseMessage> SendSameHostAsync(HttpClient client, string expectedHost, Func<HttpRequestMessage> build, CancellationToken cancel)
    {
        Uri current = null;
        for (int hops = 0; hops < 4; hops++)
        {
            using var req = build();
            if (current != null) req.RequestUri = current;
            var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, cancel).ConfigureAwait(false);
            if ((int)resp.StatusCode is not (301 or 302 or 303 or 307 or 308))
                return resp;
            var location = resp.Headers.Location;
            resp.Dispose();
            if (location == null) return null;
            var next = location.IsAbsoluteUri ? location : new Uri(req.RequestUri!, location);
            if (!string.Equals(next.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(next.Host, expectedHost, StringComparison.OrdinalIgnoreCase))
                return null;
            current = next;
        }
        return null;
    }

    static DateTime? ParseDate(string text) =>
        !string.IsNullOrWhiteSpace(text) && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.Date : null;
}
