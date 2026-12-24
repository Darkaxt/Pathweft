using System.IO;
using System.Text.Json;

namespace FileExplorer.Search;

// ARCS-02/03: the content worker's second job. One archive at a time: its list is read (ArchiveLister) and sent in the
// batches the service takes. Whatever goes wrong with one archive becomes its outcome; only a lost service ends the run.
internal static class ArchiveIndexer
{
    /// Raised when a later Pathweft reads what this one could not: the service then hands those archives out again.
    internal const int Version = 2;
    const int PutChars = 1 << 20;
    internal static TimeSpan ReadTimeout = TimeSpan.FromMinutes(8); // the lease lasts ten

    /// Lists the next archive that is due; false when there is none.
    internal static async Task<bool> Next(IndexServiceClient service, CancellationToken token)
    {
        ArchiveWork work = null;
        await ContentIndexer.Call(async () => work = await service.ArchiveNextAsync(Version, token));
        if (work == null) return false;
        try { await List(service, work, token); }
        catch (IndexServiceRefusedException error) { ContentIndexer.Note($"refused {work.Path}: {error.Message}"); } // its lease ended or its drive was switched off
        return true;
    }

    static async Task List(IndexServiceClient service, ArchiveWork work, CancellationToken token)
    {
        var (stamp, still) = await ContentIndexer.Settled(work.Path, token);
        // Gone, or still being written: handed out again after its lease, or at its next change.
        if (stamp is not { } read || !still) { ContentIndexer.Note($"left {work.Path}"); return; }
        var limits = ArchiveLimits.Default;
        await ContentIndexer.Call(async () => limits = await service.ArchiveBeginAsync(work, Version, read, token));
        var list = ArchiveGuard.GivenUp(work.Path, read, Version) ? Failed("unreadable", "Reading it ended the reader three times.") : await Read(work.Path, read, limits, token);
        if (list == null) return; // gone meanwhile
        int batches = 0;
        for (int at = 0; at < list.Entries.Count;)
        {
            int end = at; long chars = 0;
            while (end < list.Entries.Count && end - at < limits.Batch && (end == at || chars < PutChars))
            { chars += list.Entries[end].Stored.Length + (list.Entries[end].Search?.Length ?? 0); end++; }
            var batch = list.Entries.Skip(at).Take(end - at).ToList(); int seq = batches++;
            await ContentIndexer.Call(() => service.ArchivePutAsync(work, seq, batch, token));
            at = end;
        }
        var after = ContentIndexer.Stat(work.Path) ?? read;
        await ContentIndexer.Call(() => service.ArchiveCommitAsync(work, batches, after, list.Outcome, list.Skipped, list.Error, token));
        ContentIndexer.Note($"listed {work.Path} {list.Outcome} entries={list.Entries.Count} read={list.BytesRead}");
    }

    static ArchiveList Failed(string outcome, string error) => new(outcome, [], 0, error, 0);

    static async Task<ArchiveList> Read(string path, ContentStamp stamp, ArchiveLimits limits, CancellationToken token)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(token);
        time.CancelAfter(ReadTimeout);
        ArchiveGuard.Begin(path, stamp, Version);
        try
        {
            // WaitAsync: a drive that never answers holds its own thread, not the worker.
            return await Task.Run(() => ArchiveLister.Read(path, limits, time.Token), time.Token).WaitAsync(time.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Failed("busy", $"Reading the list took longer than {ReadTimeout.TotalMinutes:0} minutes."); }
        catch (Exception error) when (error is not OperationCanceledException) { return Failed("unreadable", "Reading the list failed: " + error.Message); }
        finally { ArchiveGuard.End(); }
    }
}

/// ARCS-02: an archive whose reading ends the whole worker process (a crash in 7-Zip's code, memory) must not be tried
/// for ever. The worker names the archive in a file before it reads it and removes the file afterwards; Pathweft counts
/// the runs that failed and left the file behind. Each file has one writer.
internal static class ArchiveGuard
{
    internal sealed record Reading(string Path, long Size, long Modified, int Version, int Ended = 0);
    const int Attempts = 3, Kept = 100;
    static string ReadingFile => System.IO.Path.Combine(Settings.Dir, "archive-reading.json");
    static string EndedFile => System.IO.Path.Combine(Settings.Dir, "archive-reading-ended.json");

    // ---- the worker ----
    internal static void Begin(string path, ContentStamp stamp, int version)
    {
        try { File.WriteAllText(ReadingFile, JsonSerializer.Serialize(new Reading(path, stamp.Size, stamp.Modified, version))); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
    internal static void End()
    {
        try { File.Delete(ReadingFile); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
    internal static bool GivenUp(string path, ContentStamp stamp, int version) =>
        Load<List<Reading>>(EndedFile)?.Any(r => Same(r, path, stamp.Size, stamp.Modified, version) && r.Ended >= Attempts) == true;

    // ---- Pathweft ----
    /// After a worker ended, and before one starts. `failed`: it ended with an error, not because it was finished or Pathweft closed.
    internal static void WorkerEnded(bool failed)
    {
        if (!File.Exists(ReadingFile)) return;
        if (failed && Load<Reading>(ReadingFile) is { Path: not null } reading)
        {
            var ended = Load<List<Reading>>(EndedFile) ?? [];
            int before = ended.FirstOrDefault(r => Same(r, reading.Path, reading.Size, reading.Modified, reading.Version))?.Ended ?? 0;
            ended.RemoveAll(r => string.Equals(r.Path, reading.Path, StringComparison.OrdinalIgnoreCase));
            ended.Add(reading with { Ended = before + 1 });
            try { File.WriteAllText(EndedFile, JsonSerializer.Serialize(ended.TakeLast(Kept))); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        End();
    }

    static bool Same(Reading r, string path, long size, long modified, int version) =>
        r.Size == size && r.Modified == modified && r.Version == version && string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase);
    static T Load<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file)) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
