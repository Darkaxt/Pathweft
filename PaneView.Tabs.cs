using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace FileExplorer;

public partial class PaneView : UserControl
{
    // Browser-style tabs: folder icon + name + close (x), active one lifted with an accent underline.
    string tabsShown = "";
    string tabListShown = "";

    void BuildTabs()
    {
        var listSignature = string.Join("|", tabs) + "#" + tabs.Count + "^" + string.Join("", pins.Select(p => p ? 1 : 0)) + (closeLast == null ? "0" : "1");
        var signature = listSignature + "@" + tab;
        if (signature == tabsShown) return;
        tabsShown = signature;
        DropOrphanedSpaces();
        if (listSignature == tabListShown && TabStrip.Children.Count == tabs.Count)
        {
            for (int i = 0; i < TabStrip.Children.Count; i++)
            {
                if (TabStrip.Children[i] is Button b)
                {
                    b.Tag = i == tab ? "on" : null;
                    b.Uid = i == tab - 1 ? "beforeActive" : "";
                }
            }
            Dispatcher.BeginInvoke(UpdateStripShape, DispatcherPriority.Loaded);
            return;
        }
        tabListShown = listSignature;
        TabStrip.Children.Clear();
        for (int i = 0; i < tabs.Count; i++)
        {
            int idx = i;
            var name = NameOf(tabs[i]);
            var close = new Button { Style = (Style)FindResource("TabClose"), ToolTip = "Close tab (Ctrl+W)" };
            System.Windows.Automation.AutomationProperties.SetName(close, "Close tab");
            if (tabs.Count == 1 && closeLast == null || pins[i]) close.Visibility = Visibility.Collapsed; // the last tab can't be closed (unless it closes the pane), nor a pinned one
            close.Click += (_, e) => { CloseTab(idx); e.Handled = true; };
            var row = new DockPanel();
            DockPanel.SetDock(close, Dock.Right);
            row.Children.Add(close);
            if (pins[i])
            {
                var pin = new TextBlock { Text = "\uE718", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 2, 0) };
                DockPanel.SetDock(pin, Dock.Right);
                row.Children.Add(pin);
            }
            row.Children.Add(MainWindow.ShellIcon(tabs[i], "\uE8B7", 16, new(0, 0, 7, 0)));
            row.Children.Add(new TextBlock { Text = name == "" ? tabs[i] : name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Content = row, Style = (Style)FindResource("BrowserTab"), Tag = i == tab ? "on" : null, Uid = i == tab - 1 ? "beforeActive" : "", ToolTip = tabs[i] };
            b.Click += (_, _) => SwitchTab(idx);
            b.ContextMenu = TabMenu(idx);
            TabStrip.Children.Add(b);
        }
        FitTabs();
        Dispatcher.BeginInvoke(UpdateStripShape, DispatcherPriority.Loaded); // after the tabs have their sizes
    }

    // ---- dragging tabs: within a pane to reorder, or across to the other pane ----
    static (PaneView Pane, string Path)? dragTab; // static: the other pane must see what is being dragged
    Point tabDragFrom;
    int tabDragIndex = -1;
    int dropIndex = -1;

    /// Which tab sits under a point in the strip, or -1.
    int TabIndexAt(Point p)
    {
        for (int i = 0; i < TabStrip.Children.Count; i++)
        {
            var tabButton = (FrameworkElement)TabStrip.Children[i];
            var at = tabButton.TranslatePoint(new Point(0, 0), TabStrip);
            if (p.X >= at.X && p.X < at.X + tabButton.ActualWidth && p.Y >= at.Y && p.Y < at.Y + tabButton.ActualHeight) return i;
        }
        return -1;
    }

    /// Where the dragged tab would land: the row under the pointer, then the place in that row.
    int InsertIndexAt(DragEventArgs e)
    {
        var p = e.GetPosition(TabStrip);
        int lastInRow = -1;
        for (int i = 0; i < TabStrip.Children.Count; i++)
        {
            var tabButton = (FrameworkElement)TabStrip.Children[i];
            var at = tabButton.TranslatePoint(new Point(0, 0), TabStrip);
            if (TabStrip.Rows > 1 && (p.Y < at.Y || p.Y >= at.Y + tabButton.ActualHeight)) continue; // another row
            if (p.X < at.X + tabButton.ActualWidth / 2) return i;
            lastInRow = i;
        }
        return lastInRow >= 0 ? lastInRow + 1 : TabStrip.Children.Count;
    }


