using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileExplorer.Search;

namespace FileExplorer.StartMenu;

// Jump lists, search and the keyboard (split from StartMenuWindow.cs, audit issue 144).
internal sealed partial class StartMenuWindow
{
    // ---- jump lists ----

    async void ShowJump(Entry e, Button row, bool focus)
    {
        if (jumpOwner == e) { if (focus) FirstRow(jump)?.Focus(); return; }
        CloseCascade();
        jumpOwner = e; jumpRow = row;
        var o = options;
        // the warm-up's list shows at once; read again, it replaces that one only if it changed
        jumpCache.TryGetValue(e, out var shown);
        if (shown != null) ShowJumpList(shown, focus);
        // SAB-16: the list shown is always this program's; another program's is not left showing while this one is read
        else if (right.Content == jump) jump.Children.Clear();
        List<StartMenuShell.JumpCategory> categories;
        try { categories = await ShellWorker.Run(() => StartMenuShell.JumpList(e.Owner, e.Target, o.JumpListItems, o.TrackDocuments)); }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException) { categories = shown ?? new List<StartMenuShell.JumpCategory>(); }
        if (jumpOwner != e) return;
        jumpCache[e] = categories;
        if (shown == null || JumpText(shown) != JumpText(categories)) ShowJumpList(categories, focus && shown == null);
    }

    static string JumpText(List<StartMenuShell.JumpCategory> list) =>
        string.Join("\n", list.Select(c => c.Name + "\t" + string.Join("\t", c.Items.Select(i => i.Name + "|" + i.Target + "|" + i.Arguments))));

    /// StartAllBack's jump list view: the right column holds the list in 22-pixel rows under plain headings, the menu
    /// 49 pixels wider and the picture, centred over the wider column, showing the program's icon (SAB-12).
    void ShowJumpList(List<StartMenuShell.JumpCategory> categories, bool focus)
    {
        jump.Children.Clear();
        categories = FitJumpList(categories);
        foreach (var c in categories)
        {
            jump.Children.Add(Header(c.Name, rightColumn: true));
            foreach (var item in c.Items) { var r = Row(item, 16, area: SkinButton.Area.RightItem); r.Height = 22; jump.Children.Add(r); }
        }
        if (categories.Count == 0) jump.Children.Add(new TextBlock { Text = "Nothing here yet.", Margin = new Thickness(8), Foreground = skin.RightText });
        if (right.Content != jump) Transition(1, () => { right.Content = jump; right.ScrollToTop(); });
        else right.ScrollToTop();
        if (pictureFor == null) RestorePicture();
        // from the keyboard (Right), into the list once it is there
        if (focus) Dispatcher.BeginInvoke(() => FirstRow(jump)?.Focus(), DispatcherPriority.Loaded);
    }

    /// SAB-16 (owner 2026-12-01: "When I click in the explorer jump list, everything gets glitched"): as Windows 7's,
    /// a jump list takes the right column's height and never makes the menu taller: what does not fit is left out from
    /// the end, Frequent and Recent before the pinned items and Tasks.
    List<StartMenuShell.JumpCategory> FitJumpList(List<StartMenuShell.JumpCategory> categories)
    {
        double room = (double.IsNaN(Height) ? skin.MinHeight : Height) - skin.BottomVisible - right.Margin.Top - right.Margin.Bottom;
        var heading = Header("Frequent", rightColumn: true);
        heading.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var fitted = categories.Select(c => (c.Name, Items: c.Items.ToList())).ToList();
        double Need() => fitted.Where(c => c.Items.Count > 0).Sum(c => heading.DesiredSize.Height + 22 * c.Items.Count);
        while (Need() > room)
        {
            var with = fitted.Where(c => c.Items.Count > 0).ToList();
            if (with.Count == 0) break;
            var from = with.LastOrDefault(c => c.Name is not ("Pinned" or "Tasks")).Items ?? with.LastOrDefault(c => c.Name != "Tasks").Items ?? with[^1].Items;
            from.RemoveAt(from.Count - 1);
        }
        return fitted.Where(c => c.Items.Count > 0).Select(c => new StartMenuShell.JumpCategory(c.Name, c.Items)).ToList();
    }

    void HideJump()
    {
        if (jumpOwner == null) return;
        jumpOwner = null; jumpRow = null;
        if (right.Content == jump) Transition(0, () => right.Content = places);
        if (pictureFor == null) picture.ShowIcon(null);
    }

    // ---- search (SAB-03) ----

    static readonly TimeSpan FilesDelay = TimeSpan.FromMilliseconds(500);

    async void Search()
    {
        searching?.Cancel();
        HideJump(); CloseCascade(); Notice(null);
        string text = search.Text;
        if (text.Trim().Length == 0) { ShowHome(); return; }
        var cancel = searching = new CancellationTokenSource();
        var token = cancel.Token;
        // the results pane slides in at the first key: programs and settings already read are searched at once while a
        // newer read runs; only the first search after Pathweft starts waits for them, with "Searching…" showing
        if (left.Content != results) Transition(null, () => { results.Children.Clear(); left.Content = results; ShowMode(); });
        else results.Children.Clear();
        var load = StartMenuSearch.Load(options);
        if (!StartMenuSearch.Ready)
        {
            results.Children.Add(new TextBlock { Text = "Searching…", Margin = new Thickness(8, 6, 8, 6), Foreground = skin.Muted });
            await load;
            if (token.IsCancellationRequested) return;
            results.Children.Clear();
        }
        int shown = 0;
        var o = options;
        if (o.SearchPrograms)
            foreach (var g in new[] { StartMenuSearch.Programs(text), StartMenuSearch.Settings(text) })
                if (g is { Total: > 0 }) shown += AddGroup(g);
        // files not searched (Windows' "Don't search" for other files): programs and settings only
        if (o.SearchFiles == 0)
        {
            if (shown == 0) results.Children.Add(new TextBlock { Text = "No items match your search.", Margin = new Thickness(8, 6, 8, 6), Foreground = skin.LeftText });
            SelectFirst();
            return;
        }
        var pending = new TextBlock { Text = "Searching files and folders…", Margin = new Thickness(8, 6, 8, 6), Foreground = skin.Muted };
        results.Children.Add(pending);
        SelectFirst();
        // SEARCH-13 (owner 2026-12-02: "Can you not white half a second at least before sending the first connection?"):
        // programs and settings show at once; the index is asked once typing has paused for FilesDelay
        try { await Task.Delay(FilesDelay, token); }
        catch (OperationCanceledException) { return; }
        List<StartMenuSearch.Group> files; string problem = null;
        try { files = await StartMenuSearch.FilesAsync(text, o.SearchFiles == 2, match, token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException) { files = null; problem = ex.Message; }
        if (token.IsCancellationRequested) return;
        int at = results.Children.IndexOf(pending);
        results.Children.Remove(pending);
        if (files == null)
        {
            var t = new TextBlock { Text = "Files and folders were not searched: " + (problem ?? "the Pathweft index is not answering."), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 6, 8, 6), Foreground = skin.Muted };
            results.Children.Insert(at, t);
            if (shown == 0) results.Children.Insert(at, new TextBlock { Text = "No programs or settings match your search.", Margin = new Thickness(8, 6, 8, 0), Foreground = skin.LeftText });
            SelectFirst();
            return;
        }
        var groupPanel = new StackPanel();
        foreach (var g in files) shown += AddGroup(g, groupPanel);
        results.Children.Insert(at, groupPanel);
        if (shown == 0) results.Children.Insert(at, new TextBlock { Text = "No items match your search.", Margin = new Thickness(8, 6, 8, 6), Foreground = skin.LeftText });
        SelectFirst();
    }

    int AddGroup(StartMenuSearch.Group g, Panel to = null)
    {
        to ??= results;
        // StartAllBack heads each group with its name alone, in larger type
        to.Children.Add(Header(g.Name));
        var rows = new StackPanel();
        to.Children.Add(rows);
        var shown = AddResults(g.Items.Take(StartMenuSearch.PerGroup), rows);
        // SAB-09: a file group's further results, a page at a time, under its rows
        if (g.Words != null && g.Remaining > 0) to.Children.Add(MoreRow(g, rows));
        if (g.Notice != null) to.Children.Add(new TextBlock { Text = g.Notice, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(9, 0, 8, 4), FontSize = 11, Foreground = skin.Muted });
        return shown.Count;
    }

    List<Button> AddResults(IEnumerable<Entry> items, Panel to)
    {
        var added = new List<Button>();
        foreach (var e in items)
        {
            var row = Row(e, options.SearchIcon, area: SkinButton.Area.Result);
            // StartAllBack's result rows: a 24-pixel highlight (more for large icons), indented under the heading
            row.Height = Math.Max(24, options.SearchIcon + 8); row.Margin = new Thickness(9, 2, 0, 2); row.Padding = new Thickness(4, 0, 0, 0);
            if (row.Content is DockPanel dock && dock.Children.OfType<TextBlock>().LastOrDefault() is { } name)
            {
                // a found file or folder shows the folder it is in under its name, on every row at once, so results
                // with the same name tell themselves apart without hovering each one
                if (e.Kind is EntryKind.Document or EntryKind.Folder && Path.GetDirectoryName(e.Target?.TrimEnd('\\')) is { Length: > 0 } parent)
                {
                    int at = dock.Children.IndexOf(name); dock.Children.Remove(name);
                    var where = new TextBlock { FontSize = 11, Foreground = skin.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
                    FitPath(where, parent);
                    var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    lines.Children.Add(name); lines.Children.Add(where);
                    dock.Children.Insert(at, lines);
                    row.Height = Math.Max(36, options.SearchIcon + 8);
                }
                // the result under the pointer has its name underlined
                row.MouseEnter += (_, _) => name.TextDecorations = TextDecorations.Underline;
                row.MouseLeave += (_, _) => name.TextDecorations = null;
                // SAB-09: a file's size and a file or folder's date, at the row's right as in Pathweft's search
                if (e.Size != null || e.Modified != null)
                {
                    var details = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) };
                    details.Children.Add(new TextBlock { Text = e.Size is long size ? MainWindow.Fmt(size) : "", Width = 66, TextAlignment = TextAlignment.Right, FontSize = 11, Foreground = skin.Muted });
                    details.Children.Add(new TextBlock { Text = e.Modified?.ToString("yyyy-MM-dd  HH:mm") ?? "", Width = 104, Margin = new Thickness(10, 0, 0, 0), FontSize = 11, Foreground = skin.Muted });
                    DockPanel.SetDock(details, Dock.Right); dock.Children.Insert(0, details);
                }
            }
            to.Children.Add(row); added.Add(row);
        }
        return added;
    }

    /// Shows a folder path in the width it has: whole when it fits, else its drive and its last folders with "…" between,
    /// as Windows shortens a path, so the folders that tell results apart stay visible.
    static void FitPath(TextBlock t, string full)
    {
        t.Text = full; t.ToolTip = full;
        t.SizeChanged += (_, _) =>
        {
            double width = t.ActualWidth; if (width <= 0) return;
            var face = new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch);
            double dip = VisualTreeHelper.GetDpi(t).PixelsPerDip;
            bool Fits(string s) => new FormattedText(s, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, t.FontSize, Brushes.Black, dip).WidthIncludingTrailingWhitespace <= width;
            string shown = full;
            // the root stays whole: a drive (C:\) or a network share (\\server\share\)
            string root = Path.GetPathRoot(full) ?? "";
            var parts = full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            for (int skip = 1; !Fits(shown) && skip < parts.Length; skip++)
                shown = root.TrimEnd('\\') + "\\…\\" + string.Join("\\", parts[skip..]);
            if (t.Text != shown) t.Text = shown;
        };
    }

    /// "More results": the group's next page from the index, added under its rows; the row goes when none are left.
    Button MoreRow(StartMenuSearch.Group g, StackPanel rows)
    {
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = skin.Muted };
        var more = new SkinButton(SkinButton.Area.Result, skin) { Content = text, Height = 22, Margin = new Thickness(9, 0, 0, 2), Padding = new Thickness(options.SearchIcon + 12, 0, 0, 0) };
        var page = g; bool reading = false;
        void Label() { text.Text = $"More {g.Name.ToLowerInvariant()} ({page.Remaining:N0})"; AutomationProperties.SetName(more, text.Text); }
        Label();
        more.Click += async (_, _) =>
        {
            if (reading) return;
            var token = searching?.Token ?? CancellationToken.None;
            bool focused = more.IsKeyboardFocused;
            reading = true; text.Text = "Reading more…";
            StartMenuSearch.Group next;
            try { next = await StartMenuSearch.GroupAsync(g.Name, g.Words, g.Filter, page.Asked, StartMenuSearch.Page, token); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException) { next = null; }
            reading = false;
            if (token.IsCancellationRequested) return;
            if (next == null) { Label(); Notice("More results were not read: the Pathweft index is not answering."); return; }
            page = next;
            var added = AddResults(next.Items, rows);
            if (next.Remaining == 0 && more.Parent is Panel holder) holder.Children.Remove(more); else Label();
            if (focused && added.Count > 0) added[0].Focus();
            else if (focused && more.Parent == null) LastRow(rows)?.Focus();
        };
        return more;
    }

    void Notice(string text)
    {
        notice.Text = text ?? "";
        notice.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    internal async void Launch(Entry e)
    {
        if (e.Kind == EntryKind.Command && e.Invoke == null) return;
        if (e.Kind == EntryKind.Command) { e.Invoke(); return; }
        if (e.Children != null && e.Target == null) return;
        string problem = await StartMenuShell.Open(e);
        if (problem == null) Dismiss(false); else Notice(problem);
    }

    // ---- keyboard ----

    void Key(object sender, KeyEventArgs e)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        // an open cascading menu takes the keys; Left or Escape in the outermost closes it, back on its row
        if (cascade != null)
        {
            if (cascade.Press(e.Key)) { e.Handled = true; return; }
            if (e.Key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Escape)
            {
                e.Handled = true;
                var anchor = cascade.Anchor;
                CloseCascade();
                anchor.Focus();
                return;
            }
        }
        switch (e.Key)
        {
            case System.Windows.Input.Key.Escape:
                e.Handled = true;
                if (search.Text.Length > 0) { search.Text = ""; search.Focus(); }
                else if (jumpOwner != null) { var row = jumpRow; HideJump(); row?.Focus(); }
                else if (left.Content != home) { ShowHome(); search.Focus(); }
                else Dismiss(true);
                break;
            // SAB-09: Space on a file or folder the search found shows it in Pathweft's preview (Space again closes it)
            case System.Windows.Input.Key.Space when Searching && focused is Button { Tag: Entry { Kind: EntryKind.Document or EntryKind.Folder } found } && IsIn(focused, results)
                && Path.IsPathFullyQualified(found.Target ?? ""):
                e.Handled = true;
                Dismiss(false);
                StartMenuShell.Route(MainWindow.PreviewRequest + found.Target);
                break;
            // SAB-09: the match toggles from the keyboard, Alt and the letter their tooltips name
            case System.Windows.Input.Key.System when Keyboard.Modifiers == ModifierKeys.Alt && matchBar.IsVisible
                && e.SystemKey is System.Windows.Input.Key.C or System.Windows.Input.Key.W or System.Windows.Input.Key.P or System.Windows.Input.Key.R:
                e.Handled = true;
                ToggleMatch(e.SystemKey switch { System.Windows.Input.Key.C => SearchMatchOptions.Case, System.Windows.Input.Key.W => SearchMatchOptions.WholeWord,
                    System.Windows.Input.Key.P => SearchMatchOptions.Path, _ => SearchMatchOptions.Regex });
                break;
            case System.Windows.Input.Key.Enter when search.IsKeyboardFocusWithin:
                e.Handled = true;
                if (FirstRow(left.Content as Panel) is { } first) first.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                break;
            case System.Windows.Input.Key.Down when search.IsKeyboardFocusWithin:
                e.Handled = true; FirstRow(left.Content as Panel)?.Focus();
                break;
            case System.Windows.Input.Key.Up when search.IsKeyboardFocusWithin:
                e.Handled = true; LastRow(left.Content as Panel)?.Focus();
                break;
            case System.Windows.Input.Key.Right when focused is Button { Tag: Entry entry } row && withJumpList.Contains(entry):
                e.Handled = true; ShowJump(entry, row, true);
                break;
            case System.Windows.Input.Key.Right when focused is Button { Tag: Entry entry } row && entry.Children != null && !IsInLeft(row):
                e.Handled = true; OpenSubmenu(entry, row, true);
                break;
            case System.Windows.Input.Key.Right when focused == allPrograms && options.Flyout && !Searching:
                e.Handled = true; OpenFlyout(true);
                break;
            case System.Windows.Input.Key.Left when jumpOwner != null && focused != null && IsIn(focused, jump):
                e.Handled = true; var owner = jumpRow; HideJump(); owner?.Focus();
                break;
            case System.Windows.Input.Key.Down or System.Windows.Input.Key.Up when focused is Button:
                e.Handled = true;
                (focused as UIElement)?.MoveFocus(new TraversalRequest(e.Key == System.Windows.Input.Key.Down ? FocusNavigationDirection.Down : FocusNavigationDirection.Up));
                break;
        }
    }

    static bool IsIn(DependencyObject d, DependencyObject panel) { for (; d != null; d = VisualTreeHelper.GetParent(d)) if (d == panel) return true; return false; }
    static Button FirstRow(Panel p) => p == null ? null : Rows(p).FirstOrDefault();
    static Button LastRow(Panel p) => p == null ? null : Rows(p).LastOrDefault();
    static IEnumerable<Button> Rows(Panel p)
    {
        foreach (var child in p.Children)
            if (child is Button b) yield return b;
            else if (child is Panel inner) foreach (var x in Rows(inner)) yield return x;
    }
}
