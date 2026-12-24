using System.IO;
using System.Text.Json;

namespace FileExplorer;

// NET-99: runs VirusTotal hash lookups for start-up programs on a background thread, single-flight and rate-limited.
internal sealed class VirusTotalRunner : IDisposable
{
    static readonly TimeSpan AutoInterval = TimeSpan.FromHours(24);
    static readonly long ChangeThrottleMs = 250;

    static VirusTotalRunner shared;
    static string sharedDir;

    internal static VirusTotalRunner Shared
    {
        get
        {
            if (shared == null || sharedDir != Settings.Dir)
            {
                sharedDir = Settings.Dir;
                shared = new VirusTotalRunner(
                    StartupPrograms.Files,
                    new VirusTotalClient(Settings.Dir),
                    () => DateTimeOffset.UtcNow,
                    ownsClient: true,
                    isShared: true);
            }
            return shared;
        }
    }

    readonly Func<CancellationToken, string[]> files;
    readonly VirusTotalClient client;
    readonly Func<DateTimeOffset> now;
    readonly bool ownsClient;
    readonly bool isShared;
    readonly string runFilePath;
    readonly object sync = new();
    readonly Dictionary<string, VirusTotalResult> byPath = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<(string Path, string Sha256)> reportedMalicious = new();

    CancellationTokenSource runCts;
    Task activeRun;
    bool running;
    int done;
    int total;
    string problem;
    DateTimeOffset? lastRun;
    long lastNotifyTick;
    bool disposed;

    internal VirusTotalRunner(Func<CancellationToken, string[]> files, VirusTotalClient client, Func<DateTimeOffset> now = null)
        : this(files, client, now, ownsClient: false, isShared: false)
    {
    }

    VirusTotalRunner(Func<CancellationToken, string[]> files, VirusTotalClient client, Func<DateTimeOffset> now, bool ownsClient, bool isShared)
    {
        this.files = files ?? throw new ArgumentNullException(nameof(files));
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.ownsClient = ownsClient;
        this.isShared = isShared;
        runFilePath = Path.Combine(Settings.Dir, "virustotal-run.json");
        lastRun = LoadLastRun();
        NetworkPrefs.Changed += OnPrefsChanged;
    }

