using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FileExplorer;

/// What the Add box was closed with: links of a finished list (DL-13, DL-24, DL-26), where to, and how.
internal sealed record DownloadAddRequest(
    string ListId, ResolvedLink[] Links, string Folder, bool Subfolders, bool TorBox,
    Dictionary<string, string> Options = null, Dictionary<string, int[]> Files = null, string Start = "now", string AccountTrouble = null)
{
    internal async Task<DownloadAddResult> AddAsync(DownloadsClient client)
    {
        try
        {
            var result = await client.AddResolvedAsync(ListId, Links, Folder, Subfolders, TorBox, options: Options, files: Files, start: Start);
            return string.IsNullOrEmpty(result.AccountTrouble) && !string.IsNullOrEmpty(AccountTrouble)
                ? result with { AccountTrouble = AccountTrouble } : result;
        }
        catch (DownloadUncertainOutcomeException ex) { return new(Links.Length, [], [("", ex.Message)], true, 0, AccountTrouble); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { return new(Links.Length, [], [("", ex.Message)], false, 0, AccountTrouble); }
    }
}

/// Of a group in the Add box's list: the folder's own name, and its whole path when that says more.
internal sealed record DownloadLinkHeading(string Title, string Path);

/// A row of the Add box's list (either one link, or one file inside a multi-file torrent/metalink).
/// given: in a list a page sent, of which the box has nothing to look at again.
internal sealed class DownloadLinkRow(ResolvedLink link, ResolvedTorrentFile torrentFile = null, bool given = false) : INotifyPropertyChanged
{
    internal ResolvedLink Link => link;
    internal ResolvedTorrentFile TorrentFile => torrentFile;
    /// Gone, or no file: its State says why, and it cannot be chosen.
    public bool CanTake => link.Wanted && !link.Taken && !InList;
    bool take = link.Ticked;
    /// TORR-02: the list has it already: ticked, and not to be taken off here.
    internal bool InList { get; private set; }
    internal void MarkInList() { InList = take = true; }
    public bool Take { get => take; set { if (take == value) return; take = value; PropertyChanged?.Invoke(this, new(nameof(Take))); } }
    public string Name => torrentFile != null ? torrentFile.Path : link.ShownName;
    /// Without the folder, which the heading has.
    public string Title => torrentFile != null ? torrentFile.Path : link.Name ?? link.Url;
    public long? EffectiveSize => torrentFile != null ? torrentFile.Size : link.Size;
    public string SizeText => EffectiveSize is { } s ? MainWindow.Fmt(s) : "";
    public string Host => link.Host ?? "";
    public string Package => torrentFile != null ? (link.Name ?? link.Package ?? "Torrent") : (link.Package ?? "Links");
    public DownloadLinkHeading Heading => torrentFile != null || link.Folder.Length == 0 ? new(Package, "")
        : new(link.Folder[(link.Folder.LastIndexOf('\\') + 1)..], link.Package == null ? link.Folder : link.Package + "\\" + link.Folder);
    internal bool Has(string text) => text.Length == 0 || Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) || Package.Contains(text, StringComparison.CurrentCultureIgnoreCase);
    public string StateText => InList ? "In the list" : link switch
    {
        { ListFrom: { } at } => given ? $"{link.Detail}, send the link again after {at:t}" : $"{link.Detail}, look again after {at:t}",
        { NeedsPassword: true } when given => link.Detail + ". Add the link by itself to give it",
        { State: "offline" } => link.Detail ?? "Gone",
        { Mirror: true } => "Mirror",
        { TorBox: "cached" } => "Ready in TorBox",
        { Detail: { Length: > 0 } detail } => detail,
        { State: "online" } => "Available",
        _ => "Not checked"
    };
    public event PropertyChangedEventHandler PropertyChanged;
}

