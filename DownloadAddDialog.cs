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
    Dictionary<string, string> Options = null, Dictionary<string, int[]> Files = null, string Start = "now")
{
    internal async Task<DownloadAddResult> AddAsync(DownloadsClient client)
    {
        try { return await client.AddResolvedAsync(ListId, Links, Folder, Subfolders, TorBox, options: Options, files: Files, start: Start); }
        catch (DownloadUncertainOutcomeException ex) { return new(Links.Length, [], [("", ex.Message)], true, 0); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { return new(Links.Length, [], [("", ex.Message)], false, 0); }
    }
}

/// A row of the Add box's list (either one link, or one file inside a multi-file torrent/metalink).
internal sealed class DownloadLinkRow(ResolvedLink link, ResolvedTorrentFile torrentFile = null) : INotifyPropertyChanged
{
    internal ResolvedLink Link => link;
    internal ResolvedTorrentFile TorrentFile => torrentFile;
    /// Gone, or no file: its State says why, and it cannot be chosen.
    public bool CanTake => link.Wanted;
    bool take = link.Wanted;
    public bool Take { get => take; set { if (take == value) return; take = value; PropertyChanged?.Invoke(this, new(nameof(Take))); } }
    public string Name => torrentFile != null ? torrentFile.Path : link.ShownName;
    public long? EffectiveSize => torrentFile != null ? torrentFile.Size : link.Size;
    public string SizeText => EffectiveSize is { } s ? MainWindow.Fmt(s) : "";
    public string Host => link.Host ?? "";
    public string Package => torrentFile != null ? (link.Name ?? link.Package ?? "Torrent") : (link.Package ?? "Links");
    public string StateText => link switch
    {
        { LooksAgain: { } at } => $"{link.Detail}, looks again at {at:t}",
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
    readonly CheckBox all = new() { Content = "All", Margin = new Thickness(0, 0, 0, 6) };
    readonly CheckBox subfolders = new() { Content = "A folder for each package", Margin = new Thickness(0, 8, 0, 0) };
    readonly CheckBox torBox = new() { Content = "Through TorBox", IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };
    readonly StackPanel found = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
    readonly DockPanel passwordRow = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(600) };
    /// HOST-17: for links whose list the service gets later.
    readonly DispatcherTimer waits = new();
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

        BuildOptionsPart(panel);
        scroll.Content = panel;
        outer.Children.Add(scroll);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "Cancel", Margin = new Thickness(0, 0, 6, 0) };
        cancel.SetResourceReference(StyleProperty, "AuxiliaryAction");
        cancel.Click += (_, _) => Close();
        addButton = new Button { Content = "Add", Tag = "on", IsEnabled = false };
        addButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        addButton.Click += (_, _) => _ = AddAsync();
        buttons.Children.Add(cancel);
        buttons.Children.Add(addButton);
        Grid.SetRow(buttons, 1);
        outer.Children.Add(buttons);

        var root = new Grid { Background = MainWindow.Tint(), Children = { outer } };
        Content = root;
        AuxiliaryWindows.Prepare(this, root);
        settle.Tick += (_, _) => { settle.Stop(); _ = LookAsync(); };
        waits.Tick += (_, _) => _ = ReadAgainAsync();
        Closed += (_, _) =>
        {
            settle.Stop();
            waits.Stop();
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

    // DL-26: closed Options section
    void BuildOptionsPart(StackPanel panel)
    {
        optionsToggle = new Button { Content = "Options ▸", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        optionsToggle.SetResourceReference(StyleProperty, "Ghost");
        AutomationProperties.SetName(optionsToggle, "Download options");
        optionsToggle.Click += (_, _) =>
        {
            bool open = optionsBody.Visibility != Visibility.Visible;
            optionsBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            optionsToggle.Content = open ? "Options ▾" : "Options ▸";
        };
        panel.Children.Add(optionsToggle);

        optOutBox = AddOptField("File name (single link)", "File name");
        optConnBox = AddOptField("Connections per server", "Connections", "1–16");
        optSpeedBox = AddOptField("Speed limit (KB/s)", "Speed limit", "0 = unlimited");
        optRefererBox = AddOptField("Referer", "Referer");
        optUaBox = AddOptField("User agent", "User agent");
        optCookiesBox = AddOptField("Cookies", "Cookies", "name=value; name2=value2");
        optHeadersBox = AddOptField("More headers (one per line)", "More headers", multiline: true);
        optSignInUserBox = AddOptField("Sign-in user name", "Sign-in user name");

        var passGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        passGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        passGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var passLbl = Label("Sign-in password");
        passLbl.VerticalAlignment = VerticalAlignment.Center;
        passLbl.Margin = new Thickness(2, 0, 8, 0);
        passGrid.Children.Add(passLbl);
        optSignInPassBox = new PasswordBox { VerticalContentAlignment = VerticalAlignment.Center };
        optSignInPassBox.SetResourceReference(StyleProperty, "SettingsSecret");
        AutomationProperties.SetName(optSignInPassBox, "Sign-in password");
        Grid.SetColumn(optSignInPassBox, 1);
        passGrid.Children.Add(optSignInPassBox);
        optionsBody.Children.Add(passGrid);

        optChecksumBox = AddOptField("Checksum", "Checksum", "MD5, SHA-1, SHA-256 or SHA-512 hex");

        var startGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        startGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        startGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var startLbl = Label("Start");
        startLbl.VerticalAlignment = VerticalAlignment.Center;
        startLbl.Margin = new Thickness(2, 0, 8, 0);
        startGrid.Children.Add(startLbl);
        optStartCombo = new ComboBox();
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
        check.SetBinding(IsEnabledProperty, new Binding(nameof(DownloadLinkRow.CanTake)));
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
            foreach (var r in rows) r.Take = on && r.CanTake;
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
        WaitForLists();
    }

    void WaitForLists()
    {
        waits.Stop();
        if (rows.Select(r => r.Link.LooksAgain).Min() is not { } at) return;
        // The service asks its site at that time; a moment later there is something to read. Never longer than an hour, as the clock may be set.
        double seconds = Math.Clamp((at - DateTime.Now).TotalSeconds + 3, 3, 3600);
        waits.Interval = TimeSpan.FromSeconds(seconds);
        waits.Start();
    }

    async Task ReadAgainAsync()
    {
        waits.Stop();
        string id = listId;
        if (id == null || !done) return; // a new look sets its own time
        try
        {
            var list = adding ? null : await client.ResolveStatusAsync(id);
            if (id != listId || !done || Request != null) return;
            if (list != null && !adding && !list.Links.SequenceEqual(progress.Links)) Show(list);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { summary.Text = ex.Message; return; }
        WaitForLists();
    }

    void Show(ResolvedList now)
    {
        var chosen = new Dictionary<(string, string, int), bool>();
        foreach (var r in rows.Where(r => r.CanTake)) chosen[(r.Link.Url, r.Name, r.TorrentFile?.Index ?? 0)] = r.Take;

        var built = new List<DownloadLinkRow>();
        foreach (var l in now.Links)
        {
            if (l.Files is { Length: > 1 } tf)
                foreach (var f in tf) built.Add(new DownloadLinkRow(l, f));
            else
                built.Add(new DownloadLinkRow(l));
        }
        rows = built.ToArray();
        foreach (var r in rows)
        {
            if (chosen.TryGetValue((r.Link.Url, r.Name, r.TorrentFile?.Index ?? 0), out bool take) && r.CanTake) r.Take = take;
            r.PropertyChanged += (_, _) => { if (!showing) Count(); };
        }
        var view = new ListCollectionView(rows);
        if (rows.Any(r => r.Link.Package != null || r.TorrentFile != null)) view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DownloadLinkRow.Package)));
        list.ItemsSource = view;
        list.Visibility = all.Visibility = rows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        found.Visibility = Visibility.Visible;
        progress = now;
        subfolders.Visibility = rows.Any(r => r.Link.Package != null) ? Visibility.Visible : Visibility.Collapsed;
        torBox.Visibility = rows.Any(r => r.Link.TorBox != "no") ? Visibility.Visible : Visibility.Collapsed;
        passwordRow.Visibility = now.Done && (now.NeedsPassword || now.Links.Any(l => l.NotAFile)) ? Visibility.Visible : Visibility.Collapsed;
        Count();
    }
    ResolvedList progress;

    void Count()
    {
        var taken = rows.Where(r => r.Take).ToArray();
        var distinctLinks = ResolvedLink.FilesOf(taken.Select(r => r.Link).DistinctBy(l => l.Id));
        optOutBox.IsEnabled = distinctLinks.Length == 1 && distinctLinks[0].Kind is not ("torrent" or "magnet" or "metalink");
        addButton.IsEnabled = !adding && (!done && HasInput || taken.Length > 0);
        addButton.Content = adding ? "Checking…" : "Add";
        all.IsChecked = rows.Length > 0 && taken.Length > 0 && taken.Length == rows.Count(r => r.CanTake);
        if (progress == null) return;
        var one = ResolvedLink.FilesOf(taken, r => r.Link).ToArray();
        long bytes = one.Sum(r => r.EffectiveSize ?? 0);
        int mirrors = taken.Length - one.Length;
        string files = (one.Length == 1 ? "1 file" : $"{one.Length:N0} files") + (mirrors == 0 ? "" : mirrors == 1 ? " with 1 mirror" : $" with {mirrors:N0} mirrors");
        summary.Text = !progress.Done && !done ? $"Looking… {progress.Checked:N0} of {progress.Total:N0} checked"
            : rows.Length == 0 ? progress.Note ?? "No links found"
            : files + " chosen" + (bytes > 0 ? ", " + MainWindow.Fmt(bytes) : "") + (progress.Note == null ? "" : ". " + progress.Note);
    }

    bool HasInput => !string.IsNullOrWhiteSpace(linksBox.Text) || Files.Length > 0;

    internal static string ParseChecksumOption(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        if (s.Contains('=')) return s;
        string hex = s.Replace(" ", "").Replace("-", "");
        if (!hex.All(Uri.IsHexDigit)) return null;
        string algo = hex.Length switch { 32 => "md5", 40 => "sha-1", 64 => "sha-256", 128 => "sha-512", _ => null };
        return algo == null ? null : $"{algo}={hex.ToLowerInvariant()}";
    }

    Dictionary<string, string> BuildOptions(int distinctLinks, out string error)
    {
        error = null;
        var opts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (distinctLinks == 1 && !string.IsNullOrWhiteSpace(optOutBox.Text))
            opts["out"] = optOutBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(optConnBox.Text))
        {
            string conn = optConnBox.Text.Trim();
            opts["max-connection-per-server"] = conn;
            opts["split"] = conn;
        }
        if (!string.IsNullOrWhiteSpace(optSpeedBox.Text))
        {
            string sp = optSpeedBox.Text.Trim();
            if (int.TryParse(sp, NumberStyles.Integer, CultureInfo.InvariantCulture, out int kbps) && kbps >= 0)
                opts["max-download-limit"] = kbps == 0 ? "0" : $"{kbps}K";
            else
                opts["max-download-limit"] = sp;
        }
        if (!string.IsNullOrWhiteSpace(optRefererBox.Text)) opts["referer"] = optRefererBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(optUaBox.Text)) opts["user-agent"] = optUaBox.Text.Trim();

        var headers = new List<string>();
        if (!string.IsNullOrWhiteSpace(optCookiesBox.Text))
            headers.Add("Cookie: " + optCookiesBox.Text.Trim());
        if (!string.IsNullOrWhiteSpace(optHeadersBox.Text))
            foreach (string line in optHeadersBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                if (!string.IsNullOrWhiteSpace(line)) headers.Add(line.Trim());
        if (headers.Count > 0) opts["header"] = string.Join("\n", headers);

        if (!string.IsNullOrWhiteSpace(optChecksumBox.Text))
        {
            string cs = ParseChecksumOption(optChecksumBox.Text);
            if (cs == null) { error = "Checksum must be a valid MD5, SHA-1, SHA-256 or SHA-512 hex value."; return null; }
            opts["checksum"] = cs;
        }
        return opts.Count > 0 ? opts : null;
    }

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
            var takenRows = rows.Where(r => r.Take).ToArray();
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

            // DL-21, DL-26: save sign-in for the link's host if typed.
            string signUser = optSignInUserBox.Text.Trim();
            string signPass = optSignInPassBox.Password;
            if (!string.IsNullOrEmpty(signUser) && !string.IsNullOrEmpty(signPass))
            {
                var hosts = links.Select(l => Uri.TryCreate(l.Url, UriKind.Absolute, out var u) ? u.Host : l.Host).Where(h => !string.IsNullOrWhiteSpace(h)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (hosts.Length > 1) { summary.Text = "These links are on several sites. Save a sign-in for each site in Settings, Downloads, Site sign-ins, or add them one site at a time."; found.Visibility = Visibility.Visible; return; }
                try { if (hosts.Length == 1) DownloadSignIns.Save(hosts[0], signUser, signPass, client); }
                catch (System.ComponentModel.Win32Exception ex) { summary.Text = "Credential Manager refused the sign-in: " + ex.Message; found.Visibility = Visibility.Visible; return; }
            }

            string start = (optStartCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "now";
            Request = new(listId, links, folder, subfolders.Visibility == Visibility.Visible && subfolders.IsChecked == true,
                torBox.Visibility == Visibility.Visible && torBox.IsChecked == true, opts, selectedFiles, start);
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
    internal void ShowForVerification(ResolvedList now) { Show(now); done = true; Count(); WaitForLists(); }
    internal bool WaitsForVerification => waits.IsEnabled;
    internal bool? AllForVerification { get => all.IsChecked; set { all.IsChecked = value; all.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); } }
    internal Task AddForVerification() => AddAsync();
#endif
}
