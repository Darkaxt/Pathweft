using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;

namespace FileExplorer;

// DL-18, DL-20, DL-21, DL-27, DL-28, DL-29: headed sections of the Downloads settings page.
internal sealed partial class DownloadsSettingsView
{
    // Folders
    TextBox dirBox;
    CheckBox foldersByTypeBox;
    StackPanel foldersByTypePanel, folderRulesRows;
    List<DownloadsFolderRule> folderRules = [];

    // Transfers
    ComboBox concurrentBox, connectionsBox, smallestPartBox, existsBox;
    TextBox triesBox, retryWaitBox, timeoutBox, lowestSpeedBox;
    CheckBox remoteTimeBox;

    // Speed + Schedule
    ComboBox downLimitCombo, upLimitCombo;
    TextBox downLimitCustom, upLimitCustom, perDownLimitBox, perUpLimitBox;
    CheckBox scheduleBox;
    StackPanel schedulePanel;
    readonly ToggleButton[] scheduleDays = new ToggleButton[7];
    TextBox scheduleFromBox, scheduleToBox, scheduleDownBox, scheduleUpBox;

    // BitTorrent
    ComboBox seedingBox, encryptionBox;
    StackPanel seedingLimitRow;
    TextBox seedRatioBox, seedMinutesBox, btPeersBox, btPortsBox, dhtPortBox, btTrackersBox;
    CheckBox dhtBox, dht6Box, pexBox, lpdBox, utpBox, magnetFilesBox;

    // Connection
    CheckBox proxyBox;
    StackPanel proxyPanel;
    TextBox proxyAddressBox, proxyUserBox, proxyBypassBox, userAgentBox;
    PasswordBox proxyPasswordBox;
    TextBlock proxyPasswordStatus;

    // Links
    CheckBox byparrBox;
    StackPanel byparrPanel;
    TextBox byparrUrlBox;
    DownloadsLinksPanel linksPanel;

    // Site sign-ins
    StackPanel sitesListPanel;
    List<DownloadsSiteSignIn> sitesList = [];

    // When finished (Unpack)
    CheckBox unpackBox, unpackRecycleBox;

    // Agent downloads
    CheckBox agentBox;
    StackPanel agentPanel;
    TextBox agentDirBox;

