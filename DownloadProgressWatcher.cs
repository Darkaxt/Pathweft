using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer;

// DL-15: shared app-wide watcher that polls downloads RPC once a second only while Downloads is on
// and a visible local pane shows a file being written by an unfinished download.
internal static class DownloadProgressWatcher
{
    internal static DownloadsClient Client = DownloadsClient.Shared;
    static readonly List<WeakReference<PaneView>> Panes = [];
    static readonly Dictionary<string, DownloadItem> ActiveFiles = new(StringComparer.OrdinalIgnoreCase);
    static DispatcherTimer fastTimer, discoveryTimer;
    static Task pollTask = Task.CompletedTask;
    static long lastPoll;
    static bool initialized;

#if DEBUG
    internal static int RpcPollCountForVerification;
    internal static void ResetForVerification(DownloadsClient client = null)
    {
        Client = client ?? DownloadsClient.Shared;
        RpcPollCountForVerification = 0;
        ActiveFiles.Clear();
        fastTimer?.Stop();
        discoveryTimer?.Stop();
    }
#endif

    internal static void Register(PaneView pane)
    {
        if (pane == null) return;
        EnsureTimers();
        lock (Panes)
        {
            PruneLocked();
            if (!Panes.Any(w => w.TryGetTarget(out var p) && ReferenceEquals(p, pane)))
                Panes.Add(new WeakReference<PaneView>(pane));
        }
        UpdateDiscoveryTimer();
    }

    internal static void Unregister(PaneView pane)
    {
        if (pane == null) return;
        lock (Panes)
        {
            Panes.RemoveAll(w => !w.TryGetTarget(out var p) || ReferenceEquals(p, pane));
        }
        UpdateTimersAfterStateChange();
    }

    internal static void NotifyPaneNavigated(PaneView pane)
    {
        if (pane == null) return;
        EnsureTimers();
        ApplyToPane(pane);
        // A folder being written refreshes often; the last poll's files already cover every folder for a second.
        if ((lastPoll == 0 || Environment.TickCount64 - lastPoll >= 1000) && HasVisibleLocalPane() && Client.Enabled && File.Exists(Client.RpcPath))
            TriggerPoll();
        else
            UpdateTimersAfterStateChange();
    }

    internal static void NotifyChanged()
    {
        EnsureTimers();
        if (HasVisibleLocalPane() && Client.Enabled && File.Exists(Client.RpcPath))
            TriggerPoll();
    }