    void Tabs_DragOver(object s, DragEventArgs e)
    {
        e.Handled = true;
        if (dragTab != null && e.Data.GetDataPresent("PathweftTab")) { e.Effects = DragDropEffects.Move; ShowTabDropLine(InsertIndexAt(e)); return; }
        // Files dropped on a tab go into that tab's folder, as on a folder row (owner, 2026-12-19: a file dropped on a
        // tab was ignored)
        ShowTabDropLine(-1);
        e.Effects = TabIndexAt(e.GetPosition(TabStrip)) is var i and >= 0 && ArchiveDragData.HasFiles(e.Data) ? FileDropEffects(e, tabs[i]) : DragDropEffects.None;
    }

    // DragLeave bubbles from every child, so it only counts when the pointer really left the band.
    void Tabs_DragLeave(object s, DragEventArgs e)
    {
        var p = e.GetPosition(TabBand);
        if (p.X < 0 || p.Y < 0 || p.X > TabBand.ActualWidth || p.Y > TabBand.ActualHeight) ShowTabDropLine(-1);
    }

    void ShowTabDropLine(int index)
    {
        if (index == dropIndex) return; // only on change: setting it every move is what flickers
        dropIndex = index;
        if (index < 0) { TabDropLine.Visibility = Visibility.Collapsed; return; }
        // beside the tab it lands before, or after the last tab of the row it was dropped in
        var before = index < TabStrip.Children.Count ? (FrameworkElement)TabStrip.Children[index] : null;
        var after = index > 0 ? (FrameworkElement)TabStrip.Children[index - 1] : null;
        var row = after != null && (before == null || before.TranslatePoint(new Point(0, 0), TabBand).Y > after.TranslatePoint(new Point(0, 0), TabBand).Y + 1)
            ? after : before;
        if (row == null) return;
        var at = row.TranslatePoint(new Point(0, 0), TabBand);
        double x = row == before ? at.X : at.X + row.ActualWidth;
        Canvas.SetLeft(TabDropLine, x - 1.5);
        Canvas.SetTop(TabDropLine, at.Y + 4);
        TabDropLine.Height = Math.Max(0, row.ActualHeight - 4);
        TabDropLine.Visibility = Visibility.Visible;
    }

    void Tabs_Drop(object s, DragEventArgs e)
    {
        int at = dropIndex;
        ShowTabDropLine(-1);
        if (!(dragTab != null && e.Data.GetDataPresent("PathweftTab")))
        {
            e.Handled = true;
            if (TabIndexAt(e.GetPosition(TabStrip)) is not (var i and >= 0) || ArchiveDragData.Files(e.Data) is not { Length: > 0 } files) { e.Effects = DragDropEffects.None; return; }
            var effects = FileDropEffects(e, tabs[i]);
            if (effects == DragDropEffects.None) { e.Effects = effects; return; }
            FilesDropped?.Invoke(files.ToList(), tabs[i], effects == DragDropEffects.Move, ArchiveDragData.Hits(e.Data));
            e.Effects = DragDropEffects.Copy; // as Drop_Drop: Ferry moves the files itself
            return;
        }
        if (dragTab is not { } drag || at < 0) return;
        e.Handled = true;
        if (drag.Pane == this)
        {
            int from = tabs.IndexOf(drag.Path);
            if (from < 0 || at == from || at == from + 1) return;
            var active = tabs[tab];
            var pinned = pins[from];
            tabs.RemoveAt(from); pins.RemoveAt(from);
            tabs.Insert(at > from ? at - 1 : at, drag.Path); pins.Insert(at > from ? at - 1 : at, pinned);
            tab = tabs.IndexOf(active);
            BuildTabs();
        }
        else
        {
            if (drag.Pane.IsPinned(drag.Path)) return; // a pinned tab stays where it was pinned
            drag.Pane.TakeTabAway(drag.Path);
            ParkSpace();
            pins.Insert(Math.Clamp(at, 0, tabs.Count), false);
            tabs.Insert(Math.Clamp(at, 0, tabs.Count), drag.Path);
            tab = at;
            Navigate(drag.Path, record: false);
            Activated?.Invoke();
        }
        Settings.Save();
    }

