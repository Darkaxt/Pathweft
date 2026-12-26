using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer;

// DL-18..DL-21, DL-27..DL-29: Settings, Internet, Downloads page.
internal sealed partial class DownloadsSettingsView : StackPanel
{
    readonly SettingsWindow window;
    bool building;
    string problem;
    EngineOption[] engineCatalogue = [];
    Dictionary<string, EngineOption> engineByName = new(StringComparer.Ordinal);
    DownloadsState lastState;
    readonly DispatcherTimer statePollTimer;
    readonly List<UIElement> engineRows = [];
    readonly Dictionary<string, CheckBox> engineChecks = new(StringComparer.Ordinal);
    TextBlock engineUnavailableNotice;

    // DL-18, DL-19: single table of engine option names owned by friendly rows; Advanced excludes these.
    internal static readonly HashSet<string> FriendlyEngineOptions = new(StringComparer.Ordinal)
    {
        "dir", "max-concurrent-downloads", "max-connection-per-server",
        "max-overall-download-limit", "max-overall-upload-limit", "seed-ratio", "seed-time",
        "min-split-size", "max-tries", "retry-wait", "timeout", "lowest-speed-limit",
        "remote-time", "allow-overwrite", "auto-file-renaming",
        "max-download-limit", "max-upload-limit",
        "bt-max-peers", "bt-max-upload-slots", "listen-port", "dht-listen-port",
        "enable-dht", "enable-dht6", "enable-peer-exchange", "bt-enable-lpd", "enable-utp",
        "enable-public-trackers", "bt-tracker", "bt-require-crypto", "bt-force-encryption", "pause-metadata",
        "user-agent", "all-proxy", "no-proxy",
    };

    static readonly (string Text, int Value)[] SpeedLimitChoices =
    [
        ("No limit", 0), ("256 KB/s", 256), ("512 KB/s", 512), ("1 MB/s", 1024),
        ("2 MB/s", 2048), ("5 MB/s", 5120), ("10 MB/s", 10240), ("25 MB/s", 25600),
        ("50 MB/s", 51200), ("100 MB/s", 102400),
    ];

    static readonly (string Text, string Value)[] SmallestPartChoices =
    [
        ("1 MB", "1M"), ("5 MB", "5M"), ("10 MB", "10M"), ("20 MB", "20M"), ("50 MB", "50M"),
    ];

    static readonly (string Text, string Value)[] SeedingChoices =
    [
        ("Don't seed", "none"), ("Until a limit", "until"), ("Always", "always"),
    ];

    static readonly (string Text, string Value)[] ExistsChoices =
    [
        ("New name", "false"), ("Overwrite", "true"),
    ];

    static readonly (string Text, string Value)[] EncryptionChoices =
    [
        ("Allowed", "allowed"), ("Required", "required"), ("Full encryption", "full"),
    ];

    DownloadsClient Client => window.ServicesDownloads;
    bool HasCatalogue => engineCatalogue.Length > 0;
    string EngineDefault(string name) => engineByName.TryGetValue(name, out var o) ? (o.Default ?? "") : "";

    readonly CheckBox enableBox;
    readonly Button refreshButton, restartButton;
    readonly ItemsControl stateChips;
    readonly StackPanel optionsPanel;

