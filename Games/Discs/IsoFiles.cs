// GAME-04, GAME-07, GAME-14 (docs/GAMES.md, docs/GAMES-PICTURES.md): ISO-9660 filesystem reader over a GameBytes disc.
// Ported from rom-properties v2.9 (src/libromdata/disc/IsoPartition.cpp).
using System.Text;

namespace FileExplorer.Games;

internal sealed class IsoFiles
{
    const int SectorSize = 2048;
    const long PvdOffset = 16L * SectorSize;
    const int MaxDirSize = 2 << 20;
    const int MaxEntries = 16384;
    const int MaxDepth = 16;

    readonly GameBytes disc;
    readonly long firstSector;
    readonly int blockSize;
    readonly uint rootLba;
    readonly uint rootSize;

    internal string SystemId { get; }
    internal string VolumeId { get; }
    internal int BlockSize => blockSize;

    IsoFiles(GameBytes disc, long firstSector, int blockSize, uint rootLba, uint rootSize, string systemId, string volumeId)
    {
        this.disc = disc;
        this.firstSector = firstSector;
        this.blockSize = blockSize;
        this.rootLba = rootLba;
        this.rootSize = rootSize;
        SystemId = systemId;
        VolumeId = volumeId;
    }

    internal static IsoFiles TryOpen(GameBytes disc, long firstSector = 0)
    {
        if (disc is null || firstSector < 0 || disc.Length < PvdOffset + SectorSize) return null;
        byte[] pvd = disc.Take(PvdOffset, SectorSize);
        if (pvd is null) return null;

        if (pvd[0] != 1 || pvd[6] != 1) return null;
        if (pvd[1] != 'C' || pvd[2] != 'D' || pvd[3] != '0' || pvd[4] != '0' || pvd[5] != '1')
            return null;

        int blockSize = GameText.U16(pvd, 128);
        if (blockSize < 512 || blockSize > 65536 || !DiscImages.IsPow2((uint)blockSize))
            blockSize = SectorSize;

        if (pvd[156] < 34) return null;
        uint rootLba = GameText.U32(pvd, 156 + 2);
        uint rootSize = GameText.U32(pvd, 156 + 10);
        if (rootSize == 0 || rootSize > MaxDirSize) return null;

        string sysId = GameText.Ascii(pvd.AsSpan(8, 32));
        string volId = GameText.Ascii(pvd.AsSpan(40, 32));
        return new IsoFiles(disc, firstSector, blockSize, rootLba, rootSize, sysId, volId);
    }

    /// True when the root folder's first entry (".") names the root folder's own LBA at this firstSector.
    internal bool RootNamesItself()
    {
        if (!TryOffset(disc, firstSector, rootLba, out long dirOffset)) return false;
        byte[] head = disc.Take(dirOffset, (int)Math.Min(rootSize, 64));
        return head is not null && head.Length >= 34 && head[0] >= 34
            && head[32] == 1 && head[33] == 0
            && GameText.U32(head, 2) == rootLba;
    }

    internal GameBytes Open(string path)
    {
        if (!TryLocate(path, null, out uint lba, out uint size)) return null;
        if (!TryOffset(disc, firstSector, lba, out long offset)) return null;
        return disc.Part(offset, size);
    }

    /// Looks up a file and returns its disc LBA and byte size even when its data lies past this track.
    /// openTrackAt: optional callback returning another track (with its FirstSector) when a directory lies past this track.
    internal bool TryLocate(string path, Func<long, (GameBytes Track, long FirstSector)> openTrackAt, out uint lba, out uint size)
    {
        lba = 0;
        size = 0;
        if (string.IsNullOrWhiteSpace(path)) return false;
        string[] parts = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Length > MaxDepth) return false;

        uint dirLba = rootLba;
        uint dirSize = rootSize;

        for (int i = 0; i < parts.Length; i++)
        {
            string want = parts[i];
            if (want == "." || want == "..") return false;
            bool wantDir = i < parts.Length - 1;
            if (!FindEntry(dirLba, dirSize, want, wantDir, openTrackAt, out uint entryLba, out uint entrySize))
                return false;
            if (wantDir)
            {
                if (entrySize == 0 || entrySize > MaxDirSize) return false;
                dirLba = entryLba;
                dirSize = entrySize;
            }
            else
            {
                lba = entryLba;
                size = entrySize;
                return true;
            }
        }
        return false;
    }

    bool TryOffset(GameBytes track, long trackFirstSector, uint lba, out long offset)
    {
        long rel = (long)lba - trackFirstSector;
        if (rel < 0 || rel > long.MaxValue / blockSize) { offset = 0; return false; }
        offset = rel * blockSize;
        return offset <= track.Length;
    }

    bool FindEntry(uint dirLba, uint dirSize, string target, bool wantDir,
        Func<long, (GameBytes Track, long FirstSector)> openTrackAt, out uint lba, out uint size)
    {
        lba = 0;
        size = 0;
        if (dirSize == 0 || dirSize > MaxDirSize) return false;

        byte[] data = null;
        if (TryOffset(disc, firstSector, dirLba, out long dirOffset) && dirOffset <= disc.Length - dirSize)
            data = disc.Take(dirOffset, (int)dirSize);
        else if (openTrackAt is not null)
        {
            var (other, otherFirst) = openTrackAt(dirLba);
            if (other is not null && otherFirst >= 0 && TryOffset(other, otherFirst, dirLba, out long otherOff))
                data = other.Take(otherOff, (int)dirSize);
        }
        if (data is null) return false;

        int pos = 0;
        int entries = 0;
        while (pos < data.Length && entries < MaxEntries)
        {
            byte recLen = data[pos];
            if (recLen == 0)
            {
                int nextSector = ((pos / blockSize) + 1) * blockSize;
                if (nextSector <= pos) break;
                pos = nextSector;
                continue;
            }
            if (recLen < 34 || pos + recLen > data.Length) break;
            entries++;

            byte flags = data[pos + 25];
            byte nameLen = data[pos + 32];
            if (33 + nameLen <= recLen)
            {
                bool isDir = (flags & 0x02) != 0;
                if (isDir == wantDir && nameLen > 0)
                {
                    // Skip special '.' (0x00) and '..' (0x01) entries.
                    if (!(nameLen == 1 && (data[pos + 33] == 0 || data[pos + 33] == 1)))
                    {
                        string name = Encoding.Latin1.GetString(data, pos + 33, nameLen);
                        int semi = name.IndexOf(';');
                        if (semi >= 0) name = name[..semi];
                        if (name.Equals(target, StringComparison.OrdinalIgnoreCase))
                        {
                            lba = GameText.U32(data, pos + 2);
                            size = GameText.U32(data, pos + 10);
                            return true;
                        }
                    }
                }
            }
            pos += recLen;
        }
        return false;
    }
}