    /// Removes a tab that has been dragged to the other pane; a pane always keeps one.
    void TakeTabAway(string path)
    {
        int i = tabs.IndexOf(path);
        if (i < 0) return;
        if (tabs.Count == 1) { tabs[0] = System.IO.Path.GetPathRoot(path) ?? path; Navigate(tabs[0], record: false); return; }
        ParkSpace();
        tabs.RemoveAt(i); pins.RemoveAt(i);
        if (i < tab || tab == tabs.Count) tab--;
        Navigate(Dir, record: false);
        ResumeSpace();
    }

    bool IsPinned(string path) => tabs.IndexOf(path) is >= 0 and var i && pins[i];

    // ---- remembering the open tabs ----
    public IReadOnlyList<string> OpenTabs => tabs;
    public int ActiveTab => tab;
    public List<int> PinnedTabs => Enumerable.Range(0, tabs.Count).Where(i => pins[i]).ToList();

    /// False when no saved destination is present. Missing local descendants
    /// recover when shown; offline tabs, their positions and pins are retained.
    public bool Restore(List<string> paths, int active, List<int> pinned = null)
    {
        var usable = paths.Select((p, i) => (p, pin: pinned?.Contains(i) == true))
                          .Where(x => !string.IsNullOrWhiteSpace(x.p)).ToList();
        if (usable.Count == 0) return false;
        tabs.Clear(); pins.Clear();
        tabs.AddRange(usable.Select(x => x.p)); pins.AddRange(usable.Select(x => x.pin));
        tab = Math.Clamp(active, 0, tabs.Count - 1);
        Navigate(Dir, record: false);
        return true;
    }

    // Each tab gets up to 170 px; when they don't all fit they shrink evenly, and below 120 px they
    // wrap into more rows instead, which stay put: switching tabs never reorders the rows.
    const double TabMax = 170, TabMin = 120;
    internal void FitTabs()
    {
        double room = TabBand.ActualWidth - 4 /* left edge */ - NewTabBox.ActualWidth - CaptionSpace.Width - 8 /* keep some strip visible */;
        if (room <= 0) return;
        int perRow = Math.Max(1, (int)(room / TabMin));
        if (tabs.Count <= perRow) { TabStrip.Rows = 1; TabStrip.Columns = 0; TabStrip.Width = Math.Min(tabs.Count * TabMax, room); }
        else { TabStrip.Columns = perRow; TabStrip.Rows = (tabs.Count + perRow - 1) / perRow; TabStrip.Width = room; }
        Dispatcher.BeginInvoke(UpdateStripShape, DispatcherPriority.Loaded);
    }
    void TabBand_SizeChanged(object s, SizeChangedEventArgs e) { FitTabs(); UpdateStripShape(); }

