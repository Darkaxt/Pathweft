using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace FileExplorer;

/// DL-14, DL-17: TorBox (key in Credential Manager only) and Click'n'Load controls, embedded in DownloadsSettingsView.
internal sealed partial class DownloadsLinksPanel : StackPanel
{
    readonly Func<DownloadsClient> client;
    readonly Action changed;
    readonly CheckBox torBox, clickNLoad;
    readonly StackPanel details = new() { Visibility = Visibility.Collapsed };
    readonly PasswordBox key = new() { ToolTip = "From torbox.app, Settings. Pathweft keeps it in Windows Credential Manager only." };
    readonly Button remove, check;
    readonly ItemsControl chips = new() { Margin = new Thickness(0, 2, 0, 2) };
    readonly ComboBox use = new() { DisplayMemberPath = "Value" };
    bool showing;

    internal DownloadsLinksPanel(Func<DownloadsClient> client, Action changed)
    {
        this.client = client;
        this.changed = changed;
        torBox = Switch("TorBox", "Enable TorBox", "Torrents, magnet links and links of file hosts are fetched by your TorBox account and downloaded from there").Sets("torbox.enabled");
        torBox.Click += (_, _) => _ = ShowSitesAsync(true);
        key.Does("settings.secrets.torbox_key").SetResourceReference(StyleProperty, "SettingsSecret");
        AutomationProperties.SetName(key, "TorBox API key");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
        Button Action(string text, string does, Action click)
        {
            var b = new Button { Content = text }.Does(does);
            b.SetResourceReference(StyleProperty, "Tab");
            b.Click += (_, _) => click();
            buttons.Children.Add(b);
            return b;
        }
        Action("Save", "settings.secrets.torbox_key", () => SaveKey());
        remove = Action("Remove", "settings.secrets.torbox_key", RemoveKey);
        check = Action("Check", "settings.do=check_torbox", () => _ = CheckAsync());
        check.ToolTip = "Asks TorBox for your plan and its sites again";
        var keyRow = Row("API key", new GridLength(170), key, new GridLength(1, GridUnitType.Star));
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(buttons, 2);
        keyRow.Children.Add(buttons);
        details.Children.Add(keyRow);
        chips.SetResourceReference(ItemsControl.ItemTemplateProperty, "ServiceChipTemplate");
        chips.SetResourceReference(ItemsControl.ItemsPanelProperty, "ServiceChipPanel");
        AutomationProperties.SetName(chips, "TorBox state");
        AutomationProperties.SetLiveSetting(chips, AutomationLiveSetting.Polite);
        details.Children.Add(chips);
        use.Sets("torbox.use").SetResourceReference(StyleProperty, "PreviewClipCombo");
        AutomationProperties.SetName(use, "Use TorBox for");
        foreach (var (text, value) in DownloadsRules.TorBoxUses) use.Items.Add(new KeyValuePair<string, string>(value, text));
        use.SelectionChanged += (_, _) => { if (!showing) this.changed(); };
        details.Children.Add(Row("Use TorBox for", new GridLength(1, GridUnitType.Star), use, new GridLength(160)));
        BuildSites();
        Children.Add(details);
        clickNLoad = Switch("Click'n'Load", "Enable Click'n'Load", "The Click'n'Load button of a web page opens the Add box with its links. It uses the same port as JDownloader (9666).").Sets("clicknload.enabled");
    }

    CheckBox Switch(string text, string name, string tip)
    {
        var box = new CheckBox { Content = text, Margin = new Thickness(0, 8, 0, 4), ToolTip = tip };
        AutomationProperties.SetName(box, name);
        box.Click += (_, _) => { ShowDetails(); changed(); };
        Children.Add(box);
        return box;
    }

    static Grid Row(string label, GridLength labelWidth, FrameworkElement field, GridLength fieldWidth)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = labelWidth });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = fieldWidth });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        Grid.SetColumn(field, 1);
        row.Children.Add(field);
        return row;
    }

    internal void Show(DownloadsSettings s)
    {
        showing = true;
        try
        {
            torBox.IsChecked = s.TorBox.Enabled;
            use.SelectedItem = use.Items.Cast<KeyValuePair<string, string>>().First(x => x.Key == s.TorBox.Use);
            clickNLoad.IsChecked = s.ClickNLoad.Enabled;
            ShowDetails();
            ShowState(null, false);
        }
        finally { showing = false; }
    }

    internal void Write(DownloadsSettings s)
    {
        s.TorBox = new() { Enabled = torBox.IsChecked == true, Use = use.SelectedItem is KeyValuePair<string, string> u ? u.Key : "both" };
        s.ClickNLoad = new() { Enabled = clickNLoad.IsChecked == true };
    }

    void ShowDetails() => details.Visibility = torBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    void ShowState(string message, bool good)
    {
        bool saved = TorBoxKey.Saved;
        remove.IsEnabled = check.IsEnabled = saved;
        var now = new List<SettingsWindow.ServiceChip> { new(saved ? "Key saved" : "No key", Tone(saved ? "NetworkAllowed" : "RiskCaution")) };
        if (message != null) now.Add(new(message, Tone(good ? "Accent" : "RiskHigh")));
        chips.ItemsSource = now;
    }

    Brush Tone(string name) => TryFindResource(name) as Brush;

    internal Task SaveKey()
    {
        string typed = key.Password.Trim();
        key.Clear();
        if (typed.Length == 0) { ShowState("Paste a key first", false); return Task.CompletedTask; }
        try { TorBoxKey.Save(typed); }
        catch (System.ComponentModel.Win32Exception ex) { ShowState("Credential Manager refused it: " + ex.Message, false); return Task.CompletedTask; }
        return CheckAsync();
    }

    internal void RemoveKey()
    {
        try { TorBoxKey.Remove(); ShowSites([]); ShowState(null, false); }
        catch (System.ComponentModel.Win32Exception ex) { ShowState("Credential Manager refused it: " + ex.Message, false); }
    }

    async Task CheckAsync()
    {
        check.IsEnabled = false;
        chips.ItemsSource = new[] { new SettingsWindow.ServiceChip("Checking…", Tone("Accent")) };
        try
        {
            var (ok, message) = await client().CheckTorBoxAsync();
            ShowState(message, ok);
            if (ok) await ReadSitesAsync();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { ShowState(ex.Message, false); }
    }

#if DEBUG
    internal CheckBox TorBoxForVerification => torBox;
    internal bool DetailsShownForVerification => details.Visibility == Visibility.Visible;
    internal string[] ChipsForVerification => (chips.ItemsSource as IEnumerable<SettingsWindow.ServiceChip> ?? []).Select(c => c.Text).ToArray();
    internal Task SaveKeyForVerification(string typed) { key.Password = typed; return SaveKey(); }
    internal bool KeyBoxEmptyForVerification => key.Password.Length == 0;
    internal void ClickTorBoxForVerification() { torBox.IsChecked = torBox.IsChecked != true; torBox.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }
#endif
}
