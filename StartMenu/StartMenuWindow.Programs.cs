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

// Pinned-list drops, All Programs and the cascading menus (split from StartMenuWindow.cs, audit issue 144).
internal sealed partial class StartMenuWindow
{
    // ---- SAB-31: programs dragged onto the pinned list ----

    const string DragFormat = "Pathweft.StartMenu.Entry";
    Point? pressAt; Entry dragged; InsertionLine insertion;
    readonly DispatcherTimer backTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };

    /// A program row can be dragged: onto the pinned list to pin it there or move it, or out as its shortcut file
    /// (copied or linked, never moved, so its pinned or All Programs shortcut stays where it is).
    internal T Draggable<T>(T row, Entry e) where T : ButtonBase
    {
        if (!StartMenuItems.CanPin(e)) return row;
        row.PreviewMouseLeftButtonDown += (_, a) => pressAt = a.GetPosition(row);
        row.PreviewMouseLeftButtonUp += (_, _) => pressAt = null;
        row.PreviewMouseMove += (_, a) =>
        {
            if (a.LeftButton != MouseButtonState.Pressed || pressAt is not { } start) return;
            var now = a.GetPosition(row);
            if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            pressAt = null; hover.Stop();
            row.ReleaseMouseCapture(); // the press ends with the drag: the row does not also start the program
            var data = new DataObject(DragFormat, e.Target);
            data.SetFileDropList([e.Target]);
            dragged = e;
            try { DragDrop.DoDragDrop(row, data, DragDropEffects.Copy | DragDropEffects.Link); }
            finally { dragged = null; backTimer.Stop(); HideInsertion(); }
        };
        return row;
    }

    /// The program a drag carries: a row of this menu, or one launchable file dragged in from a folder.
    Entry DraggedEntry(IDataObject data)
    {
        if (dragged != null) return dragged;
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files
            && StartMenuItems.IsLaunchable(files[0]) && File.Exists(files[0])) return StartMenuItems.Program(files[0]);
        return null;
    }

    List<(double Top, double Height)> PinnedBounds() => home.Children.OfType<FrameworkElement>().Take(pinned.Count)
        .Select(r => (r.TranslatePoint(new Point(), home).Y, r.ActualHeight)).ToList();

    /// Where a drop lands among the pinned programs: before the first row whose middle is below the pointer.
    internal static int InsertionIndex(IReadOnlyList<(double Top, double Height)> rows, double y)
    {
        for (int i = 0; i < rows.Count; i++) if (y < rows[i].Top + rows[i].Height / 2) return i;
        return rows.Count;
    }

    /// A program that is not pinned yet drops on the pinned rows or just below them; a pinned one anywhere in the list.
    internal static bool InPinnedArea(IReadOnlyList<(double Top, double Height)> rows, double y, double rowHeight) =>
        rows.Count == 0 ? y < rowHeight : y < rows[^1].Top + rows[^1].Height + rowHeight / 2;

    (Entry Entry, int To, double LineY) DropTarget(DragEventArgs a)
    {
        var entry = DraggedEntry(a.Data);
        if (entry == null || left.Content != home) return (null, -1, 0);
        var rows = PinnedBounds();
        double y = a.GetPosition(home).Y;
        if (!pinned.Contains(entry) && !InPinnedArea(rows, y, options.ProgramIcon + 8)) return (null, -1, 0);
        int to = InsertionIndex(rows, y);
        double line = to < rows.Count ? rows[to].Top : rows.Count > 0 ? rows[^1].Top + rows[^1].Height : 0;
        return (entry, to, line);
    }

    void AcceptDrops()
    {
        home.AllowDrop = true;
        void Over(object sender, DragEventArgs a)
        {
            var (entry, _, line) = DropTarget(a);
            a.Effects = entry != null && a.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.None;
            if (a.Effects == DragDropEffects.None) HideInsertion(); else ShowInsertion(line);
            a.Handled = true;
        }
        home.DragEnter += Over; home.DragOver += Over;
        home.DragLeave += (_, _) => HideInsertion();
        home.Drop += (sender, a) =>
        {
            var (entry, to, _) = DropTarget(a);
            HideInsertion(); a.Handled = true;
            if (entry == null) return;
            bool move = pinned.Contains(entry);
            try
            {
                if (move) { if (!StartMenuItems.MovePinned(entry, to)) Notice("Windows' pin list could not be read, so the pinned programs keep their order."); }
                else StartMenuItems.PinAt(entry, to);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Notice(ex.Message); }
            _ = Refresh();
        };
        // as in Windows 7, a program dragged from All Programs onto Back goes back to the pinned list
        allPrograms.AllowDrop = true;
        allPrograms.DragEnter += (_, a) => { if (left.Content == inPlace && DraggedEntry(a.Data) != null) backTimer.Start(); a.Effects = DragDropEffects.None; a.Handled = true; };
        allPrograms.DragOver += (_, a) => { a.Effects = DragDropEffects.None; a.Handled = true; };
        allPrograms.DragLeave += (_, _) => backTimer.Stop();
        backTimer.Tick += (_, _) => { backTimer.Stop(); if (left.Content == inPlace) ShowHome(); };
    }

    void ShowInsertion(double y)
    {
        if (insertion == null)
        {
            if (AdornerLayer.GetAdornerLayer(home) is not { } layer) return;
            insertion = new InsertionLine(home, skin.LeftText);
            layer.Add(insertion);
        }
        insertion.Y = y; insertion.InvalidateVisual();
    }

    void HideInsertion()
    {
        if (insertion == null) return;
        AdornerLayer.GetAdornerLayer(home)?.Remove(insertion);
        insertion = null;
    }

    /// The line a dragged program would be dropped at, across the programs list.
    sealed class InsertionLine : Adorner
    {
        readonly Brush brush;
        internal double Y;
        internal InsertionLine(UIElement on, Brush brush) : base(on) { this.brush = brush; IsHitTestVisible = false; }
        protected override void OnRender(DrawingContext dc)
        {
            double width = ((FrameworkElement)AdornedElement).ActualWidth;
            dc.DrawRectangle(brush, null, new Rect(4, Math.Max(0, Y - 1), Math.Max(0, width - 8), 2));
        }
    }

    void BuildPlaces(string user)
    {
        places.Children.Clear();
        foreach (var e in column)
        {
            if (ReferenceEquals(e, StartMenuItems.Separator)) { places.Children.Add(Line(rightColumn: true)); continue; }
            var row = Row(e, 16, submenu: e.Children != null, glyph: options.RightPaneGlyphs, area: SkinButton.Area.RightItem);
            // StartAllBack's rows: a 32-pixel highlight every 35
            row.Height = PlaceRow - 3; row.Margin = new Thickness(0, 3, 0, 0);
            // the account's own row is in regular type, as StartAllBack's (guest, S112), not semibold
            places.Children.Add(row);
        }
        var action = StartMenuPower.Button(options.PowerAction).Name;
        powerText.Text = action;
        // StartAllBack shows a key beside Sign out, a moon beside Sleep and Hibernate and the power symbol beside the rest
        powerGlyph.Text = action switch { "Sign out" => "\uE8D7", "Sleep" or "Hibernate" => "\uE708", _ => "\uE7E8" };
        bool update = StartMenuPower.UpdatePending;
        updateBadge.Visibility = update ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(powerButton, update ? action + " (update pending)" : action);
        userPicture = null;
        if (user != null && options.UserPicture)
            try
            {
                var image = new BitmapImage();
                image.BeginInit(); image.UriSource = new Uri(user); image.DecodePixelWidth = 128; image.CacheOption = BitmapCacheOption.OnLoad; image.EndInit();
                userPicture = image;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException or ArgumentException) { }
        picture.Picture = userPicture;
    }

    // ---- All Programs ----

    Task<List<Entry>> Programs()
    {
        if (programs == null) { programsStale = false; programs = ReadPrograms(); }
        else if (programsStale && rereading == null) { programsStale = false; _ = Reread(programs, rereading = ReadPrograms()); }
        return programs;
    }

    Task<List<Entry>> ReadPrograms() { var o = options; programsRead = DateTime.UtcNow; return ShellWorker.Run(() => StartMenuItems.AllPrograms(o)); }

    // SAB-13 (owner 2026-11-30: "All programs have a list population delay when loading"): the list read again replaces
    // the one shown once it is complete, and its icons are read in the background, so an opening never waits for it
    async Task Reread(Task<List<Entry>> shown, Task<List<Entry>> next)
    {
        try { await next; if (programs == shown) { programs = next; Warm(); } }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException) { programsStale = true; }
        finally { rereading = null; }
    }

    void AllProgramsClicked()
    {
        hover.Stop();
        // "See more results": the search goes on in Pathweft's own search
        // with the match toggles that are on (SAB-09), or in Windows' search flyout (Start_AskCortana, SAB-27)
        if (Searching && search.Text.Trim().Length > 0)
        {
            var text = search.Text.Trim();
            Dismiss(false);
            if (options.SearchFlyout) StartMenuShell.WindowsSearch(text); else StartMenuShell.Route(MainWindow.SearchRequestFor(text, match));
            return;
        }
        if (left.Content == inPlace) { ShowHome(); return; }
        if (options.Flyout) OpenFlyout(); else _ = ShowInPlace();
    }

    // ---- cascading menus (SAB-12) ----

    StartMenuCascade cascade;
    int cascadeAsked; // a newer request (or a close) makes an opening still reading its list give up

    internal StartMenuSkin Skin => skin;
    internal IntPtr Handle => handle;

    /// StartAllBack's cascading All Programs: a menu beside the programs column, in columns as tall as the screen, each
    /// folder its own menu beside it.
    async void OpenFlyout(bool selectFirst = false)
    {
        if (cascade?.Anchor == allPrograms) { if (selectFirst) cascade.SelectFirst(); return; }
        int ask = ++cascadeAsked;
        var list = await Programs();
        if (ask != cascadeAsked || !IsVisible || Searching) return;
        ShowCascade(allPrograms, list, options.AllProgramsIcon, openFolders: false, selectFirst);
    }

    /// A right-column item shown as a menu (StartAllBack's "display as a menu"): its contents cascade beside it, and
    /// a folder in it opens in Pathweft when clicked, as in Windows.
    async void OpenSubmenu(Entry e, Button row, bool selectFirst = false)
    {
        if (cascade?.Anchor == row) { if (selectFirst) cascade.SelectFirst(); return; }
        int ask = ++cascadeAsked;
        IReadOnlyList<Entry> children;
        try { children = await ShellWorker.Run(e.Children); }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException) { children = []; }
        if (ask != cascadeAsked || !IsVisible || !row.IsMouseOver && !row.IsKeyboardFocusWithin) return;
        ShowCascade(row, children, options.FlyoutIcon, openFolders: true, selectFirst);
    }

    void ShowCascade(Button anchor, IReadOnlyList<Entry> list, int iconSize, bool openFolders, bool selectFirst)
    {
        CloseCascade();
        HideJump();
        cascade = anchor == allPrograms ? AllProgramsMenu(list) : Cascade(anchor, list, iconSize, openFolders);
        if (anchor is SkinButton hot) hot.Selected = true;
        cascade.ShowBeside();
        if (selectFirst) cascade.SelectFirst();
    }

    StartMenuCascade Cascade(Button anchor, IReadOnlyList<Entry> list, int iconSize, bool openFolders)
    {
        var c = new StartMenuCascade(this, anchor, list, iconSize, openFolders);
        // reaching the menu keeps it open, whatever rows the pointer crossed on the way
        c.MouseEnter += (_, _) => hover.Stop();
        return c;
    }

    // SAB-23 (owner 2026-12-02: "Each time I click on All programs, I have to wait 2-3 seconds, why is the rendering not
    // cached and refreshed only if/when the entries change?"): the All Programs menu is made once, hidden rather than
    // closed, and shown again as it is; it is made again only when its entries, their icon size or the style change.
    // It is made ahead in the background warm-up, so even the first opening shows it at once.
    StartMenuCascade allMenu;
    (string Entries, int Icon, StartMenuSkin Skin) allMenuKey;

    StartMenuCascade AllProgramsMenu(IReadOnlyList<Entry> list)
    {
        var key = (EntriesKey(list), options.AllProgramsIcon, skin);
        if (allMenu != null && allMenuKey == key) return allMenu;
        allMenu?.CloseAll();
        allMenu = Cascade(allPrograms, list, options.AllProgramsIcon, openFolders: false);
        allMenuKey = key;
        return allMenu;
    }

    /// What a list shows: a list read again with the same entries keeps the menu already made.
    static string EntriesKey(IReadOnlyList<Entry> list) =>
        string.Join("", list.Select(e => $"{e.Name}{e.Kind}{e.Target}{e.Icon}{e.New}{e.Tip}{e.Children != null}"));

    void CloseCascade()
    {
        cascadeAsked++;
        if (cascade == null) return;
        var c = cascade; cascade = null;
        if (c == allMenu) c.HideAll(); else c.CloseAll();
        if (c.Anchor is SkinButton b) b.Selected = false;
    }

    /// The in-place list: All Programs replaces the pinned and recent programs; a folder opens below itself.
    async Task ShowInPlace()
    {
        var list = await Programs();
        inPlace.Children.Clear();
        foreach (var e in list) inPlace.Children.Add(InPlaceRow(e, 0));
        Transition(null, () => { left.Content = inPlace; ShowMode(); left.ScrollToTop(); });
    }

    Button InPlaceRow(Entry e, int depth)
    {
        bool open = false;
        Button row = null;
        row = Draggable(Row(e, options.AllProgramsIcon, click: e.Children == null ? null : Toggle), e);
        row.Margin = new Thickness(depth * 14, 0, 0, 0);
        if (e.Children == null) return row;
        async void Toggle()
        {
            int at = inPlace.Children.IndexOf(row) + 1;
            if (open)
            {
                // the folder's rows, and the rows of its open subfolders, are the deeper ones below it
                while (at < inPlace.Children.Count && inPlace.Children[at] is FrameworkElement f && f.Margin.Left > row.Margin.Left) inPlace.Children.RemoveAt(at);
                open = false; return;
            }
            open = true;
            var children = await ShellWorker.Run(e.Children);
            at = inPlace.Children.IndexOf(row) + 1;
            if (at == 0 || !open) return;
            foreach (var c in children) inPlace.Children.Insert(at++, InPlaceRow(c, depth + 1));
        }
        row.PreviewKeyDown += (_, args) => { if (args.Key == System.Windows.Input.Key.Right && !open || args.Key == System.Windows.Input.Key.Left && open) { args.Handled = true; Toggle(); } };
        return row;
    }

    void ShowHome()
    {
        CloseCascade();
        if (left.Content != home) Transition(null, () => { left.Content = home; ShowMode(); });
        HideJump();
    }

    void PowerMenu(Button from)
    {
        // SAB-20: as StartAllBack's, the menu opens right of the arrow, its bottom level with the button's
        var menu = new ContextMenu
        {
            PlacementTarget = from, Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = (popup, target, _) => [new CustomPopupPlacement(new Point(target.Width, target.Height - popup.Height), PopupPrimaryAxis.Horizontal)],
        };
        ThemeMenu(menu, skin);
        menu.Closed += (_, _) => Rest();
        foreach (var (name, glyph, run) in StartMenuPower.Menu(StartMenuPower.Button(options.PowerAction).Name))
        {
            if (name == null) { if (menu.Items.Count > 0 && menu.Items[menu.Items.Count - 1] is not Separator) menu.Items.Add(new Separator()); continue; }
            var item = new MenuItem { Header = name, Icon = glyph == null ? null : MenuIcons.GlyphIcon(glyph) };
            AutomationProperties.SetName(item, name);
            item.Click += (_, _) => { Dismiss(false); run(); };
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0 && menu.Items[menu.Items.Count - 1] is Separator) menu.Items.RemoveAt(menu.Items.Count - 1);
        menu.IsOpen = true;
    }
}
