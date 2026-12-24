using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using FileExplorer.Search;

namespace FileExplorer;

// SEARCH-07: Settings > Services > Pathweft index (SERVICES-01 moved it from Windows integration).
public partial class SettingsWindow
{
    // #46 item 3: a drive or folder root as its own row: kind, entry count, state pill and its error on a line of its own.
    internal sealed record IndexStoreRow(string Name, string Title, string Kind, string Entries, string Error, string State, Brush StateBrush, bool Folder, bool CanRescan)
    {
        public Visibility RescanVisible => CanRescan ? Visibility.Visible : Visibility.Collapsed;
        public Visibility RemoveVisible => Folder ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ErrorVisible => string.IsNullOrEmpty(Error) ? Visibility.Collapsed : Visibility.Visible;
        public string Detail => $"{Kind} · {Entries}" + (string.IsNullOrEmpty(Error) ? "" : " · " + Error);
    }
    internal IndexServiceStatus IndexServiceState { get; private set; }
    int indexRefresh;

    internal async Task RefreshIndex(string action = null)
    {
        int generation = ++indexRefresh;
        IndexStatus.Text = "Reading the index status…";
        IndexStatus.Visibility = Visibility.Visible;
        IndexServiceStatus status = null; string failure = null;
        var service = IndexedSearch.Service;
        try { status = await service.StatusAsync(CancellationToken.None); }
        catch (InvalidOperationException ex) { failure = ex.Message; }
        if (generation != indexRefresh) return;
        IndexServiceState = status;
        bool canInstall = Settings.Profile == null && StartupTasks.ProtectedInstall && IndexServiceSetup.Shipped;
        if (status != null)
        {
            var updating = status.Stores.Where(s => s.State is not ("ready" or "offline" or "error")).ToList();
            int failing = status.Stores.Count(s => s.State is "offline" or "error");
            IndexStatus.Visibility = Visibility.Collapsed;
            var chips = new List<ServiceChip> { new("Running", ServiceBrush("NetworkAllowed")) };
            if (updating.Count > 0) chips.Add(new("Updating " + string.Join(", ", updating.Select(s => s.Name)), ServiceBrush("RiskCaution")));
            if (failing > 0) chips.Add(new(failing == 1 ? "1 root unavailable" : $"{failing} roots unavailable", ServiceBrush("RiskHigh")));
            IndexChips.ItemsSource = chips;
            IndexTiles.ItemsSource = new[]
            {
                Tile($"{status.Stores.Sum(s => (double)s.Items):N0}", "entries", status.Stores.Count == 1 ? "1 drive or folder" : $"{status.Stores.Count} drives and folders"),
                Tile(MainWindow.Fmt((long)status.PrivateBytes), "memory"),
                Tile(Uptime(status.UptimeSeconds), "running for", "version " + status.Version),
            };
            IndexTiles.Visibility = Visibility.Visible;
            IndexStores.ItemsSource = status.Stores.OrderBy(s => s.Kind == "folder").ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(Row).ToList();
        }
        else
        {
            IndexStatus.Text = failure ?? (IndexServiceSetup.Installed ? service.LastConnectError ?? "Installed, but not answering." : "Searches are unavailable and folder sizes are measured on disk.");
            IndexChips.ItemsSource = new[] { IndexServiceSetup.Installed ? new ServiceChip("Not answering", ServiceBrush("RiskHigh")) : new ServiceChip("Not installed", ServiceBrush("RiskCaution")) };
            IndexTiles.ItemsSource = null; IndexTiles.Visibility = Visibility.Collapsed;
            IndexStores.ItemsSource = null;
        }
        IndexAddFolder.IsEnabled = status != null;
        IndexInstall.Visibility = canInstall && (!IndexServiceSetup.Installed || IndexServiceSetup.UpdateAvailable) ? Visibility.Visible : Visibility.Collapsed;
        IndexInstall.Content = IndexServiceSetup.Installed ? "Update service" : "Install service";
        IndexUninstall.Visibility = canInstall && IndexServiceSetup.Installed ? Visibility.Visible : Visibility.Collapsed;
        IndexActionStatus.Text = action ?? (Settings.Profile == null && !StartupTasks.ProtectedInstall
            ? "Installing the service needs the Program Files installation of Pathweft." : "");
        await RefreshContentScopes(status, generation);
        await RefreshArchives(status, generation);
    }

