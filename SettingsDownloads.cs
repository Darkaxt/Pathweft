using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FileExplorer;

// DL-04: Settings > Services > Downloads. Switch on/off (starts/stops the service and HKCU Run entry)
// and ThermalsChoice-style rows mirrored to <profile>\downloads\settings.json.
public partial class SettingsWindow
{
    bool downloadsBuilding;
    internal DownloadsClient ServicesDownloads = DownloadsClient.Shared;
    CheckBox downloadsEnableBox, downloadsByparrBox, downloadsAgentBox;
    StackPanel downloadsOptionsPanel, downloadsByparrRow, downloadsAgentRow;
    TextBox downloadsDirBox, downloadsByparrUrlBox, downloadsAgentDirBox;
    ComboBox downloadsConcurrentBox, downloadsConnectionsBox, downloadsDownLimitBox, downloadsUpLimitBox, downloadsSeedingBox;
    ItemsControl downloadsChips;

    static readonly (string Text, int Value)[] SpeedLimitChoices =
    [
        ("No limit", 0), ("256 KB/s", 256), ("512 KB/s", 512), ("1 MB/s", 1024),
        ("2 MB/s", 2048), ("5 MB/s", 5120), ("10 MB/s", 10240), ("25 MB/s", 25600),
        ("50 MB/s", 51200), ("100 MB/s", 102400)
    ];

    static readonly (string Text, string Value)[] SeedingChoices =
    [
        ("Don't seed", "none"), ("Until ratio 1.0", "ratio1"), ("For 1 hour", "hour1")
    ];

