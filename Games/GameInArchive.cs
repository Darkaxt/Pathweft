// GAME-06 (docs/GAMES.md): the one game an archive holds. Only the start of the file is unpacked, and for DS its banner, and nothing when that start
// is far inside a solid archive or behind a password.
using System.IO;

namespace FileExplorer.Games;

internal static partial class GameInArchive
{
    /// What may have to be unpacked before the game's first byte comes out.
    internal const long MostBefore = 64L << 20;

    /// Null when the archive holds no game, several, or one behind a password.
    internal static Archive.Raw Find(IReadOnlyList<Archive.Raw> entries)
    {
        bool dreamcast = entries.Any(e => !e.IsDir && e.Path.EndsWith(".gdi", StringComparison.OrdinalIgnoreCase));
        var files = entries.Where(e => !e.IsDir && (GameFiles.IsGameName(e.Path) || dreamcast && Raw(e.Path))).ToList();
        if (files.Count == 0) return null;
        // a disc in several tracks: the sheet names them; without unpacking it, the first data track is the first file of a CD and the largest of a GD-ROM
        var sheets = files.Where(e => Path.GetExtension(e.Path).ToLowerInvariant() is ".cue" or ".gdi").ToList();
        if (sheets.Count > 1) return null;
        // a README.md or a firmware.bin beside it, or alone: dumps are made of whole blocks, and nothing is unpacked to learn that
        if (sheets.Count == 0) files.RemoveAll(e => !WholeBlocks(e));
        // beside a game: its patches and files of types other programs use too
        if (files.Any(e => !Patch(e.Path) && !GameFiles.SharedType(e.Path))) files.RemoveAll(e => Patch(e.Path) || GameFiles.SharedType(e.Path) && !Track(e.Path));
        else if (files.Any(e => !Patch(e.Path))) files.RemoveAll(e => Patch(e.Path));
        Archive.Raw game;
        if (sheets.Count == 1)
        {
            var tracks = files.Where(e => e != sheets[0] && Track(e.Path)).ToList();
            // a GD-ROM's game starts in its third track, also when that is named .raw as the music is; with other names the largest that is no .raw,
            // until Read asks the sheet
            game = dreamcast ? tracks.FirstOrDefault(e => Third().IsMatch(Path.GetFileName(e.Path))) ?? tracks.Where(e => !Raw(e.Path)).MaxBy(e => e.Size) ?? tracks.MaxBy(e => e.Size)
                : tracks.MinBy(e => e.Path, ExplorerOrder.Instance);
        }
        else game = files.Count == 1 ? files[0] : null;
        return game == null || game.Encrypted || game.Size <= 0 ? null : game;
    }

    /// Not worth a title when the archive is solid: all of that would be unpacked first.
    /// spent: what was unpacked for the game already.
    internal static bool FarInside(IReadOnlyList<Archive.Raw> entries, Archive.Raw game, long spent = 0) => Before(entries, game) + spent > MostBefore;
    static long Before(IReadOnlyList<Archive.Raw> entries, Archive.Raw game) => entries.Where(e => !e.IsDir && e.Index < game.Index).Sum(e => e.Size);

    static bool WholeBlocks(Archive.Raw entry) => Path.GetExtension(entry.Path).ToLowerInvariant() is not (".md" or ".bin" or ".iso" or ".img") || entry.Size % 512 == 0 || entry.Size % 2352 == 0;
    static bool Patch(string path) => Path.GetExtension(path).ToLowerInvariant() is ".ips" or ".bps" or ".ups" or ".xdelta" or ".vcdiff" or ".ppf";
    static Archive.Raw Gdi(IReadOnlyList<Archive.Raw> entries) => entries.FirstOrDefault(e => !e.IsDir && e.Path.EndsWith(".gdi", StringComparison.OrdinalIgnoreCase));
    /// The same name for all but its number, and the numbers count from 1 on: then the third is the one named so. Any other names leave it to the sheet.
    static bool NumberedTracks(IReadOnlyList<Archive.Raw> entries)
    {
        var names = entries.Where(e => !e.IsDir && Track(e.Path) && !e.Path.EndsWith(".cue", StringComparison.OrdinalIgnoreCase))
            .Select(e => LastNumber().Match(Path.GetFileNameWithoutExtension(e.Path)))
            .Select(m => (Stem: m.Groups[1].Value + "?" + m.Groups[3].Value, Number: int.TryParse(m.Groups[2].Value, out int n) ? n : -1)).ToList();
        return names.Count >= 3 && names.Select(n => n.Stem).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
            && names.Select(n => n.Number).Order().SequenceEqual(Enumerable.Range(1, names.Count));
    }
    [System.Text.RegularExpressions.GeneratedRegex(@"^(.*?)(\d+)(\D*)$")] private static partial System.Text.RegularExpressions.Regex LastNumber();
    static bool Raw(string path) => path.EndsWith(".raw", StringComparison.OrdinalIgnoreCase);
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<!\d)0*3\D*$")] private static partial System.Text.RegularExpressions.Regex Third();
    static bool Track(string path) => Path.GetExtension(path).ToLowerInvariant() is ".cue" or ".bin" or ".raw" or ".iso" or ".img";