    // CONTENT-01/03: the content scopes, their per-state counts and the store size, from the service.
    // #46 item 3: each folder as a progress bar of files read, coloured count chips, its last check and its error.
    internal sealed record ContentScopeRow(string Path, string Detail, double Progress, string Indexed, Brush BarBrush, IReadOnlyList<ServiceChip> Counts, string Checked, string Error)
    {
        public Visibility CountsVisible => Counts.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        public Visibility ErrorVisible => string.IsNullOrEmpty(Error) ? Visibility.Collapsed : Visibility.Visible;
    }
    async Task RefreshContentScopes(IndexServiceStatus status, int generation)
    {
        if (status?.HasContentIndex != true) { ContentIndexPanel.Visibility = Visibility.Collapsed; return; }
        ContentStatus content = null; string failure = null;
        try { content = await IndexedSearch.Service.ContentStatusAsync(CancellationToken.None); }
        catch (InvalidOperationException ex) { failure = ex.Message; }
        if (generation != indexRefresh) return;
        ContentIndexPanel.Visibility = Visibility.Visible;
        if (content == null || content.Scopes.Count == 0)
        {
            ContentIndexStatus.Text = content == null ? failure ?? IndexServiceClient.NotRunning : "No folder's contents are indexed.";
            ContentIndexStatus.Visibility = Visibility.Visible;
            ContentTiles.ItemsSource = null; ContentTiles.Visibility = Visibility.Collapsed;
            ContentScopes.ItemsSource = null; return;
        }
        ContentIndexStatus.Visibility = Visibility.Collapsed;
        ContentTiles.ItemsSource = new[]
        {
            Tile($"{content.Scopes.Sum(s => s.Current):N0}", "files indexed", $"of {content.Scopes.Sum(s => s.Files):N0} in {content.Scopes.Count} " + (content.Scopes.Count == 1 ? "folder" : "folders")),
            Tile(MainWindow.Fmt(content.StoreBytes), "index size"),
            Tile($"{content.Waiting:N0}", "waiting", content.Waiting > 0 ? ContentIndexing.Running ? "being read now" : "read when Pathweft is idle" : null, content.Waiting > 0 ? ServiceBrush("TransferWarn") : null),
        };
        ContentTiles.Visibility = Visibility.Visible;
        ContentScopes.ItemsSource = content.Scopes.OrderBy(s => s.Path, StringComparer.OrdinalIgnoreCase).Select(ScopeRow).ToList();
    }

    ContentScopeRow ScopeRow(ContentScopeStatus s)
    {
        Brush warn = ServiceBrush("TransferWarn"), high = ServiceBrush("RiskHigh"), muted = ServiceBrush("Muted");
        var counts = new List<ServiceChip>();
        if (s.Pending > 0) counts.Add(new($"{s.Pending:N0} waiting", warn));
        if (s.Stale > 0) counts.Add(new($"{s.Stale:N0} changed", warn));
        if (s.Failed > 0) counts.Add(new($"{s.Failed:N0} failed", high));
        if (s.Unsupported > 0) counts.Add(new($"{s.Unsupported:N0} not indexable", muted));
        if (s.Unavailable > 0) counts.Add(new($"{s.Unavailable:N0} unavailable", muted));
        bool complete = s.Files > 0 && s.Current + s.Unsupported + s.Unavailable >= s.Files && s.Pending == 0 && s.Stale == 0;
        return new(s.Path, ScopeDetail(s), s.Files > 0 ? Math.Clamp((double)s.Current / s.Files, 0, 1) : 0, $"{s.Current:N0} of {s.Files:N0} files indexed",
            ServiceBrush(complete ? "NetworkAllowed" : "Accent"), counts, s.Reconciled > 0 ? "checked " + ContentIndexing.When(s.Reconciled) : "not checked yet", s.Error);
    }

    static string ScopeDetail(ContentScopeStatus s)
    {
        var parts = new List<string> { $"{s.Current:N0} of {s.Files:N0} files indexed" };
        if (s.Pending > 0) parts.Add($"{s.Pending:N0} waiting");
        if (s.Stale > 0) parts.Add($"{s.Stale:N0} changed");
        if (s.Failed > 0) parts.Add($"{s.Failed:N0} failed");
        if (s.Unsupported > 0) parts.Add($"{s.Unsupported:N0} not indexable");
        if (s.Unavailable > 0) parts.Add($"{s.Unavailable:N0} unavailable");
        parts.Add(s.Reconciled > 0 ? "checked " + ContentIndexing.When(s.Reconciled) : "not checked yet");
        if (s.Error is { Length: > 0 } error) parts.Add(error);
        return string.Join(" · ", parts);
    }

