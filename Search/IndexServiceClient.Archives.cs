using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer.Search;

/// An archive the index service hands out for listing, leased to this worker.
internal sealed record ArchiveWork(long Id, string Lease, string Path, ContentStamp Stamp, bool Cloud);
internal sealed record ArchiveScopeStatus(string Path, long Archives, long Pending, long Current, long Stale, long OnlineOnly, long Unavailable, long Entries, bool Paused, long Reconciled, string Error);
internal sealed record ArchiveStatus(IReadOnlyList<ArchiveScopeStatus> Scopes, IReadOnlyDictionary<string, long> Outcomes, long StoreBytes, long Waiting);
/// Where a search result inside an archive lies. Index counts the entries as they were listed; absent for a folder the
/// archive only implies. Stored is the name in the archive, never a path on disk. Unstable: the archive changed while it was listed.
internal sealed record ArchivedHit(long Id, string Path, string Stored, long? Index, string Algorithm, string Checksum, bool Local, IReadOnlyList<string> Flags,
    long? ArchiveSize = null, DateTime? ArchiveModified = null, bool Unstable = false);

// ARCS-01..08: archive contents, protocol 3 (docs/index-service/PROTOCOL.md "Version 3").
internal sealed partial class IndexServiceClient
{
    internal Task ArchiveScopePauseAsync(string path, bool paused, CancellationToken token) => Command(new { op = "archive_scope_pause", path, paused }, token);

    /// Null when the service is absent. Waiting counts what archive_next would hand this version of the reader, once due.
    internal async Task<ArchiveStatus> ArchiveStatusAsync(CancellationToken token)
    {
        using var reply = await TryRequestAsync(new { op = "archive_status", version = ArchiveIndexer.Version }, token).ConfigureAwait(false);
        if (reply == null) return null;
        return Parsed(() =>
        {
            var archives = reply.RootElement.GetProperty("archives");
            var scopes = archives.GetProperty("scopes").EnumerateArray().Select(s => new ArchiveScopeStatus(ArchiveIndexing.Root(s.GetProperty("path").GetString()),
                Long(s, "archives"), Long(s, "pending"), Long(s, "current"), Long(s, "stale"), Long(s, "online_only"), Long(s, "unavailable"), Long(s, "entries"),
                s.TryGetProperty("paused", out var paused) && paused.ValueKind == JsonValueKind.True, Long(s, "reconciled"), Str(s, "error"))).ToList();
            var outcomes = new Dictionary<string, long>();
            if (archives.TryGetProperty("outcomes", out var counts) && counts.ValueKind == JsonValueKind.Object)
                foreach (var count in counts.EnumerateObject())
                    if (count.Value.ValueKind == JsonValueKind.Number && count.Value.TryGetInt64(out long n)) outcomes[count.Name] = n;
            return new ArchiveStatus(scopes, outcomes, Long(archives, "store_bytes"), Long(archives, "waiting"));
        });
    }

    /// The next archive to list, or null when none is due.
    internal async Task<ArchiveWork> ArchiveNextAsync(int version, CancellationToken token)
    {
        using var reply = await TryRequestAsync(new { op = "archive_next", count = 1, version }, token).ConfigureAwait(false);
        if (reply == null) throw new InvalidOperationException(LastConnectError ?? NotRunning);
        return Parsed(() => reply.RootElement.GetProperty("archives").EnumerateArray()
            .Select(a => new ArchiveWork(a.GetProperty("id").GetInt64(), a.GetProperty("lease").GetString(), a.GetProperty("path").GetString(),
                new ContentStamp(a.GetProperty("size").GetInt64(), a.GetProperty("modified").GetInt64()), a.TryGetProperty("cloud", out var cloud) && cloud.ValueKind == JsonValueKind.True)).FirstOrDefault());
    }

