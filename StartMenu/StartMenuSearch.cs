using System.IO;
using System.Threading;
using FileExplorer.Search;

namespace FileExplorer.StartMenu;

/// SAB-03 (S6b): the menu's search. Programs (All Programs and the packaged apps) and Settings (PC settings pages and
/// Control Panel's items) are matched here; files and folders come from the Pathweft index service with read-only
/// queries, one per group so each group's count is the index's own. A newer keystroke cancels the earlier queries.
internal static class StartMenuSearch
{
    internal sealed record Group(string Name, IReadOnlyList<Entry> Items, ulong Total, string Filter, string Notice = null)
    {
        /// A file group's query, and how many hits it has asked the index for so far (the next page starts there).
        internal string Words { get; init; }
        internal uint Asked { get; init; }
        /// How many hits the index has past those asked for.
        internal ulong Remaining { get; init; }
    }

    /// The groups the Windows 7 menu shows, with the extensions that file each result.
    internal static readonly (string Name, string Filter)[] FileGroups =
    [
        ("Folders", "folder:"),
        ("Documents", "ext:doc;docx;docm;dot;dotx;odt;rtf;txt;md;pdf;xps;epub;xls;xlsx;xlsm;ods;csv;ppt;pptx;odp;one;msg;eml"),
        ("Pictures", "ext:jpg;jpeg;png;gif;bmp;tif;tiff;webp;heic;heif;avif;svg;ico;raw;cr2;cr3;nef;arw;dng;psd"),
        ("Music", "ext:mp3;flac;m4a;aac;wav;ogg;opus;wma;alac;aiff;ape"),
        ("Videos", "ext:mp4;mkv;avi;mov;wmv;webm;m4v;mpg;mpeg;ts;flv;3gp"),
    ];
    internal const int PerGroup = 4;

    static List<Entry> programs, settings;
    static Dictionary<Entry, string[]> programKeys;
    static Dictionary<string, double> usage = new();
    static Task loading;