    internal DownloadsSettingsView(SettingsWindow window)
    {
        this.window = window;
        statePollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        statePollTimer.Tick += async (_, _) => { statePollTimer.Stop(); await RefreshStateAsync(); };
        Unloaded += (_, _) => statePollTimer.Stop();

        var header = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
        refreshButton = new Button { Content = "Refresh", Margin = new Thickness(6, 0, 0, 0) };
        refreshButton.SetResourceReference(StyleProperty, "Tab");
        refreshButton.Click += async (_, _) => await RefreshAsync();
        DockPanel.SetDock(refreshButton, Dock.Right);
        header.Children.Add(refreshButton);

        restartButton = new Button { Content = "Restart", Margin = new Thickness(6, 0, 0, 0), Visibility = Visibility.Collapsed };
        restartButton.SetResourceReference(StyleProperty, "Tab");
        restartButton.ToolTip = "Restart the downloads service so changes that need a restart take effect";
        restartButton.Click += Restart_Click;
        DockPanel.SetDock(restartButton, Dock.Right);
        header.Children.Add(restartButton);

        enableBox = new CheckBox { Content = "Downloads service", VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(enableBox, "Enable Downloads service");
        enableBox.Click += Enable_Click;
        header.Children.Add(enableBox);
        Children.Add(header);

        stateChips = new ItemsControl { Margin = new Thickness(0, 0, 0, 6) };
        stateChips.SetResourceReference(ItemsControl.ItemTemplateProperty, "ServiceChipTemplate");
        stateChips.SetResourceReference(ItemsControl.ItemsPanelProperty, "ServiceChipPanel");
        AutomationProperties.SetName(stateChips, "Downloads service state");
        AutomationProperties.SetLiveSetting(stateChips, AutomationLiveSetting.Polite);
        Children.Add(stateChips);

        optionsPanel = new StackPanel { Visibility = Visibility.Collapsed };
        Children.Add(optionsPanel);

        BuildFoldersSection();
        BuildTransfersSection();
        BuildSpeedSection();
        BuildBitTorrentSection();
        BuildConnectionSection();
        BuildLinksSection();
        BuildHostsSection();
        BuildSitesSection();
        BuildUnpackSection();
        BuildAgentSection();
        BuildProgramsSection();
        BuildAdvancedSection();

        LoadFromDisk();
    }

    internal async Task RefreshAsync()
    {
        LoadFromDisk();
        await RefreshStateAsync(loadCatalogue: true);
    }

    /// Reads service state (and optionally engine option catalogue) without overwriting fields being edited.
    internal async Task RefreshStateAsync(bool loadCatalogue = false)
    {
        bool on = Client.Enabled, running = false;
        var chips = new List<SettingsWindow.ServiceChip>();
        restartButton.Visibility = Visibility.Collapsed;
        if (!on)
        {
            chips.Add(new("Off", Tone("Muted")));
            SetCatalogue([]);
        }
        else
        {
            bool alive = running = await Client.IsAliveAsync();
            var rpc = Client.ReadRpcInfo();
            chips.Add(new(alive ? "Running" : "Stopped", Tone(alive ? "Accent" : "RiskHigh")));
            if (alive && rpc is { Engine.Length: > 0 }) chips.Add(new(rpc.Value.Engine, null));
            if (alive)
            {
                try
                {
                    lastState = await Client.StateAsync();
                    if (lastState.Restart.Length > 0)
                    {
                        restartButton.Visibility = Visibility.Visible;
                        chips.Add(new("Restart needed", Tone("RiskCaution")));
                    }
                    if (lastState.Schedule is { On: true } sched)
                        chips.Add(new(string.IsNullOrEmpty(sched.Until) ? "Schedule active" : $"Schedule active until {sched.Until}", Tone("Accent")));
                    foreach (var kv in lastState.Refused)
                        chips.Add(new($"{kv.Key}: {kv.Value}", Tone("RiskHigh")));
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException)
                {
                    chips.Add(new("Service did not answer: " + ex.Message, Tone("RiskHigh")));
                }
                if (loadCatalogue || !HasCatalogue)
                {
                    try
                    {
                        var opts = await Client.EngineOptionsAsync();
                        SetCatalogue(opts);
                        LoadEngineFieldsFromDisk();
                    }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException)
                    {
                        chips.Add(new("Could not read engine options: " + ex.Message, Tone("RiskHigh")));
                    }
                }
                if (Client.ReadSettings().ClickNLoad.Enabled)
                {
                    await Client.ListAllPagedAsync(allowRestart: false);
                    if (Client.ClickNLoadProblem is { } busy) chips.Add(new(busy, Tone("RiskHigh")));
                }
            }
            else
            {
                SetCatalogue([]);
            }
        }
        if (!string.IsNullOrEmpty(Client.DamagedSettingsNotice)) chips.Add(new(Client.DamagedSettingsNotice, Tone("RiskCaution")));
        if (!string.IsNullOrEmpty(problem)) chips.Add(new(problem, Tone("RiskHigh")));
        stateChips.ItemsSource = chips;
        if (loadCatalogue || running != hostsUpdate.IsEnabled)
        {
            await ShowHostsAsync(running);
            await linksPanel.ShowSitesAsync(running);
        }
    }