    internal async Task<ArchiveLimits> ArchiveBeginAsync(ArchiveWork work, int version, ContentStamp read, CancellationToken token)
    {
        using var reply = await TryRequestAsync(new JsonObject { ["op"] = "archive_begin", ["id"] = work.Id, ["lease"] = work.Lease, ["version"] = version, ["read"] = Stamp(read) }, token).ConfigureAwait(false);
        if (reply == null) throw new InvalidOperationException(LastConnectError ?? NotRunning);
        return Parsed(() =>
        {
            var limits = reply.RootElement.GetProperty("limits");
            return new ArchiveLimits(limits.GetProperty("entries").GetInt32(), limits.GetProperty("path_bytes").GetInt64(), Math.Max(1, limits.GetProperty("batch").GetInt32()), limits.GetProperty("path_chars").GetInt32());
        });
    }

    internal Task ArchivePutAsync(ArchiveWork work, int seq, IEnumerable<ListedEntry> entries, CancellationToken token)
    {
        var array = new JsonArray();
        foreach (var entry in entries) array.Add(Json(entry));
        return Command(new JsonObject { ["op"] = "archive_put", ["id"] = work.Id, ["lease"] = work.Lease, ["seq"] = seq, ["entries"] = array }, token);
    }
    static JsonObject Json(ListedEntry entry)
    {
        // what is missing or false is left out
        var json = new JsonObject { ["stored"] = entry.Stored };
        if (entry.Search != null) json["path"] = entry.Search;
        if (entry.Folder) json["folder"] = true; else json["size"] = entry.Size;
        if (entry.Packed is { } packed) json["packed"] = packed;
        if (entry.Checksum != null) json["sum"] = new JsonObject { ["algo"] = entry.Algorithm, ["value"] = entry.Checksum };
        if (entry.Modified is { } modified)
        {
            json["modified"] = modified;
            if (entry.Local) json["zone"] = "local";
        }
        if (entry.Flags.Length > 0) json["flags"] = new JsonArray(entry.Flags.Select(flag => (JsonNode)flag).ToArray());
        return json;
    }

    internal Task ArchiveCommitAsync(ArchiveWork work, int batches, ContentStamp after, string outcome, long skipped, string error, CancellationToken token)
        => Command(new JsonObject { ["op"] = "archive_commit", ["id"] = work.Id, ["lease"] = work.Lease, ["batches"] = batches, ["after"] = Stamp(after), ["outcome"] = outcome, ["skipped"] = skipped, ["error"] = error }, token);

    static ArchivedHit Archived(JsonElement hit, IReadOnlyCollection<string> known)
    {
        if (!hit.TryGetProperty("archive", out var a) || a.ValueKind != JsonValueKind.Object) return null;
        bool summed = a.TryGetProperty("sum", out var sum) && sum.ValueKind == JsonValueKind.Object;
        long? archiveSize = a.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number && sz.TryGetInt64(out long s) && s >= 0 ? s : null;
        DateTime? archiveModified = a.TryGetProperty("modified", out var mod) && mod.ValueKind == JsonValueKind.Number && mod.TryGetInt64(out long ft) && ft > 0
            ? TryFileTimeUtc(ft) : null;
        return new(Long(a, "id"), NetworkDrives.FromService(a.GetProperty("path").GetString(), known), Str(a, "stored"),
            a.TryGetProperty("index", out var index) && index.ValueKind == JsonValueKind.Number ? index.GetInt64() : null,
            summed ? Str(sum, "algo") : null, summed ? Str(sum, "value") : null, Str(a, "zone") == "local",
            a.TryGetProperty("flags", out var flags) && flags.ValueKind == JsonValueKind.Array ? flags.EnumerateArray().Select(f => f.GetString()).ToArray() : [],
            archiveSize, archiveModified, a.TryGetProperty("unstable", out var unstable) && unstable.ValueKind == JsonValueKind.True);
    }

    static DateTime? TryFileTimeUtc(long fileTime)
    {
        try { return DateTime.FromFileTimeUtc(fileTime); }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}
