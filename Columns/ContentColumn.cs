using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using FolderCounts = FileExplorer.Search.FolderCounts;
using IndexedSearch = FileExplorer.Search.IndexedSearch;

namespace FileExplorer;

// COLS-07 (owner, 2026-12-03): the Content column. "a "content" column that shows something like "# {folder icon} |
// # {file icon}" in the folder row and use the magic headers detection to show the content type in the files. For
// example, this would help detect nested empty folder trees, of exe files with html in its content". Folders show
// the folders and files inside at any depth, from the index service (counted on disk where nothing indexes them);
// a folder tree with no files at all is marked. "we need a way to indicate that some of the files may be admin
// protected. I want to avoid reporting an empty branch just because the base user cannot see them": the index
// counts everything, and what sits inside folders you cannot list gets a shield and says how much it is. Files
// show what their first bytes say they are, marked when the extension names something else.
public partial class PaneView
{
    internal const string ContentKey = "Content";
    /// The text Copy writes for a Content cell, without the glyphs.
    internal const string ContentCopyKey = "^Content";
    const string ContentTipKey = "~Content", ContentFlagKey = "!Content";
    const string FolderGlyph = "\uE8B7", FileGlyph = "\uE8A5", ShieldGlyph = "\uEA18";
    /// Folders counted on disk stop after this many entries (shown with a "+").
    const int CountLimit = 100_000;
    static readonly TimeSpan PendingWait = TimeSpan.FromSeconds(3);
    const int PendingRounds = 5;

    CancellationTokenSource contentFilling;
    Task contentWork = Task.CompletedTask;