    void SetCatalogue(EngineOption[] options)
    {
        engineCatalogue = options ?? [];
        engineByName = engineCatalogue.ToDictionary(o => o.Name, StringComparer.Ordinal);
        bool available = HasCatalogue;
        foreach (var row in engineRows) row.IsEnabled = available;
        foreach (var (name, box) in engineChecks)
            box.ToolTip = engineByName.TryGetValue(name, out var option) && !option.Live ? "Takes effect after a restart of the downloads service" : null;
        if (engineUnavailableNotice != null)
            engineUnavailableNotice.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
        RebuildAdvancedList();
    }

    async void Enable_Click(object sender, RoutedEventArgs e)
    {
        bool on = enableBox.IsChecked == true;
        UpdateVisibility();
        enableBox.IsEnabled = false;
        try
        {
            if (on) SaveMainSettings();
            if (!await Client.SetEnabledAsync(on))
                problem = Client.LastError ?? (on ? "The downloads service did not start." : "The downloads service did not stop.");
            else if (problem?.StartsWith("Settings not saved", StringComparison.Ordinal) != true) problem = null;
            await RefreshAsync();
        }
        finally { enableBox.IsEnabled = true; }
    }

    async void Restart_Click(object sender, RoutedEventArgs e)
    {
        restartButton.IsEnabled = false;
        try
        {
            bool ok = await Client.RestartAsync();
            problem = ok ? null : (Client.LastError ?? "The downloads service did not restart.");
            await RefreshAsync();
        }
        finally { restartButton.IsEnabled = true; }
    }

    bool MutateSettings(Action<DownloadsSettings> mutate)
    {
        if (building) return false;
        string before = problem;
        try
        {
            Client.UpdateSettings(mutate);
            if (problem?.StartsWith("Settings not saved", StringComparison.Ordinal) == true) problem = null;
            statePollTimer.Stop();
            statePollTimer.Start();
            if (problem != before || !string.IsNullOrEmpty(Client.DamagedSettingsNotice)) _ = RefreshStateAsync();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = "Settings not saved: " + ex.Message;
            _ = RefreshStateAsync();
            return false;
        }
    }

