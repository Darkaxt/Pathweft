using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FileExplorer;

/// What the Add box was closed with: links of a finished list (DL-13), where to, and how.
internal sealed record DownloadAddRequest(string ListId, ResolvedLink[] Links, string Folder, bool Subfolders, bool TorBox)
{
    internal async Task<DownloadAddResult> AddAsync(DownloadsClient client)
    {
        try { return await client.AddResolvedAsync(ListId, Links, Folder, Subfolders, TorBox); }
        catch (DownloadUncertainOutcomeException ex) { return new(Links.Length, [], [("", ex.Message)], true, 0); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { return new(Links.Length, [], [("", ex.Message)], false, 0); }
    }
}

/// A row of the Add box's list.
internal sealed class DownloadLinkRow(ResolvedLink link) : INotifyPropertyChanged
{
    internal ResolvedLink Link => link;
    bool take = link.Wanted;
    public bool Take { get => take; set { if (take == value) return; take = value; PropertyChanged?.Invoke(this, new(nameof(Take))); } }
    public string Name => link.ShownName;
    public string SizeText => link.Size is { } s ? MainWindow.Fmt(s) : "";
    public string Host => link.Host ?? "";
    public string Package => link.Package ?? "Links";
    public string StateText => link switch
    {
        { State: "offline" } => link.Detail ?? "Gone",
        { Mirror: true } => "Already in the list",
        { TorBox: "cached" } => "Ready in TorBox",
        { Detail: { Length: > 0 } detail } => detail,
        { State: "online" } => "Available",
        _ => "Not checked"
    };
    public event PropertyChangedEventHandler PropertyChanged;
}

// DL-10, DL-13: the one Add box of New > Download…, Network > Downloads > Add, Download here on a container file, and Click'n'Load.
// Links are looked at as they are typed; the list shows what they lead to before anything is added.
internal sealed class DownloadAddDialog : Window
{
    readonly DownloadsClient client;
    readonly TextBox linksBox, fileBox, folderBox, passwordBox;
    readonly Button addButton, passwordButton;
    readonly ListView list = new() { MaxHeight = 280, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
    readonly TextBlock summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 6) };
    readonly CheckBox all = new() { Content = "All", Margin = new Thickness(0, 0, 0, 6) };
    readonly CheckBox subfolders = new() { Content = "A folder for each package", Margin = new Thickness(0, 8, 0, 0) };
    readonly CheckBox torBox = new() { Content = "Through TorBox", IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };
    readonly StackPanel found = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
    readonly DockPanel passwordRow = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(600) };
    DownloadLinkRow[] rows = [];
    CancellationTokenSource looking;
    string listId;
    bool done, adding, showing, modal;
    internal DownloadAddRequest Request { get; private set; }

    DownloadAddDialog(Window owner, string initialFolder, DownloadsClient client)
    {
        this.client = client;
        Owner = owner;
        Title = "Add download";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = owner == null;
        Background = System.Windows.Media.Brushes.Transparent;
        Foreground = MainWindow.Hex("#E8EEF6");
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 12;
#if DEBUG
        HiddenTrialPresentation.Prepare(this);
#endif
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);

        var panel = new StackPanel { Margin = (Thickness)Application.Current.FindResource("AuxiliaryMargin") };
        panel.Children.Add(Label("Links, pages or magnet links"));
        linksBox = Field("Links, pages or magnet links");
        linksBox.AcceptsReturn = true;
        linksBox.TextWrapping = TextWrapping.Wrap;
        linksBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        linksBox.MinHeight = 64;
        linksBox.MaxHeight = 120;
        linksBox.VerticalContentAlignment = VerticalAlignment.Top;
        linksBox.FontSize = 13;
        linksBox.TextChanged += (_, _) => LookSoon();
        panel.Children.Add(linksBox);

        panel.Children.Add(Label("Torrent, metalink or container file", top: 10));
        panel.Children.Add(WithBrowse(fileBox = Field("Torrent, metalink or container file"), PickFile));
        fileBox.TextChanged += (_, _) => LookSoon();

        BuildList();
        panel.Children.Add(found);

        passwordBox = Field("Share password");
        passwordButton = new Button { Content = "Look again", Margin = new Thickness(6, 0, 0, 0) };
        passwordButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        passwordButton.Click += (_, _) => _ = LookAsync();
        var passwordLabel = Label("Share password");
        passwordLabel.Margin = new Thickness(2, 0, 10, 0);
        passwordLabel.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(passwordButton, Dock.Right);
        passwordRow.Children.Add(passwordButton);
        passwordRow.Children.Add(passwordLabel);
        passwordRow.Children.Add(passwordBox);
        panel.Children.Add(passwordRow);

        panel.Children.Add(Label("Save into folder", top: 10));
        panel.Children.Add(WithBrowse(folderBox = Field("Save into folder"), PickFolder));
        folderBox.Text = initialFolder ?? "";
        subfolders.Visibility = torBox.Visibility = Visibility.Collapsed;
        panel.Children.Add(subfolders);
        panel.Children.Add(torBox);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = new Button { Content = "Cancel", Margin = new Thickness(0, 0, 6, 0) };
        cancel.SetResourceReference(StyleProperty, "AuxiliaryAction");
        cancel.Click += (_, _) => Close();
        addButton = new Button { Content = "Add", Tag = "on", IsEnabled = false };
        addButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        addButton.Click += (_, _) => _ = AddAsync();
        buttons.Children.Add(cancel);
        buttons.Children.Add(addButton);
        panel.Children.Add(buttons);

        var root = new Grid { Background = MainWindow.Tint(), Children = { panel } };
        Content = root;
        AuxiliaryWindows.Prepare(this, root);
        settle.Tick += (_, _) => { settle.Stop(); _ = LookAsync(); };
        Closed += (_, _) =>
        {
            settle.Stop();
            looking?.Cancel();
            if (Request == null && listId != null) _ = client.ForgetResolveAsync(listId);
        };
        Loaded += (_, _) =>
        {
#if DEBUG
            if (!HiddenTrialPresentation.SuppressFocus(this))
#endif
                linksBox.Focus();
        };
    }

    TextBox Field(string name)
    {
        var box = new TextBox { VerticalContentAlignment = VerticalAlignment.Center };
        box.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(box, name);
        box.KeyDown += Box_KeyDown;
        return box;
    }

    static Grid WithBrowse(TextBox box, Action pick)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(box);
        var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
        browse.SetResourceReference(StyleProperty, "AuxiliaryAction");
        browse.Click += (_, _) => pick();
        Grid.SetColumn(browse, 1);
        row.Children.Add(browse);
        return row;
    }

    static TextBlock Label(string text, double top = 0)
    {
        var tb = new TextBlock { Text = text, Margin = new Thickness(2, top, 0, 6) };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        return tb;
    }

    void BuildList()
    {
        AutomationProperties.SetName(list, "Files found");
        AutomationProperties.SetName(all, "Take all files");
        summary.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        static DataTemplate Cell(string property)
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding(property));
            text.SetBinding(ToolTipProperty, new Binding(property));
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            return new DataTemplate { VisualTree = text };
        }
        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(DownloadLinkRow.Take)) { Mode = BindingMode.TwoWay });
        check.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(DownloadLinkRow.Name)));
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { CellTemplate = new DataTemplate { VisualTree = check }, Width = 56 });
        view.Columns.Add(new GridViewColumn { Header = "Name", CellTemplate = Cell(nameof(DownloadLinkRow.Name)), Width = 230 });
        view.Columns.Add(new GridViewColumn { Header = "Size", CellTemplate = Cell(nameof(DownloadLinkRow.SizeText)), Width = 70 });
        view.Columns.Add(new GridViewColumn { Header = "From", CellTemplate = Cell(nameof(DownloadLinkRow.Host)), Width = 95 });
        view.Columns.Add(new GridViewColumn { Header = "State", CellTemplate = Cell(nameof(DownloadLinkRow.StateText)), Width = 130 });
        list.View = view;
        var caption = new FrameworkElementFactory(typeof(TextBlock));
        caption.SetBinding(TextBlock.TextProperty, new Binding("Name"));
        caption.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        caption.SetValue(MarginProperty, new Thickness(2, 8, 0, 4));
        list.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = caption } });
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(list, true);
        all.Click += (_, _) =>
        {
            bool on = all.IsChecked == true;
            showing = true;
            foreach (var r in rows) r.Take = on && r.Link.State != "offline";
            showing = false;
            Count();
        };
        found.Children.Add(summary);
        found.Children.Add(all);
        found.Children.Add(list);
    }

    string[] Files => string.IsNullOrWhiteSpace(fileBox.Text) ? [] : [fileBox.Text.Trim()];

    void LookSoon()
    {
        // What is shown no longer belongs to the text.
        looking?.Cancel();
        done = false;
        settle.Stop();
        settle.Start();
        Count();
    }

    async Task LookAsync()
    {
        settle.Stop();
        looking?.Cancel();
        done = false;
        if (listId != null) { _ = client.ForgetResolveAsync(listId); listId = null; }
        string text = linksBox.Text;
        string[] files = Files;
        if (string.IsNullOrWhiteSpace(text) && files.Length == 0) { Show(new(true, 0, 0, null, [])); found.Visibility = Visibility.Collapsed; return; }
        using var cancel = looking = new CancellationTokenSource();
        found.Visibility = Visibility.Visible;
        summary.Text = "Looking…";
        try
        {
            string id = await client.ResolveAsync(text, files, string.IsNullOrWhiteSpace(passwordBox.Text) ? null : passwordBox.Text, cancel.Token);
            if (cancel.IsCancellationRequested) { _ = client.ForgetResolveAsync(id); return; }
            await FollowAsync(id, cancel.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { if (!cancel.IsCancellationRequested) { Show(new(true, 0, 0, null, [])); summary.Text = ex.Message; } }
        finally { if (looking == cancel) looking = null; }
    }

    async Task FollowAsync(string id, CancellationToken cancel)
    {
        listId = id;
        var list = await client.ResolvedAsync(id, new Progress<ResolvedList>(p => { if (!cancel.IsCancellationRequested && !done && listId == id) Show(p); }), cancel);
        cancel.ThrowIfCancellationRequested();
        Show(list);
        done = true;
        Count();
    }

    void Show(ResolvedList now)
    {
        // The user's own choices stay while more files arrive; a finished list has its final order.
        var chosen = new Dictionary<(string, string), bool>();
        foreach (var r in rows) chosen[(r.Link.Url, r.Link.Name)] = r.Take;
        rows = now.Links.Select(l => new DownloadLinkRow(l)).ToArray();
        foreach (var r in rows)
        {
            if (chosen.TryGetValue((r.Link.Url, r.Link.Name), out bool take) && r.Link.State != "offline" && !r.Link.Mirror) r.Take = take;
            r.PropertyChanged += (_, _) => { if (!showing) Count(); };
        }
        var view = new ListCollectionView(rows);
        if (rows.Any(r => r.Link.Package != null)) view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DownloadLinkRow.Package)));
        list.ItemsSource = view;
        list.Visibility = all.Visibility = rows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        found.Visibility = Visibility.Visible;
        progress = now;
        subfolders.Visibility = rows.Any(r => r.Link.Package != null) ? Visibility.Visible : Visibility.Collapsed;
        torBox.Visibility = rows.Any(r => r.Link.TorBox != "no") ? Visibility.Visible : Visibility.Collapsed;
        passwordRow.Visibility = now.Done && now.NeedsPassword ? Visibility.Visible : Visibility.Collapsed;
        Count();
    }
    ResolvedList progress;

    void Count()
    {
        var taken = rows.Where(r => r.Take).ToArray();
        addButton.IsEnabled = !adding && (!done && HasInput || taken.Length > 0);
        addButton.Content = adding ? "Checking…" : "Add";
        all.IsChecked = rows.Length > 0 && taken.Length == rows.Count(r => r.Link.State != "offline");
        if (progress == null) return;
        long bytes = taken.Sum(r => r.Link.Size ?? 0);
        string files = taken.Length == 1 ? "1 file" : $"{taken.Length:N0} files";
        summary.Text = !progress.Done && !done ? $"Looking… {progress.Checked:N0} of {progress.Total:N0} checked"
            : rows.Length == 0 ? progress.Note ?? "No links found"
            : files + " chosen" + (bytes > 0 ? ", " + MainWindow.Fmt(bytes) : "") + (progress.Note == null ? "" : ". " + progress.Note);
    }

    bool HasInput => !string.IsNullOrWhiteSpace(linksBox.Text) || Files.Length > 0;

    /// Add waits for the check to finish; Cancel or a new text stops both.
    async Task AddAsync()
    {
        if (adding || !HasInput && rows.Length == 0) return;
        adding = true;
        Count();
        try
        {
            if (!done && looking == null) await LookAsync();
            while (!done && looking != null) await Task.Delay(100);
            var links = rows.Where(r => r.Take).Select(r => r.Link).ToArray();
            if (!done || links.Length == 0 || listId == null) return;
            string folder = string.IsNullOrWhiteSpace(folderBox.Text) ? null : folderBox.Text.Trim();
            if (folder != null && !Path.IsPathFullyQualified(folder)) { summary.Text = "Choose a full folder path, such as C:\\Downloads"; found.Visibility = Visibility.Visible; return; }
            Request = new(listId, links, folder, subfolders.Visibility == Visibility.Visible && subfolders.IsChecked == true, torBox.Visibility == Visibility.Visible && torBox.IsChecked == true);
            if (modal) DialogResult = true;
        }
        finally
        {
            adding = false;
            if (Request == null && done && rows.Any(r => r.Take)) addButton.IsEnabled = true;
            addButton.Content = "Add";
        }
    }

    void PickFile()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose a torrent, metalink or container file",
            Filter = "Torrents, metalinks and containers|*.torrent;*.metalink;*.meta4;*.dlc;*.ccf;*.rsdf|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FileName)) fileBox.Text = dlg.FileName;
    }

    void PickFolder()
    {
        string initial = Directory.Exists(folderBox.Text) ? folderBox.Text : DownloadsSettings.DefaultDir();
        var dlg = new OpenFolderDialog { Title = "Choose download folder", InitialDirectory = initial };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName)) folderBox.Text = dlg.FolderName;
    }

    void Box_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.Enter && sender == passwordBox) _ = LookAsync();
        else if (e.Key == Key.Enter && (sender != linksBox || Keyboard.Modifiers == ModifierKeys.Control)) _ = AddAsync();
    }

    /// file: a container to start with; list: one the service already works on (Click'n'Load), kept until the user decides.
    internal static DownloadAddRequest Ask(Window owner, string initialFolder, DownloadsClient client = null, string file = null, string list = null)
    {
        var dialog = Make(owner, initialFolder, client ?? DownloadsClient.Shared, file, list);
        dialog.modal = true;
        return dialog.ShowDialog() == true ? dialog.Request : null;
    }

    static DownloadAddDialog Make(Window owner, string initialFolder, DownloadsClient client, string file, string list)
    {
        var dialog = new DownloadAddDialog(owner, initialFolder, client);
        if (file != null) dialog.fileBox.Text = file;
        if (list != null)
        {
            var cancel = dialog.looking = new CancellationTokenSource();
            _ = dialog.FollowGivenAsync(list, cancel);
        }
        return dialog;
    }

    async Task FollowGivenAsync(string id, CancellationTokenSource cancel)
    {
        found.Visibility = Visibility.Visible;
        summary.Text = "Looking…";
        try { await FollowAsync(id, cancel.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { summary.Text = ex.Message; }
        finally { if (looking == cancel) looking = null; }
    }

#if DEBUG
    internal static DownloadAddDialog MakeForVerification(DownloadsClient client, string folder, string list = null) => Make(null, folder, client, null, list);
    internal TextBox LinksForVerification => linksBox;
    internal TextBox PasswordForVerification => passwordBox;
    internal DownloadLinkRow[] RowsForVerification => rows;
    internal string SummaryForVerification => summary.Text;
    internal bool DoneForVerification => done;
    internal CheckBox TorBoxForVerification => torBox;
    internal CheckBox SubfoldersForVerification => subfolders;
    internal Visibility PasswordRowForVerification => passwordRow.Visibility;
    internal Task LookForVerification() => LookAsync();
    internal Task AddForVerification() => AddAsync();
#endif
}
