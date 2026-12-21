using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace FileExplorer;

// DL-10: single Add dialog shared by New > Download… and Network > Downloads > Add.
internal sealed record DownloadAddRequest(string[] Urls, string TorrentPath, string Folder)
{
    /// Adds every link and the torrent into Folder (null: the Settings folder), starting the service when it is not running.
    internal async Task<(int Added, List<string> Errors)> AddAsync(DownloadsClient client)
    {
        if (!client.Enabled) return (0, ["Downloads is off"]);
        if (!await client.IsAliveAsync() && !await client.StartAsync()) return (0, [client.LastError ?? "Could not start the downloads service"]);
        var options = string.IsNullOrWhiteSpace(Folder) ? null : new Dictionary<string, string> { ["dir"] = Folder };
        int added = 0;
        var errors = new List<string>();
        async Task Add(Func<Task<string>> add)
        {
            try
            {
                if (!string.IsNullOrEmpty(await add())) added++;
                else errors.Add(client.LastError ?? "failed");
            }
            catch (Exception ex) when (ex is DownloadUncertainOutcomeException or InvalidOperationException or IOException or ArgumentException) { errors.Add(ex.Message); }
        }
        foreach (string url in Urls ?? []) await Add(() => client.AddUriAsync(url, options));
        if (!string.IsNullOrWhiteSpace(TorrentPath)) await Add(() => client.AddTorrentFileAsync(TorrentPath, options));
        if (added > 0) DownloadProgressWatcher.NotifyChanged();
        return (added, errors);
    }
}

internal sealed class DownloadAddDialog : Window
{
    readonly TextBox linksBox, torrentBox, folderBox;
    readonly Button addButton;

    DownloadAddDialog(Window owner, string initialFolder)
    {
        Owner = owner;
        Title = "Add download";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Background = System.Windows.Media.Brushes.Transparent;
        Foreground = MainWindow.Hex("#E8EEF6");
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 12;
#if DEBUG
        HiddenTrialPresentation.Prepare(this);
#endif
        SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(this);

        var panel = new StackPanel { Margin = (Thickness)Application.Current.FindResource("AuxiliaryMargin") };

        panel.Children.Add(Label("Links or magnet URIs (one per line)"));
        linksBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MinHeight = 84,
            MaxHeight = 180,
            VerticalContentAlignment = VerticalAlignment.Top,
            FontSize = 13
        };
        linksBox.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(linksBox, "Links or magnet URIs");
        linksBox.KeyDown += Box_KeyDown;
        panel.Children.Add(linksBox);

        panel.Children.Add(Label("Torrent or metalink file", top: 10));
        var torrentRow = new Grid();
        torrentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        torrentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        torrentBox = new TextBox { VerticalContentAlignment = VerticalAlignment.Center };
        torrentBox.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(torrentBox, "Torrent or metalink file");
        torrentBox.KeyDown += Box_KeyDown;
        torrentRow.Children.Add(torrentBox);
        var browseTorrent = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
        browseTorrent.SetResourceReference(StyleProperty, "AuxiliaryAction");
        browseTorrent.Click += (_, _) => PickTorrent();
        Grid.SetColumn(browseTorrent, 1);
        torrentRow.Children.Add(browseTorrent);
        panel.Children.Add(torrentRow);

        panel.Children.Add(Label("Save into folder", top: 10));
        var folderRow = new Grid();
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        folderBox = new TextBox { Text = initialFolder ?? "", VerticalContentAlignment = VerticalAlignment.Center };
        folderBox.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(folderBox, "Save into folder");
        folderBox.KeyDown += Box_KeyDown;
        folderRow.Children.Add(folderBox);
        var browseFolder = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
        browseFolder.SetResourceReference(StyleProperty, "AuxiliaryAction");
        browseFolder.Click += (_, _) => PickFolder();
        Grid.SetColumn(browseFolder, 1);
        folderRow.Children.Add(browseFolder);
        panel.Children.Add(folderRow);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = new Button { Content = "Cancel", Margin = new Thickness(0, 0, 6, 0) };
        cancel.SetResourceReference(StyleProperty, "AuxiliaryAction");
        cancel.Click += (_, _) => Close();
        addButton = new Button { Content = "Add", Tag = "on" };
        addButton.SetResourceReference(StyleProperty, "AuxiliaryAction");
        addButton.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(addButton);
        panel.Children.Add(buttons);

        var root = new Grid { Background = MainWindow.Tint(), Children = { panel } };
        Content = root;
        AuxiliaryWindows.Prepare(this, root);
        Loaded += (_, _) =>
        {
#if DEBUG
            if (!HiddenTrialPresentation.SuppressFocus(this))
#endif
                linksBox.Focus();
        };
    }

    static TextBlock Label(string text, double top = 0)
    {
        var tb = new TextBlock { Text = text, Margin = new Thickness(2, top, 0, 6) };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        return tb;
    }

    void PickTorrent()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose torrent or metalink",
            Filter = "Torrent & Metalink (*.torrent;*.metalink;*.meta4)|*.torrent;*.metalink;*.meta4|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FileName))
            torrentBox.Text = dlg.FileName;
    }

    void PickFolder()
    {
        string initial = Directory.Exists(folderBox.Text) ? folderBox.Text : DownloadsSettings.DefaultDir();
        var dlg = new OpenFolderDialog { Title = "Choose download folder", InitialDirectory = initial };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            folderBox.Text = dlg.FolderName;
    }

    void Box_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.Enter && (sender != linksBox || Keyboard.Modifiers == ModifierKeys.Control))
            DialogResult = true;
    }

    internal static DownloadAddRequest Ask(Window owner, string initialFolder)
    {
        var dialog = new DownloadAddDialog(owner, initialFolder);
        if (dialog.ShowDialog() != true) return null;
        string[] urls = dialog.linksBox.Text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string torrent = string.IsNullOrWhiteSpace(dialog.torrentBox.Text) ? null : dialog.torrentBox.Text.Trim();
        string folder = string.IsNullOrWhiteSpace(dialog.folderBox.Text) ? null : dialog.folderBox.Text.Trim();
        if (urls.Length == 0 && torrent == null) return null;
        return new DownloadAddRequest(urls, torrent, folder);
    }
}