    // The strip, minus the active tab. Built by hand rather than stretched, so the corner radii stay
    // round whatever the tab width is.
    const double TabRadius = 8, TabFlare = 8, StripTop = 4;
    void UpdateStripShape()
    {
        double w = TabBand.ActualWidth, h = TabBand.ActualHeight;
        if (w <= 0 || h <= 0) return;
        StripShape.Width = w; StripShape.Height = h;

        var band = new RectangleGeometry(new Rect(0, 0, w, h), 9, 9);
        Geometry shape = band;
        if (tab >= 0 && tab < TabStrip.Children.Count && TabStrip.Children[tab] is FrameworkElement activeTab)
        {
            var at = activeTab.TranslatePoint(new Point(0, 0), TabBand);
            double x = at.X, tw = activeTab.ActualWidth;
            var cut = new StreamGeometry();
            using (var g = cut.Open())
            if (TabStrip.Rows > 1)
            {
                // several rows: the active tab may sit above another row, so it is cut out on its own
                // instead of flaring into the panel below
                double top = at.Y + StripTop, bottom = at.Y + activeTab.ActualHeight;
                g.BeginFigure(new Point(x, bottom), true, true);
                g.LineTo(new Point(x, top + TabRadius), true, true);
                g.ArcTo(new Point(x + TabRadius, top), new Size(TabRadius, TabRadius), 0, false, SweepDirection.Clockwise, true, true);
                g.LineTo(new Point(x + tw - TabRadius, top), true, true);
                g.ArcTo(new Point(x + tw, top + TabRadius), new Size(TabRadius, TabRadius), 0, false, SweepDirection.Clockwise, true, true);
                g.LineTo(new Point(x + tw, bottom), true, true);
            }
            else
            {
                g.BeginFigure(new Point(x - TabFlare, h), true, true);
                g.QuadraticBezierTo(new Point(x, h), new Point(x, h - TabFlare), true, true);           // flare out, bottom left
                g.LineTo(new Point(x, StripTop + TabRadius), true, true);
                g.ArcTo(new Point(x + TabRadius, StripTop), new Size(TabRadius, TabRadius), 0, false, SweepDirection.Clockwise, true, true);
                g.LineTo(new Point(x + tw - TabRadius, StripTop), true, true);
                g.ArcTo(new Point(x + tw, StripTop + TabRadius), new Size(TabRadius, TabRadius), 0, false, SweepDirection.Clockwise, true, true);
                g.LineTo(new Point(x + tw, h - TabFlare), true, true);
                g.QuadraticBezierTo(new Point(x + tw, h), new Point(x + tw + TabFlare, h), true, true); // flare out, bottom right
            }
            cut.Freeze();
            shape = new CombinedGeometry(GeometryCombineMode.Exclude, band, cut);
        }
        shape.Freeze();
        StripShape.Data = shape;
        PlaceNewTab();
    }

    /// TABS-09: + sits right after the last tab, on the last tab's row, also when the tabs wrap into several rows
    /// (it stays docked after the tab grid for layout, so the room it needs is always kept, and is moved onto the row).
    void PlaceNewTab()
    {
        if (TabStrip.Children.Count == 0 || TabStrip.Children[^1] is not FrameworkElement last || last.ActualWidth <= 0) { NewTabBox.RenderTransform = Transform.Identity; return; }
        var at = last.TranslatePoint(new Point(last.ActualWidth, 0), TabBand);
        var home = VisualTreeHelper.GetOffset(NewTabBox);
        NewTabBox.Height = last.ActualHeight; // one row high, the + centred on it
        NewTabBox.RenderTransform = new TranslateTransform(at.X - home.X, at.Y - home.Y);
    }

    public void NewTab() { ParkSpace(); tabs.Insert(tab + 1, Dir); pins.Insert(tab + 1, false); tab++; Navigate(Dir, record: false); }

    /// TABS-08: + and Ctrl+T start a fresh tab at This PC, the drives and folders to go on from.
    public void NewStartTab() { ParkSpace(); tabs.Insert(tab + 1, ThisPC); pins.Insert(tab + 1, false); tab++; Navigate(ThisPC, record: false); List.Focus(); }

    /// TABS-08: Duplicate: a second tab at the same place, next to it and active, unpinned.
    internal void DuplicateTab(int i)
    {
        ParkSpace();
        tabs.Insert(i + 1, tabs[i]); pins.Insert(i + 1, false);
        tab = i + 1;
        Navigate(tabs[tab], record: false);
        List.Focus();
    }

    /// What closing the last tab does instead of nothing: the second pane hides itself (Settings → "Close the second pane
    /// with its last tab"). The tab stays, so the pane comes back as it was. Null: the last tab can't be closed.
    Action closeLast;
    public Action CloseLastTab
    {
        get => closeLast;
        set { closeLast = value; tabsShown = ""; if (Dir != "") BuildTabs(); } // the last tab's close button comes or goes
    }

