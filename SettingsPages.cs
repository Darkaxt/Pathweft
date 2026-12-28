using System.ComponentModel;
using System.Windows;
using System.Windows.Data;

namespace FileExplorer;

// SETTINGS-01, SETTINGS-03: one table of Settings pages, grouped by section, with each page's card and open action.
public partial class SettingsWindow
{
    internal enum SettingsPage
    {
        Appearance,
        Layout,
        Windows,
        StartMenu,
        Browsing,
        Previews,
        Transfers,
        Index,
        History,
        Downloads,
        Network,
        NetworkAlerts,
        NetworkRecording,
        NetworkProtect,
        ControlD,
        Thermals,
        Laptop,
        Lights,
        Actions,
        Automation,
        Notices,
        Data,
        About,
    }

    internal sealed class SettingsPageEntry : INotifyPropertyChanged
    {
        bool visible = true;
        public SettingsPage Page { get; init; }
        public string Group { get; init; }
        public string Title { get; init; }
        public FrameworkElement Card { get; init; }
        public Action OnOpen { get; init; }
        public bool Visible
        {
            get => visible;
            set { if (visible == value) return; visible = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Visible))); }
        }
        public event PropertyChangedEventHandler PropertyChanged;
        public override string ToString() => Title;
    }

    SettingsPageEntry[] pageEntries;
    ListCollectionView pagesView;
    bool startMenuBuilt, thermalsBuilt;

    internal SettingsPage CurrentPage => (SettingsCategories.SelectedItem as SettingsPageEntry)?.Page ?? SettingsPage.Appearance;
    internal IReadOnlyList<SettingsPageEntry> PageEntries => pageEntries;

    void BuildPages()
    {
        pageEntries =
        [
            new() { Page = SettingsPage.Appearance, Group = "General", Title = "Appearance", Card = AppearanceCard },
            new() { Page = SettingsPage.Layout, Group = "General", Title = "Layout", Card = LayoutCard },
            new() { Page = SettingsPage.Windows, Group = "General", Title = "Windows", Card = WindowsCard, OnOpen = RefreshFolderIntegration },
            new() { Page = SettingsPage.StartMenu, Group = "General", Title = "Start menu", Card = StartMenuCard, OnOpen = () => { ShowStartMenuPage(); startMenuBuilt = true; } },
            new() { Page = SettingsPage.Notices, Group = "General", Title = "Notices", Card = NoticesCard, OnOpen = () => NoticesHost.Content ??= new Notices.NoticesPage() },
            new() { Page = SettingsPage.Browsing, Group = "Files", Title = "Browsing", Card = BrowsingCard },
            new() { Page = SettingsPage.Previews, Group = "Files", Title = "Previews", Card = PreviewsCard, OnOpen = () => { if (IsLoaded) RefreshGameFiles(); } },
            new() { Page = SettingsPage.Transfers, Group = "Files", Title = "Transfers", Card = TransfersCard },
            new() { Page = SettingsPage.Index, Group = "Files", Title = "File index", Card = IndexCard, OnOpen = () => { if (IsLoaded) _ = RefreshIndex(); } },
            new() { Page = SettingsPage.History, Group = "Files", Title = "Tags and history", Card = HistoryCard },
            new() { Page = SettingsPage.Downloads, Group = "Internet", Title = "Downloads", Card = DownloadsCard, OnOpen = OpenDownloadsPage },
            new() { Page = SettingsPage.Network, Group = "Internet", Title = "Network monitor", Card = NetworkCard, OnOpen = () => { if (IsLoaded) _ = RefreshNetworkService(); } },
            new() { Page = SettingsPage.NetworkAlerts, Group = "Internet", Title = "Network alerts", Card = NetworkAlertsCard, OnOpen = () => NetworkAlertsHost.Content ??= new NetworkAlertsPage() },
            new() { Page = SettingsPage.NetworkRecording, Group = "Internet", Title = "Network recording", Card = NetworkRecordingCard, OnOpen = () => NetworkRecordingHost.Content ??= new NetworkRecordingPage() },
            new() { Page = SettingsPage.NetworkProtect, Group = "Internet", Title = "Network protect", Card = NetworkProtectCard, OnOpen = () => NetworkProtectHost.Content ??= new NetworkProtectPage() },
            new() { Page = SettingsPage.ControlD, Group = "Internet", Title = "Control D", Card = ControlDCard, OnOpen = ShowControlD },
            new() { Page = SettingsPage.Thermals, Group = "Hardware", Title = "Thermals", Card = ThermalsCard, OnOpen = () => { ShowThermalsPage(); thermalsBuilt = true; if (IsLoaded) _ = RefreshHardwareService(); } },
            new() { Page = SettingsPage.Laptop, Group = "Hardware", Title = "Laptop", Card = LaptopCard, OnOpen = () => LaptopHost.Content ??= new Thermals.LaptopView(), Visible = laptopHere },
            new() { Page = SettingsPage.Lights, Group = "Hardware", Title = "Lights", Card = LightsCard, OnOpen = BuildLightsPage, Visible = lightsHere || ambientHere || engineHere },
            new() { Page = SettingsPage.Actions, Group = "Automation", Title = "Actions", Card = ActionsCard, OnOpen = () => MacrosHost.Content ??= new Macros.MacrosPage() },
            new() { Page = SettingsPage.Automation, Group = "Automation", Title = "Automation", Card = AutomationCard, OnOpen = () => AutomationPage.Content ??= NewAutomationsPage() },
            new() { Page = SettingsPage.Data, Group = "Pathweft", Title = "Data and reset", Card = DataCard, OnOpen = () => { BackupHost.Content ??= new SettingsBackupPage(main); RefreshStorage(); } },
            new() { Page = SettingsPage.About, Group = "Pathweft", Title = "About", Card = AboutCard },
        ];

        pagesView = new ListCollectionView(pageEntries);
        pagesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SettingsPageEntry.Group)));
        pagesView.Filter = o => ((SettingsPageEntry)o).Visible;
        SettingsCategories.ItemsSource = pagesView;
        SettingsCategories.SelectionChanged += (_, _) =>
        {
            if (SettingsCategories.SelectedItem is not SettingsPageEntry entry) return;
            entry.OnOpen?.Invoke();
            foreach (UIElement card in SettingsCards.Children)
                card.Visibility = ReferenceEquals(card, entry.Card) ? Visibility.Visible : Visibility.Collapsed;
            CategoryScroll.ScrollToTop();
            if (IsLoaded) Motion.Swap(entry.Card);
        };
        SettingsCategories.SelectedItem = PageEntry(SettingsPage.Appearance);
    }

    internal SettingsPageEntry PageEntry(SettingsPage page) => pageEntries.First(e => e.Page == page);

    internal void SetPageVisible(SettingsPage page, bool visible)
    {
        var entry = PageEntry(page);
        if (entry.Visible == visible) return;
        entry.Visible = visible;
        pagesView.Refresh();
    }

    internal void ShowPage(SettingsPage page)
    {
        HangLog.Doing("Settings: " + page);
        var entry = PageEntry(page);
        // Review focus: a link to Laptop or Lights while its service is still starting opens the page and keeps it listed.
        if (!entry.Visible) SetPageVisible(page, true);
        if (ReferenceEquals(SettingsCategories.SelectedItem, entry))
        {
            entry.OnOpen?.Invoke();
            return;
        }
        SettingsCategories.SelectedItem = entry;
        SettingsCategories.ScrollIntoView(entry);
    }

    /// SETTINGS-02: build late-constructed pages so search can inspect their logical trees before they are opened.
    void EnsureLatePagesBuilt()
    {
        if (!startMenuBuilt) { ShowStartMenuPage(); startMenuBuilt = true; }
        if (!thermalsBuilt) { ShowThermalsPage(); thermalsBuilt = true; }
        if (AutomationPage.Content == null) AutomationPage.Content = NewAutomationsPage();
        if (MacrosHost.Content == null) MacrosHost.Content = new Macros.MacrosPage();
        if (NoticesHost.Content == null) NoticesHost.Content = new Notices.NoticesPage();
        NetworkAlertsHost.Content ??= new NetworkAlertsPage();
        NetworkRecordingHost.Content ??= new NetworkRecordingPage();
        NetworkProtectHost.Content ??= new NetworkProtectPage();
        BackupHost.Content ??= new SettingsBackupPage(main);
        EnsureDownloadsView();
        if (PageEntry(SettingsPage.Laptop).Visible && LaptopHost.Content == null) LaptopHost.Content = new Thermals.LaptopView();
        if (PageEntry(SettingsPage.Lights).Visible) BuildLightsPage();
    }

    internal DownloadsClient ServicesDownloads = DownloadsClient.Shared;
    internal DownloadsSettingsView DownloadsView => DownloadsHost.Content as DownloadsSettingsView;

    internal Task RefreshDownloadsService()
    {
        EnsureDownloadsView();
        return DownloadsView.RefreshAsync();
    }

    void OpenDownloadsPage()
    {
        EnsureDownloadsView();
        if (IsLoaded) _ = DownloadsView.RefreshAsync();
    }

    void EnsureDownloadsView()
    {
        DownloadsHost.Content ??= new DownloadsSettingsView(this, () => ServicesDownloads);
    }
}
