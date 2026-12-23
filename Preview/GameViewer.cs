// GAME-01, GAME-06 (docs/GAMES.md): a game file as a card: its picture, title and console, then what else it says of itself.
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileExplorer.Games;

namespace FileExplorer.Preview;

internal sealed class GameViewer(Entry entry) : IViewer
{
    GameInfo game;
    /// By content: a Markdown file named .md or a disc image of Windows goes on to the next viewer.
    public bool CanHandle(string path) => (game = GameFiles.Read(path, CancellationToken.None)) != null;
    public void Init() { }
    public void Prepare(string path, ContextObject context) => context.Title = entry.Name + " · Game";
    public async Task View(string path, ContextObject context)
    {
        long size = await PreviewThread.Run(() => new FileInfo(path).Length, context.Token);
        var picture = await PreviewThread.Run(() => GamePictures.Bitmap(game.Banner ?? game.Icon), context.Token);
        context.Token.ThrowIfCancellationRequested();
        context.ViewerContent = new ScrollViewer { Content = Card(game, picture, size), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
    public void Cleanup() { }

    /// brief: above an archive's tree, with a smaller picture.
    internal static StackPanel Card(GameInfo game, BitmapSource picture, long size, bool brief = false)
    {
        var card = new StackPanel();
        if (picture != null)
        {
            var image = new Image { Source = GamePictures.Fit(picture, (picture.PixelWidth > picture.PixelHeight ? 288 : 144) / (brief ? 3 : 1)), Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxHeight = 200, Margin = new(16, 16, 16, 0) };
            AutomationProperties.SetName(image, "Picture of the game");
            card.Children.Add(image);
        }
        if (!string.IsNullOrWhiteSpace(game.Title))
        {
            var title = new TextBlock { Text = game.Title, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new(16, 14, 16, 0) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
            card.Children.Add(title);
        }
        var chips = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new(16, 10, 16, 0) };
        var console = PerformanceDetailBar.Chip(game.Console, "Accent");
        console.Margin = new(3, 0, 3, 0);
        chips.Children.Add(console);
        if (game.Encrypted)
        {
            var locked = PerformanceDetailBar.Chip("Encrypted", "Muted");
            locked.Margin = new(3, 0, 3, 0);
            locked.ToolTip = "The rest of this file can only be read with the console's keys.";
            chips.Children.Add(locked);
        }
        card.Children.Add(chips);
        var rows = game.Rows.Where(r => !string.IsNullOrWhiteSpace(r.Value)).ToList();
        if (size > 0) rows.Add(("Size", MainWindow.Fmt(size)));
        var report = (ScrollViewer)ExecutableDetails.View(rows);
        var grid = (UIElement)report.Content; report.Content = null; // one scroll bar for the card, not one for its rows
        card.Children.Add(grid);
        return card;
    }

    /// The one game an archive holds, above the archive's own tree. False: the tree alone is the answer. The tree shows at once.
    internal static async Task<bool> AboveTree(string archive, UIElement tree, ContextObject context)
    {
        Archive.Raw entry = null; GameInfo game = null; BitmapSource picture = null;
        try
        {
            entry = await PreviewThread.Run(() => GameInArchive.Find(archive), context.Token);
            if (entry == null) return false;
            var place = new ScrollViewer { Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var panel = new DockPanel();
            panel.SizeChanged += (_, _) => place.MaxHeight = panel.ActualHeight * 0.6; // the tree keeps its room in a small preview
            DockPanel.SetDock(place, Dock.Top);
            panel.Children.Add(place); panel.Children.Add(tree);
            context.ViewerContent = panel;
            (game, picture) = await PreviewThread.Run(() =>
            {
                var found = GameInArchive.Read(archive, entry, context.Token);
                return (found, GamePictures.Bitmap(found?.Banner ?? found?.Icon));
            }, context.Token);
            if (game != null && context.IsCurrent) place.Content = Card(game, picture, entry.Size, brief: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return entry != null; } // the tree is still the answer
    }
}
