using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace FileExplorer;

// HOST-02, HOST-03 (docs/DOWNLOADS-HOSTS.md): the file hosts Pathweft takes links of, their update and the folder for own host files.
internal sealed partial class DownloadsSettingsView
{
    CheckBox hostsDailyBox;
    Button hostsUpdate;
    ListView hostsList;
    readonly TextBlock hostsStatus = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 4) };

    void BuildHostsSection()
    {
        SectionHeading("File hosts");
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Site", CellTemplate = HostCell(nameof(HostRow.Name)), Width = 220 });
        view.Columns.Add(new GridViewColumn { Header = "Sites", CellTemplate = HostCell(nameof(HostRow.Sites)), Width = 60 });
        view.Columns.Add(new GridViewColumn { Header = "Version", CellTemplate = HostCell(nameof(HostRow.Version)), Width = 70 });
        view.Columns.Add(new GridViewColumn { Header = "From", CellTemplate = HostCell(nameof(HostRow.From), nameof(HostRow.Damaged)), Width = 170 });
        hostsList = new ListView { View = view, MaxHeight = 260, SelectionMode = SelectionMode.Single, Background = System.Windows.Media.Brushes.Transparent, Margin = new Thickness(0, 0, 0, 6) };
        VirtualizingPanel.SetIsVirtualizing(hostsList, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(hostsList, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(hostsList.Does("capabilities"), "File hosts");
        PassWheelOn(hostsList);
        optionsPanel.Children.Add(hostsList);

        hostsDailyBox = new CheckBox { Content = "Update hosts once a day", Margin = new Thickness(0, 2, 0, 4), ToolTip = "Host files from Pathweft's repository on GitHub, each checked against its SHA-256" }.Sets("hosts.dailyUpdate");
        AutomationProperties.SetName(hostsDailyBox, "Update hosts once a day");
        hostsDailyBox.Click += (_, _) => SaveMainSettings();
        optionsPanel.Children.Add(hostsDailyBox);

        var buttons = new WrapPanel();
        hostsUpdate = new Button { Content = "Update hosts" };
        hostsUpdate.Does("settings.do=update_hosts").SetResourceReference(StyleProperty, "Tab");
        hostsUpdate.Click += async (_, _) => await UpdateHostsAsync();
        var folder = new Button { Content = "Open the hosts folder", Margin = new Thickness(6, 0, 0, 0), ToolTip = "A host file (.js) put there works for the next link" };
        folder.Does("window:hosts_folder").SetResourceReference(StyleProperty, "Tab");
        folder.Click += (_, _) => OpenHostsFolder();
        buttons.Children.Add(hostsUpdate); buttons.Children.Add(folder);
        optionsPanel.Children.Add(buttons);
        AutomationProperties.SetLiveSetting(hostsStatus, AutomationLiveSetting.Polite);
        optionsPanel.Children.Add(hostsStatus);
    }

    void SayHosts(string text, bool good)
    {
        hostsStatus.Text = text ?? "";
        hostsStatus.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        hostsStatus.SetResourceReference(TextBlock.ForegroundProperty, good ? "Muted" : "RiskHigh");
    }

    /// The list as the running service has it; empty while it is stopped.
    internal async Task ShowHostsAsync(bool running)
    {
        DownloadHost[] hosts = [];
        if (running)
        {
            try { hosts = await Client.HostsAsync(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { SayHosts("The host list could not be read: " + ex.Message, false); }
        }
        hostsUpdate.IsEnabled = running;
        // What needs a look comes first: a file with a problem, then the user's own files.
        hostsList.ItemsSource = hosts
            .OrderBy(h => h.Problem != null ? 0 : h.Origin == "folder" ? 1 : 2)
            .ThenBy(h => string.IsNullOrEmpty(h.Name) ? h.Id : h.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(h => new HostRow(string.IsNullOrEmpty(h.Name) ? h.Id : h.Name, h.Sites > 1 ? h.Sites.ToString("N0") : null, h.Script ? h.Version.ToString() : null, h.Problem ?? OriginText(h.Origin), h.Problem != null))
            .ToArray();
        hostsList.Visibility = hosts.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// One line of the table: a site, or a family of sites with their number.
    sealed record HostRow(string Name, string Sites, string Version, string From, bool Damaged)
    {
        public string AccessibleName => string.Join(", ", new[] { Name, Sites != null ? Sites + " sites" : "", Version != null ? "version " + Version : "", From }.Where(t => t.Length > 0));
    }

    internal static DataTemplate HostCell(string property, string red = null)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(property));
        text.SetBinding(ToolTipProperty, new Binding(property));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var template = new DataTemplate { VisualTree = text };
        if (red == null) return template;
        text.Name = "Text";
        var damaged = new DataTrigger { Binding = new Binding(red), Value = true };
        damaged.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("RiskHigh"), "Text"));
        template.Triggers.Add(damaged);
        return template;
    }

    static string OriginText(string origin) => origin switch { "folder" => "from your folder", "update" => "updated", _ => "came with Pathweft" };

    internal async Task UpdateHostsAsync()
    {
        hostsUpdate.IsEnabled = false;
        SayHosts("Looking for newer host files…", true);
        try
        {
            int changed = await Client.UpdateHostsAsync();
            await ShowHostsAsync(true);
            SayHosts(changed == 0 ? "The hosts are up to date." : changed == 1 ? "1 host file updated." : $"{changed} host files updated.", true);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { SayHosts(ex.Message, false); }
        finally { hostsUpdate.IsEnabled = true; }
    }

    void OpenHostsFolder()
    {
        string folder = Path.Combine(Client.DownloadsDir, "hosts");
        try
        {
            Directory.CreateDirectory(folder);
#if DEBUG
            if (FolderOpenedForVerification != null) { FolderOpenedForVerification(folder); return; }
#endif
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { SayHosts("The folder could not be opened: " + ex.Message, false); }
    }

#if DEBUG
    internal Action<string> FolderOpenedForVerification;
    internal string[] HostRowsForVerification => [.. hostsList.Items.OfType<HostRow>().Select(r => string.Join(" | ", r.Name, r.Sites, r.Version, r.From))];
    internal ListView HostsListForVerification => hostsList;
    internal string HostsStatusForVerification => hostsStatus.Text;
    internal CheckBox HostsDailyForVerification => hostsDailyBox;
#endif
}
