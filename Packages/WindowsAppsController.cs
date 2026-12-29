using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

internal enum WindowsAppsTab
{
    Discover,
    Updates,
    Installed,
}

// MAINT-50..MAINT-59: Controls the Discover / Updates / Installed views, collapsible filter pane,
// Sources tree, search options, queue panel, and actions inside MaintenancePanel's Windows apps category.
internal sealed partial class WindowsAppsController
{
    readonly MaintenancePanel host;
    readonly ListView table;

    internal WindowsAppsTab ActiveTab { get; private set; } = WindowsAppsTab.Installed;
    // MAINT-109: the app's one queue looks the managers up here too.
    internal PackageManagerStatus[] Statuses { get => statuses; private set => PackageQueue.StatusesNow = statuses = value ?? []; }
    PackageManagerStatus[] statuses = [];
    internal PackageEntry[] DiscoverEntries { get; private set; } = [];
    internal PackageEntry[] UpdateEntries { get; private set; } = [];
    internal PackageEntry[] InstalledEntries { get; private set; } = [];
    internal PackageQueue Queue { get; }

    internal readonly WrapPanel TopBar = new() { Margin = new(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    readonly Button discoverTab, updatesTab, installedTab, toggleFilterBtn;
    readonly Border updatesBadge;
    readonly TextBlock updatesBadgeText;
    readonly TextBlock lastLoadedText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0) };

    internal readonly Border WarningBanner = new() { Padding = new(10, 6, 10, 6), Margin = new(0, 0, 0, 8), CornerRadius = new(6), Visibility = Visibility.Collapsed };
    readonly TextBlock warningText = new() { TextWrapping = TextWrapping.Wrap };