    void BuildFoldersSection()
    {
        SectionHeading("Folders");
        dirBox = MakeTextBox("Download folder", DownloadsSettings.DefaultDir(), SaveMainSettings);
        var dirRow = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dirRow.Children.Add(new TextBlock { Text = "Download folder", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        Grid.SetColumn(dirBox, 1); dirRow.Children.Add(dirBox);
        var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
        browse.SetResourceReference(StyleProperty, "Tab");
        browse.Click += (_, _) =>
        {
            var d = new OpenFolderDialog { Title = "Choose download folder", InitialDirectory = Directory.Exists(dirBox.Text) ? dirBox.Text : DownloadsSettings.DefaultDir() };
            if (d.ShowDialog(window) == true && !string.IsNullOrWhiteSpace(d.FolderName)) { dirBox.Text = d.FolderName; SaveMainSettings(); }
        };
        Grid.SetColumn(browse, 2); dirRow.Children.Add(browse);
        optionsPanel.Children.Add(dirRow);

        foldersByTypeBox = new CheckBox { Content = "Sort downloads into folders by file type", Margin = new Thickness(0, 8, 0, 4) };
        AutomationProperties.SetName(foldersByTypeBox, "Sort downloads into folders by file type");
        foldersByTypeBox.Click += (_, _) =>
        {
            if (foldersByTypeBox.IsChecked == true && folderRules.Count == 0)
                folderRules = DownloadsSettings.DefaultFolderRules();
            RebuildFolderRuleRows();
            UpdateVisibility();
            SaveFolderRules();
        };
        optionsPanel.Children.Add(foldersByTypeBox);

        foldersByTypePanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 4) };
        folderRulesRows = new StackPanel();
        foldersByTypePanel.Children.Add(folderRulesRows);
        var addRule = new Button { Content = "Add rule", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        addRule.SetResourceReference(StyleProperty, "Tab");
        addRule.Click += (_, _) =>
        {
            folderRules.Add(new DownloadsFolderRule { Name = "Custom", Types = [], Dir = "" });
            RebuildFolderRuleRows();
            SaveFolderRules();
        };
        foldersByTypePanel.Children.Add(addRule);
        optionsPanel.Children.Add(foldersByTypePanel);
    }

    void RebuildFolderRuleRows()
    {
        folderRulesRows.Children.Clear();
        for (int i = 0; i < folderRules.Count; i++)
        {
            int idx = i;
            var rule = folderRules[i];
            var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBox = MakeTextBox("Rule name", "Name", () => { rule.Name = nameBox.Text.Trim(); SaveFolderRules(); });
            nameBox.Text = rule.Name;
            nameBox.Margin = new Thickness(0, 0, 4, 0);
            row.Children.Add(nameBox);

            var typesBox = MakeTextBox("File endings", "mkv, mp4", () =>
            {
                rule.Types = typesBox.Text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(t => t.TrimStart('.').ToLowerInvariant()).Distinct().ToList();
                SaveFolderRules();
            });
            typesBox.Text = string.Join(", ", rule.Types);
            typesBox.Margin = new Thickness(0, 0, 4, 0);
            Grid.SetColumn(typesBox, 1); row.Children.Add(typesBox);

            var targetBox = MakeTextBox("Rule folder", "Inside download folder", () => { rule.Dir = targetBox.Text.Trim(); SaveFolderRules(); });
            targetBox.Text = rule.Dir;
            targetBox.ToolTip = Path.IsPathRooted(rule.Dir) ? rule.Dir : "Relative path inside the download folder";
            targetBox.Margin = new Thickness(0, 0, 4, 0);
            Grid.SetColumn(targetBox, 2); row.Children.Add(targetBox);

            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            Button IconBtn(string glyph, string tip, Action click, bool enabled = true)
            {
                var b = new Button { Content = glyph, FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Padding = new Thickness(6, 4, 6, 4), ToolTip = tip, IsEnabled = enabled };
                b.SetResourceReference(StyleProperty, "Ghost");
                AutomationProperties.SetName(b, tip);
                b.Click += (_, _) => click();
                actions.Children.Add(b);
                return b;
            }
            IconBtn("\uE838", "Browse folder", () =>
            {
                var d = new OpenFolderDialog { Title = "Choose rule folder" };
                if (d.ShowDialog(window) == true && !string.IsNullOrWhiteSpace(d.FolderName))
                {
                    string baseDir = Path.TrimEndingDirectorySeparator(dirBox.Text.Trim());
                    string chosen = d.FolderName;
                    rule.Dir = chosen.StartsWith(baseDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        ? chosen[(baseDir.Length + 1)..] : chosen;
                    targetBox.Text = rule.Dir;
                    SaveFolderRules();
                }
            });
            IconBtn("\uE74A", "Move rule up", () => { (folderRules[idx - 1], folderRules[idx]) = (folderRules[idx], folderRules[idx - 1]); RebuildFolderRuleRows(); SaveFolderRules(); }, idx > 0);
            IconBtn("\uE74B", "Move rule down", () => { (folderRules[idx + 1], folderRules[idx]) = (folderRules[idx], folderRules[idx + 1]); RebuildFolderRuleRows(); SaveFolderRules(); }, idx < folderRules.Count - 1);
            IconBtn("\uE74D", "Remove rule", () => { folderRules.RemoveAt(idx); RebuildFolderRuleRows(); SaveFolderRules(); });
            Grid.SetColumn(actions, 3); row.Children.Add(actions);
            folderRulesRows.Children.Add(row);
        }
    }

    void SaveFolderRules() => MutateSettings(s => s.Folders = new() { Enabled = foldersByTypeBox.IsChecked == true, Rules = folderRules.ToList() });

    void BuildTransfersSection()
    {
        SectionHeading("Transfers");
        concurrentBox = MakeIntCombo("Simultaneous downloads", Enumerable.Range(1, 16).Select(n => (n.ToString(CultureInfo.InvariantCulture), n)).ToArray(), SaveMainSettings);
        LabeledRow("Simultaneous downloads", concurrentBox, 160);
        connectionsBox = MakeIntCombo("Connections per server", Enumerable.Range(1, 16).Select(n => (n.ToString(CultureInfo.InvariantCulture), n)).ToArray(), SaveMainSettings);
        LabeledRow("Connections per server", connectionsBox, 160);
        smallestPartBox = MakeStringCombo("Smallest part per connection", SmallestPartChoices, () => SaveEngineOption("min-split-size", SelectedKey(smallestPartBox, "20M")));
        LabeledRow("Smallest part per connection", smallestPartBox, 160);
        triesBox = MakeTextBox("Tries", "5", () => SaveEngineOption("max-tries", triesBox.Text.Trim()), "0 means unlimited");
        LabeledRow("Tries", triesBox, 160);
        retryWaitBox = MakeTextBox("Wait between tries (seconds)", "0", () => SaveEngineOption("retry-wait", retryWaitBox.Text.Trim()));
        LabeledRow("Wait between tries (seconds)", retryWaitBox, 160);
        timeoutBox = MakeTextBox("Give up after no answer (seconds)", "60", () => SaveEngineOption("timeout", timeoutBox.Text.Trim()));
        LabeledRow("Give up after no answer (seconds)", timeoutBox, 160);
        lowestSpeedBox = MakeTextBox("Drop servers slower than (KB/s)", "0", () => SaveEngineOption("lowest-speed-limit", FormatEngineSpeed(lowestSpeedBox.Text)));
        LabeledRow("Drop servers slower than (KB/s)", lowestSpeedBox, 160);
        remoteTimeBox = new CheckBox { Content = "Keep the server's file date", Margin = new Thickness(0, 4, 0, 4) };
        remoteTimeBox.Click += (_, _) => SaveEngineOption("remote-time", remoteTimeBox.IsChecked == true ? "true" : "false");
        optionsPanel.Children.Add(remoteTimeBox);
        existsBox = MakeStringCombo("When the file exists", ExistsChoices, () =>
        {
            bool overwrite = SelectedKey(existsBox, "false") == "true";
            MutateSettings(s => { s.Engine["allow-overwrite"] = overwrite ? "true" : "false"; s.Engine["auto-file-renaming"] = overwrite ? "false" : "true"; });
        });
        LabeledRow("When the file exists", existsBox, 160);
    }

    void BuildSpeedSection()
    {
        SectionHeading("Speed");
        (downLimitCombo, downLimitCustom) = BuildSpeedPicker("Global download limit", () => SaveMainSettings());
        (upLimitCombo, upLimitCustom) = BuildSpeedPicker("Global upload limit", () => SaveMainSettings());
        perDownLimitBox = MakeTextBox("Per-download download limit (KB/s)", "0", () => SaveEngineOption("max-download-limit", FormatEngineSpeed(perDownLimitBox.Text)));
        LabeledRow("Limit per download, down (KB/s)", perDownLimitBox, 160);
        perUpLimitBox = MakeTextBox("Per-download upload limit (KB/s)", "0", () => SaveEngineOption("max-upload-limit", FormatEngineSpeed(perUpLimitBox.Text)));
        LabeledRow("Limit per download, up (KB/s)", perUpLimitBox, 160);

        scheduleBox = new CheckBox { Content = "Speed schedule", Margin = new Thickness(0, 8, 0, 4) };
        AutomationProperties.SetName(scheduleBox, "Enable speed schedule");
        scheduleBox.Click += (_, _) => { UpdateVisibility(); SaveSchedule(); };
        optionsPanel.Children.Add(scheduleBox);

        schedulePanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 4) };
        var daysRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 6) };
        string[] dayNames = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
        for (int i = 0; i < 7; i++)
        {
            var btn = new ToggleButton { Content = dayNames[i], Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(8, 3, 8, 3) };
            AutomationProperties.SetName(btn, dayNames[i]);
            btn.Click += (_, _) => SaveSchedule();
            scheduleDays[i] = btn;
            daysRow.Children.Add(btn);
        }
        schedulePanel.Children.Add(daysRow);
        scheduleFromBox = MakeTextBox("Schedule from", "08:00", SaveSchedule);
        LabeledRow("From (HH:mm)", scheduleFromBox, 120, parent: schedulePanel);
        scheduleToBox = MakeTextBox("Schedule to", "18:00", SaveSchedule);
        LabeledRow("To (HH:mm)", scheduleToBox, 120, parent: schedulePanel);
        scheduleDownBox = MakeTextBox("Scheduled download limit (KB/s)", "1024", SaveSchedule);
        LabeledRow("Scheduled download limit (KB/s)", scheduleDownBox, 120, parent: schedulePanel);
        scheduleUpBox = MakeTextBox("Scheduled upload limit (KB/s)", "256", SaveSchedule);
        LabeledRow("Scheduled upload limit (KB/s)", scheduleUpBox, 120, parent: schedulePanel);
        optionsPanel.Children.Add(schedulePanel);
    }

    (ComboBox Combo, TextBox Custom) BuildSpeedPicker(string label, Action onChange)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        TextBox custom = null;
        var combo = MakeIntCombo(label, SpeedLimitChoices, () =>
        {
            if (custom != null) custom.Text = FormatKbps(SelectedKey(panel.Children[0] as ComboBox, 0));
            onChange();
        });
        combo.Width = 115;
        custom = MakeTextBox(label + " KB/s", "KB/s", onChange);
        custom.Width = 75;
        custom.Margin = new Thickness(6, 0, 0, 0);
        panel.Children.Add(combo);
        panel.Children.Add(custom);
        LabeledRow(label, panel, 200);
        return (combo, custom);
    }

    void SaveSchedule()
    {
        var days = new List<int>();
        for (int i = 0; i < 7; i++) if (scheduleDays[i].IsChecked == true) days.Add(i + 1);
        MutateSettings(s => s.Schedule = new()
        {
            Enabled = scheduleBox.IsChecked == true,
            Days = days,
            From = string.IsNullOrWhiteSpace(scheduleFromBox.Text) ? "08:00" : scheduleFromBox.Text.Trim(),
            To = string.IsNullOrWhiteSpace(scheduleToBox.Text) ? "18:00" : scheduleToBox.Text.Trim(),
            MaxDownloadKbps = ParseKbps(scheduleDownBox.Text, 1024),
            MaxUploadKbps = ParseKbps(scheduleUpBox.Text, 256),
        });
    }

    void BuildBitTorrentSection()
    {
        SectionHeading("BitTorrent");
        seedingBox = MakeStringCombo("BitTorrent seeding", SeedingChoices, () => { UpdateVisibility(); SaveMainSettings(); });
        LabeledRow("Seeding", seedingBox, 160);

        seedingLimitRow = new StackPanel { Visibility = Visibility.Collapsed };
        seedRatioBox = MakeTextBox("Seed ratio", "1.0", SaveMainSettings, "0 means no ratio limit");
        LabeledRow("Stop at ratio", seedRatioBox, 160, parent: seedingLimitRow);
        seedMinutesBox = MakeTextBox("Seed minutes", "60", SaveMainSettings, "0 means no time limit");
        LabeledRow("Stop after minutes", seedMinutesBox, 160, parent: seedingLimitRow);
        optionsPanel.Children.Add(seedingLimitRow);

        btPeersBox = MakeTextBox("Peers per torrent", "55", () => SaveEngineOption("bt-max-peers", btPeersBox.Text.Trim()));
        LabeledRow("Peers per torrent", btPeersBox, 160);
        btPortsBox = MakeTextBox("Peer listening ports", "6881-6999", () => SaveEngineOption("listen-port", btPortsBox.Text.Trim()));
        LabeledRow("Peer ports", btPortsBox, 160, restart: true);
        dhtPortBox = MakeTextBox("DHT listening port", "6881-6999", () => SaveEngineOption("dht-listen-port", dhtPortBox.Text.Trim()));
        LabeledRow("DHT port", dhtPortBox, 160, restart: true);
        dhtBox = EngineCheck("DHT", "enable-dht");
        dht6Box = EngineCheck("DHT over IPv6", "enable-dht6");
        pexBox = EngineCheck("Peer exchange", "enable-peer-exchange");
        lpdBox = EngineCheck("Local peers", "bt-enable-lpd");
        utpBox = EngineCheck("uTP", "enable-utp");
        btTrackersBox = MakeTextBox("More trackers", "Comma-separated URLs", () => SaveEngineOption("bt-tracker", btTrackersBox.Text.Trim()));
        LabeledRow("More trackers", btTrackersBox, 220);
        encryptionBox = MakeStringCombo("BitTorrent encryption", EncryptionChoices, () =>
        {
            string mode = SelectedKey(encryptionBox, "allowed");
            MutateSettings(s =>
            {
                s.Engine["bt-require-crypto"] = mode == "required" ? "true" : "false";
                s.Engine["bt-min-crypto-level"] = mode == "allowed" ? "plain" : "arc4";
            });
        });
        LabeledRow("Encryption", encryptionBox, 160);
        magnetFilesBox = EngineCheck("Choose the files of a magnet link before it starts", "pause-metadata");
    }

    CheckBox EngineCheck(string label, string option)
    {
        var box = new CheckBox { Content = label, Margin = new Thickness(0, 3, 0, 3) };
        box.Click += (_, _) => SaveEngineOption(option, box.IsChecked == true ? "true" : "false");
        optionsPanel.Children.Add(box);
        return box;
    }

    void BuildConnectionSection()
    {
        SectionHeading("Connection");
        proxyBox = new CheckBox { Content = "Use a proxy", Margin = new Thickness(0, 2, 0, 4) };
        AutomationProperties.SetName(proxyBox, "Use a proxy");
        proxyBox.Click += (_, _) => { UpdateVisibility(); SaveProxy(); };
        optionsPanel.Children.Add(proxyBox);

        proxyPanel = new StackPanel { Visibility = Visibility.Collapsed };
        proxyAddressBox = MakeTextBox("Proxy address", "http://host:port", SaveProxy);
        LabeledRow("Proxy address", proxyAddressBox, 220, parent: proxyPanel);
        proxyUserBox = MakeTextBox("Proxy user name", "", SaveProxy);
        LabeledRow("User name", proxyUserBox, 220, parent: proxyPanel);

        proxyPasswordBox = new PasswordBox { ToolTip = "Kept in Windows Credential Manager only." };
        proxyPasswordBox.SetResourceReference(StyleProperty, "SettingsSecret");
        AutomationProperties.SetName(proxyPasswordBox, "Proxy password");
        var pwButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
        var pwSave = new Button { Content = "Save" }; pwSave.SetResourceReference(StyleProperty, "Tab");
        pwSave.Click += (_, _) => SaveProxyPassword();
        var pwRemove = new Button { Content = "Remove" }; pwRemove.SetResourceReference(StyleProperty, "Tab");
        pwRemove.Click += (_, _) => RemoveProxyPassword();
        pwButtons.Children.Add(pwSave); pwButtons.Children.Add(pwRemove);
        var pwRow = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        pwRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pwRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        pwRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pwRow.Children.Add(new TextBlock { Text = "Password", VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(proxyPasswordBox, 1); pwRow.Children.Add(proxyPasswordBox);
        Grid.SetColumn(pwButtons, 2); pwRow.Children.Add(pwButtons);
        proxyPanel.Children.Add(pwRow);

        proxyPasswordStatus = new TextBlock { FontSize = 11, Margin = new Thickness(0, 0, 0, 4) };
        proxyPasswordStatus.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        proxyPanel.Children.Add(proxyPasswordStatus);

        proxyBypassBox = MakeTextBox("Bypass proxy for hosts", "example.com, *.local", SaveProxy);
        LabeledRow("Bypass hosts", proxyBypassBox, 220, parent: proxyPanel);
        optionsPanel.Children.Add(proxyPanel);

        userAgentBox = MakeTextBox("User agent", "", () => SaveEngineOption("user-agent", userAgentBox.Text.Trim()));
        LabeledRow("User agent", userAgentBox, 220);
    }

    void SaveProxy() => MutateSettings(s => s.Proxy = new()
    {
        Enabled = proxyBox.IsChecked == true,
        Address = proxyAddressBox.Text.Trim(),
        User = proxyUserBox.Text.Trim(),
        Bypass = proxyBypassBox.Text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
    });

    void SaveProxyPassword()
    {
        string pw = proxyPasswordBox.Password;
        proxyPasswordBox.Clear();
        if (string.IsNullOrEmpty(pw)) { proxyPasswordStatus.Text = "Type a password first."; return; }
        try { DownloadsSecrets.Save(DownloadsSecrets.ProxyTarget, proxyUserBox.Text, pw); proxyPasswordStatus.Text = "Password saved in Credential Manager."; }
        catch (System.ComponentModel.Win32Exception ex) { proxyPasswordStatus.Text = "Credential Manager refused it: " + ex.Message; }
    }

    void RemoveProxyPassword()
    {
        try { DownloadsSecrets.Remove(DownloadsSecrets.ProxyTarget); proxyPasswordStatus.Text = "No password saved."; }
        catch (System.ComponentModel.Win32Exception ex) { proxyPasswordStatus.Text = "Credential Manager refused it: " + ex.Message; }
    }

    void BuildLinksSection()
    {
        SectionHeading("Links");
        byparrBox = new CheckBox { Content = "Byparr", Margin = new Thickness(0, 2, 0, 4) };
        AutomationProperties.SetName(byparrBox, "Enable Byparr");
        byparrBox.Click += (_, _) => { UpdateVisibility(); SaveMainSettings(); };
        optionsPanel.Children.Add(byparrBox);

        byparrPanel = new StackPanel { Visibility = Visibility.Collapsed };
        byparrUrlBox = MakeTextBox("Byparr address", "http://localhost:8191", SaveMainSettings);
        LabeledRow("Byparr address", byparrUrlBox, 220, parent: byparrPanel);
        optionsPanel.Children.Add(byparrPanel);

        linksPanel = new(() => Client, SaveMainSettings);
        optionsPanel.Children.Add(linksPanel);
    }

    void BuildSitesSection()
    {
        SectionHeading("Site sign-ins");
        sitesListPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        optionsPanel.Children.Add(sitesListPanel);
        var addSite = new Button { Content = "Add…", HorizontalAlignment = HorizontalAlignment.Left };
        addSite.SetResourceReference(StyleProperty, "Tab");
        addSite.Click += (_, _) => AddSiteSignIn();
        optionsPanel.Children.Add(addSite);
    }

    void RebuildSitesList()
    {
        sitesListPanel.Children.Clear();
        for (int i = 0; i < sitesList.Count; i++)
        {
            var site = sitesList[i];
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var remove = new Button { Content = "Remove", Margin = new Thickness(6, 0, 0, 0) };
            remove.SetResourceReference(StyleProperty, "Tab");
            remove.Click += (_, _) =>
            {
                sitesList.Remove(site);
                try { DownloadsSecrets.Remove(DownloadsSecrets.SiteTarget(site.Host)); } catch (System.ComponentModel.Win32Exception) { }
                RebuildSitesList();
                MutateSettings(s => s.Sites = sitesList.ToList());
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = $"{site.Host} ({site.User})", VerticalAlignment = VerticalAlignment.Center });
            sitesListPanel.Children.Add(row);
        }
    }

    void AddSiteSignIn()
    {
        string host = PromptDialog.Ask(window, "Add site sign-in", "Host (for example files.example.com or *.example.com):", "")?.Trim();
        if (string.IsNullOrWhiteSpace(host)) return;
        string user = PromptDialog.Ask(window, "Add site sign-in", $"User name for {host}:", "")?.Trim();
        if (string.IsNullOrWhiteSpace(user)) return;
        string password = PromptDialog.Ask(window, "Add site sign-in", $"Password for {user}@{host} (kept in Credential Manager):", "");
        if (password == null) return;
        try { DownloadsSecrets.Save(DownloadsSecrets.SiteTarget(host), user, password); }
        catch (System.ComponentModel.Win32Exception ex) { problem = "Credential Manager refused it: " + ex.Message; _ = RefreshAsync(); return; }
        sitesList.RemoveAll(s => s.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
        sitesList.Add(new DownloadsSiteSignIn { Host = host, User = user });
        RebuildSitesList();
        MutateSettings(s => s.Sites = sitesList.ToList());
    }

    void BuildUnpackSection()
    {
        SectionHeading("When finished");
        unpackBox = new CheckBox { Content = "Unpack finished archives", Margin = new Thickness(0, 2, 0, 4) };
        AutomationProperties.SetName(unpackBox, "Unpack finished archives");
        unpackBox.Click += (_, _) => { UpdateVisibility(); SaveUnpack(); };
        optionsPanel.Children.Add(unpackBox);

        unpackRecycleBox = new CheckBox { Content = "Move the archive to the Recycle Bin afterwards", Margin = new Thickness(22, 2, 0, 4), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(unpackRecycleBox, "Move unpacked archive to the Recycle Bin");
        unpackRecycleBox.Click += (_, _) => SaveUnpack();
        optionsPanel.Children.Add(unpackRecycleBox);
    }

    void SaveUnpack() => MutateSettings(s => s.Unpack = new() { Enabled = unpackBox.IsChecked == true, Recycle = unpackRecycleBox.IsChecked == true });

    void BuildAgentSection()
    {
        SectionHeading("Agent downloads");
        agentBox = new CheckBox { Content = "Agent downloads", Margin = new Thickness(0, 2, 0, 4) };
        AutomationProperties.SetName(agentBox, "Enable agent downloads");
        agentBox.Click += (_, _) => { UpdateVisibility(); SaveMainSettings(); };
        optionsPanel.Children.Add(agentBox);

        agentPanel = new StackPanel { Visibility = Visibility.Collapsed };
        agentDirBox = MakeTextBox("Agent folder", "", SaveMainSettings);
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = "Agent folder", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        Grid.SetColumn(agentDirBox, 1); row.Children.Add(agentDirBox);
        var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
        browse.SetResourceReference(StyleProperty, "Tab");
        browse.Click += (_, _) =>
        {
            string fallback = Directory.Exists(dirBox.Text) ? dirBox.Text : DownloadsSettings.DefaultDir();
            var d = new OpenFolderDialog { Title = "Choose agent download folder", InitialDirectory = Directory.Exists(agentDirBox.Text) ? agentDirBox.Text : fallback };
            if (d.ShowDialog(window) == true && !string.IsNullOrWhiteSpace(d.FolderName)) { agentDirBox.Text = d.FolderName; SaveMainSettings(); }
        };
        Grid.SetColumn(browse, 2); row.Children.Add(browse);
        agentPanel.Children.Add(row);
        optionsPanel.Children.Add(agentPanel);
    }

    void LoadFromDisk()
    {
        building = true;
        try
        {
            var s = Client.ReadSettingsMerged();
            enableBox.IsChecked = Client.Enabled;
            dirBox.Text = s.Dir;
            foldersByTypeBox.IsChecked = s.Folders.Enabled;
            folderRules = s.Folders.Rules.Select(r => new DownloadsFolderRule { Name = r.Name, Types = r.Types.ToList(), Dir = r.Dir }).ToList();
            RebuildFolderRuleRows();

            SelectKey(concurrentBox, s.MaxConcurrent);
            SelectKey(connectionsBox, s.ConnectionsPerServer);
            SelectKey(smallestPartBox, s.Engine.GetValueOrDefault("min-split-size", "20M"));
            triesBox.Text = s.Engine.GetValueOrDefault("max-tries", "5");
            retryWaitBox.Text = s.Engine.GetValueOrDefault("retry-wait", "0");
            timeoutBox.Text = s.Engine.GetValueOrDefault("timeout", "60");
            lowestSpeedBox.Text = StripSpeedSuffix(s.Engine.GetValueOrDefault("lowest-speed-limit", "0"));
            remoteTimeBox.IsChecked = s.Engine.GetValueOrDefault("remote-time", "false") == "true";
            SelectKey(existsBox, s.Engine.GetValueOrDefault("allow-overwrite", "false"));

            SelectKey(downLimitCombo, s.MaxDownloadKbps);
            downLimitCustom.Text = FormatKbps(s.MaxDownloadKbps);
            SelectKey(upLimitCombo, s.MaxUploadKbps);
            upLimitCustom.Text = FormatKbps(s.MaxUploadKbps);
            perDownLimitBox.Text = StripSpeedSuffix(s.Engine.GetValueOrDefault("max-download-limit", "0"));
            perUpLimitBox.Text = StripSpeedSuffix(s.Engine.GetValueOrDefault("max-upload-limit", "0"));

            scheduleBox.IsChecked = s.Schedule.Enabled;
            for (int i = 0; i < 7; i++) scheduleDays[i].IsChecked = s.Schedule.Days.Contains(i + 1);
            scheduleFromBox.Text = s.Schedule.From;
            scheduleToBox.Text = s.Schedule.To;
            scheduleDownBox.Text = FormatKbps(s.Schedule.MaxDownloadKbps);
            scheduleUpBox.Text = FormatKbps(s.Schedule.MaxUploadKbps);

            // 1.1.264 compatibility: ratio1 and hour1 map into "until" with their ratio/minutes.
            string seedMode = s.Seeding is "ratio1" or "hour1" ? "until" : s.Seeding;
            SelectKey(seedingBox, seedMode);
            seedRatioBox.Text = (s.Seeding == "hour1" ? 0 : s.Seeding == "ratio1" ? 1.0 : s.SeedRatio).ToString("0.##", CultureInfo.InvariantCulture);
            seedMinutesBox.Text = (s.Seeding == "ratio1" ? 0 : s.Seeding == "hour1" ? 60 : s.SeedMinutes).ToString(CultureInfo.InvariantCulture);

            btPeersBox.Text = s.Engine.GetValueOrDefault("bt-max-peers", "55");
            btPortsBox.Text = s.Engine.GetValueOrDefault("listen-port", "6881-6999");
            dhtPortBox.Text = s.Engine.GetValueOrDefault("dht-listen-port", "6881-6999");
            dhtBox.IsChecked = s.Engine.GetValueOrDefault("enable-dht", "true") != "false";
            dht6Box.IsChecked = s.Engine.GetValueOrDefault("enable-dht6", "false") == "true";
            pexBox.IsChecked = s.Engine.GetValueOrDefault("enable-peer-exchange", "true") != "false";
            lpdBox.IsChecked = s.Engine.GetValueOrDefault("bt-enable-lpd", "false") == "true";
            utpBox.IsChecked = s.Engine.GetValueOrDefault("enable-utp", "true") != "false";
            btTrackersBox.Text = s.Engine.GetValueOrDefault("bt-tracker", "");
            string enc = s.Engine.GetValueOrDefault("bt-require-crypto", "false") == "true" ? "required"
                : s.Engine.GetValueOrDefault("bt-min-crypto-level", "plain") == "arc4" ? "preferred" : "allowed";
            SelectKey(encryptionBox, enc);
            magnetFilesBox.IsChecked = s.Engine.GetValueOrDefault("pause-metadata", "false") == "true";

            proxyBox.IsChecked = s.Proxy.Enabled;
            proxyAddressBox.Text = s.Proxy.Address;
            proxyUserBox.Text = s.Proxy.User;
            proxyBypassBox.Text = string.Join(", ", s.Proxy.Bypass);
            proxyPasswordStatus.Text = DownloadsSecrets.Saved(DownloadsSecrets.ProxyTarget) ? "Password saved in Credential Manager." : "No password saved.";
            userAgentBox.Text = s.Engine.GetValueOrDefault("user-agent", "");

            byparrBox.IsChecked = s.Byparr.Enabled;
            byparrUrlBox.Text = s.Byparr.Url;
            linksPanel.Show(s);

            sitesList = s.Sites.Select(x => new DownloadsSiteSignIn { Host = x.Host, User = x.User }).ToList();
            RebuildSitesList();

            unpackBox.IsChecked = s.Unpack.Enabled;
            unpackRecycleBox.IsChecked = s.Unpack.Recycle;

            agentBox.IsChecked = s.Agent.Enabled;
            agentDirBox.Text = DownloadsAgent.EffectiveDir(s);

            UpdateVisibility();
        }
        finally { building = false; }
    }

    void UpdateVisibility()
    {
        bool on = enableBox.IsChecked == true;
        optionsPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        foldersByTypePanel.Visibility = on && foldersByTypeBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        schedulePanel.Visibility = on && scheduleBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        seedingLimitRow.Visibility = on && SelectedKey(seedingBox, "none") == "until" ? Visibility.Visible : Visibility.Collapsed;
        proxyPanel.Visibility = on && proxyBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        byparrPanel.Visibility = on && byparrBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        unpackRecycleBox.Visibility = on && unpackBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        agentPanel.Visibility = on && agentBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void SaveMainSettings() => MutateSettings(s =>
    {
        s.Dir = string.IsNullOrWhiteSpace(dirBox.Text) ? DownloadsSettings.DefaultDir() : dirBox.Text.Trim();
        s.MaxConcurrent = SelectedKey(concurrentBox, 5);
        s.ConnectionsPerServer = SelectedKey(connectionsBox, 8);
        s.MaxDownloadKbps = ParseKbps(downLimitCustom.Text, SelectedKey(downLimitCombo, 0));
        s.MaxUploadKbps = ParseKbps(upLimitCustom.Text, SelectedKey(upLimitCombo, 0));
        s.Seeding = SelectedKey(seedingBox, "none");
        if (double.TryParse(seedRatioBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double r)) s.SeedRatio = Math.Max(0, r);
        if (int.TryParse(seedMinutesBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int m)) s.SeedMinutes = Math.Max(0, m);
        s.Byparr = new() { Enabled = byparrBox.IsChecked == true, Url = string.IsNullOrWhiteSpace(byparrUrlBox.Text) ? "http://localhost:8191" : byparrUrlBox.Text.Trim() };
        s.Agent = new()
        {
            Enabled = agentBox.IsChecked == true,
            Dir = agentDirBox.Text?.Trim() is { Length: > 0 } ad && !ad.Equals(DownloadsAgent.EffectiveDir(new() { Dir = s.Dir }), StringComparison.OrdinalIgnoreCase) ? ad : "",
        };
        linksPanel.Write(s);
    });

    void SaveEngineOption(string name, string value) => MutateSettings(s =>
    {
        if (string.IsNullOrWhiteSpace(value)) s.Engine.Remove(name);
        else s.Engine[name] = value;
    });

    static string FormatEngineSpeed(string kbpsText)
    {
        int n = ParseKbps(kbpsText, 0);
        return n <= 0 ? "0" : $"{n}K";
    }

    static string StripSpeedSuffix(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw == "0") return "0";
        return raw.TrimEnd('K', 'k');
    }
}
