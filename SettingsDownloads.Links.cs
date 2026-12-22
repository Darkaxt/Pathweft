using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer;

// DL-14, DL-17: Settings > Services > Downloads: TorBox (its key goes only to Credential Manager) and Click'n'Load.
public partial class SettingsWindow
{
    CheckBox downloadsTorBoxBox, downloadsClickBox;
    StackPanel downloadsTorBoxPanel;
    PasswordBox downloadsTorBoxKey;
    Button downloadsTorBoxRemove, downloadsTorBoxCheck;
    ItemsControl downloadsTorBoxChips;
    ComboBox downloadsTorBoxUse;
    internal Task DownloadsTorBoxWork = Task.CompletedTask;

    static readonly (string Text, string Value)[] TorBoxChoices = [("Torrents and hosters", "both"), ("Torrents, magnets", "torrents"), ("Hoster links", "hosters")];

    void BuildDownloadsLinks()
    {
        downloadsTorBoxBox = LinksSwitch("TorBox", "Enable TorBox", "Torrents, magnet links and links of file hosts are fetched by your TorBox account and downloaded from there");
        downloadsTorBoxPanel = new StackPanel { Visibility = Visibility.Collapsed };
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = "API key", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        downloadsTorBoxKey = new PasswordBox { ToolTip = "From torbox.app, Settings. Pathweft keeps it in Windows Credential Manager only." };
        downloadsTorBoxKey.SetResourceReference(StyleProperty, "SettingsSecret");
        AutomationProperties.SetName(downloadsTorBoxKey, "TorBox API key");
        Grid.SetColumn(downloadsTorBoxKey, 1);
        row.Children.Add(downloadsTorBoxKey);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
        Button Action(string text, RoutedEventHandler click)
        {
            var b = new Button { Content = text };
            b.SetResourceReference(StyleProperty, "Tab");
            b.Click += click;
            buttons.Children.Add(b);
            return b;
        }
        Action("Save", (_, _) => SaveTorBoxKey());
        downloadsTorBoxRemove = Action("Remove", (_, _) => RemoveTorBoxKey());
        downloadsTorBoxCheck = Action("Check", (_, _) => DownloadsTorBoxWork = CheckTorBoxAsync());
        Grid.SetColumn(buttons, 2);
        row.Children.Add(buttons);
        downloadsTorBoxPanel.Children.Add(row);
        downloadsTorBoxChips = new ItemsControl { Margin = new Thickness(0, 2, 0, 2), ItemTemplate = TryFindResource("ServiceChipTemplate") as DataTemplate, ItemsPanel = TryFindResource("ServiceChipPanel") as ItemsPanelTemplate };
        AutomationProperties.SetName(downloadsTorBoxChips, "TorBox state");
        AutomationProperties.SetLiveSetting(downloadsTorBoxChips, AutomationLiveSetting.Polite);
        downloadsTorBoxPanel.Children.Add(downloadsTorBoxChips);
        downloadsTorBoxUse = DownloadsStringChoice("Use TorBox for", TorBoxChoices);
        // DownloadsStringChoice adds its row to the options; this one belongs under the switch.
        var use = (Grid)downloadsTorBoxUse.Parent;
        downloadsOptionsPanel.Children.Remove(use);
        downloadsTorBoxPanel.Children.Add(use);
        downloadsOptionsPanel.Children.Add(downloadsTorBoxPanel);

        downloadsClickBox = LinksSwitch("Click'n'Load", "Enable Click'n'Load", "The Click'n'Load button of a web page opens the Add box with its links. It uses the same port as JDownloader (9666).");
    }

    CheckBox LinksSwitch(string text, string name, string tip)
    {
        var box = new CheckBox { Content = text, Margin = new Thickness(0, 8, 0, 4), ToolTip = tip };
        AutomationProperties.SetName(box, name);
        box.Click += (_, _) => { UpdateDownloadsVisibility(); SaveDownloadsSettings(); };
        downloadsOptionsPanel.Children.Add(box);
        return box;
    }

    void ShowDownloadsLinks(DownloadsSettings s)
    {
        downloadsTorBoxBox.IsChecked = s.TorBox.Enabled;
        downloadsTorBoxUse.SelectedItem = downloadsTorBoxUse.Items.Cast<KeyValuePair<string, string>>().First(x => x.Key == s.TorBox.Use);
        downloadsClickBox.IsChecked = s.ClickNLoad.Enabled;
        ShowTorBoxState(null, false);
    }

    void ShowTorBoxState(string message, bool good)
    {
        bool saved = TorBoxKey.Saved;
        downloadsTorBoxRemove.IsEnabled = downloadsTorBoxCheck.IsEnabled = saved;
        var chips = new List<ServiceChip> { new(saved ? "Key saved" : "No key", ServiceBrush(saved ? "NetworkAllowed" : "RiskCaution")) };
        if (message != null) chips.Add(new(message, ServiceBrush(good ? "Accent" : "RiskHigh")));
        downloadsTorBoxChips.ItemsSource = chips;
    }

    void SaveTorBoxKey()
    {
        string key = downloadsTorBoxKey.Password.Trim();
        downloadsTorBoxKey.Clear();
        if (key.Length == 0) { ShowTorBoxState("Paste a key first", false); return; }
        try { TorBoxKey.Save(key); }
        catch (System.ComponentModel.Win32Exception ex) { ShowTorBoxState("Credential Manager refused it: " + ex.Message, false); return; }
        DownloadsTorBoxWork = CheckTorBoxAsync();
    }

    void RemoveTorBoxKey()
    {
        try { TorBoxKey.Remove(); ShowTorBoxState(null, false); }
        catch (System.ComponentModel.Win32Exception ex) { ShowTorBoxState("Credential Manager refused it: " + ex.Message, false); }
    }

    async Task CheckTorBoxAsync()
    {
        downloadsTorBoxCheck.IsEnabled = false;
        downloadsTorBoxChips.ItemsSource = new[] { new ServiceChip("Checking…", ServiceBrush("Accent")) };
        try
        {
            var (ok, message) = await ServicesDownloads.CheckTorBoxAsync();
            ShowTorBoxState(message, ok);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { ShowTorBoxState(ex.Message, false); }
    }

#if DEBUG
    internal CheckBox DownloadsTorBoxForVerification => downloadsTorBoxBox;
    internal StackPanel DownloadsTorBoxPanelForVerification => downloadsTorBoxPanel;
    internal string[] DownloadsTorBoxChipsForVerification => (downloadsTorBoxChips.ItemsSource as IEnumerable<ServiceChip> ?? []).Select(c => c.Text).ToArray();
    internal void DownloadsTorBoxSaveForVerification(string key) { downloadsTorBoxKey.Password = key; SaveTorBoxKey(); }
    internal void DownloadsTorBoxRemoveForVerification() => RemoveTorBoxKey();
    internal bool DownloadsTorBoxKeyEmptyForVerification => downloadsTorBoxKey.Password.Length == 0;
#endif
}
