using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace FileExplorer;

internal sealed record SuspiciousRanges(string Date, string[] Ranges);

// NET-89: downloads and validates Spamhaus DROP only when the owner turns the list on.
internal static class SuspiciousList
{
    internal const string Name = "Spamhaus DROP";
    const string DefaultBaseAddress = "https://www.spamhaus.org/drop/";
    const int MaxRanges = 30_000;
    const int MaxFileBytes = 4 * 1024 * 1024;
    const int MaxRedirects = 5;
    static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(30);
    static readonly TimeSpan SuccessInterval = TimeSpan.FromHours(24);
    static readonly TimeSpan FailureInterval = TimeSpan.FromHours(1);

    // Last failed refresh (Unix seconds) so a broken network does not retry every tick.
    static long lastFailureUnix;

    static readonly (uint First, uint Last)[] ForbiddenV4 =
    [
        V4Interval(0, 0, 0, 0, 8),         // unspecified / "this" network
        V4Interval(10, 0, 0, 0, 8),        // RFC 1918 private
        V4Interval(100, 64, 0, 0, 10),     // RFC 6598 CGNAT / shared
        V4Interval(127, 0, 0, 0, 8),       // loopback
        V4Interval(169, 254, 0, 0, 16),    // link-local
        V4Interval(172, 16, 0, 0, 12),     // RFC 1918 private
        V4Interval(192, 168, 0, 0, 16),    // RFC 1918 private
        V4Interval(224, 0, 0, 0, 4),       // multicast
        V4Interval(255, 255, 255, 255, 32) // broadcast
    ];

    static readonly (UInt128 First, UInt128 Last)[] ForbiddenV6 =
    [
        V6Interval(IPAddress.IPv6None, 128),               // ::/128 unspecified
        V6Interval(IPAddress.IPv6Loopback, 128),           // ::1/128 loopback
        V6Interval(IPAddress.Parse("::ffff:0:0"), 96),     // IPv4-mapped
        V6Interval(IPAddress.Parse("fc00::"), 7),          // ULA private
        V6Interval(IPAddress.Parse("fe80::"), 10),         // link-local
        V6Interval(IPAddress.Parse("ff00::"), 8)           // multicast
    ];

    internal static SuspiciousRanges Parse(string v4, string v6)
    {
        var ranges = new List<string>();
        long? ts4 = ParseFile(v4, isV6: false, ranges);
        long? ts6 = ParseFile(v6, isV6: true, ranges);
        if (ranges.Count > MaxRanges)
            throw new InvalidDataException($"Suspicious list has more than {MaxRanges} ranges.");
        long? newest = ts4.HasValue && ts6.HasValue ? Math.Max(ts4.Value, ts6.Value) : ts4 ?? ts6;
        string date = (newest.HasValue ? DateTimeOffset.FromUnixTimeSeconds(newest.Value) : DateTimeOffset.UtcNow)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new(date, ranges.ToArray());
    }

