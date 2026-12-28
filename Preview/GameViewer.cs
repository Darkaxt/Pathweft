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
    BitmapSource picture;
    /// By content: a Markdown file named .md or a disc image of Windows goes on to the next viewer.
    public bool CanHandle(string path)
    {
        // GAME-12: kept for the lists only when this is the file itself, not a copy out of an archive, a server or the administrator's session
        KeptPictures.Question question = null;
        if (path == entry.Path && GameFiles.MayHavePicture(path) && GameSource.Known(entry) is { } now && GameSource.Of(path, now.Attributes) is var origin && origin.Keeps())
            question = KeptPictures.Ask(path, now.Modified, now.Size, origin);
        var tracks = SheetTracks.Chosen();
        game = GameFiles.Read(path, CancellationToken.None, tracks: tracks);
        var pictures = GamePictures.Decoded(game);
        picture = GamePictures.Wide(pictures);
        if (question != null && !tracks.Refused && KeptPictures.Get(question) == null && KeptPictures.Keep(question, GamePictures.Images(pictures, tracks)) && picture != null)
            KeptPictures.Tell(path);
        return game != null;
    }
    public void Init() { }
    public void Prepare(string path, ContextObject context) => context.Title = entry.Name + " · Game";
    public async Task View(string path, ContextObject context)
    {
        long size = await PreviewThread.Run(() => new FileInfo(path).Length, context.Token);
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

#if DEBUG
    /// A card above a tree was read and is not shown yet.
    internal static Action CardReadForVerification;
#endif
    /// The one game an archive holds, above the archive's own tree. The tree shows at once; the card comes when the game's start is unpacked.
    internal static async Task AboveTree(string archive, IReadOnlyList<Archive.Raw> entries, Archive.Raw entry, UIElement tree, ContextObject context)
    {
        var place = new ScrollViewer { Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var panel = new DockPanel();
        panel.SizeChanged += (_, _) => place.MaxHeight = panel.ActualHeight * 0.6; // the tree keeps its room in a small preview
        DockPanel.SetDock(place, Dock.Top);
        panel.Children.Add(place); panel.Children.Add(tree);
        context.Token.ThrowIfCancellationRequested();
        context.ViewerContent = panel;
        // GAME-09: another key file lets the card of a Switch game say something else
        int latest = 0;
        if (GameFiles.IsSwitch(entry.Path))
        {
            // what the keys before showed goes at once, also when the archive cannot be read again
            void Again() => place.Dispatcher.BeginInvoke(() => { if (!context.IsCurrent) return; place.Content = null; context.Track(Show()); });
            SwitchKeyFile.Changed += Again;
            context.Token.Register(() => SwitchKeyFile.Changed -= Again);
        }
        await Show();

        async Task Show()
        {
            int mine = ++latest; // on the window's thread, as the end of this is: a slower one before it shows nothing any more
            try
            {
                var (game, picture, size) = await PreviewThread.Run(() =>
                {
                    var read = entry;
                    var found = GameInArchive.Read(archive, entries, ref read, context.Token);
                    var shown = GamePictures.Wide(GamePictures.Decoded(found));
#if DEBUG
                    CardReadForVerification?.Invoke();
#endif
                    return (found, shown, read.Size);
                }, context.Token);
                if (game != null && mine == latest && context.IsCurrent) place.Content = Card(game, picture, size, brief: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the tree is still the answer
        }
    }
}
