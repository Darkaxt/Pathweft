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

// DL-05, DL-06, DL-23..DL-26: one row in the Network > Downloads list, updated in place by Gid.
public sealed class DownloadRow : INotifyPropertyChanged
{
    public string Gid { get; init; }
    string name, sourceText = "", sourceTip, folder, sizeText, progressText, downSpeedText, upSpeedText, etaText, statusText;
    internal DownloadItem Item { get; private set; }

    public string Name { get => name; private set => Set(ref name, value, nameof(Name)); }
    public string SourceText { get => sourceText; private set => Set(ref sourceText, value, nameof(SourceText)); }
    public string SourceTip { get => sourceTip; private set => Set(ref sourceTip, value, nameof(SourceTip)); }
    public string Folder { get => folder; private set => Set(ref folder, value, nameof(Folder)); }
    public string SizeText { get => sizeText; private set => Set(ref sizeText, value, nameof(SizeText)); }
    public string ProgressText { get => progressText; private set => Set(ref progressText, value, nameof(ProgressText)); }
    public string DownSpeedText { get => downSpeedText; private set => Set(ref downSpeedText, value, nameof(DownSpeedText)); }
    public string UpSpeedText { get => upSpeedText; private set => Set(ref upSpeedText, value, nameof(UpSpeedText)); }
    public string EtaText { get => etaText; private set => Set(ref etaText, value, nameof(EtaText)); }
    public string StatusText { get => statusText; private set => Set(ref statusText, value, nameof(StatusText)); }

    public event PropertyChangedEventHandler PropertyChanged;

    void Set(ref string field, string value, string prop)
    {
        if (string.Equals(field, value, StringComparison.Ordinal)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }

    static string Soon(long seconds) => seconds < 60 ? "under a minute" : seconds <= 90 * 60 ? $"{(seconds + 59) / 60} min" : seconds <= 48 * 3600 ? $"{(seconds + 3599) / 3600} h" : $"{(seconds + 86399) / 86400} days";

    internal void Update(DownloadItem item, string extraNote)
    {
        Item = item;
        string eta = "";
        if (item.Status == "active" && item.DownloadSpeed > 0 && item.TotalLength > item.CompletedLength)
        {
            var sec = TimeSpan.FromSeconds((item.TotalLength - item.CompletedLength) / (double)item.DownloadSpeed);
            eta = sec.TotalHours >= 1 ? $"{(int)sec.TotalHours}h {sec.Minutes}m" : sec.TotalMinutes >= 1 ? $"{sec.Minutes}m {sec.Seconds}s" : $"{Math.Max(1, sec.Seconds)}s";
        }
        string status = item.Status switch
        {
            "active" => "Downloading",
            "waiting" => "Waiting",
            "paused" => "Paused",
            "complete" => "Complete",
            "error" => string.IsNullOrEmpty(item.ErrorMessage) ? "Error" : "Error: " + item.ErrorMessage,
            "removed" => "Removed",
            _ => item.Status
        };
        string note = !string.IsNullOrEmpty(extraNote) ? extraNote : item.ModuleNote;
        if (item is { Status: "waiting", Again: > 0 } && !string.IsNullOrEmpty(note) && !note.Contains("next try", StringComparison.Ordinal)) note += ", tries again in " + Soon(item.Again);
        if (item.Blocked != null) status = item.Blocked.Text;
        else if (!string.IsNullOrEmpty(note))
            status = string.IsNullOrEmpty(status) ? note : $"{status} ({note})";

        Name = DownloadSource.Shown(item.Name);
        SourceText = item.From?.Text ?? "";
        SourceTip = item.From?.Tip;
        Folder = item.Dir;
        SizeText = item.TotalLength > 0 ? MainWindow.Fmt(item.TotalLength) : "—";
        ProgressText = $"{item.Progress:0.#}%";
        DownSpeedText = item.DownloadSpeed > 0 ? MainWindow.Fmt(item.DownloadSpeed) + "/s" : "";
        UpSpeedText = item.IsTorrent && item.UploadSpeed > 0 ? MainWindow.Fmt(item.UploadSpeed) + "/s" : "";
        EtaText = eta;
        StatusText = status;
    }
}

internal sealed partial class PerformancePanel
{
    internal DownloadsClient DownloadsClientInstance = DownloadsClient.Shared;
    Button downloadsCard, downloadsDetailsToggle, downloadsAllow;
    DownloadsAtOnce downloadsAtOnce;
    readonly TextBlock downloadsCardValue = new(), downloadsCardText = new();
    readonly Grid downloadsCardBar = new() { Height = 6, VerticalAlignment = VerticalAlignment.Center };
    readonly Grid downloadsPage = new();
    readonly ListView downloadsList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, SelectionMode = SelectionMode.Extended };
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

