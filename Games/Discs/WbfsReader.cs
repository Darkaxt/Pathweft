// GAME-04, GAME-07 (docs/GAMES.md): WBFS disc container reader.
// Ported from rom-properties v2.9 (src/libromdata/disc/WbfsReader.cpp, disc/libwbfs.h).
namespace FileExplorer.Games;

internal sealed class WbfsReader : SparseDisc
{
    const uint Magic = 0x57424653; // 'WBFS'
    const uint GcnMagic = 0xC2339F3D;
    const uint WiiMagic = 0x5D1C9EA3;
    const uint WiiSecSz = 0x8000;
    const uint WiiSecSzShift = 15;
    const uint WiiSecPerDisc = 143432 * 2;

    readonly GameBytes file;
    readonly ushort[] wlbaTable;

    WbfsReader(GameBytes file, int blockSize, long discSize, ushort[] wlbaTable)
        : base(discSize, blockSize)
    {
        this.file = file;
        this.wlbaTable = wlbaTable;
    }

    internal static WbfsReader TryOpen(GameBytes file, ReadOnlySpan<byte> head)
    {
        if (head.Length < 12) return null;
        if (GameText.U32Big(head, 0) != Magic) return null;

        byte hdSecSzS = head[8];
        byte wbfsSecSzS = head[9];
        if (hdSecSzS < 9 || hdSecSzS > 16) return null;
        if (wbfsSecSzS < WiiSecSzShift || wbfsSecSzS > 26) return null;

        if (head.Length >= 32)
        {
            if (GameText.U32Big(head, 0x18) == GcnMagic || GameText.U32Big(head, 0x1C) == WiiMagic)
                return null;
        }

        int hdSecSz = 1 << hdSecSzS;
        byte[] fullHead = file.Take(0, hdSecSz);
        if (fullHead is null) return null;

        uint nHdSec = GameText.U32Big(fullHead, 4);
        long nWiiSec = ((long)nHdSec / WiiSecSz) * hdSecSz;
        int wbfsSecSz = 1 << wbfsSecSzS;
        int shiftDiff = wbfsSecSzS - (int)WiiSecSzShift;
        long nWbfsSec = nWiiSec >> shiftDiff;
        int nWbfsSecPerDisc = (int)(WiiSecPerDisc >> shiftDiff);
        if (nWbfsSecPerDisc <= 0 || nWbfsSecPerDisc > 65536) return null;

        int rawInfoSz = 0x100 + nWbfsSecPerDisc * 2;
        int discInfoSz = (rawInfoSz + hdSecSz - 1) & ~(hdSecSz - 1);
        long freeblksLba = (wbfsSecSz - nWbfsSec / 8) >> hdSecSzS;
        int maxDisc = discInfoSz > 0 && freeblksLba > 1
            ? (int)Math.Min((freeblksLba - 1) / (discInfoSz >> hdSecSzS), hdSecSz - 12)
            : hdSecSz - 12;
        if (maxDisc <= 0) return null;

        int discSlot = -1;
        for (int i = 0; i < maxDisc && 12 + i < fullHead.Length; i++)
        {
            if (fullHead[12 + i] != 0) { discSlot = i; break; }
        }
        if (discSlot < 0) return null;

        long discInfoOff = hdSecSz + (long)discSlot * discInfoSz;
        byte[] discInfo = file.Take(discInfoOff, discInfoSz);
        if (discInfo is null || discInfo.Length < 0x100 + nWbfsSecPerDisc * 2) return null;

        var wlba = new ushort[nWbfsSecPerDisc];
        int lastBlock = -1;
        for (int i = 0; i < nWbfsSecPerDisc; i++)
        {
            ushort v = GameText.U16Big(discInfo, 0x100 + i * 2);
            wlba[i] = v;
            if (v != 0) lastBlock = i;
        }
        if (lastBlock < 0) return null;

        long discSize = (lastBlock + 1L) * wbfsSecSz;
        return new WbfsReader(file, wbfsSecSz, discSize, wlba);
    }

    protected override int ReadBlock(uint blockIdx, int offsetInBlock, Span<byte> dst)
    {
        if (blockIdx >= (uint)wlbaTable.Length) return 0;
        ushort phys = wlbaTable[blockIdx];
        if (phys == 0)
        {
            dst.Clear();
            return dst.Length;
        }
        long addr = (long)phys * BlockSize + offsetInBlock;
        return file.Read(addr, dst);
    }
}