    static long? ParseFile(string text, bool isV6, List<string> output)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException($"Suspicious list ({(isV6 ? "IPv6" : "IPv4")}) is empty.");
        int totalLines = 0, invalidLines = 0, validRanges = 0;
        long? timestamp = null;
        using var reader = new StringReader(text);
        string line;
        while ((line = reader.ReadLine()) != null)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            totalLines++;
            if (!TryParseLine(trimmed, isV6, out string cidr, out long? lineTs, out string fatalError))
            {
                if (fatalError != null) throw new InvalidDataException(fatalError);
                invalidLines++;
                continue;
            }
            if (cidr == null) // the line about the file itself
            {
                if (lineTs is > 0 and < 253_402_300_800) timestamp = Math.Max(timestamp ?? 0, lineTs.Value);
                continue;
            }
            validRanges++;
            output.Add(cidr);
            if (output.Count > MaxRanges)
                throw new InvalidDataException($"Suspicious list has more than {MaxRanges} ranges.");
        }
        if (validRanges == 0)
            throw new InvalidDataException($"Suspicious list ({(isV6 ? "IPv6" : "IPv4")}) has no valid ranges.");
        if (invalidLines * 20 > totalLines)
            throw new InvalidDataException($"Suspicious list ({(isV6 ? "IPv6" : "IPv4")}) has too many invalid lines.");
        return timestamp;
    }

    static bool TryParseLine(string line, bool isV6, out string cidr, out long? timestamp, out string fatalError)
    {
        cidr = null; timestamp = null; fatalError = null;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(line); }
        catch (JsonException) { return false; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (root.TryGetProperty("type", out var typeProp) && typeProp.ValueKind == JsonValueKind.String
                && string.Equals(typeProp.GetString(), "metadata", StringComparison.Ordinal))
            {
                if (root.TryGetProperty("timestamp", out var tsProp) && tsProp.ValueKind == JsonValueKind.Number && tsProp.TryGetInt64(out long ts))
                    timestamp = ts;
                return true;
            }
            if (!root.TryGetProperty("cidr", out var cidrProp) || cidrProp.ValueKind != JsonValueKind.String)
                return false;
            string raw = cidrProp.GetString()?.Trim();
            if (!ValidateCidr(raw, isV6, out fatalError))
                return false;
            cidr = raw;
            return true;
        }
    }

    static bool ValidateCidr(string raw, bool isV6, out string fatalError)
    {
        fatalError = null;
        if (string.IsNullOrEmpty(raw)) return false;
        int slash = raw.IndexOf('/');
        if (slash <= 0 || slash != raw.LastIndexOf('/')) return false;
        string ipText = raw[..slash];
        string prefixText = raw[(slash + 1)..];
        if (!int.TryParse(prefixText, NumberStyles.None, CultureInfo.InvariantCulture, out int prefix))
            return false;
        if (!isV6 && !IsDottedV4(ipText)) return false;
        if (!IPAddress.TryParse(ipText, out var ip)) return false;
        if (isV6 ? ip.AddressFamily != AddressFamily.InterNetworkV6 : ip.AddressFamily != AddressFamily.InterNetwork)
            return false;

        int maxPrefix = isV6 ? 128 : 32;
        if (prefix < 0 || prefix > maxPrefix) return false;
        int minPrefix = isV6 ? 16 : 7;
        if (prefix < minPrefix)
        {
            fatalError = $"Suspicious list range {raw} is wider than /{minPrefix}.";
            return false;
        }
        if (isV6 ? OverlapsForbiddenV6(ip, prefix) : OverlapsForbiddenV4(ip, prefix))
        {
            fatalError = $"Suspicious list contains a reserved or private range: {raw}.";
            return false;
        }
        return true;
    }

    // Rejects shorthand forms like "127.1" that IPAddress.TryParse accepts but Rust's IpAddr does not.
    static bool IsDottedV4(string text)
    {
        int dots = 0;
        foreach (char c in text)
        {
            if (c == '.') dots++;
            else if (c < '0' || c > '9') return false;
        }
        return dots == 3;
    }

    static (uint First, uint Last) V4Interval(byte a, byte b, byte c, byte d, int prefix)
    {
        uint ip = ((uint)a << 24) | ((uint)b << 16) | ((uint)c << 8) | d;
        uint mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        uint first = ip & mask;
        return (first, first | ~mask);
    }

    static bool OverlapsForbiddenV4(IPAddress ip, int prefix)
    {
        byte[] b = ip.GetAddressBytes();
        var (first, last) = V4Interval(b[0], b[1], b[2], b[3], prefix);
        foreach (var (f, l) in ForbiddenV4)
            if (first <= l && f <= last) return true;
        return false;
    }

    static (UInt128 First, UInt128 Last) V6Interval(IPAddress ip, int prefix)
    {
        byte[] b = ip.GetAddressBytes();
        UInt128 value = 0;
        for (int i = 0; i < 16; i++) value = (value << 8) | b[i];
        UInt128 host = prefix == 128 ? UInt128.Zero : (UInt128.One << (128 - prefix)) - UInt128.One;
        UInt128 first = value & ~host;
        return (first, first | host);
    }

    static bool OverlapsForbiddenV6(IPAddress ip, int prefix)
    {
        var (first, last) = V6Interval(ip, prefix);
        foreach (var (f, l) in ForbiddenV6)
            if (first <= l && f <= last) return true;
        return false;
    }

    internal static async Task<SuspiciousRanges> DownloadAsync(CancellationToken cancel, string baseAddress = DefaultBaseAddress)
    {
        if (!Uri.TryCreate(baseAddress, UriKind.Absolute, out var baseUri))
            throw new InvalidOperationException("Suspicious list address is invalid.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(DownloadTimeout);
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        string v4 = await DownloadTextAsync(http, new Uri(baseUri, "drop_v4.json"), timeout.Token).ConfigureAwait(false);
        string v6 = await DownloadTextAsync(http, new Uri(baseUri, "drop_v6.json"), timeout.Token).ConfigureAwait(false);
        return Parse(v4, v6);
    }

    static async Task<string> DownloadTextAsync(HttpClient http, Uri origin, CancellationToken token)
    {
        Uri current = origin;
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            int code = (int)response.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
            {
                if (hop == MaxRedirects) throw new InvalidOperationException("Suspicious list redirected too many times.");
                var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                if (!string.Equals(next.Host, origin.Host, StringComparison.OrdinalIgnoreCase) || next.Port != origin.Port
                    || (origin.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps))
                    throw new InvalidOperationException("Suspicious list redirected to another host.");
                current = next;
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Suspicious list download failed (HTTP {code}).");
            if (response.Content.Headers.ContentLength > MaxFileBytes)
                throw new InvalidDataException("Suspicious list file is too large.");
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[16384];
            int total = 0, read;
            while ((read = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > MaxFileBytes)
                    throw new InvalidDataException("Suspicious list file is too large.");
                buffer.Write(chunk, 0, read);
            }
            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        throw new InvalidOperationException("Suspicious list download failed.");
    }

    internal static async Task<string> RefreshAsync(NetworkClient client, NetworkPrefs prefs, DateTimeOffset now, CancellationToken cancel, string baseAddress = null)
    {
        if (prefs == null || !prefs.SuspiciousList) return null;
        long nowUnix = now.ToUnixTimeSeconds();
        if (prefs.SuspiciousChecked > 0 && nowUnix - prefs.SuspiciousChecked < (long)SuccessInterval.TotalSeconds)
            return null;
        long failedAt = Interlocked.Read(ref lastFailureUnix);
        if (failedAt > 0 && nowUnix - failedAt < (long)FailureInterval.TotalSeconds)
            return null;

        try
        {
            var list = await DownloadAsync(cancel, baseAddress ?? DefaultBaseAddress).ConfigureAwait(false);
            if (!prefs.SuspiciousList) return null; // switched off meanwhile
            var answer = await client.RequestAsync("suspicious_set", new { name = Name, date = list.Date, ranges = list.Ranges }, cancel).ConfigureAwait(false);
            if (answer == null)
            {
                Interlocked.Exchange(ref lastFailureUnix, nowUnix);
                return client.LastError ?? "The network monitor service is not running.";
            }
            prefs.SuspiciousChecked = nowUnix;
            Interlocked.Exchange(ref lastFailureUnix, 0);
            prefs.Save(false);
            return null;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            Interlocked.Exchange(ref lastFailureUnix, nowUnix);
            return error is OperationCanceledException ? "The list could not be downloaded in time." : error.Message;
        }
    }

    internal static async Task<string> RemoveAsync(NetworkClient client, CancellationToken cancel)
    {
        try
        {
            var answer = await client.RequestAsync("suspicious_set", new { ranges = Array.Empty<string>() }, cancel).ConfigureAwait(false);
            return answer == null ? (client.LastError ?? "The network monitor service is not running.") : null;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            return error.Message;
        }
    }

    /// The owner switched the list on or asked again: the hour's pause after a failure does not apply.
    internal static void ForgetFailure() => Interlocked.Exchange(ref lastFailureUnix, 0);
}
