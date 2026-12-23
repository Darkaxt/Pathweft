using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer;

// DL-18..DL-21, DL-27..DL-29: Settings, Internet, Downloads page.
internal sealed partial class DownloadsSettingsView : StackPanel
{
    readonly SettingsWindow window;
    bool building;
    string problem;
    EngineOption[] engineCatalogue = [];
    DownloadsState lastState;

    // DL-18, DL-19: single table of engine option names owned by friendly rows; Advanced excludes these.
    internal static readonly HashSet<string> FriendlyEngineOptions = new(StringComparer.Ordinal)
    {
        "dir", "max-concurrent-downloads", "max-connection-per-server",
        "max-overall-download-limit", "max-overall-upload-limit", "seed-ratio", "seed-time",
        "min-split-size", "max-tries", "retry-wait", "timeout", "lowest-speed-limit",
        "remote-time", "allow-overwrite", "auto-file-renaming",
        "max-download-limit", "max-upload-limit",
        "bt-max-peers", "max-upload-limit-bt", "bt-max-open-files", "listen-port", "dht-listen-port",
        "enable-dht", "enable-dht6", "enable-peer-exchange", "bt-enable-lpd", "enable-utp",
        "bt-tracker", "bt-min-crypto-level", "bt-require-crypto", "pause-metadata",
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
        ("Allowed", "allowed"), ("Preferred", "preferred"), ("Required", "required"),
    ];

    DownloadsClient Client => window.ServicesDownloads;

    readonly CheckBox enableBox;
    readonly Button refreshButton, restartButton;
    readonly ItemsControl stateChips;
    readonly StackPanel optionsPanel;

    internal DownloadsSettingsView(SettingsWindow window)
    {
        this.window = window;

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
        BuildSitesSection();
        BuildUnpackSection();
        BuildAgentSection();
        BuildAdvancedSection();

        LoadFromDisk();
    }

    internal async Task RefreshAsync()
    {
        LoadFromDisk();
        bool on = Client.Enabled;
        var chips = new List<SettingsWindow.ServiceChip>();
        restartButton.Visibility = Visibility.Collapsed;
        if (!on)
        {
            chips.Add(new("Off", Tone("Muted")));
        }
        else
        {
            bool alive = await Client.IsAliveAsync();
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
                catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
                try
                {
                    engineCatalogue = await Client.EngineOptionsAsync();
                    RebuildAdvancedList();
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
                if (Client.ReadSettingsMerged().ClickNLoad.Enabled)
                {
                    await Client.ListAllPagedAsync(allowRestart: false);
                    if (Client.ClickNLoadProblem is { } busy) chips.Add(new(busy, Tone("RiskHigh")));
                }
            }
        }
        if (!string.IsNullOrEmpty(problem)) chips.Add(new(problem, Tone("RiskHigh")));
        stateChips.ItemsSource = chips;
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

    void MutateSettings(Action<DownloadsSettings> mutate)
    {
        if (building) return;
        string before = problem;
        try
        {
            Client.UpdateSettings(mutate);
            if (problem?.StartsWith("Settings not saved", StringComparison.Ordinal) == true) problem = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = "Settings not saved: " + ex.Message;
        }
        if (problem != before) _ = RefreshAsync();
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

    Grid LabeledRow(string label, FrameworkElement field, double fieldWidth = 180, bool restart = false, StackPanel parent = null)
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

    TextBox MakeTextBox(string name, string placeholder, Action onCommit, string tip = null)
    {
        var box = new TextBox { VerticalContentAlignment = VerticalAlignment.Center, Tag = placeholder, ToolTip = tip };
        box.SetResourceReference(StyleProperty, "AuxiliaryText");
        AutomationProperties.SetName(box, name);
        box.LostFocus += (_, _) => { if (!building) onCommit(); };
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; if (!building) onCommit(); } };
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

    static string FormatKbps(int kbps) => kbps <= 0 ? "0" : kbps.ToString(CultureInfo.InvariantCulture);

    static int ParseKbps(string text, int fallback = 0)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        text = text.Trim();
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return Math.Max(0, n);
        return fallback;
    }

#if DEBUG
    internal CheckBox EnableBoxForVerification => enableBox;
    internal StackPanel OptionsPanelForVerification => optionsPanel;
    internal Button RestartButtonForVerification => restartButton;
    internal string[] StateChipsForVerification => (stateChips.ItemsSource as IEnumerable<SettingsWindow.ServiceChip> ?? []).Select(c => c.Text).ToArray();
    internal CheckBox UnpackBoxForVerification => unpackBox;
    internal CheckBox UnpackRecycleBoxForVerification => unpackRecycleBox;
    internal CheckBox FoldersByTypeBoxForVerification => foldersByTypeBox;
    internal CheckBox ScheduleBoxForVerification => scheduleBox;
    internal CheckBox ProxyBoxForVerification => proxyBox;
    internal CheckBox AgentBoxForVerification => agentBox;
    internal TextBox AdvancedFilterForVerification => advancedFilterBox;
    internal int AdvancedItemCountForVerification => advancedList.Items.Count;
#endif
}
