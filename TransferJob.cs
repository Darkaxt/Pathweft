using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace FileExplorer;

// One copy or move as its card in Transfers shows it, and what it did, for Undo (split from Ferry.cs in S248).

public enum Phase { Queued, Scanning, Conflicts, Copying, Verifying, Done, Cancelled, Failed, Interrupted }
public enum Choice { Skip, Overwrite, Rename, Newer }

public record Conflict(int File, string Name, long SourceSize, DateTime SourceModified, long TargetSize, DateTime TargetModified)
{
    public string SourcePath { get; init; }
    public string TargetPath { get; init; }
    public bool SizeDiffers => SourceSize != TargetSize;
    public bool TimeDiffers => SourceModified.ToUniversalTime() != TargetModified.ToUniversalTime();
    public bool MetadataMatches => !SizeDiffers && !TimeDiffers;
    public bool ExistingNewer => TargetModified.ToUniversalTime() > SourceModified.ToUniversalTime();
    public bool IncomingNewer => SourceModified.ToUniversalTime() > TargetModified.ToUniversalTime();
    public string ReviewHint => ExistingNewer ? "Newer existing file" : MetadataMatches ? "Same size and date" : "";
    public string Detail => $"Incoming: {SourcePath ?? Name}\n{SourceSize:N0} bytes · {SourceModified:O}\nExisting: {TargetPath ?? Name}\n{TargetSize:N0} bytes · {TargetModified:O}\n{ReviewHint}";
    bool RoundedSizesMatch => MainWindow.Fmt(SourceSize) == MainWindow.Fmt(TargetSize);
    public string IncomingSize => SizeDiffers ? RoundedSizesMatch ? $"{SourceSize:N0} bytes" : MainWindow.Fmt(SourceSize) : "";
    public string ExistingSize => SizeDiffers ? RoundedSizesMatch ? $"{TargetSize:N0} bytes" : MainWindow.Fmt(TargetSize) : "";
    string DateFormat => SourceModified.ToString("yyyy-MM-dd HH:mm:ss") == TargetModified.ToString("yyyy-MM-dd HH:mm:ss")
        ? "yyyy-MM-dd HH:mm:ss.fffffff zzz" : "yyyy-MM-dd HH:mm:ss";
    public string IncomingTime => TimeDiffers ? SourceModified.ToString(DateFormat) : "";
    public string ExistingTime => TimeDiffers ? TargetModified.ToString(DateFormat) : "";
}

public class Job : INotifyPropertyChanged
{
    public List<string> Sources { get; init; }
    public string Destination { get; init; }
    public bool IsMove { get; init; }
    public bool Verify { get; init; }
    public bool Parallel { get; init; } // Settings → Transfers: small files several at once, where the drives take it well
    public bool SafeOverwrite { get; init; } // TRANSFER-20: a replaced file stays until the new one is complete
    internal TransferRecord Record { get; set; } // TRANSFER-21: written down for the next start; null where a restart can't continue it
    public int EarlierFiles; // had arrived before the transfer was interrupted
    public IReadOnlyDictionary<string, string> Names { get; init; }
    public string Journal { get; internal set; }
    public bool ArchiveOperation { get; init; }
    public string Description { get; init; }
    public int SkippedFiles { get; internal set; }
    public int ExcludedItems { get; internal set; }
    public int CopiedFiles, VerifiedFiles, RenamedFiles, KeptFiles;
    public long VerificationBytes;
    public List<string> Arrivals { get; internal set; }
    readonly TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Completion => completed.Task;
    internal void Complete() => completed.TrySetResult();

    // 0 running, 1 paused, 2 cancelled — read from the CopyFileExW callback, so kept lock-free.
    volatile int state;
    readonly ManualResetEventSlim resumed = new(true);
    public bool Paused => state == 1 && Active;
    public bool IsCancelled => state == 2;
    internal bool DismissWhenCancelled;
    public void Pause() { lock (resumed) { if (Active && state == 0) { state = 1; resumed.Reset(); } } Refresh(); }
    public void Resume() { lock (resumed) { if (state == 1) { state = 0; resumed.Set(); } } Refresh(); }
    public void Cancel() { lock (resumed) { if (!Active) return; state = 2; resumed.Set(); } resolved.TrySetResult(null); Refresh(); }
    internal void WaitUntilResumed() => resumed.Wait();

