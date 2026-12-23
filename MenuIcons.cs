using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace FileExplorer;

/// MENU-12 (owner, 2026-11-29: "when possible fix all these missing icons and review anything else missing. Also
/// consider applying a filter/mask on any 3rd party icon like Transfer \"Send with tailscale\""): every command in
/// Pathweft's menus has an icon, from one table of Pathweft's glyphs; a picture another program supplies is drawn in
/// the color of those glyphs (a tile, whose shape is a plain square, in grey instead); a ticked row shows its tick
/// in the icon's place (App.xaml's menu template).
internal static class MenuIcons
{
    internal static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    /// For a command a program offers without a picture.
    internal const string Generic = "\uE945";

    /// Checksums and hash columns.
    internal const string Hash = "\uE8D7";

    static readonly Dictionary<string, string> Named = new(StringComparer.Ordinal)
    {
        ["Open with"] = "\uE7AC",
        ["Open with…"] = "\uE7AC",
        ["Open in new tab"] = "\uEC6C",
        ["Open in other pane"] = "\uE89F",
        ["Show in other pane"] = "\uE89F",
        ["Show"] = "\uE8E5",
        ["Show the archive"] = "\uE838",
        ["Run with PowerShell"] = "\uE768",
        ["Run as administrator"] = "\uE7EF",
        ["Edit"] = "\uE70F",
        ["Select all"] = "\uE8B3",
        ["Cut"] = "\uE8C6",
        ["Copy"] = "\uE8C8",
        ["Paste"] = "\uE77F",
        ["Edit…"] = "\uE70F",
        ["Edit with Notepad++"] = "\uE70F",
        ["Compare in editor"] = "\uE89A",
        ["Copy to other pane"] = "\uE8C8",
        ["Move to other pane"] = "\uE8DE",
        ["Copy path"] = "\uE71B",
        ["Copy address"] = "\uE71B",
        ["Copy name"] = "\uE8AC",
        ["Copy version"] = "\uE946",
        ["Copy type"] = "\uE8A5",
        ["Copy size"] = "\uE9F5",
        ["Copy…"] = "\uE8C8",
        ["Select by pattern…"] = "\uE762",
        ["Invert selection"] = "\uE762",
        ["Refresh"] = "\uE72C",
        ["Properties"] = "\uE946",
        ["Mount"] = "\uE8CE",
        ["Enter archive password…"] = "\uE72E",
        ["Forget archive password"] = "\uE785",
        ["Archive working copies…"] = "\uE8B7",
        ["Rename…"] = "\uE8AC",
        ["Remove"] = "\uE738",
        ["Remove collection"] = "\uE738",
        ["Forget missing items"] = "\uE894",
        ["Forget host key"] = "\uE894",
        ["New collection…"] = "\uE710",
        ["Delete permanently…"] = "\uE74D",
        ["View"] = "\uE890",
        ["Duplicate"] = "\uE8C8",
        ["Close tab"] = "\uE711",
        ["Close other tabs"] = "\uE711",
        ["Recently closed tabs"] = "\uE7A7",
        ["Pin / unpin process"] = "\uE718",
        ["Inspect app history"] = "\uE81C",
        ["Saved history retention"] = "\uE81C",
        ["Trim idle tail"] = "\uE8C6",
        ["New file…"] = "\uE8A5",
        ["Save for this folder"] = "\uE74E",
        ["Save for this folder and its subfolders"] = "\uE792",
    };

    /// Headers that start alike (Undo rename, Copy CRC-32, Pin to Quick Access…), first match wins.
    static readonly (string Prefix, string Glyph)[] Prefixed =
    [
        ("Find duplicates", "\uE8C8"),
        ("Open at line ", "\uE70F"),
        ("Undo ", "\uE7A7"),
        ("View  ·", "\uE890"),
        ("Sort by  ·", "\uE8CB"),
        ("Unpin ", "\uE77A"),
        ("Pin ", "\uE718"),
        ("Copy date ", "\uE787"),
        ("Copy CRC", "\uE8D7"),
        ("Copy MD5", "\uE8D7"),
        ("Copy SHA", "\uE8D7"),
        ("Copy ", "\uE8C8"),
        ("Reset", "\uE777"),
    ];

    /// The glyph for one of Pathweft's commands, or null when its table has none.
    internal static string Glyph(string header)
    {
        if (string.IsNullOrEmpty(header)) return null;
        if (Named.TryGetValue(header, out var glyph)) return glyph;
        foreach (var (start, prefixed) in Prefixed)
            if (header.StartsWith(start, StringComparison.Ordinal)) return prefixed;
        return null;
    }

