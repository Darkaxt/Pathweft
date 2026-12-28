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

    /// GAME-11, "Fallback": the one choice of picture for lists, tiles, the preview and the card above a tree, made after decoding.
    /// What is damaged or too large is left out, so that the other picture takes its place.
    internal static (BitmapSource Icon, BitmapSource Banner) Decoded(GameInfo game) =>
        game == null ? default : (Within(game.Icon, 512, 512, 1 << 20), Within(game.Banner, 1920, 1088, 9 << 20));
    internal static BitmapSource Wide((BitmapSource Icon, BitmapSource Banner) pictures) => pictures.Banner ?? pictures.Icon;
    /// For a reader that has a second picture for the same place: whether the first one will be shown. Its frame alone does not tell.
    internal static bool Shows(GamePicture icon, GamePicture banner) => Within(icon, 512, 512, 1 << 20) != null || Within(banner, 1920, 1088, 9 << 20) != null;
    static BitmapSource Within(GamePicture picture, int width, int height, int bytes)
    {
        if (picture?.Bgra == null || picture.Bgra.Length > bytes) return null;
        var (w, h) = picture.Width == 0 ? Measured(picture.Bgra) : (picture.Width, picture.Height);
        return w > 0 && w <= width && h > 0 && h <= height && !Broken(picture) ? Bitmap(picture) : null;
    }
    /// A PNG that ends early or has wrong bytes: Windows shows what it can of it, the rest empty.
    static bool Broken(GamePicture picture)
    {
        ReadOnlySpan<byte> file = picture.Bgra;
        if (picture.Width != 0 || file.Length < 8 || file[0] != 0x89 || !file[1..8].SequenceEqual("PNG\r\n\u001a\n"u8)) return false;
        for (int at = 8; file.Length - at >= 12;)
        {
            uint length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file[at..]);
            if (length > file.Length - at - 12) return true;
            var part = file.Slice(at + 4, 4 + (int)length);
            // parts whose name begins with a small letter are extras
            if (part[0] < 'a' && System.IO.Hashing.Crc32.HashToUInt32(part) != System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file[(at + 8 + (int)length)..])) return true;
            if (part.StartsWith("IEND"u8)) return false;
            at += 12 + (int)length;
        }
        return true;
    }
    /// A PNG's or JPEG's size without its pixels.
    static (int, int) Measured(byte[] file)
    {
        try
        {
            using var stream = new MemoryStream(file, false);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            return (frame.PixelWidth, frame.PixelHeight);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException) { return default; }
    }

    // One answer per file version, "none" included: a folder shown again is not read again. The pictures are kept as small as
    // the file has them and enlarged where they are shown: 3,000 tiles of 256 pixels would hold 790 MB.
    internal static GameImages Images((BitmapSource Icon, BitmapSource Banner) pictures, SheetTracks tracks) => new(Small(pictures.Icon), Small(pictures.Banner)) { Tracks = [.. tracks.Asked] };
#if DEBUG
    internal static int ReadsForVerification;
    internal static void ForgetForVerification() { KeptPictures.Clear(quiet: true); ReadsForVerification = 0; }
