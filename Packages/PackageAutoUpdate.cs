using System.IO;
using System.Text.Json;

namespace FileExplorer;

// MAINT-109 (GitHub issue 125): programs from the package managers keep themselves current without opening Windows apps.
// A bounded background check (10 minutes after start, then every 6 hours) lists the program managers' updates, drops
// what the owner excluded (forks, ignores, pins, disabled managers), holds detected forks and ambiguous matches, and puts
// the rest on the app's one package queue as unattended updates: they wait for the app to close, are rechecked against
// the fork list when they start and in the elevated worker, and never ask for administrator permission.
internal static class PackageAutoUpdate
{
    // Standalone programs only; pip packages, npm packages and PowerShell modules are libraries and stay manual.
    internal static readonly PackageManagerId[] Programs =
        [PackageManagerId.WinGet, PackageManagerId.Scoop, PackageManagerId.Chocolatey, PackageManagerId.Cargo, PackageManagerId.DotNetTool];
    internal static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(10), Every = TimeSpan.FromHours(6), RetryFailed = TimeSpan.FromHours(24);
    const int Kept = 200;

    internal sealed record Result(string Key, string Name, PackageManagerId Manager, string From, string To, string State, string Message, DateTime At)
    {
        internal bool Exception => State is Failed or Held or Waiting;
    }
    internal const string Queued = "queued", Installed = "installed", Failed = "failed", Held = "held", Waiting = "waiting", Skipped = "skipped";

    internal sealed class Status
    {
        public DateTime? LastCheck { get; set; }
        public string Problem { get; set; } = "";
        public List<Result> Results { get; set; } = [];
    }

    internal static event Action Changed;
    static readonly object gate = new();
    static readonly SemaphoreSlim passing = new(1, 1);
    static CancellationTokenSource running;

    internal static string StatusPath(string profileDir = null) => Path.Combine(profileDir ?? Settings.Dir, "packages-auto.json");

    internal static Status Read(string profileDir = null)
    {
        lock (gate)
        {
            try { return File.Exists(StatusPath(profileDir)) ? JsonSerializer.Deserialize<Status>(File.ReadAllText(StatusPath(profileDir))) ?? new() : new(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new(); }
        }
    }

    static void Write(Func<Status, Status> change, string profileDir)
    {
        lock (gate)
        {
            var status = change(Read(profileDir));
            var now = DateTime.UtcNow;
            var since = now.AddDays(-14);
            // Audit issue 149: results inside the one-day retry window are kept past the display bound, so the retry rule holds.
            status.Results = status.Results.Where(r => r.At >= since).OrderByDescending(r => r.At).Where((r, i) => i < Kept || now - r.At < RetryFailed).ToList();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StatusPath(profileDir)));
                string temp = StatusPath(profileDir) + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(status));
                File.Move(temp, StatusPath(profileDir), true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        Changed?.Invoke();
    }

    static void Record(Result result, string profileDir) => Write(s => { s.Results.RemoveAll(r => r.Key.Equals(result.Key, StringComparison.OrdinalIgnoreCase)); s.Results.Add(result); return s; }, profileDir);

    /// The latest check's exceptions for the Windows apps banner: what failed, was held or waits for administrator access.
    internal static string[] Exceptions(string profileDir = null)
    {
        var status = Read(profileDir);
        var since = (status.LastCheck ?? DateTime.UtcNow).AddHours(-1);
        return [.. (status.Problem.Length > 0 ? [status.Problem] : Array.Empty<string>()),
            .. status.Results.Where(r => r.Exception && r.At >= since).Select(r => r.State switch
            {
                Held => $"{r.Name} {r.To} not updated automatically: {r.Message}",
                Waiting => $"{r.Name} {r.To} waits for administrator access to update automatically.",
                _ => $"{r.Name} {r.To} failed to update automatically: {r.Message}",
            })];
    }

