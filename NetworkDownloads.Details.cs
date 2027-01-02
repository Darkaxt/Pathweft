using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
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

internal sealed class DownloadPeerRow : INotifyPropertyChanged
{
    public string Address { get; init; }
    string client, progressText, downText, upText, flags;
    public string Client { get => client; set => Set(ref client, value, nameof(Client)); }
    public string ProgressText { get => progressText; set => Set(ref progressText, value, nameof(ProgressText)); }
    public string DownText { get => downText; set => Set(ref downText, value, nameof(DownText)); }
    public string UpText { get => upText; set => Set(ref upText, value, nameof(UpText)); }
    public string Flags { get => flags; set => Set(ref flags, value, nameof(Flags)); }
    public event PropertyChangedEventHandler PropertyChanged;
    void Set(ref string f, string v, string p) { if (f != v) { f = v; PropertyChanged?.Invoke(this, new(p)); } }
}

internal sealed class DownloadTrackerRow : INotifyPropertyChanged
{
    public string Uri { get; init; }
    string status, lastAnswer, seedsText, peersText;
    public string Status { get => status; set => Set(ref status, value, nameof(Status)); }
    public string LastAnswer { get => lastAnswer; set => Set(ref lastAnswer, value, nameof(LastAnswer)); }
    public string SeedsText { get => seedsText; set => Set(ref seedsText, value, nameof(SeedsText)); }
    public string PeersText { get => peersText; set => Set(ref peersText, value, nameof(PeersText)); }
    public event PropertyChangedEventHandler PropertyChanged;
    void Set(ref string f, string v, string p) { if (f != v) { f = v; PropertyChanged?.Invoke(this, new(p)); } }
}

internal sealed class DownloadServerRow : INotifyPropertyChanged
{
    public string Address { get; init; }
    string speedText;
    public string SpeedText { get => speedText; set => Set(ref speedText, value, nameof(SpeedText)); }
    public event PropertyChangedEventHandler PropertyChanged;
    void Set(ref string f, string v, string p) { if (f != v) { f = v; PropertyChanged?.Invoke(this, new(p)); } }
}

internal sealed partial class PerformancePanel
{
    enum DetailsTab { Overview, Files, Mirrors, Peers, Trackers, Servers, Options }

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
    readonly Button[] detailsTabButtons = new Button[7];
    readonly UIElement[] detailsTabViews = new UIElement[7];