#endif

    /// For a row (32) or a tile (128, 256); null: the file shows its type's icon. Runs on the lists' own threads.
    internal static BitmapSource For(Entry entry, int size, CancellationToken cancel)
    {
        if (entry.IsDir || entry.IsUp || entry.Size == 0) return null;
        try
        {
            if (!GameFiles.MayHavePicture(entry.Path) || GameSource.Known(entry) is not { } now) return null;
            var origin = GameSource.Of(entry.Path, now.Attributes);
            if (!origin.ListsRead() && !origin.Keeps()) return null;
            var question = KeptPictures.Ask(entry.Path, now.Modified, now.Size, origin);
            var game = KeptPictures.Get(question);
            if (game == null)
            {
                if (!origin.ListsRead()) return null; // CORE-51: nothing is downloaded for a list
#if DEBUG
                Interlocked.Increment(ref ReadsForVerification);
#endif
                var tracks = SheetTracks.Listed();
                game = Images(Decoded(GameFiles.Read(entry.Path, cancel, forPicture: true, tracks)), tracks);
                if (!tracks.Refused && !KeptPictures.Keep(question, game)) return null; // cleared meanwhile: asked again
            }
            var picture = size > 32 ? Fit(game.Banner ?? game.Icon, size) : game.Row;
            if (picture != null) own.AddOrUpdate(picture, new(question, entry.Modified, entry.Size, game.Tracks));
            return picture;
        }
        // In use, gone, or the folder was left meanwhile: asked again next time. The lists' threads are bare: whatever leaves here would end Pathweft.
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }
    /// No tile shows more than 256 pixels.
    static BitmapSource Small(BitmapSource picture) => picture != null && Math.Max(picture.PixelWidth, picture.PixelHeight) > 256 ? Fit(picture, 256) : picture;

    /// What a picture was given out for: the file as its row had it then, and the tracks of a sheet.
    sealed record Given(KeptPictures.Question Question, DateTime Modified, long Size, IReadOnlyList<TrackStamp> Tracks);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageSource, Given> own = [];
    /// A picture out of a game file, not the icon of a type.
    internal static bool Own(ImageSource image) => image != null && own.TryGetValue(image, out _);
    /// Cleared since it was given out: its row shows the type's icon again, unless the file is read anew.
    internal static bool Forgotten(ImageSource image) => image != null && own.TryGetValue(image, out var given) && KeptPictures.Number(given.Question.Switch) != given.Question.Number;
    /// Still this row's: neither cleared, nor was the file or a track of the sheet rewritten. Asks the folder for the tracks: not on the window's thread.
    internal static bool Current(ImageSource image, Entry entry) => image != null && own.TryGetValue(image, out var given) && !Forgotten(image)
        && given.Modified == entry.Modified && given.Size == entry.Size && TrackStamp.AllHold(given.Tracks, entry.Path);
    /// A .raw is a photo as well: by the names in its folder it is a disc's track. Opens nothing.
    static bool BesideSheet(string path) => !RemoteAddress.IsRemote(path) && Path.GetDirectoryName(path) is { } folder && Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.gdi").Any();
    /// A game no list may open: Windows is not asked to make a thumbnail of it either, as the programs it has for that open the file.
    internal static bool LeaveClosed(Entry entry)
    {
        if (entry.IsDir || entry.IsUp) return false;
        try
        {
            if (!GameFiles.SurelyGame(entry.Path) && !(GameFiles.TrackType(entry.Path) && BesideSheet(entry.Path))) return false;
            // one that does not answer is closed too: nobody says that it is here
            return GameSource.Of(entry.Path, GameSource.Known(entry)?.Attributes ?? 0) is GameOrigin.Online or GameOrigin.Vault;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return true; }
    }
}

/// What a game file shows of itself; both null: nothing.
internal sealed record GameImages(BitmapSource Icon, BitmapSource Banner)
{
    /// Of a sheet: the files beside it that were asked for. The answer holds as long as they are the same.
    internal IReadOnlyList<TrackStamp> Tracks { get; init; } = [];
    static long Of(BitmapSource b) => b == null ? 0 : (long)b.PixelWidth * b.PixelHeight * 4;
    /// For a list's row: the same object each time, so that a row shown again is not set again.
    /// A GameCube disc has only a banner.
    internal BitmapSource Row { get; } = GamePictures.Fit(Icon ?? Banner, 48);
    /// With the key and the objects around it, so that files without a picture count too.
    internal long Bytes => 1024 + Of(Icon) + Of(Banner) + (ReferenceEquals(Row, Icon) ? 0 : Of(Row)) + Tracks.Count * 128;
}

/// Bounded by bytes, as Thumbnails is: over the budget the least recently used go until a quarter of it is free.
internal sealed class PictureCache(long most)
{
    readonly Dictionary<string, (GameImages Images, long Used)> known = new(StringComparer.OrdinalIgnoreCase);
    long clock;
    internal long Bytes { get; private set; }
    internal GameImages Get(string key)
    {
        lock (known)
        {
            if (!known.TryGetValue(key, out var hit)) return null;
            known[key] = (hit.Images, ++clock);
            return hit.Images;
        }
    }
    internal void Add(string key, GameImages images)
    {
        lock (known)
        {
            if (known.TryGetValue(key, out var before)) Bytes -= before.Images.Bytes;
            known[key] = (images, ++clock);
            Bytes += images.Bytes;
            if (Bytes <= most) return;
            foreach (var old in known.OrderBy(k => k.Value.Used).ToList())
            {
                if (Bytes <= most / 4 * 3) return;
                known.Remove(old.Key); Bytes -= old.Value.Images.Bytes;
            }
        }
    }
    internal void Remove(Func<string, bool> which)
    {
        lock (known)
            foreach (string key in known.Keys.Where(which).ToList()) { Bytes -= known[key].Images.Bytes; known.Remove(key); }
    }
}
