using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace FileExplorer;

// NET-99 (docs/NETWORK-PARITY.md): the VirusTotal API key lives only in Windows Credential Manager.
internal static class VirusTotalKey
{
    internal static string Target = "Pathweft/VirusTotal/ApiKey/v1";

    internal static bool Present => Read() != null;

    internal static string Read()
    {
        try
        {
            string value = RemoteCredentials.Read(Target);
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
        catch (Win32Exception) { return null; }
    }

    internal static void Save(string key) => RemoteCredentials.Write(Target, "VirusTotal", (key ?? "").Trim());

    internal static void Remove() => RemoteCredentials.Delete(Target);
}

internal enum VirusTotalStatus { Clean, Suspicious, Malicious, NotFound, WrongKey, Busy, DayLimit, Failed }

internal sealed record VirusTotalResult(
    string Path,
    string Sha256,
    VirusTotalStatus Status,
    int Malicious,
    int Suspicious,
    int Engines,
    DateTimeOffset? Analysed,
    DateTimeOffset Checked,
    string Error)
{
    internal string Link => string.IsNullOrEmpty(Sha256) ? null : $"https://www.virustotal.com/gui/file/{Sha256}";

    internal string Summary => Status switch
    {
        VirusTotalStatus.Clean => Engines > 0 ? $"No engine of {Engines} finds anything" : "No engine finds anything",
        VirusTotalStatus.Malicious => Malicious == 1 ? $"1 of {Engines} engines calls it malicious" : $"{Malicious} of {Engines} engines call it malicious",
        VirusTotalStatus.Suspicious => Suspicious == 1 ? $"1 of {Engines} engines calls it suspicious" : $"{Suspicious} of {Engines} engines call it suspicious",
        VirusTotalStatus.NotFound => "VirusTotal does not know this file",
        VirusTotalStatus.WrongKey => "The key was refused",
        VirusTotalStatus.Busy => "VirusTotal asked to slow down",
        VirusTotalStatus.DayLimit => "Today's 500 lookups are used up",
        _ => string.IsNullOrWhiteSpace(Error) ? "VirusTotal lookup failed" : Error,
    };
}

// NET-99: hash-only VirusTotal lookups for start-up programs, rate-limited and cached across restarts.
internal sealed class VirusTotalClient : IDisposable
{
    const int MaxPerMinute = 4;
    const int MaxPerDay = 500;
    const int MaxResponseBytes = 4 * 1024 * 1024;

    readonly string profileFolder;
    readonly string storePath;
    readonly Func<DateTimeOffset> now;
    readonly Func<TimeSpan, CancellationToken, Task> wait;
    readonly HttpClient http;
    readonly SemaphoreSlim gate = new(1, 1); // one lookup at a time; held while hashing, asking and waiting
    readonly object sync = new();            // guards store; held only for moments, so the window's thread may take it

    StoreData store;
    bool disposed;

    internal VirusTotalClient(
        string profileFolder,
        string baseAddress = "https://www.virustotal.com/api/v3/",
        Func<DateTimeOffset> now = null,
        Func<TimeSpan, CancellationToken, Task> wait = null)
    {
        this.profileFolder = profileFolder ?? throw new ArgumentNullException(nameof(profileFolder));
        storePath = Path.Combine(profileFolder, "virustotal.json");
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.wait = wait ?? ((delay, ct) => Task.Delay(delay, ct));

        string normalized = string.IsNullOrWhiteSpace(baseAddress) ? "https://www.virustotal.com/api/v3/" : baseAddress.Trim();
        if (!normalized.EndsWith('/')) normalized += "/";
        http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(normalized),
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        http.Dispose(); // not the gate: a running lookup still releases it
    }

    /// Returns the cached result for a file if it is still unchanged on disk, otherwise null.
    internal VirusTotalResult Known(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string fullPath;
        try { fullPath = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }

        var info = new FileInfo(fullPath);
        if (!info.Exists) return null;
        lock (sync)
        {
            if (!EnsureLoaded()) return null;
            if (!store.Files.TryGetValue(fullPath, out var fileEntry)) return null;
            if (fileEntry.Size != info.Length || fileEntry.WriteUtcTicks != info.LastWriteTimeUtc.Ticks) return null;
            if (!store.Hashes.TryGetValue(fileEntry.Sha256, out var hashEntry)) return null;
            return ToResult(fullPath, fileEntry.Sha256, hashEntry);
        }
    }