    async void ContentScopeRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ContentScopeRow row) return;
        IndexActionStatus.Text = "Working…";
        try { await ContentIndexing.Disable(row.Path); await RefreshIndex($"Stopped indexing contents of {row.Path}. Its content index was removed; the files are unchanged."); }
        catch (InvalidOperationException ex) { IndexActionStatus.Text = ex.Message; }
    }


    IndexStoreRow Row(IndexStoreStatus store)
    {
        bool folder = store.Kind == "folder";
        string state = store.State switch
        {
            "ready" => "Ready", "loading" => "Loading", "reloading" => "Re-reading", "scanning" => "Scanning",
            "waiting-for-user" => "Waiting for sign-in", "offline" => "Offline", "error" => "Error", var other => other,
        };
        string resource = store.State switch { "ready" => "NetworkAllowed", "offline" or "error" => "RiskHigh", _ => "RiskCaution" };
        var brush = resource != null && TryFindResource(resource) is Brush risk ? risk : TryFindResource("Palette.E8EEF6") as Brush ?? Brushes.White;
        return new(store.Name, folder ? store.Name : store.Name + "\\", folder ? "Folder root" : "NTFS drive", $"{store.Items:N0} entries", store.Error, state, brush, folder, store.State is "ready" or "error" or "offline");
    }

    async void IndexRefresh_Click(object sender, RoutedEventArgs e) => await RefreshIndex();

    async void IndexAddFolder_Click(object sender, RoutedEventArgs e)
    {
        var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Add a folder to the Pathweft index", Multiselect = false };
        if (pick.ShowDialog(this) != true) return;
        string path = Unc(Path.GetFullPath(pick.FolderName));
        await IndexCommand(service => service.FolderAddAsync(path, CancellationToken.None), $"Added {path}. It is searchable once its first scan finishes.");
    }

    async void IndexRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not IndexStoreRow row) return;
        await IndexCommand(service => service.FolderRemoveAsync(row.Name, CancellationToken.None), $"Removed {row.Name} from the index.");
    }

    async void IndexRescan_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not IndexStoreRow row) return;
        await IndexCommand(service => service.RescanAsync(row.Name, CancellationToken.None), $"Rescanning {row.Title}. The current entries keep answering until it finishes.");
    }

    async Task IndexCommand(Func<IndexServiceClient, Task> command, string done)
    {
        if (IndexedSearch.Service is not { } service) return;
        IndexActionStatus.Text = "Working…";
        try { await command(service); await RefreshIndex(done); }
        catch (InvalidOperationException ex) { IndexActionStatus.Text = ex.Message; }
    }

    async void IndexInstall_Click(object sender, RoutedEventArgs e) => await IndexSetup(true);
    async void IndexUninstall_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Remove the Pathweft index service? Searches are unavailable and folder sizes are measured on disk until it is installed again. Its folder roots are kept for a later install.", "Pathweft index", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await IndexSetup(false);
    }

    async Task IndexSetup(bool install)
    {
        IndexInstall.IsEnabled = IndexUninstall.IsEnabled = false;
        IndexActionStatus.Text = install ? "Installing the index service… The NTFS drives load in about a minute; folder roots take longer." : "Removing the index service…";
        string result;
        try { await AdministratorSession.SetIndexService(install); result = install ? "The index service is running." : "The index service is removed."; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException) { result = ex.Message; }
        finally { IndexInstall.IsEnabled = IndexUninstall.IsEnabled = true; }
        await RefreshIndex(result);
    }

    // Mapped network drives are per-user; the service needs the UNC path.
    static string Unc(string path)
    {
        string root = Path.GetPathRoot(path);
        if (root is not { Length: 3 } || root[1] != ':') return path;
        var buffer = new StringBuilder(1024); int length = buffer.Capacity;
        if (WNetGetConnectionW(root[..2], buffer, ref length) != 0) return path;
        return Path.Join(buffer.ToString(), path[3..]).TrimEnd('\\') is { Length: > 0 } unc ? unc : path;
    }
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)] static extern int WNetGetConnectionW(string local, StringBuilder remote, ref int length);
}