    // Muted like the other cells; a marked cell (an empty tree, a file whose extension says something else) in the
    // warning colour. The glyphs come from the icon font.
    DataTemplate ContentCell()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding("[" + ContentKey + "]"));
        text.SetBinding(ToolTipProperty, new Binding("[" + ContentTipKey + "]"));
        text.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Segoe UI, Segoe Fluent Icons, Segoe MDL2 Assets"));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
        text.AddHandler(ToolTipOpeningEvent, new ToolTipEventHandler((s, e) => { if (((FrameworkElement)s).ToolTip is not string { Length: > 0 }) e.Handled = true; }));
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(OpacityProperty, 0.55));
        var marked = new DataTrigger { Binding = new Binding("[?" + ContentFlagKey + "]"), Value = Visibility.Visible };
        marked.Setters.Add(new Setter(OpacityProperty, 1.0));
        marked.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("TransferWarn")));
        style.Triggers.Add(marked);
        text.SetValue(StyleProperty, style);
        return new DataTemplate { VisualTree = text };
    }

    void StartContent()
    {
        contentFilling?.Cancel(); contentFilling = null;
        if (!ShownColumns.Contains(ContentKey) || !OnScreen || ColumnKind is ColumnCatalog.Drives or ColumnCatalog.Archive) return;
        var rows = ShownRows().Where(e => !e.IsUp && !RemoteAddress.IsRemote(e.Path) && !e.HasCell(ContentKey)).ToList();
        if (rows.Count == 0) return;
        var visible = RealizedRows(rows);
        rows = rows.Where(visible.Contains).Concat(rows.Where(e => !visible.Contains(e))).ToList();
        var work = rows.Select(e => (Entry: e, e.Path)).ToList();
        var cts = contentFilling = new CancellationTokenSource();
        contentWork = Task.Run(async () =>
        {
            try
            {
                var inArchive = InsideArchives(); // CORE-54
                var real = work.Where(x => { cts.Token.ThrowIfCancellationRequested(); return !inArchive(x.Path); }).Select(x => x.Entry).ToList();
                await FillFiles(real.Where(e => !e.IsDir).ToList(), cts.Token);
                await FillFolders(real.Where(e => e.IsDir).ToList(), cts.Token);
            }
            catch (OperationCanceledException) { }
        });
    }

    async Task FillFolders(List<Entry> folders, CancellationToken token)
    {
        // L4: folders still waiting on StartSizing get their Content counts from StartSizing in one pass.
        folders = folders.Where(e => e.Size >= 0 || suspendSizing).ToList();
        if (folders.Count == 0) return;
        var counts = new Dictionary<string, FolderCounts>(StringComparer.OrdinalIgnoreCase);
        // a junction or folder link shows what the folder it points to holds
        var sources = folders.ToDictionary(e => e, e => Path.TrimEndingDirectorySeparator(e.SourcePath));
        try { await IndexedSearch.FolderSizesAsync(sources.Values.Distinct(StringComparer.OrdinalIgnoreCase), token, counts: counts); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { } // counted on disk below
        var ui = new UiBatch(Dispatcher);
        try
        {
            foreach (var e in folders)
            {
                token.ThrowIfCancellationRequested();
                if (counts.TryGetValue(sources[e], out var c))
                {
                    var row = e;
                    ui.Add(() => ShowFolder(row, c.Files, c.Dirs, c.HiddenFiles, c.HiddenDirs, 0, false));
                    continue;
                }
                var (files, dirs, unreadable, partial) = CountTree(sources[e], token);
                var entry = e;
                ui.Add(() => ShowFolder(entry, files, dirs, 0, 0, unreadable, partial));
            }
        }
        finally { ui.Flush(); }
    }

    static readonly EnumerationOptions EveryEntry = new() { IgnoreInaccessible = false, AttributesToSkip = 0 };

    /// A folder not in the index, counted on disk: files and folders at any depth (links are counted, not
    /// followed), and how many folders could not be read.
    internal static (int Files, int Dirs, int Unreadable, bool Partial) CountTree(string root, CancellationToken token)
    {
        int files = 0, dirs = 0, unreadable = 0;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            if (files + dirs >= CountLimit) return (files, dirs, unreadable, true);
            string dir = pending.Pop();
            try
            {
                foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", EveryEntry))
                {
                    if (item is not DirectoryInfo sub) { files++; continue; }
                    dirs++;
                    if ((sub.Attributes & FileAttributes.ReparsePoint) == 0) pending.Push(sub.FullName);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { unreadable++; }
        }
        return (files, dirs, unreadable, false);
    }

    static void ShowFolder(Entry e, int files, int dirs, int hiddenFiles, int hiddenDirs, int unreadable, bool partial)
    {
        string more = partial ? "+" : "";
        bool shielded = hiddenFiles + hiddenDirs > 0 || unreadable > 0;
        string text = (shielded ? ShieldGlyph + " " : "") + $"{dirs:N0}{more} {FolderGlyph} | {files:N0}{more} {FileGlyph}";
        var tip = new List<string> { $"{dirs:N0}{more} folders and {files:N0}{more} files inside, at any depth" };
        if (hiddenFiles + hiddenDirs > 0) tip.Add($"{hiddenDirs:N0} folders and {hiddenFiles:N0} files need administrator access");
        if (unreadable > 0) tip.Add(unreadable == 1 && files + dirs == 0 ? "This folder could not be read; it may not be empty" : $"{unreadable:N0} folders inside could not be read; they may hold more");
        // an empty tree: folders, and no file anywhere inside (files you cannot see are counted)
        bool empty = files == 0 && dirs > 0 && !partial && unreadable == 0;
        if (empty) tip.Add("An empty folder tree: no file in it at any depth");
        if (e.LinkNote is { } link) tip.Add(link);
        e.SetCell(ContentCopyKey, $"{dirs:N0}{more} folders | {files:N0}{more} files");
        e.SetCell(ContentTipKey, string.Join("\n", tip));
        e.SetCell(ContentKey, text, (long)files * 16_777_216L + Math.Min(dirs, 16_777_215));
        if (empty) e.Offer(ContentFlagKey, null); else e.Withdraw(ContentFlagKey);
    }

    async Task FillFiles(List<Entry> files, CancellationToken token)
    {
        var todo = files;
        for (int round = 0; todo.Count > 0; round++)
        {
            Dictionary<string, FileExplorer.Search.FileKind> kinds;
            try { kinds = await IndexedSearch.FileKindsAsync(todo.Select(e => e.Path), token); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { kinds = new(StringComparer.OrdinalIgnoreCase); }
            var pending = new List<Entry>();
            var ui = new UiBatch(Dispatcher);
            try
            {
                foreach (var e in todo)
                {
                    var k = kinds.GetValueOrDefault(e.Path);
                    if (k is { Pending: true } && round < PendingRounds) { pending.Add(e); continue; }
                    var row = e;
                    ui.Add(() => ShowFile(row, k));
                }
            }
            finally { ui.Flush(); }
            todo = pending;
            if (todo.Count > 0) await Task.Delay(PendingWait, token);
        }
    }

    static void ShowFile(Entry e, FileExplorer.Search.FileKind k)
    {
        string label = k?.Label ?? "";
        e.SetCell(ContentCopyKey, label);
        if (k?.Mismatch is { Length: > 0 } says)
        {
            e.SetCell(ContentTipKey, $"Content is {label}; the extension says {says}");
            e.Offer(ContentFlagKey, null);
        }
        else
        {
            e.SetCell(ContentTipKey, "");
            e.Withdraw(ContentFlagKey);
        }
        e.SetCell(ContentKey, label);
    }
}
