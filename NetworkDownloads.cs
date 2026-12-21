using System.Diagnostics;
using System.Globalization;
using System.IO;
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

// DL-05, DL-06 (#225, #231, #233, #234, #235, #236): one row in the Network > Downloads list.
public sealed class DownloadRow
{
    public string Gid { get; init; }
    public string Name { get; init; }
    public string Folder { get; init; }
    public string SizeText { get; init; }
    public string ProgressText { get; init; }
    public string DownSpeedText { get; init; }
    public string UpSpeedText { get; init; }
    public string EtaText { get; init; }
    public string StatusText { get; init; }
    internal DownloadItem Item { get; init; }
}

internal sealed partial class PerformancePanel
{
    internal DownloadsClient DownloadsClientInstance = DownloadsClient.Shared;
    Button downloadsCard;
    readonly TextBlock downloadsCardValue = new(), downloadsCardText = new();
    readonly Grid downloadsCardBar = new() { Height = 6, VerticalAlignment = VerticalAlignment.Center };
    readonly Grid downloadsPage = new();
    readonly ListView downloadsList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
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
        downloadsPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Toolbar (#236: every command routed through awaited RunDownloadsCommandAsync)
        var bar = new WrapPanel { Margin = new Thickness(0, 4, 0, 6) };
        Button Tool(string text, Func<Task> action)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 4) };
            b.SetResourceReference(StyleProperty, "Tab");
            b.Click += async (_, _) => await RunDownloadsCommandAsync(action);
            bar.Children.Add(b);
            return b;
        }
        Tool("Add", DownloadsAddAsync);
        Tool("Add torrent", DownloadsAddTorrentAsync);
        Tool("Pause", () => DownloadsActionSelectedAsync(i => DownloadsClientInstance.PauseAsync(i.Gid)));
        Tool("Resume", () => DownloadsActionSelectedAsync(async i => { var r = await DownloadsClientInstance.UnpauseAsync(i.Gid); if (r != null) DownloadProgressWatcher.NotifyChanged(); return r; }));
        Tool("Remove", () => DownloadsRemoveSelectedAsync(deleteFiles: false));
        Tool("Pause all", () => DownloadsSimpleActionAsync(() => DownloadsClientInstance.PauseAllAsync()));
        Tool("Resume all", () => DownloadsSimpleActionAsync(async () => { var r = await DownloadsClientInstance.UnpauseAllAsync(); if (r != null) DownloadProgressWatcher.NotifyChanged(); return r; }));
        Tool("Clear finished", () => DownloadsSimpleActionAsync(() => DownloadsClientInstance.PurgeResultsAsync()));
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

        // GridView ListView (DL-05)
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Name", CellTemplate = TextCell("Name"), Width = 260 });
        view.Columns.Add(new GridViewColumn { Header = "Folder", CellTemplate = TextCell("Folder"), Width = 180 });
        view.Columns.Add(new GridViewColumn { Header = "Size", CellTemplate = TextCell("SizeText"), Width = 90 });
        view.Columns.Add(new GridViewColumn { Header = "Progress", CellTemplate = TextCell("ProgressText"), Width = 80 });
        view.Columns.Add(new GridViewColumn { Header = "Download", CellTemplate = ColoredTextCell("DownSpeedText", "Accent"), Width = 100 });
        view.Columns.Add(new GridViewColumn { Header = "Upload", CellTemplate = ColoredTextCell("UpSpeedText", "TransferWarn"), Width = 100 });
        view.Columns.Add(new GridViewColumn { Header = "Time left", CellTemplate = TextCell("EtaText"), Width = 90 });
        view.Columns.Add(new GridViewColumn { Header = "Status", CellTemplate = TextCell("StatusText"), Width = 220 });
        downloadsList.View = view;
        AutomationProperties.SetName(downloadsList, "Downloads list");
        downloadsList.MouseDoubleClick += DownloadsList_DoubleClick;
        downloadsList.ContextMenu = BuildDownloadsContextMenu();
        Grid.SetRow(downloadsList, 3);
        downloadsPage.Children.Add(downloadsList);
    }

    static DataTemplate ColoredTextCell(string property, string brushKey)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(property));
        text.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        return new DataTemplate { VisualTree = text };
    }

    ContextMenu BuildDownloadsContextMenu()
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, Func<Task> action)
        {
            var m = new MenuItem { Header = header };
            m.Click += async (_, _) => await RunDownloadsCommandAsync(action);
            menu.Items.Add(m);
            return m;
        }
        Item("Open", () => { OpenSelectedDownload(); return Task.CompletedTask; });
        Item("Show in Pathweft", () => { ShowSelectedDownloadInPathweft(); return Task.CompletedTask; });
        Item("Limit speed…", LimitSelectedDownloadSpeedAsync);
        menu.Items.Add(new Separator());
        Item("Pause", () => DownloadsActionSelectedAsync(i => DownloadsClientInstance.PauseAsync(i.Gid)));
        Item("Resume", () => DownloadsActionSelectedAsync(i => DownloadsClientInstance.UnpauseAsync(i.Gid)));
        Item("Remove", () => DownloadsRemoveSelectedAsync(deleteFiles: false));
        Item("Remove and delete files", () => DownloadsRemoveSelectedAsync(deleteFiles: true));
        return menu;
    }

    void ShowDownloadsMessage(string message)
    {
        downloadsActionStatus.Text = message ?? "";
        downloadsActionStatus.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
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
        int total = stat.NumActive + stat.NumWaiting + stat.NumStopped;
        downloadsCardValue.Text = stat.NumActive > 0 ? $"{stat.NumActive} active" : $"{total}";
        downloadsCardText.Text = stat.DownloadSpeed > 0 ? FmtSpeed(stat.DownloadSpeed) : (total == 0 ? "No downloads" : "Idle");
    }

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
        if (!result.Complete) ShowDownloadsMessage("List incomplete: " + result.Error);
        var items = result.Items;
        string selectedGid = (downloadsList.SelectedItem as DownloadRow)?.Gid;
        var rows = items.Select(ToDownloadRow).ToArray();
        downloadsList.ItemsSource = rows;
        if (selectedGid != null)
            downloadsList.SelectedItem = rows.FirstOrDefault(r => r.Gid == selectedGid);

        int active = items.Count(i => i.Status == "active");
        long totalDown = items.Sum(i => i.DownloadSpeed);
        downloadsCardValue.Text = active > 0 ? $"{active} active" : $"{items.Count}";
        downloadsCardText.Text = totalDown > 0 ? FmtSpeed(totalDown) : (items.Count == 0 ? "No downloads" : "Idle");
    }

    static DownloadRow ToDownloadRow(DownloadItem item)
    {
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
        if (!string.IsNullOrEmpty(item.ModuleNote))
            status = string.IsNullOrEmpty(status) ? item.ModuleNote : $"{status} ({item.ModuleNote})";
        return new DownloadRow
        {
            Gid = item.Gid,
            Name = item.Name,
            Folder = item.Dir,
            SizeText = item.TotalLength > 0 ? MainWindow.Fmt(item.TotalLength) : "—",
            ProgressText = $"{item.Progress:0.#}%",
            DownSpeedText = item.DownloadSpeed > 0 ? FmtSpeed(item.DownloadSpeed) : "",
            UpSpeedText = item.IsTorrent && item.UploadSpeed > 0 ? FmtSpeed(item.UploadSpeed) : "",
            EtaText = eta,
            StatusText = status,
            Item = item
        };
    }

    static string FmtSpeed(long bytesPerSec) => MainWindow.Fmt(bytesPerSec) + "/s";

    // DL-10: shared Add dialog (links/magnets one per line, optional .torrent/.metalink, and folder).
    async Task DownloadsAddAsync()
    {
        string defaultDir = DownloadsClientInstance.ReadSettings().Dir;
        var req = DownloadAddDialog.Ask(Window.GetWindow(this), defaultDir);
        if (req == null) return;
        if (!await DownloadsClientInstance.IsAliveAsync()) await DownloadsClientInstance.StartAsync();
        bool customDir = !string.IsNullOrWhiteSpace(req.Folder)
            && !string.Equals(req.Folder, defaultDir, StringComparison.OrdinalIgnoreCase);
        var opts = customDir ? new Dictionary<string, string> { ["dir"] = req.Folder } : null;
        var errors = new List<string>();
        int added = 0;
        foreach (string line in req.Urls)
        {
            try
            {
                string gid = await DownloadsClientInstance.AddUriAsync(line, opts);
                if (!string.IsNullOrEmpty(gid)) added++;
                else errors.Add(DownloadsClientInstance.LastError ?? "failed");
            }
            catch (Exception ex) when (ex is DownloadUncertainOutcomeException or InvalidOperationException or IOException)
            { errors.Add(ex.Message); }
        }
        if (!string.IsNullOrWhiteSpace(req.TorrentPath))
        {
            try
            {
                string gid = await DownloadsClientInstance.AddTorrentFileAsync(req.TorrentPath, opts);
                if (!string.IsNullOrEmpty(gid)) added++;
                else errors.Add(DownloadsClientInstance.LastError ?? "failed");
            }
            catch (Exception ex) when (ex is DownloadUncertainOutcomeException or InvalidOperationException or IOException)
            { errors.Add(ex.Message); }
        }
        if (added > 0) DownloadProgressWatcher.NotifyChanged();
        if (errors.Count > 0) ShowDownloadsMessage(string.Join("; ", errors));
        await RefreshDownloadsAsync();
    }

    async Task DownloadsAddTorrentAsync()
    {
        var dlg = new OpenFileDialog { Title = "Add torrent or metalink", Filter = "Torrent & Metalink (*.torrent;*.metalink;*.meta4)|*.torrent;*.metalink;*.meta4|All files (*.*)|*.*" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true || string.IsNullOrEmpty(dlg.FileName)) return;
        string gid = await DownloadsClientInstance.AddTorrentFileAsync(dlg.FileName);
        if (!string.IsNullOrEmpty(gid)) DownloadProgressWatcher.NotifyChanged();
        else ShowDownloadsMessage(DownloadsClientInstance.LastError ?? "Could not add torrent.");
        await RefreshDownloadsAsync();
    }

    async Task DownloadsActionSelectedAsync(Func<DownloadItem, Task<System.Text.Json.JsonElement?>> action)
    {
        if (downloadsList.SelectedItem is not DownloadRow row) return;
        var r = await action(row.Item);
        if (r == null) ShowDownloadsMessage(DownloadsClientInstance.LastError ?? "The downloads service did not answer.");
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
        if (downloadsList.SelectedItem is not DownloadRow row) return;
        var item = row.Item;
        if (!skipConfirm && (deleteFiles || item.Status is "active" or "waiting" or "paused"))
        {
            string q = deleteFiles ? $"Remove \"{item.Name}\" and delete its files?" : $"Remove active download \"{item.Name}\"?";
            string d = deleteFiles ? "The downloaded file and its control file will be deleted." : "The download will be stopped and removed from the list.";
            if (PromptDialog.Choose(Window.GetWindow(this), q, d, "Remove", "Cancel") != 0) return;
        }
        var res = await DownloadsClientInstance.RemoveAndDeleteAsync(item.Gid, deleteFiles);
        if (!string.IsNullOrEmpty(res.Error)) ShowDownloadsMessage(res.Error);
        await RefreshDownloadsAsync();
    }

    async Task LimitSelectedDownloadSpeedAsync()
    {
        if (downloadsList.SelectedItem is not DownloadRow row) return;
        string val = PromptDialog.Ask(Window.GetWindow(this), "Limit download speed", "Maximum download speed in KB/s (0 = no limit):", "0", "Set", selectAll: true);
        if (val == null || !int.TryParse(val.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int kbps) || kbps < 0) return;
        var r = await DownloadsClientInstance.ChangeOptionAsync(row.Gid, new Dictionary<string, string> { ["max-download-limit"] = kbps == 0 ? "0" : $"{kbps}K" });
        if (r == null) ShowDownloadsMessage(DownloadsClientInstance.LastError ?? "Could not set speed limit.");
        await RefreshDownloadsAsync();
    }

    // #235: open only when the left mouse button double-clicked an actual completed ListViewItem row.
    void DownloadsList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var hit = e.OriginalSource as DependencyObject;
        while (hit != null && hit is not ListViewItem) hit = VisualTreeHelper.GetParent(hit);
        if (hit is ListViewItem { DataContext: DownloadRow row } && row.Item.Status == "complete")
            OpenDownloadItem(row.Item);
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
    internal Button DownloadsCardForVerification => downloadsCard;
    internal ListView DownloadsListForVerification => downloadsList;
    internal bool DownloadsTimerEnabledForVerification => downloadsTimer.IsEnabled;
    internal bool DownloadsStoppedShownForVerification => downloadsStoppedBanner.Visibility == Visibility.Visible;
#endif
}
