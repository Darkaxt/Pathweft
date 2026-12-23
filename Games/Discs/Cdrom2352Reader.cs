// GAME-04, GAME-07 (docs/GAMES.md): CD-ROM 2352-byte (or 2448-byte) raw sector reader to 2048-byte sectors.
// Ported from rom-properties v2.9 (src/libromdata/disc/Cdrom2352Reader.cpp).
namespace FileExplorer.Games;

internal sealed class Cdrom2352Reader : SparseDisc
{
    static readonly byte[] SyncMagic = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];

    readonly GameBytes file;
    readonly int physSectorSize;

    Cdrom2352Reader(GameBytes file, int physSectorSize, long discSize)
        : base(discSize, 2048)
    {
        this.file = file;
        this.physSectorSize = physSectorSize;
    }

    internal static Cdrom2352Reader TryOpen(GameBytes file, ReadOnlySpan<byte> head)
    {
        if (head.Length < 16 || !head[..12].SequenceEqual(SyncMagic)) return null;

        int phys;
        if (file.Length >= 2352 && file.Length % 2352 == 0) phys = 2352;
        else if (file.Length >= 2448 && file.Length % 2448 == 0) phys = 2448;
        else return null;

        long sectors = file.Length / phys;
        return new Cdrom2352Reader(file, phys, sectors * 2048);
    }

    /// Sectors of a kind the container names: 2336 bytes without the 16 in front, or 2352 with or without subchannels.
    internal static Cdrom2352Reader Of(GameBytes file, int physSectorSize) =>
        new(file, physSectorSize, file.Length / physSectorSize * 2048);

    protected override int ReadBlock(uint blockIdx, int offsetInBlock, Span<byte> dst)
    {
        long physAddr = (long)blockIdx * physSectorSize;
        if (physSectorSize == 2336) return file.Read(physAddr + 8 + offsetInBlock, dst);
        byte[] hdr = file.Take(physAddr, 24);
        if (hdr is null) return 0;

        // Mode 1: 16-byte header (12 sync + 3 MSF + 1 mode); Mode 2 XA Form 1: +8-byte subheader.
        int dataOffset = hdr[15] == 2 ? 24 : 16;
        return file.Read(physAddr + dataOffset + offsetInBlock, dst);
    }
}
