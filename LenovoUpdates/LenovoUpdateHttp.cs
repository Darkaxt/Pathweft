using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Xml;

namespace FileExplorer;

// LN-19, LN-22 (docs/LENOVO.md): HTTPS lenovo.com-only HTTP client with manual redirects (max 5),
// 8 MB size cap for catalogues/packages, and DTD-prohibited XML loading.
internal static class LenovoUpdateHttp
{
    internal const int MaxCatalogBytes = 8 * 1024 * 1024;
    internal const int MaxRedirects = 5;
    static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(30);

    internal static bool IsAllowedUrl(string url, out Uri uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)) return false;
        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        string host = parsed.Host;
        if (!host.Equals("lenovo.com", StringComparison.OrdinalIgnoreCase)
            && !host.EndsWith(".lenovo.com", StringComparison.OrdinalIgnoreCase))
            return false;
        uri = parsed;
        return true;
    }

    internal static HttpClient CreateClient(HttpMessageHandler handler = null)
    {
        HttpMessageHandler actual = handler ?? new HttpClientHandler { AllowAutoRedirect = false };
        var client = new HttpClient(actual, disposeHandler: handler == null)
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        return client;
    }

    internal static async Task<HttpResponseMessage> SendGetAsync(
        HttpClient client,
        string url,
        CancellationToken cancel,
        string referrer = null)
    {
        if (!IsAllowedUrl(url, out var current))
            throw new LenovoCatalogException(LenovoCatalogErrorKind.Unreadable, "Address is not on lenovo.com over HTTPS.");

        for (int hops = 0; hops <= MaxRedirects; hops++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, current);
            if (!string.IsNullOrEmpty(referrer) && Uri.TryCreate(referrer, UriKind.Absolute, out var refUri))
                req.Headers.Referrer = refUri;

            HttpResponseMessage resp;
            try
            {
                resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new LenovoCatalogException(LenovoCatalogErrorKind.NoConnection, "Could not reach Lenovo's server.", ex);
            }
            catch (OperationCanceledException ex) when (!cancel.IsCancellationRequested)
            {
                throw new LenovoCatalogException(LenovoCatalogErrorKind.NoConnection, "Lenovo's server did not answer in time.", ex);
            }

            if (IsRedirect(resp.StatusCode))
            {
                var loc = resp.Headers.Location;
                resp.Dispose();
                if (loc == null)
                    throw new LenovoCatalogException(LenovoCatalogErrorKind.Unreadable, "Redirect without a target address.");
                var next = loc.IsAbsoluteUri ? loc : new Uri(current, loc);
                if (!IsAllowedUrl(next.AbsoluteUri, out var allowedNext))
                    throw new LenovoCatalogException(LenovoCatalogErrorKind.Unreadable, "Redirected outside lenovo.com.");
                if (hops == MaxRedirects)
                    throw new LenovoCatalogException(LenovoCatalogErrorKind.Unreadable, "Too many redirects.");
                current = allowedNext;
                continue;
            }

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                resp.Dispose();
                throw new LenovoCatalogException(LenovoCatalogErrorKind.NotFound, "Lenovo's server does not have this file.");
            }

            if (!resp.IsSuccessStatusCode)
            {
                int code = (int)resp.StatusCode;
                resp.Dispose();
                throw new LenovoCatalogException(LenovoCatalogErrorKind.Unreadable, $"Lenovo's server returned HTTP {code}.");
            }

            return resp;
        }

        throw new LenovoCatalogException(LenovoCatalogErrorKind.Unreadable, "Too many redirects.");
    }

    internal static async Task<string> GetStringCappedAsync(
        HttpClient client,
        string url,
        CancellationToken cancel,
        string referrer = null,
        int maxBytes = MaxCatalogBytes)
    {
        using var resp = await SendGetAsync(client, url, cancel, referrer).ConfigureAwait(false);
        if (resp.Content.Headers.ContentLength is long len && len > maxBytes)
            throw new LenovoCatalogException(LenovoCatalogErrorKind.Unreadable, "Lenovo's answer is larger than Pathweft reads.");

        await using var stream = await resp.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16384];
        int total = 0;
        while (true)
        {
            int read = await ReadAsync(stream, buffer, cancel).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
                throw new LenovoCatalogException(LenovoCatalogErrorKind.Unreadable, "Lenovo's answer is larger than Pathweft reads.");
            ms.Write(buffer, 0, read);
        }
        // Lenovo's catalogue and package files start with a byte order mark, which the XML reader refuses as text.
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length).TrimStart('\uFEFF');
    }

    /// One read of an answer's body: HttpClient's own limit ends with the headers, so a connection that goes quiet is given up here.
    internal static async Task<int> ReadAsync(Stream stream, byte[] buffer, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(StallLimit);
        try { return await stream.ReadAsync(buffer, limit.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or HttpRequestException || ex is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new LenovoCatalogException(LenovoCatalogErrorKind.NoConnection, "The connection to Lenovo's server was lost.", ex);
        }
    }

    internal static XmlDocument LoadXmlSafe(string xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        using var sr = new StringReader(xml);
        using var reader = XmlReader.Create(sr, settings);
        var doc = new XmlDocument { XmlResolver = null };
        doc.Load(reader);
        return doc;
    }

    static bool IsRedirect(HttpStatusCode code) => code is
        HttpStatusCode.MovedPermanently or
        HttpStatusCode.Found or
        HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or
        HttpStatusCode.PermanentRedirect;
}
