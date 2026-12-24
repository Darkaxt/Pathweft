using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer;

// HOST-02, HOST-03 (docs/DOWNLOADS-HOSTS.md): the file hosts Pathweft takes links of, their update and the folder for own host files.
internal sealed partial class DownloadsSettingsView
{
    CheckBox hostsDailyBox;
    Button hostsUpdate;
    readonly StackPanel hostsRows = new() { Margin = new Thickness(0, 0, 0, 4) };
    readonly TextBlock hostsSingle = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) };
    readonly TextBlock hostsBuiltIn = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) }, hostsStatus = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 4) };

    void BuildHostsSection()
    {
        SectionHeading("File hosts");
        AutomationProperties.SetName(hostsRows, "File hosts");
        optionsPanel.Children.Add(hostsRows);
        hostsSingle.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        optionsPanel.Children.Add(hostsSingle);
        hostsBuiltIn.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        optionsPanel.Children.Add(hostsBuiltIn);

        hostsDailyBox = new CheckBox { Content = "Update hosts once a day", Margin = new Thickness(0, 2, 0, 4), ToolTip = "Host files from Pathweft's repository on GitHub, each checked against its SHA-256" };
        AutomationProperties.SetName(hostsDailyBox, "Update hosts once a day");
        hostsDailyBox.Click += (_, _) => SaveMainSettings();
        optionsPanel.Children.Add(hostsDailyBox);

        var buttons = new WrapPanel();
        hostsUpdate = new Button { Content = "Update hosts" };
        hostsUpdate.SetResourceReference(StyleProperty, "Tab");
        hostsUpdate.Click += async (_, _) => await UpdateHostsAsync();
        var folder = new Button { Content = "Open the hosts folder", Margin = new Thickness(6, 0, 0, 0), ToolTip = "A host file (.js) put there works for the next link" };
        folder.SetResourceReference(StyleProperty, "Tab");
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
        hostsRows.Children.Clear();
        // A row for what has something to say: a file of the user's own, a problem, a family of sites. The rest are names in one line.
        bool Row(DownloadHost h) => h.Problem != null || h.Origin == "folder" || h.Sites > 1;
        string[] single = [.. hosts.Where(h => h.Script && !Row(h)).Select(h => string.IsNullOrEmpty(h.Name) ? h.Id : h.Name).Order(StringComparer.CurrentCultureIgnoreCase)];
        hostsSingle.Text = single.Length == 0 ? "" : (single.Length == 1 ? "1 more site: " : $"{single.Length} more sites: ") + string.Join(", ", single);
        hostsSingle.Visibility = single.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var host in hosts.Where(Row).OrderBy(h => h.Name ?? h.Id, StringComparer.CurrentCultureIgnoreCase))
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(host.Name) ? host.Id : host.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            var about = new TextBlock { Text = (host.Sites > 1 ? $"{host.Sites} sites · " : "") + $"Version {host.Version} · {OriginText(host.Origin)}", Margin = new Thickness(12, 0, 0, 0) };
            about.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Grid.SetColumn(about, 1); row.Children.Add(about);
            if (host.Problem != null)
            {
                row.RowDefinitions.Add(new RowDefinition()); row.RowDefinitions.Add(new RowDefinition());
                var problem = new TextBlock { Text = host.Problem, FontSize = 11, TextWrapping = TextWrapping.Wrap };
                problem.SetResourceReference(TextBlock.ForegroundProperty, "RiskHigh");
                Grid.SetRow(problem, 1); Grid.SetColumnSpan(problem, 2); row.Children.Add(problem);
            }
            hostsRows.Children.Add(row);
        }
        string[] own = [.. hosts.Where(h => !h.Script && h.Problem == null).Select(h => h.Name).Order(StringComparer.CurrentCultureIgnoreCase)];
        hostsBuiltIn.Text = own.Length == 0 ? "" : "Part of the service: " + string.Join(", ", own);
        hostsBuiltIn.Visibility = own.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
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
    internal string[] HostRowsForVerification => [.. hostsRows.Children.OfType<Grid>().Select(g => string.Join(" | ", g.Children.OfType<TextBlock>().Select(t => t.Text)))];
    internal string HostsStatusForVerification => hostsStatus.Text;
    internal string HostsSingleForVerification => hostsSingle.Text;
    internal string HostsBuiltInForVerification => hostsBuiltIn.Text;
    internal CheckBox HostsDailyForVerification => hostsDailyBox;
#endif
}