    /// One line for the Windows apps filter pane.
    internal static string Summary(string profileDir = null)
    {
        if (!Settings.PackagesAutoUpdate) return "Off: updates wait for you in Updates.";
        var status = Read(profileDir);
        if (status.LastCheck is not { } last) return "First check about 10 minutes after Pathweft starts.";
        var recent = status.Results.Where(r => r.At >= last.AddHours(-1)).ToArray();
        int Count(string state) => recent.Count(r => r.State == state);
        return $"Last check {last.ToLocalTime():g}: {Count(Installed)} updated, {Count(Queued)} in the queue, {Count(Held)} held, {Count(Waiting)} waiting for administrator access, {Count(Failed)} failed"
            + (status.Problem.Length > 0 ? ". " + status.Problem : ".");
    }

    internal static void Start()
    {
        if (running != null) return;
        running = new();
        var cancel = running.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var last = Read().LastCheck;
                var wait = last is { } l && l + Every - DateTime.UtcNow > FirstCheck ? l + Every - DateTime.UtcNow : FirstCheck;
                while (true)
                {
                    await Task.Delay(wait, cancel).ConfigureAwait(false);
                    wait = Every;
                    if (!Settings.PackagesAutoUpdate) continue;
                    try { await RunPassAsync(PackageQueue.Shared, PackageRunner.Current, c => Task.Run(() => MaintenanceApps.Read(c), c), null, cancel).ConfigureAwait(false); }
                    catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or JsonException or System.ComponentModel.Win32Exception)
                    { Write(s => { s.LastCheck = DateTime.UtcNow; s.Problem = "The automatic check failed: " + error.Message; return s; }, null); }
                    // Audit issue 132: the pass's own 30-minute limit ends that check only; the schedule goes on.
                    catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                    { Write(s => { s.LastCheck = DateTime.UtcNow; s.Problem = "The automatic check took over 30 minutes and was stopped; the next one runs as usual."; return s; }, null); }
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    internal static void Stop() => running?.Cancel();

    /// One check: returns false when another is still running (nothing is started twice).
    internal static async Task<bool> RunPassAsync(PackageQueue queue, IPackageProcessRunner runner, Func<CancellationToken, Task<InstalledApp[]>> desktopApps, string profileDir, CancellationToken cancel)
    {
        if (!await passing.WaitAsync(0, cancel).ConfigureAwait(false)) return false;
        try
        {
            // Bounded: the managers' lists get 30 minutes; a manager that hangs ends this check, not the next.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromMinutes(30));
            var token = limit.Token;
            var statuses = await PackageEngine.DetectAllAsync(runner, token).ConfigureAwait(false);
            PackageQueue.StatusesNow = statuses;
            var programs = statuses.Where(s => Programs.Contains(s.Id) && s.State == PackageManagerState.Ready).ToArray();
            var apps = await desktopApps(token).ConfigureAwait(false) ?? [];
            var (rawInstalled, _) = await PackageEngine.ListInstalledRawAsync(runner, programs, token).ConfigureAwait(false);
            var rawUpdates = await PackageEngine.ListUpdatesRawAsync(runner, programs, token).ConfigureAwait(false);
            var installed = PackageEngine.MergeInstalled(apps, rawInstalled);
            var now = DateTime.UtcNow;

            var forks = PackagePolicyStore.TryLoadForks(out string forkProblem, profileDir);
            if (forkProblem.Length > 0)
            {
                Write(s => { s.LastCheck = now; s.Problem = $"Automatic updates wait: your fork list can't be read ({forkProblem})."; return s; }, profileDir);
                return true;
            }
            // Audit issue 140: an ignore or options list that exists but can't be read holds every automatic update, as the fork list does.
            var ignores = PackagePolicyStore.TryLoadIgnores(out string ignoreProblem, profileDir, now);
            var options = PackagePolicyStore.TryLoadOptions(out string optionsProblem, profileDir);
            if (ignoreProblem.Length > 0 || optionsProblem.Length > 0)
            {
                Write(s => { s.LastCheck = now; s.Problem = $"Automatic updates wait: {(ignoreProblem.Length > 0 ? ignoreProblem : optionsProblem)}."; return s; }, profileDir);
                return true;
            }
            var (updates, _) = PackageEngine.FilterUpdates(rawUpdates, installed, forks, ignores, now);
            var before = Read(profileDir).Results.ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);
            List<Result> results = [];
            Result Of(PackageEntry e, string state, string message) => new(e.Key, e.Name, e.Manager, e.Version, e.NewVersion, state, message, now);

            // Detected forks (a custom build tag, a different install folder) are added to My forks and held, as in Windows apps.
            var held = PackageForkDetector.Apply(PackageForkDetector.Detect(updates, installed, apps), profileDir);
            var heldKeys = held.Select(f => f.Entry.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            results.AddRange(held.Select(f => Of(f.Entry, Held, f.Reason + ". It is in My forks now.")));

            List<(PackageEntry Entry, PackageOperationOptions Options)> start = [];
            foreach (var entry in updates.Where(u => !heldKeys.Contains(u.Key)))
            {
                // PC-29: rows from an explicit-only WinGet section (or ambiguous section) are held.
                if (!string.IsNullOrEmpty(entry.ExplicitOnlyReason))
                {
                    results.Add(Of(entry, Held, entry.ExplicitOnlyReason));
                    continue;
                }
                var saved = options.TryGetValue(PackagePolicyStore.OptionKey(entry.Manager, entry.Id), out var o) ? o : new();
                if (saved.Version.Length > 0) continue; // pinned to a version: the owner's choice
                // Audit issue 130: a placeholder version ("Unknown", "<", "latest") is not an exact identity either.
                if (entry.IsTruncatedId || string.IsNullOrWhiteSpace(entry.Version) || string.IsNullOrWhiteSpace(entry.NewVersion)
                    || PackageVersionComparer.IsUnknown(entry.Version) || PackageVersionComparer.IsUnknown(entry.NewVersion))
                {
                    results.Add(Of(entry, Held, "the manager doesn't identify it exactly; update it from Windows apps"));
                    continue;
                }
                // Audit issue 148: options saved for a manual install that need the owner (an interactive installer, no hash
                // check) are never applied unattended; only the scope, architecture, source, folder and elevation carry over.
                if (saved.Interactive || saved.SkipHashCheck || saved.IncludePrerelease)
                {
                    results.Add(Of(entry, Held, "its saved options (interactive installer, skipped hash check or previews) need you; update it from Windows apps"));
                    continue;
                }
                saved = new(saved.Scope, "", saved.Architecture, saved.RunAsAdministrator, Source: saved.Source, Location: saved.Location);
                // The same version failed (or reported success but is still offered) less than a day ago: not tried again yet.
                if (before.TryGetValue(entry.Key, out var last) && last.To == entry.NewVersion && last.State is Failed or Installed && now - last.At < RetryFailed) continue;
                if (saved.Source.Length == 0 && entry.Source.Length > 0) saved = saved with { Source = entry.Source };
                start.Add((entry, saved));
            }
            Write(s => { s.LastCheck = now; s.Problem = ""; foreach (var r in results) { s.Results.RemoveAll(x => x.Key.Equals(r.Key, StringComparison.OrdinalIgnoreCase)); s.Results.Add(r); } return s; }, profileDir);

            foreach (var (entry, opts) in start)
            {
                // Audit issue 142: the pending check and the enqueue run together on the queue's thread (the UI's in the app).
                var item = queue.OnQueueThread(() => queue.Pending(entry.Key) ? null : queue.Enqueue(entry, PackageOperationKind.Update, opts, profileDir, PackageAppAction.WaitForClose, unattended: true));
                if (item == null) continue;
                Record(Of(entry, Queued, ""), profileDir);
                _ = item.Completion.Task.ContinueWith(done =>
                {
                    var r = done.Result;
                    string state = item.State switch
                    {
                        PackageQueueState.Succeeded or PackageQueueState.RestartRequired => Installed,
                        PackageQueueState.BlockedFork => Held,
                        PackageQueueState.BlockedIgnored or PackageQueueState.Cancelled => Skipped,
                        PackageQueueState.Deferred => Waiting,
                        _ => Failed,
                    };
                    Record(Of(entry, state, item.State == PackageQueueState.RestartRequired ? "Restart Windows to finish." : r.Message ?? "") with { At = DateTime.UtcNow }, profileDir);
                }, TaskContinuationOptions.OnlyOnRanToCompletion);
            }
            return true;
        }
        finally { passing.Release(); }
    }
}
