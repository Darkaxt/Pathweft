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

// DL-05, DL-06: one row in the Network > Downloads list.
public sealed class DownloadRow
{
    public string Gid { get; init; }
    public string Name { get; init; }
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
    readonly NetworkWidgetBar downloadsCardBar = new();
    readonly Grid downloadsPage = new();
    readonly ListView downloadsList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly Border downloadsStoppedBanner = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(6) };
    readonly TextBlock downloadsStoppedText = new() { Text = "The downloads service stopped.", VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer downloadsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    bool downloadsBuilt;
    Task downloadsRefreshTask = Task.CompletedTask;

    bool DownloadsShown => DownloadsClientInstance.Enabled;

    void BuildDownloadsView()
    {
        if (downloadsBuilt) return;
        downloadsBuilt = true;
        downloadsTimer.Tick += (_, _) =>
        {
            if (selected == Network && networkTab == 4 && Showing && downloadsRefreshTask.IsCompleted)
                downloadsRefreshTask = RefreshDownloadsAsync();
            else if (selected != Network || networkTab != 4 || !Showing)
                downloadsTimer.Stop();
        };

        downloadsPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        downloadsPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        downloadsPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Toolbar
        var bar = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
        Button Tool(string text, RoutedEventHandler click)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 4) };
            b.SetResourceReference(StyleProperty, "Tab");
            b.Click += click;
            bar.Children.Add(b);
            return b;
        }
        Tool("Add", DownloadsAdd_Click);
        Tool("Add torrent", DownloadsAddTorrent_Click);
        Tool("Pause", (_, _) => _ = DownloadsActionSelectedAsync(i => DownloadsClientInstance.PauseAsync(i.Gid)));
        Tool("Resume", (_, _) => _ = DownloadsActionSelectedAsync(i => DownloadsClientInstance.UnpauseAsync(i.Gid)));
        Tool("Remove", (_, _) => _ = DownloadsRemoveSelectedAsync(deleteFiles: false));
        Tool("Pause all", (_, _) => _ = DownloadsSimpleActionAsync(() => DownloadsClientInstance.PauseAllAsync()));
        Tool("Resume all", (_, _) => _ = DownloadsSimpleActionAsync(() => DownloadsClientInstance.UnpauseAllAsync()));
        Tool("Clear finished", (_, _) => _ = DownloadsSimpleActionAsync(() => DownloadsClientInstance.PurgeResultsAsync()));
        downloadsPage.Children.Add(bar);

        // Stopped banner (DL-03)
        var bannerGrid = new DockPanel();
        var startBtn = new Button { Content = "Start", Margin = new Thickness(12, 0, 0, 0) };
        startBtn.SetResourceReference(StyleProperty, "Tab");
        startBtn.Click += async (_, _) => { await DownloadsClientInstance.StartAsync(); await RefreshDownloadsAsync(); };
        DockPanel.SetDock(startBtn, Dock.Right);
        bannerGrid.Children.Add(startBtn);
        bannerGrid.Children.Add(downloadsStoppedText);
        downloadsStoppedBanner.SetResourceReference(Border.BackgroundProperty, "SurfaceCard");
        downloadsStoppedBanner.Child = bannerGrid;
        Grid.SetRow(downloadsStoppedBanner, 1);
        downloadsPage.Children.Add(downloadsStoppedBanner);

        // GridView ListView (DL-05)
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Name", CellTemplate = TextCell("Name"), Width = 260 });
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
        Grid.SetRow(downloadsList, 2);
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
        MenuItem Item(string header, RoutedEventHandler click)
        {
            var m = new MenuItem { Header = header };
            m.Click += click;
            menu.Items.Add(m);
            return m;
        }
        Item("Open", (_, _) => OpenSelectedDownload());
        Item("Show in Pathweft", (_, _) => ShowSelectedDownloadInPathweft());
        Item("Limit speed…", (_, _) => _ = LimitSelectedDownloadSpeedAsync());
        menu.Items.Add(new Separator());
        Item("Pause", (_, _) => _ = DownloadsActionSelectedAsync(i => DownloadsClientInstance.PauseAsync(i.Gid)));
        Item("Resume", (_, _) => _ = DownloadsActionSelectedAsync(i => DownloadsClientInstance.UnpauseAsync(i.Gid)));
        Item("Remove", (_, _) => _ = DownloadsRemoveSelectedAsync(deleteFiles: false));
        Item("Remove and delete files", (_, _) => _ = DownloadsRemoveSelectedAsync(deleteFiles: true));
        return menu;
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

    void UpdateDownloadsTimer()
    {
        if (selected == Network && networkTab == 4 && Showing && DownloadsShown)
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

    internal async Task RefreshDownloadsAsync()
    {
        if (!DownloadsShown) return;
        var items = await DownloadsClientInstance.ListAllAsync(allowRestart: false);
        if (items == null)
        {
            downloadsStoppedBanner.Visibility = Visibility.Visible;
            downloadsCardValue.Text = "Stopped";
            downloadsCardText.Text = "Service not running";
            return;
        }
        downloadsStoppedBanner.Visibility = Visibility.Collapsed;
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

    async void DownloadsAdd_Click(object sender, RoutedEventArgs e)
    {
        string input = PromptDialog.Ask(Window.GetWindow(this), "Add downloads", "URLs or magnet links (one per line):", "", "Add");
        if (string.IsNullOrWhiteSpace(input)) return;
        foreach (string line in input.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            await DownloadsClientInstance.AddUriAsync(line);
        await RefreshDownloadsAsync();
    }

    async void DownloadsAddTorrent_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Add torrent or metalink", Filter = "Torrent & Metalink (*.torrent;*.metalink;*.meta4)|*.torrent;*.metalink;*.meta4|All files (*.*)|*.*" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true || string.IsNullOrEmpty(dlg.FileName)) return;
        await DownloadsClientInstance.AddTorrentFileAsync(dlg.FileName);
        await RefreshDownloadsAsync();
    }

    async Task DownloadsActionSelectedAsync(Func<DownloadItem, Task> action)
    {
        if (downloadsList.SelectedItem is not DownloadRow row) return;
        await action(row.Item);
        await RefreshDownloadsAsync();
    }

    async Task DownloadsSimpleActionAsync(Func<Task> action)
    {
        await action();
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
        if (item.Status is "active" or "waiting" or "paused")
            await DownloadsClientInstance.RemoveAsync(item.Gid);
        await DownloadsClientInstance.RemoveResultAsync(item.Gid);
        if (deleteFiles)
        {
            foreach (string file in item.Files)
            {
                try { if (File.Exists(file)) File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                string ctrl = file + ".aria2";
                try { if (File.Exists(ctrl)) File.Delete(ctrl); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        await RefreshDownloadsAsync();
    }

    async Task LimitSelectedDownloadSpeedAsync()
    {
        if (downloadsList.SelectedItem is not DownloadRow row) return;
        string val = PromptDialog.Ask(Window.GetWindow(this), "Limit download speed", "Maximum download speed in KB/s (0 = no limit):", "0", "Set", selectAll: true);
        if (val == null || !int.TryParse(val.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int kbps) || kbps < 0) return;
        await DownloadsClientInstance.ChangeOptionAsync(row.Gid, new Dictionary<string, string> { ["max-download-limit"] = kbps == 0 ? "0" : $"{kbps}K" });
        await RefreshDownloadsAsync();
    }

    void DownloadsList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (downloadsList.SelectedItem is DownloadRow row && row.Item.Status == "complete")
            OpenSelectedDownload();
    }

    internal static string ResolveOpenDownloadPath(DownloadItem item)
    {
        if (item == null || item.Status != "complete") return null;
        return item.FirstFile is { Length: > 0 } file && File.Exists(file) ? file : null;
    }

    void OpenSelectedDownload()
    {
        if (downloadsList.SelectedItem is not DownloadRow row) return;
        string file = ResolveOpenDownloadPath(row.Item);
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
