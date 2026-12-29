using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;

namespace FileExplorer;

internal enum PackageQueueState
{
    Queued,
    WaitingForInstaller,
    // MAINT-75: waiting for the package's app to close; holds no queue slot.
    WaitingForApp,
    Running,
    Succeeded,
    Failed,
    Cancelled,
    RestartRequired,
    BlockedFork,
    BlockedIgnored,
    // MAINT-109: an automatic update that needs administrator rights while no approved session runs; the next check tries again.
    Deferred,
}

internal sealed class PackageQueueItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;
    void Notify(string name) => PropertyChanged?.Invoke(this, new(name));

    internal string TicketId { get; } = Guid.NewGuid().ToString("N")[..8];
    public PackageManagerId Manager { get; }
    public string ManagerName => PackageManagerNames.Display(Manager);
    public string PackageId { get; }
    public string PackageName { get; }
    public PackageOperationKind Operation { get; }
    public string ActionLabel => Operation.ToString();
    public PackageOperationOptions Options { get; internal set; }
    public string InstalledVersion { get; }
    public string InstallLocation { get; }
    internal PackageEntry Entry { get; }

    PackageQueueState state = PackageQueueState.Queued;
    public PackageQueueState State { get => state; internal set { if (state != value) { state = value; Notify(nameof(State)); Notify(nameof(StateLabel)); Notify(nameof(CanCancel)); Notify(nameof(CanRetry)); } } }
    public string StateLabel => State switch
    {
        PackageQueueState.Queued => "Queued",
        PackageQueueState.WaitingForInstaller => "Waiting for Windows Installer",
        PackageQueueState.WaitingForApp => "Waiting for the app to close",
        PackageQueueState.Running => "Running",
        PackageQueueState.Succeeded => "Succeeded",
        PackageQueueState.Failed => "Failed",
        PackageQueueState.Cancelled => "Cancelled",
        PackageQueueState.RestartRequired => "Restart required",
        PackageQueueState.BlockedFork => "Not run: marked as your fork",
        PackageQueueState.BlockedIgnored => "Not run: updates ignored",
        PackageQueueState.Deferred => "Waiting for administrator access",
        _ => State.ToString(),
    };

    string message = "";
    public string Message { get => message; internal set { if (message != value) { message = value; Notify(nameof(Message)); } } }

    readonly StringBuilder outputLog = new();
    public string Output { get { lock (outputLog) return outputLog.ToString(); } }
    const int OutputLimit = 64 * 1024;

    // MAINT-69: progress read from the manager's output (percentages or "x MB / y MB"); null while unknown.
    double? progress;
    public double? Progress { get => progress; internal set { if (progress != value) { progress = value; Notify(nameof(Progress)); } } }
    internal int OutputVersion { get; private set; }

    internal void AppendOutput(string line)
    {
        string text = (line ?? "").Trim();
        if (ParseProgress(text) is { } value)
        {
            Progress = value;
            if (ProgressOnly(text)) return;
        }
        if (text is "-" or "\\" or "|" or "/") return;
        lock (outputLog)
        {
            outputLog.AppendLine(line);
            if (outputLog.Length > OutputLimit) outputLog.Remove(0, outputLog.Length - OutputLimit * 3 / 4);
            OutputVersion++;
        }
        Notify(nameof(Output));
    }

    static readonly System.Text.RegularExpressions.Regex PercentPattern = new(@"(\d{1,3}(?:[.,]\d+)?)\s*%");
    static readonly System.Text.RegularExpressions.Regex SizePattern = new(@"([\d.,]+)\s*(B|KB|MB|GB|KiB|MiB|GiB)\s*/\s*([\d.,]+)\s*(B|KB|MB|GB|KiB|MiB|GiB)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    internal static double? ParseProgress(string text)
    {
        if (text.Length == 0 || text.Length > 200) return null;
        var size = SizePattern.Match(text);
        if (size.Success && Number(size.Groups[1].Value) is { } done && Number(size.Groups[3].Value) is { } total && total > 0)
        {
            double a = done * Unit(size.Groups[2].Value), b = total * Unit(size.Groups[4].Value);
            if (b > 0 && a <= b) return a / b;
        }
        var matches = PercentPattern.Matches(text);
        if (matches.Count > 0 && Number(matches[^1].Groups[1].Value) is { } percent && percent <= 100) return percent / 100;
        return null;
    }

    static bool ProgressOnly(string text)
    {
        string rest = SizePattern.Replace(PercentPattern.Replace(text, ""), "");
        return rest.All(c => char.IsWhiteSpace(c) || c is '█' or '▒' or '▓' or '░' or '#' or '=' or '-' or '>' or '[' or ']' or '|' or '\\' or '/' or '.');
    }

    static double? Number(string text) =>
        double.TryParse(text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : null;

    static double Unit(string unit) => unit.ToUpperInvariant() switch
    {
        "KB" or "KIB" => 1024d,
        "MB" or "MIB" => 1024d * 1024,
        "GB" or "GIB" => 1024d * 1024 * 1024,
        _ => 1d,
    };

    public bool CanCancel => State is PackageQueueState.Queued or PackageQueueState.WaitingForInstaller or PackageQueueState.WaitingForApp or PackageQueueState.Running;
    public bool CanRetry => State is PackageQueueState.Failed or PackageQueueState.Cancelled or PackageQueueState.Deferred;
    // MAINT-109: started by the automatic updates, not by the owner: it never asks for administrator permission.
    internal bool Unattended { get; init; }
    public bool RetryAsAdmin { get; internal set; }
    public bool RetryInteractive { get; internal set; }
    public bool RetrySkipHash { get; internal set; }
    public PackageResolution Resolution { get; internal set; }
    // MAINT-75: the running app found when the update failed, and what the next attempt does about it.
    internal IReadOnlyList<RunningApp> RunningApps { get; set; } = [];
    internal PackageAppAction AppAction { get; set; }
    // MAINT-102: every running app's name once, windowed apps first; the card shows them as chips.
    internal IReadOnlyList<string> AppList => RunningApps.Where(a => a.HasWindow).Concat(RunningApps).Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal CancellationTokenSource CancelSource { get; } = new();
    internal TaskCompletionSource<PackageOperationResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // MAINT-81: the operation the owner started; its follow-up steps, retries and resolutions replace its card.
    internal PackageQueueItem Origin { get; init; }
    internal PackageQueueItem Shown => Origin ?? this;
    public string Step { get; internal set; } = "";
    internal void SeedOutput(string earlier)
    {
        if (string.IsNullOrWhiteSpace(earlier)) return;
        lock (outputLog) { outputLog.AppendLine(earlier.TrimEnd()).AppendLine("――――"); OutputVersion++; }
    }

    internal PackageQueueItem(PackageEntry entry, PackageOperationKind operation, PackageOperationOptions options)
    {
        Entry = entry;
        Manager = entry.Manager;
        PackageId = entry.Id;
        PackageName = entry.Name;
        Operation = operation;
        Options = options ?? new();
        InstalledVersion = entry.Version ?? "";
        InstallLocation = entry.InstallLocation ?? "";
    }
}

// MAINT-56, MAINT-57, MAINT-59: Serialized package operation queue with hard gate, MSI wait, cancel, retry and elevation routing.
internal sealed class PackageQueue
{
    readonly int maxConcurrent;
    readonly SemaphoreSlim globalGate;
    readonly Dictionary<PackageManagerId, SemaphoreSlim> managerGates = [];
    readonly Func<PackageManagerId, PackageManagerStatus> statusLookup;
    readonly Func<PackageManagerId, Task> onManagerCompleted;
    readonly Func<bool> probeInstallerBusy;
    readonly TimeSpan installerWaitLimit;
    readonly TimeSpan installerPollInterval;
    readonly IRunningApps runningApps;
    readonly TimeSpan appPollInterval;

    internal ObservableCollection<PackageQueueItem> Items { get; } = [];
#if DEBUG
    internal static int ElevatedRunsForVerification;
#endif
    internal event Action Changed;

    // MAINT-109: one queue for the whole app, so the automatic updates and the owner's own operations never run side by
    // side. Its managers' states come from whoever detected them last (Windows apps or the automatic check).
    // Audit issue 142: created once, whichever thread asks first.
    static readonly Lazy<PackageQueue> shared = new(() => new(id => StatusesNow.FirstOrDefault(s => s.Id == id), id => { ManagerCompleted?.Invoke(id); return Task.CompletedTask; }));
    internal static PackageManagerStatus[] StatusesNow { get; set; } = [];
    internal static event Action<PackageManagerId> ManagerCompleted;
    internal static PackageQueue Shared => shared.Value;
    // The thread Items belongs to (the app's UI thread when there is one); background callers change the queue through it.
    readonly System.Windows.Threading.Dispatcher owner = System.Windows.Application.Current?.Dispatcher;
    internal T OnQueueThread<T>(Func<T> action) => owner == null || owner.CheckAccess() || owner.HasShutdownStarted ? action() : owner.Invoke(action);
    /// The queue's live (not finished) operations for this package.
    internal bool Pending(string key) => Items.ToArray().Any(i => i.Entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase)
        && i.State is PackageQueueState.Queued or PackageQueueState.WaitingForInstaller or PackageQueueState.WaitingForApp or PackageQueueState.Running);

    internal PackageQueue(
        Func<PackageManagerId, PackageManagerStatus> statusLookup,
        Func<PackageManagerId, Task> onManagerCompleted = null,
        int maxConcurrent = 1,
        Func<bool> probeInstallerBusy = null,
        TimeSpan? installerWaitLimit = null,
        TimeSpan? installerPollInterval = null,
        IRunningApps runningApps = null,
        TimeSpan? appPollInterval = null)
    {
        this.statusLookup = statusLookup;
        this.onManagerCompleted = onManagerCompleted;
        this.maxConcurrent = Math.Max(1, maxConcurrent);
        globalGate = new(this.maxConcurrent, this.maxConcurrent);
        this.probeInstallerBusy = probeInstallerBusy ?? MaintenanceApps.InstallerBusy;
        this.installerWaitLimit = installerWaitLimit ?? TimeSpan.FromMinutes(10);
        this.installerPollInterval = installerPollInterval ?? TimeSpan.FromSeconds(2);
        this.runningApps = runningApps ?? RunningApps.Current;
        this.appPollInterval = appPollInterval ?? TimeSpan.FromSeconds(2);
        foreach (var id in PackageManagerNames.All) managerGates[id] = new(1, 1);
    }

    internal PackageQueueItem Enqueue(PackageEntry entry, PackageOperationKind operation, PackageOperationOptions options, string profileDir = null, PackageAppAction appAction = PackageAppAction.None,
        PackageQueueItem replaces = null, string step = "", bool unattended = false)
    {
        var item = new PackageQueueItem(entry, operation, options) { AppAction = appAction, Origin = replaces?.Shown, Step = step ?? "", Unattended = unattended };
        int at = replaces != null ? Items.IndexOf(replaces) : -1;
        if (at >= 0) { item.SeedOutput(replaces.Output); Items[at] = item; }
        else Items.Add(item);

        // MAINT-59 point (2): Hard gate at queue time.
        string targetVer = !string.IsNullOrWhiteSpace(item.Options.Version) ? item.Options.Version : entry.NewVersion;
        var decision = PackageGate.CheckStored(entry.Manager, entry.Id, targetVer, entry.InstallLocation, operation, profileDir);
        if (!decision.Allowed)
        {
            item.State = decision.Outcome == PackageOperationOutcome.BlockedFork
                ? PackageQueueState.BlockedFork
                : PackageQueueState.BlockedIgnored;
            item.Message = decision.Reason;
            item.Completion.TrySetResult(new(decision.Outcome, -1, decision.Reason));
            Changed?.Invoke();
            return item;
        }

        _ = RunItemAsync(item, profileDir);
        Changed?.Invoke();
        return item;
    }

    internal void Cancel(PackageQueueItem item)
    {
        if (item == null || !item.CanCancel) return;
        item.CancelSource.Cancel();
        if (item.State == PackageQueueState.Queued)
        {
            item.State = PackageQueueState.Cancelled;
            item.Message = "Cancelled before starting.";
            item.Completion.TrySetResult(new(PackageOperationOutcome.Cancelled, -1, item.Message));
            Changed?.Invoke();
        }
    }

    // MAINT-69: queue header actions.
    internal void CancelAll()
    {
        foreach (var item in Items.Where(i => i.CanCancel).ToArray()) Cancel(item);
    }

    internal void ClearFinished()
    {
        foreach (var item in Items.Where(i => !i.CanCancel).ToArray()) Items.Remove(item);
        Changed?.Invoke();
    }

    // MAINT-71: uninstall, and only when that succeeded install the new version (same options, source and scope).
    internal async Task Reinstall(PackageQueueItem item, string profileDir = null)
    {
        if (item == null || item.Resolution != PackageResolution.Reinstall) return;
        item.Resolution = PackageResolution.None;
        Changed?.Invoke();
        // MAINT-81: both steps take the card of the update the owner started; a failed removal offers this again.
        var origin = item.Shown;
        var opts = origin.Options with { RunAsAdministrator = origin.Options.RunAsAdministrator || item.Options.RunAsAdministrator };
        string target = !string.IsNullOrWhiteSpace(opts.Version) ? opts.Version : origin.Entry.NewVersion ?? "";
        string old = string.IsNullOrWhiteSpace(origin.InstalledVersion) ? "the installed version" : origin.InstalledVersion;
        var removal = Enqueue(origin.Entry, PackageOperationKind.Uninstall, opts with { Version = "" }, profileDir, replaces: item, step: "Step 1 of 2: removing " + old);
        var removed = await removal.Completion.Task; // stays on the caller's (UI) thread: Items is changed there
        if (removed.Outcome is PackageOperationOutcome.Succeeded or PackageOperationOutcome.RestartRequired)
            await Enqueue(origin.Entry, PackageOperationKind.Install, opts, profileDir, replaces: removal, step: "Step 2 of 2: installing " + (target.Length > 0 ? target : "the new version")).Completion.Task;
        else if (removed.Outcome == PackageOperationOutcome.Failed)
        {
            removal.Resolution = PackageResolution.Reinstall;
            Changed?.Invoke();
        }
    }

    // MAINT-74: the failed update left the app uninstalled; install the new version with the same options.
    internal PackageQueueItem InstallMissing(PackageQueueItem item, string profileDir = null)
    {
        if (item == null || item.Resolution != PackageResolution.InstallMissing) return null;
        item.Resolution = PackageResolution.None;
        Changed?.Invoke();
        return Enqueue(item.Entry, PackageOperationKind.Install, item.Options with { MatchName = "" }, profileDir, replaces: item);
    }

    // MAINT-75: update again, closing the app first and reopening it after, or once the owner has closed it
    // (waiting holds no queue slot, so the next updates go on meanwhile).
    internal PackageQueueItem UpdateWithApp(PackageQueueItem item, PackageAppAction action, string profileDir = null)
    {
        if (item == null || item.Resolution != PackageResolution.AppInUse || action == PackageAppAction.None) return null;
        item.Resolution = PackageResolution.None;
        Changed?.Invoke();
        return Enqueue(item.Entry, item.Operation, item.Options, profileDir, action, replaces: item);
    }

    // MAINT-102: stop waiting for the app to close and close it now (it is reopened after the update).
    internal void CloseNow(PackageQueueItem item)
    {
        if (item?.State != PackageQueueState.WaitingForApp) return;
        item.AppAction = PackageAppAction.CloseAndReopen;
        item.Message = "Closing the app…";
        Changed?.Invoke();
    }

    internal PackageQueueItem Retry(PackageQueueItem item, bool? asAdmin = null, bool? interactive = null, bool? skipHash = null, string profileDir = null, string location = null)
    {
        if (location != null) item.Resolution = PackageResolution.None;
        var opts = item.Options with
        {
            Location = location ?? item.Options.Location,
            RunAsAdministrator = asAdmin ?? item.Options.RunAsAdministrator,
            Interactive = interactive ?? item.Options.Interactive,
            SkipHashCheck = skipHash ?? item.Options.SkipHashCheck,
        };
        return Enqueue(item.Entry, item.Operation, opts, profileDir, replaces: item, step: item.Step);
    }

    async Task RunItemAsync(PackageQueueItem item, string profileDir)
    {
        var cancel = item.CancelSource.Token;
        bool globalHeld = false, mgrHeld = false;
        IReadOnlyList<RunningApp> closed = [];
        try
        {
            // MAINT-75: wait for the app to close before taking a queue slot.
            if (item.AppAction == PackageAppAction.WaitForClose)
            {
                var open = runningApps.Find(item.Entry, item.InstalledVersion);
                if (open.Count > 0)
                {
                    item.RunningApps = open;
                    item.State = PackageQueueState.WaitingForApp;
                    item.Message = "";
                    Changed?.Invoke();
                    // MAINT-102: Close and update switches the wait to closing the app.
                    while (item.AppAction == PackageAppAction.WaitForClose && (item.RunningApps = runningApps.Find(item.Entry, item.InstalledVersion)).Count > 0)
                        await Task.Delay(appPollInterval, cancel).ConfigureAwait(false);
                    if (item.AppAction == PackageAppAction.WaitForClose) item.RunningApps = [];
                    item.State = PackageQueueState.Queued;
                    item.Message = "";
                    Changed?.Invoke();
                }
            }
            await globalGate.WaitAsync(cancel).ConfigureAwait(false);
            globalHeld = true;
            await managerGates[item.Manager].WaitAsync(cancel).ConfigureAwait(false);
            mgrHeld = true;

            // MAINT-59 point (3): Re-apply hard gate at operation start.
            string targetVer = !string.IsNullOrWhiteSpace(item.Options.Version) ? item.Options.Version : item.Entry.NewVersion;
            var decision = PackageGate.CheckStored(item.Manager, item.PackageId, targetVer, item.InstallLocation, item.Operation, profileDir);
            if (!decision.Allowed)
            {
                Finish(item, new(decision.Outcome, -1, decision.Reason));
                return;
            }

            // MAINT-56: Before WinGet/Chocolatey, wait cancellably up to 10 min while another Windows Installer operation runs.
            if (item.Manager is PackageManagerId.WinGet or PackageManagerId.Chocolatey && probeInstallerBusy())
            {
                item.State = PackageQueueState.WaitingForInstaller;
                item.Message = "Waiting for another Windows Installer operation to finish…";
                Changed?.Invoke();
                var deadline = DateTime.UtcNow + installerWaitLimit;
                while (probeInstallerBusy())
                {
                    if (DateTime.UtcNow >= deadline)
                    {
                        Finish(item, new(PackageOperationOutcome.InstallerBusy, 1618, "Another installation is running."));
                        return;
                    }
                    await Task.Delay(installerPollInterval, cancel).ConfigureAwait(false);
                }
            }

            // MAINT-75: close the app (as its close button would) and reopen it after the update.
            if (item.AppAction == PackageAppAction.CloseAndReopen)
            {
                var open = runningApps.Find(item.Entry, item.InstalledVersion);
                if (open.Count > 0)
                {
                    item.RunningApps = open;
                    item.Message = "Closing the app…";
                    Changed?.Invoke();
                    closed = open;
                    if (!await runningApps.CloseAsync(open, cancel).ConfigureAwait(false))
                    {
                        item.RunningApps = runningApps.Find(item.Entry, item.InstalledVersion);
                        closed = [.. open.Where(a => item.RunningApps.All(r => r.Pid != a.Pid))]; // reopen only what did close
                        Finish(item, new(PackageOperationOutcome.Failed, -1, "The app did not close. Close it, or update when it closes.", Resolution: PackageResolution.AppInUse));
                        return;
                    }
                }
            }

            // Audit issue 131: after the waits, an unattended update checks again that it may still run now.
            if (item.Unattended && UnattendedBlock(item, targetVer, profileDir) is { } block)
            {
                Finish(item, block);
                return;
            }

            item.State = PackageQueueState.Running;
            item.Message = $"{item.ActionLabel} running…";
            Changed?.Invoke();

            var adapter = PackageEngine.GetAdapter(item.Manager);
            var status = statusLookup(item.Manager);
            if (status == null || status.State != PackageManagerState.Ready)
            {
                Finish(item, new(PackageOperationOutcome.Failed, -1, $"{adapter.DisplayName} is not ready."));
                return;
            }

            var result = await ExecuteAsync(item, adapter, status, targetVer, profileDir, cancel).ConfigureAwait(false);

            // MAINT-76, MAINT-77: known WinGet failures retried once without asking: an update that needs an install
            // folder goes into the folder the app is installed in; an app WinGet cannot find by ID is found by its name.
            if (item.Operation == PackageOperationKind.Update && item.Manager == PackageManagerId.WinGet)
            {
                string folder = item.InstallLocation.Length > 0 ? item.InstallLocation : item.Entry.DesktopApp?.Location ?? "";
                // Audit issue 130: never unattended: a name match may be another package than the ID that was checked.
                if (result.Resolution == PackageResolution.MatchByName && !item.Unattended && string.IsNullOrEmpty(item.Options.MatchName) && item.PackageName.Length > 0)
                {
                    item.AppendOutput($"WinGet could not find the app by its ID; retrying by its name ({item.PackageName}).");
                    item.Options = item.Options with { MatchName = item.PackageName };
                    result = await ExecuteAsync(item, adapter, status, targetVer, profileDir, cancel).ConfigureAwait(false);
                }
                if (result.Resolution == PackageResolution.ChooseLocation && string.IsNullOrEmpty(item.Options.Location) && folder.Length is > 0 and <= 248 && Path.IsPathFullyQualified(folder))
                {
                    item.AppendOutput($"WinGet needs an install folder; retrying in the app's current folder ({folder}).");
                    item.Options = item.Options with { Location = folder };
                    result = await ExecuteAsync(item, adapter, status, targetVer, profileDir, cancel).ConfigureAwait(false);
                }
            }
            // MAINT-109: an unattended update a manager says needs administrator rights runs once more in the session (silently
            // started, or waiting for the next check), as Retry as administrator would.
            if (item.Unattended && result.Outcome == PackageOperationOutcome.NeedsAdmin && result.RetryAsAdmin && !item.Options.RunAsAdministrator)
            {
                item.AppendOutput("Needs administrator rights; running it in the administrator session.");
                item.Options = item.Options with { RunAsAdministrator = true };
                result = await ExecuteAsync(item, adapter, status, targetVer, profileDir, cancel).ConfigureAwait(false);
            }
            if (result.Resolution == PackageResolution.MatchByName) result = result with { Resolution = PackageResolution.None };
            result = await CheckAfterUpdateAsync(item, adapter, status, result, cancel).ConfigureAwait(false);

            Finish(item, result);
            if ((result.Outcome is PackageOperationOutcome.Succeeded or PackageOperationOutcome.RestartRequired || result.Resolution == PackageResolution.InstallMissing) && onManagerCompleted != null)
            {
                try { await onManagerCompleted(item.Manager).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException)
        {
            Finish(item, new(PackageOperationOutcome.Cancelled, -1, "Cancelled."));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or JsonException or System.ComponentModel.Win32Exception)
        {
            Finish(item, new(PackageOperationOutcome.Failed, -1, ex.Message));
        }
        finally
        {
            if (mgrHeld) managerGates[item.Manager].Release();
            if (globalHeld) globalGate.Release();
            // MAINT-75: reopen what the update closed, whatever its outcome.
            if (closed.Count > 0) runningApps.Reopen(closed);
        }
    }

    /// Audit issue 131: automatic updates still on, the manager still enabled and ready, the app still closed, and the forks,
    /// ignores and version pins as stored now (an unreadable list holds it). Null when the update may start.
    PackageOperationResult UnattendedBlock(PackageQueueItem item, string targetVer, string profileDir)
    {
        if (!AutoUpdateOn())
            return new(PackageOperationOutcome.Cancelled, -1, "Automatic updates were turned off.");
        if (!PackageEngine.IsManagerEnabled(item.Manager) || statusLookup(item.Manager) is not { State: PackageManagerState.Ready })
            return new(PackageOperationOutcome.Cancelled, -1, "The package manager was turned off or is no longer ready.");
        if (item.AppAction == PackageAppAction.WaitForClose && runningApps.Find(item.Entry, item.InstalledVersion).Count > 0)
            return new(PackageOperationOutcome.Cancelled, -1, "The app was opened again; the next check updates it.");
        var ignores = PackagePolicyStore.TryLoadIgnores(out string ignoreProblem, profileDir);
        var options = PackagePolicyStore.TryLoadOptions(out string optionsProblem, profileDir);
        if (ignoreProblem.Length > 0 || optionsProblem.Length > 0)
            return new(PackageOperationOutcome.Cancelled, -1, (ignoreProblem.Length > 0 ? ignoreProblem : optionsProblem) + "; not updated automatically.");
        if (options.TryGetValue(PackagePolicyStore.OptionKey(item.Manager, item.PackageId), out var saved) && (saved.Version.Length > 0 || saved.Interactive || saved.SkipHashCheck))
            return new(PackageOperationOutcome.Cancelled, -1, "Its saved options changed; update it from Windows apps.");
        if (ignores.Any(i => i.Manager == item.Manager && i.PackageId.Equals(item.PackageId, StringComparison.OrdinalIgnoreCase) && i.Covers(targetVer, DateTime.UtcNow)))
            return new(PackageOperationOutcome.BlockedIgnored, -1, "This update was ignored meanwhile.");
        var decision = PackageGate.CheckStored(item.Manager, item.PackageId, targetVer, item.InstallLocation, item.Operation, profileDir);
        return decision.Allowed ? null : new(decision.Outcome, -1, decision.Reason);
    }
    /// Whether automatic updates are on now (verification points it at its own switch).
    internal Func<bool> AutoUpdateOn = () => Settings.PackagesAutoUpdate;

    async Task<PackageOperationResult> ExecuteAsync(PackageQueueItem item, IPackageManagerAdapter adapter, PackageManagerStatus status, string targetVer, string profileDir, CancellationToken cancel)
    {
            // Audit issue 131: each run of an unattended update (its retries included) checks again that it may run now.
            if (item.Unattended && UnattendedBlock(item, targetVer, profileDir) is { } blocked) return blocked;
            bool elevated = adapter.NeedsElevation(item.Operation, item.Options, item.Entry);
            PackageOperationResult result;
            if (elevated && item.Unattended && !await (SilentAdminForVerification ?? (c => AdministratorSession.Enable(c, prompt: false)))(cancel).ConfigureAwait(false))
                // MAINT-109: an unattended operation uses the session only if it runs, or the registered task starts it silently.
                result = new(PackageOperationOutcome.NeedsAdmin, -1, NoAdminSession);
            else if (elevated && item.Unattended && UnattendedBlock(item, targetVer, profileDir) is { } late)
                result = late; // changed while the administrator session started
            else if (elevated)
            {
                string payload = PackageOperationWorker.SerializeRequest(item.Manager, item.PackageId, item.Operation, item.Options, item.InstalledVersion, item.InstallLocation, targetVer);
                bool streamed = false;
#if DEBUG
                // Under the package fixture the administrator session is simulated in-process with the elevated worker's own code.
                if (!string.IsNullOrWhiteSpace(PackageRunner.ActiveFixtureDirectory))
                {
                    Interlocked.Increment(ref ElevatedRunsForVerification);
                    result = await PackageOperationWorker.ExecuteAsync(payload, profileDir ?? Settings.Dir, cancel, onOutput: line => { streamed = true; item.AppendOutput(line); }).ConfigureAwait(false);
                }
                else
#endif
                (result, streamed) = await RunElevated(payload, profileDir, item.Unattended, line => item.AppendOutput(line), cancel).ConfigureAwait(false);
                if (!streamed)
                    foreach (string line in (result.Output ?? "").Split('\n')) item.AppendOutput(line.TrimEnd('\r'));
            }
            else
            {
                var procReq = adapter.BuildOperationRequest(status, item.PackageId, item.Operation, item.Options, item.InstalledVersion);
                var response = await PackageRunner.Current.RunAsync(procReq, cancel, line => item.AppendOutput(line)).ConfigureAwait(false);
                result = adapter.ClassifyOperationResult(item.Operation, response);
            }
            return result;
    }

    // MAINT-74, MAINT-75: after an update, check what is really installed when it matters:
    // - a failed update whose app is gone (WinGet removed the old version first) offers Install;
    // - an update reported as done while the app runs, with the old version still installed, is a running-app failure
    //   (WinGet reports success when a running Store app blocks its update);
    // - a running-app failure offers closing the app or waiting for it when Pathweft finds it running.
    async Task<PackageOperationResult> CheckAfterUpdateAsync(PackageQueueItem item, IPackageManagerAdapter adapter, PackageManagerStatus status, PackageOperationResult result, CancellationToken cancel)
    {
        // a running-app failure of an install or uninstall keeps the plain Retry
        if (item.Operation != PackageOperationKind.Update) return result.Resolution == PackageResolution.AppInUse ? result with { Resolution = PackageResolution.None } : result;
        bool failed = result.Outcome == PackageOperationOutcome.Failed && result.Resolution is PackageResolution.None or PackageResolution.AppInUse;
        IReadOnlyList<RunningApp> open = [];
        if (result.Outcome == PackageOperationOutcome.Succeeded || result.Resolution == PackageResolution.AppInUse)
            open = runningApps.Find(item.Entry, item.InstalledVersion);
        bool knownChange = !PackageVersionComparer.IsUnknown(item.InstalledVersion) && item.Entry.NewVersion.Length > 0 && !PackageVersionComparer.IsUnknown(item.Entry.NewVersion);
        bool checkSuccess = result.Outcome == PackageOperationOutcome.Succeeded && open.Count > 0 && knownChange;
        if (failed && result.Resolution == PackageResolution.None || checkSuccess)
        {
            var (complete, installed) = await InstalledEntryAsync(item, adapter, status, cancel).ConfigureAwait(false);
            if (complete && installed == null && failed && result.Resolution == PackageResolution.None)
                return result with
                {
                    Message = "The old version was removed, but the new version did not install. Install it to restore the app.",
                    Resolution = PackageResolution.InstallMissing, RetryAsAdmin = false, RetryInteractive = false, RetrySkipHash = false,
                };
            if (checkSuccess && complete && installed != null && SameVersion(installed.Version, item.InstalledVersion) && !SameVersion(installed.Version, item.Entry.NewVersion))
                result = new(PackageOperationOutcome.Failed, result.ExitCode, $"WinGet reported success, but {item.PackageName} is still {item.InstalledVersion} because it is running.", result.Output, Resolution: PackageResolution.AppInUse);
        }
        if (result.Resolution != PackageResolution.AppInUse) return result;
        item.RunningApps = open;
        return open.Count > 0
            ? result with { Message = "The app is running. Close it and update, or update when it closes.", RetryAsAdmin = false, RetryInteractive = false }
            : result with { Resolution = PackageResolution.None };
    }

    static bool SameVersion(string a, string b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    static async Task<(bool Complete, PackageEntry Entry)> InstalledEntryAsync(PackageQueueItem item, IPackageManagerAdapter adapter, PackageManagerStatus status, CancellationToken cancel)
    {
        PackageListResult listed;
        try { listed = await adapter.ListInstalledAsync(PackageRunner.Current, status, cancel).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or JsonException) { return (false, null); }
        if (listed == null || listed.Incomplete || listed.Entries.Length == 0) return (false, null);
        var entry = listed.Entries.FirstOrDefault(e => e.Id.Equals(item.PackageId, StringComparison.OrdinalIgnoreCase)
            || e.IsTruncatedId && item.PackageId.StartsWith(e.Id.TrimEnd('…'), StringComparison.OrdinalIgnoreCase)
            || e.Name.Equals(item.PackageName, StringComparison.OrdinalIgnoreCase));
        return (true, entry);
    }

    // MAINT-57/70: the typed request runs in Pathweft's approved administrator session.
    // MAINT-109: an unattended operation never shows a permission prompt; without a session it waits for the next automatic check.
    internal static Func<CancellationToken, Task<bool>> SilentAdminForVerification;
    const string NoAdminSession = "Needs administrator access and no administrator session is running; the next automatic check tries again.";
    static async Task<(PackageOperationResult Result, bool Streamed)> RunElevated(string payload, string profileDir, bool unattended, Action<string> onOutput, CancellationToken cancel)
    {
        await using var client = new MaintenanceClient();
        MaintenanceReply finalReply = null;
        bool streamed = false;
        try
        {
            await client.Stream(new("package-operation", payload, profileDir ?? Settings.Dir, null), reply =>
            {
                if (reply.More)
                {
                    streamed = true;
                    onOutput?.Invoke(reply.Message);
                }
                else finalReply = reply;
            }, cancel, prompt: !unattended).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (ClassifyElevatedError(ex, client.Connected, unattended), streamed);
        }
        if (finalReply == null || !finalReply.Ok)
        {
            string msg = finalReply?.Message ?? "Maintenance worker exited before returning its result";
            bool adminCancelled = msg.Contains("Administrator permission cancelled", StringComparison.OrdinalIgnoreCase);
            return (new(adminCancelled ? PackageOperationOutcome.AdminCancelled : PackageOperationOutcome.Failed, -1, msg), streamed);
        }
        var parsed = JsonSerializer.Deserialize<PackageOperationResult>(finalReply.Message)
            ?? new(PackageOperationOutcome.Failed, -1, "Invalid package operation response.");
        return (parsed, streamed);
    }

    static PackageOperationResult ClassifyElevatedError(Exception ex, bool connected, bool unattended)
    {
        if (unattended && !connected && ex is IOException)
            return new(PackageOperationOutcome.NeedsAdmin, -1, NoAdminSession);
        bool adminCancelled = ex.Message.Contains("Administrator permission cancelled", StringComparison.OrdinalIgnoreCase);
        return new(adminCancelled ? PackageOperationOutcome.AdminCancelled : PackageOperationOutcome.Failed, -1, ex.Message);
    }
#if DEBUG
    internal static PackageOperationResult ClassifyElevatedErrorForVerification(Exception ex, bool connected, bool unattended) =>
        ClassifyElevatedError(ex, connected, unattended);
#endif

    void Finish(PackageQueueItem item, PackageOperationResult result)
    {
        item.RetryAsAdmin = result.RetryAsAdmin;
        item.RetryInteractive = result.RetryInteractive;
        item.RetrySkipHash = result.RetrySkipHash;
        item.Resolution = result.Resolution;
        item.Message = result.Message;
        item.State = result.Outcome switch
        {
            PackageOperationOutcome.Succeeded => PackageQueueState.Succeeded,
            PackageOperationOutcome.RestartRequired => PackageQueueState.RestartRequired,
            PackageOperationOutcome.Cancelled or PackageOperationOutcome.AdminCancelled => PackageQueueState.Cancelled,
            PackageOperationOutcome.BlockedFork => PackageQueueState.BlockedFork,
            PackageOperationOutcome.BlockedIgnored => PackageQueueState.BlockedIgnored,
            PackageOperationOutcome.NeedsAdmin when item.Unattended => PackageQueueState.Deferred,
            _ => PackageQueueState.Failed,
        };
        item.Completion.TrySetResult(result);
        Changed?.Invoke();
    }
}
