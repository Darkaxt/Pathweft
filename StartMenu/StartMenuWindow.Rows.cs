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

// Rows, icons, warm-up and the item menus with their theming (split from StartMenuWindow.cs, audit issue 144).
internal sealed partial class StartMenuWindow
{
    // ---- rows ----

    Button Row(Entry e, int iconSize, bool hasJump = false, bool submenu = false, Action click = null, bool glyph = false, SkinButton.Area area = SkinButton.Area.LeftItem, bool programsList = false)
    {
        var row = new SkinButton(area, skin) { Tag = e, ToolTip = e.Tip, Padding = new Thickness(6, 0, 0, 0) };
        row.Foreground = area == SkinButton.Area.RightItem ? skin.RightText : skin.LeftText;
        var content = new DockPanel();
        if (hasJump || submenu)
        {
            var arrow = new Border { Background = Brushes.Transparent, Width = 22, Child = Arrow(area) };
            // a jump list opens when its arrow is clicked, as in StartAllBack (a submenu still opens on hover); the press
            // is taken here so the row does not also start the program
            if (hasJump) arrow.PreviewMouseLeftButtonDown += (_, a) => { a.Handled = true; hover.Stop(); if (jumpOwner == e) HideJump(); else ShowJump(e, row, false); };
            else arrow.MouseEnter += (_, _) => WhenMoved(arrow, () => { hover.Stop(); OpenSubmenu(e, row); });
            DockPanel.SetDock(arrow, Dock.Right); content.Children.Add(arrow);
        }
        var image = new Image { Width = iconSize, Height = iconSize, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        if (glyph && e.Glyph != null)
            content.Children.Add(new TextBlock { Text = e.Glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = iconSize, Width = iconSize, Margin = image.Margin, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center });
        else content.Children.Add(image);
        var text = new TextBlock { Text = e.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        // a new program in the programs list is drawn as StartAllBack draws it (S114); elsewhere, as in All Programs, a
        // new program has a dot and a folder the count of new programs inside (SAB-08)
        if (programsList) { row.IsNew = e.New; content.Children.Add(text); }
        else content.Children.Add(StartMenuSkin.Marked(text, skin.NewMark(e)));
        // a program or right-column item shows its large icon in the user picture's place while it is hot (SAB-12)
        if (area is SkinButton.Area.RightItem or SkinButton.Area.LeftItem)
        {
            row.MouseEnter += (_, _) => ShowItemIcon(e, row);
            // SAB-29: in the right column the gaps and separators between items keep the hot icon; the picture goes back
            // only when the pointer leaves the column (right.MouseLeave)
            row.MouseLeave += (_, _) => { if (pictureFor == row && !(area == SkinButton.Area.RightItem && right.IsMouseOver)) RestorePicture(); };
        }
        row.Content = content;
        if (iconSize >= 24) row.MinHeight = iconSize + 8;
        AutomationProperties.SetName(row, e.Name);
        if (image.Parent != null) LoadIcon(image, e, iconSize);
        row.Click += (_, _) => { if (click != null) click(); else Launch(e); };
        row.MouseEnter += (_, _) => WhenMoved(row, () =>
        {
            Action act = submenu ? () => OpenSubmenu(e, row)
                : jumpOwner == e ? null
                : jumpOwner != null && IsInLeft(row) ? (Action)HideJump : null;
            // as in Windows' cascading menus, resting on another row closes an open menu
            if (cascade != null && cascade.Anchor != row) { var then = act; act = () => { CloseCascade(); then?.Invoke(); }; }
            if (act != null) Hover(e, act); else hover.Stop();
        });
        row.ContextMenu = ItemMenu(e);
        return row;
    }

    bool IsInLeft(DependencyObject d) { for (; d != null; d = VisualTreeHelper.GetParent(d)) if (d == left) return true; return false; }

    // the rows are made again at each opening: an icon already read is shown at once, so the icons do not blink away;
    // the warm-up (Warm) reads them in the background before the menu is first opened
    readonly Dictionary<(string, int), ImageSource> icons = [];

    int Pixels(int size) => (int)Math.Round(size * VisualTreeHelper.GetDpi(this).DpiScaleX);

    /// An item's icon at a size in device pixels: from the cache, else read on the Shell thread and kept.
    async Task<ImageSource> CachedIcon(Entry e, int pixels)
    {
        var key = (e.Icon ?? e.Target, pixels);
        if (key.Item1 != null && icons.TryGetValue(key, out var known)) return known;
        ImageSource icon = null;
        try { icon = await StartMenuShell.Icon(e, pixels); }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException) { }
        if (key.Item1 != null && icon != null) { if (icons.Count > 4000) icons.Clear(); icons[key] = icon; }
        return icon;
    }

    // a cached icon completes at once, so it is set before the row is first drawn
    internal async void LoadIcon(Image image, Entry e, int size) => image.Source = await CachedIcon(e, Pixels(size));

    internal Button pictureFor;
    internal async void ShowItemIcon(Entry e, Button row)
    {
        pictureFor = row;
        if (!options.UserPicture) return;
        if (e.Kind == EntryKind.Command) { RestingPicture(row); return; }
        var icon = await CachedIcon(e, Pixels(48));
        if (pictureFor == row && row.IsMouseOver) picture.ShowIcon(icon);
    }

    /// The pointer gone from an item: the picture shows the open jump list's program, as StartAllBack's does, or the user.
    /// Deferred until the mouse move's input is handled, so moving straight onto the next item keeps the current icon until
    /// that item's icon replaces it, instead of flashing the account picture between them (SAB-28).
    internal void RestorePicture()
    {
        pictureFor = null;
        Dispatcher.BeginInvoke(() => { if (pictureFor == null) RestingPicture(null); }, DispatcherPriority.Background);
    }

    async void RestingPicture(Button forRow)
    {
        var owner = jumpOwner;
        if (owner == null || !options.UserPicture) { picture.ShowIcon(null); return; }
        var icon = await CachedIcon(owner, Pixels(48));
        if (jumpOwner == owner && pictureFor == forRow) picture.ShowIcon(icon);
    }

    // ---- warm-up (SAB-12) ----

    readonly Dictionary<Entry, List<StartMenuShell.JumpCategory>> jumpCache = [];
    bool warming;
    Task<List<Entry>> warmedPrograms;

    /// In the background once the lists are read (at the helper's start and after each opening's refresh), one Shell job
    /// at a time: the programs' and right column's icons at both sizes, the jump lists and their icons, and All Programs
    /// with every folder's icons, so the next opening shows everything at once.
    async void Warm()
    {
        if (warming) return;
        warming = true;
        try
        {
            var o = options;
            var lists = pinned.Concat(recent).ToList();
            foreach (var gone in jumpCache.Keys.Where(k => !lists.Contains(k)).ToList()) jumpCache.Remove(gone);
            foreach (var e in lists)
            {
                await CachedIcon(e, Pixels(o.ProgramIcon));
                if (o.UserPicture) await CachedIcon(e, Pixels(48));
                if (!withJumpList.Contains(e)) continue;
                var categories = await ShellWorker.Run(() => StartMenuShell.JumpList(e.Owner, e.Target, o.JumpListItems, o.TrackDocuments));
                jumpCache[e] = categories;
                foreach (var item in categories.SelectMany(c => c.Items)) await CachedIcon(item, Pixels(16));
            }
            foreach (var e in column.Where(e => !ReferenceEquals(e, StartMenuItems.Separator)))
            {
                await CachedIcon(e, Pixels(16));
                if (o.UserPicture) await CachedIcon(e, Pixels(48));
            }
            // All Programs' folders are read again only when All Programs itself was
            var all = Programs();
            if (all != warmedPrograms)
            {
                await WarmFolder(await all, Pixels(o.AllProgramsIcon), 0);
                warmedPrograms = all;
            }
            // SAB-23: the All Programs menu made ahead, with its icons already read (not while it is open)
            if (options.Flyout && allMenu?.IsVisible != true) { var list = await Programs(); if (allMenu?.IsVisible != true) AllProgramsMenu(list); }
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException) { }
        finally { warming = false; }
    }

    async Task WarmFolder(IReadOnlyList<Entry> list, int pixels, int depth)
    {
        foreach (var e in list)
        {
            await CachedIcon(e, pixels);
            if (e.Children != null && depth < 8) await WarmFolder(await ShellWorker.Run(e.Children), pixels, depth + 1);
        }
    }

    /// A submenu's or jump list's arrow: the theme's arrow glyph (Plain8's images), the small solid triangle StartAllBack
    /// draws for a theme without one (Windows 7), or Default's chevron.
    internal UIElement Arrow(SkinButton.Area area)
    {
        if (skin.Themed && skin.Part(StartMenuSkin.PlaceArrow) is { DpiImages.Length: > 0 } part)
            return new ThemePart(part) { Width = 12, Height = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var ink = area == SkinButton.Area.RightItem ? skin.RightText : skin.LeftText;
        if (skin.Themed)
            return new System.Windows.Shapes.Polygon { Points = [new Point(0, 0), new Point(4, 4), new Point(0, 8)], Fill = ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        return new TextBlock { Text = "\uE76C", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }

    /// A separator: the theme's separator part, or Default's faint grey line. The right column's are StartAllBack's
    /// (measured): a theme's two-pixel part 30 pixels in from each side, Default's line under the text, each taking
    /// only a few pixels between the rows.
    FrameworkElement Line(bool rightColumn = false)
    {
        // a theme's right column: StartAllBack draws its own etched line there, not a theme part (measured in the guest
        // over black, white and the glass, 22 pixels in from each side): a row of black at 14.5 %, and under it a row of
        // white at 10.5 % when the column's text is light (Windows 7, Plain8 dark), none under Plain8 light's dark text
        if (skin.Themed && rightColumn)
        {
            var line = new StackPanel { Margin = new Thickness(22, 3, 22, skin.RightTextLight ? -1 : 0), SnapsToDevicePixels = true };
            line.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x25, 0, 0, 0)) });
            if (skin.RightTextLight) line.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x1B, 0xFF, 0xFF, 0xFF)) });
            return line;
        }
        if (skin.Themed && skin.Part(StartMenuSkin.ProgramsSeparator) is { } part)
            return new ThemePart(part) { Height = 1, Margin = new Thickness(8, 5, 8, 5) };
        return new Border { Height = 1, Margin = rightColumn ? StartMenuSkin.DefaultPlacesLine : new Thickness(8, 5, 8, 5), Background = skin.Separator };
    }

    /// A group's heading in the search results (StartAllBack's larger "Programs", "Settings"), or a jump list's.
    TextBlock Header(string text, bool rightColumn = false) =>
        new() { Text = text, FontSize = rightColumn ? 12 : 15, FontWeight = FontWeights.Normal, Margin = new Thickness(rightColumn ? 8 : 0, 6, 8, 4), Foreground = rightColumn ? skin.RightText : skin.LeftText };

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> elevatable = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsPackagedApp(Entry e) => e.Target != null && e.Target.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase) && e.Target.Contains('!');

    /// SAB-32: a packaged app can be run as administrator when its Windows menu has the runas verb; asked once per app.
    internal static bool CanRunAsAdministrator(Entry e) => IsPackagedApp(e) && elevatable.GetOrAdd(e.Target, t => ShellMenu.HasVerb(t, "runas"));

    /// SAB-33: the Start menu's own menus in its colours, as StartAllBack's are: the panel's tint behind them (the accent
    /// shade when the accent shows on Start), its text colour, a softer colour for glyphs and shortcuts, and a hover
    /// and separator drawn from the text colour; the template is Pathweft's (App.xaml), only its brushes change.
    internal static void ThemeMenu(ContextMenu menu, StartMenuSkin skin)
    {
        ThemeResources(menu.Resources, skin, (skin.LeftText as SolidColorBrush)?.Color ?? (skin.Dark ? Colors.White : Colors.Black));
        menu.Foreground = menu.Resources["Palette.E8EEF6"] as Brush;
    }

    /// The same for the panels opened from the taskbar (QUICK-02).
    internal static void ThemeResources(ResourceDictionary r, StartMenuSkin skin, Color text)
    {
        static SolidColorBrush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        var tint = skin.Tint;
        Color Over(byte alpha) => Color.FromArgb(alpha, text.R, text.G, text.B);
        r["Palette.1C2029"] = Solid(tint);
        r["Palette.2EFFFFFF"] = Solid(Over(0x2E));
        r["Palette.1FFFFFFF"] = Solid(Over(0x26));
        r["Palette.E8EEF6"] = Solid(text);
        r["Palette.8A97AA"] = Solid(Over(0xC0));
        r["Palette.6E7A8C"] = Solid(Over(0x99));
        r["AccentSelect"] = Solid(Over(0x1F));
        r["AccentSelectText"] = Solid(text);
    }

    /// SAB-33: each command of the item menu with its picture, as Pathweft's file menu has them: the UAC shield for Run
    /// as administrator, glyphs for the rest. The shield is read once: an item menu is made for every row.
    static readonly Lazy<BitmapSource> shield = new(() => StartMenuShell.ShieldIcon(32));
    internal static MenuItem StartItem(string header, Action run)
    {
        object icon = header == "Run as administrator" && shield.Value is { } uac
            ? new Image { Source = uac, Width = 16, Height = 16 }
            : MenuIcons.GlyphIcon(header switch
            {
                "Open" => "\uE8E5",
                "Run as administrator" => "\uE7EF",
                "Open file location" => "\uE838",
                "Remove from this list" => "\uE738",
                _ => MenuIcons.Glyph(header) ?? MenuIcons.Generic,
            });
        var item = new MenuItem { Header = header, Icon = icon };
        AutomationProperties.SetName(item, header);
        if (run != null) item.Click += (_, _) => run();
        return item;
    }

    /// Windows 7's item menu, in the Start menu's colours (SAB-33): Open, Run as administrator, Open file location (in
    /// Pathweft), Pin to or Unpin from Start menu, Remove from this list for a recent program, and Properties.
    internal ContextMenu ItemMenu(Entry e)
    {
        if (e.Kind == EntryKind.Command) return null;
        var menu = new ContextMenu();
        ThemeMenu(menu, skin);
        menu.Closed += (_, _) => Rest();
        void Add(string header, Action run) => menu.Items.Add(StartItem(header, run));
        // the lists are read again at once, so the change shows while the menu is open
        void Change(Action change)
        {
            try { change(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Notice(ex.Message); }
            _ = Refresh();
        }
        Add("Open", () => Launch(e));
        bool file = e.Target != null && e.Target.Length > 2 && (e.Target[1] == ':' || e.Target.StartsWith(@"\\"));
        if (e.Kind == EntryKind.Program && file)
            Add("Run as administrator", () => { Dismiss(false); _ = ShellWorker.Run(() => StartMenuShell.Execute(e.Target, e.Arguments, e.WorkingDirectory, null, true, "runas")); });
        else if (IsPackagedApp(e))
        {
            // SAB-32: a packaged app (Terminal) runs elevated when its own Windows menu offers it; asked when the menu opens
            var admin = StartItem("Run as administrator", null);
            admin.Visibility = Visibility.Collapsed;
            admin.Click += (_, _) => { Dismiss(false); _ = ShellWorker.Run(() => StartMenuShell.Execute(e.Target, null, null, null, true, "runas")); };
            menu.Items.Add(admin);
            menu.Opened += (_, _) => admin.Visibility = CanRunAsAdministrator(e) ? Visibility.Visible : Visibility.Collapsed;
        }
        // a shortcut's file location is its program's, as the Windows menu has it
        if (file) Add("Open file location", () =>
        {
            Dismiss(false);
            string at = e.Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && StartMenuShell.ReadShortcut(e.Target)?.Path is { } program && File.Exists(program) ? program : e.Target;
            StartMenuShell.Route(at.TrimEnd('\\'));
        });
        if (e.Kind == EntryKind.Program && file)
        {
            menu.Items.Add(new Separator());
            if (pinned.Contains(e)) Add("Unpin from Start menu", () => Change(() => StartMenuItems.Unpin(e)));
            else if (!StartMenuItems.IsPinned(e)) Add("Pin to Start menu", () => Change(() => StartMenuItems.Pin(e)));
            if (recent.Contains(e)) Add("Remove from this list", () => Change(() => StartMenuItems.ForgetRecent(e)));
        }
        if (file)
        {
            menu.Items.Add(new Separator());
            Add("Properties", () => { Dismiss(false); StartMenuShell.Properties(e.Target); });
        }
        return menu;
    }
}
