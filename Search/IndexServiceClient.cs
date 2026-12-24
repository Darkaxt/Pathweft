using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer.Search;

// SEARCH-06: client of the Pathweft index service (docs/index-service/PROTOCOL.md).
// Each message is a 4-byte little-endian length and UTF-8 JSON. Connections are
// pooled; one is used by one request at a time. A pipe that does not connect
// within ConnectTimeout means "absent" (null result), remembered for AbsentFor;
// searches then report it and folder sizes are measured (SEARCH-09).
/// COLS-07: the files and folders inside a folder at any depth, and how many of them are inside folders the caller
/// cannot list (they are counted, but the caller cannot see them).
internal readonly record struct FolderCounts(int Files, int Dirs, int HiddenFiles, int HiddenDirs);

/// COLS-07: a file's content kind (Kind is the `magic:` id, Label what Pathweft shows, Mismatch what the extension
/// names when the content is something else). Pending: not read yet.
internal sealed record FileKind(string Kind, string Label, string Mismatch, bool Pending);

internal sealed partial class IndexServiceClient(string pipeName)
{
    internal const string Engine = "Pathweft index", NotRunning = "The index service is not running.";
    internal static IndexServiceClient Shared { get; } = new("PathweftIndex");
    internal static TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(250), ReplyTimeout = TimeSpan.FromSeconds(30), AbsentFor = TimeSpan.FromSeconds(10);
    readonly ConcurrentBag<NamedPipeClientStream> idle = new();
    // SEARCH-12: the service admits 16 connections in all (its pipe.rs MAX_CONNECTIONS) and closes any more at once,
    // which a client saw as a lost connection. Each process holds at most Connections; more requests wait their turn.
    internal const int Connections = 3;
    readonly SemaphoreSlim turns = new(Connections, Connections);
    long absentUntil;
    internal string PipeName => pipeName;
    // Why the last connection attempt failed; shown by Settings.
    internal string LastConnectError { get; private set; }

    internal void ForgetAbsence() => Interlocked.Exchange(ref absentUntil, 0);

    // IDX-21: the service's store roots, for translating mapped network drives (NetworkDrives). Re-read at most
    // every StoresFor; every status reply refreshes them too.
    static readonly TimeSpan StoresFor = TimeSpan.FromSeconds(30);
    volatile string[] stores = [];
    long storesAt = long.MinValue;
    internal async Task<IReadOnlyCollection<string>> StoresAsync(CancellationToken token)
    {
        long now = Environment.TickCount64;
        long at = Interlocked.Read(ref storesAt);
        if ((at != long.MinValue && now - at < (long)StoresFor.TotalMilliseconds) || Interlocked.CompareExchange(ref storesAt, now, at) != at) return stores;
        try
        {
            using var reply = await TryRequestAsync(new { op = "status" }, token).ConfigureAwait(false);
            if (reply != null) Learn(Parsed(() => IndexServiceStatus.Parse(reply.RootElement.GetProperty("status"))));
        }
        catch (InvalidOperationException) { } // the request that follows reports it
        return stores;
    }
    void Learn(IndexServiceStatus status)
    {
        stores = status.Stores.Select(s => s.Name).Where(name => name is { Length: > 0 }).ToArray();
        Interlocked.Exchange(ref storesAt, Environment.TickCount64);
    }

    // Null when the service is absent. A service refusal throws InvalidOperationException
    // with its message, and so does a lost or unanswered connection.
    internal async Task<JsonDocument> TryRequestAsync(object request, CancellationToken token)
    {
        if (Environment.TickCount64 < Interlocked.Read(ref absentUntil)) return null;
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(request);
        await turns.WaitAsync(token).ConfigureAwait(false);
        try { return await RequestAsync(body, token).ConfigureAwait(false); }
        finally { turns.Release(); }
    }