    // Overview controls and collapsible rows
    readonly TextBlock ovState = new(), ovError = new() { TextWrapping = TextWrapping.Wrap }, ovFolder = new() { TextWrapping = TextWrapping.Wrap };
    readonly TextBlock ovSizes = new(), ovConnections = new(), ovSource = new() { TextWrapping = TextWrapping.Wrap }, ovPiecesLabel = new();
    /// TORR-06: a file has these only through its torrent.
    readonly TextBlock ovWhole = new() { Text = "Of the whole torrent", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 4), Visibility = Visibility.Collapsed };
    readonly TextBlock detailsWhole = new() { Text = "Of the whole torrent", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), Visibility = Visibility.Collapsed };
    Grid ovErrorRow, ovConnectionsRow, ovSourceRow;
    readonly DownloadPiecesBar ovPiecesBar = new() { Height = 8, Margin = new Thickness(0, 4, 0, 8) };
    readonly PerformanceGraph ovSpeedGraph = new() { Window = TimeSpan.FromMinutes(5), Height = 72, Margin = new Thickness(0, 4, 0, 0) };

    // Peers, Trackers, Servers lists (updated in place by key)
    readonly ListView detailsPeersList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly ObservableCollection<DownloadPeerRow> detailsPeerRows = new();
    readonly ListView detailsTrackersList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly ObservableCollection<DownloadTrackerRow> detailsTrackerRows = new();
    readonly ListView detailsServersList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly ObservableCollection<DownloadServerRow> detailsServerRows = new();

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

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var closeBtn = new Button { Content = "×", Width = 28, Height = 26, Padding = new Thickness(0), ToolTip = "Close details" };
        closeBtn.Does("window:details_pane").SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(closeBtn, "Close details");
        closeBtn.Click += (_, _) => { downloadsDetailsOpen = false; UpdateDetailsVisibility(); };
        DockPanel.SetDock(closeBtn, Dock.Right);
        header.Children.Add(closeBtn);

        string[] labels = ["Overview", "Files", "Mirrors", "Peers", "Trackers", "Servers", "Options"];
        string[] glyphs = ["\uE946", "\uE8B7", "\uE71B", "\uE716", "\uE774", "\uE968", "\uE713"];
        string[] does = ["details=pieces details=connections details=speeds", "details=file_list", "details=mirror_states", "details=peers", "details=trackers", "details=servers", "details=options"];
        for (int i = 0; i < labels.Length; i++)
        {
            int idx = i;
            var btn = new Button().Does(does[i]);
            NetworkSegment(btn, glyphs[i], labels[i], labels[i]);
            btn.Click += (_, _) => SelectDetailsTab((DetailsTab)idx);
            detailsTabButtons[i] = btn;
        }
        var pill = NetworkPill(detailsTabButtons);
        DockPanel.SetDock(pill, Dock.Left);
        header.Children.Add(pill);
        detailsWhole.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        header.Children.Add(detailsWhole);
        root.Children.Add(header);

        detailsTabViews[(int)DetailsTab.Overview] = BuildOverviewTab();
        detailsTabViews[(int)DetailsTab.Files] = detailsFilesRoot;
        detailsTabViews[(int)DetailsTab.Mirrors] = BuildMirrorsTab();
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

        downloadsDetailsPane.Does("details").SetResourceReference(Border.BackgroundProperty, "SurfaceCard");
        downloadsDetailsPane.Child = root;
        Grid.SetRow(downloadsDetailsPane, 5);
        downloadsPage.Children.Add(downloadsDetailsPane);

        BuildDetailsFilesTab();
        BuildDetailsOptionsTab();
        ApplyActiveDetailsTabVisuals(DetailsTab.Overview);
    }

    UIElement BuildOverviewTab()
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel();

        Grid Row(string label, TextBlock value, string brush = null)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var k = new TextBlock { Text = label };
            k.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            g.Children.Add(k);
            if (brush != null) value.SetResourceReference(TextBlock.ForegroundProperty, brush);
            ClickToCopy.Attach(value);
            Grid.SetColumn(value, 1);
            g.Children.Add(value);
            stack.Children.Add(g);
            return g;
        }

        Row("State", ovState);
        ovErrorRow = Row("Error", ovError, "TransferWarn");
        Row("Folder", ovFolder);
        Row("Sizes", ovSizes);
        ovWhole.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        stack.Children.Add(ovWhole);
        ovConnectionsRow = Row("Connections", ovConnections);
        ovSourceRow = Row("Source", ovSource);
        ovPiecesLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        ovPiecesLabel.Margin = new Thickness(0, 4, 0, 0);
        ClickToCopy.Attach(ovPiecesLabel);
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
        view.Columns.Add(new GridViewColumn { Header = "Address", CellTemplate = TextCell(nameof(DownloadPeerRow.Address)), Width = 160 });
        view.Columns.Add(new GridViewColumn { Header = "Client", CellTemplate = TextCell(nameof(DownloadPeerRow.Client)), Width = 140 });
        view.Columns.Add(new GridViewColumn { Header = "Progress", CellTemplate = TextCell(nameof(DownloadPeerRow.ProgressText)), Width = 75 });
        view.Columns.Add(new GridViewColumn { Header = "Download", CellTemplate = ColoredTextCell(nameof(DownloadPeerRow.DownText), "Accent"), Width = 95 });
        view.Columns.Add(new GridViewColumn { Header = "Upload", CellTemplate = ColoredTextCell(nameof(DownloadPeerRow.UpText), "TransferWarn"), Width = 95 });
        view.Columns.Add(new GridViewColumn { Header = "Flags", CellTemplate = TextCell(nameof(DownloadPeerRow.Flags)), Width = 70 });
        detailsPeersList.View = view;
        detailsPeersList.ItemsSource = detailsPeerRows;
        AutomationProperties.SetName(detailsPeersList, "Download peers");
        ClickToCopy.Attach(detailsPeersList);
        return detailsPeersList;
    }

    UIElement BuildTrackersTab()
    {
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Address", CellTemplate = TextCell(nameof(DownloadTrackerRow.Uri)), Width = 260 });
        view.Columns.Add(new GridViewColumn { Header = "State", CellTemplate = TextCell(nameof(DownloadTrackerRow.Status)), Width = 90 });
        view.Columns.Add(new GridViewColumn { Header = "Last answer", CellTemplate = TextCell(nameof(DownloadTrackerRow.LastAnswer)), Width = 120 });
        view.Columns.Add(new GridViewColumn { Header = "Seeds", CellTemplate = TextCell(nameof(DownloadTrackerRow.SeedsText)), Width = 65 });
        view.Columns.Add(new GridViewColumn { Header = "Peers", CellTemplate = TextCell(nameof(DownloadTrackerRow.PeersText)), Width = 65 });
        detailsTrackersList.View = view;
        detailsTrackersList.ItemsSource = detailsTrackerRows;
        AutomationProperties.SetName(detailsTrackersList, "Download trackers");
        ClickToCopy.Attach(detailsTrackersList);
        return detailsTrackersList;
    }

    UIElement BuildServersTab()
    {
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Address", CellTemplate = TextCell(nameof(DownloadServerRow.Address)), Width = 380 });
        view.Columns.Add(new GridViewColumn { Header = "Speed", CellTemplate = ColoredTextCell(nameof(DownloadServerRow.SpeedText), "Accent"), Width = 100 });
        detailsServersList.View = view;
        detailsServersList.ItemsSource = detailsServerRows;
        AutomationProperties.SetName(detailsServersList, "Download servers");
        ClickToCopy.Attach(detailsServersList);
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
        if (downloadsList.SelectedItem is not DownloadRow row || !CanChooseFiles(row.Engine)) return;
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
            UpdateApplicableDetailsTabs(row);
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

    void UpdateApplicableDetailsTabs(DownloadRow row)
    {
        var item = row.Engine;
        // Several files that TorBox fetches have no engine's download in common.
        bool isJob = row.Downloads.Length > 1 || DownloadsClient.IsJob(item.Gid);
        detailsTabButtons[(int)DetailsTab.Overview].Visibility = Visibility.Visible;
        detailsTabButtons[(int)DetailsTab.Files].Visibility = !isJob && !item.AutoTorrentHeld ? Visibility.Visible : Visibility.Collapsed;
        detailsTabButtons[(int)DetailsTab.Mirrors].Visibility = item.From?.Mirrors.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        detailsTabButtons[(int)DetailsTab.Peers].Visibility = !isJob && item.IsTorrent ? Visibility.Visible : Visibility.Collapsed;
        detailsTabButtons[(int)DetailsTab.Trackers].Visibility = !isJob && item.IsTorrent ? Visibility.Visible : Visibility.Collapsed;
        detailsTabButtons[(int)DetailsTab.Servers].Visibility = !isJob && !item.IsTorrent ? Visibility.Visible : Visibility.Collapsed;
        detailsTabButtons[(int)DetailsTab.Options].Visibility = !isJob ? Visibility.Visible : Visibility.Collapsed;

        if (detailsTabButtons[(int)activeDetailsTab].Visibility != Visibility.Visible)
            ApplyActiveDetailsTabVisuals(DetailsTab.Overview);
        detailsWhole.Visibility = row.IsPart && activeDetailsTab != DetailsTab.Overview ? Visibility.Visible : Visibility.Collapsed;
    }

    void ApplyActiveDetailsTabVisuals(DetailsTab tab)
    {
        activeDetailsTab = tab;
        for (int i = 0; i < detailsTabButtons.Length; i++)
        {
            bool on = i == (int)tab;
            detailsTabButtons[i].Tag = on ? "on" : null;
            detailsTabViews[i].Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    void SelectDetailsTab(DetailsTab tab)
    {
        ApplyActiveDetailsTabVisuals(tab);
        _ = RefreshDownloadDetailsAsync();
    }

    static string OverviewState(DownloadRow row) => DownloadRow.StatusOf(row.Item, row.Node?.Note, showError: false)
        + (row.Item is { Seeding: true, Status: "active", PayloadSpeed: > 0 } ? " (seeding)" : "");

    /// TORR-10: of all its files together. The engine has no download that is all of them.
    void ShowTorBoxOverview(DownloadRow row)
    {
        ovState.Text = OverviewState(row);
        int failures = row.Node?.Failed ?? 0;
        string failed = row.Item.Blocked?.Text ?? (failures == 0 ? "" : failures == 1 ? "1 file has an error" : $"{failures:N0} files have an error");
        ovErrorRow.Visibility = failed.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ovError.Text = failed;
        ovFolder.Text = row.Item.Dir;
        ovSizes.Text = row.Item.TotalLength > 0 ? $"{MainWindow.Fmt(row.Item.CompletedLength)} of {MainWindow.Fmt(row.Item.TotalLength)}" : MainWindow.Fmt(row.Item.CompletedLength);
        ovWhole.Visibility = ovConnectionsRow.Visibility = ovPiecesLabel.Visibility = ovPiecesBar.Visibility = Visibility.Collapsed;
        ovSourceRow.Visibility = Visibility.Visible;
        ovSource.Text = DownloadSource.ByTorBox.Tip;
        ovSpeedGraph.Set([]);
    }

    internal async Task RefreshDownloadDetailsAsync()
    {
        if (!downloadsDetailsOpen || downloadsList.SelectedItem is not DownloadRow row) return;
        // The line shown, and the download asked about: a file's is its torrent.
        string key = row.Gid, gid = row.Engine.Gid;
        UpdateApplicableDetailsTabs(row);
        long seq = Interlocked.Increment(ref detailsFetchSeq);
        var tab = activeDetailsTab;

        if (tab == DetailsTab.Overview && row.Item.ProgramCandidates > 0)
        {
            ShowTorBoxOverview(row);
            if (row.Item.Chooses != null && row.Item.Status == "paused") ovState.Text = OverviewState(row) + " · " + DownloadsClient.ProgramChoiceHelp;
            if (row.Node?.Kind is not (DownloadRowKind.Set or DownloadRowKind.Folder))
                ovSizes.Text = row.Item.TotalLength > 0 ? $"{MainWindow.Fmt(row.Item.TotalLength)} (candidate)" : "—";
            else if (row.Item.TotalLength == 0) ovSizes.Text = "—";
        }
        else if (tab == DetailsTab.Overview && row.Downloads.Length > 1)
        {
            ShowTorBoxOverview(row);
        }
        else if (tab == DetailsTab.Overview)
        {
            if (row.Engine.AutoTorrentHeld) ovState.Text = row.Engine.AutoTorrentSelection;
            var detail = await DownloadsClientInstance.GetStatusDetailAsync(gid);
            (DateTimeOffset Time, double? Down, double? Up)[] speeds = [];
            try { speeds = await DownloadsClientInstance.SpeedsAsync(gid); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
            if (seq != detailsFetchSeq || !string.Equals(detailsSelectedGid, key, StringComparison.Ordinal) || detail == null) return;
            bool part = row.IsPart || row.FileAlone;
            ovWhole.Visibility = row.IsPart ? Visibility.Visible : Visibility.Collapsed;
            ovState.Text = OverviewState(row);

            string failed = !part ? detail.ErrorMessage : row.Item.Status == "error" ? row.Item.ErrorMessage : row.Node.Failed > 0 ? row.Item.Unpack : "";
            bool hasError = row.Item.Blocked != null || !string.IsNullOrEmpty(failed);
            ovErrorRow.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;
            if (hasError) ovError.Text = row.Item.Blocked is { } block ? $"{block.Text}: {block.Domain}" : part || string.IsNullOrEmpty(detail.ErrorCode) ? failed : $"{failed} (code {detail.ErrorCode})";

            // TORR-04: of a torrent's chosen files, as its line has it; the engine counts all files.
            bool chosen = row.Node?.Whole != null;
            ovFolder.Text = chosen ? row.Item.Dir : detail.Dir;
            var (done, total) = chosen ? (row.Item.CompletedLength, row.Item.TotalLength) : (detail.CompletedLength, detail.TotalLength);
            ovSizes.Text = total > 0
                ? $"{MainWindow.Fmt(done)} of {MainWindow.Fmt(total)}" + (detail.UploadLength > 0 && !row.IsPart ? $" · Uploaded {MainWindow.Fmt(detail.UploadLength)}" : "")
                : MainWindow.Fmt(done);

            bool hasConn = detail.Connections > 0 || detail.NumSeeders > 0;
            ovConnectionsRow.Visibility = hasConn ? Visibility.Visible : Visibility.Collapsed;
            if (hasConn)
                ovConnections.Text = detail.IsTorrent ? $"{detail.Connections} peers ({detail.NumSeeders} seeders)" : detail.Connections.ToString(CultureInfo.InvariantCulture);

            string link = DownloadsClient.LinkOf(detail) ?? "", shownLink = DownloadSource.Shown(link);
            string source = row.Item.From?.Line(link, row.Item.WithAccount) ?? (row.Item.WithAccount ? (shownLink.Length > 0 ? $"With your account · {shownLink}" : "With your account") : shownLink);
            ovSourceRow.Visibility = source.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ovSource.Text = source;

            bool hasPieces = detail.NumPieces > 0;
            ovPiecesLabel.Visibility = ovPiecesBar.Visibility = hasPieces ? Visibility.Visible : Visibility.Collapsed;
            if (hasPieces)
            {
                ovPiecesLabel.Text = $"Pieces: {detail.CompletedPieces} of {detail.NumPieces}" + (detail.PieceLength > 0 ? $" ({MainWindow.Fmt(detail.PieceLength)} each)" : "");
                ovPiecesBar.Set(detail.Bitfield, detail.NumPieces);
            }
            ovSpeedGraph.Set([.. speeds.Select(s => (s.Time, s.Down))]);
        }
        else if (tab == DetailsTab.Mirrors)
        {
            ShowMirrors(row.Item);
        }
        else if (tab == DetailsTab.Peers)
        {
            var peers = await DownloadsClientInstance.GetPeerDetailsAsync(gid);
            if (seq != detailsFetchSeq || !string.Equals(detailsSelectedGid, key, StringComparison.Ordinal)) return;
            var byKey = detailsPeerRows.ToDictionary(r => r.Address, StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in peers)
            {
                string addr = $"{p.Ip}:{p.Port}";
                seen.Add(addr);
                if (!byKey.TryGetValue(addr, out var pr)) { pr = new DownloadPeerRow { Address = addr }; detailsPeerRows.Add(pr); byKey[addr] = pr; }
                pr.Client = p.Client;
                pr.ProgressText = p.ProgressPercent is { } pct ? $"{pct:0.#}%" : (p.Seeder ? "100%" : "—");
                pr.DownText = p.DownloadSpeed > 0 ? FmtSpeed(p.DownloadSpeed) : "";
                pr.UpText = p.UploadSpeed > 0 ? FmtSpeed(p.UploadSpeed) : "";
                pr.Flags = p.Flags;
            }
            for (int i = detailsPeerRows.Count - 1; i >= 0; i--) if (!seen.Contains(detailsPeerRows[i].Address)) detailsPeerRows.RemoveAt(i);
        }
        else if (tab == DetailsTab.Trackers)
        {
            var trackers = await DownloadsClientInstance.GetTrackersAsync(gid);
            if (seq != detailsFetchSeq || !string.Equals(detailsSelectedGid, key, StringComparison.Ordinal)) return;
            var byKey = detailsTrackerRows.ToDictionary(r => r.Uri, StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in trackers)
            {
                string uri = DownloadSource.Shown(t.Uri);
                seen.Add(uri);
                if (!byKey.TryGetValue(uri, out var tr)) { tr = new DownloadTrackerRow { Uri = uri }; detailsTrackerRows.Add(tr); byKey[uri] = tr; }
                tr.Status = t.Status;
                tr.LastAnswer = t.LastAnswer;
                tr.SeedsText = t.Seeders?.ToString(CultureInfo.InvariantCulture) ?? "—";
                tr.PeersText = t.Leechers?.ToString(CultureInfo.InvariantCulture) ?? "—";
            }
            for (int i = detailsTrackerRows.Count - 1; i >= 0; i--) if (!seen.Contains(detailsTrackerRows[i].Uri)) detailsTrackerRows.RemoveAt(i);
        }
        else if (tab == DetailsTab.Servers)
        {
            var servers = await DownloadsClientInstance.GetServersAsync(gid);
            if (seq != detailsFetchSeq || !string.Equals(detailsSelectedGid, key, StringComparison.Ordinal)) return;
            var byKey = detailsServerRows.ToDictionary(r => r.Address, StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in servers)
            {
                string addr = DownloadSource.Shown(string.IsNullOrEmpty(s.CurrentUri) ? s.Uri : s.CurrentUri);
                seen.Add(addr);
                if (!byKey.TryGetValue(addr, out var sr)) { sr = new DownloadServerRow { Address = addr }; detailsServerRows.Add(sr); byKey[addr] = sr; }
                sr.SpeedText = s.DownloadSpeed > 0 ? FmtSpeed(s.DownloadSpeed) : "";
            }
            for (int i = detailsServerRows.Count - 1; i >= 0; i--) if (!seen.Contains(detailsServerRows[i].Address)) detailsServerRows.RemoveAt(i);
        }
        else if (tab == DetailsTab.Files)
        {
            await RefreshDetailsFilesTabAsync(gid, key, seq);
        }
        else if (tab == DetailsTab.Options)
        {
            await RefreshDetailsOptionsTabAsync(gid, key, seq);
        }
    }

#if DEBUG
    internal bool DownloadsDetailsVisibleForVerification => downloadsDetailsPane.Visibility == Visibility.Visible;
    internal void BuildDownloadsForVerification() => BuildDownloadsView();
    /// Presses Resume or Resume all and gives the line shown under the buttons.
    internal async Task<string> ResumeForVerification(bool all) { await RunDownloadsCommandAsync(all ? ResumeAllDownloadsAsync : ResumeSelectedAsync); return downloadsActionStatus.Text; }
    internal int ActiveDetailsTabForVerification => (int)activeDetailsTab;
    internal bool DetailsFilesAvailableForVerification => detailsTabButtons[(int)DetailsTab.Files].Visibility == Visibility.Visible;
    internal void SelectDetailsTabForVerification(int index) => SelectDetailsTab((DetailsTab)index);
    internal void OpenDetailsForVerification() { downloadsDetailsOpen = true; UpdateDetailsVisibility(); }
    internal void CloseDetailsForVerification() { downloadsDetailsOpen = false; UpdateDetailsVisibility(); }
    internal string OverviewStateForVerification => ovState.Text;
    internal string OverviewSizesForVerification => ovSizes.Text;
    internal bool OverviewOfWholeForVerification => ovWhole.Visibility == Visibility.Visible;
    internal string OverviewFolderForVerification => ovFolder.Text;
    internal string OverviewSourceForVerification => ovSource.Text;
    internal DownloadTrackerRow[] DetailsTrackersForVerification => [.. detailsTrackerRows];
    internal DownloadServerRow[] DetailsServersForVerification => [.. detailsServerRows];
#endif
}
