using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileExplorer.Search;

namespace FileExplorer;

public partial class Entry
{
    /// ARCS-05: a search result that lies inside an archive: which archive, and its entry there. Its Path runs through the archive.
    internal ArchivedHit ArchivedIn { get; init; }
    internal bool InArchive => ArchivedIn != null;
    /// Two entries of one archive can have the same path: the entry's number tells them apart.
    internal string HitKey => KeyOf(Path, ArchivedIn);
    internal static string KeyOf(string path, ArchivedHit archived) => archived == null ? path : path + "\0" + archived.Index;
}

// ARCS-05/06: the search box's archive option, and opening what was found inside an archive.
public partial class PaneView
{
    // ---- the toggle: off = files only, on = also inside archives, the third state = only inside archives ----
    void MatchArchives_Loaded(object sender, RoutedEventArgs args) => ShowArchiveToggle();
    void ShowArchiveToggle()
    {
        if (MatchArchives == null) return;
        // Hidden, it keeps what was chosen or restored from a saved search for a service that can do it (ARCS-08).
        MatchArchives.Visibility = ArchiveIndexing.Offered(MatchArchives.IsChecked != false) ? Visibility.Visible : Visibility.Collapsed;
        string state = MatchArchives.IsChecked switch { false => "Files only", true => "Files and what is inside archives", null => "Only what is inside archives" };
        MatchArchives.ToolTip = "Search inside archives: " + state;
        System.Windows.Automation.AutomationProperties.SetItemStatus(MatchArchives, state);
    }
    SearchMatchOptions ArchiveOption => MatchArchives.IsChecked switch { false => 0, true => SearchMatchOptions.Archives, null => SearchMatchOptions.OnlyArchives };
    void RestoreArchiveOption(SearchMatchOptions options)
    {
        MatchArchives.IsChecked = options.HasFlag(SearchMatchOptions.OnlyArchives) ? null : options.HasFlag(SearchMatchOptions.Archives);
        ShowArchiveToggle();
    }
    /// What the service is asked for (null: as before, without archives), and what the result line adds.
    (string Archives, string Note) ArchivesAsked()
    {
        string asked = IndexedQuery.Archives(indexedExpression, MatchOptions);
        return asked == null || ArchiveIndexing.Available ? (asked, "")
            : (null, " The running index service does not list archives: only files were searched.");
    }

    // ---- comic archives open in their reader; only one entered from a result inside it is shown as a folder ----
    static readonly ConcurrentDictionary<string, bool> comicsEntered = new(StringComparer.OrdinalIgnoreCase);
    static bool IsComic(string path) => Path.GetExtension(path).ToLowerInvariant() is ".cbz" or ".cb7" or ".cbr";
    /// The path goes on inside the comic, or it was entered in this session.
    static bool ComicAsFolder(string path, string inner) => IsComic(path) && (inner.Length > 0 || comicsEntered.ContainsKey(path));
    static void EnterComic(string path) { if (IsComic(path)) comicsEntered[path] = true; }

    /// The archive a result lies in and the folder inside it ('/'-separated); null when the archive is not there now.
    internal static (string Archive, string Inner)? ArchiveHolding(Entry entry) =>
        ArchiveOf(entry.Path) is { Inner.Length: > 0 } at ? (at.Archive, at.Inner.LastIndexOf('/') is >= 0 and var cut ? at.Inner[..cut] : "") : null;

    /// Enter on a result inside an archive: a folder or an archive in it opens in place, a file as from the open archive.
    async void OpenArchiveHit(Entry entry)
    {
        if (entry.IsDir || Archive.IsArchiveName(entry.Name))
        {
            if (await CurrentArchiveNavigation(entry)) Navigate(entry.Path);
        }
        else OpenArchived?.Invoke(entry);
    }
    /// Open file location: the folder inside the archive, with the entry selected.
    internal async void OpenArchiveLocation(Entry entry)
    {
        if (!await CurrentArchiveNavigation(entry)) return;
        EnterComic(entry.ArchivedIn.Path);
        Navigate(Path.GetDirectoryName(entry.Path), entry.Name);
        FocusList();
    }

    async Task<bool> CurrentArchiveNavigation(Entry entry)
    {
        var hit = ArchiveHitSnapshot.From(entry);
        int generation = navVersion;
        try { await Task.Run(() => ArchiveHitSnapshot.RequireCurrent(hit.Archive, [hit])); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (generation == navVersion) entry.Message = ex.Message;
            return false;
        }
        return generation == navVersion && List.SelectedItem == entry;
    }

    Entry HitEntry(IndexedHit hit)
    {
        var entry = new Entry
        {
            Name = Path.GetFileName(hit.Path), Path = hit.Path, IsDir = hit.IsFolder,
            Size = hit.Size, Modified = hit.Modified, ArchivedIn = hit.Archive,
            Location = Path.GetDirectoryName(hit.Path) ?? "", IsCut = CutPaths.Contains(hit.Path),
            Matches = hit.Locations, MatchTerms = hit.Locations == null ? null : ContentExtractors.Terms(indexedExpression),
        };
        // the stored checksum, as in the open archive; it is never computed for a search result
        if (hit.Archive is { Algorithm: "crc32", Checksum: { } sum } && uint.TryParse(sum, System.Globalization.NumberStyles.HexNumber, null, out uint crc))
            entry.SetCell("#CRC-32", crc.ToString("X8"));
        return entry;
    }
}
