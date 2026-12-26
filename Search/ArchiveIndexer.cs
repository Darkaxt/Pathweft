using System.IO;
using System.Text.Json;

namespace FileExplorer.Search;

// ARCS-02/03: the content worker's second job. One archive at a time: its list is read (ArchiveLister) and sent in the
// batches the service takes. Whatever goes wrong with one archive becomes its outcome; only a lost service ends the run.
internal static class ArchiveIndexer
{
    /// Raised when a later Pathweft reads what this one could not: the service then hands those archives out again.
    internal const int Version = 3; // 3: a split set without its last volume is partial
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
        // Without a look at the file after the reading nothing says it stayed the same: the list is dropped with its
        // lease, and the archive is handed out again.
        if (ContentIndexer.Stat(work.Path) is not { } after) { ContentIndexer.Note($"left {work.Path}"); return; }
        await ContentIndexer.Call(() => service.ArchiveCommitAsync(work, batches, after, list.Outcome, list.Skipped, list.Error, token));
        ContentIndexer.Note($"listed {work.Path} {list.Outcome} entries={list.Entries.Count} read={list.BytesRead}");
    }

    static ArchiveList Failed(string outcome, string error) => new(outcome, [], 0, error, 0);

#if DEBUG
    internal static Func<string, ArchiveLimits, CancellationToken, ArchiveList> Lister = ArchiveLister.Read;
#else
    static ArchiveList Lister(string path, ArchiveLimits limits, CancellationToken token) => ArchiveLister.Read(path, limits, token);
#endif

    internal static async Task<ArchiveList> Read(string path, ContentStamp stamp, ArchiveLimits limits, CancellationToken token)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(token);
        time.CancelAfter(ReadTimeout);
        var until = time.Token;
        var marker = ArchiveGuard.Begin(path, stamp, Version);
        // The marker lasts as long as the reading itself, which can go on after the worker stopped waiting for it.
        var reading = Task.Run(() => { using (marker) return Lister(path, limits, until); });
        try { return await reading.WaitAsync(until); } // a drive that never answers holds its own thread, not the worker
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Failed("busy", $"Reading the list took longer than {ReadTimeout.TotalMinutes:0} minutes."); }
        catch (Exception error) when (error is not OperationCanceledException) { return Failed("unreadable", "Reading the list failed: " + error.Message); }
    }
}

/// ARCS-02: an archive whose reading ends the whole worker process (a crash in 7-Zip's code, memory) must not be tried
/// for ever. Each reading has a marker file of its own, named after the worker's run, from its start until it really
/// ends; the Pathweft that started the worker counts the markers a failed run left behind. Several Pathwefts of one
/// account share the folder: each touches only the markers of its own workers.
internal static class ArchiveGuard
{
    internal sealed record Reading(string Path, long Size, long Modified, int Version, int Ended = 0);
    const int Attempts = 3, Kept = 100;
    const string Markers = "archive-reading-run-";
    /// The name of a worker's run, given to it by the Pathweft that starts it.
    internal const string RunVariable = "PATHWEFT_ARCHIVE_RUN";
    internal static readonly string Run = Environment.GetEnvironmentVariable(RunVariable) ?? NewRun();
    internal static string NewRun() => Guid.NewGuid().ToString("N");
    static int readings;
    static string EndedFile => System.IO.Path.Combine(Settings.Dir, "archive-reading-ended.json");

    // ---- the worker ----
    /// Held open while the reading lasts, so that nobody else can remove it.
    internal sealed class Marker(string file, FileStream held) : IDisposable
    {
        public void Dispose() { held?.Dispose(); Remove(file); }
#if DEBUG
        /// What the end of the process leaves: the file, closed.
        internal void CrashForVerification() => held?.Dispose();
#endif
    }
    internal static Marker Begin(string path, ContentStamp stamp, int version, string run = null)
    {
        string file = System.IO.Path.Combine(Settings.Dir, $"{Markers}{run ?? Run}-{Interlocked.Increment(ref readings)}.json");
        FileStream held = null;
        try
        {
            held = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.Read);
            JsonSerializer.Serialize(held, new Reading(path, stamp.Size, stamp.Modified, version));
            held.Flush();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new Marker(file, held);
    }
    internal static bool GivenUp(string path, ContentStamp stamp, int version) =>
        WithEnded(FileAccess.Read, file => Load<List<Reading>>(file)?.Any(r => Same(r, path, stamp.Size, stamp.Modified, version) && r.Ended >= Attempts) == true);

    // ---- Pathweft ----
    /// After the worker of `run` ended. `failed`: with an error, not because it was finished or Pathweft closed.
    /// More than one marker: a reading it had stopped waiting for went on beside the next. Either may have ended it, so
    /// both count; the innocent one is read by itself while the other waits its hour as busy.
    internal static void WorkerEnded(string run, bool failed)
    {
        var left = Files(Markers + run + "-*.json");
        if (left.Length == 0) return;
        var ended = failed ? left.Select(ReadMarker).Where(r => r?.Path != null).ToList() : [];
        if (ended.Count > 0) WithEnded(FileAccess.ReadWrite, file => { Count(file, ended); return true; });
        foreach (string marker in left) Remove(marker);
    }
    static void Count(FileStream file, List<Reading> ended)
    {
        var all = Load<List<Reading>>(file) ?? [];
        foreach (var reading in ended)
        {
            int before = all.FirstOrDefault(r => Same(r, reading.Path, reading.Size, reading.Modified, reading.Version))?.Ended ?? 0;
            all.RemoveAll(r => string.Equals(r.Path, reading.Path, StringComparison.OrdinalIgnoreCase));
            all.Add(reading with { Ended = before + 1 });
        }
        file.SetLength(0);
        JsonSerializer.Serialize(file, all.TakeLast(Kept));
    }
    /// Markers nobody will count: their Pathweft ended with its worker. One in use is held open and stays.
    internal static void Sweep()
    {
        foreach (string file in Files(Markers + "*.json").Append(System.IO.Path.Combine(Settings.Dir, "archive-reading.json"))) // the last one: up to 1.1.287
            if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1)) Remove(file);
    }

    // The counts are read and written under the file's own lock, which other sessions of the account respect too.
    static bool WithEnded(FileAccess access, Func<FileStream, bool> use)
    {
        for (int attempt = 0; ; attempt++)
            try
            {
                using var file = new FileStream(EndedFile, access == FileAccess.Read ? FileMode.Open : FileMode.OpenOrCreate, access, access == FileAccess.Read ? FileShare.Read : FileShare.None);
                return use(file);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { return false; }
            catch (IOException) when (attempt < 100) { Thread.Sleep(10); }
            catch (IOException error) { System.Diagnostics.Trace.WriteLine("Archive guard: " + error.Message); return false; }
    }

    static bool Same(Reading r, string path, long size, long modified, int version) =>
        r.Size == size && r.Modified == modified && r.Version == version && string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase);
    static T Load<T>(FileStream file) where T : class
    {
        try { return file.Length == 0 ? null : JsonSerializer.Deserialize<T>(file); }
        catch (JsonException) { return null; }
        finally { file.Position = 0; }
    }
    static Reading ReadMarker(string file)
    {
        try { using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return Load<Reading>(stream); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
    static string[] Files(string pattern)
    {
        try { return Directory.GetFiles(Settings.Dir, pattern); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }
    static void Remove(string file)
    {
        try { File.Delete(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
#if DEBUG
    internal static int MarkersForVerification(string run) => Files(Markers + run + "-*.json").Length;
#endif
}
