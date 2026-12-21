// THERM-54 (docs/THERMALS-COOLER.md): Official Flydigi and THRM GitHub firmware catalogue, redirect/host validation,
// and SHA-256 verification. Ported from THRM (https://github.com/TIANLI0/THRM, commit 695dfb5, internal/fwupdate/catalog.go
// and internal/coreapp/firmware_update.go; MIT).
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pathweft.Hardware.Cooler;

internal sealed record CoolerFirmwareEntry(
    string Id, string Source, string DeviceCode, string Version, string Name, string Info, string Date,
    string Url, string Sha256, bool Unverified);

internal sealed record CoolerFirmwareHttpResponse(int StatusCode, Uri RedirectLocation, byte[] Body);

internal interface ICoolerFirmwareHttp
{
    Task<CoolerFirmwareHttpResponse> SendAsync(HttpRequestMessage request, int maxBytes, CancellationToken cancel);
}

internal sealed class RealCoolerFirmwareHttp : ICoolerFirmwareHttp
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public async Task<CoolerFirmwareHttpResponse> SendAsync(HttpRequestMessage request, int maxBytes, CancellationToken cancel)
    {
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        Uri location = response.Headers.Location;
        if (IsRedirect((int)response.StatusCode))
            return new((int)response.StatusCode, location, []);

        using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16384];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer, cancel).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > maxBytes) throw new InvalidOperationException($"Downloaded firmware exceeds the {maxBytes} byte limit.");
            ms.Write(buffer, 0, read);
        }
        return new((int)response.StatusCode, null, ms.ToArray());
    }

    internal static bool IsRedirect(int statusCode)
        => statusCode is (int)HttpStatusCode.MovedPermanently or (int)HttpStatusCode.Found
            or (int)HttpStatusCode.SeeOther or (int)HttpStatusCode.TemporaryRedirect or 308;
}

internal sealed class CoolerFirmwareCatalog
{
    internal const string SourceOfficial = "official";
    internal const string SourceCustom = "custom";
    internal const string OfficialEndpoint = "https://api.flydigi.com/pc/Update/firmware";
    internal const string CustomBaseUrl = "https://raw.githubusercontent.com/TIANLI0/THRM/main/firmware";
    private const string OfficialDomain = "flydigi.com";
    private const int MaxRedirects = 5;

    private readonly ICoolerFirmwareHttp http;
    private readonly TimeSpan perRequestTimeout;
    private readonly TimeSpan catalogTimeout;
    private readonly TimeSpan downloadTimeout;

    public CoolerFirmwareCatalog(ICoolerFirmwareHttp http = null, TimeSpan? perRequestTimeout = null,
        TimeSpan? catalogTimeout = null, TimeSpan? downloadTimeout = null)
    {
        this.http = http ?? new RealCoolerFirmwareHttp();
        this.perRequestTimeout = perRequestTimeout ?? TimeSpan.FromSeconds(10);
        this.catalogTimeout = catalogTimeout ?? TimeSpan.FromSeconds(10);
        this.downloadTimeout = downloadTimeout ?? TimeSpan.FromSeconds(60);
    }

    internal static string DeviceCodeFromProduct(ushort productId) => productId switch
    {
        0x1001 => "bs2",
        0x1002 => "bs2pro",
        0x1003 => "bs3",
        0x1004 => "bs3pro",
        _ => "",
    };

    internal static string DeviceCodeFromModel(string model)
    {
        if (string.IsNullOrWhiteSpace(model)) return "";
        if (model.Contains("BS3PRO", StringComparison.OrdinalIgnoreCase) || model.Contains("BS3 PRO", StringComparison.OrdinalIgnoreCase)) return "bs3pro";
        if (model.Contains("BS2PRO", StringComparison.OrdinalIgnoreCase) || model.Contains("BS2 PRO", StringComparison.OrdinalIgnoreCase)) return "bs2pro";
        if (model.Contains("BS3", StringComparison.OrdinalIgnoreCase)) return "bs3";
        if (model.Contains("BS2", StringComparison.OrdinalIgnoreCase)) return "bs2";
        return "";
    }

    internal static string ResolveDeviceCode(ushort productId, string model)
    {
        string code = DeviceCodeFromProduct(productId);
        return code.Length > 0 ? code : DeviceCodeFromModel(model);
    }

