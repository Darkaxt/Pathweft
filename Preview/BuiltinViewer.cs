// Selected QuickLook viewer dispatch/text detection adapted for .NET 8 WPF.
// Copyright (c) 2017-2026 QL-Win Contributors. GPL-3.0-or-later.
// Image/PDF/media/font/listing rendering reuses File Labs' MIT-licensed paths.
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace FileExplorer.Preview;

internal sealed class BuiltinViewer(PreviewModule module, MainWindow owner, Entry entry) : IViewer
{
    MpvViewer media;
    byte[] pdfBytes;
    // The parsed document is loaded once per pdfBytes and reused for every page.
    byte[] pdfLoaded;Task<PdfDocument> pdfDocument;
    int pageRevision;
    bool cleaned;
    internal Task Ready { get; private set; } = Task.CompletedTask;

    public bool CanHandle(string path)
    {
        if (module.Id != "text") return true;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[16 * 1024];
        int count = stream.Read(bytes, 0, bytes.Length);
        if (count >= 2 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF)) return true;
        // QuickLook TextViewer's bounded binary sniff, with BOM-aware UTF-16.
        for (int i = 1; i < count; i++) if (bytes[i - 1] == 0 && bytes[i] == 0) return false;
        return true;
    }
    public void Init() { }
    public void Prepare(string path, ContextObject context) => context.Title = entry.Name + " · " + module.Name;
    public async Task View(string path, ContextObject context)
    {
        UIElement content;
        switch (module.Id)
        {
            case "text": content = Text(await ReadText(path, 256 * 1024, context.Token)); break;
            case "markdown":
                string markdown = await ReadText(path, 1024 * 1024, context.Token);
                content = MarkdownContent.Render(await PreviewThread.Run(() => MarkdownContent.Parse(markdown), context.Token)); break;
            case "image": content = new OcrOverlay(owner, (System.Windows.Controls.Image)await Image(path, context.Token), context); break;
            case "pdf": await Pdf(path, context); return;
            case "executable": content = ExecutableDetails.View(await PreviewThread.Run(()=>ExecutableDetails.Read(path,context.Token),context.Token)); break;
            case "archive":
                if (entry.IsDir && PaneView.ArchiveOf(entry.Path) is { } location)
                {
                    content = ArchiveTree.View(await PreviewThread.Run(() => ArchiveTree.Read(location.Archive, location.Inner, context.Token), context.Token), context);
                    break;
                }
                if (!entry.IsDir)
                {
                    bool games = PreviewModules.All.First(m => m.Id == "game").Enabled;
                    var (root, listed, game) = await PreviewThread.Run(() =>
                    {
                        var entries = Archive.Read(path); // one listing for the tree and the game: a .tar.gz is unpacked whole for it
                        return (ArchiveTree.Read(entries, "", context.Token), entries, games ? Games.GameInArchive.Find(entries) : null);
                    }, context.Token);
                    content = ArchiveTree.View(root, context);
                    if (game != null) { await GameViewer.AboveTree(path, listed, game, content, context); return; }
                }
                else content = ArchiveTree.View(await PreviewThread.Run(() => ArchiveTree.ReadDirectory(path, context.Token, PaneView.ShowHidden), context.Token), context);
                break;
            case "font": await ReadBytes(path, 16L << 20, context.Token); content = Font(path); break; // read before the window's thread needs it (CORE-50)
            case "media": media=new MpvViewer(owner);Ready=media.View(path,context);await Ready;return;
            default: throw new NotSupportedException("Unknown built-in preview module.");
        }
        context.Token.ThrowIfCancellationRequested();
        context.ViewerContent = content;
    }
    public void Cleanup()
    {
        if (cleaned) return;
        cleaned = true; ++pageRevision;
        media?.Cleanup();media=null;
        pdfBytes = null;pdfLoaded=null;pdfDocument=null;
    }

    internal static TextBlock Message(string text)
    {
        var message=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new(20)};
        message.SetResourceReference(TextBlock.ForegroundProperty,"Palette.E8EEF6");return message;
    }
    internal static TextBox Text(string text)
    {
        var content=new TextBox{Text=text,IsReadOnly=true,FontFamily=new("Cascadia Mono, Consolas"),FontSize=12,BorderThickness=new(0),Padding=new(14),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
        content.SetResourceReference(Control.BackgroundProperty,"Palette.08FFFFFF");content.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");return content;
    }
    // PREVIEW-55: read on a preview thread; asynchronous file reads complete through the shared worker pool.
    internal static Task<string> ReadText(string path, int limit, CancellationToken token) => PreviewThread.Run(() =>
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
        var bytes = new byte[(int)Math.Min(file.Length, limit)];
        int read = 0;
        while (read < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            int count = file.Read(bytes, read, bytes.Length - read);
            if (count == 0) break;
            read += count;
        }
        using var reader = new StreamReader(new MemoryStream(bytes, 0, read), Encoding.UTF8, true);
        string text = reader.ReadToEnd();
        return file.Length > read ? text + $"\n\n… Preview truncated at {limit / 1024} KiB." : text;
    }, token);
    static Task<byte[]> ReadBytes(string path, long maximum, CancellationToken token) => PreviewThread.Run(() =>
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
        if (file.Length > maximum) throw new NotSupportedException($"This preview supports files up to {maximum / (1024 * 1024)} MiB.");
        using var memory = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = file.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            if (memory.Length + count > maximum) throw new NotSupportedException("The file grew beyond this preview's size limit.");
            memory.Write(buffer, 0, count);
        }
        return memory.ToArray();
    }, token);
    static async Task<UIElement> Image(string path, CancellationToken token)
    {
        byte[] bytes = await ReadBytes(path, 64L << 20, token);
        var bitmap = await PreviewThread.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            if ((long)frame.PixelWidth * frame.PixelHeight > 200_000_000) throw new NotSupportedException("Image exceeds the 200-megapixel preview limit.");
            stream.Position = 0;
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
            if (frame.PixelWidth >= frame.PixelHeight) image.DecodePixelWidth = Math.Min(2000, frame.PixelWidth);
            else image.DecodePixelHeight = Math.Min(2000, frame.PixelHeight);
            image.StreamSource = stream; image.EndInit(); image.Freeze();
            return image;
        }, token);
        return new Image { Source = bitmap, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new(16) };
    }
    static UIElement Font(string path)
    {
        var family = Fonts.GetFontFamilies(new Uri(path)).FirstOrDefault() ?? throw new FileFormatException("Not a readable font.");
        var sample = new StackPanel { Margin = new(24) };
        sample.Children.Add(Message(string.Join(", ", family.FamilyNames.Values)));
        foreach (int size in new[] { 48, 32, 20, 14 }) sample.Children.Add(new TextBlock { Text = "The quick brown fox jumps over the lazy dog 0123456789 ăâîșț", FontFamily = family, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) });
        return new ScrollViewer { Content = sample, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    async Task Pdf(string path, ContextObject context)
    {
        await PdfBytes(await ReadBytes(path,64L<<20,context.Token),context);
    }
    internal async Task PdfBytes(byte[] data,ContextObject context)
    {
        pdfBytes=data;
        context.Token.ThrowIfCancellationRequested();
        var root = new DockPanel();
        var controls = new WrapPanel { Margin = new(8) };
        var label = Message("Loading PDF…"); label.Margin = new(10, 5, 10, 5);
        var previous = PreviewControls.Icon(owner,"Previous page","\uE76B");
        var next = PreviewControls.Icon(owner,"Next page","\uE76C");
        var number=new TextBox{Width=48,MinHeight=30,Margin=new(4),VerticalContentAlignment=VerticalAlignment.Center};
        number.SetResourceReference(Control.BackgroundProperty,"Palette.08FFFFFF");number.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");
        System.Windows.Automation.AutomationProperties.SetName(number,"Page number");number.ToolTip="Enter a page number and press Enter";
        controls.Children.Add(previous); controls.Children.Add(label); controls.Children.Add(next);
        controls.Children.Add(number);
        DockPanel.SetDock(controls, Dock.Bottom); root.Children.Add(controls);
        var pageImage = new Image { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new(12) };
        root.Children.Add(new ScrollViewer { Content = pageImage, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        context.ViewerContent = root;
        uint current = 0, total = 0;
        async Task Render(uint index)
        {
            int revision = ++pageRevision;
            var bytes = pdfBytes;
            if (bytes == null || !context.IsCurrent) return;
            previous.IsEnabled = next.IsEnabled = false;
            try
            {
                if (pdfDocument == null || !ReferenceEquals(pdfLoaded, bytes)) { pdfLoaded = bytes; pdfDocument = PdfDocument.LoadFromStreamAsync(new MemoryStream(bytes).AsRandomAccessStream()).AsTask(); }
                var document = await pdfDocument.WaitAsync(context.Token);
                context.Token.ThrowIfCancellationRequested();
                using var page = document.GetPage(index);
                using var stream = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = 1400 }).AsTask(context.Token);
                context.Token.ThrowIfCancellationRequested();
                using var rendered = stream.AsStreamForRead();
                var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = rendered; bitmap.EndInit(); bitmap.Freeze();
                if (!context.IsCurrent || revision != pageRevision) return;
                pageImage.Source = bitmap; current = index; total = document.PageCount;
                label.Text = $"Page {index + 1} of {total}";
                number.Text=(index+1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                previous.IsEnabled = index > 0; next.IsEnabled = index + 1 < total;
            }
            catch (OperationCanceledException) when (context.Token.IsCancellationRequested) { }
            catch (Exception ex) { if (context.IsCurrent && revision == pageRevision) label.Text = "PDF unavailable: " + ex.Message; }
        }
        void Go(uint index){Ready=Render(index);context.Track(Ready);}
        previous.Click += (_, _) => Go(current - 1);
        next.Click += (_, _) => Go(current + 1);
        number.PreviewKeyDown+=(_,args)=>
        {
            if(args.Key!=System.Windows.Input.Key.Enter)return;args.Handled=true;
            if(uint.TryParse(number.Text,out uint page)&&page>0&&page<=total)Go(page-1);
            else label.Text=$"Enter a page from 1 to {total}";
        };
        Ready=Render(0);await Ready;
        if (context.IsCurrent && total == 0) throw new InvalidDataException(label.Text);
    }

    internal bool HandleKey(System.Windows.Input.Key key)=>media?.HandleKey(key)==true;
#if DEBUG
    internal MpvViewer MediaForVerification=>media;
#endif
}