    async Task<JsonDocument> RequestAsync(byte[] body, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            bool pooled = idle.TryTake(out var pipe);
            if (!pooled)
            {
                pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Impersonation);
                try { await pipe.ConnectAsync((int)ConnectTimeout.TotalMilliseconds, token).ConfigureAwait(false); LastConnectError = null; }
                catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
                {
                    pipe.Dispose();
                    LastConnectError = ex is UnauthorizedAccessException ? "The index service does not admit this user." : ex is TimeoutException ? NotRunning : ex.Message;
                    Interlocked.Exchange(ref absentUntil, Environment.TickCount64 + (long)AbsentFor.TotalMilliseconds);
                    return null;
                }
                catch { pipe.Dispose(); throw; }
            }
            using var timeout = new CancellationTokenSource(ReplyTimeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
            bool keep = false;
            try
            {
                var frame = new byte[4 + body.Length];
                BitConverter.TryWriteBytes(frame.AsSpan(0, 4), body.Length);
                body.CopyTo(frame, 4);
                await pipe.WriteAsync(frame, linked.Token).ConfigureAwait(false);
                await pipe.FlushAsync(linked.Token).ConfigureAwait(false);
                var length = new byte[4];
                await pipe.ReadExactlyAsync(length, linked.Token).ConfigureAwait(false);
                int size = BitConverter.ToInt32(length);
                if (size <= 0 || size > 64 << 20) throw new IOException("The index service sent an invalid reply.");
                var reply = new byte[size];
                await pipe.ReadExactlyAsync(reply, linked.Token).ConfigureAwait(false);
                var document = JsonDocument.Parse(reply);
                keep = true;
                var root = document.RootElement;
                if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                {
                    string error = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : "The index service refused the request.";
                    document.Dispose();
                    throw new IndexServiceRefusedException(error);
                }
                return document;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
            {
                throw new InvalidOperationException($"The Pathweft index didn't answer within {ReplyTimeout.TotalSeconds:0} seconds. Search again to reconnect.");
            }
            // A pooled connection may have been closed by a service restart: one fresh retry.
            catch (Exception ex) when (pooled && attempt == 0 && ex is IOException or EndOfStreamException) { }
            catch (Exception ex) when (ex is IOException or EndOfStreamException or JsonException)
            {
                throw new InvalidOperationException("The connection to the Pathweft index was lost. Search again to reconnect.", ex);
            }
            finally
            {
                if (keep && pipe.IsConnected) idle.Add(pipe); else pipe.Dispose();
            }
        }
    }

    // archives (ARCS-05, protocol 3): hide (the default when null), include or only.
    // locations > 0 (CONTENT-05, protocol 2): content hits carry up to that many stored match locations.
    internal async Task<IndexedPage> QueryAsync(string expression, uint offset, uint count, string sort, bool descending, SearchSwitches switches, bool visibleOnly, CancellationToken token, int locations = 0, string archives = null)
    {
        var known = await StoresAsync(token).ConfigureAwait(false);
        var request = new JsonObject
        {
            ["op"] = "query", ["query"] = NetworkDrives.Expression(expression, known), ["offset"] = offset, ["count"] = count, ["sort"] = sort, ["descending"] = descending,
            ["match_path"] = switches?.MatchPath ?? false, ["match_case"] = switches?.MatchCase ?? false,
            ["whole_word"] = switches?.WholeWord ?? false, ["regex"] = switches?.Regex ?? false, ["visible_only"] = visibleOnly,
        };
        if (locations > 0) request["locations"] = locations;
        if (archives != null) request["archives"] = archives;
        using var reply = await TryRequestAsync(request, token).ConfigureAwait(false);
        if (reply == null) return null;
        return Parsed(() =>
        {
        var root = reply.RootElement;
        var hits = new List<IndexedHit>();
        if (root.TryGetProperty("hits", out var array))
            foreach (var hit in array.EnumerateArray())
            {
                long size = hit.GetProperty("size").GetInt64();
                hits.Add(new(NetworkDrives.FromService(hit.GetProperty("path").GetString(), known), hit.GetProperty("folder").GetBoolean(), size < 0 ? -2 : size,
                    Time(hit, "modified"), Time(hit, "created"), hit.TryGetProperty("attributes", out var a) ? a.GetUInt32() : null,
                    !hit.TryGetProperty("visible", out var v) || v.GetBoolean(),
                    hit.TryGetProperty("locations", out var l) && l.ValueKind == JsonValueKind.Array ? l.EnumerateArray().Select(x => x.GetRawText()).ToList() : null,
                    Archived(hit, known)));
            }
        ulong total = root.TryGetProperty("total", out var t) ? t.GetUInt64() : (ulong)hits.Count;
        return new IndexedPage(hits, (uint)Math.Min(total, uint.MaxValue), Engine, true, Updating(root),
            root.TryGetProperty("updating_stores", out var stores) && stores.ValueKind == JsonValueKind.Array ? stores.EnumerateArray().Select(x => x.GetString()).ToList() : [],
            root.TryGetProperty("elapsed_us", out var e) && e.TryGetInt64(out long elapsed) ? elapsed : null);
        });
    }