    internal static void ValidateUrl(string source, string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl) || !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
            throw new InvalidOperationException("Firmware download URL is invalid.");

        string host = uri.Host.ToLowerInvariant();
        if (source == SourceOfficial)
        {
            if (uri.Scheme is not ("http" or "https"))
                throw new InvalidOperationException($"Unsupported official firmware URL scheme: {uri.Scheme}.");
            if (host != OfficialDomain && !host.EndsWith("." + OfficialDomain, StringComparison.Ordinal))
                throw new InvalidOperationException($"Official firmware URL host is not under {OfficialDomain}: {host}.");
            return;
        }
        if (source == SourceCustom)
        {
            string normalized = uri.AbsoluteUri;
            if (!normalized.StartsWith(CustomBaseUrl + "/", StringComparison.Ordinal)
                || uri.AbsolutePath.Contains("..", StringComparison.Ordinal)
                || rawUrl.Contains("..", StringComparison.Ordinal))
                throw new InvalidOperationException("Custom firmware URL is outside the THRM repository firmware path.");
            return;
        }
        throw new InvalidOperationException($"Unknown firmware source: {source}.");
    }

    internal static bool IsSha256Hex(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length != 64) return false;
        foreach (char c in value)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    internal static void VerifySha256(byte[] data, string expectedHex)
    {
        string want = (expectedHex ?? "").Trim().ToLowerInvariant();
        if (!IsSha256Hex(want)) throw new InvalidOperationException("Firmware entry is missing a valid SHA-256 digest.");
        string actual = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        if (!string.Equals(actual, want, StringComparison.Ordinal))
            throw new InvalidOperationException($"Firmware SHA-256 mismatch: expected {want}, got {actual}.");
    }

    internal async Task<List<CoolerFirmwareEntry>> ListAsync(string deviceCode, int thrmVersion, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(deviceCode))
            throw new InvalidOperationException("Cannot identify the cooler model; connect the cooler first.");

        using var overall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        overall.CancelAfter(catalogTimeout);

        async Task<CoolerFirmwareEntry> TryOfficialAsync()
        {
            try { return await FetchOfficialAsync(deviceCode, overall.Token).ConfigureAwait(false); }
            catch { return null; }
        }
        async Task<List<CoolerFirmwareEntry>> TryCustomAsync()
        {
            try { return await FetchCustomAsync(deviceCode, overall.Token).ConfigureAwait(false); }
            catch { return []; }
        }

        var officialTask = TryOfficialAsync();
        var customTask = TryCustomAsync();
        await Task.WhenAll(officialTask, customTask).ConfigureAwait(false);

        var official = officialTask.Result;
        var custom = customTask.Result;
        var entries = new List<CoolerFirmwareEntry>();
        if (thrmVersion > 0)
        {
            entries.AddRange(custom);
            if (official != null) entries.Add(official);
        }
        else
        {
            if (official != null) entries.Add(official);
            entries.AddRange(custom);
        }

        if (entries.Count == 0) throw new InvalidOperationException("No firmware available.");
        return entries;
    }

    internal async Task<CoolerFirmwareEntry> FetchOfficialAsync(string deviceCode, CancellationToken cancel)
    {
        string payload = JsonSerializer.Serialize(new { device_code = deviceCode, device_id = 0, app_version = "", main_chip = "0.0.1.0" });
        var resp = await SendWithRedirectsAsync(HttpMethod.Post, OfficialEndpoint, SourceOfficial,
            () => new StringContent(payload, Encoding.UTF8, "application/json"), 512 * 1024, cancel).ConfigureAwait(false);
        if (resp.StatusCode != 200) throw new InvalidOperationException($"Official firmware server returned HTTP {resp.StatusCode}.");

        using var doc = JsonDocument.Parse(resp.Body);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("chip_list", out var chips) || chips.ValueKind != JsonValueKind.Object
            || !chips.TryGetProperty("main_chip", out var main) || main.ValueKind != JsonValueKind.Object)
            return null;

        string url = main.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
        if (string.IsNullOrWhiteSpace(url)) return null;
        ValidateUrl(SourceOfficial, url);

        string version = main.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        string info = main.TryGetProperty("info", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() ?? "" : "";
        string name = $"{deviceCode.ToUpperInvariant()}_{version}";
        return new($"official:{deviceCode}:{version}", SourceOfficial, deviceCode, version, name, info, "", url.Trim(), "", Unverified: true);
    }

    internal async Task<List<CoolerFirmwareEntry>> FetchCustomAsync(string deviceCode, CancellationToken cancel)
    {
        string url = $"{CustomBaseUrl}/{deviceCode}.json";
        var resp = await SendWithRedirectsAsync(HttpMethod.Get, url, SourceCustom, null, 512 * 1024, cancel).ConfigureAwait(false);
        if (resp.StatusCode != 200) return [];

        using var doc = JsonDocument.Parse(resp.Body);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];

        var list = new List<CoolerFirmwareEntry>();
        int idx = 0;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string itemUrl = Str(item, "url");
            string sha256 = (Str(item, "sha256") ?? "").Trim().ToLowerInvariant();
            try { ValidateUrl(SourceCustom, itemUrl); }
            catch { continue; }
            if (!IsSha256Hex(sha256)) continue;

            string version = Str(item, "version") ?? "";
            string name = Str(item, "name") ?? version;
            string info = Str(item, "info") ?? "";
            string date = Str(item, "date") ?? "";
            list.Add(new($"custom:{deviceCode}:{idx++}:{version}", SourceCustom, deviceCode, version, name, info, date,
                itemUrl.Trim(), sha256, Unverified: false));
        }
        return list;
    }

    internal async Task<byte[]> DownloadAndVerifyAsync(CoolerFirmwareEntry entry, CancellationToken cancel)
    {
        ValidateUrl(entry.Source, entry.Url);
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        overall.CancelAfter(downloadTimeout);

        var resp = await SendWithRedirectsAsync(HttpMethod.Get, entry.Url, entry.Source, null,
            CoolerFirmwareImage.MaxDownloadBytes, overall.Token, hopFactor: 2).ConfigureAwait(false);
        if (resp.StatusCode != 200) throw new InvalidOperationException($"Firmware download failed with HTTP {resp.StatusCode}.");
        if (resp.Body == null || resp.Body.Length == 0) throw new InvalidOperationException("Downloaded firmware is empty.");
        if (resp.Body.Length > CoolerFirmwareImage.MaxDownloadBytes)
            throw new InvalidOperationException($"Downloaded firmware exceeds the {CoolerFirmwareImage.MaxDownloadBytes} byte limit.");

        if (entry.Source == SourceCustom) VerifySha256(resp.Body, entry.Sha256);
        return resp.Body;
    }

    private async Task<CoolerFirmwareHttpResponse> SendWithRedirectsAsync(HttpMethod method, string url, string source,
        Func<HttpContent> contentFactory, int maxBytes, CancellationToken overallCancel, int hopFactor = 1)
    {
        ValidateUrl(source, url);
        Uri current = new(url);
        HttpMethod currentMethod = method;

        for (int hops = 0; hops <= MaxRedirects; hops++)
        {
            using var reqCancel = CancellationTokenSource.CreateLinkedTokenSource(overallCancel);
            // An image download gets twice the catalogue's per-request limit per hop (20 s by default; audit nit N13).
            reqCancel.CancelAfter(perRequestTimeout * hopFactor);

            using var req = new HttpRequestMessage(currentMethod, current);
            if (contentFactory != null && currentMethod == HttpMethod.Post) req.Content = contentFactory();

            CoolerFirmwareHttpResponse resp;
            try { resp = await http.SendAsync(req, maxBytes, reqCancel.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!overallCancel.IsCancellationRequested)
            {
                throw new TimeoutException("Firmware HTTP request timed out.");
            }

            if (!RealCoolerFirmwareHttp.IsRedirect(resp.StatusCode)) return resp;
            if (hops == MaxRedirects) throw new InvalidOperationException("Firmware download exceeded the redirect limit.");
            if (resp.RedirectLocation == null) throw new InvalidOperationException("Firmware redirect did not include a Location header.");

            Uri next = resp.RedirectLocation.IsAbsoluteUri ? resp.RedirectLocation : new Uri(current, resp.RedirectLocation);
            ValidateUrl(source, next.AbsoluteUri);
            current = next;
            if (resp.StatusCode is 301 or 302 or 303) currentMethod = HttpMethod.Get;
        }
        throw new InvalidOperationException("Firmware download exceeded the redirect limit.");
    }

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