    /// Unified commit path for both friendly engine rows and Advanced (DL-18, DL-19):
    /// skips unchanged values, validates via CheckOptionsAsync, refuses on error or unreachable service, removes entries equal to engine default.
    internal async Task<bool> CommitEngineOptionsAsync(IReadOnlyDictionary<string, string> changes, TextBlock errorTarget = null)
    {
        if (building) return false;
        if (errorTarget != null) { errorTarget.Text = ""; errorTarget.Visibility = Visibility.Collapsed; }
        var current = Client.ReadSettings().Engine;
        var toCheck = new Dictionary<string, string>(StringComparer.Ordinal);
        bool anyChange = false;
        foreach (var (name, raw) in changes)
        {
            string val = raw?.Trim() ?? "";
            string def = EngineDefault(name);
            string existing = current.TryGetValue(name, out var e) ? e : def;
            if (string.Equals(val, existing, StringComparison.Ordinal)) continue;
            anyChange = true;
            if (!string.Equals(val, def, StringComparison.Ordinal) && val.Length > 0)
                toCheck[name] = val;
        }
        if (!anyChange) return true;

        if (toCheck.Count > 0)
        {
            try
            {
                var errs = await Client.CheckOptionsAsync(toCheck, "engine");
                if (errs.Count > 0)
                {
                    string msg = string.Join("; ", errs.Values.Where(v => !string.IsNullOrEmpty(v)));
                    if (errorTarget != null) { errorTarget.Text = msg; errorTarget.Visibility = Visibility.Visible; }
                    else { problem = msg; _ = RefreshStateAsync(); }
                    return false;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                string msg = "Could not check option with the service: " + ex.Message;
                if (errorTarget != null) { errorTarget.Text = msg; errorTarget.Visibility = Visibility.Visible; }
                else { problem = msg; _ = RefreshStateAsync(); }
                return false;
            }
        }

        return MutateSettings(s =>
        {
            foreach (var (name, raw) in changes)
            {
                string val = raw?.Trim() ?? "";
                string def = EngineDefault(name);
                if (val.Length == 0 || string.Equals(val, def, StringComparison.Ordinal)) s.Engine.Remove(name);
                else s.Engine[name] = val;
            }
        });
    }

    Brush Tone(string key) => TryFindResource(key) as Brush;

    TextBlock SectionHeading(string title, StackPanel parent = null)
    {
        var tb = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6) };
        (parent ?? optionsPanel).Children.Add(tb);
        return tb;
    }

    Border RestartChip()
    {
        var b = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BackgroundProperty, "Palette.14FFFFFF");
        var t = new TextBlock { Text = "After a restart", FontSize = 10 };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Palette.8A97AA");
        b.Child = t;
        return b;
    }

    TextBlock MakeErrorLine(StackPanel parent = null)
    {
        var tb = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 4) };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "RiskHigh");
        (parent ?? optionsPanel).Children.Add(tb);
        return tb;
    }

    Grid LabeledRow(string label, FrameworkElement field, double fieldWidth = 180, bool restart = false, StackPanel parent = null, bool engineBacked = false)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = fieldWidth > 0 ? new GridLength(fieldWidth) : new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        left.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        if (restart) left.Children.Add(RestartChip());
        row.Children.Add(left);
        Grid.SetColumn(field, 1);
        row.Children.Add(field);
        (parent ?? optionsPanel).Children.Add(row);
        if (engineBacked) engineRows.Add(row);
        return row;
    }

    ComboBox MakeStringCombo(string name, (string Text, string Value)[] choices, Action onChange)
    {
        var combo = new ComboBox { DisplayMemberPath = "Value" };
        combo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(combo, name);
        foreach (var (text, value) in choices) combo.Items.Add(new KeyValuePair<string, string>(value, text));
        combo.SelectionChanged += (_, _) => { if (!building) onChange(); };
        return combo;
    }

    ComboBox MakeIntCombo(string name, (string Text, int Value)[] choices, Action onChange)
    {
        var combo = new ComboBox { DisplayMemberPath = "Value" };
        combo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(combo, name);
        foreach (var (text, value) in choices) combo.Items.Add(new KeyValuePair<int, string>(value, text));
        combo.SelectionChanged += (_, _) => { if (!building) onChange(); };
        return combo;
    }

    /// Speed picker with standard choices, dynamic custom value entry ("3,000 KB/s"), and "Other…" prompt.
    ComboBox MakeSpeedCombo(string label, Action<int> onChanged, StackPanel parent = null, bool engineBacked = false)
    {
        int current = 0;
        var combo = new ComboBox { DisplayMemberPath = "Value" };
        combo.SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(combo, label);
        foreach (var (text, value) in SpeedLimitChoices) combo.Items.Add(new KeyValuePair<int, string>(value, text));
        combo.Items.Add(new KeyValuePair<int, string>(-1, "Other…"));
        combo.SelectionChanged += (_, _) =>
        {
            if (building || combo.SelectedItem is not KeyValuePair<int, string> kv) return;
            if (kv.Key == -1)
            {
                string typed = PromptDialog.Ask(window, label, "Speed limit in KB/s (0 for no limit):", current > 0 ? current.ToString(CultureInfo.InvariantCulture) : "", "Set");
                if (typed != null && int.TryParse(typed.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out int n) && n >= 0)
                {
                    current = n;
                    SelectSpeed(combo, n);
                    onChanged(n);
                }
                else
                {
                    SelectSpeed(combo, current);
                }
                return;
            }
            if (kv.Key != current) { current = kv.Key; onChanged(kv.Key); }
        };
        combo.Tag = new Action<int>(v => current = v);
        LabeledRow(label, combo, 160, parent: parent, engineBacked: engineBacked);
        return combo;
    }

    void SelectSpeed(ComboBox combo, int kbps)
    {
        bool was = building;
        building = true;
        try
        {
            if (combo.Tag is Action<int> setCurrent) setCurrent(kbps);
            var match = combo.Items.Cast<KeyValuePair<int, string>>().FirstOrDefault(x => x.Key == kbps);
            if (!string.IsNullOrEmpty(match.Value)) { combo.SelectedItem = match; return; }
            if (kbps > 0)
            {
                var custom = new KeyValuePair<int, string>(kbps, $"{kbps.ToString("N0", CultureInfo.CurrentCulture)} KB/s");
                int otherIdx = combo.Items.Count - 1;
                combo.Items.Insert(Math.Max(0, otherIdx), custom);
                combo.SelectedItem = custom;
                return;
            }
            combo.SelectedIndex = 0;
        }
        finally { building = was; }
    }

    TextBox MakeTextBox(string name, string placeholder, Action<TextBox> onCommit, string tip = null)
    {
        var box = new TextBox { VerticalContentAlignment = VerticalAlignment.Center, Tag = placeholder, ToolTip = tip };
        box.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(box, name);
        box.LostFocus += (_, _) => { if (!building) onCommit(box); };
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; if (!building) onCommit(box); } };
        return box;
    }

    static void SelectKey<T>(ComboBox combo, T key)
    {
        var match = combo.Items.Cast<KeyValuePair<T, string>>().FirstOrDefault(x => EqualityComparer<T>.Default.Equals(x.Key, key));
        if (!string.IsNullOrEmpty(match.Value)) combo.SelectedItem = match;
        else if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    static T SelectedKey<T>(ComboBox combo, T fallback) =>
        combo.SelectedItem is KeyValuePair<T, string> kv ? kv.Key : fallback;

#if DEBUG
    internal CheckBox EnableBoxForVerification => enableBox;
    internal StackPanel OptionsPanelForVerification => optionsPanel;
    internal Button RestartButtonForVerification => restartButton;
    internal string[] StateChipsForVerification => (stateChips.ItemsSource as IEnumerable<SettingsWindow.ServiceChip> ?? []).Select(c => c.Text).ToArray();
    internal CheckBox UnpackBoxForVerification => unpackBox;
    internal CheckBox UnpackRecycleBoxForVerification => unpackRecycleBox;
    internal CheckBox FoldersByTypeBoxForVerification => foldersByTypeBox;
    internal CheckBox ScheduleBoxForVerification => scheduleBox;
    internal TextBox ScheduleFromForVerification => scheduleFromBox;
    internal TextBlock ScheduleErrorForVerification => scheduleErrorText;
    internal ComboBox DownLimitComboForVerification => downLimitCombo;
    internal DownloadsAtOnce AtOnceForVerification => atOnceBox;
    internal CheckBox ProxyBoxForVerification => proxyBox;
    internal TextBox ProxyAddressForVerification => proxyAddressBox;
    internal CheckBox AgentBoxForVerification => agentBox;
    internal TextBox AdvancedFilterForVerification => advancedFilterBox;
    internal int AdvancedItemCountForVerification => advancedList.Items.Count;
    internal ListView AdvancedListForVerification => advancedList;
    internal Button AdvancedHeaderForVerification => advancedHeaderBtn;
    internal bool EngineRowsEnabledForVerification => engineRows.All(r => r.IsEnabled);
    internal TextBlock TriesErrorForVerification => triesErrorText;
    internal TextBox TriesBoxForVerification => triesBox;
#endif
}
