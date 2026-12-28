using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileExplorer;

// DL-33 (docs/DOWNLOADS.md): the sites TorBox fetches from, with its notes and what is left of today's share.
internal sealed partial class DownloadsLinksPanel
{
    ListView sites;

    void BuildSites()
    {
        var view = new GridView();
        void Column(string header, string property, double width, string red = null) => view.Columns.Add(new GridViewColumn { Header = header, CellTemplate = DownloadsSettingsView.HostCell(property, red), Width = width });
        Column("Site", nameof(SiteRow.Name), 150);
        Column("State", nameof(SiteRow.State), 190, nameof(SiteRow.Off));
        Column("Links left", nameof(SiteRow.Links), 80, nameof(SiteRow.UsedUp));
        Column("Traffic left", nameof(SiteRow.Traffic), 130, nameof(SiteRow.UsedUp));
        sites = new ListView { View = view, MaxHeight = 260, SelectionMode = SelectionMode.Single, Background = System.Windows.Media.Brushes.Transparent, Margin = new Thickness(0, 4, 0, 6), Visibility = Visibility.Collapsed };
        VirtualizingPanel.SetIsVirtualizing(sites, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(sites, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(sites.Does("settings.do=torbox_sites"), "Sites TorBox fetches from");
        DownloadsSettingsView.PassWheelOn(sites);
        details.Children.Add(sites);
    }

    /// When the page opens: asked only while TorBox is on and has a key.
    internal async Task ShowSitesAsync(bool running)
    {
        if (!running || torBox.IsChecked != true || !TorBoxKey.Saved) { ShowSites([]); return; }
        try { await ReadSitesAsync(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { ShowState(ex.Message, false); }
    }

    async Task ReadSitesAsync()
    {
        var read = await client().TorBoxSitesAsync();
        // The key may have been removed while TorBox answered.
        ShowSites(TorBoxKey.Saved ? read : []);
    }

    void ShowSites(TorBoxSite[] list)
    {
        sites.ItemsSource = list.OrderBy(s => s.Up ? 0 : 1).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => new SiteRow(s)).ToArray();
        sites.Visibility = list.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    sealed class SiteRow(TorBoxSite s)
    {
        static string Left(long used, long limit, Func<long, string> text) => limit <= 0 ? null : $"{text(Math.Max(0, limit - used))} of {text(limit)}";
        public string Name => s.Name;
        public string State => !s.Up ? s.Note == null ? "Switched off by TorBox" : "Switched off: " + s.Note : s.Note ?? (s.Stream ? "Works, video or music" : "Works");
        public bool Off => !s.Up;
        public string Links => Left(s.LinksUsed, s.LinksLimit, n => n.ToString("N0"));
        public string Traffic => Left(s.BytesUsed, s.BytesLimit, n => DrivePresentation.Size(n));
        public bool UsedUp => s.LinksLimit > 0 && s.LinksUsed >= s.LinksLimit || s.BytesLimit > 0 && s.BytesUsed >= s.BytesLimit;
        public string AccessibleName => string.Join(", ", new[] { Name, State, Links == null ? "" : Links + " links left", Traffic == null ? "" : Traffic + " traffic left" }.Where(t => t.Length > 0));
    }

#if DEBUG
    internal string[] SiteRowsForVerification => [.. sites.Items.OfType<SiteRow>().Select(r => string.Join(" | ", r.Name, r.State, r.Links, r.Traffic, r.UsedUp))];
    internal ListView SitesForVerification => sites;
#endif
}
