using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FileExplorer.Search;

namespace FileExplorer;

// ARCS-04: Settings → File index → Files inside archives: a switch per local drive and Google Drive, single folders,
// and what has been read. The rows are kept and updated in place: the figures change every few seconds while the
// worker reads, and a switch or button must not be replaced under the pointer.
public partial class SettingsWindow
{
    sealed class ArchiveRow
    {
        internal string Root;
        internal Border Panel;
        internal CheckBox Switch;
        internal Button Pause;
        internal StackPanel Details;
        internal ProgressBar Bar;
        internal TextBlock Read, Error;
        internal ItemsControl Counts;
    }
    readonly Dictionary<string, ArchiveRow> archiveRows = new(StringComparer.OrdinalIgnoreCase);
    bool archivesFollowed, archivesQueued;

    /// A drive or folder whose archives can be listed, with what it is called here.
    internal sealed record ArchiveRootRow(string Root, string Title);

    /// The index's own drives and folders that can have a switch: local ones and Google Drive, never the network or Tresorit.
    internal static List<ArchiveRootRow> ArchiveRoots(IEnumerable<IndexStoreStatus> stores)
    {
        var roots = new List<ArchiveRootRow>();
        foreach (var store in stores)
        {
            string root = ArchiveIndexing.Root(store.Name);
            if (store.Kind == "folder" && !LocalFolder(root)) continue;
            roots.Add(new(root, CloudVolumes.OnGoogleDrive(root) ? root + "  ·  Google Drive" : root));
        }
        return roots;
    }
    static bool LocalFolder(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path)) return false;
        try { return new DriveInfo(Path.GetPathRoot(path)).DriveType is DriveType.Fixed or DriveType.Removable && !CloudVolumes.OnTresorit(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    async Task RefreshArchives(IndexServiceStatus status, int generation)
    {
        if (status?.HasArchiveIndex != true) { ArchivePanel.Visibility = Visibility.Collapsed; return; }
        FollowArchives();
        ArchiveStatus archives = null; string failure = null;
        try { archives = await IndexedSearch.Service.ArchiveStatusAsync(CancellationToken.None); }
        catch (InvalidOperationException error) { failure = error.Message; }
        var roots = await Task.Run(() => ArchiveRoots(status.Stores));
        if (generation != indexRefresh) return;
        ArchivePanel.Visibility = Visibility.Visible;
        ShowArchives(roots, archives, failure ?? (archives == null ? IndexServiceClient.NotRunning : null));
    }

    // While the page is open the figures follow the worker (ContentIndexing.Changed, every 3 s while it runs).
    void FollowArchives()
    {
        if (archivesFollowed) return;
        archivesFollowed = true;
        void Changed()
        {
            if (archivesQueued) return;
            archivesQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
            {
                try { if (IndexCard.IsVisible) await RefreshArchives(IndexServiceState, indexRefresh); }
                finally { archivesQueued = false; }
            });
        }
        ContentIndexing.Changed += Changed;
        Closed += (_, _) => ContentIndexing.Changed -= Changed;
    }

    void ShowArchives(List<ArchiveRootRow> roots, ArchiveStatus archives, string failure)
    {
        ArchiveMessage.Text = failure ?? "";
        ArchiveMessage.Visibility = failure == null ? Visibility.Collapsed : Visibility.Visible;
        ArchiveScopeAdd.IsEnabled = failure == null;
        var scopes = archives?.Scopes ?? [];
        ArchiveTiles.Visibility = scopes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ArchiveTiles.ItemsSource = scopes.Count == 0 ? null : new[]
        {
            Tile($"{scopes.Sum(s => s.Entries):N0}", "files inside archives", $"in {scopes.Sum(s => s.Current):N0} archives"),
            Tile(MainWindow.Fmt(archives.StoreBytes), "index size"),
            Tile($"{archives.Waiting:N0}", "waiting", archives.Waiting > 0 ? ContentIndexing.Running ? "being read now" : "read in the background" : null, archives.Waiting > 0 ? ServiceBrush("TransferWarn") : null),
        };
        var problems = scopes.Count == 0 ? [] : ArchiveProblems(archives.Outcomes);
        ArchiveChips.ItemsSource = problems;
        ArchiveChips.Visibility = problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // the drives in the index's order, then the folders added here
        var rows = roots.Concat(scopes.Where(s => !roots.Any(r => r.Root.Equals(s.Path, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(s => s.Path, StringComparer.OrdinalIgnoreCase).Select(s => new ArchiveRootRow(s.Path, s.Path))).ToList();
        foreach (var gone in archiveRows.Keys.Where(k => !rows.Any(r => r.Root.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            ArchiveRows.Children.Remove(archiveRows[gone].Panel);
            archiveRows.Remove(gone);
        }
        for (int i = 0; i < rows.Count; i++)
        {
            if (!archiveRows.TryGetValue(rows[i].Root, out var row)) archiveRows[rows[i].Root] = row = NewArchiveRow(rows[i].Root);
            if (i >= ArchiveRows.Children.Count || ArchiveRows.Children[i] != row.Panel)
            {
                ArchiveRows.Children.Remove(row.Panel);
                ArchiveRows.Children.Insert(i, row.Panel);
            }
            row.Switch.Content = rows[i].Title;
            System.Windows.Automation.AutomationProperties.SetName(row.Switch, "Files inside archives on " + rows[i].Title);
            Fill(row, scopes.FirstOrDefault(s => s.Path.Equals(row.Root, StringComparison.OrdinalIgnoreCase)), failure == null);
        }
    }

    List<ServiceChip> ArchiveProblems(IReadOnlyDictionary<string, long> outcomes)
    {
        var chips = new List<ServiceChip>();
        void Count(string outcome, string text, string brush) { if (outcomes.GetValueOrDefault(outcome) is > 0 and long n) chips.Add(new($"{n:N0} {text}", ServiceBrush(brush))); }
        Count("names_encrypted", "with hidden names", "Muted");
        Count("unreadable", "could not be read", "RiskHigh");
        Count("partial", "read in part", "TransferWarn");
        Count("truncated", "with more files than are listed", "TransferWarn");
        return chips;
    }

    void Fill(ArchiveRow row, ArchiveScopeStatus scope, bool enabled)
    {
        row.Switch.IsEnabled = enabled;
        row.Switch.IsChecked = scope != null;
        row.Details.Visibility = row.Pause.Visibility = scope != null ? Visibility.Visible : Visibility.Collapsed;
        if (scope == null) return;
        row.Pause.IsEnabled = enabled;
        row.Pause.Content = scope.Paused ? "Resume" : "Pause";
        row.Pause.Tag = scope.Paused;
        bool complete = scope.Pending == 0 && scope.Stale == 0;
        row.Bar.Value = scope.Archives > 0 ? Math.Clamp((double)scope.Current / scope.Archives, 0, 1) : 0;
        row.Bar.Foreground = ServiceBrush(complete ? "NetworkAllowed" : "Accent");
        row.Read.Text = scope.Archives == 0 ? scope.Reconciled > 0 ? "No archives here" : "Looking for archives…"
            : $"{scope.Current:N0} of {scope.Archives:N0} archives read  ·  {scope.Entries:N0} files inside";
        var counts = new List<ServiceChip>();
        if (scope.Paused) counts.Add(new("Paused", ServiceBrush("RiskCaution")));
        if (scope.Pending > 0) counts.Add(new($"{scope.Pending:N0} waiting", ServiceBrush("TransferWarn")));
        if (scope.Stale > 0) counts.Add(new($"{scope.Stale:N0} changed", ServiceBrush("TransferWarn")));
        if (scope.OnlineOnly > 0) counts.Add(new($"{scope.OnlineOnly:N0} online only", ServiceBrush("Muted")));
        if (scope.Unavailable > 0) counts.Add(new($"{scope.Unavailable:N0} unavailable", ServiceBrush("Muted")));
        row.Counts.ItemsSource = counts;
        row.Counts.Visibility = counts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        row.Error.Text = scope.Error ?? "";
        row.Error.Visibility = string.IsNullOrEmpty(scope.Error) ? Visibility.Collapsed : Visibility.Visible;
    }

    ArchiveRow NewArchiveRow(string root)
    {
        TextBlock Small(string brush)
        {
            var text = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap };
            text.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return text;
        }
        var row = new ArchiveRow
        {
            Root = root,
            Switch = new CheckBox { VerticalAlignment = VerticalAlignment.Center },
            Pause = new Button { Style = (Style)FindResource("Tab"), VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0) },
            Bar = new ProgressBar { Height = 5, Minimum = 0, Maximum = 1, Margin = new(0, 6, 0, 4) },
            Read = Small("Palette.8A97AA"), Error = Small("RiskHigh"),
            Counts = new ItemsControl { ItemTemplate = (DataTemplate)FindResource("ServiceChipTemplate"), ItemsPanel = (ItemsPanelTemplate)FindResource("ServiceChipPanel"), Margin = new(0, 4, 0, 0) },
            Details = new StackPanel(),
        };
        System.Windows.Automation.AutomationProperties.SetName(row.Bar, "Archives read");
        foreach (var part in new UIElement[] { row.Bar, row.Read, row.Counts, row.Error }) row.Details.Children.Add(part);
        var top = new DockPanel { MinHeight = 30 };
        DockPanel.SetDock(row.Pause, Dock.Right);
        top.Children.Add(row.Pause); top.Children.Add(row.Switch);
        var body = new StackPanel();
        body.Children.Add(top); body.Children.Add(row.Details);
        row.Panel = new Border { Style = (Style)FindResource("ServicePanel"), Margin = new(0, 0, 0, 8), Child = body };
        row.Switch.Click += async (_, _) => await SetArchives(root, row.Switch.IsChecked == true);
        row.Pause.Click += async (_, _) =>
        {
            bool paused = row.Pause.Tag is not true;
            await ArchiveCommand(() => ArchiveIndexing.Pause(root, paused), paused ? $"Paused reading archives on {root}. What was read stays searchable." : $"Reading archives on {root} again.");
        };
        return row;
    }

    internal Task SetArchives(string root, bool on) => ArchiveCommand(() => ArchiveIndexing.Set(root, on), on
        ? $"The files inside the archives on {root} become searchable as the archives are read."
        : $"Removed the lists of the archives on {root}. The archives are unchanged.");

    // The answer, or why it was refused; either way the rows then show what the service has.
    async Task ArchiveCommand(Func<Task> command, string done)
    {
        IndexActionStatus.Text = "Working…";
        try { await command(); }
        catch (InvalidOperationException error) { done = error.Message; }
        await RefreshArchives(IndexServiceState, indexRefresh);
        IndexActionStatus.Text = done;
    }

    async void ArchiveScopeAdd_Click(object sender, RoutedEventArgs e)
    {
        var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Search inside the archives of a folder", Multiselect = false };
        if (pick.ShowDialog(this) == true) await AddArchiveFolder(Path.GetFullPath(pick.FolderName));
    }
    internal async Task AddArchiveFolder(string folder)
    {
        if (!await Task.Run(() => LocalFolder(folder)))
        {
            IndexActionStatus.Text = "Archives are read on this PC's own drives and on Google Drive, not on network shares, network drives or Tresorit.";
            return;
        }
        await SetArchives(ArchiveIndexing.Root(folder), true);
    }

#if DEBUG
    /// Each row as "title | on/off | read | chips | error | button", as shown.
    internal string[] ArchiveRowsForVerification => archiveRows.Values.Where(r => ArchiveRows.Children.Contains(r.Panel)).OrderBy(r => ArchiveRows.Children.IndexOf(r.Panel))
        .Select(r => r.Switch.IsChecked != true ? $"{r.Switch.Content} | off"
            : $"{r.Switch.Content} | on | {r.Read.Text} | {string.Join(", ", (r.Counts.ItemsSource as IEnumerable<ServiceChip> ?? []).Select(c => c.Text))} | {r.Error.Text} | {r.Pause.Content}").ToArray();
    internal CheckBox ArchiveSwitchForVerification(string root) => archiveRows.GetValueOrDefault(root)?.Switch;
    internal Button ArchivePauseForVerification(string root) => archiveRows.GetValueOrDefault(root)?.Pause;
#endif
}
