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

    public bool CanCancel => State is PackageQueueState.Queued or PackageQueueState.WaitingForInstaller or PackageQueueState.Running;
    public bool CanRetry => State is PackageQueueState.Failed or PackageQueueState.Cancelled;
    public bool RetryAsAdmin { get; internal set; }
    public bool RetryInteractive { get; internal set; }
    public bool RetrySkipHash { get; internal set; }
    public PackageResolution Resolution { get; internal set; }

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
#if DEBUG
    internal static int ElevatedRunsForVerification;
#endif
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
        var removal = Enqueue(item.Entry, PackageOperationKind.Uninstall, item.Options with { Version = "" }, profileDir);
        var removed = await removal.Completion.Task; // stays on the caller's (UI) thread: Items is changed there
        if (removed.Outcome is PackageOperationOutcome.Succeeded or PackageOperationOutcome.RestartRequired)
            await Enqueue(item.Entry, PackageOperationKind.Install, item.Options, profileDir).Completion.Task;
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
#if DEBUG
                // Under the package fixture the administrator session is simulated in-process with the elevated worker's own code.
                if (!string.IsNullOrWhiteSpace(PackageRunner.ActiveFixtureDirectory))
                {
                    Interlocked.Increment(ref ElevatedRunsForVerification);
                    result = await PackageOperationWorker.ExecuteAsync(payload, profileDir ?? Settings.Dir, cancel).ConfigureAwait(false);
                }
                else
#endif
                result = await RunElevated(payload, profileDir, cancel).ConfigureAwait(false);
                foreach (string line in (result.Output ?? "").Split('\n')) item.AppendOutput(line.TrimEnd('\r'));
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

    // MAINT-57/70: the typed request runs in Pathweft's approved administrator session.
    static async Task<PackageOperationResult> RunElevated(string payload, string profileDir, CancellationToken cancel)
    {
        await using var client = new MaintenanceClient();
        var reply = await client.Start(new("package-operation", payload, profileDir ?? Settings.Dir, null), elevated: true, cancel).ConfigureAwait(false);
        if (!reply.Ok)
        {
            bool adminCancelled = reply.Message.Contains("Administrator permission cancelled", StringComparison.OrdinalIgnoreCase);
            return new(adminCancelled ? PackageOperationOutcome.AdminCancelled : PackageOperationOutcome.Failed, -1, reply.Message);
        }
        return JsonSerializer.Deserialize<PackageOperationResult>(reply.Message)
            ?? new(PackageOperationOutcome.Failed, -1, "Invalid package operation response.");
    }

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
            _ => PackageQueueState.Failed,
        };
        item.Completion.TrySetResult(result);
        Changed?.Invoke();
    }
}