    /// Looks up a single file by its SHA-256 hash, reusing cached answers when the file or hash is already known.
    internal async Task<VirusTotalResult> CheckAsync(string path, CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new VirusTotalResult(path ?? "", null, VirusTotalStatus.Failed, 0, 0, 0, null, now(), "No file path");

        string fullPath;
        try { fullPath = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new VirusTotalResult(path, null, VirusTotalStatus.Failed, 0, 0, 0, null, now(), "Invalid file path");
        }

        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
                return new VirusTotalResult(fullPath, null, VirusTotalStatus.Failed, 0, 0, 0, null, now(), "File not found");

            long size = info.Length;
            long writeTicks = info.LastWriteTimeUtc.Ticks;

            if (Known(fullPath) is { } known) return known;

            string sha256;
            try { sha256 = await HashFileAsync(fullPath, cancel).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new VirusTotalResult(fullPath, null, VirusTotalStatus.Failed, 0, 0, 0, null, now(), "Could not read file");
            }

            lock (sync)
            {
                if (!EnsureLoaded()) return QuotaUnavailable(fullPath, sha256);
                if (store.Hashes.TryGetValue(sha256, out var byHash))
                {
                    store.Files[fullPath] = new FileEntry { Size = size, WriteUtcTicks = writeTicks, Sha256 = sha256 };
                    SaveStore();
                    return ToResult(fullPath, sha256, byHash);
                }
            }

            string apiKey = VirusTotalKey.Read();
            if (string.IsNullOrEmpty(apiKey))
                return new VirusTotalResult(fullPath, sha256, VirusTotalStatus.WrongKey, 0, 0, 0, null, now(), null);

            var limitHit = await ReserveQuotaAsync(fullPath, sha256, cancel).ConfigureAwait(false);
            if (limitHit != null) return limitHit;

            var result = await QueryApiAsync(fullPath, sha256, apiKey, cancel).ConfigureAwait(false);
            if (IsCacheable(result.Status)) lock (sync)
            {
                store.Hashes[sha256] = new HashEntry
                {
                    Status = result.Status,
                    Malicious = result.Malicious,
                    Suspicious = result.Suspicious,
                    Engines = result.Engines,
                    AnalysedUtcTicks = result.Analysed?.UtcTicks,
                    CheckedUtcTicks = result.Checked.UtcTicks,
                };
                store.Files[fullPath] = new FileEntry { Size = size, WriteUtcTicks = writeTicks, Sha256 = sha256 };
                SaveStore();
            }
            return result;
        }
        finally { gate.Release(); }
    }

    /// Checks distinct files one by one and stops early on a refused key or exhausted quota.
    internal async Task CheckAllAsync(IEnumerable<string> paths, IProgress<VirusTotalResult> progress, CancellationToken cancel = default)
    {
        if (paths == null) return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in paths)
        {
            cancel.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string full;
            try { full = Path.GetFullPath(raw); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (!seen.Add(full)) continue;

            var result = await CheckAsync(full, cancel).ConfigureAwait(false);
            progress?.Report(result);
            if (result.Status is VirusTotalStatus.WrongKey or VirusTotalStatus.DayLimit or VirusTotalStatus.Busy) break;
        }
    }

    async Task<VirusTotalResult> ReserveQuotaAsync(string fullPath, string sha256, CancellationToken cancel)
    {
        while (true)
        {
            TimeSpan delay;
            lock (sync)
            {
                var current = now();
                string today = current.UtcDateTime.ToString("yyyy-MM-dd");
                if (!string.Equals(store.Day, today, StringComparison.Ordinal))
                {
                    store.Day = today;
                    store.DayCount = 0;
                }
                if (store.DayCount >= MaxPerDay)
                    return new VirusTotalResult(fullPath, sha256, VirusTotalStatus.DayLimit, 0, 0, 0, null, current, null);

                long cutoff = current.UtcTicks - TimeSpan.TicksPerMinute;
                store.Recent.RemoveAll(t => t <= cutoff || t > current.UtcTicks); // also after the clock was set back
                if (store.Recent.Count < MaxPerMinute)
                {
                    store.Recent.Add(current.UtcTicks);
                    store.DayCount++;
                    if (SaveStore()) return null;
                    store.Recent.RemoveAt(store.Recent.Count - 1);
                    store.DayCount--;
                    return QuotaUnavailable(fullPath, sha256);
                }

                delay = TimeSpan.FromTicks(store.Recent.Min() + TimeSpan.TicksPerMinute - current.UtcTicks);
            }
            await wait(delay, cancel).ConfigureAwait(false);
        }
    }