    void BuildDownloadsSettings()
    {
        if (ServicesDownloadsPane.Children.Count > 0) return;
        downloadsEnableBox = new CheckBox { Content = "Downloads service", Margin = new Thickness(0, 2, 0, 6) };
        AutomationProperties.SetName(downloadsEnableBox, "Enable Downloads service");
        downloadsEnableBox.Click += DownloadsEnable_Click;
        ServicesDownloadsPane.Children.Add(downloadsEnableBox);

        downloadsChips = new ItemsControl { Margin = new Thickness(0, 0, 0, 6) };
        downloadsChips.ItemTemplate = TryFindResource("ServiceChipTemplate") as DataTemplate;
        downloadsChips.ItemsPanel = TryFindResource("ServiceChipPanel") as ItemsPanelTemplate;
        AutomationProperties.SetName(downloadsChips, "Downloads service state");
        ServicesDownloadsPane.Children.Add(downloadsChips);

        downloadsOptionsPanel = new StackPanel { Visibility = Visibility.Collapsed };
        ServicesDownloadsPane.Children.Add(downloadsOptionsPanel);

        // Download folder row with Browse button
        var dirRow = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        // The text fields use the settings' field look (AuxiliaryText) and take the row's remaining width.
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dirRow.Children.Add(new TextBlock { Text = "Download folder", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        downloadsDirBox = new TextBox { VerticalContentAlignment = VerticalAlignment.Center };
        downloadsDirBox.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(downloadsDirBox, "Download folder");
        downloadsDirBox.LostFocus += (_, _) => SaveDownloadsSettings();
        Grid.SetColumn(downloadsDirBox, 1);
        dirRow.Children.Add(downloadsDirBox);
        var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
        browse.SetResourceReference(StyleProperty, "Tab");
        browse.Click += DownloadsBrowse_Click;
        Grid.SetColumn(browse, 2);
        dirRow.Children.Add(browse);
        downloadsOptionsPanel.Children.Add(dirRow);

        downloadsConcurrentBox = DownloadsIntChoice("Simultaneous downloads", Enumerable.Range(1, 16).Select(n => (n.ToString(CultureInfo.InvariantCulture), n)).ToArray());
        downloadsConnectionsBox = DownloadsIntChoice("Connections per server", Enumerable.Range(1, 16).Select(n => (n.ToString(CultureInfo.InvariantCulture), n)).ToArray());
        downloadsDownLimitBox = DownloadsIntChoice("Global download limit", SpeedLimitChoices);
        downloadsUpLimitBox = DownloadsIntChoice("Global upload limit", SpeedLimitChoices);
        downloadsSeedingBox = DownloadsStringChoice("BitTorrent seeding", SeedingChoices);

        downloadsByparrBox = new CheckBox { Content = "Byparr", Margin = new Thickness(0, 8, 0, 4) };
        AutomationProperties.SetName(downloadsByparrBox, "Enable Byparr");
        downloadsByparrBox.Click += (_, _) => { UpdateDownloadsVisibility(); SaveDownloadsSettings(); };
        downloadsOptionsPanel.Children.Add(downloadsByparrBox);

        downloadsByparrRow = new StackPanel { Visibility = Visibility.Collapsed };
        var urlRow = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlRow.Children.Add(new TextBlock { Text = "Byparr address", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        downloadsByparrUrlBox = new TextBox { VerticalContentAlignment = VerticalAlignment.Center, Tag = "http://localhost:8191" };
        downloadsByparrUrlBox.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(downloadsByparrUrlBox, "Byparr address");
        downloadsByparrUrlBox.LostFocus += (_, _) => SaveDownloadsSettings();
        Grid.SetColumn(downloadsByparrUrlBox, 1);
        urlRow.Children.Add(downloadsByparrUrlBox);
        downloadsByparrRow.Children.Add(urlRow);
        downloadsOptionsPanel.Children.Add(downloadsByparrRow);

        BuildDownloadsLinks();

        // DL-11: Agent downloads switch (off by default) and folder row with Browse button.
        downloadsAgentBox = new CheckBox { Content = "Agent downloads", Margin = new Thickness(0, 8, 0, 4) };
        AutomationProperties.SetName(downloadsAgentBox, "Enable agent downloads");
        downloadsAgentBox.Click += (_, _) => { UpdateDownloadsVisibility(); SaveDownloadsSettings(); };
        downloadsOptionsPanel.Children.Add(downloadsAgentBox);

        downloadsAgentRow = new StackPanel { Visibility = Visibility.Collapsed };
        var agentRow = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        agentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        agentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        agentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        agentRow.Children.Add(new TextBlock { Text = "Agent folder", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        downloadsAgentDirBox = new TextBox { VerticalContentAlignment = VerticalAlignment.Center };
        downloadsAgentDirBox.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(downloadsAgentDirBox, "Agent folder");
        downloadsAgentDirBox.LostFocus += (_, _) => SaveDownloadsSettings();
        Grid.SetColumn(downloadsAgentDirBox, 1);
        agentRow.Children.Add(downloadsAgentDirBox);
        var agentBrowse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
        agentBrowse.SetResourceReference(StyleProperty, "Tab");
        agentBrowse.Click += DownloadsAgentBrowse_Click;
        Grid.SetColumn(agentBrowse, 2);
        agentRow.Children.Add(agentBrowse);
        downloadsAgentRow.Children.Add(agentRow);
        downloadsOptionsPanel.Children.Add(downloadsAgentRow);
    }

    ComboBox DownloadsIntChoice(string label, (string Text, int Value)[] options)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var combo = new ComboBox { DisplayMemberPath = "Text" };
        combo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(combo, label);
        foreach (var o in options) combo.Items.Add(new StartMenuChoice(o.Text, o.Value));
        combo.SelectionChanged += (_, _) => SaveDownloadsSettings();
        Grid.SetColumn(combo, 1);
        row.Children.Add(combo);
        downloadsOptionsPanel.Children.Add(row);
        return combo;
    }

    ComboBox DownloadsStringChoice(string label, (string Text, string Value)[] options)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var combo = new ComboBox { DisplayMemberPath = "Text" };
        combo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(combo, label);
        foreach (var o in options) combo.Items.Add(new KeyValuePair<string, string>(o.Value, o.Text));
        combo.DisplayMemberPath = "Value";
        combo.SelectionChanged += (_, _) => SaveDownloadsSettings();
        Grid.SetColumn(combo, 1);
        row.Children.Add(combo);
        downloadsOptionsPanel.Children.Add(row);
        return combo;
    }

    void ShowDownloadsSettings()
    {
        BuildDownloadsSettings();
        downloadsBuilding = true;
        try
        {
            var s = ServicesDownloads.ReadSettings();
            downloadsEnableBox.IsChecked = ServicesDownloads.Enabled;
            downloadsDirBox.Text = s.Dir;
            SelectInt(downloadsConcurrentBox, s.MaxConcurrent);
            SelectInt(downloadsConnectionsBox, s.ConnectionsPerServer);
            SelectInt(downloadsDownLimitBox, s.MaxDownloadKbps, allowCustomKbps: true);
            SelectInt(downloadsUpLimitBox, s.MaxUploadKbps, allowCustomKbps: true);
            downloadsSeedingBox.SelectedItem = downloadsSeedingBox.Items.Cast<KeyValuePair<string, string>>().FirstOrDefault(x => x.Key == s.Seeding);
            if (downloadsSeedingBox.SelectedIndex < 0) downloadsSeedingBox.SelectedIndex = 0;
            downloadsByparrBox.IsChecked = s.Byparr.Enabled;
            downloadsByparrUrlBox.Text = s.Byparr.Url;
            downloadsAgentBox.IsChecked = s.Agent?.Enabled == true;
            downloadsAgentDirBox.Text = DownloadsAgent.EffectiveDir(s);
            ShowDownloadsLinks(s);
            UpdateDownloadsVisibility();
        }
        finally { downloadsBuilding = false; }
    }

    static void SelectInt(ComboBox combo, int value, bool allowCustomKbps = false)
    {
        var match = combo.Items.Cast<StartMenuChoice>().FirstOrDefault(c => c.Value == value);
        if (match == null && allowCustomKbps && value > 0)
        {
            match = new StartMenuChoice($"{value.ToString("N0", CultureInfo.CurrentCulture)} KB/s", value);
            combo.Items.Add(match);
        }
        combo.SelectedItem = match ?? combo.Items[0];
    }

    void UpdateDownloadsVisibility()
    {
        bool on = downloadsEnableBox.IsChecked == true;
        downloadsOptionsPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        downloadsByparrRow.Visibility = on && downloadsByparrBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        downloadsTorBoxPanel.Visibility = on && downloadsTorBoxBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        downloadsAgentRow.Visibility = on && downloadsAgentBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void SaveDownloadsSettings()
    {
        if (downloadsBuilding) return;
        var s = new DownloadsSettings
        {
            Dir = string.IsNullOrWhiteSpace(downloadsDirBox.Text) ? DownloadsSettings.DefaultDir() : downloadsDirBox.Text.Trim(),
            MaxConcurrent = downloadsConcurrentBox.SelectedItem is StartMenuChoice mc ? mc.Value : 5,
            ConnectionsPerServer = downloadsConnectionsBox.SelectedItem is StartMenuChoice cs ? cs.Value : 8,
            MaxDownloadKbps = downloadsDownLimitBox.SelectedItem is StartMenuChoice dl ? dl.Value : 0,
            MaxUploadKbps = downloadsUpLimitBox.SelectedItem is StartMenuChoice ul ? ul.Value : 0,
            Seeding = downloadsSeedingBox.SelectedItem is KeyValuePair<string, string> sd ? sd.Key : "none",
            Byparr = new DownloadsByparrSettings
            {
                Enabled = downloadsByparrBox.IsChecked == true,
                Url = string.IsNullOrWhiteSpace(downloadsByparrUrlBox.Text) ? "http://localhost:8191" : downloadsByparrUrlBox.Text.Trim()
            },
            TorBox = new() { Enabled = downloadsTorBoxBox.IsChecked == true, Use = downloadsTorBoxUse.SelectedItem is KeyValuePair<string, string> use ? use.Key : "both" },
            ClickNLoad = new() { Enabled = downloadsClickBox.IsChecked == true },
            Agent = new DownloadsAgentSettings
            {
                Enabled = downloadsAgentBox.IsChecked == true,
                // The default stays empty, so it moves with the download folder.
                Dir = downloadsAgentDirBox.Text?.Trim() is { Length: > 0 } agentDir
                    && !agentDir.Equals(DownloadsAgent.EffectiveDir(new() { Dir = downloadsDirBox.Text }), StringComparison.OrdinalIgnoreCase) ? agentDir : ""
            }
        };
        // #228: a failed save is shown on the service row, not swallowed.
        string before = downloadsProblem;
        try { ServicesDownloads.WriteSettings(s); if (downloadsProblem?.StartsWith("Settings not saved", StringComparison.Ordinal) == true) downloadsProblem = null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { downloadsProblem = "Settings not saved: " + ex.Message; }
        if (downloadsProblem != before) _ = RefreshDownloadsChips();
    }

    string downloadsProblem;

    async void DownloadsEnable_Click(object sender, RoutedEventArgs e)
    {
        bool on = downloadsEnableBox.IsChecked == true;
        UpdateDownloadsVisibility();
        downloadsEnableBox.IsEnabled = false;
        try
        {
            if (on) SaveDownloadsSettings();
            // #219: a failed start, stop or sign-in entry is shown on the service row.
            if (!await ServicesDownloads.SetEnabledAsync(on))
                downloadsProblem = ServicesDownloads.LastError ?? (on ? "The downloads service did not start." : "The downloads service did not stop.");
            else if (downloadsProblem?.StartsWith("Settings not saved", StringComparison.Ordinal) != true) downloadsProblem = null;
            await RefreshDownloadsService();
        }
        finally { downloadsEnableBox.IsEnabled = true; }
    }

    void DownloadsBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose download folder", InitialDirectory = Directory.Exists(downloadsDirBox.Text) ? downloadsDirBox.Text : DownloadsSettings.DefaultDir() };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            downloadsDirBox.Text = dialog.FolderName;
            SaveDownloadsSettings();
        }
    }

    void DownloadsAgentBrowse_Click(object sender, RoutedEventArgs e)
    {
        string fallback = Directory.Exists(downloadsDirBox.Text) ? downloadsDirBox.Text : DownloadsSettings.DefaultDir();
        var dialog = new OpenFolderDialog { Title = "Choose agent download folder", InitialDirectory = Directory.Exists(downloadsAgentDirBox.Text) ? downloadsAgentDirBox.Text : fallback };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            downloadsAgentDirBox.Text = dialog.FolderName;
            SaveDownloadsSettings();
        }
    }

    internal async Task RefreshDownloadsService()
    {
        ShowDownloadsSettings();
        await RefreshDownloadsChips();
    }

    async Task RefreshDownloadsChips()
    {
        bool on = ServicesDownloads.Enabled;
        var chips = new List<ServiceChip>();
        if (!on) chips.Add(new("Off", ServiceBrush("Muted")));
        else
        {
            bool alive = await ServicesDownloads.IsAliveAsync();
            var rpc = ServicesDownloads.ReadRpcInfo();
            chips.Add(new(alive ? "Running" : "Stopped", ServiceBrush(alive ? "Accent" : "RiskHigh")));
            if (alive && rpc is { Engine.Length: > 0 }) chips.Add(new(rpc.Value.Engine, null));
            if (alive && ServicesDownloads.ReadSettings().ClickNLoad.Enabled)
            {
                await ServicesDownloads.ListAllPagedAsync(allowRestart: false); // brings Click'n'Load's state
                if (ServicesDownloads.ClickNLoadProblem is { } busy) chips.Add(new(busy, ServiceBrush("RiskHigh")));
            }
        }
        if (!string.IsNullOrEmpty(downloadsProblem)) chips.Add(new(downloadsProblem, ServiceBrush("RiskHigh")));
        downloadsChips.ItemsSource = chips;
    }

#if DEBUG
    internal CheckBox DownloadsEnableForVerification => downloadsEnableBox;
    internal StackPanel DownloadsOptionsForVerification => downloadsOptionsPanel;
    internal StackPanel DownloadsByparrRowForVerification => downloadsByparrRow;
    internal CheckBox DownloadsAgentForVerification => downloadsAgentBox;
    internal StackPanel DownloadsAgentRowForVerification => downloadsAgentRow;
#endif
}
