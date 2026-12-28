// GAME-13 (docs/GAMES-PICTURES.md, "In an archive"): a game stored in a ZIP without packing is read in place, so its picture may lie anywhere in it.
using System.IO;
using System.Text;
using static FileExplorer.Games.GameText;

namespace FileExplorer.Games;

internal static class GameInZip
{
    const int MostDirectory = 4 << 20;

    /// The entry as a part of the archive, or null: packed, encrypted, or no plain ZIP.
    internal static GameBytes Stored(GameBytes zip, Archive.Raw entry)
    {
        if (Directory(zip) is not { } directory) return null;
        var found = new List<(string Name, long Header)>();
        for (int at = 0; at + 46 <= directory.Length && U32(directory, at) == 0x02014B50;)
        {
            int name = U16(directory, at + 28), extra = U16(directory, at + 30), next = at + 46 + name + extra + U16(directory, at + 32);
            if (next > directory.Length) return null;
            long packed = U32(directory, at + 20), size = U32(directory, at + 24), header = U32(directory, at + 42);
            Large(directory.AsSpan(at + 46 + name, extra), ref size, ref packed, ref header);
            if (U16(directory, at + 10) == 0 && (U16(directory, at + 8) & 1) == 0 && size == entry.Size && packed == size)
                found.Add((Encoding.UTF8.GetString(directory, at + 46, name).Replace('\\', '/'), header));
            at = next;
        }
        // an old ZIP's names are in the code page of its maker: the only entry of that size is the one
        int index = found.FindIndex(f => f.Name == entry.Path);
        if (index < 0) index = found.Count == 1 ? 0 : -1;
        if (index < 0) return null;
        var start = new byte[30];
        long place = found[index].Header;
        if (place < 0 || zip.Read(place, start) < 30 || U32(start, 0) != 0x04034B50) return null;
        long data = place + 30 + U16(start, 26) + U16(start, 28);
        return data + entry.Size <= zip.Length ? zip.Part(data, entry.Size) : null;
    }

    static byte[] Directory(GameBytes zip)
    {
        int tail = (int)Math.Min(zip.Length, 22 + 65535);
        var end = new byte[tail];
        if (tail < 22 || zip.Read(zip.Length - tail, end) < tail) return null;
        int at = tail - 22;
        while (at >= 0 && U32(end, at) != 0x06054B50) at--;
        if (at < 0) return null;
        long size = U32(end, at + 12), start = U32(end, at + 16);
        // ZIP64: the real numbers are in a record of their own
        if ((size == uint.MaxValue || start == uint.MaxValue) && at >= 20 && U32(end, at - 20) == 0x07064B50)
        {
            var record = new byte[56];
            long where = (long)U64(end, at - 12);
            if (where < 0 || zip.Read(where, record) < 56 || U32(record, 0) != 0x06064B50) return null;
            size = (long)U64(record, 40); start = (long)U64(record, 48);
        }
        if (size is <= 0 or > MostDirectory || start < 0 || start > zip.Length - size) return null;
        var directory = new byte[size];
        return zip.Read(start, directory) == size ? directory : null;
    }

    /// The ZIP64 extra holds, in this order, those of the three that did not fit.
    static void Large(ReadOnlySpan<byte> extra, ref long size, ref long packed, ref long header)
    {
        while (extra.Length >= 4)
        {
            int length = U16(extra, 2);
            if (length > extra.Length - 4) return;
            if (U16(extra, 0) == 1)
            {
                var values = extra.Slice(4, length);
                Take(ref size, ref values); Take(ref packed, ref values); Take(ref header, ref values);
                return;
            }
            extra = extra[(4 + length)..];
        }
    }
    static void Take(ref long value, ref ReadOnlySpan<byte> from)
    {
        if (value != uint.MaxValue || from.Length < 8) return;
        value = (long)U64(from, 0); from = from[8..];
    }
}