    async Task<VirusTotalResult> QueryApiAsync(string fullPath, string sha256, string apiKey, CancellationToken cancel)
    {
        var checkedAt = now();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"files/{sha256}");
            request.Headers.Add("x-apikey", apiKey);

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new VirusTotalResult(fullPath, sha256, VirusTotalStatus.NotFound, 0, 0, 0, null, checkedAt, null);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new VirusTotalResult(fullPath, sha256, VirusTotalStatus.WrongKey, 0, 0, 0, null, checkedAt, null);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                return new VirusTotalResult(fullPath, sha256, VirusTotalStatus.Busy, 0, 0, 0, null, checkedAt, null);
            if (response.StatusCode != HttpStatusCode.OK)
                return new VirusTotalResult(fullPath, sha256, VirusTotalStatus.Failed, 0, 0, 0, null, checkedAt, $"HTTP {(int)response.StatusCode}");

            byte[] body = await ReadBoundedAsync(response.Content, cancel).ConfigureAwait(false);
            if (body == null)
                return new VirusTotalResult(fullPath, sha256, VirusTotalStatus.Failed, 0, 0, 0, null, checkedAt, "Response too large");

            return ParseReport(fullPath, sha256, body, checkedAt);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return new VirusTotalResult(fullPath, sha256, VirusTotalStatus.Failed, 0, 0, 0, null, checkedAt, "Request timed out");
        }
        catch (HttpRequestException)
        {
            return new VirusTotalResult(fullPath, sha256, VirusTotalStatus.Failed, 0, 0, 0, null, checkedAt, "Network error");
        }
        catch (JsonException)
        {
            return new VirusTotalResult(fullPath, sha256, VirusTotalStatus.Failed, 0, 0, 0, null, checkedAt, "Invalid response");
        }
        catch (IOException)
        {
            return new VirusTotalResult(fullPath, sha256, VirusTotalStatus.Failed, 0, 0, 0, null, checkedAt, "Network error");
        }
    }

    static async Task<byte[]> ReadBoundedAsync(HttpContent content, CancellationToken cancel)
    {
        if (content.Headers.ContentLength is > MaxResponseBytes) return null;
        await using var stream = await content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var memory = new MemoryStream();
        byte[] buffer = new byte[16384];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer, 0, buffer.Length, cancel).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > MaxResponseBytes) return null;
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }

    static VirusTotalResult ParseReport(string fullPath, string sha256, byte[] body, DateTimeOffset checkedAt)
    {
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("attributes", out var attrs)
            || attrs.ValueKind != JsonValueKind.Object)
        {
            return new VirusTotalResult(fullPath, sha256, VirusTotalStatus.Failed, 0, 0, 0, null, checkedAt, "Invalid response");
        }

        int malicious = 0, suspicious = 0, harmless = 0, undetected = 0;
        if (attrs.TryGetProperty("last_analysis_stats", out var stats) && stats.ValueKind == JsonValueKind.Object)
        {
            malicious = ReadInt(stats, "malicious");
            suspicious = ReadInt(stats, "suspicious");
            harmless = ReadInt(stats, "harmless");
            undetected = ReadInt(stats, "undetected");
        }

        DateTimeOffset? analysed = null;
        if (attrs.TryGetProperty("last_analysis_date", out var dateEl) && dateEl.ValueKind == JsonValueKind.Number && dateEl.TryGetInt64(out long unix)
            && unix is > 0 and < 253_402_300_800)
            analysed = DateTimeOffset.FromUnixTimeSeconds(unix);

        int engines = malicious + suspicious + harmless + undetected;
        if (engines == 0) // known, but no engine has looked at it: that is not "clean"
            return new VirusTotalResult(fullPath, sha256, VirusTotalStatus.Failed, 0, 0, 0, null, checkedAt, "VirusTotal has no results for this file yet");
        var status = malicious > 0 ? VirusTotalStatus.Malicious
            : suspicious > 0 ? VirusTotalStatus.Suspicious
            : VirusTotalStatus.Clean;

        return new VirusTotalResult(fullPath, sha256, status, malicious, suspicious, engines, analysed, checkedAt, null);
    }

    static int ReadInt(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v) && v > 0 ? v : 0;

    static async Task<string> HashFileAsync(string fullPath, CancellationToken cancel)
    {
        await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, cancel).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    static bool IsCacheable(VirusTotalStatus status) =>
        status is VirusTotalStatus.Clean or VirusTotalStatus.Suspicious or VirusTotalStatus.Malicious or VirusTotalStatus.NotFound;

    static VirusTotalResult ToResult(string fullPath, string sha256, HashEntry entry) =>
        new(
            fullPath,
            sha256,
            entry.Status,
            entry.Malicious,
            entry.Suspicious,
            entry.Engines,
            entry.AnalysedUtcTicks.HasValue ? new DateTimeOffset(entry.AnalysedUtcTicks.Value, TimeSpan.Zero) : null,
            new DateTimeOffset(entry.CheckedUtcTicks, TimeSpan.Zero),
            null);

    VirusTotalResult QuotaUnavailable(string path, string hash) =>
        new(path, hash, VirusTotalStatus.Failed, 0, 0, 0, null, now(), "Could not save or read the lookup quota");

    bool EnsureLoaded()
    {
        if (store != null) return true;
        try
        {
            var loaded = JsonSerializer.Deserialize<StoreData>(File.ReadAllText(storePath));
            if (loaded == null) throw new JsonException("Empty store");
            store = NormalizeStore(loaded);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            store = NewStore();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            if (!SetAsideDamaged()) return false;
            store = NewStore();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return true;
    }

    bool SetAsideDamaged()
    {
        try
        {
            string damaged = storePath + ".damaged";
            File.Move(storePath, damaged, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    bool SaveStore()
    {
        // Drop entries for files that no longer exist so the cache stays bounded.
        var missing = store.Files.Keys.Where(p => !File.Exists(p)).ToList();
        foreach (string p in missing) store.Files.Remove(p);
        var used = store.Files.Values.Select(f => f.Sha256).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string hash in store.Hashes.Keys.Where(h => !used.Contains(h)).ToList()) store.Hashes.Remove(hash);

        string tmp = Path.Combine(profileFolder, $"virustotal.{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(profileFolder);
            File.WriteAllText(tmp, JsonSerializer.Serialize(store));
            File.Move(tmp, storePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    static StoreData NewStore() => new()
    {
        Recent = [],
        Files = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase),
        Hashes = new Dictionary<string, HashEntry>(StringComparer.OrdinalIgnoreCase),
    };

    static StoreData NormalizeStore(StoreData raw) => new()
    {
        Day = raw.Day,
        DayCount = Math.Max(0, raw.DayCount),
        Recent = raw.Recent ?? [],
        Files = new Dictionary<string, FileEntry>(raw.Files ?? new(), StringComparer.OrdinalIgnoreCase),
        Hashes = new Dictionary<string, HashEntry>(raw.Hashes ?? new(), StringComparer.OrdinalIgnoreCase),
    };

    sealed class StoreData
    {
        public string Day { get; set; }
        public int DayCount { get; set; }
        public List<long> Recent { get; set; }
        public Dictionary<string, FileEntry> Files { get; set; }
        public Dictionary<string, HashEntry> Hashes { get; set; }
    }

    sealed class FileEntry
    {
        public long Size { get; set; }
        public long WriteUtcTicks { get; set; }
        public string Sha256 { get; set; }
    }

    sealed class HashEntry
    {
        public VirusTotalStatus Status { get; set; }
        public int Malicious { get; set; }
        public int Suspicious { get; set; }
        public int Engines { get; set; }
        public long? AnalysedUtcTicks { get; set; }
        public long CheckedUtcTicks { get; set; }
    }
}
