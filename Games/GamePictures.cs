// GAME-01, GAME-08 (docs/GAMES.md): a game's own picture as Windows shows it, in the preview, the lists and the tiles.
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FileExplorer.Preview;

namespace FileExplorer.Games;

internal static class GamePictures
{
    /// Frozen, or null when the picture's bytes are no picture. Width 0: a PNG file as it is (PSP, PS3, Vita, Switch).
    internal static BitmapSource Bitmap(GamePicture picture)
    {
        if (picture == null) return null;
        try
        {
            if (picture.Width == 0) return picture.Bgra is { Length: > 0 } png ? DesignThumbnailViewer.Decode(png, CancellationToken.None) : null;
            if (picture.Width is < 0 or > 4096 || picture.Height is <= 0 or > 4096 || picture.Bgra?.Length != picture.Width * picture.Height * 4) return null;
            var bitmap = BitmapSource.Create(picture.Width, picture.Height, 96, 96, PixelFormats.Bgra32, null, picture.Bgra, picture.Width * 4);
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException) { return null; }
    }

    /// As large as fits in the box in whole steps, so that a 48 pixel icon keeps its sharp pixels; a larger one is made smaller smoothly.
    internal static BitmapSource Fit(BitmapSource source, int box)
    {
        if (source == null) return null;
        int largest = Math.Max(source.PixelWidth, source.PixelHeight), times = box / largest;
        if (times == 1) return source;
        if (times == 0)
        {
            double scale = (double)box / largest;
            var smaller = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            var copy = new WriteableBitmap(smaller); copy.Freeze();
            return copy;
        }
        var from = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = from.PixelWidth, h = from.PixelHeight;
        var pixels = new int[w * h]; from.CopyPixels(pixels, w * 4, 0);
        var large = new int[w * times * h * times];
        for (int y = 0; y < h * times; y++)
            for (int x = 0; x < w * times; x++) large[y * w * times + x] = pixels[y / times * w + x / times];
        var result = BitmapSource.Create(w * times, h * times, 96, 96, PixelFormats.Bgra32, null, large, w * times * 4);
        result.Freeze();
        return result;
    }

    // One answer per file version, "none" included: a folder shown again is not read again.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BitmapSource> known = new(StringComparer.OrdinalIgnoreCase);
    const int MostKnown = 6000;
#if DEBUG
    internal static int ReadsForVerification;
    internal static void ForgetForVerification() { known.Clear(); ReadsForVerification = 0; }
#endif

    /// For a row (32) or a tile (128, 256); null: the file shows its type's icon. Runs on the lists' own threads.
    internal static BitmapSource For(Entry entry, int size, CancellationToken cancel)
    {
        if (entry.IsDir || entry.IsUp || !GameFiles.MayHavePicture(entry.Name) || entry.Size == 0) return null;
        string key = $"{entry.Path}|{entry.Modified.Ticks}|{entry.Size}|{size}";
        if (known.TryGetValue(key, out var picture)) return picture;
        if (!System.IO.Path.IsPathFullyQualified(entry.Path) || PaneView.ArchiveOf(System.IO.Path.GetDirectoryName(entry.Path)) != null) return null; // inside an archive; a disc image itself is one too
        if (CloudVolumes.OnlineOnly(entry.Path, entry.Attributes)) return null; // CORE-51: nothing is downloaded for a list
        try
        {
#if DEBUG
            Interlocked.Increment(ref ReadsForVerification);
#endif
            var game = GameFiles.Read(entry.Path, cancel);
            picture = Fit(Bitmap(size > 32 ? game?.Banner ?? game?.Icon : game?.Icon), size > 32 ? size : 48);
        }
        // In use, gone, or the folder was left meanwhile: asked again next time. The lists' threads are bare: whatever leaves here would end Pathweft.
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        if (picture != null) own.AddOrUpdate(picture, known);
        if (known.Count >= MostKnown) known.Clear();
        return known[key] = picture;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageSource, object> own = [];
    /// A picture out of a game file, not the icon of a type.
    internal static bool Own(ImageSource image) => image != null && own.TryGetValue(image, out _);
}