    // MCP-08: a read-only reply as the service sent it, for the MCP status tools. Null when the service is absent.
    internal static readonly string[] ReadOnlyOps = ["status", "content_status", "content_scopes", "content_state"];
    internal async Task<JsonElement?> ReadAsync(object request, string op, CancellationToken token)
    {
        if (!ReadOnlyOps.Contains(op)) throw new ArgumentException("Not a read-only index request: " + op);
        using var reply = await TryRequestAsync(request, token).ConfigureAwait(false);
        return reply?.RootElement.Clone();
    }

    // A reply that lacks a required member is a broken service, reported like a lost
    // connection (callers then measure or show the message), never an unexpected exception.
    static T Parsed<T>(Func<T> parse)
    {
        try { return parse(); }
        catch (Exception ex) when (ex is KeyNotFoundException or FormatException or OverflowException or InvalidOperationException) { throw new InvalidOperationException("The index service sent an invalid reply.", ex); }
    }

    static DateTime Time(JsonElement hit, string name)
        => hit.TryGetProperty(name, out var value) && value.GetInt64() is > 0 and var filetime ? DateTime.FromFileTime(filetime) : default;
    static bool Updating(JsonElement root) => root.TryGetProperty("updating", out var u) && u.GetBoolean();

    // Exact indexed folders only; an absent size means unknown, never 0.
    /// COLS-06: `newest`, when given, receives each folder's newest change inside it (local time), where the service
    /// knows one. COLS-07: `counts`, when given, receives the files and folders inside each, at any depth, and how
    /// many of those are inside folders the caller cannot list.
    internal async Task<Dictionary<string, long>> FolderSizesAsync(IEnumerable<string> paths, CancellationToken token, Dictionary<string, DateTime> newest = null, Dictionary<string, FolderCounts> counts = null)
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        // IDX-21: a mapped network drive is asked for by its UNC path and answered under the path the caller gave.
        var asked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var known = await StoresAsync(token).ConfigureAwait(false);
        foreach (var path in paths.Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))))
            asked.TryAdd(Path.TrimEndingDirectorySeparator(NetworkDrives.ToService(path, known)), path);
        foreach (var batch in asked.Keys.Chunk(1024))
        {
            using var reply = await TryRequestAsync(new { op = "folder_sizes", paths = batch }, token).ConfigureAwait(false);
            if (reply == null) return null;
            Parsed(() =>
            {
                foreach (var item in reply.RootElement.GetProperty("sizes").EnumerateArray())
                    if (item.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number)
                    {
                        string path = Path.TrimEndingDirectorySeparator(item.GetProperty("path").GetString());
                        string key = asked.TryGetValue(path, out var original) ? original : path;
                        result[key] = size.GetInt64();
                        if (newest != null && item.TryGetProperty("newest", out var changed) && changed.ValueKind == JsonValueKind.Number && changed.TryGetInt64(out long filetime) && filetime > 0)
                            newest[key] = DateTime.FromFileTimeUtc(filetime).ToLocalTime();
                        if (counts != null && item.TryGetProperty("files", out _))
                            counts[key] = new((int)Long(item, "files"), (int)Long(item, "dirs"), (int)Long(item, "hidden_files"), (int)Long(item, "hidden_dirs"));
                    }
                return true;
            });
        }
        return result;
    }

    /// COLS-07: what each file's first bytes say it is, for files whose folder the caller may list. A file the
    /// service has not read yet comes back pending. Null when the service is absent.
    internal async Task<Dictionary<string, FileKind>> FileKindsAsync(IEnumerable<string> paths, CancellationToken token)
    {
        var result = new Dictionary<string, FileKind>(StringComparer.OrdinalIgnoreCase);
        var asked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var known = await StoresAsync(token).ConfigureAwait(false);
        foreach (var path in paths)
            asked.TryAdd(NetworkDrives.ToService(path, known), path);
        foreach (var batch in asked.Keys.Chunk(512))
        {
            using var reply = await TryRequestAsync(new { op = "file_kinds", paths = batch }, token).ConfigureAwait(false);
            if (reply == null) return null;
            Parsed(() =>
            {
                foreach (var item in reply.RootElement.GetProperty("kinds").EnumerateArray())
                {
                    string path = item.GetProperty("path").GetString();
                    string key = asked.TryGetValue(path, out var original) ? original : path;
                    result[key] = new(Str(item, "kind"), Str(item, "label"), Str(item, "mismatch"), item.TryGetProperty("pending", out var pending) && pending.ValueKind == JsonValueKind.True);
                }
                return true;
            });
        }
        return result;
    }

    internal async Task<IndexServiceStatus> StatusAsync(CancellationToken token)
    {
        ForgetAbsence();
        using var reply = await TryRequestAsync(new { op = "status" }, token).ConfigureAwait(false);
        if (reply == null) return null;
        var status = Parsed(() => IndexServiceStatus.Parse(reply.RootElement.GetProperty("status")));
        Learn(status);
        return status;
    }

    // ---- Content index (CONTENT-01..05; service protocol 2, docs/index-service/PROTOCOL.md "Version 2") ----
    internal Task ContentScopeAddAsync(string path, CancellationToken token) => Command(new { op = "content_scope_add", path }, token);
    internal Task ContentScopeRemoveAsync(string path, CancellationToken token) => Command(new { op = "content_scope_remove", path }, token);

    // Null when the service is absent.
    internal async Task<List<ContentScope>> ContentScopesAsync(CancellationToken token)
    {
        using var reply = await TryRequestAsync(new { op = "content_scopes" }, token).ConfigureAwait(false);
        return reply == null ? null : Parsed(() => reply.RootElement.GetProperty("scopes").EnumerateArray()
            .Select(s => new ContentScope(Path.TrimEndingDirectorySeparator(s.GetProperty("path").GetString()), Long(s, "reconciled"), Str(s, "error"))).ToList());
    }

    internal async Task<List<ContentWork>> ContentNextAsync(int count, int version, CancellationToken token)
    {
        using var reply = await TryRequestAsync(new { op = "content_next", count, version }, token).ConfigureAwait(false);
        if (reply == null) throw new InvalidOperationException(LastConnectError ?? NotRunning);
        return Parsed(() => reply.RootElement.GetProperty("files").EnumerateArray()
            .Select(f => new ContentWork(f.GetProperty("id").GetInt64(), f.GetProperty("path").GetString(), new ContentStamp(f.GetProperty("size").GetInt64(), f.GetProperty("modified").GetInt64()))).ToList());
    }

    internal Task ContentPutAsync(long id, int version, ContentStamp read, ContentStamp after, IReadOnlyList<(string Location, string Text)> chunks, bool final, CancellationToken token)
    {
        var array = new JsonArray();
        foreach (var (location, text) in chunks) array.Add(new JsonObject { ["location"] = JsonNode.Parse(location), ["text"] = text });
        return Command(new JsonObject
        {
            ["op"] = "content_put", ["id"] = id, ["version"] = version, ["read"] = Stamp(read), ["after"] = Stamp(after), ["chunks"] = array, ["final"] = final,
        }, token);
    }

    internal Task ContentFailAsync(long id, int version, ContentStamp read, string error, bool unsupported, CancellationToken token)
        => Command(new JsonObject { ["op"] = "content_fail", ["id"] = id, ["version"] = version, ["read"] = Stamp(read), ["error"] = error, ["unsupported"] = unsupported }, token);

    static JsonObject Stamp(ContentStamp stamp) => new() { ["size"] = stamp.Size, ["modified"] = stamp.Modified };

    // States of a folder's direct children that are in a content scope; null when the service is absent.
    internal async Task<Dictionary<string, ContentFile>> ContentStateAsync(string folder, CancellationToken token)
    {
        using var reply = await TryRequestAsync(new { op = "content_state", folder }, token).ConfigureAwait(false);
        if (reply == null) return null;
        return Parsed(() =>
        {
            var result = new Dictionary<string, ContentFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in reply.RootElement.GetProperty("files").EnumerateArray())
                if (ContentFile.ParseState(Str(f, "state")) is { } state)
                    result[f.GetProperty("path").GetString()] = new ContentFile(f.GetProperty("path").GetString(), state, Long(f, "indexed"), Str(f, "error"));
            return result;
        });
    }

    internal async Task<ContentStatus> ContentStatusAsync(CancellationToken token)
    {
        using var reply = await TryRequestAsync(new { op = "content_status" }, token).ConfigureAwait(false);
        if (reply == null) return null;
        return Parsed(() =>
        {
            var content = reply.RootElement.GetProperty("content");
            var scopes = content.GetProperty("scopes").EnumerateArray().Select(s => new ContentScopeStatus(Path.TrimEndingDirectorySeparator(s.GetProperty("path").GetString()),
                Long(s, "files"), Long(s, "pending"), Long(s, "current"), Long(s, "stale"), Long(s, "failed"), Long(s, "unsupported"), Long(s, "unavailable"),
                Long(s, "reconciled"), Str(s, "error"))).ToList();
            return new ContentStatus(scopes, Long(content, "store_bytes"), Long(content, "waiting"));
        });
    }

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static long Long(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;

    internal Task FolderAddAsync(string path, CancellationToken token) => Command(new { op = "folder_add", path }, token);
    internal Task FolderRemoveAsync(string path, CancellationToken token) => Command(new { op = "folder_remove", path }, token);
    internal Task RescanAsync(string target, CancellationToken token) => Command(new { op = "rescan", target }, token);
    async Task Command(object request, CancellationToken token)
    {
        ForgetAbsence();
        using var reply = await TryRequestAsync(request, token).ConfigureAwait(false);
        if (reply == null) throw new InvalidOperationException(LastConnectError ?? NotRunning);
    }
}

