// GAME-04, GAME-07 (docs/GAMES.md): ISO-9660 filesystem reader over a GameBytes disc.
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
    readonly int blockSize;
    readonly uint rootLba;
    readonly uint rootSize;

    internal string SystemId { get; }
    internal string VolumeId { get; }

    IsoFiles(GameBytes disc, int blockSize, uint rootLba, uint rootSize, string systemId, string volumeId)
    {
        this.disc = disc;
        this.blockSize = blockSize;
        this.rootLba = rootLba;
        this.rootSize = rootSize;
        SystemId = systemId;
        VolumeId = volumeId;
    }

    internal static IsoFiles TryOpen(GameBytes disc)
    {
        if (disc is null || disc.Length < PvdOffset + SectorSize) return null;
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
        return new IsoFiles(disc, blockSize, rootLba, rootSize, sysId, volId);
    }

    internal GameBytes Open(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string[] parts = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Length > MaxDepth) return null;

        uint dirLba = rootLba;
        uint dirSize = rootSize;

        for (int i = 0; i < parts.Length; i++)
        {
            string want = parts[i];
            if (want == "." || want == "..") return null;
            bool wantDir = i < parts.Length - 1;
            if (!FindEntry(dirLba, dirSize, want, wantDir, out uint lba, out uint size))
                return null;
            if (wantDir)
            {
                if (size == 0 || size > MaxDirSize) return null;
                dirLba = lba;
                dirSize = size;
            }
            else
            {
                long offset = (long)lba * blockSize;
                if (offset < 0 || offset > disc.Length) return null;
                return disc.Part(offset, size);
            }
        }
        return null;
    }

    bool FindEntry(uint dirLba, uint dirSize, string target, bool wantDir, out uint lba, out uint size)
    {
        lba = 0;
        size = 0;
        if (dirSize == 0 || dirSize > MaxDirSize) return false;
        long dirOffset = (long)dirLba * blockSize;
        byte[] data = disc.Take(dirOffset, (int)dirSize);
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
