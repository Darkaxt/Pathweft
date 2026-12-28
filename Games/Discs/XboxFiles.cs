// GAME-15, GAME-07 (docs/GAMES-PICTURES.md): XDVDFS, the file system of Xbox discs, over a GameBytes disc.
// Ported from rom-properties v2.9 (src/libromdata/disc/XDVDFSPartition.cpp, xdvdfs_structs.h, Console/XboxDisc.cpp).
using System.Text;

namespace FileExplorer.Games;

internal sealed class XboxFiles
{
    const int Sector = 2048, EntrySize = 14, Directory = 0x10;
    /// Places in the tree are 16 bits counted in 4 bytes: no entry can start behind this, whatever size the disc names.
    const int MostReachable = 0xFFFF * 4 + EntrySize + 255;
    /// Where the game's part starts: a file that holds only it, then whole discs of the Xbox and of the Xbox 360 (two kinds).
    /// The reference tells them by the date of the film part before it; the part's own magic is as certain and knows every pressing.
    static readonly long[] Starts = [0, 0x30600L * Sector, 0x1FB20L * Sector, 0x4100L * Sector];
    static ReadOnlySpan<byte> Magic => "MICROSOFT*XBOX*MEDIA"u8;

    readonly GameBytes part;
    readonly uint rootSector, rootSize;

    XboxFiles(GameBytes part, uint rootSector, uint rootSize) => (this.part, this.rootSector, this.rootSize) = (part, rootSector, rootSize);

    /// Null after a few bytes for a disc of anything else.
    internal static XboxFiles TryOpen(GameBytes disc)
    {
        if (disc is null) return null;
        foreach (long start in Starts)
        {
            long at = start + 32 * Sector;
            byte[] magic = disc.Take(at, Magic.Length);
            if (magic is null || !magic.AsSpan().SequenceEqual(Magic)) continue;
            byte[] volume = disc.Take(at, Sector);
            if (volume is null || !volume.AsSpan(0x7EC, Magic.Length).SequenceEqual(Magic)) continue;
            return new XboxFiles(disc.Part(start, disc.Length - start), GameText.U32(volume, 0x14), GameText.U32(volume, 0x18));
        }
        return null;
    }

    /// A file of the root folder; null when there is none of that name or it starts outside the disc.
    internal GameBytes Open(string name)
    {
        byte[] root = Root();
        if (root is null) return null;
        // The whole tree, not only the branch the name belongs to: tools that rebuild discs do not all sort alike.
        var seen = new HashSet<int>();
        var next = new Stack<int>();
        next.Push(0);
        while (next.TryPop(out int place))
        {
            long at = place * 4L;
            if (at > root.Length - EntrySize || !seen.Add(place)) continue;
            var entry = root.AsSpan((int)at);
            int length = entry[13];
            if (length > entry.Length - EntrySize) continue;
            if (length == name.Length && Encoding.Latin1.GetString(entry.Slice(EntrySize, length)).Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                long start = GameText.U32(entry, 4) * (long)Sector;
                return (entry[12] & Directory) != 0 || start >= part.Length ? null : part.Part(start, GameText.U32(entry, 8));
            }
            foreach (int child in (ReadOnlySpan<int>)[GameText.U16(entry, 2), GameText.U16(entry, 0)])
                if (child is not (0 or 0xFFFF)) next.Push(child);
        }
        return null;
    }

    byte[] rootBytes;
    byte[] Root() => rootBytes ??= rootSize == 0 ? null : part.Take(rootSector * (long)Sector, (int)Math.Min(rootSize, MostReachable));
}
