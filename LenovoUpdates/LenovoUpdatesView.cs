using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer;

// LN-19..LN-22 (docs/LENOVO.md): Lenovo driver and firmware updates view inside Maintenance, Windows Update.
// Matches the rows, pills, progress, error card and status bar of WindowsUpdateView.
internal sealed class LenovoUpdatesView : Grid
{
    static readonly string[] Tabs = ["Updates", "All packages", "Hidden"];

    readonly Button[] tabButtons = new Button[Tabs.Length];
    readonly TextBlock[] tabCounts = new TextBlock[Tabs.Length];
    readonly ComboBox catalogCombo = new() { MinWidth = 175, Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Button searchAgain = new() { Content = "Search again", MinHeight = 30, Margin = new(8, 0, 0, 0) };
    readonly TextBox searchBox = new() { MinWidth = 160, Height = 30, Margin = new(8, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
    readonly ComboBox sortCombo = new() { MinWidth = 110, Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Button folderButton = new() { Content = "Folder…", MinHeight = 30, Margin = new(8, 0, 0, 0) };

    readonly Grid searching = new() { Margin = new(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    readonly ProgressBar searchBar = new() { IsIndeterminate = true, Height = 4, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock searchText = new() { Margin = new(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Button stopSearch = new() { Content = "Stop", MinHeight = 28, Margin = new(10, 0, 0, 0) };

    readonly Border error = new() { CornerRadius = new(8), BorderThickness = new(1), Padding = new(12, 8, 12, 8), Margin = new(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    readonly TextBlock errorTitle = new() { FontWeight = FontWeights.SemiBold };
    readonly TextBlock errorText = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 0) };

    readonly StackPanel list = new();
    readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly TextBlock empty = new() { Margin = new(4, 12, 0, 12), TextWrapping = TextWrapping.Wrap };
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
    readonly MaintenanceStatusBar statusBar;

    readonly Dictionary<string, (string Path, string Sha256)> downloaded = new(StringComparer.OrdinalIgnoreCase);
    // A running download keeps its own bar and Stop, which move to the package's new row when the list is drawn again.
    readonly Dictionary<string, (CancellationTokenSource Stop, Grid Row, ProgressBar Bar)> active = new(StringComparer.OrdinalIgnoreCase);
    bool installing;

    LenovoUpdatesSettings settings;
    LenovoPackage[] allPackages = [];
    int skippedCount;
    string activeTab = "Updates";
    bool searched, searchingNow, disposed;
    CancellationTokenSource searchStop;
    Task searchTask = Task.CompletedTask;


    internal LenovoUpdatesView()
    {
        settings = LenovoUpdatesSettings.Load();

        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new() { Height = GridLength.Auto });

        // Row 0: tabs, catalogue selector, search box, sort, folder.
        var top = new WrapPanel { Margin = new(0, 0, 0, 8) };
        var tabs = new Button[Tabs.Length];
        for (int i = 0; i < Tabs.Length; i++)
        {
            string name = Tabs[i];
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            tabCounts[i] = new TextBlock { Margin = new(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 };
            content.Children.Add(tabCounts[i]);
            tabs[i] = tabButtons[i] = new Button { Content = content };
            AutomationProperties.SetName(tabButtons[i], name);
            tabButtons[i].Click += (_, _) => ShowTab(name);
        }
        top.Children.Add(Pill(tabs));

        catalogCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        catalogCombo.Items.Add("Update catalogue");
        catalogCombo.Items.Add("Support site");
        catalogCombo.SelectedIndex = settings.Source == "pcsupport" ? 1 : 0;
        AutomationProperties.SetName(catalogCombo, "Lenovo update source");
        catalogCombo.SelectionChanged += (_, _) =>
        {
            string next = catalogCombo.SelectedIndex == 1 ? "pcsupport" : "vantage";
            if (settings.Source == next) return;
            settings.Source = next;
            settings.Save(ProfileDir());
            allPackages = [];
            searched = false;
            Render();
            StartSearch();
        };
        top.Children.Add(catalogCombo);

        searchAgain.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(searchAgain, "Search Lenovo updates again");
        searchAgain.Click += (_, _) => StartSearch();
        top.Children.Add(searchAgain);

        searchBox.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(searchBox, "Filter Lenovo packages");
        searchBox.Tag = "Filter";
        searchBox.ToolTip = "Filter by title, description, category or file name";
        searchBox.TextChanged += (_, _) => Render();
        top.Children.Add(searchBox);

        sortCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        sortCombo.Items.Add("Order: Name");
        sortCombo.Items.Add("Order: Category");
        sortCombo.Items.Add("Order: Date");
        sortCombo.SelectedIndex = 0;
        AutomationProperties.SetName(sortCombo, "Order packages by");
        sortCombo.SelectionChanged += (_, _) => Render();
        top.Children.Add(sortCombo);

        folderButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(folderButton, "Choose download folder");
        folderButton.ToolTip = "Choose the folder where downloaded Lenovo packages are saved";
        folderButton.Click += async (_, _) => { folderButton.IsEnabled = false; try { await ChooseFolderAsync(); } finally { folderButton.IsEnabled = true; } };
        top.Children.Add(folderButton);
        Children.Add(top);

        // Row 1: searching strip and error card.
        var banners = new StackPanel();
        SetRow(banners, 1);
        Children.Add(banners);

        searching.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        searching.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        searching.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        searchText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        SetColumn(searchBar, 1);
        SetColumn(stopSearch, 2);
        searching.Children.Add(searchText);
        searching.Children.Add(searchBar);
        searching.Children.Add(stopSearch);
        stopSearch.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(stopSearch, "Stop searching Lenovo updates");
        stopSearch.Click += (_, _) => searchStop?.Cancel();
        banners.Children.Add(searching);

        var errorBody = new StackPanel();
        errorBody.Children.Add(errorTitle);
        errorBody.Children.Add(errorText);
        error.Child = errorBody;
        error.SetResourceReference(Border.BorderBrushProperty, "TransferError");
        error.SetResourceReference(Border.BackgroundProperty, "Palette.0AFFFFFF");
        errorTitle.SetResourceReference(TextBlock.ForegroundProperty, "TransferError");
        errorText.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        banners.Children.Add(error);

        // Row 2: list.
        var listArea = new StackPanel();
        listArea.Children.Add(list);
        listArea.Children.Add(empty);
        empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        scroll.Content = listArea;
        SetRow(scroll, 2);
        Children.Add(scroll);

        // Row 3: status bar.
        status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        statusBar = new MaintenanceStatusBar(status, (text, tone) => WindowsUpdateView.Chip(text, tone));
        SetRow(statusBar.Root, 3);
        Children.Add(statusBar.Root);
        status.Text = "Not searched yet.";

        ShowTab("Updates");
    }

    static Border Pill(params Button[] segments)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var s in segments)
        {
            s.SetResourceReference(StyleProperty, "NetworkSegment");
            row.Children.Add(s);
        }
        var pill = new Border { Child = row, VerticalAlignment = VerticalAlignment.Center };
        pill.SetResourceReference(StyleProperty, "NetworkPill");
        return pill;
    }

    internal void EnsureSearched()
    {
        if (!searched && !searchingNow) StartSearch();
    }

    internal void StopSearch() => searchStop?.Cancel();

    internal void Retire()
    {
        disposed = true;
        searchStop?.Cancel();
        foreach (var download in active.Values) download.Stop.Cancel();
    }

    void ShowTab(string name)
    {
        activeTab = name;
        for (int i = 0; i < Tabs.Length; i++)
            tabButtons[i].Tag = Tabs[i] == activeTab ? "on" : null;
        Render();
    }

    async Task ChooseFolderAsync()
    {
        string folder = await Task.Run(settings.EffectiveDownloadFolder); // it may be on a slow drive
        if (disposed) return;
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose the folder for Lenovo update packages",
            InitialDirectory = folder,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            settings.DownloadFolder = dialog.FolderName;
            settings.Save(ProfileDir());
            status.Text = "Download folder: " + settings.DownloadFolder;
        }
    }

    internal void StartSearch()
    {
        if (disposed) return;
        searchStop?.Cancel();
        var stop = searchStop = new CancellationTokenSource();
        searchTask = SearchAsync(stop);
    }

    async Task SearchAsync(CancellationTokenSource stop)
    {
        searchingNow = true;
        error.Visibility = Visibility.Collapsed;
        searching.Visibility = Visibility.Visible;
        searchBar.IsIndeterminate = true;
        searchText.Text = settings.Source == "pcsupport" ? "Searching Lenovo support site…" : "Searching Lenovo update catalogue…";
        status.Text = searchText.Text;

        try
        {
            var machine = ReadMachine();
            var facts = await Task.Run(() => ReadFacts(machine), stop.Token);
            ILenovoCatalogSource source = CreateSource(settings.Source);
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                if (stop != searchStop || disposed) return;
                if (p.Total > 0)
                {
                    searchBar.IsIndeterminate = false;
                    searchBar.Maximum = p.Total;
                    searchBar.Value = p.Done;
                    searchText.Text = $"Reading Lenovo packages… {p.Done} of {p.Total}";
                }
            });

            var result = await source.GetPackagesAsync(machine.MachineType, facts.Os, facts, progress, stop.Token);
            if (stop != searchStop || disposed) return;

            allPackages = result.Packages;
            skippedCount = result.SkippedCount;
            searched = true;

            var pills = new List<MaintenanceStatusBar.Pill>
            {
                new(settings.Source == "pcsupport" ? "Lenovo support site" : "Lenovo update catalogue", "Accent"),
            };
            if (skippedCount > 0)
                pills.Add(new($"{skippedCount} left out", "TransferWarn"));

            int unknown = allPackages.Count(p => p.State == LenovoPackageState.Unknown);
            if (unknown > 0) pills.Add(new($"{unknown} can't tell", "Muted"));

            string msg = skippedCount > 0
                ? $"Found {allPackages.Length} packages; {skippedCount} unreadable or hosted elsewhere were left out."
                : $"Found {allPackages.Length} packages.";
            statusBar.Show(new(msg, [.. pills], ""));
            Render();
        }
        catch (OperationCanceledException)
        {
            if (stop == searchStop && !disposed)
                status.Text = "Search stopped.";
        }
        catch (LenovoCatalogException ex)
        {
            if (stop == searchStop && !disposed)
            {
                string title = ex.Kind switch
                {
                    LenovoCatalogErrorKind.NotFound => "Machine type not in Lenovo's catalogue",
                    LenovoCatalogErrorKind.NoConnection => "Could not connect to Lenovo",
                    _ => "Lenovo's answer could not be read",
                };
                ShowError(title, ex.Message);
                status.Text = title + ".";
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException)
        {
            if (stop == searchStop && !disposed)
            {
                ShowError("Lenovo's answer could not be read", ex.Message);
                status.Text = "Lenovo's answer could not be read.";
            }
        }
        finally
        {
            if (stop == searchStop)
            {
                searchingNow = false;
                searching.Visibility = Visibility.Collapsed;
            }
        }
    }

    void ShowError(string title, string message)
    {
        errorTitle.Text = title;
        errorText.Text = message;
        error.Visibility = Visibility.Visible;
    }

    void Render()
    {
        int updatesCount = allPackages.Count(p => !settings.IsHidden(p) && p.State == LenovoPackageState.Update);
        int allCount = allPackages.Count(p => !settings.IsHidden(p));
        int hiddenCount = allPackages.Count(p => settings.IsHidden(p));
        tabCounts[0].Text = updatesCount.ToString();
        tabCounts[1].Text = allCount.ToString();
        tabCounts[2].Text = hiddenCount.ToString();

        IEnumerable<LenovoPackage> filtered = activeTab switch
        {
            "Updates" => allPackages.Where(p => !settings.IsHidden(p) && p.State == LenovoPackageState.Update),
            "Hidden" => allPackages.Where(p => settings.IsHidden(p)),
            _ => allPackages.Where(p => !settings.IsHidden(p)),
        };

        string query = searchBox.Text?.Trim() ?? "";
        if (query.Length > 0)
        {
            filtered = filtered.Where(p =>
                p.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || p.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
                || p.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
                || p.FileName.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        filtered = sortCombo.SelectedIndex switch
        {
            1 => filtered.OrderBy(p => p.Category, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase),
            2 => filtered.OrderByDescending(p => p.ReleaseDate).ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase),
            _ => filtered.OrderBy(p => p.Title, StringComparer.OrdinalIgnoreCase),
        };

        var items = filtered.ToArray();
        list.Children.Clear();
        foreach (var pkg in items)
            list.Children.Add(BuildRow(pkg));

        empty.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (items.Length == 0)
        {
            empty.Text = !searched
                ? "Not searched yet."
                : activeTab == "Updates" && settings.Source == "pcsupport"
                    ? "The Lenovo support site does not include detection rules. Open All packages to browse available versions."
                    : activeTab == "Updates" && query.Length == 0
                        ? "Nothing to update. Packages Pathweft can't judge are under All packages."
                        : "No packages match.";
        }
    }

    Border BuildRow(LenovoPackage pkg)
    {
        var card = new Border
        {
            CornerRadius = new(8),
            BorderThickness = new(1),
            Padding = new(12, 8, 12, 8),
            Margin = new(0, 0, 0, 6),
        };
        card.SetResourceReference(Border.BackgroundProperty, "Palette.0AFFFFFF");
        card.SetResourceReference(Border.BorderBrushProperty, "CardBorder");

        var root = new StackPanel();
        card.Child = root;

        var head = new DockPanel();
        var rowActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(rowActions, Dock.Right);

        if (!string.IsNullOrEmpty(pkg.ReadmeUrl))
        {
            var readmeBtn = new Button { Content = "Read me", MinHeight = 28, Margin = new(0, 0, 6, 0) };
            readmeBtn.SetResourceReference(StyleProperty, "AuxiliaryAction");
            AutomationProperties.SetName(readmeBtn, "Read me for " + pkg.Title);
            readmeBtn.Click += (_, _) => OpenBrowser(pkg.ReadmeUrl);
            rowActions.Children.Add(readmeBtn);
        }

        bool running = active.TryGetValue(pkg.HideKey, out var download);
        if (running) { } // its bar and Stop are below
        else if (downloaded.TryGetValue(pkg.HideKey, out var dl) && !pkg.IsInstaller)
        {
            var showBtn = new Button { Content = "Open folder", MinHeight = 28, Margin = new(0, 0, 6, 0), ToolTip = "This package is not an installer; open it yourself" };
            showBtn.SetResourceReference(StyleProperty, "AuxiliaryAction");
            AutomationProperties.SetName(showBtn, "Open the folder of " + pkg.Title);
            showBtn.Click += (_, _) => OpenFolder(dl.Path);
            rowActions.Children.Add(showBtn);
        }
        else if (dl.Path != null)
        {
            var installBtn = new Button { Content = "Install…", MinHeight = 28, Margin = new(0, 0, 6, 0) };
            installBtn.SetResourceReference(StyleProperty, "AuxiliaryAction");
            AutomationProperties.SetName(installBtn, "Install " + pkg.Title);
            installBtn.IsEnabled = !installing;
            installBtn.Click += (_, _) => _ = InstallPackageAsync(pkg, dl.Path, dl.Sha256);
            rowActions.Children.Add(installBtn);
        }
        else if (pkg.HasChecksum)
        {
            var dlBtn = new Button { Content = "Download", MinHeight = 28, Margin = new(0, 0, 6, 0) };
            dlBtn.SetResourceReference(StyleProperty, "AuxiliaryAction");
            AutomationProperties.SetName(dlBtn, "Download " + pkg.Title);
            dlBtn.Click += (_, _) => _ = DownloadPackageAsync(pkg);
            rowActions.Children.Add(dlBtn);
        }
        else
        {
            var browserBtn = new Button { Content = "Open in browser", MinHeight = 28, Margin = new(0, 0, 6, 0) };
            browserBtn.SetResourceReference(StyleProperty, "AuxiliaryAction");
            browserBtn.ToolTip = "This package has no checksum, so Pathweft does not download it automatically.";
            AutomationProperties.SetName(browserBtn, "Open in browser for " + pkg.Title);
            browserBtn.Click += (_, _) => OpenBrowser(pkg.FileUrl);
            rowActions.Children.Add(browserBtn);
        }

        bool isHidden = settings.IsHidden(pkg);
        var hideBtn = new Button { Content = isHidden ? "Unhide" : "Hide", MinHeight = 28 };
        hideBtn.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(hideBtn, (isHidden ? "Unhide " : "Hide ") + pkg.Title);
        hideBtn.Click += (_, _) =>
        {
            settings.SetHidden(pkg, !isHidden);
            settings.Save(ProfileDir());
            Render();
        };
        rowActions.Children.Add(hideBtn);

        head.Children.Add(rowActions);
        var titleBlock = new TextBlock { Text = pkg.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
        head.Children.Add(titleBlock);
        root.Children.Add(head);

        if (!string.IsNullOrWhiteSpace(pkg.Description))
        {
            var desc = new TextBlock { Text = pkg.Description, TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 0) };
            desc.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            root.Children.Add(desc);
        }

        var pills = new WrapPanel { Margin = new(0, 6, 0, 0) };
        if (pkg.State == LenovoPackageState.Update) pills.Children.Add(WindowsUpdateView.Chip("Update", "Accent"));
        else if (pkg.State == LenovoPackageState.Unknown) pills.Children.Add(WindowsUpdateView.Chip("Can't tell", "TransferWarn"));
        else if (pkg.State == LenovoPackageState.NotApplicable) pills.Children.Add(WindowsUpdateView.Chip("Installed or not applicable", "Muted"));

        if (!string.IsNullOrWhiteSpace(pkg.Category)) pills.Children.Add(WindowsUpdateView.Chip(pkg.Category, "Muted"));
        if (pkg.Reboot is LenovoRebootType.Forced or LenovoRebootType.Bios)
            pills.Children.Add(WindowsUpdateView.Chip("Restart required", "TransferWarn"));
        else if (pkg.Reboot is LenovoRebootType.Requested or LenovoRebootType.Delayed)
            pills.Children.Add(WindowsUpdateView.Chip("Restart may be needed", "Muted"));

        var facts = new List<string>();
        if (!string.IsNullOrWhiteSpace(pkg.Version)) facts.Add(char.IsDigit(pkg.Version[0]) ? "v" + pkg.Version : pkg.Version);
        if (pkg.ReleaseDate > DateTime.MinValue) facts.Add(pkg.ReleaseDate.ToString("yyyy-MM-dd"));
        if (!string.IsNullOrWhiteSpace(pkg.FileSize)) facts.Add(pkg.FileSize);
        if (facts.Count > 0)
        {
            var factText = new TextBlock { Text = string.Join(" · ", facts), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new(4, 0, 0, 2) };
            factText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            pills.Children.Add(factText);
        }

        root.Children.Add(pills);
        if (running)
        {
            (download.Row.Parent as Panel)?.Children.Remove(download.Row);
            root.Children.Add(download.Row);
        }
        return card;
    }

    async Task DownloadPackageAsync(LenovoPackage pkg)
    {
        if (disposed || active.ContainsKey(pkg.HideKey)) return;
        using var stop = new CancellationTokenSource();
        var bar = new ProgressBar { Height = 4, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
        bar.SetResourceReference(Control.ForegroundProperty, "Accent");
        var stopButton = new Button { Content = "Stop", MinHeight = 24, Margin = new(8, 0, 0, 0) };
        stopButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        AutomationProperties.SetName(stopButton, "Stop downloading " + pkg.Title);
        stopButton.Click += (_, _) => { stopButton.IsEnabled = false; stop.Cancel(); };
        SetColumn(stopButton, 1);
        var row = new Grid { Margin = new(0, 6, 0, 0), Children = { bar, stopButton } };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        active[pkg.HideKey] = (stop, row, bar);
        error.Visibility = Visibility.Collapsed;
        Render();
        try
        {
            var progress = new Progress<(long Received, long Total)>(p =>
            {
                bar.IsIndeterminate = p.Total <= 0;
                if (p.Total > 0) bar.Value = Math.Min(100, p.Received * 100.0 / p.Total);
            });
            var token = stop.Token;
            // Off the window's thread from its first step: the folder may be on a slow drive.
            var (path, sha) = await Task.Run(() => LenovoUpdateDownloader.DownloadAsync(pkg, settings.EffectiveDownloadFolder(), progress, token, HandlerForDownload()));
            downloaded[pkg.HideKey] = (path, sha);
            if (!disposed) status.Text = $"Downloaded {pkg.Title} to {path}.";
        }
        catch (OperationCanceledException)
        {
            if (!disposed) status.Text = $"Download stopped: {pkg.Title}.";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or HttpRequestException or LenovoCatalogException or UnauthorizedAccessException)
        {
            if (!disposed)
            {
                ShowError("Download failed", ex.Message);
                status.Text = $"Download failed: {pkg.Title}.";
            }
        }
        finally
        {
            active.Remove(pkg.HideKey);
            if (!disposed) Render();
        }
    }

    // One installer at a time, each from its own click (LN-22).
    async Task InstallPackageAsync(LenovoPackage pkg, string filePath, string sha256)
    {
        if (installing || disposed) return;
        installing = true;
        error.Visibility = Visibility.Collapsed;
        status.Text = $"Checking {pkg.Title}…";
        Render();
        try
        {
            var (started, message) = await LenovoUpdateDownloader.VerifyAndInstallAsync(pkg, filePath, sha256,
                (question, detail, buttons) => disposed ? 1 : PromptDialog.Choose(Window.GetWindow(this), question, detail, buttons));
            if (disposed) return;
            if (!started && message != "Cancelled.") ShowError("The installer was not started", message);
            status.Text = message;
        }
        finally
        {
            installing = false;
            if (!disposed) Render();
        }
    }

    static void OpenFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo(Path.GetDirectoryName(path)) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    static void OpenBrowser(string url)
    {
        if (!LenovoUpdateHttp.IsAllowedUrl(url, out _)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    string ProfileDir()
    {
#if DEBUG
        if (ProfileDirForVerification != null) return ProfileDirForVerification;
#endif
        return null;
    }

    LenovoMachine ReadMachine()
    {
#if DEBUG
        if (MachineForVerification != null) return MachineForVerification;
#endif
        return LenovoMachine.Read();
    }

    LenovoMachineFacts ReadFacts(LenovoMachine machine)
    {
#if DEBUG
        if (FactsForVerification != null) return FactsForVerification;
#endif
        return LenovoMachineFacts.ReadLive(machine);
    }

    ILenovoCatalogSource CreateSource(string source)
    {
#if DEBUG
        if (SourceFactoryForVerification != null) return SourceFactoryForVerification(source);
#endif
        return source == "pcsupport" ? new PcSupportCatalogSource() : new VantageCatalogSource();
    }

    HttpMessageHandler HandlerForDownload()
    {
#if DEBUG
        return DownloadHandlerForVerification?.Invoke();
#else
        return null;
#endif
    }

#if DEBUG
    internal Func<string, ILenovoCatalogSource> SourceFactoryForVerification;
    internal Func<HttpMessageHandler> DownloadHandlerForVerification;
    internal LenovoMachineFacts FactsForVerification;
    internal LenovoMachine MachineForVerification;
    internal string ProfileDirForVerification;
    internal Task SearchTaskForVerification => searchTask ?? Task.CompletedTask;
    internal string[] TabCountsForVerification => tabCounts.Select(t => t.Text).ToArray();
    internal string ActiveTabForVerification => activeTab;
    internal void TabForVerification(string name) => ShowTab(name);
    internal int RowCountForVerification => list.Children.Count;
    internal (bool Shown, string Title, string Text) ErrorForVerification => (error.Visibility == Visibility.Visible, errorTitle.Text, errorText.Text);
    internal void ReloadSettingsForVerification() => settings = LenovoUpdatesSettings.Load(ProfileDir());
#endif
}
