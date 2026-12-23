using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace FileExplorer;

// DL-23: thin bar drawn from aria2's hex piece bitfield in one Accent brush.
internal sealed class DownloadPiecesBar : FrameworkElement
{
    string bitfield = "";
    int numPieces;

    internal void Set(string hex, int pieces)
    {
        if (string.Equals(bitfield, hex, StringComparison.Ordinal) && numPieces == pieces) return;
        bitfield = hex ?? "";
        numPieces = pieces;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var track = TryFindResource("Palette.12FFFFFF") as Brush ?? Brushes.Gray;
        var fill = TryFindResource("Accent") as Brush ?? Brushes.DodgerBlue;
        dc.DrawRoundedRectangle(track, null, new Rect(0, 0, ActualWidth, ActualHeight), 2, 2);
        if (string.IsNullOrEmpty(bitfield) || numPieces <= 0) return;

        int totalBits = Math.Min(numPieces, bitfield.Length * 4);
        if (totalBits <= 0) return;
        double w = ActualWidth / totalBits;
        int runStart = -1;
        for (int i = 0; i < totalBits; i++)
        {
            char c = bitfield[i >> 2];
            int nib = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'f' => c - 'a' + 10,
                >= 'A' and <= 'F' => c - 'A' + 10,
                _ => 0
            };
            bool has = (nib & (1 << (3 - (i & 3)))) != 0;
            if (has && runStart < 0) runStart = i;
            else if (!has && runStart >= 0)
            {
                dc.DrawRectangle(fill, null, new Rect(runStart * w, 0, Math.Max(1, (i - runStart) * w), ActualHeight));
                runStart = -1;
            }
        }
        if (runStart >= 0)
            dc.DrawRectangle(fill, null, new Rect(runStart * w, 0, Math.Max(1, (totalBits - runStart) * w), ActualHeight));
    }
}

internal sealed partial class PerformancePanel
{
    enum DetailsTab { Overview, Files, Peers, Trackers, Servers, Options }

    readonly GridSplitter downloadsSplitter = new()
    {
        Height = 5,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Center,
        Background = Brushes.Transparent,
        Visibility = Visibility.Collapsed
    };
    readonly Border downloadsDetailsPane = new()
    {
        Visibility = Visibility.Collapsed,
        Padding = new Thickness(12, 8, 12, 10),
        CornerRadius = new CornerRadius(6)
    };
    readonly Button[] detailsTabButtons = new Button[6];
    readonly UIElement[] detailsTabViews = new UIElement[6];
    readonly Dictionary<string, List<(DateTimeOffset Time, double? Speed)>> downloadSpeedHistory = new(StringComparer.Ordinal);

    // Overview controls
    readonly TextBlock ovState = new(), ovError = new() { TextWrapping = TextWrapping.Wrap }, ovFolder = new() { TextWrapping = TextWrapping.Wrap };
    readonly TextBlock ovSizes = new(), ovConnections = new(), ovSource = new() { TextWrapping = TextWrapping.Wrap }, ovPiecesLabel = new();
    readonly DownloadPiecesBar ovPiecesBar = new() { Height = 8, Margin = new Thickness(0, 4, 0, 8) };
    readonly PerformanceGraph ovSpeedGraph = new() { Window = TimeSpan.FromMinutes(5), Height = 72, Margin = new Thickness(0, 4, 0, 0) };

