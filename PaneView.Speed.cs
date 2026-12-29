using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace FileExplorer;

public partial class PaneView
{
    // L3: coalesce bursts of SizeCache.Invalidated off the UI thread before dispatching once.
    readonly ConcurrentDictionary<string, long> pendingInvalidations = new(StringComparer.OrdinalIgnoreCase);
    int invalidationScheduled;

    void SizeInvalidated(string path)
    {
        long at = Environment.TickCount64;
        string key = path ?? "";
        pendingInvalidations.AddOrUpdate(key, at, (_, prev) => at > prev ? at : prev);
        if (Interlocked.Exchange(ref invalidationScheduled, 1) != 0) return;
        Dispatcher.BeginInvoke(DrainInvalidations);
    }

    void DrainInvalidations()
    {
        while (true)
        {
            Interlocked.Exchange(ref invalidationScheduled, 0);
            bool any = false;
            foreach (var key in pendingInvalidations.Keys)
            {
                if (!pendingInvalidations.TryRemove(key, out long at)) continue;
                any = true;
                ApplyInvalidation(key.Length == 0 ? null : key, at);
            }
            if (!any || pendingInvalidations.IsEmpty) break;
            if (Interlocked.Exchange(ref invalidationScheduled, 1) != 0) break;
        }
    }

    void ApplyInvalidation(string path, long at)
    {
        if (watcher == null || searchQuery != null || path != null && !SizeCache.Within(path, Dir) && !SizeCache.Within(Dir, path)) return;
#if DEBUG
        if (SpaceAnalyzing) SpaceScan.IndexObserved?.Invoke(Dir, "Invalidated: " + path);
#endif
        var owner = watcher;
        if (!SpaceAnalyzing)
        {
            changedSizes[path ?? ""] = at;
            // CORE-43 (supersedes CORE-28's one-second pace): a change made outside Pathweft re-reads the
            // folder at most once per LiveRefresh, with every change since taken together, and never while
            // an earlier read of this pane is still running. F5 and Pathweft's own operations read at once.
            if (settleTimer == null)
            {
                settleTimer = new(DispatcherPriority.Background, Dispatcher) { Interval = LiveRefresh };
                settleTimer.Tick += (_, _) =>
                {
                    if (Volatile.Read(ref listingReads) > 0) return; // ticks again: the change is read after the running read
                    settleTimer.Stop();
                    if (watcher != null && watcher == settleOwner && searchQuery == null) Refresh();
                };
            }
            if (!settleTimer.IsEnabled) { settleOwner = owner; settleTimer.Start(); }
            return;
        }
        if (folderRefresh is { Status: DispatcherOperationStatus.Pending }) return;
        folderRefresh = Dispatcher.BeginInvoke(() =>
        {
            folderRefresh = null;
            if (watcher == owner && searchQuery == null) Refresh();
        }, DispatcherPriority.Background);
    }

    // L2: cache O(N) footer aggregates across refreshes when items and sizes have not changed.
    int footerGen;
    int footerCacheGen = -1;
    IList<Entry> footerCacheItems;
    int footerCacheCount = -1;
    (int folders, int files, int left, int cached, long total, bool indexed) footerCache;

    void InvalidateFooterCache() => footerGen++;

    (int folders, int files, int left, int cached, long total, bool indexed) GetFooterTotals()
    {
        if (footerCacheGen == footerGen && ReferenceEquals(footerCacheItems, items) && footerCacheCount == items.Count)
            return footerCache;
        int folders = 0, files = 0, left = 0, cached = 0;
        long total = 0;
        bool indexed = false;
        foreach (var e in items)
        {
            if (e.IsUp) continue;
            if (e.IsDir) folders++; else files++;
            long size = e.DisplaySize;
            if (size == -1) left++; else if (e.IsDir && size >= 0) cached++;
            total += e.CountedSize;
            indexed |= FileExplorer.Search.IndexedSearch.IsIndexSource(e.SizeSource);
        }
        footerCache = (folders, files, left, cached, total, indexed);
        footerCacheGen = footerGen;
        footerCacheItems = items;
        footerCacheCount = items.Count;
        return footerCache;
    }

    // L10: debounce live filter only in large folders; small folders and clearing act at once.
    const int LiveFilterDebounceThreshold = 500;
    DispatcherTimer liveFilterTimer;

    void ScheduleLiveFilter()
    {
        if (items.Count < LiveFilterDebounceThreshold || string.IsNullOrEmpty(liveFilterText))
        {
            liveFilterTimer?.Stop();
            ApplyFilter();
            UpdateFooter();
            return;
        }
        if (liveFilterTimer == null)
        {
            liveFilterTimer = new(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
            liveFilterTimer.Tick += (_, _) => FlushLiveFilter();
        }
        liveFilterTimer.Stop();
        liveFilterTimer.Start();
    }

    internal void FlushLiveFilter()
    {
        if (liveFilterTimer is not { IsEnabled: true }) return;
        liveFilterTimer.Stop();
        ApplyFilter();
        UpdateFooter();
    }

    static System.Windows.Controls.ListViewItem FindRowContainer(DependencyObject d)
    {
        while (d != null && d is not System.Windows.Controls.ListViewItem)
            d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as System.Windows.Controls.ListViewItem;
    }

    bool PopulateRowToolTip(DependencyObject source, bool checkPointer = true)
    {
        var item = FindRowContainer(source);
        if (item == null) return false;
        var entry = checkPointer ? RowAt(source) : FindRow(source);
        if (entry?.Tip is { Length: > 0 } tip) { item.ToolTip = tip; return false; }
        // Clear any stale tip on recycled containers while keeping ToolTip non-null so ToolTipOpening still fires.
        item.ToolTip = "";
        return true; // suppress tooltip over empty strip or tip-less row (e.g. "..")
    }

#if DEBUG
    internal bool OpenToolTipForVerification(System.Windows.Controls.ListViewItem item) => PopulateRowToolTip(item, checkPointer: false);
#endif
}
