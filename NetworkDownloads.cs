using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FileExplorer;

internal sealed partial class PerformancePanel
{
    internal DownloadsClient DownloadsClientInstance = DownloadsClient.Shared;
    Button downloadsCard, downloadsDetailsToggle, downloadsAllow;
    DownloadsAtOnce downloadsAtOnce;
    readonly TextBlock downloadsCardValue = new(), downloadsCardText = new();
    readonly Grid downloadsCardBar = new() { Height = 6, VerticalAlignment = VerticalAlignment.Center };
    readonly Grid downloadsPage = new();
    readonly DownloadsListView downloadsList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, SelectionMode = SelectionMode.Extended };
    readonly ObservableCollection<DownloadRow> downloadsRows = new();
    readonly Border downloadsStoppedBanner = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(6) };
    readonly TextBlock downloadsStoppedText = new() { Text = "The downloads service stopped.", VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock downloadsActionStatus = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    readonly DispatcherTimer downloadsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    bool downloadsBuilt, downloadsWindowHooked;
    Task downloadsRefreshTask = Task.CompletedTask;
    Task downloadsCardTask = Task.CompletedTask;

    bool DownloadsShown => DownloadsClientInstance.Enabled;

    void BuildDownloadsView()
    {
        if (downloadsBuilt) return;
        downloadsBuilt = true;
        downloadsTimer.Tick += (_, _) =>
        {
            if (ShouldRunDownloadsTimer() && downloadsRefreshTask.IsCompleted)
                downloadsRefreshTask = RefreshDownloadsAsync();
            else if (!ShouldRunDownloadsTimer())
                downloadsTimer.Stop();
        };

        downloadsPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        downloadsPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        downloadsPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        downloadsPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
        downloadsPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // GridSplitter
        downloadsPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Details pane

        // Toolbar (#236: every command routed through awaited RunDownloadsCommandAsync; DL-49: icon pills + right-aligned At once)
        downloadsPage.Children.Add(BuildDownloadsToolbar());

        // Action status line (#236)
        downloadsActionStatus.SetResourceReference(TextBlock.ForegroundProperty, "TransferWarn");
        Grid.SetRow(downloadsActionStatus, 1);
        downloadsPage.Children.Add(downloadsActionStatus);

        // Stopped banner (DL-03)
        var bannerGrid = new DockPanel();
        var startBtn = new Button { Content = "Start", Margin = new Thickness(12, 0, 0, 0) };
        startBtn.Does("settings.do=start").SetResourceReference(StyleProperty, "Tab");
        startBtn.Click += async (_, _) => await RunDownloadsCommandAsync(async () =>
        {
            bool ok = await DownloadsClientInstance.StartAsync();
            if (!ok) ShowDownloadsMessage(DownloadsClientInstance.LastError ?? "Could not start the downloads service.");
            await RefreshDownloadsAsync();
        });
        DockPanel.SetDock(startBtn, Dock.Right);
        bannerGrid.Children.Add(startBtn);
        bannerGrid.Children.Add(downloadsStoppedText);
        downloadsStoppedBanner.SetResourceReference(Border.BackgroundProperty, "SurfaceCard");
        downloadsStoppedBanner.Child = bannerGrid;
        Grid.SetRow(downloadsStoppedBanner, 2);
        downloadsPage.Children.Add(downloadsStoppedBanner);

        // GridView ListView (DL-05, DL-23, DL-25)
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Name", CellTemplate = DownloadNameCell(), Width = 260 });
        view.Columns.Add(new GridViewColumn { Header = "Source", CellTemplate = SourceCell(), Width = 140 }); // DL-44
        view.Columns.Add(new GridViewColumn { Header = "Folder", CellTemplate = TextCell("Folder"), Width = 180 });
        view.Columns.Add(new GridViewColumn { Header = "Size", CellTemplate = TextCell("SizeText"), Width = 90 });
        view.Columns.Add(new GridViewColumn { Header = "Progress", CellTemplate = TextCell("ProgressText"), Width = 80 });
        view.Columns.Add(new GridViewColumn { Header = "Download", CellTemplate = ColoredTextCell("DownSpeedText", "Accent"), Width = 100 });
        view.Columns.Add(new GridViewColumn { Header = "Upload", CellTemplate = ColoredTextCell("UpSpeedText", "TransferWarn"), Width = 100 });
        view.Columns.Add(new GridViewColumn { Header = "Time left", CellTemplate = TextCell("EtaText"), Width = 90 });
        view.Columns.Add(new GridViewColumn { Header = "Status", CellTemplate = TextCell("StatusText"), Width = 220 });
        downloadsList.View = view;
        BuildDownloadsTree(view);
        downloadsList.ItemsSource = downloadsRows;
        AutomationProperties.SetName(downloadsList.Does("list details.all change.all cancel.all"), "Downloads list"); // Ctrl+A takes them all
        downloadsList.MouseDoubleClick += DownloadsList_DoubleClick;
        downloadsList.SelectionChanged += (_, _) => { ShowDownloadsAllow(); OnDownloadSelectionChanged(); };
        downloadsList.PreviewKeyDown += DownloadsList_KeyDown;
        downloadsList.ContextMenu = BuildDownloadsContextMenu();
        ClickToCopy.Attach(downloadsList);
        var listHost = new DockPanel();
        DockPanel.SetDock(downloadsSearch, Dock.Top);
        listHost.Children.Add(downloadsSearch);
        listHost.Children.Add(downloadsList);
        Grid.SetRow(listHost, 3);
        downloadsPage.Children.Add(listHost);

        BuildDownloadDetailsPane();
        BuildCaptchaPanel();
    }

    static DataTemplate ColoredTextCell(string property, string brushKey)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(property));
        text.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        return new DataTemplate { VisualTree = text };
    }

    DownloadRow[] SelectedDownloadRows() =>
        downloadsList.SelectedItems.OfType<DownloadRow>().ToArray();

    ContextMenu BuildDownloadsContextMenu()
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, string does, Func<Task> action, string tip = null)
        {
            var m = new MenuItem { Header = header, ToolTip = tip }.Does(does);
            m.Click += async (_, _) => await RunDownloadsCommandAsync(action);
            menu.Items.Add(m);
            return m;
        }
        var open = Item("Open", "window:open_file", () => { OpenSelectedDownload(); return Task.CompletedTask; });
        var show = Item("Show in Pathweft", "window:show_in_folder", () => { ShowSelectedDownloadInPathweft(); return Task.CompletedTask; });
        var chooseFiles = Item("Choose files", "change.take", () => { OpenChooseFilesForSelected(); return Task.CompletedTask; });
        var limit = Item("Limit speed…", "change.options.download_limit_kb", LimitSelectedDownloadSpeedAsync);
        menu.Items.Add(new Separator());
        var forceStart = Item("Force start", "change.start=now", ForceStartSelectedAsync,
            "Starts now. If all places are taken, the last started download waits meanwhile.");
        var moveTop = Item("Move to top", "change.queue=top", () => MoveSelectedQueueAsync("top"));
        var moveUp = Item("Move up\tAlt+Up", "change.queue=up", () => MoveSelectedQueueAsync("up"));
        var moveDown = Item("Move down\tAlt+Down", "change.queue=down", () => MoveSelectedQueueAsync("down"));
        var moveBottom = Item("Move to bottom", "change.queue=bottom", () => MoveSelectedQueueAsync("bottom"));
        menu.Items.Add(new Separator());
        var pause = Item("Pause", "pause", PauseSelectedAsync);
        var resume = Item("Resume", "resume", ResumeSelectedAsync);
        var startCandidate = Item("Start only this candidate…", "owner:start_torbox_candidate", StartSelectedCandidateAsync);
        var tryAgain = Item("Try again", "resume", TryAgainSelectedAsync);
        var allow = Item("Allow in Control D…", "allow_domain", AllowBlockedDownloadAsync);
        var copyLink = Item("Copy link", "details=link", CopySelectedLinkAsync);
        var addAgain = Item("Add again", "find.again", AddAgainSelectedAsync);
        var priority = new MenuItem { Header = "Priority" }.Does("change.priority=high change.priority=normal change.priority=low"); // TORR-06: of files within their torrent
        foreach (string level in new[] { "High", "Normal", "Low" })
        {
            var m = new MenuItem { Header = level }.Does("change.priority=" + level.ToLowerInvariant());
            m.Click += async (_, _) => await RunDownloadsCommandAsync(() => SetSelectedPriorityAsync(level.ToLowerInvariant()));
            priority.Items.Add(m);
        }
        menu.Items.Add(priority);
        menu.Items.Add(new Separator());
        var clear = Item("Clear from the list", "clear_finished", ClearSelectedFilesAsync);
        Item("Remove", "cancel", () => DownloadsRemoveSelectedAsync(deleteFiles: false));
        Item("Remove and delete files", "cancel.delete_files", () => DownloadsRemoveSelectedAsync(deleteFiles: true));

        // What a file has only through its torrent.
        var ofWhole = new[] { limit, forceStart, moveTop, moveUp, moveDown, moveBottom }.ToDictionary(m => m, m => (string)m.Header);

        menu.Opened += (_, _) =>
        {
            var sel = SelectedDownloadRows();
            bool any = sel.Length > 0;
            bool single = sel.Length == 1, one = single && sel[0].Downloads.Length == 1; // not several files that TorBox fetches
            var first = single ? sel[0].Item : null;
            var engine = one ? sel[0].Downloads[0] : null;
            var all = SelectedWhole();
            var (whole, files) = SelectedTargets(lines: true);
            DownloadItem[] targets = [.. whole, .. files];
            open.IsEnabled = single && first.Status == "complete" && sel[0].Node?.Kind is not (DownloadRowKind.Folder or DownloadRowKind.Set);
            show.IsEnabled = single && first.FirstFile is { Length: > 0 };
            chooseFiles.Visibility = one && CanChooseFiles(engine)
                ? Visibility.Visible : Visibility.Collapsed;
            limit.IsEnabled = all.Any(i => !DownloadsClient.IsJob(i.Gid));
            bool anyWaiting = all.Any(i => i.Status == "waiting" && !i.Returning && !DownloadsClient.IsJob(i.Gid));
            bool bySpeed = DownloadsClientInstance.ReadSettings().ConcurrentBelowKbps > 0;
            forceStart.ToolTip = bySpeed
                ? "Starts now, besides those that run."
                : "Starts now. If all places are taken, the last started download waits meanwhile.";
            forceStart.IsEnabled = all.Any(CanForceStart);
            moveTop.IsEnabled = moveUp.IsEnabled = moveDown.IsEnabled = moveBottom.IsEnabled = anyWaiting;
            pause.IsEnabled = targets.Any(i => i.Status is "active" or "waiting" && !i.Returning);
            resume.IsEnabled = targets.Any(CanResume);
            tryAgain.Visibility = targets.Any(i => i.Status == "error" && CanResume(i)) ? Visibility.Visible : Visibility.Collapsed;
            allow.Visibility = BlockedDownloadRows().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            copyLink.IsEnabled = addAgain.IsEnabled = one && !DownloadsClient.IsJob(engine.Gid);
            bool part = sel.Any(r => r.IsPart);
            var inside = SelectedTargets().Files; // not those of a torrent that is selected itself
            priority.Visibility = inside.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            string now = PriorityOf(sel);
            foreach (MenuItem level in priority.Items) level.IsChecked = string.Equals((string)level.Header, now, StringComparison.OrdinalIgnoreCase);
            clear.Visibility = inside.Any(f => f.Status == "complete") ? Visibility.Visible : Visibility.Collapsed;
            NameWhole(ofWhole, part);
            bool heldByProgram = targets.Any(i => i.ProgramCandidates > 0);
            startCandidate.Visibility = CandidateToStart(sel) != null ? Visibility.Visible : Visibility.Collapsed;
            resume.ToolTip = heldByProgram ? DownloadsClient.ProgramChoiceHelp : null;
            resume.Header = !heldByProgram && one && whole.Length == 1 && files.Length == 0 && DownloadsClient.WaitsForChoice(whole[0])
                ? "Resume whole download" : "Resume";
            if (one && all.Length == 1 && DownloadsClient.WaitsForChoice(all[0]))
                forceStart.Header = "Force start whole download";
        };
        return menu;
    }

    static readonly Dictionary<Key, string> QueueKeys = new() { [Key.Up] = "up", [Key.Down] = "down" };

    void DownloadsList_KeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.None && TreeKey(e.Key, FocusedDownload() ?? downloadsList.SelectedItem as DownloadRow)) e.Handled = true;
        if (Keyboard.Modifiers != ModifierKeys.Alt) return;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!QueueKeys.TryGetValue(key, out string where)) return;
        e.Handled = true;
        _ = RunDownloadsCommandAsync(() => MoveSelectedQueueAsync(where));
    }

    void ShowDownloadsAllow() => downloadsAllow.Visibility = BlockedDownloadRows().Length > 0 ? Visibility.Visible : Visibility.Collapsed; // DL-32

    void ShowDownloadsMessage(string message)
    {
        downloadsActionStatus.Text = message ?? "";
        downloadsActionStatus.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// DL-48. The settings may lie on a drive that makes writes wait.
    async Task<bool> KeepDownloadsAtOnceAsync(Action<DownloadsSettings> change)
    {
        bool kept = false;
        await RunDownloadsCommandAsync(async () => { await Task.Run(() => DownloadsClientInstance.UpdateSettings(change)); kept = true; });
        return kept;
    }

    // #236: single awaited command boundary so no exception escapes WPF handlers.
    async Task RunDownloadsCommandAsync(Func<Task> action)
    {
        ShowDownloadsMessage(null);
        try { await action(); }
        catch (DownloadUncertainOutcomeException ex) { ShowDownloadsMessage(ex.Message); }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { ShowDownloadsMessage(ex.Message); }
    }

    internal void ShowDownloadsCard()
    {
        if (downloadsCard == null) return;
        bool on = DownloadsShown;
        downloadsCard.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        int visible = 3 + (ControlDShown ? 1 : 0) + (on ? 1 : 0);
        networkCards.Columns = visible;
        if (!on && networkTab == 4) SelectNetworkTab(0);
    }

    bool ShouldRunDownloadsTimer()
    {
        if (selected != Network || networkTab != 4 || !Showing || !DownloadsShown) return false;
        var win = Window.GetWindow(this);
        return win == null || win.WindowState != WindowState.Minimized;
    }

    void EnsureDownloadsWindowHook()
    {
        if (downloadsWindowHooked) return;
        var win = Window.GetWindow(this);
        if (win == null) return;
        downloadsWindowHooked = true;
        win.StateChanged += (_, _) => UpdateDownloadsTimer();
    }

    void UpdateDownloadsTimer()
    {
        EnsureDownloadsWindowHook();
        if (ShouldRunDownloadsTimer())
        {
            BuildDownloadsView();
            if (!downloadsTimer.IsEnabled) downloadsTimer.Start();
            if (downloadsRefreshTask.IsCompleted) downloadsRefreshTask = RefreshDownloadsAsync();
        }
        else
        {
            downloadsTimer.Stop();
        }
    }

    // #233: update the Downloads widget from aria2.getGlobalStat on the Network window's own poll even when the list is hidden.
    internal void PollDownloadsWidget()
    {
        if (!DownloadsShown || downloadsCard == null || !downloadsCardTask.IsCompleted) return;
        downloadsCardTask = RefreshDownloadsCardAsync();
    }

    const string CardWaiting = "Waiting for downloads service", CardStopped = "Service not running";

    /// #747: whether the card shows totals the service gave.
    bool downloadsCardRead;

    /// #747: a service that runs and is slow has not stopped: the last totals stay.
    void ShowDownloadsCardWaiting()
    {
        if (downloadsCardRead) return;
        downloadsCardValue.Text = "Loading...";
        downloadsCardText.Text = CardWaiting;
    }

    void ShowDownloadsCardStopped()
    {
        downloadsCardRead = false;
        downloadsCardValue.Text = "Stopped";
        downloadsCardText.Text = CardStopped;
    }

    static string CardValue(IReadOnlyCollection<DownloadItem> downloads)
    {
        var items = DownloadSets.Lines(downloads);
        int receiving = items.Count(i => i.PayloadSpeed > 0);
        return receiving > 0 ? $"{receiving} downloading" : $"{items.Length}";
    }

    async Task RefreshDownloadsCardAsync()
    {
        // #218: views may recover a stale descriptor once (bounded by the client's recovery counter).
        var stat = await DownloadsClientInstance.GetGlobalStatAsync();
        if (stat == null)
        {
            if (DownloadsClientInstance.ServiceProcessRunning) ShowDownloadsCardWaiting();
            else ShowDownloadsCardStopped();
            return;
        }
        string sched = await GetScheduleBadgeAsync();
        int total = stat.NumActive + stat.NumWaiting + stat.NumStopped;
        // The totals count each file that TorBox fetches; the list tells which belong together (TORR-10).
        if (!downloadsCardRead || total == 0) downloadsCardValue.Text = $"{total}";
        downloadsCardRead = true;
        if (downloadsCardText.Text == CardStopped) downloadsCardText.Text = CardWaiting; // it runs again; the line comes with the list
        var list = total == 0 ? null : await DownloadsClientInstance.ListAllPagedAsync();
        if (total > 0 && list is not { Complete: true }) return; // #747: no list is not "Idle"; the line stays as last read
        var items = list?.Items ?? [];
        if (items.Count > 0) downloadsCardValue.Text = CardValue(items);
        string line = total > 0 && items.Count == 0 ? "Idle" : DownloadsLine(items);
        var asks = await DownloadsClientInstance.CaptchasForUserAsync();
        if (asks != null || downloadsCardText.Text is CardWaiting or CardStopped)
            ShowDownloadsCardText(string.IsNullOrEmpty(sched) ? line : $"{line} · {sched}", asks is { Length: > 0 }, items.Any(i => i.Status == "error"));
    }

    async Task<string> GetScheduleBadgeAsync()
    {
        try
        {
            var st = await DownloadsClientInstance.StateAsync();
            if (st?.Schedule is { On: true } s)
                return string.IsNullOrEmpty(s.Until) ? "Schedule active" : $"Schedule until {s.Until}";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        return null;
    }

    string downloadsWaitingLine;
    readonly HashSet<string> downloadsAccountsTold = new(StringComparer.Ordinal);

    /// MEGA-R1: once for each trouble; the files go on without the account.
    void TellOfAccounts(Dictionary<string, string> accounts)
    {
        foreach (var (site, trouble) in accounts ?? [])
            if (downloadsAccountsTold.Add(site + "\n" + trouble))
                ShowDownloadsMessage($"The sign-in for {site} needs your attention: {trouble}. Files go on without it. Settings, Downloads has the account under Mega.");
    }

    bool downloadsEverLoaded;

    internal async Task RefreshDownloadsAsync()
    {
        if (!DownloadsShown) return;
        var result = await DownloadsClientInstance.ListAllPagedAsync();
        if (result == null)
        {
            if (DownloadsClientInstance.ServiceProcessRunning)
            {
                string why = DownloadsClientInstance.LastError ?? "no answer";
                if (!downloadsEverLoaded)
                {
                    downloadsWaitingLine = "The downloads service has not answered yet (" + why + "). Trying again.";
                }
                else
                {
                    downloadsWaitingLine = "The downloads service is slow to answer. The list is as last read (" + why + ").";
                }
                ShowDownloadsCardWaiting();
                downloadsStoppedBanner.Visibility = Visibility.Collapsed;
                ShowDownloadsMessage(downloadsWaitingLine);
                return;
            }
            // #218, #236: show why the list could not be read, with Start on the banner.
            string stoppedWhy = DownloadsClientInstance.LastError;
            downloadsStoppedText.Text = string.IsNullOrEmpty(stoppedWhy) ? "The downloads service stopped." : "The downloads service is not answering: " + stoppedWhy;
            downloadsStoppedBanner.Visibility = Visibility.Visible;
            ShowDownloadsCardStopped();
            return;
        }
        downloadsStoppedBanner.Visibility = Visibility.Collapsed;
        if (!result.Complete)
        {
            if (!downloadsEverLoaded)
            {
                downloadsWaitingLine = "The downloads service has not answered yet (" + result.Error + "). Trying again.";
            }
            else
            {
                // DL-43: half a list changes nothing; the rows stay as last read, and the line goes with the next whole answer.
                downloadsWaitingLine = "The downloads service is slow to answer. The list is as last read (" + result.Error + ").";
            }
            ShowDownloadsCardWaiting();
            ShowDownloadsMessage(downloadsWaitingLine);
            return;
        }
        if (downloadsWaitingLine != null && downloadsActionStatus.Text == downloadsWaitingLine) ShowDownloadsMessage(null);
        downloadsWaitingLine = null;
        downloadsEverLoaded = true;

        DownloadsState state = null;
        string schedBadge = null;
        try
        {
            state = await DownloadsClientInstance.StateAsync();
            TellOfAccounts(state?.Accounts);
            if (state?.Schedule is { On: true } s)
                schedBadge = string.IsNullOrEmpty(s.Until) ? "Schedule active" : $"Schedule until {s.Until}";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }

        var priorHolds = state == null ? downloadsItems.Where(i => i.AutoTorrentHeld).ToDictionary(i => i.Gid, i => i.AutoTorrentSelection) : null;
        var items = result.Items.Select(i => state != null ? state.WithSelection(i) :
            priorHolds.TryGetValue(i.Gid, out var note) ? i with { AutoTorrentSelection = note } : i).ToList();
        (downloadsItems, downloadsNotes) = (items, state?.Notes);
        ShowDownloadRows();

        ShowDownloadsAllow();
        downloadsCardValue.Text = CardValue(items);
        downloadsCardRead = true;
        string line = DownloadsLine(items);
        ShowDownloadsCardText(string.IsNullOrEmpty(schedBadge) ? line : $"{line} · {schedBadge}", items.Any(i => i.ModuleNote == DownloadsClient.CaptchaNote), items.Any(i => i.Status == "error"));
        await RefreshCaptchasAsync(items);

        await RefreshDownloadDetailsAsync();
    }

    static string FmtSpeed(long bytesPerSec) => MainWindow.Fmt(bytesPerSec) + "/s";

    internal static string AccountAttentionText(string trouble) =>
        $"Your Mega sign-in needs attention: {trouble.TrimEnd('.')}. Files go on without it. Settings, Downloads has the account under Mega.";

    void ShowAddResultMessage(DownloadAddResult result, bool named = true)
    {
        if (AddResultText(result, named) is { } said) ShowDownloadsMessage(said);
    }

    static string AddResultText(DownloadAddResult result, bool named)
    {
        string err = result.Errors.Count > 0 ? result.Detail(named) : null;
        string acct = !string.IsNullOrEmpty(result.AccountTrouble) ? AccountAttentionText(result.AccountTrouble) : null;
        return err != null && acct != null ? err + " " + acct : err ?? acct;
    }

    // DL-10, DL-26: shared Add dialog.
    async Task DownloadsAddAsync()
    {
        string defaultDir = DownloadsClientInstance.ReadSettings().Dir;
        var req = DownloadAddDialog.Ask(Window.GetWindow(this), defaultDir, DownloadsClientInstance);
        if (req == null) return;
        if (string.Equals(req.Folder, defaultDir, StringComparison.OrdinalIgnoreCase)) req = req with { Folder = null };
        await ShowAddedDownloadsAsync(await req.AddAsync(DownloadsClientInstance));
    }

    async Task DownloadsAddTorrentAsync()
    {
        var dlg = new OpenFileDialog { Title = "Add torrent or metalink", Filter = "Torrent & Metalink (*.torrent;*.metalink;*.meta4)|*.torrent;*.metalink;*.meta4|All files (*.*)|*.*" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true || string.IsNullOrEmpty(dlg.FileName)) return;
        await ShowAddedDownloadsAsync(await DownloadAdds.AddFileAsync(DownloadsClientInstance, dlg.FileName, null), named: false);
    }

    Task PauseSelectedAsync() => DownloadsActionSelectedAsync(i => i.Status is "active" or "waiting" && !i.Returning, "Only a download that is running or waiting can be paused.",
        async i => { if (await DownloadsClientInstance.PauseAsync(i.Gid) == null) throw new IOException(DownloadsClientInstance.LastError ?? "The downloads service did not answer."); }, "pause");

    internal static DownloadItem CandidateToStart(DownloadRow[] rows) =>
        rows is [var row] && row.Node?.Kind is not (DownloadRowKind.Folder or DownloadRowKind.Set)
        && row.Downloads is [var item] && item is { ProgramCandidates: 1, Status: "paused", Set: not null, Chooses: not null }
        && DownloadsClient.IsJob(item.Gid) ? item : null;

    async Task StartSelectedCandidateAsync()
    {
        if (CandidateToStart(SelectedDownloadRows()) is not { } item) return;
        string name = DownloadSource.Shown(item.Name);
        string warning = string.IsNullOrEmpty(item.ModuleNote) ? "" : "\n\n" + item.ModuleNote;
        if (MessageBox.Show(Window.GetWindow(this), $"Start only “{name}” before the requesting program chooses? Other files stay on hold. This does not submit a choice for the program.{warning}",
            "Start one TorBox candidate", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await DownloadsClientInstance.StartCandidateAsync(item.Gid, item.Chooses);
        DownloadProgressWatcher.NotifyChanged();
        await RefreshDownloadsAsync();
    }

    static bool CanChooseFiles(DownloadItem i) => !i.AutoTorrentHeld && !DownloadsClient.IsJob(i.Gid)
        && (i.IsTorrent || i.Files.Length > 1 || DownloadsClient.WaitsForChoice(i));
    static bool CanForceStart(DownloadItem i) => !i.AutoTorrentHeld && i.Status is "waiting" or "paused" && !i.Returning && !DownloadsClient.IsJob(i.Gid);
    static bool CanResume(DownloadItem i) => !i.AutoTorrentHeld && (i.Status is "paused" or "error" || i.Status == "waiting" && (i.Returning || DownloadsClient.IsJob(i.Gid)));

    // DL-34, DL-46: a failed one starts again too. A waiting row of ours (job or returning engine error) asks at once.
    // CHO-2: of several, the service leaves those alone whose files are still to be chosen; one alone starts.
    async Task ResumeSelectedAsync()
    {
        var (whole, files) = SelectedTargets(lines: true);
        int several = whole.Length + files.Length;
        whole = [.. whole.Where(CanResume)];
        // A displayed candidate is not an invitation to start the whole torrent.
        if ((several < 2 && !whole.Any(i => i.ProgramCandidates > 0)) || whole.Length == 0)
        {
            await DownloadsActionSelectedAsync(CanResume, "Only a paused or failed download can be resumed.", i => DownloadsClientInstance.ResumeAsync(i.Gid), "resume");
            return;
        }
        var said = new List<string>();
        try { AddResumed(said, await DownloadsClientInstance.ResumeManyAsync([.. whole.Select(i => i.Gid)]), whole); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { said.Add(ex.Message); }
        await ChangeSelectedFilesAsync([.. files.Where(CanResume)], "resume", said);
        if (said.Count > 0) ShowDownloadsMessage(string.Join("\n", said));
        DownloadProgressWatcher.NotifyChanged();
        await RefreshDownloadsAsync();
    }

    static void AddResumed(List<string> said, DownloadsClient.ResumedMany told, DownloadItem[] rows)
    {
        said.AddRange(told.Errors.Select(e => (rows.FirstOrDefault(r => r.Gid == e.Id)?.Name is { } name ? name + ": " : "") + e.Error));
        if (told.Waiting > 0) said.Add(DownloadsClient.StillWait(told));
    }

    /// Each selected download by itself: one that is refused is named, and the others still go on. Files of torrents go in one request (TORR-06).
    async Task DownloadsActionSelectedAsync(Func<DownloadItem, bool> fits, string noneFits, Func<DownloadItem, Task> action, string fileAction)
    {
        var (whole, files) = SelectedTargets(lines: true);
        if (whole.Length + files.Length == 0) return;
        whole = [.. whole.Where(fits)];
        files = [.. files.Where(fits)];
        if (whole.Length + files.Length == 0) { ShowDownloadsMessage(noneFits); return; }
        var errors = new List<string>();
        foreach (var item in whole)
        {
            try { await action(item); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add(whole.Length + files.Length == 1 ? ex.Message : $"{item.Name}: {ex.Message}"); }
        }
        await ChangeSelectedFilesAsync(files, fileAction, errors);
        if (errors.Count > 0) ShowDownloadsMessage(string.Join("\n", errors));
        DownloadProgressWatcher.NotifyChanged();
        await RefreshDownloadsAsync();
    }

    async Task ResumeAllDownloadsAsync()
    {
        string[] errors = await DownloadsClientInstance.ResumeAllAsync();
        if (errors.Length > 0) ShowDownloadsMessage(string.Join("\n", errors));
        DownloadProgressWatcher.NotifyChanged();
        await RefreshDownloadsAsync();
    }

    async Task ClearFinishedDownloadsAsync()
    {
        var (_, errors) = await DownloadsClientInstance.ClearFinishedAsync();
        if (errors.Count > 0) ShowDownloadsMessage(string.Join("\n", errors));
        await RefreshDownloadsAsync();
    }

    async Task DownloadsSimpleActionAsync(Func<Task<System.Text.Json.JsonElement?>> action)
    {
        var r = await action();
        if (r == null) ShowDownloadsMessage(DownloadsClientInstance.LastError ?? "The downloads service did not answer.");
        await RefreshDownloadsAsync();
    }

    /// How many downloads these rows are: a torrent's own files go with it, and what TorBox fetches of one is one.
    static int CountRows(DownloadRow[] rows)
    {
        var counted = new HashSet<string>(StringComparer.Ordinal);
        int count = 0;
        foreach (var row in rows.OrderBy(r => r.Node?.Depth ?? 0))
        {
            if (row.IsPart && counted.Contains(row.Engine.Gid)) continue;
            bool fresh = false;
            foreach (var i in row.IsPart ? row.Node.Members : row.Downloads) fresh |= counted.Add(i.Gid);
            if (fresh) count++;
        }
        return count;
    }

    internal async Task DownloadsRemoveSelectedAsync(bool deleteFiles, bool skipConfirm = false)
    {
        var sel = SelectedDownloadRows();
        if (sel.Length == 0) return;
        var (whole, files) = SelectedTargets();
        if (!skipConfirm && (deleteFiles || whole.Concat(files).Any(i => i.Status is "active" or "waiting" or "paused")))
        {
            string target = sel.Length == 1 ? $"\"{sel[0].Item.Name}\"" : whole.Length == 0 ? $"{files.Length} files" : $"{CountRows(sel)} downloads";
            string q = deleteFiles ? $"Remove {target} and delete files?" : $"Remove {target}?";
            string d = deleteFiles ? "The downloaded files and their control files will be deleted." : "Active downloads will be stopped and removed from the list.";
            if (PromptDialog.Choose(Window.GetWindow(this), q, d, "Remove", "Cancel") != 0) return;
        }
        var errors = new List<string>();
        foreach (var item in whole)
        {
            var res = await DownloadsClientInstance.RemoveAndDeleteAsync(item.Gid, deleteFiles);
            if (!string.IsNullOrEmpty(res.Error)) errors.Add(res.Error);
        }
        await RemoveFilesAsync(files, deleteFiles, errors);
        if (errors.Count > 0) ShowDownloadsMessage(string.Join(" ", errors));
        await RefreshDownloadsAsync();
    }

    async Task LimitSelectedDownloadSpeedAsync()
    {
        var sel = SelectedWhole().Where(i => !DownloadsClient.IsJob(i.Gid)).ToArray();
        if (sel.Length == 0) { ShowDownloadsMessage("Its speed can be limited once it has started."); return; }
        string val = PromptDialog.Ask(Window.GetWindow(this), "Limit download speed", "Maximum download speed in KB/s (0 = no limit):", "0", "Set", selectAll: true);
        if (val == null || !int.TryParse(val.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int kbps) || kbps < 0) return;
        string opt = kbps == 0 ? "0" : $"{kbps}K";
        foreach (var item in sel)
        {
            var r = await DownloadsClientInstance.ChangeOptionAsync(item.Gid, new Dictionary<string, string> { ["max-download-limit"] = opt });
            if (r == null) ShowDownloadsMessage(DownloadsClientInstance.LastError ?? "Could not set speed limit.");
        }
        await RefreshDownloadsAsync();
    }

    // DL-25: move waiting downloads in the queue.
    internal async Task MoveSelectedQueueAsync(string where)
    {
        var chosen = SelectedWhole().Select(i => i.Gid).ToHashSet();
        if (chosen.Count == 0 || await DownloadsClientInstance.ListAllAsync() is not { } list) return;
        var errors = await DownloadsClientInstance.MoveInQueueAsync(list, chosen, where);
        if (errors.Count > 0) ShowDownloadsMessage(string.Join("\n", errors.Select(e => (list.FirstOrDefault(r => r.Gid == e.Gid)?.Name is { } name ? name + ": " : "") + e.Error)));
        await RefreshDownloadsAsync();
    }

    internal async Task ForceStartSelectedAsync()
    {
        var selected = SelectedWhole();
        bool alone = selected.Length == 1;
        var targets = selected.Where(CanForceStart).ToArray();
        if (targets.Length == 0) return;
        var rows = downloadsItems.ToArray();
        var said = new List<string>();
        try
        {
            var errors = await DownloadsClientInstance.StartNowAsync(targets, rows, alone);
            // CHO-2: of several, how many torrents still wait.
            int waiting = alone ? 0 : errors.RemoveAll(e => e.Error == DownloadsClient.ChooseFirst);
            if (waiting > 0) said.Add(DownloadsClient.StillWait(waiting));
            said.AddRange(errors.Select(e => (rows.FirstOrDefault(r => r.Gid == e.Gid)?.Name is { } name ? name + ": " : "") + e.Error));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { said.Add(ex.Message); }
        if (said.Count > 0) ShowDownloadsMessage(string.Join("\n", said));
        await RefreshDownloadsAsync();
    }

    // DL-26: Try again keeps all of the download's own options.
    Task TryAgainSelectedAsync() => DownloadsActionSelectedAsync(i => i.Status == "error" && CanResume(i), "Only a failed download can be tried again.", i => DownloadsClientInstance.ResumeAsync(i.Gid), "resume");

    // DL-26: Copy link using ClipboardText.
    async Task CopySelectedLinkAsync()
    {
        if (downloadsList.SelectedItem is not DownloadRow { Downloads: [var engine] } row || DownloadsClient.IsJob(engine.Gid)) return;
        var detail = await DownloadsClientInstance.GetStatusDetailAsync(engine.Gid);
        string link = LinkFor(row, DownloadsClient.LinkOf(detail));
        if (string.IsNullOrEmpty(link)) { ShowDownloadsMessage("No link is available for this download."); return; }
#if DEBUG
        if (CopyLinkForVerification != null) { CopyLinkForVerification(link); return; }
#endif
        string err = ClipboardText.TrySet(link);
        if (err != null) ShowDownloadsMessage(err);
    }

    // DL-26: Add again opens the Add box pre-filled with the download's link and folder.
    async Task AddAgainSelectedAsync()
    {
        if (downloadsList.SelectedItem is not DownloadRow { Downloads: [var engine] } row || DownloadsClient.IsJob(engine.Gid)) return;
        var detail = await DownloadsClientInstance.GetStatusDetailAsync(engine.Gid);
        string link = LinkFor(row, DownloadsClient.LinkOf(detail));
        if (string.IsNullOrEmpty(link)) { ShowDownloadsMessage("No link is available for this download."); return; }
        string defaultDir = DownloadsClientInstance.ReadSettings().Dir;
        string folder = string.IsNullOrEmpty(engine.Dir) ? defaultDir : engine.Dir;
        var req = DownloadAddDialog.Ask(Window.GetWindow(this), folder, DownloadsClientInstance, initialText: link);
        if (req == null) return;
        if (string.Equals(req.Folder, defaultDir, StringComparison.OrdinalIgnoreCase)) req = req with { Folder = null };
        await ShowAddedDownloadsAsync(await req.AddAsync(DownloadsClientInstance));
    }

    // #235: open only when the left mouse button double-clicked an actual completed ListViewItem row.
    void DownloadsList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var hit = e.OriginalSource as DependencyObject;
        while (hit != null && hit is not ListViewItem) hit = VisualTreeHelper.GetParent(hit);
        if (hit is not ListViewItem { DataContext: DownloadRow row }) return;
        for (var on = e.OriginalSource as DependencyObject; on is Visual && on is not ListViewItem; on = VisualTreeHelper.GetParent(on)) if (on is ButtonBase) return; // the arrow, pressed twice
        if (row.Node?.HasChildren == true) ToggleDownload(row);
        else if (row.Item.Status == "complete") OpenDownloadItem(row.Item);
        else captchaPanel?.ShowJob(row.Gid);
    }

    internal static string ResolveOpenDownloadPath(DownloadItem item)
    {
        if (item == null || item.Status != "complete") return null;
        return item.FirstFile is { Length: > 0 } file && File.Exists(file) ? file : null;
    }

    void OpenSelectedDownload()
    {
        if (downloadsList.SelectedItem is DownloadRow row) OpenDownloadItem(row.Item);
    }

    static void OpenDownloadItem(DownloadItem item)
    {
        string file = ResolveOpenDownloadPath(item);
        if (file == null) return;
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    internal static bool RouteShowInPathweft(string file, Func<string, string, bool> handoff = null)
    {
        if (string.IsNullOrEmpty(file)) return false;
        string dir = Path.GetDirectoryName(file);
        string name = Path.GetFileName(file);
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name)) return false;
#if DEBUG
        if (ShowInPathweftForVerification != null) { ShowInPathweftForVerification(dir, name); return true; }
#endif
        return handoff != null && handoff(dir, name);
    }

    internal bool ShowSelectedDownloadInPathweft()
    {
        if (downloadsList.SelectedItem is not DownloadRow row || row.Item.FirstFile is not { Length: > 0 } file) return false;
        return ShowDownloadFileInPathweft(file);
    }

    internal bool ShowDownloadFileInPathweft(string file) => RouteShowInPathweft(file, (dir, name) =>
    {
        if (Window.GetWindow(this) is not MainWindow main) return false;
        if (Equals(main.HistoryButton.ToolTip, "Back to files"))
            main.HistoryButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        main.Left.NewTab();
        main.Left.Navigate(dir, name, record: false);
        return true;
    });

#if DEBUG
    internal static Action<string, string> ShowInPathweftForVerification;
    internal static Action<string> CopyLinkForVerification;
    internal Button DownloadsCardForVerification => downloadsCard;
    internal ListView DownloadsListForVerification => downloadsList;
    internal ObservableCollection<DownloadRow> DownloadsRowsForVerification => downloadsRows;
    internal DownloadsAtOnce AtOnceForVerification => downloadsAtOnce;
    internal FrameworkElement DownloadsPageForVerification => downloadsPage;
    internal static string[] QueueKeysForVerification => [.. QueueKeys.Values];
    internal int SelectedCountForVerification => CountRows(SelectedDownloadRows());
    internal string DownloadsCardShownForVerification => downloadsCardValue.Text + " / " + downloadsCardText.Text;
    internal Task RefreshDownloadsCardForVerificationAsync() => RefreshDownloadsCardAsync();
    internal string DownloadsMessageForVerification => downloadsActionStatus.Text;
    internal bool AllowShownForVerification => downloadsAllow.Visibility == Visibility.Visible;
    internal bool DownloadsTimerEnabledForVerification => downloadsTimer.IsEnabled;
    internal bool DownloadsStoppedShownForVerification => downloadsStoppedBanner.Visibility == Visibility.Visible;
    internal Task ClearFinishedForVerificationAsync() => RunDownloadsCommandAsync(ClearFinishedDownloadsAsync);
    internal Task PauseSelectedForVerificationAsync() => PauseSelectedAsync();
    internal Task ResumeSelectedForVerificationAsync() => ResumeSelectedAsync();
#endif
}
