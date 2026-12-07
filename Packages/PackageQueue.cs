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
    Running,
    Succeeded,
    Failed,
    Cancelled,
    RestartRequired,
    BlockedFork,
    BlockedIgnored,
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
    public PackageOperationOptions Options { get; }
    public string InstalledVersion { get; }
    public string InstallLocation { get; }
    internal PackageEntry Entry { get; }

    PackageQueueState state = PackageQueueState.Queued;
    public PackageQueueState State { get => state; internal set { if (state != value) { state = value; Notify(nameof(State)); Notify(nameof(StateLabel)); Notify(nameof(CanCancel)); Notify(nameof(CanRetry)); } } }
    public string StateLabel => State switch
    {
        PackageQueueState.Queued => "Queued",
        PackageQueueState.WaitingForInstaller => "Waiting for Windows Installer",
        PackageQueueState.Running => "Running",
        PackageQueueState.Succeeded => "Succeeded",
        PackageQueueState.Failed => "Failed",
        PackageQueueState.Cancelled => "Cancelled",
        PackageQueueState.RestartRequired => "Restart required",
        PackageQueueState.BlockedFork => "Not run: marked as your fork",
        PackageQueueState.BlockedIgnored => "Not run: updates ignored",
        _ => State.ToString(),
    };

    string message = "";
    public string Message { get => message; internal set { if (message != value) { message = value; Notify(nameof(Message)); } } }

    readonly StringBuilder outputLog = new();
    public string Output { get { lock (outputLog) return outputLog.ToString(); } }
    internal void AppendOutput(string line) { lock (outputLog) outputLog.AppendLine(line); Notify(nameof(Output)); }

    public bool CanCancel => State is PackageQueueState.Queued or PackageQueueState.WaitingForInstaller or PackageQueueState.Running;
    public bool CanRetry => State is PackageQueueState.Failed or PackageQueueState.Cancelled;
    public bool RetryAsAdmin { get; internal set; }
    public bool RetryInteractive { get; internal set; }
    public bool RetrySkipHash { get; internal set; }

    internal CancellationTokenSource CancelSource { get; } = new();
    internal TaskCompletionSource<PackageOperationResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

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

    internal ObservableCollection<PackageQueueItem> Items { get; } = [];
    internal event Action Changed;

    internal PackageQueue(
        Func<PackageManagerId, PackageManagerStatus> statusLookup,
        Func<PackageManagerId, Task> onManagerCompleted = null,
        int maxConcurrent = 1,
        Func<bool> probeInstallerBusy = null,
        TimeSpan? installerWaitLimit = null,
        TimeSpan? installerPollInterval = null)
    {
        this.statusLookup = statusLookup;
        this.onManagerCompleted = onManagerCompleted;
        this.maxConcurrent = Math.Max(1, maxConcurrent);
        globalGate = new(this.maxConcurrent, this.maxConcurrent);
        this.probeInstallerBusy = probeInstallerBusy ?? MaintenanceApps.InstallerBusy;
        this.installerWaitLimit = installerWaitLimit ?? TimeSpan.FromMinutes(10);
        this.installerPollInterval = installerPollInterval ?? TimeSpan.FromSeconds(2);
        foreach (var id in PackageManagerNames.All) managerGates[id] = new(1, 1);
    }

    internal PackageQueueItem Enqueue(PackageEntry entry, PackageOperationKind operation, PackageOperationOptions options, string profileDir = null)
    {
        var item = new PackageQueueItem(entry, operation, options);
        Items.Add(item);

        // MAINT-59 point (2): Hard gate at queue time.
        var forks = PackagePolicyStore.LoadForks(profileDir);
        var ignores = PackagePolicyStore.LoadIgnores(profileDir);
        string targetVer = !string.IsNullOrWhiteSpace(item.Options.Version) ? item.Options.Version : entry.NewVersion;
        var decision = PackageGate.Check(entry.Manager, entry.Id, targetVer, entry.InstallLocation, operation, forks, ignores);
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

    internal PackageQueueItem Retry(PackageQueueItem item, bool? asAdmin = null, bool? interactive = null, bool? skipHash = null, string profileDir = null)
    {
        var opts = item.Options with
        {
            RunAsAdministrator = asAdmin ?? item.Options.RunAsAdministrator,
            Interactive = interactive ?? item.Options.Interactive,
            SkipHashCheck = skipHash ?? item.Options.SkipHashCheck,
        };
        return Enqueue(item.Entry, item.Operation, opts, profileDir);
    }

    async Task RunItemAsync(PackageQueueItem item, string profileDir)
    {
        var cancel = item.CancelSource.Token;
        bool globalHeld = false, mgrHeld = false;
        try
        {
            await globalGate.WaitAsync(cancel).ConfigureAwait(false);
            globalHeld = true;
            await managerGates[item.Manager].WaitAsync(cancel).ConfigureAwait(false);
            mgrHeld = true;

            // MAINT-59 point (3): Re-apply hard gate at operation start.
            var forks = PackagePolicyStore.LoadForks(profileDir);
            var ignores = PackagePolicyStore.LoadIgnores(profileDir);
            string targetVer = !string.IsNullOrWhiteSpace(item.Options.Version) ? item.Options.Version : item.Entry.NewVersion;
            var decision = PackageGate.Check(item.Manager, item.PackageId, targetVer, item.InstallLocation, item.Operation, forks, ignores);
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

            bool elevated = adapter.NeedsElevation(item.Operation, item.Options, item.Entry);
            PackageOperationResult result;
            if (elevated)
            {
                string payload = PackageOperationWorker.SerializeRequest(item.Manager, item.PackageId, item.Operation, item.Options, item.InstalledVersion, item.InstallLocation, targetVer);
                await using var client = new MaintenanceClient();
                var reply = await client.Start(new("package-operation", payload, profileDir ?? Settings.Dir, null), elevated: true, cancel).ConfigureAwait(false);
                if (!reply.Ok)
                {
                    bool adminCancelled = reply.Message.Contains("Administrator permission cancelled", StringComparison.OrdinalIgnoreCase);
                    result = new(adminCancelled ? PackageOperationOutcome.AdminCancelled : PackageOperationOutcome.Failed, -1, reply.Message);
                }
                else
                {
                    result = JsonSerializer.Deserialize<PackageOperationResult>(reply.Message)
                        ?? new(PackageOperationOutcome.Failed, -1, "Invalid package operation response.");
                }
                if (!string.IsNullOrEmpty(result.Output)) item.AppendOutput(result.Output);
            }
            else
            {
                var procReq = adapter.BuildOperationRequest(status, item.PackageId, item.Operation, item.Options, item.InstalledVersion);
                var response = await PackageRunner.Current.RunAsync(procReq, cancel, line => item.AppendOutput(line)).ConfigureAwait(false);
                result = adapter.ClassifyOperationResult(item.Operation, response);
            }

            Finish(item, result);
            if (result.Outcome is PackageOperationOutcome.Succeeded or PackageOperationOutcome.RestartRequired && onManagerCompleted != null)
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
        }
    }

    void Finish(PackageQueueItem item, PackageOperationResult result)
    {
        item.RetryAsAdmin = result.RetryAsAdmin;
        item.RetryInteractive = result.RetryInteractive;
        item.RetrySkipHash = result.RetrySkipHash;
        item.Message = result.Message;
        item.State = result.Outcome switch
        {
            PackageOperationOutcome.Succeeded => PackageQueueState.Succeeded,
            PackageOperationOutcome.RestartRequired => PackageQueueState.RestartRequired,
            PackageOperationOutcome.Cancelled or PackageOperationOutcome.AdminCancelled => PackageQueueState.Cancelled,
            PackageOperationOutcome.BlockedFork => PackageQueueState.BlockedFork,
            PackageOperationOutcome.BlockedIgnored => PackageQueueState.BlockedIgnored,
            _ => PackageQueueState.Failed,
        };
        item.Completion.TrySetResult(result);
        Changed?.Invoke();
    }
}