    internal readonly Border EmptyStateBanner = new() { Padding = new(14), Margin = new(0, 0, 0, 8), CornerRadius = new(8), Visibility = Visibility.Collapsed };
    readonly TextBlock emptyTitle = new() { FontWeight = FontWeights.SemiBold, FontSize = 14 };
    readonly TextBlock emptyDetail = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 0) };

    internal readonly Border FilterPane = new() { Width = 256, Padding = new(12, 10, 12, 10), Margin = new(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Stretch, Visibility = Visibility.Collapsed };
    readonly StackPanel sourcesPanel = new();
    readonly ComboBox searchFieldCombo = new() { Margin = new(0, 4, 0, 6) };
    readonly CheckBox caseSensitiveBox = new() { Content = "Case sensitive", Margin = new(0, 2, 0, 2) };
    readonly CheckBox ignoreSpecialBox = new() { Content = "Ignore special characters", IsChecked = true, Margin = new(0, 2, 0, 2) };
    readonly CheckBox searchAsTypeBox = new() { Content = "Search as I type", IsChecked = true, Margin = new(0, 2, 0, 6) };
    readonly CheckBox unknownUpdatesBox = new() { Content = "Include apps whose installed version is unknown", Margin = new(0, 2, 0, 6),
        ToolTip = "WinGet cannot read these apps' installed version, so it offers them as an update every time, and updating them reinstalls them." };
    // MAINT-109: programs update by themselves unless turned off; the line under it says what the last check did.
    readonly CheckBox autoUpdateBox = new() { Content = "Update programs automatically", Margin = new(0, 2, 0, 2),
        ToolTip = "WinGet, Scoop, Chocolatey, Cargo and .NET tools programs update in the background every 6 hours. Forks, ignored and pinned apps are never updated; updates that need administrator access wait for the administrator session." };
    readonly TextBlock autoUpdateSummary = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new(22, 0, 0, 6) };
    readonly StackPanel searchInPanel = new() { Visibility = Visibility.Collapsed, Margin = new(0, 6, 0, 0) };
    readonly WrapPanel searchInChecks = new();
    readonly Dictionary<PackageManagerId, CheckBox> searchInBoxes = [];
    readonly Dictionary<string, CheckBox> sourceTreeBoxes = new(StringComparer.OrdinalIgnoreCase);

    internal readonly TextBox SearchBox = new() { Tag = "Search packages…", Width = 210, MinHeight = 32, Margin = new(0, 0, 6, 0), Padding = new(10, 5, 10, 5) };
    readonly Button searchGoBtn;

    internal readonly Border QueuePanel = new() { Padding = new(10), Margin = new(0, 10, 0, 0), CornerRadius = new(8), Visibility = Visibility.Collapsed };
    readonly PackageQueueView queueView;

    internal readonly WrapPanel ActionBar = new() { Margin = new(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    readonly CheckBox selectAllCheck = new() { IsThreeState = true, VerticalAlignment = VerticalAlignment.Center };

    readonly Dictionary<WindowsAppsTab, (string Property, ListSortDirection Direction)> viewSorts = new()
    {
        [WindowsAppsTab.Discover] = ("Name", ListSortDirection.Ascending),
        [WindowsAppsTab.Updates] = ("Name", ListSortDirection.Ascending),
        [WindowsAppsTab.Installed] = ("Name", ListSortDirection.Ascending),
    };

    readonly Dictionary<string, PackageDetails> detailsCache = new(StringComparer.OrdinalIgnoreCase);
    DateTime? updatesLoadedAt, installedLoadedAt;
    string[] currentWarnings = [];
    // Issue 126: set when the fork list exists but can't be read; shown in the warning banner, writers refuse.
    string forkProblem = "";
    readonly WrapPanel warningChips = new();
    string warningJoined = "";
    bool updatingChecks;
    WindowsAppsTab? renderedTab;
    // MAINT-85: raised when the merged Installed list changes (managers loaded, refresh after an operation).
    internal event Action InstalledChanged;
    CancellationTokenSource loadCts = new();
    internal bool IsLoaded { get; private set; }
    internal bool FilterPaneOpen { get => Settings.PackagesFilterPane; set { Settings.PackagesFilterPane = value; Settings.Save(); UpdateFilterPaneVisibility(); } }

    readonly Action<PackageManagerId> onManagerCompleted;
    readonly Action onAutoUpdateChanged, onQueueChanged;

    /// Audit issue 141: unhooks this window from the app-wide queue and automatic updates.
    internal void Detach()
    {
        PackageQueue.ManagerCompleted -= onManagerCompleted;
        PackageAutoUpdate.Changed -= onAutoUpdateChanged;
        Queue.Changed -= onQueueChanged;
        queueView.Retire();
        loadCts.Cancel();
    }

    internal WindowsAppsController(MaintenancePanel host, ListView table)
    {
        this.host = host;
        this.table = table;
        LoadSavedSorts();

        // MAINT-109: the app's one queue, shared with the automatic updates; a finished operation refreshes a loaded list.
        Queue = PackageQueue.Shared;
        // Audit issue 141: the shared queue and the automatic updates outlive this window; Detach unhooks it when it closes.
        onManagerCompleted = mgr => host.Dispatcher.InvokeAsync(async () => { if (IsLoaded) await RefreshAfterMutationAsync(mgr); });
        onAutoUpdateChanged = () => host.Dispatcher.InvokeAsync(ShowAutoUpdate);
        onQueueChanged = () => host.Dispatcher.InvokeAsync(RenderQueue);
        PackageQueue.ManagerCompleted += onManagerCompleted;
        PackageAutoUpdate.Changed += onAutoUpdateChanged;
        queueView = new PackageQueueView(Queue, item => _ = Queue.Reinstall(item));
        Queue.Changed += onQueueChanged;

        // Top tab strip (MAINT-50)
        var tabRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        discoverTab = MakeTabButton("Discover", WindowsAppsTab.Discover);

        var updatesContent = new StackPanel { Orientation = Orientation.Horizontal };
        updatesContent.Children.Add(new TextBlock { Text = "Updates", VerticalAlignment = VerticalAlignment.Center });
        updatesBadgeText = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
        updatesBadge = new Border { CornerRadius = new(9), Padding = new(6, 1, 6, 1), Margin = new(6, 0, 0, 0), Visibility = Visibility.Collapsed, Child = updatesBadgeText };
        updatesBadge.SetResourceReference(Border.BackgroundProperty, "Accent");
        updatesContent.Children.Add(updatesBadge);
        updatesTab = MakeTabButton(updatesContent, WindowsAppsTab.Updates, "Updates");

        installedTab = MakeTabButton("Installed", WindowsAppsTab.Installed);
        tabRow.Children.Add(discoverTab);
        tabRow.Children.Add(updatesTab);
        tabRow.Children.Add(installedTab);

        toggleFilterBtn = new Button { Content = "Filters", MinHeight = 30, Margin = new(12, 0, 8, 0) };
        toggleFilterBtn.SetResourceReference(FrameworkElement.StyleProperty, "AuxiliaryAction");
        toggleFilterBtn.Click += (_, _) => FilterPaneOpen = !FilterPaneOpen;
        tabRow.Children.Add(toggleFilterBtn);

        var searchDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        searchDebounce.Tick += (_, _) => { searchDebounce.Stop(); if (ActiveTab != WindowsAppsTab.Discover) ApplyViewFilter(); };
        SearchBox.SetResourceReference(FrameworkElement.StyleProperty, "PerformanceFilter");
        AutomationProperties.SetName(SearchBox, "Search packages");
        SearchBox.TextChanged += (_, _) =>
        {
            if (ActiveTab != WindowsAppsTab.Discover && searchAsTypeBox.IsChecked == true)
            {
                if (string.IsNullOrEmpty(SearchBox.Text)) { searchDebounce.Stop(); ApplyViewFilter(); }
                else { searchDebounce.Stop(); searchDebounce.Start(); }
            }
        };
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                searchDebounce.Stop();
                if (ActiveTab == WindowsAppsTab.Discover) _ = RunDiscoverSearchAsync();
                else ApplyViewFilter();
            }
        };

        searchGoBtn = new Button { Content = "Search", MinHeight = 30, Margin = new(0, 0, 8, 0) };
        searchGoBtn.SetResourceReference(FrameworkElement.StyleProperty, "AuxiliaryAction");
        searchGoBtn.Click += (_, _) =>
        {
            searchDebounce.Stop();
            if (ActiveTab == WindowsAppsTab.Discover) _ = RunDiscoverSearchAsync();
            else ApplyViewFilter();
        };

        var searchWrap = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 2, 0, 2), VerticalAlignment = VerticalAlignment.Center };
        searchWrap.Children.Add(SearchBox);
        searchWrap.Children.Add(searchGoBtn);
        lastLoadedText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        searchWrap.Children.Add(lastLoadedText);

        tabRow.Margin = new(0, 2, 8, 2);
        TopBar.Children.Add(tabRow);
        TopBar.Children.Add(searchWrap);

        // Warning & empty banners
        WarningBanner.SetResourceReference(Border.BackgroundProperty, "Palette.0AFFFFFF");
        warningText.SetResourceReference(TextBlock.ForegroundProperty, "RiskCaution");
        warningText.Text = "Partial results";
        warningText.Margin = new(0, 0, 8, 4); warningText.VerticalAlignment = VerticalAlignment.Center; warningText.FontWeight = FontWeights.SemiBold;
        WarningBanner.Child = warningChips;

        EmptyStateBanner.SetResourceReference(Border.BackgroundProperty, "Palette.0AFFFFFF");
        emptyDetail.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var emptyStack = new StackPanel();
        emptyStack.Children.Add(emptyTitle);
        emptyStack.Children.Add(emptyDetail);
        EmptyStateBanner.Child = emptyStack;

        // Collapsible left filter pane (MAINT-51, MAINT-53) — styled as Pathweft AuxiliaryCard.
        FilterPane.SetResourceReference(FrameworkElement.StyleProperty, "AuxiliaryCard");
        FilterPane.Padding = new(12, 10, 12, 10);
        var filterScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalAlignment = VerticalAlignment.Stretch };
        var filterBody = new StackPanel();

        var searchOptsHeading = new TextBlock { Text = "Search options", FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 4) };
        filterBody.Children.Add(searchOptsHeading);
        searchFieldCombo.SetResourceReference(FrameworkElement.StyleProperty, "PreviewClipCombo");
        searchFieldCombo.ItemsSource = new[] { "Name or ID", "Name", "ID", "Exact" };
        searchFieldCombo.SelectedIndex = 0;
        searchFieldCombo.SelectionChanged += (_, _) => ApplyViewFilter();
        caseSensitiveBox.Click += (_, _) => ApplyViewFilter();
        ignoreSpecialBox.Click += (_, _) => ApplyViewFilter();
        filterBody.Children.Add(searchFieldCombo);
        filterBody.Children.Add(caseSensitiveBox);
        filterBody.Children.Add(ignoreSpecialBox);
        filterBody.Children.Add(searchAsTypeBox);

        searchInPanel.Children.Add(new TextBlock { Text = "Search in", FontWeight = FontWeights.SemiBold, Margin = new(0, 4, 0, 4) });
        searchInPanel.Children.Add(searchInChecks);
        filterBody.Children.Add(searchInPanel);

        var srcHeader = new DockPanel { Margin = new(0, 8, 0, 4) };
        var srcTitle = new TextBlock { Text = "Sources", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var srcBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var allBtn = new Button { Content = "All", MinHeight = 24, Padding = new(6, 1, 6, 1), Margin = new(0, 0, 4, 0) };
        var clearBtn = new Button { Content = "Clear", MinHeight = 24, Padding = new(6, 1, 6, 1) };
        allBtn.SetResourceReference(FrameworkElement.StyleProperty, "AuxiliaryAction");
        clearBtn.SetResourceReference(FrameworkElement.StyleProperty, "AuxiliaryAction");
        allBtn.Click += (_, _) => SetAllSourcesChecked(true);
        clearBtn.Click += (_, _) => SetAllSourcesChecked(false);
        srcBtns.Children.Add(allBtn);
        srcBtns.Children.Add(clearBtn);
        DockPanel.SetDock(srcBtns, Dock.Right);
        srcHeader.Children.Add(srcBtns);
        srcHeader.Children.Add(srcTitle);
        filterBody.Children.Add(srcHeader);
        filterBody.Children.Add(sourcesPanel);

        // MAINT-82: off by default
        filterBody.Children.Add(new TextBlock { Text = "Updates", FontWeight = FontWeights.SemiBold, Margin = new(0, 8, 0, 4) });
        unknownUpdatesBox.IsChecked = Settings.PackagesUnknownUpdates;
        unknownUpdatesBox.Click += (_, _) => { Settings.PackagesUnknownUpdates = unknownUpdatesBox.IsChecked == true; Settings.Save(); _ = ReloadAfterEnableToggleAsync(); };
        filterBody.Children.Add(unknownUpdatesBox);
        autoUpdateBox.IsChecked = Settings.PackagesAutoUpdate;
        autoUpdateBox.Click += (_, _) => { Settings.PackagesAutoUpdate = autoUpdateBox.IsChecked == true; Settings.Save(); ShowAutoUpdate(); };
        autoUpdateSummary.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        filterBody.Children.Add(autoUpdateBox);
        filterBody.Children.Add(autoUpdateSummary);
        ShowAutoUpdate();

        filterScroll.Content = filterBody;
        FilterPane.Child = filterScroll;

        // Queue panel (MAINT-56)
        QueuePanel.SetResourceReference(Border.BackgroundProperty, "Palette.0AFFFFFF");
        QueuePanel.Child = queueView.Root;

        // Tri-state select-all checkbox
        selectAllCheck.Click += (_, _) =>
        {
            bool target = selectAllCheck.IsChecked == true;
            updatingChecks = true;
            foreach (MaintenanceRow row in table.Items) row.Checked = target;
            updatingChecks = false;
            table.Items.Refresh();
            UpdateSelectAllState();
            RebuildActionBar();
        };

        UpdateTabStyles();
    }

    Button MakeTabButton(object content, WindowsAppsTab tab, string autoName = null)
    {
        var btn = new Button { Content = content, MinHeight = 32, Margin = new(0, 0, 6, 0), Padding = new(12, 4, 12, 4) };
        btn.SetResourceReference(FrameworkElement.StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(btn, autoName ?? content.ToString());
        btn.Click += (_, _) => SwitchTab(tab);
        return btn;
    }

    internal void SetVisible(bool visible)
    {
        var v = visible ? Visibility.Visible : Visibility.Collapsed;
        TopBar.Visibility = v;
        ActionBar.Visibility = v;
        if (!visible)
        {
            FilterPane.Visibility = Visibility.Collapsed;
            WarningBanner.Visibility = Visibility.Collapsed;
            EmptyStateBanner.Visibility = Visibility.Collapsed;
            QueuePanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            UpdateFilterPaneVisibility();
            QueuePanel.Visibility = Queue.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    void UpdateFilterPaneVisibility()
    {
        FilterPane.Visibility = host.Category == "Windows apps" && Settings.PackagesFilterPane ? Visibility.Visible : Visibility.Collapsed;
        toggleFilterBtn.Tag = Settings.PackagesFilterPane ? "on" : null;
    }

    internal void SwitchTab(WindowsAppsTab tab)
    {
        ActiveTab = tab;
        UpdateTabStyles();
        searchInPanel.Visibility = tab == WindowsAppsTab.Discover ? Visibility.Visible : Visibility.Collapsed;
        searchGoBtn.Visibility = tab == WindowsAppsTab.Discover || searchAsTypeBox.IsChecked != true ? Visibility.Visible : Visibility.Collapsed;
        RenderCurrentTab();
        host.RefreshWindowsAppsChrome();
    }

    void UpdateTabStyles()
    {
        discoverTab.Tag = ActiveTab == WindowsAppsTab.Discover ? "on" : null;
        updatesTab.Tag = ActiveTab == WindowsAppsTab.Updates ? "on" : null;
        installedTab.Tag = ActiveTab == WindowsAppsTab.Installed ? "on" : null;
        AutomationProperties.SetItemStatus(discoverTab, ActiveTab == WindowsAppsTab.Discover ? "Selected" : "");
        AutomationProperties.SetItemStatus(updatesTab, ActiveTab == WindowsAppsTab.Updates ? "Selected" : "");
        AutomationProperties.SetItemStatus(installedTab, ActiveTab == WindowsAppsTab.Installed ? "Selected" : "");
    }

    Task<(PackageManagerStatus[], PackageEntry[], string[], PackageListResult[])> prefetch;

    // MAINT-66: called before the Windows apps scan so the managers' lists run alongside it.
    // MAINT-85: the overview starts it for the card's counts; opening Windows apps then uses the same work.
    internal bool StartPrefetch(CancellationToken cancel)
    {
#if DEBUG
        if (MaintenanceApps.FixtureRootForVerification != null && string.IsNullOrWhiteSpace(PackageRunner.ActiveFixtureDirectory)) return false;
#endif
        if (prefetch is { IsCanceled: false, IsFaulted: false }) return true;
        prefetch = StartManagerWork(cancel);
        ManagerPassesForVerification++;
        managersLoading = true;
        return true;
    }

    // MAINT-85: the merged Installed list from the started managers' work, without taking it from Windows apps.
    internal async Task<PackageEntry[]> PrefetchedInstalledAsync(InstalledApp[] s47bApps)
    {
        var work = prefetch;
        if (work == null) return null;
        var (_, rawInstalled, _, _) = await work;
        return PackageEngine.MergeInstalled(s47bApps ?? [], rawInstalled);
    }

    // Issue 124: how many times the managers were asked for their lists (verification).
    internal int ManagerPassesForVerification;
#if DEBUG
    internal void UnloadForVerification() { IsLoaded = false; prefetch = null; }
    internal void ShowInstalledForVerification(PackageEntry[] installed) { InstalledEntries = installed; RenderCurrentTab(); }
#endif

    // MAINT-73: true from the start of the managers' work until LoadAllAsync has their lists.
    bool managersLoading;

    static Task<(PackageManagerStatus[], PackageEntry[], string[], PackageListResult[])> StartManagerWork(CancellationToken cancel) => Task.Run(async () =>
    {
        var runner = PackageRunner.Current;
        var statuses = await PackageEngine.DetectAllAsync(runner, cancel).ConfigureAwait(false);
        var installedTask = PackageEngine.ListInstalledRawAsync(runner, statuses, cancel);
        var updatesTask = PackageEngine.ListUpdatesRawAsync(runner, statuses, cancel);
        var (installed, warnings) = await installedTask.ConfigureAwait(false);
        return (statuses, installed, warnings, await updatesTask.ConfigureAwait(false));
    }, cancel);

    internal async Task LoadAllAsync(InstalledApp[] s47bApps, CancellationToken cancel)
    {
        loadCts.Cancel();
        loadCts.Dispose();
        loadCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var token = loadCts.Token;
        if (cancel.CanBeCanceled) hostToken = cancel;
        managersLoading = true;
        try { await LoadManagersAsync(s47bApps, token); }
        finally { managersLoading = false; }
    }

    async Task LoadManagersAsync(InstalledApp[] s47bApps, CancellationToken token)
    {

#if DEBUG
        // When only PATHWEFT_APPS_FIXTURE is set (S47b verification) and PATHWEFT_PACKAGES_FIXTURE is not set,
        // do not launch real package managers on the host.
        if (MaintenanceApps.FixtureRootForVerification != null && string.IsNullOrWhiteSpace(PackageRunner.ActiveFixtureDirectory))
        {
            Statuses = PackageEngine.AllAdapters.Select(a => new PackageManagerStatus(a.Id, a.DisplayName, PackageManagerState.NotFound, Sources: a.DefaultSources)).ToArray();
            InstalledEntries = PackageEngine.MergeInstalled(s47bApps ?? [], []);
            UpdateEntries = [];
            currentWarnings = [];
            installedLoadedAt = DateTime.Now;
            updatesLoadedAt = DateTime.Now;
            managersLoading = false;
            IsLoaded = true;
            BuildSourcesTree();
            UpdateBadge();
            RenderCurrentTab();
            InstalledChanged?.Invoke();
            return;
        }
#endif

        // MAINT-66: the managers' work started with the Windows apps scan (StartPrefetch); a refresh starts it here.
        if (prefetch == null) ManagerPassesForVerification++;
        var work = prefetch ?? StartManagerWork(token);
        prefetch = null;
        var (statuses, rawInstalled, instWarn, rawUpdates) = await work;
        token.ThrowIfCancellationRequested();
        Statuses = statuses;

        InstalledEntries = PackageEngine.MergeInstalled(s47bApps ?? [], rawInstalled);
        installedLoadedAt = DateTime.Now;

        var ignores = PackagePolicyStore.LoadIgnores();
        var loadedForks = PackagePolicyStore.TryLoadForks(out forkProblem);
        var (updates, updWarn) = PackageEngine.FilterUpdates(rawUpdates, InstalledEntries, loadedForks, ignores);
        // MAINT-67: an update that would overwrite a fork of the app is added to My forks and held.
        // Issue 126: not while the fork list can't be read (nothing is written; installs and updates are held).
        var installedNow = InstalledEntries;
        var held = forkProblem.Length > 0 ? Array.Empty<PackageForkDetector.Finding>()
            : await Task.Run(() => PackageForkDetector.Apply(PackageForkDetector.Detect(updates, installedNow, s47bApps ?? [])), token);
        if (held.Length > 0)
        {
            var heldKeys = held.Select(f => f.Entry.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            updates = updates.Where(u => !heldKeys.Contains(u.Key)).ToArray();
            updWarn = [.. updWarn, .. held.Select(f => $"{f.Entry.Name} update held as your fork. {f.Reason}. Change it in My forks.")];
        }
        UpdateEntries = updates;
        updatesLoadedAt = DateTime.Now;
        currentWarnings = instWarn.Concat(updWarn).Distinct().ToArray();
        managersLoading = false;
        IsLoaded = true;

        BuildSourcesTree();
        UpdateBadge();
        RenderCurrentTab();
        InstalledChanged?.Invoke();
    }

    internal async Task RunDiscoverSearchAsync()
    {
        string q = SearchBox.Text.Trim();
        if (q.Length == 0) { DiscoverEntries = []; RenderCurrentTab(); return; }
        var selectedManagers = searchInBoxes.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToArray();
        // Issue 39: started fire-and-forget, so a failure is shown here instead of leaving the old results silently.
        try
        {
#if DEBUG
            if (DiscoverFailureForVerification != null) throw DiscoverFailureForVerification;
#endif
            var (entries, warnings) = await PackageEngine.SearchAsync(PackageRunner.Current, Statuses, q, selectedManagers, loadCts.Token);
            DiscoverEntries = entries;
            currentWarnings = warnings;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            DiscoverEntries = [];
            currentWarnings = ["Search failed: " + ex.Message];
        }
        RenderCurrentTab();
    }

    void ShowRefreshFailure(Exception ex)
    {
        managersLoading = false;
        currentWarnings = [.. currentWarnings, "Refresh failed: " + ex.Message];
        RenderCurrentTab();
    }

    // Audit M3: reloads after a change follow the panel's own load token, so hiding the panel cancels them.
    CancellationToken hostToken;

    async Task RefreshAfterMutationAsync(PackageManagerId manager)
    {
        try
        {
            var token = hostToken;
            var s47b = await Task.Run(() => MaintenanceApps.Read(token), token);
            await LoadAllAsync(s47b, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowRefreshFailure(ex); }
    }

    void UpdateBadge()
    {
        int count = UpdateEntries.Length;
        if (count <= 0) { updatesBadge.Visibility = Visibility.Collapsed; return; }
        updatesBadgeText.Text = count > 99 ? "99+" : count.ToString();
        updatesBadge.Visibility = Visibility.Visible;
    }

    internal void RenderCurrentTab()
    {
        if (host.Category != "Windows apps") return;
        BuildColumns();

        var forks = PackagePolicyStore.TryLoadForks(out forkProblem);
        PackageEntry[] sourceEntries = ActiveTab switch
        {
            WindowsAppsTab.Discover => DiscoverEntries,
            WindowsAppsTab.Updates => UpdateEntries,
            _ => InstalledEntries,
        };

        bool defaultChecked = ActiveTab == WindowsAppsTab.Updates;
        // MAINT-83: the managers' lists arriving and the refresh after each operation rebuild the rows; the toggles and
        // the highlighted rows of the same view carry over (the Windows scan's rows are the Installed view's).
        var shown = (table.ItemsSource as System.Collections.IEnumerable)?.OfType<MaintenanceRow>().ToArray() ?? [];
        bool sameView = renderedTab == ActiveTab || renderedTab == null && ActiveTab == WindowsAppsTab.Installed;
        var shownIds = sameView ? shown.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        var keptChecks = sameView ? shown.Where(r => r.Checked).Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        var keptSelection = sameView ? table.SelectedItems.Cast<MaintenanceRow>().Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        bool Toggle(string id) => shownIds.Contains(id) ? keptChecks.Contains(id) : defaultChecked;
        var installedByKey = ActiveTab == WindowsAppsTab.Discover
            ? InstalledEntries.GroupBy(i => (i.Manager, i.Id.ToLowerInvariant())).ToDictionary(g => g.Key, g => g.First())
            : null;
        var rows = sourceEntries.Select(e =>
        {
            PackageEntry installed = null;
            installedByKey?.TryGetValue((e.Manager, e.Id.ToLowerInvariant()), out installed);
            bool isFork = PackageGate.MatchesFork(e.Manager, e.Id, e.InstallLocation, forks);
            if (e.DesktopApp != null && ActiveTab == WindowsAppsTab.Installed)
            {
                var r = MaintenanceGuidance.Describe("Windows apps", e.DesktopApp.Row());
                return r with
                {
                    PackageId = e.Id,
                    NewVersion = e.NewVersion,
                    IsFork = isFork,
                    Type = e.SourceDisplay,
                    Group = e.DesktopApp.Source,
                    Checked = Toggle(r.Id),
                    Entry = e,
                };
            }
            return new MaintenanceRow(
                Id: e.Key,
                Name: e.Name,
                Scope: e.Scope,
                State: ActiveTab == WindowsAppsTab.Updates ? "Update available"
                    : ActiveTab != WindowsAppsTab.Discover ? "Installed"
                    : installed == null ? "Available"
                    : installed.Version.Length > 0 ? $"Installed {installed.Version}" : "Installed",
                Details: e.Description.Length > 0 ? e.Description : $"{e.ManagerName} · {e.Id}",
                Bytes: e.Bytes,
                Type: e.SourceDisplay,
                CanChange: e.DesktopApp == null || e.DesktopApp.Protection.Length == 0,
                Group: e.ManagerName,
                Publisher: e.Publisher,
                Version: e.Version,
                Installed: e.InstalledDate,
                Package: e.Id,
                PackageId: e.Id,
                NewVersion: e.NewVersion,
                IsFork: isFork,
                // Package-manager apps carry no rating; say so like unrated desktop programs do.
                Guidance: isFork
                    ? $"Marked as your fork. Pathweft never offers or runs an install or update of it through {e.ManagerName}."
                    : installed != null
                        ? $"Already installed with {e.ManagerName}{(installed.Version.Length > 0 ? " (" + installed.Version + ")" : "")}. Update or uninstall it from Updates or Installed."
                    : ActiveTab == WindowsAppsTab.Discover
                        ? $"Available from {e.ManagerName}. Package-manager apps are not rated. Nothing is installed until you choose Install."
                        : $"Installed with {e.ManagerName}. Package-manager apps are not rated. Decide from whether you still use it; nothing updates by itself."
            )
            { Checked = Toggle(e.Key), Entry = e };
        }).ToArray();

        table.ItemsSource = rows;
        renderedTab = ActiveTab;
        ApplyViewFilter();
        foreach (var row in rows)
            if (keptSelection.Contains(row.Id) && table.Items.Contains(row)) table.SelectedItems.Add(row);
        UpdateBanners(rows);
        UpdateSelectAllState();
        RebuildActionBar();
    }

    void UpdateBanners(MaintenanceRow[] allRows)
    {
        bool noManagers = Statuses.Length > 0 && Statuses.All(s => s.State != PackageManagerState.Ready);
        string[] shown = forkProblem.Length > 0
            ? [ForkProblemWarning(forkProblem), .. currentWarnings]
            : currentWarnings;
        // MAINT-109: the automatic updates' exceptions follow, under their own heading when nothing else is wrong.
        warningText.Text = shown.Length > 0 ? "Partial results" : "Automatic updates";
        shown = [.. shown, .. autoWarnings];
        if (shown.Length > 0)
        {
            warningJoined = warningText.Text + " — " + string.Join("; ", shown);
            warningChips.Children.Clear(); warningChips.Children.Add(warningText);
            foreach (var warning in shown)
            {
                string first = warning.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? warning;
                var chip = PerformanceDetailBar.Chip(first.Length > 60 ? first[..57] + "…" : first.TrimEnd('.'), "TransferWarn");
                chip.ToolTip = warning.Trim(); AutomationProperties.SetName(chip, warning.Trim());
                warningChips.Children.Add(chip);
            }
            WarningBanner.Visibility = Visibility.Visible;
        }
        else WarningBanner.Visibility = Visibility.Collapsed;

        int visibleCount = table.Items.Count;
        if (noManagers && allRows.Length == 0)
        {
            emptyTitle.Text = "No package managers were found";
            emptyDetail.Text = "Supported managers: " + string.Join(", ", PackageManagerNames.All.Select(PackageManagerNames.Display));
            EmptyStateBanner.Visibility = Visibility.Visible;
        }
        else if (allRows.Length == 0 && ActiveTab != WindowsAppsTab.Discover && (managersLoading || !IsLoaded))
        {
            // MAINT-73: the table shows before the managers' lists arrive; an empty list then means still loading, not up to date.
            emptyTitle.Text = ActiveTab == WindowsAppsTab.Updates ? "Checking for updates…" : "Reading installed packages…";
            emptyDetail.Text = "The package managers are still listing; this fills in when they finish.";
            EmptyStateBanner.Visibility = Visibility.Visible;
        }
        else if (allRows.Length == 0)
        {
            if (ActiveTab == WindowsAppsTab.Updates)
            {
                emptyTitle.Text = "No updates";
                emptyDetail.Text = "Everything is up to date.";
            }
            else if (ActiveTab == WindowsAppsTab.Discover)
            {
                emptyTitle.Text = "No packages found";
                emptyDetail.Text = "Type a package name or ID and press Enter to search.";
            }
            else
            {
                emptyTitle.Text = "No packages found";
                emptyDetail.Text = "No installed packages were reported.";
            }
            EmptyStateBanner.Visibility = Visibility.Visible;
        }
        else if (visibleCount == 0)
        {
            emptyTitle.Text = "No package matches the filter";
            emptyDetail.Text = "Clear the search text or select more sources.";
            EmptyStateBanner.Visibility = Visibility.Visible;
        }
        else EmptyStateBanner.Visibility = Visibility.Collapsed;

        lastLoadedText.Text = ActiveTab switch
        {
            WindowsAppsTab.Updates when updatesLoadedAt.HasValue => $"Last checked {updatesLoadedAt.Value:HH:mm:ss}",
            WindowsAppsTab.Installed when installedLoadedAt.HasValue => $"Last loaded {installedLoadedAt.Value:HH:mm:ss}",
            _ => "",
        };
    }

    void BuildColumns()
    {
        var gv = new GridView();
        // MAINT-65: the toggle is 40 px wide; the header's own padding left it cut off in a 52 px column.
        var checkHeader = new GridViewColumnHeader { Content = selectAllCheck, Tag = "", Focusable = false, Padding = new(10, 6, 4, 6) };
        AutomationProperties.SetName(checkHeader, "Select all");
        var checkFactory = new FrameworkElementFactory(typeof(CheckBox));
        checkFactory.SetBinding(ToggleButton.IsCheckedProperty, new Binding("Checked") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        checkFactory.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, _) => { UpdateSelectAllState(); RebuildActionBar(); }));
        gv.Columns.Add(new GridViewColumn { Header = checkHeader, CellTemplate = new DataTemplate { VisualTree = checkFactory }, Width = 58 });

        List<(string Header, string Prop, double Width)> cols =
        [
            ("Name", "Name", 175),
            ("ID", "PackageId", 135),
            ("Version", "Version", 88),
        ];
        if (ActiveTab == WindowsAppsTab.Updates) cols.Add(("New version", "NewVersion", 95));
        cols.Add(("Source", "Type", 120));
        if (ActiveTab == WindowsAppsTab.Discover) cols.Add(("Status", "State", 120));
        if (ActiveTab == WindowsAppsTab.Installed)
        {
            cols.Add(("Publisher", "Publisher", 140));
            cols.Add(("Size", "Bytes", 80));
            cols.Add(("Installed", "Installed", 90));
        }

        var activeSort = viewSorts[ActiveTab];
        foreach (var (header, prop, width) in cols)
        {
            bool active = prop == activeSort.Property;
            string dirText = active ? (activeSort.Direction == ListSortDirection.Ascending ? "Ascending" : "Descending") : "";
            var arrow = new TextBlock { Text = active ? (activeSort.Direction == ListSortDirection.Ascending ? "⌃" : "⌄") : "", Width = 14, Margin = new(6, 0, 0, 0) };
            var caption = new StackPanel { Orientation = Orientation.Horizontal };
            caption.Children.Add(new TextBlock { Text = header });
            caption.Children.Add(arrow);
            var h = new GridViewColumnHeader { Content = caption, Tag = prop, Focusable = true };
            AutomationProperties.SetName(h, header);
            AutomationProperties.SetItemStatus(h, dirText);
            // MAINT-92: Discover's Status with a semantic dot, Installed's Size over a bar in proportion to the largest app.
            if (prop == "State") { gv.Columns.Add(new GridViewColumn { Header = h, CellTemplate = MaintenanceCells.StatusCell("Windows apps", "State"), Width = width }); continue; }
            if (prop == "Bytes") { var sized = new GridViewColumn { Header = h, Width = width }; sized.CellTemplate = MaintenanceCells.SizeCell(sized, () => MaintenanceCells.Largest(table)); gv.Columns.Add(sized); continue; }
            string displayProp = prop switch { "Name" => "DisplayName", _ => prop };
            gv.Columns.Add(new GridViewColumn { Header = h, DisplayMemberBinding = new Binding(displayProp), Width = width });
        }
        table.View = gv;
    }

    internal bool HandleHeaderSort(string property)
    {
        if (host.Category != "Windows apps" || string.IsNullOrEmpty(property)) return false;
        var cur = viewSorts[ActiveTab];
        viewSorts[ActiveTab] = (property, cur.Property == property && cur.Direction == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending);
        SaveSorts();
        BuildColumns();
        ApplyViewFilter();
        return true;
    }

    internal void ApplyViewFilter()
    {
        if (table.ItemsSource is not MaintenanceRow[] rows) return;
        var view = CollectionViewSource.GetDefaultView(rows) as ListCollectionView;
        if (view == null) return;

        var allowed = sourceTreeBoxes.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var field = searchFieldCombo.SelectedIndex switch { 1 => PackageSearchField.Name, 2 => PackageSearchField.Id, 3 => PackageSearchField.Exact, _ => PackageSearchField.NameOrId };
        var criteria = new PackageFilterCriteria(
            ActiveTab == WindowsAppsTab.Discover ? "" : SearchBox.Text,
            field,
            caseSensitiveBox.IsChecked == true,
            ignoreSpecialBox.IsChecked == true,
            sourceTreeBoxes.Count > 0 ? allowed : null);

        var sort = viewSorts[ActiveTab];
        using (view.DeferRefresh())
        {
            // Audit M11: the query is normalized once per filter, not once per row.
            string normalized = string.IsNullOrWhiteSpace(criteria.Query) ? null : PackageEngine.NormalizeForSearch(criteria.Query, criteria.CaseSensitive, criteria.IgnoreSpecialChars);
            view.Filter = obj => obj is MaintenanceRow r && (r.Entry == null || PackageEngine.MatchesFilter(r.Entry, criteria, normalized));
            view.GroupDescriptions.Clear();
            view.SortDescriptions.Clear();
            view.CustomSort = new PackageRowComparer(sort.Property, sort.Direction == ListSortDirection.Descending);
        }
        UpdateBanners(rows);
        UpdateSelectAllState();
    }

    sealed class PackageRowComparer(string property, bool descending) : System.Collections.IComparer
    {
        public int Compare(object x, object y)
        {
            if (x is not MaintenanceRow a || y is not MaintenanceRow b) return 0;
            int cmp = property switch
            {
                "Version" => PackageVersionComparer.Compare(a.Version, b.Version, descending),
                "NewVersion" => PackageVersionComparer.Compare(a.NewVersion, b.NewVersion, descending),
                "Bytes" => PackageVersionComparer.CompareBytes(a.Bytes, b.Bytes, descending),
                "PackageId" => CompareText(a.PackageId, b.PackageId, descending),
                "Type" => CompareText(a.Type, b.Type, descending),
                "Publisher" => CompareText(a.Publisher, b.Publisher, descending),
                "Installed" => CompareText(a.Installed, b.Installed, descending),
                _ => CompareText(a.Name, b.Name, descending),
            };
            return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        }

        static int CompareText(string a, string b, bool desc)
        {
            bool ea = string.IsNullOrWhiteSpace(a), eb = string.IsNullOrWhiteSpace(b);
            if (ea && eb) return 0;
            if (ea) return 1; // unknowns last
            if (eb) return -1;
            int c = string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
            return desc ? -c : c;
        }
    }

    void UpdateSelectAllState()
    {
        if (updatingChecks) return;
        var items = table.Items.Cast<MaintenanceRow>().ToArray();
        if (items.Length == 0) { selectAllCheck.IsChecked = false; return; }
        int checkedCount = items.Count(r => r.Checked);
        selectAllCheck.IsChecked = checkedCount == 0 ? false : checkedCount == items.Length ? true : null;
    }

    MaintenanceRow[] CheckedRows() => table.Items.Cast<MaintenanceRow>().Where(r => r.Checked && r.Entry != null).ToArray();
    MaintenanceRow FocusedRow() => table.SelectedItem as MaintenanceRow;
    // MAINT-79: the Installed actions act on the toggled rows; without toggles, on the highlighted ones.
    internal MaintenanceRow[] ChosenInstalledRows()
    {
        var checkedRows = CheckedRows();
        return checkedRows.Length > 0 ? checkedRows : table.SelectedItems.Cast<MaintenanceRow>().ToArray();
    }
    // MAINT-79: package-manager apps that are not in the Windows apps list (npm, pip, Cargo...) uninstall through their manager in the queue.
    internal void UninstallPackages(MaintenanceRow[] rows) => RunOperation(rows, PackageOperationKind.Uninstall, new());

    internal async Task<string> LoadDetailsTextAsync(MaintenanceRow row, CancellationToken cancel = default)
    {
        if (row?.Entry == null) return row?.Details ?? "";
        var entry = row.Entry;
        string desktopExtra = entry.DesktopApp != null ? entry.DesktopApp.Row().Details : "";
        if (!detailsCache.TryGetValue(entry.Key, out var details))
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(loadCts.Token, cancel);
            var status = Statuses.FirstOrDefault(s => s.Id == entry.Manager);
            if (status?.State == PackageManagerState.Ready)
            {
                try { details = await PackageEngine.GetAdapter(entry.Manager).GetDetailsAsync(PackageRunner.Current, status, entry, linked.Token); }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }
            cancel.ThrowIfCancellationRequested();
            details ??= new PackageDetails(entry.Id, entry.Manager, entry.Source, entry.Name, entry.Description, Publisher: entry.Publisher, InstalledVersion: entry.Version, AvailableVersion: entry.NewVersion);
            detailsCache[entry.Key] = details;
        }
        return details.FormatText(desktopExtra, installed: ActiveTab != WindowsAppsTab.Discover);
    }

    void RenderQueue()
    {
        QueuePanel.Visibility = host.Category == "Windows apps" && Queue.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        queueView.Sync();
    }

    void LoadSavedSorts()
    {
        if (string.IsNullOrWhiteSpace(Settings.PackagesViewSorts)) return;
        foreach (string part in Settings.PackagesViewSorts.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] bits = part.Split(':');
            if (bits.Length == 3 && Enum.TryParse<WindowsAppsTab>(bits[0], out var tab))
                viewSorts[tab] = (bits[1], bits[2] == "1" ? ListSortDirection.Descending : ListSortDirection.Ascending);
        }
    }

    void SaveSorts()
    {
        Settings.PackagesViewSorts = string.Join("|", viewSorts.Select(kv => $"{kv.Key}:{kv.Value.Property}:{(kv.Value.Direction == ListSortDirection.Descending ? 1 : 0)}"));
        Settings.Save();
    }

#if DEBUG
    internal int BadgeCountForVerification => updatesBadge.Visibility == Visibility.Visible && int.TryParse(updatesBadgeText.Text.TrimEnd('+'), out int n) ? n : 0;
    internal MaintenanceRow[] RowsForVerification => table.ItemsSource as MaintenanceRow[] ?? [];
    internal string EmptyTitleForVerification => EmptyStateBanner.Visibility == Visibility.Visible ? emptyTitle.Text : "";
    internal string EmptyDetailForVerification => EmptyStateBanner.Visibility == Visibility.Visible ? emptyDetail.Text : "";
    internal string WarningTextForVerification => WarningBanner.Visibility == Visibility.Visible ? warningJoined : "";
    internal string[] WarningChipsForVerification => WarningBanner.Visibility == Visibility.Visible ? warningChips.Children.OfType<Border>().Select(b => ((TextBlock)b.Child).Text).ToArray() : [];
    // MAINT-73: the Updates banner with an empty list while the managers are listing, then after they finished with none.
    internal (string Loading, string Loaded) EmptyUpdatesBannersForVerification()
    {
        var saved = UpdateEntries; bool wasLoading = managersLoading;
        UpdateEntries = [];
        managersLoading = true; RenderCurrentTab(); string loading = EmptyTitleForVerification;
        managersLoading = false; RenderCurrentTab(); string loaded = EmptyTitleForVerification;
        UpdateEntries = saved; managersLoading = wasLoading; RenderCurrentTab();
        return (loading, loaded);
    }
    internal void SetSourceCheckedForVerification(string key, bool isChecked)
    {
        if (sourceTreeBoxes.TryGetValue(key, out var cb))
        {
            cb.IsChecked = isChecked;
            // If it's a manager key, also propagate to children as clicking does
            string prefix = key + ":";
            foreach (var kv in sourceTreeBoxes)
                if (kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) kv.Value.IsChecked = isChecked;
            ApplyViewFilter();
        }
    }
    internal Exception DiscoverFailureForVerification;
    internal string ForkProblemForVerification => forkProblem;
    internal void MarkForkForVerification(MaintenanceRow row) => MarkForkNow(row);
    internal void SetAllSourcesCheckedForVerification(bool value) => SetAllSourcesChecked(value);
    internal void SetSearchInForVerification(PackageManagerId id, bool isChecked)
    {
        if (searchInBoxes.TryGetValue(id, out var cb)) cb.IsChecked = isChecked;
    }
    internal void SetStatesForVerification(PackageManagerStatus[] statuses, PackageEntry[] installed, PackageEntry[] updates, string[] warnings)
    {
        Statuses = statuses;
        InstalledEntries = installed;
        UpdateEntries = updates;
        currentWarnings = warnings ?? [];
        BuildSourcesTree();
        UpdateBadge();
        RenderCurrentTab();
    }
#endif
}
