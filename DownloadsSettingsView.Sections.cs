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
    ComboBox concurrentBox, connectionsBox, smallestPartBox, existsBox;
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
        dirBox = MakeTextBox("Download folder", DownloadsSettings.DefaultDir(), _ => SaveMainSettings());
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

            var nameBox = MakeTextBox("Rule name", "Name", tb => { if (rule.Name != tb.Text.Trim()) { rule.Name = tb.Text.Trim(); SaveFolderRules(); } });
            nameBox.Text = rule.Name;
            nameBox.Margin = new Thickness(0, 0, 4, 0);
            row.Children.Add(nameBox);

            var typesBox = MakeTextBox("File endings", "mkv, mp4", tb =>
            {
                var next = tb.Text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(t => t.TrimStart('.').ToLowerInvariant()).Distinct().ToList();
                if (!rule.Types.SequenceEqual(next)) { rule.Types = next; SaveFolderRules(); }
            });
            typesBox.Text = string.Join(", ", rule.Types);
            typesBox.Margin = new Thickness(0, 0, 4, 0);
            Grid.SetColumn(typesBox, 1); row.Children.Add(typesBox);

            var targetBox = MakeTextBox("Rule folder", "Inside download folder", tb => { if (rule.Dir != tb.Text.Trim()) { rule.Dir = tb.Text.Trim(); SaveFolderRules(); } });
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
        engineUnavailableNotice = new TextBlock { Text = "Start the downloads service to change engine options.", Margin = new Thickness(0, 0, 0, 6) };
        engineUnavailableNotice.SetResourceReference(StyleProperty, "Hint");
        optionsPanel.Children.Add(engineUnavailableNotice);

        concurrentBox = MakeIntCombo("Simultaneous downloads", Enumerable.Range(1, 16).Select(n => (n.ToString(CultureInfo.InvariantCulture), n)).ToArray(), SaveMainSettings);
        LabeledRow("Simultaneous downloads", concurrentBox, 160);
        connectionsBox = MakeIntCombo("Connections per server", Enumerable.Range(1, 16).Select(n => (n.ToString(CultureInfo.InvariantCulture), n)).ToArray(), SaveMainSettings);
        LabeledRow("Connections per server", connectionsBox, 160);

        smallestPartBox = MakeStringCombo("Smallest part per connection", SmallestPartChoices, () => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["min-split-size"] = SelectedKey(smallestPartBox, EngineDefault("min-split-size")) }));
        LabeledRow("Smallest part per connection", smallestPartBox, 160, engineBacked: true);

        triesBox = MakeTextBox("Tries", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["max-tries"] = tb.Text.Trim() }, triesErrorText), "0 means unlimited");
        LabeledRow("Tries", triesBox, 160, engineBacked: true);
        triesErrorText = MakeErrorLine();

        retryWaitBox = MakeTextBox("Wait between tries (seconds)", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["retry-wait"] = tb.Text.Trim() }, retryWaitErrorText));
        LabeledRow("Wait between tries (seconds)", retryWaitBox, 160, engineBacked: true);
        retryWaitErrorText = MakeErrorLine();

        timeoutBox = MakeTextBox("Give up after no answer (seconds)", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["timeout"] = tb.Text.Trim() }, timeoutErrorText));
        LabeledRow("Give up after no answer (seconds)", timeoutBox, 160, engineBacked: true);
        timeoutErrorText = MakeErrorLine();

        lowestSpeedBox = MakeTextBox("Drop servers slower than (KB/s)", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["lowest-speed-limit"] = FormatEngineSpeed(tb.Text) }, lowestSpeedErrorText));
        LabeledRow("Drop servers slower than (KB/s)", lowestSpeedBox, 160, engineBacked: true);
        lowestSpeedErrorText = MakeErrorLine();

        remoteTimeBox = EngineCheck("Keep the server's file date", "remote-time");

        existsBox = MakeStringCombo("When the file exists", ExistsChoices, () =>
        {
            bool overwrite = SelectedKey(existsBox, "false") == "true";
            _ = CommitEngineOptionsAsync(new Dictionary<string, string>
            {
                ["allow-overwrite"] = overwrite ? "true" : "false",
                ["auto-file-renaming"] = overwrite ? "false" : "true",
            });
        });
        LabeledRow("When the file exists", existsBox, 160, engineBacked: true);
    }

    void BuildSpeedSection()
    {
        SectionHeading("Speed");
        downLimitCombo = MakeSpeedCombo("Global download limit", kbps => MutateSettings(s => s.MaxDownloadKbps = kbps));
        upLimitCombo = MakeSpeedCombo("Global upload limit", kbps => MutateSettings(s => s.MaxUploadKbps = kbps));
        perDownLimitCombo = MakeSpeedCombo("Limit per download, down", kbps => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["max-download-limit"] = kbps <= 0 ? "0" : $"{kbps}K" }), engineBacked: true);
        perUpLimitCombo = MakeSpeedCombo("Limit per download, up", kbps => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["max-upload-limit"] = kbps <= 0 ? "0" : $"{kbps}K" }), engineBacked: true);

        scheduleBox = new CheckBox { Content = "Speed schedule", Margin = new Thickness(0, 8, 0, 4) };
        AutomationProperties.SetName(scheduleBox, "Enable speed schedule");
        scheduleBox.Click += (_, _) => { UpdateVisibility(); SaveSchedule(); };
        optionsPanel.Children.Add(scheduleBox);

        schedulePanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 4) };
        var daysRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 6) };
        string[] dayNames = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
        for (int i = 0; i < 7; i++)
        {
            var btn = new Button { Content = dayNames[i], Margin = new Thickness(0, 0, 4, 0) };
            btn.SetResourceReference(StyleProperty, "Tab");
            AutomationProperties.SetName(btn, dayNames[i]);
            btn.Click += (_, _) => { btn.Tag = (btn.Tag as string) == "on" ? null : "on"; SaveSchedule(); };
            scheduleDays[i] = btn;
            daysRow.Children.Add(btn);
        }
        schedulePanel.Children.Add(daysRow);
        scheduleFromBox = MakeTextBox("Schedule from", "08:00", _ => SaveSchedule());
        LabeledRow("From (HH:mm)", scheduleFromBox, 120, parent: schedulePanel);
        scheduleToBox = MakeTextBox("Schedule to", "18:00", _ => SaveSchedule());
        LabeledRow("To (HH:mm)", scheduleToBox, 120, parent: schedulePanel);
        scheduleErrorText = MakeErrorLine(schedulePanel);
        scheduleDownCombo = MakeSpeedCombo("Scheduled download limit", _ => SaveSchedule(), parent: schedulePanel);
        scheduleUpCombo = MakeSpeedCombo("Scheduled upload limit", _ => SaveSchedule(), parent: schedulePanel);
        optionsPanel.Children.Add(schedulePanel);
    }

    static bool TryParseScheduleTime(string raw, out string normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var parts = raw.Trim().Split(':');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int m)) return false;
        if (h < 0 || h > 23 || m < 0 || m > 59) return false;
        normalized = $"{h:00}:{m:00}";
        return true;
    }

    void SaveSchedule()
    {
        if (building) return;
        scheduleErrorText.Text = "";
        scheduleErrorText.Visibility = Visibility.Collapsed;
        if (!TryParseScheduleTime(scheduleFromBox.Text, out string from))
        {
            scheduleErrorText.Text = "Enter a valid start time from 00:00 to 23:59.";
            scheduleErrorText.Visibility = Visibility.Visible;
            return;
        }
        if (!TryParseScheduleTime(scheduleToBox.Text, out string to))
        {
            scheduleErrorText.Text = "Enter a valid end time from 00:00 to 23:59.";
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
        seedingBox = MakeStringCombo("BitTorrent seeding", SeedingChoices, () => { UpdateVisibility(); SaveMainSettings(); });
        LabeledRow("Seeding", seedingBox, 160);

        seedingLimitRow = new StackPanel { Visibility = Visibility.Collapsed };
        seedRatioBox = MakeTextBox("Seed ratio", "1.0", _ => SaveMainSettings(), "0 means no ratio limit");
        LabeledRow("Stop at ratio", seedRatioBox, 160, parent: seedingLimitRow);
        seedMinutesBox = MakeTextBox("Seed minutes", "60", _ => SaveMainSettings(), "0 means no time limit");
        LabeledRow("Stop after minutes", seedMinutesBox, 160, parent: seedingLimitRow);
        optionsPanel.Children.Add(seedingLimitRow);

        btPeersBox = MakeTextBox("Peers per torrent", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["bt-max-peers"] = tb.Text.Trim() }, btPeersErrorText));
        LabeledRow("Peers per torrent", btPeersBox, 160, engineBacked: true);
        btPeersErrorText = MakeErrorLine();

        btUploadSlotsBox = MakeTextBox("Upload slots", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["bt-max-upload-slots"] = tb.Text.Trim() }, btUploadSlotsErrorText));
        LabeledRow("Upload slots", btUploadSlotsBox, 160, restart: true, engineBacked: true);
        btUploadSlotsErrorText = MakeErrorLine();

        btPortsBox = MakeTextBox("Peer listening ports", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["listen-port"] = tb.Text.Trim() }, btPortsErrorText));
        LabeledRow("Peer ports", btPortsBox, 160, restart: true, engineBacked: true);
        btPortsErrorText = MakeErrorLine();

        dhtPortBox = MakeTextBox("DHT listening port", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["dht-listen-port"] = tb.Text.Trim() }, dhtPortErrorText));
        LabeledRow("DHT port", dhtPortBox, 160, restart: true, engineBacked: true);
        dhtPortErrorText = MakeErrorLine();

        dhtBox = EngineCheck("DHT", "enable-dht");
        dht6Box = EngineCheck("DHT over IPv6", "enable-dht6");
        pexBox = EngineCheck("Peer exchange", "enable-peer-exchange");
        lpdBox = EngineCheck("Local peers", "bt-enable-lpd");
        utpBox = EngineCheck("uTP", "enable-utp");
        publicTrackersBox = EngineCheck("Public trackers", "enable-public-trackers");

        btTrackersBox = MakeTextBox("More trackers", "Comma-separated URLs", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["bt-tracker"] = tb.Text.Trim() }, btTrackersErrorText));
        LabeledRow("More trackers", btTrackersBox, 220, engineBacked: true);
        btTrackersErrorText = MakeErrorLine();

        encryptionBox = MakeStringCombo("BitTorrent encryption", EncryptionChoices, () =>
        {
            string mode = SelectedKey(encryptionBox, "allowed");
            _ = CommitEngineOptionsAsync(new Dictionary<string, string>
            {
                ["bt-require-crypto"] = mode is "required" or "full" ? "true" : "false",
                ["bt-force-encryption"] = mode == "full" ? "true" : "false",
            });
        });
        LabeledRow("Encryption", encryptionBox, 160, engineBacked: true);
        magnetFilesBox = EngineCheck("Choose the files of a magnet link before it starts", "pause-metadata");
    }

    CheckBox EngineCheck(string label, string option)
    {
        var box = new CheckBox { Content = label, Margin = new Thickness(0, 3, 0, 3) };
        box.Click += (_, _) => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { [option] = box.IsChecked == true ? "true" : "false" });
        optionsPanel.Children.Add(box);
        engineRows.Add(box);
        engineChecks[option] = box;
        return box;
    }

    void BuildConnectionSection()
    {
        SectionHeading("Connection");
        proxyBox = new CheckBox
        {
            Content = "Use a proxy",
            Margin = new Thickness(0, 2, 0, 4),
            ToolTip = "Torrents reach their peers directly, only trackers and web seeds use the proxy.",
        };
        AutomationProperties.SetName(proxyBox, "Use a proxy");
        proxyBox.Click += (_, _) => { UpdateVisibility(); SaveProxy(); };
        optionsPanel.Children.Add(proxyBox);

        proxyPanel = new StackPanel { Visibility = Visibility.Collapsed };
        proxyAddressBox = MakeTextBox("Proxy address", "http://host:port or socks5://host:port", _ => SaveProxy());
        LabeledRow("Proxy address", proxyAddressBox, 220, parent: proxyPanel);
        proxyUserBox = MakeTextBox("Proxy user name", "", _ => SaveProxy());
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

        proxyBypassBox = MakeTextBox("Bypass proxy for hosts", "example.com, *.local", _ => SaveProxy());
        LabeledRow("Bypass hosts", proxyBypassBox, 220, parent: proxyPanel);
        optionsPanel.Children.Add(proxyPanel);

        userAgentBox = MakeTextBox("User agent", "", tb => _ = CommitEngineOptionsAsync(new Dictionary<string, string> { ["user-agent"] = tb.Text.Trim() }, userAgentErrorText));
        LabeledRow("User agent", userAgentBox, 220, engineBacked: true);
        userAgentErrorText = MakeErrorLine();
    }

    void SaveProxy()
    {
        string addr = proxyAddressBox.Text.Trim();
        if (addr.Length > 0 && !addr.Contains("://", StringComparison.Ordinal))
        {
            addr = "http://" + addr;
            proxyAddressBox.Text = addr;
        }
        // DL-20: a sign-in inside the address goes to its own places; the settings and the engine's session file never hold it.
        int start = addr.IndexOf("://", StringComparison.Ordinal) + 3, at = addr.LastIndexOf('@');
        if (addr.Length > 0 && at >= start)
        {
            string[] signIn = addr[start..at].Split(':', 2);
            proxyAddressBox.Text = addr = addr[..start] + addr[(at + 1)..];
            if (signIn[0].Length > 0) proxyUserBox.Text = Uri.UnescapeDataString(signIn[0]);
            if (signIn.Length == 2 && signIn[1].Length > 0) KeepProxyPassword(Uri.UnescapeDataString(signIn[1]));
        }
        MutateSettings(s => s.Proxy = new()
        {
            Enabled = proxyBox.IsChecked == true,
            Address = addr,
            User = proxyUserBox.Text.Trim(),
            Bypass = proxyBypassBox.Text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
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
        byparrBox = new CheckBox { Content = "Byparr", Margin = new Thickness(0, 2, 0, 4) };
        AutomationProperties.SetName(byparrBox, "Enable Byparr");
        byparrBox.Click += (_, _) => { UpdateVisibility(); SaveMainSettings(); };
        optionsPanel.Children.Add(byparrBox);

        byparrPanel = new StackPanel { Visibility = Visibility.Collapsed };
        byparrUrlBox = MakeTextBox("Byparr address", "http://localhost:8191", _ => SaveMainSettings());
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
        foreach (var site in DownloadSignIns.List(Client))
        {
            string host = site.Host;
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var remove = new Button { Content = "Remove", Margin = new Thickness(6, 0, 0, 0) };
            remove.SetResourceReference(StyleProperty, "Tab");
            remove.Click += (_, _) =>
            {
                try { DownloadSignIns.Remove(host, Client); RebuildSitesList(); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) { problem = "Site sign-in not removed: " + ex.Message; _ = RefreshStateAsync(); }
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = $"{site.Host} ({site.User})", VerticalAlignment = VerticalAlignment.Center });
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

        var hostBox = new TextBox { Tag = "files.example.com or *.example.com", Margin = new Thickness(0, 4, 0, 10) };
        hostBox.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(hostBox, "Host");

        var userBox = new TextBox { Margin = new Thickness(0, 4, 0, 10) };
        userBox.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(userBox, "User name");

        var passBox = new PasswordBox { Margin = new Thickness(0, 4, 0, 10) };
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
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        cancel.SetResourceReference(StyleProperty, "AuxiliaryAction");
        var save = new Button { Content = "Save", IsDefault = true, Tag = "on" };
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
        dlg.ShowDialog();
        return output;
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
        agentDirBox = MakeTextBox("Agent folder", "", _ => SaveMainSettings());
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
            var s = Client.ReadSettings();
            enableBox.IsChecked = Client.Enabled;
            dirBox.Text = s.Dir;
            foldersByTypeBox.IsChecked = s.Folders.Enabled;
            folderRules = s.Folders.Rules.Select(r => new DownloadsFolderRule { Name = r.Name, Types = r.Types.ToList(), Dir = r.Dir }).ToList();
            RebuildFolderRuleRows();

            SelectKey(concurrentBox, s.MaxConcurrent);
            SelectKey(connectionsBox, s.ConnectionsPerServer);
            SelectSpeed(downLimitCombo, s.MaxDownloadKbps);
            SelectSpeed(upLimitCombo, s.MaxUploadKbps);

            scheduleBox.IsChecked = s.Schedule.Enabled;
            for (int i = 0; i < 7; i++) scheduleDays[i].Tag = s.Schedule.Days.Contains(i + 1) ? "on" : null;
            scheduleFromBox.Text = s.Schedule.From;
            scheduleToBox.Text = s.Schedule.To;
            SelectSpeed(scheduleDownCombo, s.Schedule.MaxDownloadKbps);
            SelectSpeed(scheduleUpCombo, s.Schedule.MaxUploadKbps);

            string seedMode = s.Seeding is "ratio1" or "hour1" ? "until" : s.Seeding;
            SelectKey(seedingBox, seedMode);
            double ratio = s.Seeding == "hour1" ? 0 : s.Seeding == "ratio1" ? 1.0 : s.SeedRatio;
            int mins = s.Seeding == "ratio1" ? 0 : s.Seeding == "hour1" ? 60 : s.SeedMinutes;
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
            lowestSpeedBox.Text = StripSpeedSuffix(Val("lowest-speed-limit"));
            remoteTimeBox.IsChecked = string.Equals(Val("remote-time"), "true", StringComparison.OrdinalIgnoreCase);
            SelectKey(existsBox, string.Equals(Val("allow-overwrite"), "true", StringComparison.OrdinalIgnoreCase) ? "true" : "false");

            SelectSpeed(perDownLimitCombo, ParseSpeedKbps(Val("max-download-limit")));
            SelectSpeed(perUpLimitCombo, ParseSpeedKbps(Val("max-upload-limit")));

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
            string enc = string.Equals(Val("bt-force-encryption"), "true", StringComparison.OrdinalIgnoreCase) ? "full"
                : string.Equals(Val("bt-require-crypto"), "true", StringComparison.OrdinalIgnoreCase) ? "required" : "allowed";
            SelectKey(encryptionBox, enc);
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
        s.MaxConcurrent = SelectedKey(concurrentBox, 5);
        s.ConnectionsPerServer = SelectedKey(connectionsBox, 8);
        s.Seeding = SelectedKey(seedingBox, "none");
        string ratioText = (seedRatioBox.Text ?? "").Trim().Replace(',', '.');
        if (double.TryParse(ratioText, NumberStyles.Float, CultureInfo.InvariantCulture, out double r)) s.SeedRatio = Math.Max(0, r);
        if (int.TryParse(seedMinutesBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int m)) s.SeedMinutes = Math.Max(0, m);
        s.Byparr = new() { Enabled = byparrBox.IsChecked == true, Url = string.IsNullOrWhiteSpace(byparrUrlBox.Text) ? "http://localhost:8191" : byparrUrlBox.Text.Trim() };
        s.Agent = new()
        {
            Enabled = agentBox.IsChecked == true,
            Dir = agentDirBox.Text?.Trim() is { Length: > 0 } ad && !ad.Equals(DownloadsAgent.EffectiveDir(new() { Dir = s.Dir }), StringComparison.OrdinalIgnoreCase) ? ad : "",
        };
        linksPanel.Write(s);
        s.Hosts.DailyUpdate = hostsDailyBox.IsChecked == true;
    });

    static string FormatEngineSpeed(string kbpsText)
    {
        if (string.IsNullOrWhiteSpace(kbpsText)) return "0";
        return int.TryParse(kbpsText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 0 ? $"{n}K" : "0";
    }

    static string StripSpeedSuffix(string raw) => string.IsNullOrWhiteSpace(raw) || raw == "0" ? "0" : raw.TrimEnd('K', 'k');

    static int ParseSpeedKbps(string raw) =>
        int.TryParse(StripSpeedSuffix(raw), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? Math.Max(0, n) : 0;
}