// DL-10, DL-13, DL-24, DL-26: the one Add box of New > Download…, Network > Downloads > Add, Download here on a container file, and Click'n'Load.
internal sealed class DownloadAddDialog : Window
{
    readonly DownloadsClient client;
    readonly TextBox linksBox, fileBox, folderBox, passwordBox;
    // Set by BuildOptionsPart.
    TextBox optOutBox, optConnBox, optSpeedBox, optRefererBox, optUaBox, optCookiesBox, optHeadersBox, optSignInUserBox, optChecksumBox;
    PasswordBox optSignInPassBox;
    ComboBox optStartCombo;
    readonly StackPanel optionsBody = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
    Button optionsToggle;
    readonly Button addButton, passwordButton;
    readonly ListView list = new() { MaxHeight = 260, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
    readonly TextBlock summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 6) };
    readonly CheckBox all = new() { Content = "All", VerticalAlignment = VerticalAlignment.Center };
    // MEGA-R4: All works on what the search shows; the rest keeps its state.
    readonly TextBox search = new() { Tag = "Search these files", Width = 230, Visibility = Visibility.Collapsed };
    readonly Button lookAgain = new() { Content = "Look again", Margin = new Thickness(6, 0, 0, 0), Visibility = Visibility.Collapsed };
    readonly DockPanel listBar = new() { Margin = new Thickness(0, 0, 0, 6) };
    readonly CheckBox subfolders = new() { Content = "A folder for each package", Margin = new Thickness(0, 8, 0, 0) };
    readonly CheckBox torBox = new() { Content = "Through TorBox", IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };
    readonly StackPanel found = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
    readonly DockPanel passwordRow = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(600) };
    DownloadLinkRow[] rows = [];
    CancellationTokenSource looking;
    readonly CancellationTokenSource closed = new();
    string listId;
    bool done, adding, showing, modal;
    internal DownloadAddRequest Request { get; private set; }

    DownloadAddDialog(Window owner, string initialFolder, DownloadsClient client)
    {
        this.client = client;
        Owner = owner;
        Title = "Add download";
        Width = 640;
        MaxHeight = 720;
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

        var outer = new Grid { Margin = (Thickness)Application.Current.FindResource("AuxiliaryMargin") };
        outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var panel = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };

        panel.Children.Add(Label("Links, pages or magnet links"));
        linksBox = Field("Links, pages or magnet links").Does("find find.links find.text submit submit.links submit.text");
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
        panel.Children.Add(WithBrowse(fileBox = Field("Torrent, metalink or container file").Does("find.file submit.file"), PickFile));
        fileBox.TextChanged += (_, _) => LookSoon();

        BuildList();
        panel.Children.Add(found);

        passwordBox = Field("Share password").Does("find.password submit.password");
        passwordButton = new Button { Content = "Look again", Margin = new Thickness(6, 0, 0, 0) };
        passwordButton.Does("find").SetResourceReference(StyleProperty, "AuxiliaryAction");
        passwordButton.Click += (_, _) => _ = LookAsync(fresh: true);
        var passwordLabel = Label("Share password");
        passwordLabel.Margin = new Thickness(2, 0, 10, 0);
        passwordLabel.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(passwordButton, Dock.Right);
        passwordRow.Children.Add(passwordButton);
        passwordRow.Children.Add(passwordLabel);
        passwordRow.Children.Add(passwordBox);
        panel.Children.Add(passwordRow);

        panel.Children.Add(Label("Save into folder", top: 10));
        panel.Children.Add(WithBrowse(folderBox = Field("Save into folder").Does("submit.folder"), PickFolder));
        folderBox.Text = initialFolder ?? "";
        subfolders.Visibility = torBox.Visibility = Visibility.Collapsed;
        panel.Children.Add(subfolders.Does("submit.subfolders"));
        panel.Children.Add(torBox.Does("submit.torbox"));

        BuildOptionsPart(panel);
        scroll.Content = panel;
        outer.Children.Add(scroll);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "Cancel", Margin = new Thickness(0, 0, 6, 0) };
        cancel.Does("find.forget").SetResourceReference(StyleProperty, "AuxiliaryAction");
        cancel.Click += (_, _) => Close();
        addButton = new Button { Content = "Add", Tag = "on", IsEnabled = false };
        addButton.Does("submit submit.torrents=start").SetResourceReference(StyleProperty, "AuxiliaryAction");
        addButton.Click += (_, _) => _ = AddAsync();
        buttons.Children.Add(cancel);
        buttons.Children.Add(addButton);
        Grid.SetRow(buttons, 1);
        outer.Children.Add(buttons);

        var root = new Grid { Background = MainWindow.Tint(), Children = { outer } };
        Content = root;
        AuxiliaryWindows.Prepare(this, root);
        settle.Tick += (_, _) => { settle.Stop(); _ = LookAsync(); };
        // Motion.FadeOut cancels the first Closing for 110 ms before Closed fires, so mark cancel on Closing too.
        Closing += (_, _) => { if (Request == null) closed.Cancel(); };
        Closed += (_, _) =>
        {
            closed.Cancel();
            settle.Stop();
            looking?.Cancel();
            if (Request == null && listId != null) _ = client.LeaveListAsync(listId);
        };
        Loaded += (_, _) =>
        {
#if DEBUG
            if (!HiddenTrialPresentation.SuppressFocus(this))
#endif
                linksBox.Focus();
        };
    }

    // DL-26: closed Options section
    void BuildOptionsPart(StackPanel panel)
    {
        optionsToggle = new Button { Content = "Options ▸", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        optionsToggle.Does("window:open_options").SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(optionsToggle, "Download options");
        optionsToggle.Click += (_, _) =>
        {
            bool open = optionsBody.Visibility != Visibility.Visible;
            optionsBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            optionsToggle.Content = open ? "Options ▾" : "Options ▸";
        };
        panel.Children.Add(optionsToggle);

        optOutBox = AddOptField("File name (single link)", "File name").Does("submit.options.name");
        optConnBox = AddOptField("Connections per server", "Connections", "1–16").Does("submit.options.connections");
        optSpeedBox = AddOptField("Speed limit (KB/s)", "Speed limit", "0 = unlimited").Does("submit.options.download_limit_kb");
        optRefererBox = AddOptField("Referer", "Referer").Does("submit.options.referer");
        optUaBox = AddOptField("User agent", "User agent").Does("submit.options.user_agent");
        optCookiesBox = AddOptField("Cookies", "Cookies", "name=value; name2=value2").Does("submit.options.cookies");
        optHeadersBox = AddOptField("More headers (one per line)", "More headers", multiline: true).Does("submit.options.headers");
        optSignInUserBox = AddOptField("Sign-in user name", "Sign-in user name").Does("submit.options.sign_in");

        var passGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        passGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        passGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var passLbl = Label("Sign-in password");
        passLbl.VerticalAlignment = VerticalAlignment.Center;
        passLbl.Margin = new Thickness(2, 0, 8, 0);
        passGrid.Children.Add(passLbl);
        optSignInPassBox = new PasswordBox { VerticalContentAlignment = VerticalAlignment.Center }.Does("submit.options.sign_in");
        optSignInPassBox.SetResourceReference(StyleProperty, "SettingsSecret");
        AutomationProperties.SetName(optSignInPassBox, "Sign-in password");
        Grid.SetColumn(optSignInPassBox, 1);
        passGrid.Children.Add(optSignInPassBox);
        optionsBody.Children.Add(passGrid);

        optChecksumBox = AddOptField("Checksum", "Checksum", "MD5, SHA-1, SHA-256 or SHA-512 hex").Does("submit.options.checksum");

        var startGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        startGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        startGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var startLbl = Label("Start");
        startLbl.VerticalAlignment = VerticalAlignment.Center;
        startLbl.Margin = new Thickness(2, 0, 8, 0);
        startGrid.Children.Add(startLbl);
        optStartCombo = new ComboBox().Does("submit.start");
        optStartCombo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(optStartCombo, "Start mode");
        optStartCombo.Items.Add(new ComboBoxItem { Content = "Start now", Tag = "now" });
        optStartCombo.Items.Add(new ComboBoxItem { Content = "Start next", Tag = "next" });
        optStartCombo.Items.Add(new ComboBoxItem { Content = "Add paused", Tag = "paused" });
        optStartCombo.SelectedIndex = 0;
        Grid.SetColumn(optStartCombo, 1);
        startGrid.Children.Add(optStartCombo);
        optionsBody.Children.Add(startGrid);

        panel.Children.Add(optionsBody);
    }

    TextBox AddOptField(string label, string name, string tip = null, bool multiline = false)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var lbl = Label(label);
        lbl.VerticalAlignment = VerticalAlignment.Center;
        lbl.Margin = new Thickness(2, 0, 8, 0);
        lbl.ToolTip = tip;
        g.Children.Add(lbl);
        var box = Field(name);
        box.ToolTip = tip;
        if (multiline) { box.AcceptsReturn = true; box.TextWrapping = TextWrapping.Wrap; box.MinHeight = 44; box.MaxHeight = 80; box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; box.VerticalContentAlignment = VerticalAlignment.Top; }
        Grid.SetColumn(box, 1);
        g.Children.Add(box);
        optionsBody.Children.Add(g);
        return box;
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
        browse.Does(string.Join(' ', DownloadFunctions.Of(box))).SetResourceReference(StyleProperty, "AuxiliaryAction");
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
        AutomationProperties.SetName(list.Does("submit.take find.torbox"), "Files found"); // its State column says what TorBox has ready
        AutomationProperties.SetName(all.Does("submit.take"), "Take all files");
        summary.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        static DataTemplate Cell(string property, string whole = null)
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding(property));
            text.SetBinding(ToolTipProperty, new Binding(whole ?? property));
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            return new DataTemplate { VisualTree = text };
        }
        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(DownloadLinkRow.Take)) { Mode = BindingMode.TwoWay });
        check.SetBinding(IsEnabledProperty, new Binding(nameof(DownloadLinkRow.CanTake)));
        check.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(DownloadLinkRow.Name)));
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { CellTemplate = new DataTemplate { VisualTree = check }, Width = 56 });
        view.Columns.Add(new GridViewColumn { Header = "Name", CellTemplate = Cell(nameof(DownloadLinkRow.Title), nameof(DownloadLinkRow.Name)), Width = 220 });
        view.Columns.Add(new GridViewColumn { Header = "Size", CellTemplate = Cell(nameof(DownloadLinkRow.SizeText)), Width = 70 });
        view.Columns.Add(new GridViewColumn { Header = "From", CellTemplate = Cell(nameof(DownloadLinkRow.Host)), Width = 95 });
        view.Columns.Add(new GridViewColumn { Header = "State", CellTemplate = Cell(nameof(DownloadLinkRow.StateText)), Width = 115 });
        list.View = view;
        var caption = new FrameworkElementFactory(typeof(DockPanel));
        caption.SetValue(MarginProperty, new Thickness(2, 8, 0, 4));
        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty, new Binding("Name." + nameof(DownloadLinkHeading.Title)));
        title.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        var path = new FrameworkElementFactory(typeof(TextBlock));
        path.SetBinding(TextBlock.TextProperty, new Binding("Name." + nameof(DownloadLinkHeading.Path)));
        path.SetBinding(ToolTipProperty, new Binding("Name." + nameof(DownloadLinkHeading.Path)));
        path.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        path.SetValue(MarginProperty, new Thickness(10, 0, 0, 0));
        path.SetResourceReference(TextBlock.ForegroundProperty, "Palette.B4BFCE");
        caption.AppendChild(title);
        caption.AppendChild(path);
        list.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = caption } });
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(list, true);
        all.Click += (_, _) =>
        {
            bool on = all.IsChecked == true;
            showing = true;
            foreach (var r in rows.Where(r => r.Has(Searched))) if (r.CanTake) r.Take = on;
            showing = false;
            Count();
        };
        found.Children.Add(summary);
        search.Does("window:search_files").SetResourceReference(StyleProperty, "PerformanceFilter");
        AutomationProperties.SetName(search, "Search these files");
        search.TextChanged += (_, _) => { (list.ItemsSource as ListCollectionView)?.Refresh(); Count(); };
        search.KeyDown += (_, e) => { if (e.Key == Key.Escape && search.Text.Length > 0) { search.Text = ""; e.Handled = true; } };
        lookAgain.Does("find.fresh").SetResourceReference(StyleProperty, "AuxiliaryAction");
        lookAgain.Click += (_, _) => _ = LookAsync(fresh: true);
        DockPanel.SetDock(lookAgain, Dock.Right);
        DockPanel.SetDock(search, Dock.Right);
        listBar.Children.Add(lookAgain);
        listBar.Children.Add(search);
        listBar.Children.Add(all);
        found.Children.Add(listBar);
        found.Children.Add(list);
    }

    string Searched => search.Text.Trim();

    string[] Files => string.IsNullOrWhiteSpace(fileBox.Text) ? [] : [fileBox.Text.Trim()];

    void LookSoon()
    {
        looking?.Cancel();
        done = false;
        settle.Stop();
        settle.Start();
        Count();
    }

    /// fresh: a folder's list that is kept for a while is not used (MEGA-R7).
    async Task LookAsync(bool fresh = false)
    {
        settle.Stop();
        looking?.Cancel();
        done = false;
        if (listId != null) { _ = client.LeaveListAsync(listId); listId = null; }
        string text = linksBox.Text;
        string[] files = Files;
        if (string.IsNullOrWhiteSpace(text) && files.Length == 0) { Show(new(true, 0, 0, null, [])); found.Visibility = Visibility.Collapsed; return; }
        using var cancel = looking = new CancellationTokenSource();
        found.Visibility = Visibility.Visible;
        summary.Text = "Looking…";
        try
        {
            string id = await client.ResolveAsync(text, files, string.IsNullOrWhiteSpace(passwordBox.Text) ? null : passwordBox.Text, cancel.Token, fresh: fresh);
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
        var list = await client.ResolvedAsync(id, new Progress<ResolvedList>(p => { if (!cancel.IsCancellationRequested && !done && listId == id) Meanwhile(p); }), cancel);
        cancel.ThrowIfCancellationRequested();
        there = await client.TorrentsInListAsync(list.Links.Select(l => l.Hash), cancel);
        cancel.ThrowIfCancellationRequested();
        Show(list);
        done = true;
        Count();
    }

    /// Nothing is known yet: what was there stays, so that a look at the same links again keeps what was chosen.
    void Meanwhile(ResolvedList now)
    {
        if (now.Links.Length > 0 || rows.Length == 0) { Show(now); return; }
        progress = now;
        Count();
    }

    /// Of the torrents found, what the list has: by hash, gid-less file ids or, at TorBox, paths.
    Dictionary<string, HashSet<string>> there = [];
    /// The links whose ticks were set so once. After that the user's own count, also when the same links are looked at again.
    readonly HashSet<(string, bool)> marked = [];

    /// A torrent that is in the list has ticks for just what it fetches; one from "Add again" of a file, for that file. True the first time.
    bool MarkThere(ResolvedLink link, DownloadLinkRow[] rows, int links)
    {
        // Of a magnet whose files are not known only those it names can be known to be there; else it goes on to be added.
        bool Known(HashSet<string> has) => link.Files is { Length: > 0 } || link.Kind == "torrent" || DownloadFileId.NamedIn(link.Url) is { } asked && asked.All(n => has.Contains(DownloadFileId.Of("", n)));
        if (link.Hash != null && there.TryGetValue(link.Hash, out var files) && files.Count > 0 && Known(files))
        {
            foreach (var r in rows)
                if (link.Files is not { Length: > 1 } || files.Contains(DownloadFileId.Of("", r.TorrentFile.Index)) || files.Contains(r.TorrentFile.Path.Replace('\\', '/'))) r.MarkInList();
                else r.Take = false;
            return marked.Add((link.Url, true));
        }
        if (link.Files is { Length: > 1 } && (DownloadFileId.NamedIn(link.Url) ?? (links == 1 ? DownloadFileId.NamedIn(linksBox.Text.Trim()) : null)) is { } named && rows.Any(r => named.Contains(r.TorrentFile.Index)))
        {
            foreach (var r in rows) r.Take = r.CanTake && named.Contains(r.TorrentFile.Index);
            return marked.Add((link.Url, false));
        }
        return false;
    }

    bool fallbackShown;
    string fallbackInput;

    void Show(ResolvedList now)
    {
        bool fallback = now.Links.Any(l => !l.Chosen);
        // #713: reset ticks when entering a nothing-chosen fallback; keep explicit choices only within that same fallback.
        bool keepChoices = !fallback || (fallbackShown && string.Equals(fallbackInput, linksBox.Text, StringComparison.Ordinal));
        var chosen = new Dictionary<(string, string, int), bool>();
        if (keepChoices)
            foreach (var r in rows.Where(r => r.CanTake)) chosen[(r.Link.Url, r.Name, r.TorrentFile?.Index ?? 0)] = r.Take;
        fallbackShown = fallback;
        fallbackInput = fallback ? linksBox.Text : null;

        var built = new List<DownloadLinkRow>();
        foreach (var l in now.Links)
        {
            if (l.Files is { Length: > 1 } tf)
                foreach (var f in tf) built.Add(new DownloadLinkRow(l, f, !HasInput));
            else
                built.Add(new DownloadLinkRow(l, given: !HasInput));
        }
        rows = built.ToArray();
        foreach (var of in rows.GroupBy(r => r.Link).ToArray())
            if (MarkThere(of.Key, [.. of], now.Links.Length))
                foreach (var r in of) chosen.Remove((r.Link.Url, r.Name, r.TorrentFile?.Index ?? 0));
        foreach (var r in rows)
        {
            if (chosen.TryGetValue((r.Link.Url, r.Name, r.TorrentFile?.Index ?? 0), out bool take) && r.CanTake) r.Take = take;
            r.PropertyChanged += (_, _) => { if (!showing) Count(); };
        }
        if (rows.Length < 2) search.Text = "";
        var view = new ListCollectionView(rows) { Filter = r => ((DownloadLinkRow)r).Has(Searched) };
        if (rows.Any(r => r.Link.Package != null || r.Link.Folder.Length > 0 || r.TorrentFile != null)) view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DownloadLinkRow.Heading)));
        list.ItemsSource = view;
        search.Visibility = rows.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        list.Visibility = all.Visibility = rows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        found.Visibility = Visibility.Visible;
        progress = now;
        subfolders.Visibility = rows.Any(r => r.Link.Package != null) ? Visibility.Visible : Visibility.Collapsed;
        torBox.Visibility = rows.Any(r => r.Link.TorBox != "no") ? Visibility.Visible : Visibility.Collapsed;
        passwordRow.Visibility = HasInput && now.Done && (now.NeedsPassword || now.Links.Any(l => l.NotAFile)) ? Visibility.Visible : Visibility.Collapsed;
        Count();
    }
    ResolvedList progress;

    void Count()
    {
        var taken = rows.Where(r => r.Take && !r.InList).ToArray();
        int listed = rows.Count(r => r.InList);
        if (taken.Length == 0) taken = rows.Where(r => r.InList).ToArray(); // adding them again shows where they are
        var distinctLinks = ResolvedLink.FilesOf(taken.Select(r => r.Link).DistinctBy(l => l.Id));
        optOutBox.IsEnabled = distinctLinks.Length == 1 && distinctLinks[0].Kind is not ("torrent" or "magnet" or "metalink");
        addButton.IsEnabled = !adding && (!done && HasInput || taken.Length > 0);
        addButton.Content = adding ? "Checking…" : "Add";
        var shown = rows.Where(r => r.CanTake && r.Has(Searched)).ToArray();
        all.IsChecked = shown.Length > 0 && shown.All(r => r.Take);
        // The password's row has the same button.
        lookAgain.Visibility = done && HasInput && passwordRow.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        if (progress == null) return;
        var one = ResolvedLink.FilesOf(taken, r => r.Link).ToArray();
        long bytes = one.Sum(r => r.EffectiveSize ?? 0);
        int mirrors = taken.Length - one.Length;
        string files = (one.Length == 1 ? "1 file" : $"{one.Length:N0} files") + (mirrors == 0 ? "" : mirrors == 1 ? " with 1 mirror" : $" with {mirrors:N0} mirrors");
        summary.Text = !progress.Done && !done ? $"Looking… {progress.Checked:N0} of {progress.Total:N0} checked"
            : rows.Length == 0 ? progress.Note ?? "No links found"
            : (listed > 0 && taken[0].InList ? files + " in the list already" : files + " chosen" + (listed > 0 ? $" besides {listed:N0} in the list already" : "")) + (bytes > 0 ? ", " + MainWindow.Fmt(bytes) : "") + (progress.Note == null ? "" : ". " + progress.Note);
    }

    bool HasInput => !string.IsNullOrWhiteSpace(linksBox.Text) || Files.Length > 0;

    internal static string ParseChecksumOption(string raw) => DownloadOptions.Checksum(raw);

    Dictionary<string, string> BuildOptions(int distinctLinks, out string error) => new DownloadOptions
    {
        Name = distinctLinks == 1 ? optOutBox.Text : null, Connections = optConnBox.Text, DownloadLimit = optSpeedBox.Text, Referer = optRefererBox.Text, UserAgent = optUaBox.Text,
        Cookies = optCookiesBox.Text, Headers = optHeadersBox.Text, Sum = optChecksumBox.Text,
    }.Build(out error);

    /// Add waits for the check to finish; Cancel or a new text stops both.
    async Task AddAsync()
    {
        if (adding || closed.IsCancellationRequested || !HasInput && rows.Length == 0) return;
        adding = true;
        Action signBack = null;
        Count();
        try
        {
            if (!done && looking == null) await LookAsync();
            if (closed.IsCancellationRequested) return;
            while (!done && looking != null && !closed.IsCancellationRequested) await Task.Delay(100);
            if (closed.IsCancellationRequested) return;
            // What is there already is not sent with new files; alone it is, and the list then shows it.
            var takenRows = rows.Where(r => r.Take && !r.InList).ToArray();
            if (takenRows.Length == 0) takenRows = rows.Where(r => r.InList).ToArray();
            if (!done || takenRows.Length == 0 || listId == null) return;

            var links = takenRows.Select(r => r.Link).DistinctBy(l => l.Id).ToArray();
            Dictionary<string, int[]> selectedFiles = null;
            foreach (var grp in takenRows.Where(r => r.TorrentFile != null).GroupBy(r => r.Link.Id))
            {
                selectedFiles ??= new Dictionary<string, int[]>(StringComparer.Ordinal);
                selectedFiles[grp.Key.ToString(CultureInfo.InvariantCulture)] = grp.Select(r => r.TorrentFile.Index).ToArray();
            }

            string folder = string.IsNullOrWhiteSpace(folderBox.Text) ? null : folderBox.Text.Trim();
            if (folder != null && !Path.IsPathFullyQualified(folder)) { summary.Text = "Choose a full folder path, such as C:\\Downloads"; found.Visibility = Visibility.Visible; return; }

            var opts = BuildOptions(ResolvedLink.FilesOf(links).Length, out string optErr);
            if (optErr != null) { summary.Text = optErr; found.Visibility = Visibility.Visible; return; }

            // DL-21, DL-26, MEGA-R1: save sign-in for the link's host if typed, and check Mega once on save.
            string signUser = optSignInUserBox.Text.Trim();
            string signPass = optSignInPassBox.Password;
            string signTrouble = null;
            if (!string.IsNullOrEmpty(signUser) && !string.IsNullOrEmpty(signPass))
            {
                var hosts = ResolvedLink.SitesOf(links);
                if (hosts.Length > 1) { summary.Text = "These links are on several sites. Save a sign-in for each site in Settings, Downloads, Site sign-ins, or add them one site at a time."; found.Visibility = Visibility.Visible; return; }
                try
                {
                    if (hosts.Length == 1)
                    {
                        var (rev, back) = DownloadSignIns.SaveWithRollback(hosts[0], signUser, signPass, client);
                        signBack = back;
                        var checkedAccount = await DownloadSignIns.CheckAfterSaveAsync(hosts[0], rev, client, closed.Token);
                        if (closed.IsCancellationRequested) return;
                        signTrouble = DownloadSignIns.TroubleOf(checkedAccount);
                    }
                }
                catch (OperationCanceledException) when (closed.IsCancellationRequested) { return; }
                catch (System.ComponentModel.Win32Exception ex) { summary.Text = "Credential Manager refused the sign-in: " + ex.Message; found.Visibility = Visibility.Visible; return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { summary.Text = ex.Message; found.Visibility = Visibility.Visible; return; }
            }

            if (closed.IsCancellationRequested) return;
            string start = (optStartCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "now";
            Request = new(listId, links, folder, subfolders.Visibility == Visibility.Visible && subfolders.IsChecked == true,
                torBox.Visibility == Visibility.Visible && torBox.IsChecked == true, opts, selectedFiles, start, signTrouble);
            if (modal) DialogResult = true;
        }
        finally
        {
            if (Request == null && signBack != null)
            {
                try { signBack(); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) { }
            }
            adding = false;
            if (!closed.IsCancellationRequested)
            {
                if (Request == null && done && rows.Any(r => r.Take)) addButton.IsEnabled = true;
                addButton.Content = "Add";
            }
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
        else if (e.Key == Key.Enter && sender == passwordBox) _ = LookAsync(fresh: true);
        else if (e.Key == Key.Enter && (sender != linksBox && sender != optHeadersBox || Keyboard.Modifiers == ModifierKeys.Control)) _ = AddAsync();
    }

    /// file: a container to start with; list: one the service already works on (Click'n'Load), kept until the user decides.
    internal static DownloadAddRequest Ask(Window owner, string initialFolder, DownloadsClient client = null, string file = null, string list = null, string initialText = null)
    {
        var dialog = Make(owner, initialFolder, client ?? DownloadsClient.Shared, file, list, initialText);
        dialog.modal = true;
        return dialog.ShowDialog() == true ? dialog.Request : null;
    }

    static DownloadAddDialog Make(Window owner, string initialFolder, DownloadsClient client, string file, string list, string initialText = null)
    {
        var dialog = new DownloadAddDialog(owner, initialFolder, client);
        if (initialText != null) dialog.linksBox.Text = initialText;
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
    internal static DownloadAddDialog MakeForVerification(DownloadsClient client, string folder, string list = null, string file = null) => Make(null, folder, client, file, list);
    internal TextBox LinksForVerification => linksBox;
    internal TextBox PasswordForVerification => passwordBox;
    internal TextBox OutForVerification => optOutBox;
    internal TextBox HeadersForVerification => optHeadersBox;
    internal TextBox ChecksumForVerification => optChecksumBox;
    internal ComboBox StartForVerification => optStartCombo;
    internal DownloadLinkRow[] RowsForVerification => rows;
    internal string SummaryForVerification => summary.Text;
    internal bool DoneForVerification => done;
    internal CheckBox TorBoxForVerification => torBox;
    internal CheckBox SubfoldersForVerification => subfolders;
    internal Visibility PasswordRowForVerification => passwordRow.Visibility;
    internal Task LookForVerification() => LookAsync();
    internal TextBox SignInUserForVerification => optSignInUserBox;
    internal PasswordBox SignInPassForVerification => optSignInPassBox;
    internal void ShowForVerification(ResolvedList now) { Show(now); done = true; Count(); }
    internal TextBox SearchForVerification => search;
    internal ListView ListForVerification => list;
    internal Button AgainForVerification => lookAgain;
    internal bool? AllForVerification { get => all.IsChecked; set { all.IsChecked = value; all.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); } }
    internal Task AddForVerification() => AddAsync();
#endif
}