internal sealed record IndexStoreStatus(string Name, string Kind, string State, ulong Items, ulong Folders, ulong MemoryBytes, string Error, string Owner);
// Protocol 2 adds the content index, protocol 3 archive contents; an older service refuses their operations.
internal sealed record IndexServiceStatus(string Version, ulong WorkingSet, ulong PrivateBytes, ulong UptimeSeconds, IReadOnlyList<IndexStoreStatus> Stores, ulong Protocol = 1)
{
    internal bool HasContentIndex => Protocol >= 2;
    internal bool HasArchiveIndex => Protocol >= 3;
    internal static IndexServiceStatus Parse(JsonElement status)
    {
        static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static ulong Number(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetUInt64(out ulong n) ? n : 0;
        var stores = status.TryGetProperty("stores", out var array)
            ? array.EnumerateArray().Select(s => new IndexStoreStatus(Text(s, "name"), Text(s, "kind"), Text(s, "state"), Number(s, "items"), Number(s, "folders"), Number(s, "memory_bytes"), Text(s, "error"), Text(s, "owner"))).ToList()
            : new List<IndexStoreStatus>();
        return new(Text(status, "version"), Number(status, "working_set"), Number(status, "private_bytes"), Number(status, "uptime_s"), stores, Math.Max(1, Number(status, "protocol")));
    }
}

// The service answered and refused the request (ok:false); a lost or unanswered connection stays InvalidOperationException.
internal sealed class IndexServiceRefusedException(string message) : InvalidOperationException(message);
