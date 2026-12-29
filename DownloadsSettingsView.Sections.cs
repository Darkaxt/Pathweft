using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
    DownloadsAtOnce atOnceBox;
    ComboBox connectionsBox, smallestPartBox, existsBox;
    TextBox triesBox, retryWaitBox, timeoutBox, lowestSpeedBox;
    TextBlock triesErrorText, retryWaitErrorText, timeoutErrorText, lowestSpeedErrorText;
    CheckBox remoteTimeBox;

    // Speed + Schedule
    ComboBox downLimitCombo, upLimitCombo, perDownLimitCombo, perUpLimitCombo;
    CheckBox scheduleBox;
    StackPanel schedulePanel;
    readonly Button[] scheduleDays = new Button[7];
    TextBox scheduleFromBox, scheduleToBox;
    ComboBox scheduleDownCombo, scheduleUpCombo;
    TextBlock scheduleErrorText;

    // BitTorrent
    ComboBox seedingBox, encryptionBox;
    StackPanel seedingLimitRow;
    TextBox seedRatioBox, seedMinutesBox, btPeersBox, btUploadSlotsBox, btPortsBox, dhtPortBox, btTrackersBox;
    TextBlock btPeersErrorText, btUploadSlotsErrorText, btPortsErrorText, dhtPortErrorText, btTrackersErrorText;
    CheckBox dhtBox, dht6Box, pexBox, lpdBox, utpBox, publicTrackersBox, magnetFilesBox;

    // Connection
    CheckBox proxyBox;
    StackPanel proxyPanel;
    TextBox proxyAddressBox, proxyUserBox, proxyBypassBox, userAgentBox;
    TextBlock userAgentErrorText;
    PasswordBox proxyPasswordBox;
    TextBlock proxyPasswordStatus;

    // Links
    CheckBox byparrBox;
    StackPanel byparrPanel;
    TextBox byparrUrlBox;
    DownloadsLinksPanel linksPanel;

    // Site sign-ins
    StackPanel sitesListPanel;

    // When finished (Unpack)
    CheckBox unpackBox, unpackRecycleBox;

    // Agent downloads
    CheckBox agentBox;
    StackPanel agentPanel;
    TextBox agentDirBox;

    void BuildFoldersSection()
    {
        SectionHeading("Folders");
        dirBox = MakeTextBox("Download folder", DownloadsSettings.DefaultDir(), _ => SaveMainSettings()).Sets("dir");
        var dirRow = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dirRow.Children.Add(new TextBlock { Text = "Download folder", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        Grid.SetColumn(dirBox, 1); dirRow.Children.Add(dirBox);
        var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) }.Sets("dir");
        browse.SetResourceReference(StyleProperty, "Tab");
        browse.Click += (_, _) =>
        {
            var d = new OpenFolderDialog { Title = "Choose download folder", InitialDirectory = Directory.Exists(dirBox.Text) ? dirBox.Text : DownloadsSettings.DefaultDir() };
            if (d.ShowDialog(window) == true && !string.IsNullOrWhiteSpace(d.FolderName)) { dirBox.Text = d.FolderName; SaveMainSettings(); }
        };
        Grid.SetColumn(browse, 2); dirRow.Children.Add(browse);
        optionsPanel.Children.Add(dirRow);

        foldersByTypeBox = new CheckBox { Content = "Sort downloads into folders by file type", Margin = new Thickness(0, 8, 0, 4) }.Sets("folders.enabled");
        AutomationProperties.SetName(foldersByTypeBox, "Sort downloads into folders by file type");
        foldersByTypeBox.Click += (_, _) =>
        {
            var folders = new DownloadsFoldersSettings { Rules = folderRules };
            DownloadsRules.SortByType(folders, foldersByTypeBox.IsChecked == true);
            folderRules = folders.Rules;
            RebuildFolderRuleRows();
            UpdateVisibility();
            SaveFolderRules();
        };
        optionsPanel.Children.Add(foldersByTypeBox);

        foldersByTypePanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 4) };
        folderRulesRows = new StackPanel();
        foldersByTypePanel.Children.Add(folderRulesRows);
        var addRule = new Button { Content = "Add rule", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        addRule.Sets("folders.rules").SetResourceReference(StyleProperty, "Tab");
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

            var nameBox = MakeTextBox("Rule name", "Name", tb => { if (rule.Name != tb.Text.Trim()) { rule.Name = tb.Text.Trim(); SaveFolderRules(); } }).Sets("folders.rules");
            nameBox.Text = rule.Name;
            nameBox.Margin = new Thickness(0, 0, 4, 0);
            row.Children.Add(nameBox);

            var typesBox = MakeTextBox("File endings", "mkv, mp4", tb =>
            {
                var next = DownloadsRules.Types(tb.Text);
                if (!rule.Types.SequenceEqual(next)) { rule.Types = next; SaveFolderRules(); }
            });
            typesBox.Sets("folders.rules").Text = string.Join(", ", rule.Types);
            typesBox.Margin = new Thickness(0, 0, 4, 0);
            Grid.SetColumn(typesBox, 1); row.Children.Add(typesBox);

            var targetBox = MakeTextBox("Rule folder", "Inside download folder", tb => { if (rule.Dir != tb.Text.Trim()) { rule.Dir = tb.Text.Trim(); SaveFolderRules(); } }).Sets("folders.rules");
            targetBox.Text = rule.Dir;
            targetBox.ToolTip = Path.IsPathRooted(rule.Dir) ? rule.Dir : "Relative path inside the download folder";
            targetBox.Margin = new Thickness(0, 0, 4, 0);
            Grid.SetColumn(targetBox, 2); row.Children.Add(targetBox);

            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            Button IconBtn(string glyph, string tip, Action click, bool enabled = true)
            {
                var b = new Button { Content = glyph, FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Padding = new Thickness(6, 4, 6, 4), ToolTip = tip, IsEnabled = enabled }.Sets("folders.rules");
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
        engineUnavailableNotice = new TextBlock { Text = "Start the downloads service to change engine options.", Margin = new Thickness(0, 0, 0, 6) };
        engineUnavailableNotice.SetResourceReference(StyleProperty, "Hint");
        optionsPanel.Children.Add(engineUnavailableNotice);

        atOnceBox = new(() => Task.FromResult(Client.ReadSettings()), change => Task.FromResult(MutateSettings(change)));
        LabeledRow(DownloadsAtOnce.Label, atOnceBox, 250);
        connectionsBox = MakeIntCombo("Connections per server", Enumerable.Range(1, 16).Select(n => (n.ToString(CultureInfo.InvariantCulture), n)).ToArray(), SaveMainSettings).Sets("connections_per_server");
        LabeledRow("Connections per server", connectionsBox, 160);

        smallestPartBox = MakeStringCombo("Smallest part per connection", DownloadsRules.SmallestParts, () => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["min-split-size"] = SelectedKey(smallestPartBox, EngineDefault("min-split-size")) })).Sets("min-split-size");
        LabeledRow("Smallest part per connection", smallestPartBox, 160, engineBacked: true);

        triesBox = MakeTextBox("Tries", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["max-tries"] = tb.Text.Trim() }, triesErrorText), "0 means unlimited").Sets("max-tries");
        LabeledRow("Tries", triesBox, 160, engineBacked: true);
        triesErrorText = MakeErrorLine();

        retryWaitBox = MakeTextBox("Wait between tries (seconds)", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["retry-wait"] = tb.Text.Trim() }, retryWaitErrorText)).Sets("retry-wait");
        LabeledRow("Wait between tries (seconds)", retryWaitBox, 160, engineBacked: true);
        retryWaitErrorText = MakeErrorLine();

        timeoutBox = MakeTextBox("Give up after no answer (seconds)", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["timeout"] = tb.Text.Trim() }, timeoutErrorText)).Sets("timeout");
        LabeledRow("Give up after no answer (seconds)", timeoutBox, 160, engineBacked: true);
        timeoutErrorText = MakeErrorLine();

        lowestSpeedBox = MakeTextBox("Drop servers slower than (KB/s)", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["lowest-speed-limit"] = DownloadsRules.EngineSpeed(tb.Text) }, lowestSpeedErrorText)).Sets("lowest-speed-limit");
        LabeledRow("Drop servers slower than (KB/s)", lowestSpeedBox, 160, engineBacked: true);
        lowestSpeedErrorText = MakeErrorLine();

        remoteTimeBox = EngineCheck("Keep the server's file date", "remote-time");

        existsBox = MakeStringCombo("When the file exists", DownloadsRules.Exists.Choices, () => _ = CommitEngineOptionsAsync(DownloadsRules.Exists.For(SelectedKey(existsBox, "rename")))).Sets(DownloadsRules.Exists.Id);
        LabeledRow("When the file exists", existsBox, 160, engineBacked: true);
    }

    void BuildSpeedSection()
    {
        SectionHeading("Speed");
        downLimitCombo = MakeSpeedCombo("Global download limit", kbps => MutateSettings(s => s.MaxDownloadKbps = kbps)).Sets("max_download_kbps");
        upLimitCombo = MakeSpeedCombo("Global upload limit", kbps => MutateSettings(s => s.MaxUploadKbps = kbps)).Sets("max_upload_kbps");
        perDownLimitCombo = MakeSpeedCombo("Limit per download, down", kbps => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["max-download-limit"] = DownloadsRules.EngineSpeed(kbps) }), engineBacked: true).Sets("max-download-limit");
        perUpLimitCombo = MakeSpeedCombo("Limit per download, up", kbps => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["max-upload-limit"] = DownloadsRules.EngineSpeed(kbps) }), engineBacked: true).Sets("max-upload-limit");

        scheduleBox = new CheckBox { Content = "Speed schedule", Margin = new Thickness(0, 8, 0, 4) }.Sets("schedule.enabled");
        AutomationProperties.SetName(scheduleBox, "Enable speed schedule");
        scheduleBox.Click += (_, _) => { UpdateVisibility(); SaveSchedule(); };
        optionsPanel.Children.Add(scheduleBox);

        schedulePanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 4) };
        var daysRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 6) };
        string[] dayNames = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
        for (int i = 0; i < 7; i++)
        {
            var btn = new Button { Content = dayNames[i], Margin = new Thickness(0, 0, 4, 0) }.Sets("schedule.days");
            btn.SetResourceReference(StyleProperty, "Tab");
            AutomationProperties.SetName(btn, dayNames[i]);
            btn.Click += (_, _) => { btn.Tag = (btn.Tag as string) == "on" ? null : "on"; SaveSchedule(); };
            scheduleDays[i] = btn;
            daysRow.Children.Add(btn);
        }
        schedulePanel.Children.Add(daysRow);
        scheduleFromBox = MakeTextBox("Schedule from", "08:00", _ => SaveSchedule()).Sets("schedule.from");
        LabeledRow("From (HH:mm)", scheduleFromBox, 120, parent: schedulePanel);
        scheduleToBox = MakeTextBox("Schedule to", "18:00", _ => SaveSchedule()).Sets("schedule.to");
        LabeledRow("To (HH:mm)", scheduleToBox, 120, parent: schedulePanel);
        scheduleErrorText = MakeErrorLine(schedulePanel);
        scheduleDownCombo = MakeSpeedCombo("Scheduled download limit", _ => SaveSchedule(), parent: schedulePanel).Sets("schedule.max_download_kbps");
        scheduleUpCombo = MakeSpeedCombo("Scheduled upload limit", _ => SaveSchedule(), parent: schedulePanel).Sets("schedule.max_upload_kbps");
        optionsPanel.Children.Add(schedulePanel);
    }

    void SaveSchedule()
    {
        if (building) return;
        scheduleErrorText.Text = "";
        scheduleErrorText.Visibility = Visibility.Collapsed;
        if (!DownloadsRules.Time(scheduleFromBox.Text, out string from))
        {
            scheduleErrorText.Text = DownloadsRules.BadFrom;
            scheduleErrorText.Visibility = Visibility.Visible;
            return;
        }
        if (!DownloadsRules.Time(scheduleToBox.Text, out string to))
        {
            scheduleErrorText.Text = DownloadsRules.BadTo;
            scheduleErrorText.Visibility = Visibility.Visible;
            return;
        }
        scheduleFromBox.Text = from;
        scheduleToBox.Text = to;
        var days = new List<int>();
        for (int i = 0; i < 7; i++) if ((scheduleDays[i].Tag as string) == "on") days.Add(i + 1);
        MutateSettings(s => s.Schedule = new()
        {
            Enabled = scheduleBox.IsChecked == true,
            Days = days,
            From = from,
            To = to,
            MaxDownloadKbps = SelectedKey(scheduleDownCombo, 1024),
            MaxUploadKbps = SelectedKey(scheduleUpCombo, 256),
        });
    }

    void BuildBitTorrentSection()
    {
        SectionHeading("BitTorrent");
        seedingBox = MakeStringCombo("BitTorrent seeding", DownloadsRules.Seeding, () => { UpdateVisibility(); SaveMainSettings(); }).Sets("seeding");
        LabeledRow("Seeding", seedingBox, 160);

        seedingLimitRow = new StackPanel { Visibility = Visibility.Collapsed };
        seedRatioBox = MakeTextBox("Seed ratio", "1.0", _ => SaveMainSettings(), "0 means no ratio limit").Sets("seed_ratio");
        LabeledRow("Stop at ratio", seedRatioBox, 160, parent: seedingLimitRow);
        seedMinutesBox = MakeTextBox("Seed minutes", "60", _ => SaveMainSettings(), "0 means no time limit").Sets("seed_minutes");
        LabeledRow("Stop after minutes", seedMinutesBox, 160, parent: seedingLimitRow);
        optionsPanel.Children.Add(seedingLimitRow);

        btPeersBox = MakeTextBox("Peers per torrent", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["bt-max-peers"] = tb.Text.Trim() }, btPeersErrorText)).Sets("bt-max-peers");
        LabeledRow("Peers per torrent", btPeersBox, 160, engineBacked: true);
        btPeersErrorText = MakeErrorLine();

        btUploadSlotsBox = MakeTextBox("Upload slots", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["bt-max-upload-slots"] = tb.Text.Trim() }, btUploadSlotsErrorText)).Sets("bt-max-upload-slots");
        LabeledRow("Upload slots", btUploadSlotsBox, 160, restart: true, engineBacked: true);
        btUploadSlotsErrorText = MakeErrorLine();

        btPortsBox = MakeTextBox("Peer listening ports", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["listen-port"] = tb.Text.Trim() }, btPortsErrorText)).Sets("listen-port");
        LabeledRow("Peer ports", btPortsBox, 160, restart: true, engineBacked: true);
        btPortsErrorText = MakeErrorLine();

        dhtPortBox = MakeTextBox("DHT listening port", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["dht-listen-port"] = tb.Text.Trim() }, dhtPortErrorText)).Sets("dht-listen-port");
        LabeledRow("DHT port", dhtPortBox, 160, restart: true, engineBacked: true);
        dhtPortErrorText = MakeErrorLine();

        dhtBox = EngineCheck("DHT", "enable-dht");
        dht6Box = EngineCheck("DHT over IPv6", "enable-dht6");
        pexBox = EngineCheck("Peer exchange", "enable-peer-exchange");
        lpdBox = EngineCheck("Local peers", "bt-enable-lpd");
        utpBox = EngineCheck("uTP", "enable-utp");
        publicTrackersBox = EngineCheck("Public trackers", "enable-public-trackers");

        btTrackersBox = MakeTextBox("More trackers", "Comma-separated URLs", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["bt-tracker"] = tb.Text.Trim() }, btTrackersErrorText)).Sets("bt-tracker");
        LabeledRow("More trackers", btTrackersBox, 220, engineBacked: true);
        btTrackersErrorText = MakeErrorLine();

        encryptionBox = MakeStringCombo("BitTorrent encryption", DownloadsRules.Encryption.Choices, () => _ = CommitEngineOptionsAsync(DownloadsRules.Encryption.For(SelectedKey(encryptionBox, "allowed")))).Sets(DownloadsRules.Encryption.Id);
        LabeledRow("Encryption", encryptionBox, 160, engineBacked: true);
        magnetFilesBox = EngineCheck("Choose the files of a magnet link before it starts", "pause-metadata").Does("settings.set.pause-metadata submit.choose_files");
    }

    CheckBox EngineCheck(string label, string option)
    {
        var box = new CheckBox { Content = label, Margin = new Thickness(0, 3, 0, 3) }.Sets(option);
        box.Click += (_, _) => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { [option] = box.IsChecked == true ? "true" : "false" });
        optionsPanel.Children.Add(box);
        engineRows.Add(box);
        engineChecks[option] = box;
        return box;
    }

    void BuildConnectionSection()
    {
        SectionHeading("Connection");
        proxyBox = new CheckBox().Sets("proxy.enabled");
        proxyBox.Content = "Use a proxy";
        proxyBox.Margin = new Thickness(0, 2, 0, 4);
        proxyBox.ToolTip = "Torrents reach their peers directly, only trackers and web seeds use the proxy.";
        AutomationProperties.SetName(proxyBox, "Use a proxy");
        proxyBox.Click += (_, _) => { UpdateVisibility(); SaveProxy(); };
        optionsPanel.Children.Add(proxyBox);

        proxyPanel = new StackPanel { Visibility = Visibility.Collapsed };
        proxyAddressBox = MakeTextBox("Proxy address", "http://host:port or socks5://host:port", _ => SaveProxy()).Sets("proxy.address");
        LabeledRow("Proxy address", proxyAddressBox, 220, parent: proxyPanel);
        proxyUserBox = MakeTextBox("Proxy user name", "", _ => SaveProxy()).Sets("proxy.user");
        LabeledRow("User name", proxyUserBox, 220, parent: proxyPanel);

        proxyPasswordBox = new PasswordBox { ToolTip = "Kept in Windows Credential Manager only." }.Does("settings.secrets.proxy_password");
        proxyPasswordBox.SetResourceReference(StyleProperty, "SettingsSecret");
        AutomationProperties.SetName(proxyPasswordBox, "Proxy password");
        var pwButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
        var pwSave = new Button { Content = "Save" }.Does("settings.secrets.proxy_password"); pwSave.SetResourceReference(StyleProperty, "Tab");
        pwSave.Click += (_, _) => SaveProxyPassword();
        var pwRemove = new Button { Content = "Remove" }.Does("settings.secrets.proxy_password"); pwRemove.SetResourceReference(StyleProperty, "Tab");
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

        proxyBypassBox = MakeTextBox("Bypass proxy for hosts", "example.com, *.local", _ => SaveProxy()).Sets("proxy.bypass");
        LabeledRow("Bypass hosts", proxyBypassBox, 220, parent: proxyPanel);
        optionsPanel.Children.Add(proxyPanel);

        userAgentBox = MakeTextBox("User agent", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["user-agent"] = tb.Text.Trim() }, userAgentErrorText)).Sets("user-agent");
        LabeledRow("User agent", userAgentBox, 220, engineBacked: true);
        userAgentErrorText = MakeErrorLine();
    }

    void SaveProxy()
    {
        var (addr, user, password) = DownloadsRules.Proxy(proxyAddressBox.Text);
        proxyAddressBox.Text = addr;
        if (user != null) proxyUserBox.Text = user;
        if (password != null) KeepProxyPassword(password);
        MutateSettings(s => s.Proxy = new()
        {
            Enabled = proxyBox.IsChecked == true,
            Address = addr,
            User = proxyUserBox.Text.Trim(),
            Bypass = DownloadsRules.Parts(proxyBypassBox.Text),
        });
    }

    void SaveProxyPassword()
    {
        string pw = proxyPasswordBox.Password;
        proxyPasswordBox.Clear();
        if (string.IsNullOrEmpty(pw)) { proxyPasswordStatus.Text = "Type a password first."; return; }
        KeepProxyPassword(pw);
    }

    void KeepProxyPassword(string pw)
    {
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
        byparrBox = new CheckBox { Content = "Byparr", Margin = new Thickness(0, 2, 0, 4) }.Sets("byparr.enabled");
        AutomationProperties.SetName(byparrBox, "Enable Byparr");
        byparrBox.Click += (_, _) => { UpdateVisibility(); SaveMainSettings(); };
        optionsPanel.Children.Add(byparrBox);

        byparrPanel = new StackPanel { Visibility = Visibility.Collapsed };
        byparrUrlBox = MakeTextBox("Byparr address", "http://localhost:8191", _ => SaveMainSettings()).Sets("byparr.url");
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
        addSite.Does("settings.secrets.sign_ins").SetResourceReference(StyleProperty, "Tab");
        addSite.Click += (_, _) => AddSiteSignIn();
        optionsPanel.Children.Add(addSite);
    }

    void RebuildSitesList()
    {
        sitesListPanel.Children.Clear();
        foreach (var site in DownloadSignIns.List(Client))
        {
            string host = site.Host;
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var remove = new Button { Content = "Remove", Margin = new Thickness(6, 0, 0, 0) }.Does("settings.secrets.sign_ins");
            remove.SetResourceReference(StyleProperty, "Tab");
            remove.Click += (_, _) =>
            {
                try { DownloadSignIns.Remove(host, Client); megaAnswer = null; megaAnswerRevision = null; RebuildSitesList(); _ = RefreshStateAsync(); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) { problem = "Site sign-in not removed: " + ex.Message; _ = RefreshStateAsync(); }
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = $"{site.Host} ({site.User})" + (lastState?.Accounts?.ContainsKey(host) == true ? ", needs your attention" : ""), VerticalAlignment = VerticalAlignment.Center });
            sitesListPanel.Children.Add(row);
        }
    }

    void AddSiteSignIn()
    {
        var result = ShowSiteSignInDialog(window);
        if (result == null) return;
        try
        {
            DownloadSignIns.Save(result.Value.Host, result.Value.User, result.Value.Password, Client);
            RebuildSitesList();
            if (DownloadSignIns.NormalizeHost(result.Value.Host) == DownloadSignIns.Mega && Client.Enabled) _ = CheckMegaAsync();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or ArgumentException)
        {
            problem = "Site sign-in not saved: " + ex.Message;
            _ = RefreshStateAsync();
        }
    }

    /// DL-21: modal dialog for adding a site sign-in with masked PasswordBox (SettingsSecret).
    static (string Host, string User, string Password)? ShowSiteSignInDialog(Window owner)
    {
        var dlg = new Window
        {
            Title = "Add site sign-in",
            Owner = owner,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = System.Windows.Media.Brushes.Transparent,
            Foreground = MainWindow.Hex("#E8EEF6"),
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12,
        };
#if DEBUG
        HiddenTrialPresentation.Prepare(dlg);
#endif
        dlg.SourceInitialized += (_, _) => MainWindow.ApplyAcrylic(dlg);
        var stack = new StackPanel { Margin = (Thickness)Application.Current.FindResource("AuxiliaryMargin") };
        var root = new Grid { Background = MainWindow.Tint(), Children = { stack } };
        dlg.Content = root;
        AuxiliaryWindows.Prepare(dlg, root);

        var hostBox = new TextBox { Tag = "files.example.com or *.example.com", Margin = new Thickness(0, 4, 0, 10) }.Does("settings.secrets.sign_ins");
        hostBox.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(hostBox, "Host");

        var userBox = new TextBox { Margin = new Thickness(0, 4, 0, 10) }.Does("settings.secrets.sign_ins");
        userBox.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(userBox, "User name");

        var passBox = new PasswordBox { Margin = new Thickness(0, 4, 0, 10) }.Does("settings.secrets.sign_ins");
        passBox.SetResourceReference(StyleProperty, "SettingsSecret");
        AutomationProperties.SetName(passBox, "Password");

        var errText = new TextBlock { FontSize = 11, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
        errText.SetResourceReference(TextBlock.ForegroundProperty, "RiskHigh");

        stack.Children.Add(new TextBlock { Text = "Host" });
        stack.Children.Add(hostBox);
        stack.Children.Add(new TextBlock { Text = "User name" });
        stack.Children.Add(userBox);
        stack.Children.Add(new TextBlock { Text = "Password (kept in Credential Manager)" });
        stack.Children.Add(passBox);
        stack.Children.Add(errText);

        (string Host, string User, string Password)? output = null;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) }.Does("window:close");
        cancel.SetResourceReference(StyleProperty, "AuxiliaryAction");
        var save = new Button { Content = "Save", IsDefault = true, Tag = "on" }.Does("settings.secrets.sign_ins");
        save.SetResourceReference(StyleProperty, "AuxiliaryAction");
        save.Click += (_, _) =>
        {
            string h = DownloadSignIns.NormalizeHost(hostBox.Text);
            string u = userBox.Text.Trim();
            if (h.Length == 0) { errText.Text = "Enter a host name."; errText.Visibility = Visibility.Visible; return; }
            if (u.Length == 0) { errText.Text = "Enter a user name."; errText.Visibility = Visibility.Visible; return; }
            output = (h, u, passBox.Password);
            passBox.Clear();
            dlg.DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        stack.Children.Add(buttons);
#if DEBUG
        if (SignInShownForVerification != null) { SignInShownForVerification(dlg); return null; }
#endif
        dlg.ShowDialog();
        return output;
    }

    void BuildUnpackSection()
    {
        SectionHeading("When finished");
        unpackBox = new CheckBox { Content = "Unpack finished archives", Margin = new Thickness(0, 2, 0, 4) }.Sets("unpack.enabled");
        AutomationProperties.SetName(unpackBox, "Unpack finished archives");
        unpackBox.Click += (_, _) => { UpdateVisibility(); SaveUnpack(); };
        optionsPanel.Children.Add(unpackBox);

        unpackRecycleBox = new CheckBox { Content = "Move the archive to the Recycle Bin afterwards", Margin = new Thickness(22, 2, 0, 4), Visibility = Visibility.Collapsed }.Sets("unpack.recycle");
        AutomationProperties.SetName(unpackRecycleBox, "Move unpacked archive to the Recycle Bin");
        unpackRecycleBox.Click += (_, _) => SaveUnpack();
        optionsPanel.Children.Add(unpackRecycleBox);
    }

    void SaveUnpack() => MutateSettings(s => s.Unpack = new() { Enabled = unpackBox.IsChecked == true, Recycle = unpackRecycleBox.IsChecked == true });

    void BuildAgentSection()
    {
        SectionHeading("Agent downloads");
        agentBox = new CheckBox { Content = "Agent downloads", Margin = new Thickness(0, 2, 0, 4) }.Sets("agent.enabled");
        AutomationProperties.SetName(agentBox, "Enable agent downloads");
        agentBox.Click += (_, _) => { UpdateVisibility(); SaveMainSettings(); };
        optionsPanel.Children.Add(agentBox);

        agentPanel = new StackPanel { Visibility = Visibility.Collapsed };
        agentDirBox = MakeTextBox("Agent folder", "", _ => SaveMainSettings()).Sets("agent.dir");
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = "Agent folder", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        Grid.SetColumn(agentDirBox, 1); row.Children.Add(agentDirBox);
        var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) }.Sets("agent.dir");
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
            var s = Client.ReadSettings();
            enableBox.IsChecked = Client.Enabled;
            dirBox.Text = s.Dir;
            foldersByTypeBox.IsChecked = s.Folders.Enabled;
            LoadMega(s.Mega);
            folderRules = s.Folders.Rules.Select(r => new DownloadsFolderRule { Name = r.Name, Types = r.Types.ToList(), Dir = r.Dir }).ToList();
            RebuildFolderRuleRows();

            atOnceBox.Show(s);
            SelectKey(connectionsBox, s.ConnectionsPerServer);
            SelectSpeed(downLimitCombo, s.MaxDownloadKbps);
            SelectSpeed(upLimitCombo, s.MaxUploadKbps);

            scheduleBox.IsChecked = s.Schedule.Enabled;
            for (int i = 0; i < 7; i++) scheduleDays[i].Tag = s.Schedule.Days.Contains(i + 1) ? "on" : null;
            scheduleFromBox.Text = s.Schedule.From;
            scheduleToBox.Text = s.Schedule.To;
            SelectSpeed(scheduleDownCombo, s.Schedule.MaxDownloadKbps);
            SelectSpeed(scheduleUpCombo, s.Schedule.MaxUploadKbps);

            var (seedMode, ratio, mins) = DownloadsRules.SeedingOf(s);
            SelectKey(seedingBox, seedMode);
            seedRatioBox.Text = ratio.ToString("0.##", CultureInfo.CurrentCulture);
            seedMinutesBox.Text = mins.ToString(CultureInfo.InvariantCulture);

            proxyBox.IsChecked = s.Proxy.Enabled;
            proxyAddressBox.Text = s.Proxy.Address;
            proxyUserBox.Text = s.Proxy.User;
            proxyBypassBox.Text = string.Join(", ", s.Proxy.Bypass);
            proxyPasswordStatus.Text = DownloadsSecrets.Saved(DownloadsSecrets.ProxyTarget) ? "Password saved in Credential Manager." : "No password saved.";

            byparrBox.IsChecked = s.Byparr.Enabled;
            byparrUrlBox.Text = s.Byparr.Url;
            linksPanel.Show(s);
            hostsDailyBox.IsChecked = s.Hosts.DailyUpdate;
            RebuildSitesList();

            unpackBox.IsChecked = s.Unpack.Enabled;
            unpackRecycleBox.IsChecked = s.Unpack.Recycle;

            agentBox.IsChecked = s.Agent.Enabled;
            agentDirBox.Text = DownloadsAgent.EffectiveDir(s);

            ShowPrograms();
            LoadEngineFieldsFromDisk();
            UpdateVisibility();
        }
        finally { building = false; }
    }

    void LoadEngineFieldsFromDisk()
    {
        bool was = building;
        building = true;
        try
        {
            var eng = Client.ReadSettings().Engine;
            string Val(string name) => eng.TryGetValue(name, out var v) ? v : EngineDefault(name);

            SelectKey(smallestPartBox, Val("min-split-size"));
            triesBox.Text = Val("max-tries");
            retryWaitBox.Text = Val("retry-wait");
            timeoutBox.Text = Val("timeout");
            lowestSpeedBox.Text = DownloadsRules.SpeedText(Val("lowest-speed-limit"));
            remoteTimeBox.IsChecked = string.Equals(Val("remote-time"), "true", StringComparison.OrdinalIgnoreCase);
            SelectKey(existsBox, DownloadsRules.Exists.Read(Val));

            SelectSpeed(perDownLimitCombo, DownloadsRules.SpeedOf(Val("max-download-limit")));
            SelectSpeed(perUpLimitCombo, DownloadsRules.SpeedOf(Val("max-upload-limit")));

            btPeersBox.Text = Val("bt-max-peers");
            btUploadSlotsBox.Text = Val("bt-max-upload-slots");
            btPortsBox.Text = Val("listen-port");
            dhtPortBox.Text = Val("dht-listen-port");
            dhtBox.IsChecked = string.Equals(Val("enable-dht"), "true", StringComparison.OrdinalIgnoreCase);
            dht6Box.IsChecked = string.Equals(Val("enable-dht6"), "true", StringComparison.OrdinalIgnoreCase);
            pexBox.IsChecked = string.Equals(Val("enable-peer-exchange"), "true", StringComparison.OrdinalIgnoreCase);
            lpdBox.IsChecked = string.Equals(Val("bt-enable-lpd"), "true", StringComparison.OrdinalIgnoreCase);
            utpBox.IsChecked = string.Equals(Val("enable-utp"), "true", StringComparison.OrdinalIgnoreCase);
            publicTrackersBox.IsChecked = string.Equals(Val("enable-public-trackers"), "true", StringComparison.OrdinalIgnoreCase);
            btTrackersBox.Text = Val("bt-tracker");
            SelectKey(encryptionBox, DownloadsRules.Encryption.Read(Val));
            magnetFilesBox.IsChecked = string.Equals(Val("pause-metadata"), "true", StringComparison.OrdinalIgnoreCase);
            userAgentBox.Text = Val("user-agent");

            foreach (var row in engineRows) row.IsEnabled = HasCatalogue;
            if (engineUnavailableNotice != null)
                engineUnavailableNotice.Visibility = HasCatalogue ? Visibility.Collapsed : Visibility.Visible;
        }
        finally { building = was; }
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
        s.ConnectionsPerServer = SelectedKey(connectionsBox, 8);
        s.Seeding = SelectedKey(seedingBox, "none");
        string ratioText = (seedRatioBox.Text ?? "").Trim().Replace(',', '.');
        if (double.TryParse(ratioText, NumberStyles.Float, CultureInfo.InvariantCulture, out double r)) s.SeedRatio = Math.Max(0, r);
        if (int.TryParse(seedMinutesBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int m)) s.SeedMinutes = Math.Max(0, m);
        s.Byparr = new() { Enabled = byparrBox.IsChecked == true, Url = DownloadsRules.OrByparr(byparrUrlBox.Text) };
        s.Agent = new() { Enabled = agentBox.IsChecked == true, Dir = DownloadsRules.AgentDir(s.Dir, agentDirBox.Text) };
        linksPanel.Write(s);
        s.Hosts.DailyUpdate = hostsDailyBox.IsChecked == true;
    });
}
