// GAME-06 (docs/GAMES.md): the one game an archive holds. Only the start of the file is unpacked, and nothing when that start
// is far inside a solid archive or behind a password.
using System.IO;

namespace FileExplorer.Games;

internal static class GameInArchive
{
    /// What may have to be unpacked before the game's first byte comes out.
    internal const long MostBefore = 64L << 20;

    internal static Archive.Raw Find(string archive)
    {
        var entries = Archive.Read(archive);
        if (!entries.Any(e => !e.IsDir && GameFiles.IsGameName(e.Path))) return null;
        // a .tar.gz is one stream: every file lies behind the ones before it
        bool solid = archive.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase) || archive.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || Archive.IsSolid(archive);
        return Find(entries, solid);
    }

    /// Null when the archive holds no game, several, or one that is not worth unpacking for a title.
    internal static Archive.Raw Find(IReadOnlyList<Archive.Raw> entries, bool solid)
    {
        var files = entries.Where(e => !e.IsDir && GameFiles.IsGameName(e.Path)).ToList();
        // beside a game: its patches and files of types other programs use too (a README.md)
        if (files.Any(e => !Patch(e.Path) && !GameFiles.SharedType(e.Path))) files.RemoveAll(e => Patch(e.Path) || GameFiles.SharedType(e.Path) && !Track(e.Path));
        else if (files.Any(e => !Patch(e.Path))) files.RemoveAll(e => Patch(e.Path));
        if (files.Count == 0) return null;
        // a disc in several tracks: the sheet names them; without unpacking it, the first data track is the first file of a CD and the largest of a GD-ROM
        var sheets = files.Where(e => Path.GetExtension(e.Path).ToLowerInvariant() is ".cue" or ".gdi").ToList();
        if (sheets.Count > 1) return null;
        Archive.Raw game;
        if (sheets.Count == 1)
        {
            bool dreamcast = sheets[0].Path.EndsWith(".gdi", StringComparison.OrdinalIgnoreCase);
            var tracks = files.Where(e => e != sheets[0] && Track(e.Path)).ToList();
            game = dreamcast ? tracks.MaxBy(e => e.Size) : tracks.MinBy(e => e.Path, ExplorerOrder.Instance);
        }
        else game = files.Count == 1 ? files[0] : null;
        if (game == null || game.Encrypted || game.Size <= 0) return null;
        long before = solid ? entries.Where(e => !e.IsDir && e.Index < game.Index).Sum(e => e.Size) : 0;
        return before > MostBefore ? null : game;
    }

    static bool Patch(string path) => Path.GetExtension(path).ToLowerInvariant() is ".ips" or ".bps" or ".ups" or ".xdelta" or ".vcdiff" or ".ppf";
    static bool Track(string path) => Path.GetExtension(path).ToLowerInvariant() is ".cue" or ".bin" or ".raw" or ".iso" or ".img";

    internal static GameInfo Read(string archive, Archive.Raw entry, CancellationToken cancel)
    {
        using var start = new Start((int)Math.Min(entry.Size, GameStream.Budget), cancel);
        // the output stops the unpacking as soon as it has enough
        try { Archive.CopyEntry(archive, entry, start); }
        catch (Exception) when (start.Full) { }
        cancel.ThrowIfCancellationRequested();
        return GameFiles.Read(new Beginning(start.Bytes, start.Count, entry.Size), Path.GetFileName(entry.Path));
    }

    /// The first bytes of a longer file: what lies behind them is not there, and readers leave out what they would find in it.
    internal sealed class Beginning(byte[] bytes, int count, long length) : GameBytes
    {
        internal override long Length => length;
        internal override int Read(long at, Span<byte> into)
        {
            if (at < 0 || at >= count) return 0;
            int n = (int)Math.Min(into.Length, count - at);
            bytes.AsSpan((int)at, n).CopyTo(into);
            return n;
        }
    }

    sealed class Start(int most, CancellationToken cancel) : Stream
    {
        internal byte[] Bytes { get; } = new byte[most];
        internal int Count { get; private set; }
        internal bool Full => Count == most;
        public override void Write(byte[] buffer, int offset, int count)
        {
            cancel.ThrowIfCancellationRequested();
            int n = Math.Min(count, most - Count);
            buffer.AsSpan(offset, n).CopyTo(Bytes.AsSpan(Count));
            Count += n;
            if (n < count) throw new IOException("Enough of the game was read.");
        }
        public override void Flush() { }
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => Count; public override long Position { get => Count; set => throw new NotSupportedException(); }
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException();
    }
}