    /// Every glyph the table hands out, for the check that the icon font has each.
    internal static IEnumerable<string> AllGlyphs() => Named.Values.Concat(Prefixed.Select(p => p.Glyph)).Append(Generic).Distinct();

    internal static TextBlock GlyphIcon(string glyph) => new() { Text = glyph, FontFamily = GlyphFont, FontSize = 13 };

    /// A program's picture in the color of Pathweft's glyphs: its shape as a mask over the glyph brush, so it follows
    /// light, dark and disabled as the glyphs do. A picture that fills its square (a tile) would be a plain square
    /// that way, so it is shown in grey instead.
    internal static FrameworkElement Themed(ImageSource source)
    {
        if (source is not BitmapSource bitmap || bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0)
            return new Image { Source = source, Width = 14, Height = 14 };
        var pixels = bitmap.Format == PixelFormats.Bgra32 ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        int width = pixels.PixelWidth, height = pixels.PixelHeight, stride = width * 4;
        var data = new byte[stride * height];
        pixels.CopyPixels(data, stride, 0);
        int solid = 0;
        for (int i = 3; i < data.Length; i += 4) if (data[i] > 200) solid++;
        if (solid > width * height * 0.8)
        {
            for (int i = 0; i < data.Length; i += 4)
            {
                byte grey = (byte)((data[i] * 114 + data[i + 1] * 587 + data[i + 2] * 299) / 1000);
                data[i] = data[i + 1] = data[i + 2] = grey;
            }
            var greyed = BitmapSource.Create(width, height, pixels.DpiX, pixels.DpiY, PixelFormats.Bgra32, null, data, stride);
            greyed.Freeze();
            return new Image { Source = greyed, Width = 14, Height = 14, Opacity = 0.85, Tag = "menu-icon:grey" };
        }
        var mask = new ImageBrush(bitmap) { Stretch = Stretch.Uniform };
        mask.Freeze();
        var shape = new Rectangle { Width = 14, Height = 14, OpacityMask = mask, Tag = "menu-icon:mask" };
        shape.SetResourceReference(Shape.FillProperty, "Palette.8A97AA"); // the brush the menu template gives its glyphs
        return shape;
    }

    /// Fills the icon of every command in `menu` and its submenus that has none. Rows of a choice (a list where a row
    /// ticks on and off) keep the tick in the icon's place instead.
    internal static void Complete(ItemsControl menu)
    {
        bool choice = Choice(menu);
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (!choice && Missing(item.Icon) && Glyph(item.Header as string) is { } glyph) item.Icon = GlyphIcon(glyph);
            Complete(item);
        }
    }

    /// A list of options rather than commands: one of its rows can be ticked.
    internal static bool Choice(ItemsControl menu) => menu.Items.OfType<MenuItem>().Any(item => item.IsCheckable || item.IsChecked);

    /// What MENU-12 requires an icon on: every command and submenu except the rows of a choice and a disabled note
    /// that runs nothing (Recent folders, No templates).
    internal static IEnumerable<MenuItem> NeedingIcons(ItemsControl menu)
    {
        bool choice = Choice(menu);
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (!choice && (item.IsEnabled || item.Items.Count > 0 || Glyph(item.Header as string) != null)) yield return item;
            foreach (var child in NeedingIcons(item)) yield return child;
        }
    }

    internal static bool Missing(object icon) => icon == null || icon is TextBlock { Text: null or "" };

    /// Every context menu Pathweft opens, and each submenu as it opens (some fill then), is completed; the Start
    /// menu's are left as StartAllBack's (Windows' own, without icons).
    internal static void Register()
    {
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is ContextMenu menu && !InStartMenu(menu)) Complete(menu);
        }));
        EventManager.RegisterClassHandler(typeof(MenuItem), MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((sender, e) =>
        {
            if (sender == e.OriginalSource && sender is MenuItem item && !InStartMenu(Root(item))) Complete(item);
        }));
    }

    static ContextMenu Root(MenuItem item)
    {
        DependencyObject node = item;
        while (node is MenuItem) node = LogicalTreeHelper.GetParent(node) ?? ItemsControl.ItemsControlFromItemContainer(node);
        return node as ContextMenu;
    }

    static bool InStartMenu(ContextMenu menu) =>
        menu?.PlacementTarget is DependencyObject target && Window.GetWindow(target) is StartMenu.StartMenuWindow or StartMenu.StartMenuCascade;
}