        // Toolbar (#236: every command routed through awaited RunDownloadsCommandAsync)
        var bar = new WrapPanel { Margin = new Thickness(0, 4, 0, 6) };
        Button Tool(string text, Func<Task> action)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 4), VerticalAlignment = VerticalAlignment.Center }; // in line with At once
            b.SetResourceReference(StyleProperty, "Tab");
            b.Click += async (_, _) => await RunDownloadsCommandAsync(action);
            bar.Children.Add(b);
            return b;
        }
        Tool("Add", DownloadsAddAsync);
        Tool("Add torrent", DownloadsAddTorrentAsync);
        Tool("Pause", PauseSelectedAsync);
        Tool("Resume", ResumeSelectedAsync);
        Tool("Remove", () => DownloadsRemoveSelectedAsync(deleteFiles: false));
        Tool("Pause all", () => DownloadsSimpleActionAsync(() => DownloadsClientInstance.PauseAllAsync()));
        Tool("Resume all", ResumeAllDownloadsAsync);
        Tool("Clear finished", ClearFinishedDownloadsAsync);
        downloadsDetailsToggle = Tool("Details", () => { ToggleDownloadDetails(); return Task.CompletedTask; });
        var atOnce = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 12, 4) };
        var atOnceText = new TextBlock { Text = "At once", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        atOnceText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.B4BFCE");
        atOnce.Children.Add(atOnceText);
        atOnce.Children.Add(downloadsAtOnce = new(() => Task.Run(DownloadsClientInstance.ReadSettings), KeepDownloadsAtOnceAsync));
        bar.Children.Add(atOnce);
        downloadsAllow = Tool("Allow in Control D", AllowBlockedDownloadAsync);
        downloadsAllow.MaxWidth = 200; downloadsAllow.Visibility = Visibility.Collapsed;
        downloadsPage.Children.Add(bar);

        // Action status line (#236)
        downloadsActionStatus.SetResourceReference(TextBlock.ForegroundProperty, "TransferWarn");
        Grid.SetRow(downloadsActionStatus, 1);
        downloadsPage.Children.Add(downloadsActionStatus);

        // Stopped banner (DL-03)
        var bannerGrid = new DockPanel();
        var startBtn = new Button { Content = "Start", Margin = new Thickness(12, 0, 0, 0) };
        startBtn.SetResourceReference(StyleProperty, "Tab");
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
        view.Columns.Add(new GridViewColumn { Header = "Name", CellTemplate = TextCell("Name"), Width = 260 });
        view.Columns.Add(new GridViewColumn { Header = "Source", CellTemplate = SourceCell(), Width = 140 }); // DL-44
        view.Columns.Add(new GridViewColumn { Header = "Folder", CellTemplate = TextCell("Folder"), Width = 180 });
        view.Columns.Add(new GridViewColumn { Header = "Size", CellTemplate = TextCell("SizeText"), Width = 90 });
        view.Columns.Add(new GridViewColumn { Header = "Progress", CellTemplate = TextCell("ProgressText"), Width = 80 });
        view.Columns.Add(new GridViewColumn { Header = "Download", CellTemplate = ColoredTextCell("DownSpeedText", "Accent"), Width = 100 });
        view.Columns.Add(new GridViewColumn { Header = "Upload", CellTemplate = ColoredTextCell("UpSpeedText", "TransferWarn"), Width = 100 });
        view.Columns.Add(new GridViewColumn { Header = "Time left", CellTemplate = TextCell("EtaText"), Width = 90 });
        view.Columns.Add(new GridViewColumn { Header = "Status", CellTemplate = TextCell("StatusText"), Width = 220 });
        downloadsList.View = view;
        downloadsList.ItemsSource = downloadsRows;
        AutomationProperties.SetName(downloadsList, "Downloads list");
        downloadsList.MouseDoubleClick += DownloadsList_DoubleClick;
        downloadsList.SelectionChanged += (_, _) => { ShowDownloadsAllow(); OnDownloadSelectionChanged(); };
        downloadsList.PreviewKeyDown += DownloadsList_KeyDown;
        downloadsList.ContextMenu = BuildDownloadsContextMenu();
        Grid.SetRow(downloadsList, 3);
        downloadsPage.Children.Add(downloadsList);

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
        MenuItem Item(string header, Func<Task> action, string tip = null)
        {
            var m = new MenuItem { Header = header, ToolTip = tip };
            m.Click += async (_, _) => await RunDownloadsCommandAsync(action);
            menu.Items.Add(m);
            return m;
        }
        var open = Item("Open", () => { OpenSelectedDownload(); return Task.CompletedTask; });
        var show = Item("Show in Pathweft", () => { ShowSelectedDownloadInPathweft(); return Task.CompletedTask; });
        var chooseFiles = Item("Choose files", () => { OpenChooseFilesForSelected(); return Task.CompletedTask; });
        var limit = Item("Limit speed…", LimitSelectedDownloadSpeedAsync);
        menu.Items.Add(new Separator());
        var forceStart = Item("Force start", ForceStartSelectedAsync,
            "Starts now. If all places are taken, the last started download waits meanwhile.");
        var moveTop = Item("Move to top", () => MoveSelectedQueueAsync(0, "POS_SET"));
        var moveUp = Item("Move up\tAlt+Up", () => MoveSelectedQueueAsync(-1, "POS_CUR"));
        var moveDown = Item("Move down\tAlt+Down", () => MoveSelectedQueueAsync(1, "POS_CUR"));
        var moveBottom = Item("Move to bottom", () => MoveSelectedQueueAsync(0, "POS_END"));
        menu.Items.Add(new Separator());
        var pause = Item("Pause", PauseSelectedAsync);
        var resume = Item("Resume", ResumeSelectedAsync);
        var tryAgain = Item("Try again", TryAgainSelectedAsync);
        var allow = Item("Allow in Control D…", AllowBlockedDownloadAsync);
        var copyLink = Item("Copy link", CopySelectedLinkAsync);
        var addAgain = Item("Add again", AddAgainSelectedAsync);
        menu.Items.Add(new Separator());
        Item("Remove", () => DownloadsRemoveSelectedAsync(deleteFiles: false));
        Item("Remove and delete files", () => DownloadsRemoveSelectedAsync(deleteFiles: true));

        menu.Opened += (_, _) =>
        {
            var sel = SelectedDownloadRows();
            bool any = sel.Length > 0;
            bool single = sel.Length == 1;
            var first = single ? sel[0].Item : null;
            open.IsEnabled = single && first.Status == "complete";
            show.IsEnabled = single && first.FirstFile is { Length: > 0 };
            chooseFiles.Visibility = single && !DownloadsClient.IsJob(first.Gid) && (first.IsTorrent || first.Files.Length > 1 || string.Equals(first.ModuleNote, "Choose files", StringComparison.OrdinalIgnoreCase))
                ? Visibility.Visible : Visibility.Collapsed;
            limit.IsEnabled = any && sel.Any(r => !DownloadsClient.IsJob(r.Gid));
            bool anyWaiting = sel.Any(r => r.Item.Status == "waiting" && !r.Item.Returning && !DownloadsClient.IsJob(r.Gid));
            bool bySpeed = DownloadsClientInstance.ReadSettings().ConcurrentBelowKbps > 0;
            forceStart.ToolTip = bySpeed
                ? "Starts now, besides those that run."
                : "Starts now. If all places are taken, the last started download waits meanwhile.";
            forceStart.IsEnabled = any && sel.Any(r => r.Item.Status is "waiting" or "paused" && !r.Item.Returning && !DownloadsClient.IsJob(r.Gid));
            moveTop.IsEnabled = moveUp.IsEnabled = moveDown.IsEnabled = moveBottom.IsEnabled = anyWaiting;
            pause.IsEnabled = any && sel.Any(r => r.Item.Status is "active" or "waiting" && !r.Item.Returning);
            resume.IsEnabled = any && sel.Any(r => r.Item.Status is "paused" or "error" || r.Item.Status == "waiting" && (r.Item.Returning || DownloadsClient.IsJob(r.Gid)));
            tryAgain.Visibility = sel.Any(r => r.Item.Status == "error") ? Visibility.Visible : Visibility.Collapsed;
            allow.Visibility = BlockedDownloadRows().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            copyLink.IsEnabled = single && !DownloadsClient.IsJob(first.Gid);
            addAgain.IsEnabled = single && !DownloadsClient.IsJob(first.Gid);
        };
        return menu;
    }

    void DownloadsList_KeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Alt) return;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Up) { e.Handled = true; _ = RunDownloadsCommandAsync(() => MoveSelectedQueueAsync(-1, "POS_CUR")); }
        else if (key == Key.Down) { e.Handled = true; _ = RunDownloadsCommandAsync(() => MoveSelectedQueueAsync(1, "POS_CUR")); }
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

    async Task RefreshDownloadsCardAsync()
    {
        // #218: views may recover a stale descriptor once (bounded by the client's recovery counter).
        var stat = await DownloadsClientInstance.GetGlobalStatAsync();
        if (stat == null)
        {
            downloadsCardValue.Text = "Stopped";
            downloadsCardText.Text = "Service not running";
            return;
        }
        string sched = await GetScheduleBadgeAsync();
        int total = stat.NumActive + stat.NumWaiting + stat.NumStopped;
        downloadsCardValue.Text = stat.NumActive > 0 ? $"{stat.NumActive} active" : $"{total}";
        var items = total == 0 ? [] : await DownloadsClientInstance.ListAllAsync() ?? [];
        string line = total > 0 && items.Count == 0 ? "Idle" : DownloadsLine(items);
        if (await DownloadsClientInstance.CaptchasForUserAsync() is { } asks)
            ShowDownloadsCardText(string.IsNullOrEmpty(sched) ? line : $"{line} · {sched}", asks.Length > 0, items.Any(i => i.Status == "error"));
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

    internal async Task RefreshDownloadsAsync()
    {
        if (!DownloadsShown) return;
        var result = await DownloadsClientInstance.ListAllPagedAsync();
        if (result == null)
        {
            // #218, #236: show why the list could not be read, with Start on the banner.
            string why = DownloadsClientInstance.LastError;
            downloadsStoppedText.Text = string.IsNullOrEmpty(why) ? "The downloads service stopped." : "The downloads service is not answering: " + why;
            downloadsStoppedBanner.Visibility = Visibility.Visible;
            downloadsCardValue.Text = "Stopped";
            downloadsCardText.Text = "Service not running";
            return;
        }
        downloadsStoppedBanner.Visibility = Visibility.Collapsed;
        if (!result.Complete)
        {
            // DL-43: half a list changes nothing; the rows stay as last read, and the line goes with the next whole answer.
            downloadsWaitingLine = "The downloads service is slow to answer. The list is as last read (" + result.Error + ").";
            ShowDownloadsMessage(downloadsWaitingLine);
            return;
        }
        if (downloadsWaitingLine != null && downloadsActionStatus.Text == downloadsWaitingLine) ShowDownloadsMessage(null);
        downloadsWaitingLine = null;

        Dictionary<string, string> stateNotes = null;
        string schedBadge = null;
        try
        {
            var st = await DownloadsClientInstance.StateAsync();
            stateNotes = st?.Notes;
            if (st?.Schedule is { On: true } s)
                schedBadge = string.IsNullOrEmpty(s.Until) ? "Schedule active" : $"Schedule until {s.Until}";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }

        var items = result.Items;
        var now = DateTimeOffset.UtcNow;
        var byGid = new Dictionary<string, DownloadRow>(downloadsRows.Count, StringComparer.Ordinal);
        foreach (var r in downloadsRows) byGid[r.Gid] = r;

        var incomingGids = new HashSet<string>(items.Count, StringComparer.Ordinal);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            incomingGids.Add(item.Gid);
            string extraNote = DownloadUnpack.NoteFor(item.Gid);
            if (string.IsNullOrEmpty(extraNote) && stateNotes != null && stateNotes.TryGetValue(item.Gid, out string sn))
                extraNote = sn;
            if (!byGid.TryGetValue(item.Gid, out var row))
            {
                row = new DownloadRow { Gid = item.Gid };
                row.Update(item, extraNote);
                downloadsRows.Insert(Math.Min(i, downloadsRows.Count), row);
                byGid[item.Gid] = row;
            }
            else
            {
                row.Update(item, extraNote);
                int cur = downloadsRows.IndexOf(row);
                if (cur >= 0 && cur != i && i < downloadsRows.Count)
                    downloadsRows.Move(cur, i);
            }
            RecordSpeedSample(item.Gid, now, item.DownloadSpeed);
        }
        for (int i = downloadsRows.Count - 1; i >= 0; i--)
        {
            if (!incomingGids.Contains(downloadsRows[i].Gid))
            {
                downloadSpeedHistory.Remove(downloadsRows[i].Gid);
                downloadsRows.RemoveAt(i);
            }
        }

        ShowDownloadsAllow();
        int active = items.Count(i => i.Status == "active");
        downloadsCardValue.Text = active > 0 ? $"{active} active" : $"{items.Count}";
        string line = DownloadsLine(items);
        ShowDownloadsCardText(string.IsNullOrEmpty(schedBadge) ? line : $"{line} · {schedBadge}", items.Any(i => i.ModuleNote == DownloadsClient.CaptchaNote), items.Any(i => i.Status == "error"));
        await RefreshCaptchasAsync(items);

        await RefreshDownloadDetailsAsync();
    }

    static string FmtSpeed(long bytesPerSec) => MainWindow.Fmt(bytesPerSec) + "/s";

    // DL-10, DL-26: shared Add dialog.
    async Task DownloadsAddAsync()
    {
        string defaultDir = DownloadsClientInstance.ReadSettings().Dir;
        var req = DownloadAddDialog.Ask(Window.GetWindow(this), defaultDir, DownloadsClientInstance);
        if (req == null) return;
        if (string.Equals(req.Folder, defaultDir, StringComparison.OrdinalIgnoreCase)) req = req with { Folder = null };
        var result = await req.AddAsync(DownloadsClientInstance);
        if (result.Errors.Count > 0) ShowDownloadsMessage(result.Detail(named: true));
        await RefreshDownloadsAsync();
    }

    async Task DownloadsAddTorrentAsync()
    {
        var dlg = new OpenFileDialog { Title = "Add torrent or metalink", Filter = "Torrent & Metalink (*.torrent;*.metalink;*.meta4)|*.torrent;*.metalink;*.meta4|All files (*.*)|*.*" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true || string.IsNullOrEmpty(dlg.FileName)) return;
        var result = await DownloadAdds.AddFileAsync(DownloadsClientInstance, dlg.FileName, null);
        if (result.Errors.Count > 0) ShowDownloadsMessage(result.Detail(named: false));
        await RefreshDownloadsAsync();
    }

    Task PauseSelectedAsync() => DownloadsActionSelectedAsync(i => i.Status is "active" or "waiting" && !i.Returning, "Only a download that is running or waiting can be paused.",
        async i => { if (await DownloadsClientInstance.PauseAsync(i.Gid) == null) throw new IOException(DownloadsClientInstance.LastError ?? "The downloads service did not answer."); });

    // DL-34, DL-46: a failed one starts again too. A waiting row of ours (job or returning engine error) asks at once.
    Task ResumeSelectedAsync() => DownloadsActionSelectedAsync(i => i.Status is "paused" or "error" || i.Status == "waiting" && (i.Returning || DownloadsClient.IsJob(i.Gid)),
        "Only a paused or failed download can be resumed.", i => DownloadsClientInstance.ResumeAsync(i.Gid));

    /// Each selected row by itself: one that is refused is named, and the others still go on.
    async Task DownloadsActionSelectedAsync(Func<DownloadItem, bool> fits, string noneFits, Func<DownloadItem, Task> action)
    {
        var selected = SelectedDownloadRows();
        if (selected.Length == 0) return;
        var rows = selected.Where(r => fits(r.Item)).ToArray();
        if (rows.Length == 0) { ShowDownloadsMessage(noneFits); return; }
        var errors = new List<string>();
        foreach (var row in rows)
        {
            try { await action(row.Item); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add(rows.Length == 1 ? ex.Message : $"{row.Item.Name}: {ex.Message}"); }
        }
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
        var list = await DownloadsClientInstance.ListAllPagedAsync();
        if (list == null || !list.Complete)
        {
            string why = list?.Error ?? DownloadsClientInstance.LastError;
            ShowDownloadsMessage(string.IsNullOrEmpty(why) ? "Could not read the downloads list; nothing was cleared." : $"Could not read the downloads list ({why}); nothing was cleared.");
            return;
        }
        var errors = new List<string>();
        foreach (var item in list.Items)
        {
            if (DownloadsClient.IsJob(item.Gid) || item.Returning || item.Status is not ("complete" or "removed" or "error")) continue;
            try
            {
                if (await DownloadsClientInstance.RemoveResultAsync(item.Gid) == null)
                    errors.Add(DownloadsClientInstance.LastError ?? "The downloads service did not answer.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("No such", StringComparison.OrdinalIgnoreCase))
            { } // already gone
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                errors.Add($"{item.Name}: {ex.Message}");
            }
        }
        if (errors.Count > 0) ShowDownloadsMessage(string.Join("\n", errors));
        await RefreshDownloadsAsync();
    }

    async Task DownloadsSimpleActionAsync(Func<Task<System.Text.Json.JsonElement?>> action)
    {
        var r = await action();
        if (r == null) ShowDownloadsMessage(DownloadsClientInstance.LastError ?? "The downloads service did not answer.");
        await RefreshDownloadsAsync();
    }

    internal async Task DownloadsRemoveSelectedAsync(bool deleteFiles, bool skipConfirm = false)
    {
        var sel = SelectedDownloadRows();
        if (sel.Length == 0) return;
        if (!skipConfirm && (deleteFiles || sel.Any(r => r.Item.Status is "active" or "waiting" or "paused")))
        {
            string target = sel.Length == 1 ? $"\"{sel[0].Item.Name}\"" : $"{sel.Length} downloads";
            string q = deleteFiles ? $"Remove {target} and delete files?" : $"Remove {target}?";
            string d = deleteFiles ? "The downloaded files and their control files will be deleted." : "Active downloads will be stopped and removed from the list.";
            if (PromptDialog.Choose(Window.GetWindow(this), q, d, "Remove", "Cancel") != 0) return;
        }
        var errors = new List<string>();
        foreach (var row in sel)
        {
            var res = await DownloadsClientInstance.RemoveAndDeleteAsync(row.Gid, deleteFiles);
            if (!string.IsNullOrEmpty(res.Error)) errors.Add(res.Error);
        }
        if (errors.Count > 0) ShowDownloadsMessage(string.Join(" ", errors));
        await RefreshDownloadsAsync();
    }

    async Task LimitSelectedDownloadSpeedAsync()
    {
        var sel = SelectedDownloadRows().Where(r => !DownloadsClient.IsJob(r.Gid)).ToArray();
        if (sel.Length == 0) { ShowDownloadsMessage("Its speed can be limited once it has started."); return; }
        string val = PromptDialog.Ask(Window.GetWindow(this), "Limit download speed", "Maximum download speed in KB/s (0 = no limit):", "0", "Set", selectAll: true);
        if (val == null || !int.TryParse(val.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int kbps) || kbps < 0) return;
        string opt = kbps == 0 ? "0" : $"{kbps}K";
        foreach (var row in sel)
        {
            var r = await DownloadsClientInstance.ChangeOptionAsync(row.Gid, new Dictionary<string, string> { ["max-download-limit"] = opt });
            if (r == null) ShowDownloadsMessage(DownloadsClientInstance.LastError ?? "Could not set speed limit.");
        }
        await RefreshDownloadsAsync();
    }

    // DL-25: move waiting downloads in the queue.
    internal async Task MoveSelectedQueueAsync(int pos, string how)
    {
        var waiting = SelectedDownloadRows().Where(r => r.Item.Status == "waiting" && !r.Item.Returning && !DownloadsClient.IsJob(r.Gid)).ToArray();
        if (waiting.Length == 0) return;
        // Moving down or to bottom: process in reverse order so relative order is preserved.
        if (how == "POS_END" || (how == "POS_CUR" && pos > 0)) Array.Reverse(waiting);
        foreach (var row in waiting)
            await DownloadsClientInstance.ChangePositionAsync(row.Gid, pos, how);
        await RefreshDownloadsAsync();
    }

    // DL-25, DL-48: Force start puts the download at the front of the queue; by number, if all places are taken, pauses and immediately resumes the last started active download so it waits at position 1; by speed, asks the service for one more start without pausing another.
    internal async Task ForceStartSelectedAsync()
    {
        var targets = SelectedDownloadRows().Where(r => r.Item.Status is "waiting" or "paused" && !r.Item.Returning && !DownloadsClient.IsJob(r.Gid)).ToArray();
        if (targets.Length == 0) return;
        var active = downloadsRows.Where(r => r.Item.Status == "active" && !DownloadsClient.IsJob(r.Gid)).ToList();
        var errors = new List<string>();
        int? places = null;
        // One that cannot be started does not keep the others from it.
        foreach (var row in targets)
        {
            try
            {
                // The service knows which of the two is in force; it may change between two of them.
                if (await DownloadsClientInstance.ForceStartAsync(row.Gid)) continue;
                places ??= await PlacesByNumberAsync();
                if (places is not int most)
                {
                    errors.Add(DownloadsClientInstance.LastError ?? "Could not read how many downloads may run at once; nothing was changed.");
                    break;
                }
                await ForceStartByNumberAsync(row, active, most, errors);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add($"{row.Item.Name}: {ex.Message}"); }
        }
        if (errors.Count > 0) ShowDownloadsMessage(string.Join("\n", errors));
        DownloadProgressWatcher.NotifyChanged();
        await RefreshDownloadsAsync();
    }

    async Task<int?> PlacesByNumberAsync() =>
        await DownloadsClientInstance.GetGlobalOptionAsync() is { ValueKind: JsonValueKind.Object } o
            && o.TryGetProperty("max-concurrent-downloads", out var n) && int.TryParse(n.GetString(), out int places)
            ? places == 0 ? int.MaxValue : places : null;

    async Task ForceStartByNumberAsync(DownloadRow row, List<DownloadRow> active, int places, List<string> errors)
    {
        var client = DownloadsClientInstance;
        // As it is now: the service may have let go of it already.
        if (row.Item.Status == "paused" && (await client.TellStatusAsync(row.Gid))?.Status == "paused" && await client.UnpauseAsync(row.Gid) == null)
            throw new InvalidOperationException(client.LastError ?? "The downloads service did not answer.");
        string refused = null;
        try { if (await client.ChangePositionAsync(row.Gid, 0, "POS_SET") == null) refused = client.LastError ?? "The downloads service did not answer."; }
        catch (InvalidOperationException ex) { refused = ex.Message; }
        // One that was still stopping runs on at once and has no place in the queue (#479).
        if (refused != null && (await client.TellStatusAsync(row.Gid))?.Status == "active") return;
        // By speed since then: it has its start, and no other is paused for it (#478).
        if (await client.ForceStartAsync(row.Gid)) return;
        if (refused != null) throw new InvalidOperationException(refused);
        if (active.Count < places || active.Count == 0) return;
        var last = active[^1];
        active.RemoveAt(active.Count - 1);
        bool pauseSent = true; // also when the answer is lost
        try
        {
            pauseSent = await client.PauseAsync(last.Gid) != null;
            // Only a paused one can go back to the queue; it then waits behind the one started here.
            if (pauseSent) await client.WaitPausedAsync(last.Gid);
        }
        finally
        {
            if (pauseSent) await GoesOnAfterOwnPauseAsync(last, await client.ResumeAfterOwnPauseAsync(last.Gid), errors);
            // The rule may have changed during the pause: then the chosen one needs a start of its own too.
            try { await client.ForceStartAsync(row.Gid); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add($"{row.Item.Name}: {ex.Message}"); }
        }
    }

    // By speed nothing that ran may stay behind: when the rule changed meanwhile it gets its start back (#478).
    async Task GoesOnAfterOwnPauseAsync(DownloadRow row, bool resumed, List<string> errors)
    {
        if (!resumed)
        {
            // Not known to be resumed: it may wait all the same when only the answer was lost.
            DownloadItem now = null;
            try { now = await DownloadsClientInstance.EngineStatusAsync(row.Gid); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
            if (now is { Status: "active", Stopping: false } or { Status: "complete" or "error" or "removed" }) return;
            if (now?.Status != "waiting")
            {
                errors.Add($"{row.Item.Name}: It was paused to make room and may still be paused; press Resume.");
                return;
            }
        }
        bool started = false;
        try { started = await DownloadsClientInstance.ForceStartAsync(row.Gid); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { errors.Add($"{row.Item.Name}: {ex.Message}"); }
        if (!started) await DownloadsClientInstance.TryMoveAsync(row.Gid, 1);
    }

    // DL-26: Try again keeps all of the download's own options.
    Task TryAgainSelectedAsync() => DownloadsActionSelectedAsync(i => i.Status == "error", "Only a failed download can be tried again.", i => DownloadsClientInstance.ResumeAsync(i.Gid));

    // DL-26: Copy link using ClipboardText.
    async Task CopySelectedLinkAsync()
    {
        if (downloadsList.SelectedItem is not DownloadRow row || DownloadsClient.IsJob(row.Gid)) return;
        var detail = await DownloadsClientInstance.GetStatusDetailAsync(row.Gid);
        string link = LinkForDownload(detail);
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
        if (downloadsList.SelectedItem is not DownloadRow row || DownloadsClient.IsJob(row.Gid)) return;
        var detail = await DownloadsClientInstance.GetStatusDetailAsync(row.Gid);
        string link = LinkForDownload(detail);
        if (string.IsNullOrEmpty(link)) { ShowDownloadsMessage("No link is available for this download."); return; }
        string defaultDir = DownloadsClientInstance.ReadSettings().Dir;
        string folder = string.IsNullOrEmpty(row.Item.Dir) ? defaultDir : row.Item.Dir;
        var req = DownloadAddDialog.Ask(Window.GetWindow(this), folder, DownloadsClientInstance, initialText: link);
        if (req == null) return;
        if (string.Equals(req.Folder, defaultDir, StringComparison.OrdinalIgnoreCase)) req = req with { Folder = null };
        var result = await req.AddAsync(DownloadsClientInstance);
        if (result.Errors.Count > 0) ShowDownloadsMessage(result.Detail(named: true));
        await RefreshDownloadsAsync();
    }

    static string LinkForDownload(DownloadStatusDetail detail)
    {
        if (detail == null) return null;
        if (detail.IsTorrent && !string.IsNullOrEmpty(detail.InfoHash))
        {
            var sb = new System.Text.StringBuilder("magnet:?xt=urn:btih:").Append(detail.InfoHash);
            if (!string.IsNullOrEmpty(detail.Name)) sb.Append("&dn=").Append(Uri.EscapeDataString(detail.Name));
            if (detail.AnnounceUrls != null)
                foreach (string tr in detail.AnnounceUrls)
                    sb.Append("&tr=").Append(Uri.EscapeDataString(tr));
            return sb.ToString();
        }
        if (!string.IsNullOrEmpty(detail.FirstUri)) return detail.FirstUri;
        return null;
    }

    // #235: open only when the left mouse button double-clicked an actual completed ListViewItem row.
    void DownloadsList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var hit = e.OriginalSource as DependencyObject;
        while (hit != null && hit is not ListViewItem) hit = VisualTreeHelper.GetParent(hit);
        if (hit is not ListViewItem { DataContext: DownloadRow row }) return;
        if (row.Item.Status == "complete") OpenDownloadItem(row.Item);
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
    internal DownloadsAtOnce AtOnceForVerification => downloadsAtOnce;
    internal FrameworkElement DownloadsPageForVerification => downloadsPage;
    internal string DownloadsMessageForVerification => downloadsActionStatus.Text;
    internal bool AllowShownForVerification => downloadsAllow.Visibility == Visibility.Visible;
    internal bool DownloadsTimerEnabledForVerification => downloadsTimer.IsEnabled;
    internal bool DownloadsStoppedShownForVerification => downloadsStoppedBanner.Visibility == Visibility.Visible;
    internal Task ClearFinishedForVerificationAsync() => ClearFinishedDownloadsAsync();
    internal Task PauseSelectedForVerificationAsync() => PauseSelectedAsync();
    internal Task ResumeSelectedForVerificationAsync() => ResumeSelectedAsync();
#endif
}