    internal VirusTotalResult[] Results
    {
        get
        {
            lock (sync)
            {
                return byPath.Values
                    .OrderBy(SeverityRank)
                    .ThenBy(r => Path.GetFileName(r.Path), StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }
    }

    internal bool Running { get { lock (sync) return running; } }
    internal (int Done, int Total) Progress { get { lock (sync) return (done, total); } }
    internal string Problem { get { lock (sync) return problem; } }
    internal DateTimeOffset? LastRun { get { lock (sync) return lastRun; } }

    internal event Action Changed;
    internal event Action<VirusTotalResult> Found;

    internal VirusTotalResult Known(string path) => client.Known(path);

    internal Task CheckAsync(bool byHand, CancellationToken cancel = default)
    {
#if DEBUG
        if (isShared && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATHWEFT_PROFILE")))
            return Task.CompletedTask;
#endif
        lock (sync)
        {
            if (disposed) return Task.CompletedTask;
            if (activeRun != null && !activeRun.IsCompleted) return activeRun;
            if (!NetworkPrefs.Shared.VirusTotal || !VirusTotalKey.Present) return Task.CompletedTask;
            if (!byHand && lastRun.HasValue && now() - lastRun.Value < AutoInterval) return Task.CompletedTask;

            runCts?.Dispose();
            runCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            running = true;
            done = 0;
            total = 0;
            problem = null;
            var token = runCts.Token;
            activeRun = Task.Run(() => RunCoreAsync(token));
            Notify(force: true);
            return activeRun;
        }
    }

    // After a start the last answers come from the cache, without asking anybody.
    internal Task ReadKnownAsync()
    {
#if DEBUG
        if (isShared && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATHWEFT_PROFILE"))) return Task.CompletedTask;
#endif
        lock (sync) { if (disposed || running || byPath.Count > 0) return Task.CompletedTask; }
        return Task.Run(() =>
        {
            var known = files(CancellationToken.None).Select(client.Known).Where(r => r != null).ToArray();
            lock (sync)
            {
                if (disposed || running) return;
                foreach (var r in known) byPath.TryAdd(r.Path, r);
            }
            Notify(force: true);
        });
    }

    internal void Cancel()
    {
        CancellationTokenSource cts;
        lock (sync) cts = runCts;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        NetworkPrefs.Changed -= OnPrefsChanged;
        Cancel();
        if (ownsClient) client.Dispose();
    }

    void OnPrefsChanged()
    {
        if (!NetworkPrefs.Shared.VirusTotal || !VirusTotalKey.Present) Cancel();
    }

    async Task RunCoreAsync(CancellationToken cancel)
    {
        bool stoppedEarly = false;
        try
        {
            string[] list = files(cancel) ?? [];
            var previousMalicious = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in list)
            {
                if (client.Known(path) is { Status: VirusTotalStatus.Malicious })
                    previousMalicious.Add(path);
            }

            lock (sync)
            {
                total = list.Length;
                done = 0;
            }
            Notify(force: true);

            var progress = new SyncProgress(result =>
            {
                bool raiseFound = false;
                lock (sync)
                {
                    done++;
                    byPath[result.Path] = result;
                    if (result.Status is VirusTotalStatus.WrongKey or VirusTotalStatus.DayLimit or VirusTotalStatus.Busy)
                    {
                        problem = result.Summary;
                        stoppedEarly = true;
                    }
                    if (result.Status == VirusTotalStatus.Malicious
                        && !previousMalicious.Contains(result.Path)
                        && !string.IsNullOrEmpty(result.Sha256)
                        && reportedMalicious.Add((result.Path.ToUpperInvariant(), result.Sha256.ToLowerInvariant())))
                    {
                        raiseFound = true;
                    }
                }
                Notify(force: false);
                if (raiseFound) Found?.Invoke(result);
            });

            await client.CheckAllAsync(list, progress, cancel).ConfigureAwait(false);

            if (!cancel.IsCancellationRequested && !stoppedEarly)
            {
                var completed = now();
                lock (sync) lastRun = completed;
                SaveLastRun(completed);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            lock (sync) problem = ex.Message;
        }
        finally
        {
            lock (sync)
            {
                running = false;
                activeRun = null;
            }
            Notify(force: true);
        }
    }

    void Notify(bool force)
    {
        long tick = Environment.TickCount64;
        if (!force && tick - Interlocked.Read(ref lastNotifyTick) < ChangeThrottleMs) return;
        Interlocked.Exchange(ref lastNotifyTick, tick);
        Changed?.Invoke();
    }

    static int SeverityRank(VirusTotalResult r) => r.Status switch
    {
        VirusTotalStatus.Malicious => 0,
        VirusTotalStatus.Suspicious => 1,
        VirusTotalStatus.WrongKey or VirusTotalStatus.Busy or VirusTotalStatus.DayLimit or VirusTotalStatus.Failed => 2,
        VirusTotalStatus.NotFound => 3,
        VirusTotalStatus.Clean => 4,
        _ => 5,
    };

    DateTimeOffset? LoadLastRun()
    {
        try
        {
            if (!File.Exists(runFilePath)) return null;
            var data = JsonSerializer.Deserialize<RunRecord>(File.ReadAllText(runFilePath));
            return data?.LastRunUtcTicks is long ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    void SaveLastRun(DateTimeOffset when)
    {
        string tmp = runFilePath + ".new";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(runFilePath));
            File.WriteAllText(tmp, JsonSerializer.Serialize(new RunRecord { LastRunUtcTicks = when.UtcTicks }));
            File.Move(tmp, runFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    sealed class RunRecord
    {
        public long? LastRunUtcTicks { get; set; }
    }

    sealed class SyncProgress(Action<VirusTotalResult> onReport) : IProgress<VirusTotalResult>
    {
        public void Report(VirusTotalResult value) => onReport(value);
    }
}