    // Peers, Trackers, Servers lists
    readonly ListView detailsPeersList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly ListView detailsTrackersList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly ListView detailsServersList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };

    // Files and Options containers (populated in NetworkDownloads.Details.cs / Commit 2)
    readonly Grid detailsFilesRoot = new();
    readonly ScrollViewer detailsOptionsRoot = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    DetailsTab activeDetailsTab = DetailsTab.Overview;
    bool downloadsDetailsOpen = true;
    string detailsSelectedGid;
    long detailsFetchSeq;

    void BuildDownloadDetailsPane()
    {
        downloadsSplitter.DragCompleted += (_, _) =>
        {
            double h = downloadsPage.RowDefinitions[5].Height.Value;
            if (h >= 120) { Settings.DownloadsDetailsHeight = Math.Clamp(h, 120, 600); Settings.Save(); }
        };
        Grid.SetRow(downloadsSplitter, 4);
        downloadsPage.Children.Add(downloadsSplitter);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Header: NetworkPill tabs + Close button
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var closeBtn = new Button { Content = "×", Width = 28, Height = 26, Padding = new Thickness(0), ToolTip = "Close details" };
        closeBtn.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(closeBtn, "Close details");
        closeBtn.Click += (_, _) => { downloadsDetailsOpen = false; UpdateDetailsVisibility(); };
        DockPanel.SetDock(closeBtn, Dock.Right);
        header.Children.Add(closeBtn);

        string[] labels = ["Overview", "Files", "Peers", "Trackers", "Servers", "Options"];
        string[] glyphs = ["\uE946", "\uE8B7", "\uE716", "\uE774", "\uE968", "\uE713"];
        for (int i = 0; i < 6; i++)
        {
            int idx = i;
            var btn = new Button();
            NetworkSegment(btn, glyphs[i], labels[i], labels[i]);
            btn.Click += (_, _) => SelectDetailsTab((DetailsTab)idx);
            detailsTabButtons[i] = btn;
        }
        var pill = NetworkPill(detailsTabButtons);
        pill.HorizontalAlignment = HorizontalAlignment.Left;
        header.Children.Add(pill);
        root.Children.Add(header);

        // Tab views
        detailsTabViews[(int)DetailsTab.Overview] = BuildOverviewTab();
        detailsTabViews[(int)DetailsTab.Files] = detailsFilesRoot;
        detailsTabViews[(int)DetailsTab.Peers] = BuildPeersTab();
        detailsTabViews[(int)DetailsTab.Trackers] = BuildTrackersTab();
        detailsTabViews[(int)DetailsTab.Servers] = BuildServersTab();
        detailsTabViews[(int)DetailsTab.Options] = detailsOptionsRoot;

        var contentHost = new Grid();
        foreach (var v in detailsTabViews)
        {
            v.Visibility = Visibility.Collapsed;
            contentHost.Children.Add(v);
        }
        Grid.SetRow(contentHost, 1);
        root.Children.Add(contentHost);

        downloadsDetailsPane.SetResourceReference(Border.BackgroundProperty, "SurfaceCard");
        downloadsDetailsPane.Child = root;
        Grid.SetRow(downloadsDetailsPane, 5);
        downloadsPage.Children.Add(downloadsDetailsPane);

        SelectDetailsTab(DetailsTab.Overview);
    }

    UIElement BuildOverviewTab()
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel();

        void Row(string label, TextBlock value, string brush = null)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var k = new TextBlock { Text = label };
            k.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            g.Children.Add(k);
            if (brush != null) value.SetResourceReference(TextBlock.ForegroundProperty, brush);
            Grid.SetColumn(value, 1);
            g.Children.Add(value);
            stack.Children.Add(g);
        }

        Row("State", ovState);
        Row("Error", ovError, "TransferWarn");
        Row("Folder", ovFolder);
        Row("Sizes", ovSizes);
        Row("Connections", ovConnections);
        Row("Source", ovSource);
        ovPiecesLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        ovPiecesLabel.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(ovPiecesLabel);
        stack.Children.Add(ovPiecesBar);

        var chartLabel = new TextBlock { Text = "Speed (last 5 minutes)", Margin = new Thickness(0, 4, 0, 0) };
        chartLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        stack.Children.Add(chartLabel);
        stack.Children.Add(ovSpeedGraph);

        scroll.Content = stack;
        return scroll;
    }

    UIElement BuildPeersTab()
    {
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Address", CellTemplate = TextCell("Address"), Width = 160 });
        view.Columns.Add(new GridViewColumn { Header = "Client", CellTemplate = TextCell("Client"), Width = 140 });
        view.Columns.Add(new GridViewColumn { Header = "Progress", CellTemplate = TextCell("ProgressText"), Width = 75 });
        view.Columns.Add(new GridViewColumn { Header = "Download", CellTemplate = ColoredTextCell("DownText", "Accent"), Width = 95 });
        view.Columns.Add(new GridViewColumn { Header = "Upload", CellTemplate = ColoredTextCell("UpText", "TransferWarn"), Width = 95 });
        view.Columns.Add(new GridViewColumn { Header = "Flags", CellTemplate = TextCell("Flags"), Width = 70 });
        detailsPeersList.View = view;
        AutomationProperties.SetName(detailsPeersList, "Download peers");
        return detailsPeersList;
    }

    UIElement BuildTrackersTab()
    {
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Address", CellTemplate = TextCell("Uri"), Width = 260 });
        view.Columns.Add(new GridViewColumn { Header = "State", CellTemplate = TextCell("Status"), Width = 90 });
        view.Columns.Add(new GridViewColumn { Header = "Last answer", CellTemplate = TextCell("LastAnswer"), Width = 120 });
        view.Columns.Add(new GridViewColumn { Header = "Seeds", CellTemplate = TextCell("SeedsText"), Width = 65 });
        view.Columns.Add(new GridViewColumn { Header = "Peers", CellTemplate = TextCell("PeersText"), Width = 65 });
        detailsTrackersList.View = view;
        AutomationProperties.SetName(detailsTrackersList, "Download trackers");
        return detailsTrackersList;
    }

    UIElement BuildServersTab()
    {
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Address", CellTemplate = TextCell("Address"), Width = 380 });
        view.Columns.Add(new GridViewColumn { Header = "Speed", CellTemplate = ColoredTextCell("SpeedText", "Accent"), Width = 100 });
        detailsServersList.View = view;
        AutomationProperties.SetName(detailsServersList, "Download servers");
        return detailsServersList;
    }

    void ToggleDownloadDetails()
    {
        downloadsDetailsOpen = !downloadsDetailsOpen;
        UpdateDetailsVisibility();
        if (downloadsDetailsOpen) _ = RefreshDownloadDetailsAsync();
    }

    void OpenChooseFilesForSelected()
    {
        downloadsDetailsOpen = true;
        UpdateDetailsVisibility();
        SelectDetailsTab(DetailsTab.Files);
    }

    void OnDownloadSelectionChanged()
    {
        var row = downloadsList.SelectedItem as DownloadRow;
        string gid = row?.Gid;
        bool changed = !string.Equals(detailsSelectedGid, gid, StringComparison.Ordinal);
        detailsSelectedGid = gid;
        UpdateDetailsVisibility();
        if (changed && row != null && downloadsDetailsOpen)
        {
            UpdateApplicableDetailsTabs(row.Item);
            _ = RefreshDownloadDetailsAsync();
        }
    }

    void UpdateDetailsVisibility()
    {
        bool show = downloadsDetailsOpen && downloadsList.SelectedItem is DownloadRow;
        downloadsSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        downloadsDetailsPane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            double h = Settings.DownloadsDetailsHeight;
            downloadsPage.RowDefinitions[5].Height = new GridLength(Math.Clamp(h > 0 ? h : 240, 120, 600), GridUnitType.Pixel);
        }
        else
        {
            downloadsPage.RowDefinitions[5].Height = GridLength.Auto;
        }
        if (downloadsDetailsToggle != null) downloadsDetailsToggle.Tag = downloadsDetailsOpen ? "on" : null;
    }

    void UpdateApplicableDetailsTabs(DownloadItem item)
    {
        bool isJob = DownloadsClient.IsJob(item.Gid);
        detailsTabButtons[(int)DetailsTab.Overview].Visibility = Visibility.Visible;
        detailsTabButtons[(int)DetailsTab.Files].Visibility = !isJob ? Visibility.Visible : Visibility.Collapsed;
        detailsTabButtons[(int)DetailsTab.Peers].Visibility = !isJob && item.IsTorrent ? Visibility.Visible : Visibility.Collapsed;
        detailsTabButtons[(int)DetailsTab.Trackers].Visibility = !isJob && item.IsTorrent ? Visibility.Visible : Visibility.Collapsed;
        detailsTabButtons[(int)DetailsTab.Servers].Visibility = !isJob && !item.IsTorrent ? Visibility.Visible : Visibility.Collapsed;
        detailsTabButtons[(int)DetailsTab.Options].Visibility = !isJob ? Visibility.Visible : Visibility.Collapsed;

        if (detailsTabButtons[(int)activeDetailsTab].Visibility != Visibility.Visible)
            SelectDetailsTab(DetailsTab.Overview);
    }

    void SelectDetailsTab(DetailsTab tab)
    {
        activeDetailsTab = tab;
        for (int i = 0; i < 6; i++)
        {
            bool on = i == (int)tab;
            detailsTabButtons[i].Tag = on ? "on" : null;
            detailsTabViews[i].Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        _ = RefreshDownloadDetailsAsync();
    }

    void RecordSpeedSample(string gid, DateTimeOffset now, long speed)
    {
        if (!downloadSpeedHistory.TryGetValue(gid, out var list))
            downloadSpeedHistory[gid] = list = new List<(DateTimeOffset, double?)>(64);
        list.Add((now, speed));
        var cutoff = now - TimeSpan.FromMinutes(5);
        int drop = 0;
        while (drop < list.Count && list[drop].Time < cutoff) drop++;
        if (drop > 0) list.RemoveRange(0, drop);
    }

    internal async Task RefreshDownloadDetailsAsync()
    {
        if (!downloadsDetailsOpen || downloadsList.SelectedItem is not DownloadRow row) return;
        string gid = row.Gid;
        UpdateApplicableDetailsTabs(row.Item);
        long seq = Interlocked.Increment(ref detailsFetchSeq);
        var tab = activeDetailsTab;

        if (tab == DetailsTab.Overview)
        {
            var detail = await DownloadsClientInstance.GetStatusDetailAsync(gid);
            if (seq != detailsFetchSeq || !string.Equals(detailsSelectedGid, gid, StringComparison.Ordinal) || detail == null) return;
            ovState.Text = detail.Status + (detail.Seeder ? " (seeding)" : "");
            ovError.Text = string.IsNullOrEmpty(detail.ErrorMessage) ? "—" : $"{detail.ErrorMessage} (code {detail.ErrorCode})";
            ovFolder.Text = detail.Dir;
            ovSizes.Text = detail.TotalLength > 0
                ? $"{MainWindow.Fmt(detail.CompletedLength)} of {MainWindow.Fmt(detail.TotalLength)}" + (detail.UploadLength > 0 ? $" · Uploaded {MainWindow.Fmt(detail.UploadLength)}" : "")
                : MainWindow.Fmt(detail.CompletedLength);
            ovConnections.Text = detail.IsTorrent
                ? $"{detail.Connections} peers ({detail.NumSeeders} seeders)"
                : detail.Connections.ToString(CultureInfo.InvariantCulture);
            ovSource.Text = !string.IsNullOrEmpty(detail.FirstUri) ? detail.FirstUri : (!string.IsNullOrEmpty(detail.InfoHash) ? "magnet:?xt=urn:btih:" + detail.InfoHash : "—");
            bool hasPieces = detail.NumPieces > 0;
            ovPiecesLabel.Visibility = ovPiecesBar.Visibility = hasPieces ? Visibility.Visible : Visibility.Collapsed;
            if (hasPieces)
            {
                ovPiecesLabel.Text = $"Pieces: {detail.CompletedPieces} of {detail.NumPieces}" + (detail.PieceLength > 0 ? $" ({MainWindow.Fmt(detail.PieceLength)} each)" : "");
                ovPiecesBar.Set(detail.Bitfield, detail.NumPieces);
            }
            if (downloadSpeedHistory.TryGetValue(gid, out var hist))
                ovSpeedGraph.Set(hist.ToArray());
            else
                ovSpeedGraph.Set(Array.Empty<(DateTimeOffset, double?)>());
        }
        else if (tab == DetailsTab.Peers)
        {
            var peers = await DownloadsClientInstance.GetPeerDetailsAsync(gid);
            if (seq != detailsFetchSeq || !string.Equals(detailsSelectedGid, gid, StringComparison.Ordinal)) return;
            detailsPeersList.ItemsSource = peers.Select(p => new
            {
                Address = $"{p.Ip}:{p.Port}",
                p.Client,
                ProgressText = p.ProgressPercent is { } pct ? $"{pct:0.#}%" : (p.Seeder ? "100%" : "—"),
                DownText = p.DownloadSpeed > 0 ? FmtSpeed(p.DownloadSpeed) : "",
                UpText = p.UploadSpeed > 0 ? FmtSpeed(p.UploadSpeed) : "",
                p.Flags
            }).ToArray();
        }
        else if (tab == DetailsTab.Trackers)
        {
            var trackers = await DownloadsClientInstance.GetTrackersAsync(gid);
            if (seq != detailsFetchSeq || !string.Equals(detailsSelectedGid, gid, StringComparison.Ordinal)) return;
            detailsTrackersList.ItemsSource = trackers.Select(t => new
            {
                t.Uri,
                t.Status,
                t.LastAnswer,
                SeedsText = t.Seeders?.ToString(CultureInfo.InvariantCulture) ?? "—",
                PeersText = t.Leechers?.ToString(CultureInfo.InvariantCulture) ?? "—"
            }).ToArray();
        }
        else if (tab == DetailsTab.Servers)
        {
            var servers = await DownloadsClientInstance.GetServersAsync(gid);
            if (seq != detailsFetchSeq || !string.Equals(detailsSelectedGid, gid, StringComparison.Ordinal)) return;
            detailsServersList.ItemsSource = servers.Select(s => new
            {
                Address = string.IsNullOrEmpty(s.CurrentUri) ? s.Uri : s.CurrentUri,
                SpeedText = s.DownloadSpeed > 0 ? FmtSpeed(s.DownloadSpeed) : ""
            }).ToArray();
        }
        else if (tab == DetailsTab.Files)
        {
            await RefreshDetailsFilesTabAsync(gid, seq);
        }
        else if (tab == DetailsTab.Options)
        {
            await RefreshDetailsOptionsTabAsync(gid, seq);
        }
    }

    // Implemented in Commit 2 (Files & Options tabs)
    Task RefreshDetailsFilesTabAsync(string gid, long seq) => Task.CompletedTask;
    Task RefreshDetailsOptionsTabAsync(string gid, long seq) => Task.CompletedTask;

#if DEBUG
    internal bool DownloadsDetailsVisibleForVerification => downloadsDetailsPane.Visibility == Visibility.Visible;
    internal void SelectDetailsTabForVerification(int index) => SelectDetailsTab((DetailsTab)index);
    internal void CloseDetailsForVerification() { downloadsDetailsOpen = false; UpdateDetailsVisibility(); }
    internal string OverviewStateForVerification => ovState.Text;
    internal string OverviewFolderForVerification => ovFolder.Text;
    internal string OverviewSourceForVerification => ovSource.Text;
#endif
}