    static void EnsureTimers()
    {
        if (initialized) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null) return;
        initialized = true;
        fastTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        fastTimer.Tick += (_, _) =>
        {
            if (Client.Enabled && File.Exists(Client.RpcPath) && AnyVisiblePaneMatchesActive())
                TriggerPoll();
            else
                fastTimer.Stop();
        };
        discoveryTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(15) };
        discoveryTimer.Tick += (_, _) =>
        {
            if (fastTimer.IsEnabled) return;
            if (Client.Enabled && File.Exists(Client.RpcPath) && HasVisibleLocalPane())
                TriggerPoll();
            else
                UpdateDiscoveryTimer();
        };
    }

    static void TriggerPoll()
    {
        if (!pollTask.IsCompleted) return;
        lastPoll = Environment.TickCount64;
        pollTask = PollOnceAsync();
    }

    internal static async Task PollOnceAsync(CancellationToken cancel = default)
    {
        if (!Client.Enabled)
        {
            ClearAll();
            return;
        }
        if (!HasVisibleLocalPane())
        {
            fastTimer?.Stop();
            return;
        }

#if DEBUG
        Interlocked.Increment(ref RpcPollCountForVerification);
#endif
        var result = await Client.ListAllPagedAsync(cancel, allowRestart: false);
        if (result is not { Complete: true }) return; // DL-43: the bars stay as they are until the next whole answer
        var next = new Dictionary<string, DownloadItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in result.Items)
        {
            if (item.Status is not ("active" or "waiting" or "paused" or "error")) continue;
            // TORR-04: each file of a torrent has its own progress and state.
            if (item.TorrentFiles is { } files && item.TorrentFileCount > 1)
            {
                foreach (var f in files.Where(f => f.State != "complete"))
                    if (DownloadsClient.FullOrNull(f.Place) is { } own) next[own] = DownloadTree.FileOf(item, f);
                continue;
            }
            foreach (string rawPath in item.Files)
            {
                if (string.IsNullOrWhiteSpace(rawPath)) continue;
                // DL-15: bar goes on the payload file only, never on the .aria2 control file.
                if (rawPath.EndsWith(".aria2", StringComparison.OrdinalIgnoreCase)) continue;
                string full = DownloadsClient.FullOrNull(rawPath);
                if (full != null) next[full] = item;
            }
        }

        void UpdateUi()
        {
            ActiveFiles.Clear();
            foreach (var kv in next) ActiveFiles[kv.Key] = kv.Value;
            foreach (var pane in SnapshotPanes()) ApplyToPane(pane);
            UpdateTimersAfterStateChange();
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
            await dispatcher.InvokeAsync(UpdateUi);
        else
            UpdateUi();
    }

    static void ClearAll()
    {
        void DoClear()
        {
            ActiveFiles.Clear();
            foreach (var pane in SnapshotPanes()) ApplyToPane(pane);
            fastTimer?.Stop();
            UpdateDiscoveryTimer();
        }
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess()) dispatcher.BeginInvoke(DoClear);
        else DoClear();
    }

    internal static void ApplyToPane(PaneView pane)
    {
        if (pane == null) return;
        bool local = IsLocalPane(pane);
        foreach (var entry in pane.Items)
        {
            if (entry.IsDir || !local || ActiveFiles.Count == 0
                || !ActiveFiles.TryGetValue(entry.Path, out var item))
            {
                if (entry.DownloadProgress.HasValue)
                    entry.SetDownloadProgress(null, null, null, null);
                continue;
            }
            ApplyItemToEntry(entry, item);
        }
    }

    internal static void ApplyItemToEntry(Entry entry, DownloadItem item)
    {
        double pct = item.Progress;
        string text = $"{pct:0.#}%";
        string brushKey = item.Status switch
        {
            "paused" => "TransferWarn",
            "error" => "Muted",
            _ => "Accent"
        };
        Brush brush = Application.Current?.TryFindResource(brushKey) as Brush;
        string tip = BuildTooltip(item);
        entry.SetDownloadProgress(pct, text, brush, tip);
    }

    static string BuildTooltip(DownloadItem item)
    {
        if (item.Blocked != null) return item.Blocked.Text;
        if (item.Status == "paused") return $"Paused ({item.Progress:0.#}%)";
        if (item.Status == "error") return string.IsNullOrEmpty(item.ErrorMessage) ? "Download failed" : "Failed: " + item.ErrorMessage;
        if (item.Status == "waiting") return $"Waiting ({item.Progress:0.#}%)";
        if (DownloadFileId.TryParse(item.Gid, out _, out _)) return $"Downloading ({item.Progress:0.#}%)"; // only its torrent has a speed
        string speed = item.DownloadSpeed > 0 ? MainWindow.Fmt(item.DownloadSpeed) + "/s" : "0 B/s";
        if (item.DownloadSpeed > 0 && item.TotalLength > item.CompletedLength)
        {
            var sec = TimeSpan.FromSeconds((item.TotalLength - item.CompletedLength) / (double)item.DownloadSpeed);
            string eta = sec.TotalHours >= 1 ? $"{(int)sec.TotalHours}h {sec.Minutes}m"
                : sec.TotalMinutes >= 1 ? $"{sec.Minutes}m {sec.Seconds}s"
                : $"{Math.Max(1, sec.Seconds)}s";
            return $"{speed} · {eta} left";
        }
        return speed;
    }

    static void UpdateTimersAfterStateChange()
    {
        if (fastTimer != null)
        {
            if (Client.Enabled && File.Exists(Client.RpcPath) && AnyVisiblePaneMatchesActive())
            {
                if (!fastTimer.IsEnabled) fastTimer.Start();
            }
            else fastTimer.Stop();
        }
        UpdateDiscoveryTimer();
    }

    static void UpdateDiscoveryTimer()
    {
        if (discoveryTimer == null) return;
        if (Client.Enabled && HasVisibleLocalPane() && File.Exists(Client.RpcPath))
        {
            if (!discoveryTimer.IsEnabled) discoveryTimer.Start();
        }
        else discoveryTimer.Stop();
    }

    static bool IsLocalPane(PaneView pane)
    {
        if (pane == null || string.IsNullOrWhiteSpace(pane.Dir)) return false;
        if (pane.InSearch || pane.ArchiveRoot != null || pane.IsRemoteFolder || PaneView.IsVirtual(pane.Dir)) return false;
        return true;
    }

    static bool IsVisibleLocalPane(PaneView pane)
    {
        if (!IsLocalPane(pane)) return false;
        if (!pane.IsVisible) return false;
        var win = Window.GetWindow(pane);
        return win == null || win.WindowState != WindowState.Minimized;
    }

    static bool HasVisibleLocalPane() => SnapshotPanes().Any(IsVisibleLocalPane);

    static bool AnyVisiblePaneMatchesActive()
    {
        // By folder, not by row: a new download's file may not be listed yet. Paused and failed ones do not move, so they
        // keep their bar without polling; resuming in Pathweft polls at once, elsewhere within the 15 s discovery.
        var writing = ActiveFiles.Where(f => f.Value.Status is "active" or "waiting").Select(f => Path.GetDirectoryName(f.Key)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return writing.Count > 0 && SnapshotPanes().Any(p => IsVisibleLocalPane(p) && writing.Contains(Path.TrimEndingDirectorySeparator(p.Dir)));
    }

    static PaneView[] SnapshotPanes()
    {
        lock (Panes)
        {
            PruneLocked();
            var list = new List<PaneView>(Panes.Count);
            foreach (var w in Panes)
                if (w.TryGetTarget(out var p)) list.Add(p);
            return list.ToArray();
        }
    }

    static void PruneLocked() => Panes.RemoveAll(w => !w.TryGetTarget(out _));
}