#if DEBUG
    /// What the last game that had to be unpacked took of its archive.
    internal static long UsedForVerification;
    /// The files whose content came out for it.
    [ThreadStatic] internal static string UnpackedForVerification;
#endif
    /// Everything read of the archive for the game counts, its directory and earlier files too: at most 16 MB (GAME-07). What is there
    /// by then makes the card.
    internal static GameInfo Read(string archive, IReadOnlyList<Archive.Raw> entries, Archive.Raw entry, CancellationToken cancel) => Read(archive, entries, ref entry, cancel);
    /// entry: then the one that was read; of a GD-ROM the track its sheet names.
    internal static GameInfo Read(string archive, IReadOnlyList<Archive.Raw> entries, ref Archive.Raw entry, CancellationToken cancel)
    {
        using var file = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0);
        var counted = new GameStream(file, cancel);
#if DEBUG
        UnpackedForVerification = "";
#endif
        try
        {
            HashSet<string> split;
            try { split = RarHeaders.SplitIn(new Counted(counted, cancel), cancel); }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) { return null; } // a volume that does not say what lies in it whole
            var sheet = Gdi(entries);
            long spent = 0;
            // the sheet is unpacked on the way to the game: it counts from the start, also when it turns out damaged
            bool Sheet(out Start read)
            {
                read = Unpacked(counted, archive, entries, sheet, sheet.Path, cancel, sheet.Size);
                if (!FarInside(entries, sheet, sheet.Size)) spent = Before(entries, sheet) + sheet.Size;
                return read.Enough;
            }
            // a sheet that cannot be had leaves the track Find chose; its content still decides whether it is the game
            if (sheet != null && !NumberedTracks(entries) && !sheet.Encrypted && sheet.Size is > 0 and <= GameFiles.LongestSheet && split?.Contains(sheet.Path) != true
                && Sheet(out var lines))
            {
                string track = GameFiles.TrackName(GameFiles.SheetLines(lines.Bytes), ".gdi"), folder = sheet.Path[..(sheet.Path.LastIndexOf('/') + 1)];
                entry = track == null ? null : entries.FirstOrDefault(e => !e.IsDir && e.Path.Equals(folder + track, StringComparison.OrdinalIgnoreCase));
                if (entry == null || entry.Encrypted || entry.Size <= 0) { entry = sheet; return null; }
            }
            // one that ends in another volume has no card, however much of it is here
            return split?.Contains(entry.Path) == true ? null : Game(counted, archive, entries, entry, sheet != null, spent, cancel);
        }
        finally
        {
#if DEBUG
            UsedForVerification = counted.Used;
#endif
        }
    }
    static GameInfo Game(GameStream counted, string archive, IReadOnlyList<Archive.Raw> entries, Archive.Raw entry, bool ofSheet, long spent, CancellationToken cancel)
    {
        string name = ofSheet ? "disc.gdi" : Path.GetFileName(entry.Path); // a disc's track, whatever its type is: read as the sheet would be
        if (entry.Method == "Store" && GameBytes.Optional(() => GameInZip.Stored(counted, entry)) is { } whole) return GameFiles.Read(whole, name);
        var start = Unpacked(counted, archive, entries, entry, name, cancel, spent);
        // it ended although nobody stopped it: damaged
        if (!start.Enough && counted.Left > 0) return null;
        return start.Count == 0 ? null : GameFiles.Read(start.Read().Marked(), name);
    }
    static Start Unpacked(GameStream counted, string archive, IReadOnlyList<Archive.Raw> entries, Archive.Raw entry, string name, CancellationToken cancel, long spent = 0)
    {
        var start = new Start(entry.Size, Path.GetExtension(name).ToLowerInvariant() is ".nds" or ".dsi" or ".srl", cancel);
        using var from = new Counted(counted, cancel);
        // a solid archive begins anew for a second file: what was unpacked for both counts
        // stopped by the output once it has enough, or by the end of the budget
        try { Archive.CopyFrom(from, archive, entry, start, solidToo: !FarInside(entries, entry, spent)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
#if DEBUG
        if (start.Count > 0) UnpackedForVerification += entry.Path + ";";
#endif
        cancel.ThrowIfCancellationRequested();
        return start;
    }

    /// The first bytes of a longer file, and for DS the banner further in: what else there is is not here, and readers leave out what they would find in it.
    internal sealed class Beginning(byte[] bytes, int count, long length, byte[] far = null, long farAt = 0, int farCount = 0) : GameBytes
    {
        internal override long Length => length;
        internal Beginning Marked() { StartOnly = count < length; return this; }
        internal override int Read(long at, Span<byte> into)
        {
            var (from, first, have) = far != null && at >= farAt ? (far, farAt, farCount) : (bytes, 0L, count);
            if (at < first || at - first >= have) return 0;
            int n = (int)Math.Min(into.Length, have - (at - first));
            from.AsSpan((int)(at - first), n).CopyTo(into);
            return n;
        }
    }

    /// The archive for an unpacker: past the budget, or when the user moved on, it simply ends. An exception would have to cross native code.
    sealed class Counted(GameStream file, CancellationToken cancel) : Stream
    {
        long position;
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int most = (int)Math.Min(buffer.Length, file.Left);
            if (most == 0 || cancel.IsCancellationRequested) return 0;
            int got;
            try { got = file.Read(position, buffer[..most]); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { return 0; }
            position += got;
            return got;
        }
        public override long Seek(long offset, SeekOrigin origin) =>
            Position = offset + (origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? position : file.Length);
        public override bool CanRead => true; public override bool CanSeek => true; public override bool CanWrite => false;
        public override long Length => file.Length;
        public override long Position { get => position; set => position = value >= 0 ? value : throw new IOException("Before the archive's start."); }
        public override void Flush() { }
        public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    /// Holds the first 16 MB. A DS header names its banner's place: when that is further in, the unpacking goes on to it and drops what is between.
    sealed class Start(long size, bool ds, CancellationToken cancel) : Stream
    {
        const int Banner = 64 << 10;
        const long MostOfGame = 128L << 20;
        readonly byte[] bytes = new byte[(int)Math.Min(size, GameStream.Budget)];
        byte[] far;
        long farAt, at;
        bool asked = !ds;
        internal bool Enough => at >= Math.Min(size, End);
        internal int Count => (int)Math.Min(at, bytes.Length);
        internal ReadOnlySpan<byte> Bytes => bytes.AsSpan(0, Count);
        long End => far == null ? bytes.Length : farAt + far.Length;
        internal Beginning Read() => new(bytes, Count, size, far, farAt, far == null ? 0 : (int)Math.Clamp(at - farAt, 0, far.Length));

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> data)
        {
            cancel.ThrowIfCancellationRequested();
            Take(data, bytes, 0);
            if (!asked && at + data.Length >= 0x6C)
            {
                asked = true;
                long banner = GameText.U32(bytes, 0x68);
                if (banner + Banner > bytes.Length && banner < Math.Min(size, MostOfGame)) (farAt, far) = (banner, new byte[Math.Min(Banner, Math.Min(size, MostOfGame) - banner)]);
            }
            if (far != null) Take(data, far, farAt);
            at += data.Length;
            if (at >= End && at < size) throw new IOException("Enough of the game was read.");
        }
        void Take(ReadOnlySpan<byte> data, byte[] into, long first)
        {
            long from = Math.Max(at, first), to = Math.Min(at + data.Length, first + into.Length);
            if (from < to) data[(int)(from - at)..(int)(to - at)].CopyTo(into.AsSpan((int)(from - first)));
        }
        public override void Flush() { }
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => at; public override long Position { get => at; set => throw new NotSupportedException(); }
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException();
    }
}