    public Phase Phase { get; internal set; }
    public long TotalBytes, DoneBytes, CurrentSize, CurrentDone;
    public int TotalFiles, DoneFiles;
    public string Current { get; internal set; } = "";
    public List<Conflict> Conflicts { get; internal set; } = new();
    List<Conflict> reviewSource, reviewRows;
    bool showMatchingConflicts;
    public bool ShowMatchingConflicts
    {
        get => showMatchingConflicts;
        set { if (showMatchingConflicts == value) return; showMatchingConflicts = value; reviewSource = null; Refresh(); }
    }
    public IReadOnlyList<Conflict> ConflictRows
    {
        get
        {
            if (!ReferenceEquals(reviewSource, Conflicts))
            {
                reviewSource = Conflicts;
                reviewRows = Conflicts.Where(c => ShowMatchingConflicts || !c.MetadataMatches)
                    .OrderByDescending(c => c.ExistingNewer).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.File).ToList();
            }
            return reviewRows;
        }
    }
    public int MatchingConflictCount => Conflicts.Count(c => c.MetadataMatches);
    public bool HasMatchingConflicts => MatchingConflictCount > 0;
    public bool NoConflictDifferences => ConflictRows.Count == 0;
    public string MatchingConflictsLabel => $"Show {MatchingConflictCount:N0} file(s) with the same size and date";
    public string ConflictScope => $"Showing {ConflictRows.Count:N0} of {Conflicts.Count:N0} files. Choices below apply to all {Conflicts.Count:N0}.";
    public bool Merged { get; internal set; } // a folder went into a folder of the same name that was already there
    public readonly Dictionary<string, string> Duplicates = new(StringComparer.OrdinalIgnoreCase); // source → its "- Copy" beside it, which Undo removes
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Errors = new(); // written by the worker, read by the UI
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Notes = new();

    // What was done, for Undo, also when the job was cancelled or failed halfway: each item that arrived (Moved: the
    // source is gone, it came by rename), and the folders the job made that weren't there. A file that replaced another
    // is left out: the one it replaced can't come back.
    // Stamp: what the arrival looked like (Ferry.Stamp), so Undo leaves alone something put there in its place later.
    public readonly System.Collections.Concurrent.ConcurrentQueue<(string From, string To, bool Moved, long Stamp)> Completed = new();
    public readonly List<string> CreatedDirs = new();
    public readonly List<string> RemovedDirs = new();
    // Keep both: each existing file set aside as "name.old.ext" so the incoming one takes its name. Undo (after the
    // arrival is taken back) and a failed or cancelled arrival give it its name again.
    public readonly System.Collections.Concurrent.ConcurrentQueue<(string Old, string Original, long Stamp)> Kept = new();

    // ---- the journal: one line per arrival, flushed a few times a second by the worker, never by the UI ----
    StreamWriter journal;

    internal void Arrived(string from, string to, bool moved)
    {
        var item = (from, to, moved, Ferry.Stamp(to));
        Completed.Enqueue(item);
        Write($"{(moved ? "moved" : "came")}\t{from}\t{to}\t{item.Item4}");
    }
    internal void KeptOld(string old, string original)
    {
        var item = (old, original, Ferry.Stamp(old));
        Kept.Enqueue(item); Interlocked.Increment(ref KeptFiles);
        Write($"kept	{old}	{original}	{item.Item3}");
    }
    internal void MadeDir(string dir) { lock (CreatedDirs) CreatedDirs.Add(dir); Write($"dir\t{dir}"); }
    internal void RemovedDir(string dir) { lock (RemovedDirs) RemovedDirs.Add(dir); Write($"removeddir\t{dir}"); }
    void Write(string line)
    {
        if (Journal == null) return;
        lock (Completed)
            try
            {
                if (journal == null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Journal));
                    journal = new StreamWriter(Journal, append: false);
                    journal.WriteLine($"{(IsMove ? "move" : "copy")}\t{Destination}");
                }
                journal.WriteLine(line);
                journal.Flush();
                ((FileStream)journal.BaseStream).Flush(flushToDisk: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notes.Enqueue("Undo notes couldn't be written: " + ex.Message); JournalBroken(); }
    }
    void JournalBroken() { try { journal?.Dispose(); } catch (IOException) { } journal = null; Journal = null; } // said once; Undo still has Completed
    internal void CloseJournal() { lock (Completed) try { journal?.Dispose(); } catch (IOException) { } finally { journal = null; } }
    public bool CanUndo { get; set; } // its Undo button: there is something to take back, and it hasn't been yet

    readonly TaskCompletionSource<Choice?> resolved = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Resolve(Choice c) => resolved.TrySetResult(c);
    internal Choice? WaitForResolution() => resolved.Task.Result;

    // Speed reading, Shelf-style: age-weighted (time constant, not a sample window), so it neither
    // lurches when an old sample drops out nor freezes through thousands of small files.
    const double Tau = 1.5; // seconds
    readonly Stopwatch clock = Stopwatch.StartNew();
    double lastAt, lastPointAt = -1, rate, peak;
    internal void AddBytes(long delta)
    {
        Interlocked.Add(ref DoneBytes, delta);
        Interlocked.Add(ref CurrentDone, delta);
        lock (clock) AddRate(delta);
    }
    internal void AddVerificationBytes(long delta)
    {
        Interlocked.Add(ref VerificationBytes, delta);
        if (!Concurrent) Interlocked.Add(ref CurrentDone, delta);
        lock (clock) AddRate(delta);
    }

    void AddRate(long delta)
    {
        double now = clock.Elapsed.TotalSeconds, dt = now - lastAt;
        if (dt <= 0) return;
        double instant = delta / dt;
        rate += (1 - Math.Exp(-dt / Tau)) * (instant - rate);
        lastAt = now;
        // chart: a point per report, throttled to ten a second, kept for ninety seconds
        if (now - lastPointAt < 0.1) return;
        lastPointAt = now;
        peak = Math.Max(peak, rate);
        lock (speeds)
        {
            speeds.Add((now * 1000, rate));
            while (speeds.Count > 900 || speeds[0].at < now * 1000 - 90000) speeds.RemoveAt(0);
        }
    }

    // ---- view ----
    public event PropertyChangedEventHandler PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new(null));
    /// Only overall progress every frame: text and chart change ten times a second (Refresh).
    public void RefreshBars()
    {
        PropertyChanged?.Invoke(this, new(nameof(Fraction)));
    }

    string Verb => IsMove ? "Moving" : "Copying";
    public bool Partial => SkippedFiles > 0 || ExcludedItems > 0;
    public bool Successful => Phase == Phase.Done && !Partial && Errors.IsEmpty && DoneFiles == TotalFiles;
    string ResultDetail => $"{DoneFiles}/{TotalFiles} completed" + (SkippedFiles > 0 ? $", {SkippedFiles} skipped" : "") + (ExcludedItems > 0 ? $", {ExcludedItems} unsupported" : "");
    public string Title => Description != null ? Description + (Phase == Phase.Done ? Partial ? " · " + ResultDetail : " · complete" : Phase == Phase.Cancelled ? " · cancelled, " + ResultDetail : Phase == Phase.Failed ? " · failed, " + ResultDetail : Paused ? " · paused" : "") : Phase switch
    {
        Phase.Done when Partial => $"Finished — {ResultDetail} to {Destination}",
        Phase.Done => $"{(IsMove ? "Moved" : "Copied")} {DoneFiles} file(s) to {Destination}" + (RenamedFiles == TotalFiles && TotalFiles > 0 ? " · renamed" : ""),
        Phase.Interrupted => $"Interrupted: {(IsMove ? "move" : "copy")} of {(Sources.Count == 1 ? System.IO.Path.GetFileName(Sources[0].TrimEnd('\\')) : $"{Sources.Count:N0} items")} to {Destination}",
        Phase.Failed => $"Failed — {ResultDetail} to {Destination}",
        Phase.Cancelled => $"Cancelled — {DoneFiles} of {TotalFiles} file(s) to {Destination}",
        Phase.Scanning => $"Scanning {Sources.Count} item(s)…",
        Phase.Verifying => $"Checking transferred data in {Destination}",
        _ => $"{Verb} {TotalFiles} file(s) to {Destination}",
    } + (Paused ? "  (paused)" : "");
    public double Fraction => Math.Clamp(Finished ? TotalFiles > 0 ? (double)DoneFiles / TotalFiles : Successful ? 1 : 0 : TotalBytes > 0 ? (double)DoneBytes / TotalBytes : 0, 0, 1);
    public double CurrentFraction => Concurrent ? 0 : CurrentSize > 0 ? Math.Clamp((double)CurrentDone / CurrentSize, 0, 1) : 0;
    public string CompletedFilesText => Phase == Phase.Interrupted ? $"{DoneFiles:N0} file(s) had arrived" : $"{DoneFiles:N0} completed";
    public string TotalFilesText => Phase == Phase.Interrupted ? "" : $"{TotalFiles:N0} {(Phase == Phase.Scanning ? "found" : "total")}";
    internal int ParallelWorkers;
    internal bool Concurrent;
    public string Stats
    {
        get
        {
            var parts = new List<string>();
            if (Finished && Phase != Phase.Interrupted) parts.Add(MainWindow.Fmt(DoneBytes));
            if (RenamedFiles > 0) parts.Add($"{RenamedFiles:N0} renamed");
            if (EarlierFiles > 0) parts.Add($"{EarlierFiles:N0} had arrived before");
            if (KeptFiles > 0) parts.Add($"{KeptFiles:N0} existing kept as .old");
            if (SkippedFiles > 0) parts.Add($"{SkippedFiles:N0} skipped");
            if (ExcludedItems > 0) parts.Add($"{ExcludedItems:N0} unsupported");
            return string.Join(" · ", parts);
        }
    }
    public bool HasStats => Stats.Length > 0;
    public bool Active => Phase is Phase.Queued or Phase.Scanning or Phase.Copying or Phase.Verifying or Phase.Conflicts;
    public bool Finished => !Active;
    public bool ShowsProgress => Phase != Phase.Interrupted;
    public bool CanContinue => Phase is Phase.Interrupted or Phase.Failed && Record != null;
    public string ContinueText => Phase == Phase.Failed ? "Try again" : "Continue";
    public bool Copying => Phase is Phase.Copying or Phase.Verifying;
    public bool HasConflicts => Phase == Phase.Conflicts;
    public string ConflictTitle => $"{Conflicts.Count} file(s) already exist in the destination";
    public double ConflictHeight=>Math.Min(240,32+ConflictRows.Count*56);
    public bool HasErrors => Errors.Count > 0 || Notes.Count > 0;
    public bool HasTransferErrors => !Errors.IsEmpty;
    public string ErrorSummary => Errors.TryPeek(out var first)?first+(Errors.Count>1?$" (+{Errors.Count-1} more; see Details)":""):"";
    public string ErrorDetail => string.Join("\n", Errors.Take(50).Concat(Notes));
    public string PauseGlyph => Paused ? "\uE768" : "\uE769";
    public string PauseText => Paused ? "Resume" : "Pause";

    // ---- the Transfers window: a colour per job (its card and its band in the total chart), and the section it sits in ----
    public System.Windows.Media.Brush Hue { get; set; } = System.Windows.Media.Brushes.CornflowerBlue;
    public int Seq { get; set; } // newest first within a section
    public int StateOrder => HasConflicts || Phase is Phase.Failed or Phase.Interrupted || Finished && !Errors.IsEmpty ? 0 : Active ? 1 : 2;
    public string StateGroup => HasConflicts || Phase == Phase.Interrupted ? "Needs you" : Phase == Phase.Failed || Finished && !Errors.IsEmpty ? "Needs attention" : Active ? "Running" : "Done";
    public string PercentText => Phase == Phase.Interrupted ? "" : Phase == Phase.Failed ? "Failed" : Phase == Phase.Cancelled ? "Cancelled" : Phase == Phase.Done && Partial ? "Partial" : $"{Fraction * 100:0}%";
    public double Rate => Copying && !Paused ? rate : 0; // what this job adds to the total chart right now
    public string Where => System.IO.Path.GetFileName(Destination.TrimEnd('\\')) is { Length: > 0 } n ? n : Destination;

    // Speed chart data (drawn by SpeedChart): timestamped points and the held ceiling.
    readonly List<(double at, double value)> speeds = new();
    public (double at, double value)[] SpeedSamples { get { lock (speeds) return speeds.ToArray(); } }
    public double SpeedCeiling => SpeedChart.NiceCeiling(peak);
    public bool HasGraph { get { lock (speeds) return speeds.Count >= 2; } }
}