    /// Programs and Settings are gathered once on the Shell thread, again when the Programs folders change.
    internal static Task Load(StartMenuOptions options) => loading ??= ShellWorker.Run(() =>
    {
        programs = StartMenuItems.Flatten(StartMenuItems.AllPrograms(options)).GroupBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => g.First()).ToList();
        programKeys = programs.ToDictionary<Entry, Entry, string[]>(p => p, UsageKeys, ReferenceEqualityComparer.Instance);
        usage = StartMenuItems.Usage(options);
        var panel = StartMenuItems.ShellMenu(@"::{26EE0668-A00A-44D7-9371-BEB064C98683}\0").Where(e => e.Kind != EntryKind.Command);
        settings = StartMenuItems.SettingsPages.Select(p => p.Entry).Concat(panel).GroupBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => g.First()).ToList();
    });

    internal static void Forget() => loading = null;

    /// Programs and Settings have been read once; a search uses them while a newer read runs.
    internal static bool Ready => programs != null && settings != null;

    /// SAB-30: Windows' launch counts read again as the menu opens, so a program just opened moves up in the search.
    internal static Task RefreshUsage(StartMenuOptions options) => ShellWorker.Run(() => { usage = StartMenuItems.Usage(options); });

    /// The names UserAssist may count a program under: its shortcut, the program the shortcut starts and its app id
    /// (a launch from the taskbar), or a packaged app's id.
    static string[] UsageKeys(Entry e)
    {
        var keys = new List<string> { e.Target, e.Owner };
        if (e.Target?.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) == true && StartMenuShell.ReadShortcut(e.Target) is { } link)
        {
            keys.Add(link.Path);
            keys.Add(StartMenuShell.AppIdOf(link));
        }
        return keys.Where(k => !string.IsNullOrEmpty(k)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// How much a program is used (0 when never opened or not a program).
    internal static double Weight(Entry e, IReadOnlyDictionary<string, double> counts) =>
        programKeys != null && programKeys.TryGetValue(e, out var keys) ? keys.Sum(k => counts.TryGetValue(k, out var w) ? w : 0) : 0;

    /// Each typed word must start a word of the name (Windows 7's rule). SAB-30: the programs opened most first (by
    /// weight), then names starting with the whole text, then shorter names.
    internal static List<Entry> Match(IEnumerable<Entry> list, string text, Func<Entry, double> weight = null)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return [];
        var compare = System.Globalization.CultureInfo.CurrentCulture.CompareInfo;
        const System.Globalization.CompareOptions ignore = System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;
        bool Starts(string name, string word)
        {
            for (int at = 0; at < name.Length; at++)
                if ((at == 0 || !char.IsLetterOrDigit(name[at - 1])) && compare.IsPrefix(name.AsSpan(at), word, ignore)) return true;
            return false;
        }
        weight ??= _ => 0;
        return list.Where(e => words.All(w => Starts(e.Name, w)))
            .OrderByDescending(weight).ThenBy(e => compare.IsPrefix(e.Name, text.Trim(), ignore) ? 0 : 1).ThenBy(e => e.Name.Length).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    internal static Group Programs(string text)
    {
        if (programs == null) return null;
        var counts = usage;
        return Total("Programs", Match(programs, text, e => Weight(e, counts)));
    }
    internal static Group Settings(string text) => settings == null ? null : Total("Settings", Match(settings, text));

    static Group Total(string name, List<Entry> all) => new(name, all.Take(PerGroup + 1).ToList(), (ulong)all.Count, null);

    /// The words quoted for the index (spaces separate words; quotes, | ! < > are taken literally).
    internal static string Expression(string text) => string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(w => w.Replace("\"", "")).Where(w => w.Length > 0).Select(w => "\"" + w + "\""));

    /// SAB-09: the typed text as the index is asked for it, with the match toggles (case, whole word, path, regular
    /// expression) as Pathweft's search applies them: a regular expression is the whole text, not quoted words.
    internal static string Words(string text, SearchMatchOptions match)
    {
        string words = Expression(text);
        if (words.Length == 0 || match == SearchMatchOptions.None) return words;
        return IndexedQuery.Compose(match.HasFlag(SearchMatchOptions.Regex) ? text.Trim() : words, null, match);
    }

    /// The groups of files and folders more results are asked for: a group shows PerGroup at first, then pages of Page.
    internal const int Page = 20;

    /// One query per file group, visible items only, newest first; without the public folders when StartAllBack's
    /// "Search public folders" is off. Null groups: the index did not answer.
    internal static async Task<List<Group>> FilesAsync(string text, bool publicFolders, SearchMatchOptions match, CancellationToken token)
    {
        string words = Words(text, match);
        if (words.Length == 0) return [];
        if (!publicFolders && Environment.GetEnvironmentVariable("PUBLIC") is { Length: > 2 } shared && !shared.Contains('"'))
            words += " !path:\"" + shared.TrimEnd('\\') + "\\\"";
        var other = "file: !" + string.Join(" !", FileGroups.Skip(1).Select(g => g.Filter));
        var queries = FileGroups.Append(("Files", other)).Select(g => GroupAsync(g.Item1, words, g.Item2, 0, PerGroup, token)).ToList();
        var groups = await Task.WhenAll(queries).ConfigureAwait(false);
        if (groups.Any(g => g == null)) return null;
        return groups.Where(g => g.Total > 0).ToList();
    }

    /// One page of a group: the hits from offset on, those found gone on disk left out (SEARCH-11). Null: no answer.
    internal static async Task<Group> GroupAsync(string name, string words, string filter, uint offset, uint count, CancellationToken token)
    {
        var page = await IndexServiceClient.Shared.QueryAsync(words + " " + filter, offset, count, "modified", true, null, true, token).ConfigureAwait(false);
        if (page == null) return null;
        var states = FileVisibility.ProbeAll(page.Hits.Select(h => h.Path).ToArray(), token);
        int gone = states.Count(s => s == FileVisibility.OnDisk.Missing);
        var items = page.Hits.Where((_, i) => states[i] != FileVisibility.OnDisk.Missing).Select(h => new Entry(Path.GetFileName(h.Path.TrimEnd('\\')) is { Length: > 0 } n ? n : h.Path, h.IsFolder ? EntryKind.Folder : EntryKind.Document, h.Path)
        { Tip = h.Path, Size = h.IsFolder ? null : h.Size, Modified = h.Modified == default ? null : h.Modified }).ToList();
        return new Group(name, items, page.Total - (ulong)gone, filter, page.Updating ? "The index is still updating: more may be found." : null) { Words = words, Asked = offset + count, Remaining = page.Total > offset + count ? page.Total - (offset + count) : 0 };
    }
}