    public void CloseTab(int i = -1)
    {
        int idx = i < 0 ? tab : i;
        if (pins[idx]) return;
        if (tabs.Count == 1) { closeLast?.Invoke(); return; }
        TabClosed?.Invoke(tabs[idx]);
        ParkSpace(); // closing another tab keeps this one's analysis
        tabs.RemoveAt(idx); pins.RemoveAt(idx);
        if (idx < tab || tab == tabs.Count) tab--;
        Navigate(Dir, record: false);
        List.Focus();
        if (!ResumeSpace()) RecallTab(focus: true);
    }
    public void SwitchTab(int i)
    {
        i = (i + tabs.Count) % tabs.Count;
        if (i == tab && !InSearch) return; // as in Explorer, clicking the tab on screen changes nothing
        ParkSpace(); RememberTab(); tab = i; back.Clear(); fwd.Clear(); Navigate(Dir, record: false); List.Focus();
        if (!ResumeSpace()) RecallTab(focus: true);
    }
    public void NextTab(int step) => SwitchTab(tab + step);


    /// The tab showing `path`, or -1. Opening a folder from outside switches to it instead of adding a duplicate.
    public int FindTab(string path) => tabs.FindIndex(t => t.TrimEnd('\\').Equals(path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
    public void ShowTab(int i, string select = null)
    {
        if (i == tab && SpaceAnalyzing && select == null) return;
        ParkSpace(); RememberTab(); tab = i; back.Clear(); fwd.Clear();
        if (select != null) DiscardParkedSpace(Dir); // an item is to be shown in the folder's listing
        Navigate(Dir, select, record: false);
        if (!ResumeSpace() && select == null) RecallTab(focus: List.IsKeyboardFocusWithin);
    }

    /// Room kept free at the right of the tab row for the window's own buttons, which sit over it.
    /// Part of the tab row, so it still moves the window like the rest of the row's empty space.
    public void ReserveCaption(double width) { CaptionSpace.Width = width; FitTabs(); }

    // The empty part of the tab row moves the window, as a title bar would: the window has no other.
    void TabBand_MouseDown(object s, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == TabBand || e.OriginalSource is Border { Child: null }) (Window.GetWindow(this) as MainWindow)?.CaptionDown(e);
    }

    public void OpenInBackgroundTab(string path) { tabs.Insert(tab + 1, path); pins.Insert(tab + 1, false); BuildTabs(); }

    /// Pinned tabs sit together at the left and have no close button; Ctrl+W and middle-click pass them by.
    public void TogglePin(int i)
    {
        var path = tabs[i]; var active = tabs[tab];
        bool pin = !pins[i];
        tabs.RemoveAt(i); pins.RemoveAt(i);
        int at = pins.Count(p => p); // first place after the pinned group
        tabs.Insert(at, path); pins.Insert(at, pin);
        tab = i == tab ? at : tabs.IndexOf(active);
        BuildTabs();
        Settings.Save();
    }

    ContextMenu TabMenu(int i)
    {
        var menu = new ContextMenu();
        var duplicate = new MenuItem { Header = "Duplicate" };
        duplicate.Click += (_, _) => DuplicateTab(i);
        var pin = new MenuItem { Header = pins[i] ? "Unpin tab" : "Pin tab" };
        pin.Click += (_, _) => TogglePin(i);
        var close = new MenuItem { Header = "Close tab", InputGestureText = "Ctrl+W", IsEnabled = !pins[i] && (tabs.Count > 1 || closeLast != null) };
        close.Click += (_, _) => CloseTab(i);
        var others = new MenuItem { Header = "Close other tabs", IsEnabled = pins.Where((p, j) => j != i && !p).Any() };
        others.Click += (_, _) => CloseOtherTabs(i);
        menu.Items.Add(duplicate); menu.Items.Add(pin); menu.Items.Add(new Separator()); menu.Items.Add(close); menu.Items.Add(others);
        return menu;
    }

    /// Every tab but this one and the pinned ones; this one becomes the active tab.
    void CloseOtherTabs(int keep)
    {
        for (int j = tabs.Count - 1; j >= 0; j--)
            if (j != keep && !pins[j]) { TabClosed?.Invoke(tabs[j]); tabs.RemoveAt(j); pins.RemoveAt(j); if (j < keep) keep--; }
        ParkSpace();
        tab = keep;
        Navigate(Dir, record: false);
        ResumeSpace();
        List.Focus();
    }


    void NewTab_Click(object s, RoutedEventArgs e) => NewStartTab();
}
