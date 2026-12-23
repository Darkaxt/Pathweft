// GAME-04, GAME-07 (docs/GAMES.md): PSP CISO/ZISO/JISO/DAX container reader (raw deflate, zlib, LZ4).
// Ported from rom-properties v2.9 (src/libromdata/disc/CisoPspReader.cpp, disc/ciso_psp_structs.h).
namespace FileExplorer.Games;

internal sealed class CisoPspReader : SparseDisc
{
    enum Kind { Ciso, Ziso, Jiso, Dax }

    const uint MagicCiso = 0x4349534F; // 'CISO'
    const uint MagicZiso = 0x5A49534F; // 'ZISO'
    const uint MagicJiso = 0x4A49534F; // 'JISO'
    const uint MagicDax = 0x44415800;  // 'DAX\0'
    const uint DaxBlockSize = 0x2000;
    const uint HighBit = 1U << 31;
    const ulong MaxDiscSize = 16UL * 1024 * 1024 * 1024;

    readonly GameBytes file;
    readonly Kind kind;
    readonly uint numBlocks;
    readonly long indexOffset;
    readonly long daxSizeOffset;
    readonly byte version;
    readonly byte indexShift;
    readonly bool jisoBlockHeaders;
    readonly byte jisoMethod;
    readonly bool[] daxNc;
    readonly bool daxWithoutNc;
    readonly byte[] blockCache;
    readonly byte[] zBuffer;
    uint cachedBlock = uint.MaxValue;

    CisoPspReader(GameBytes file, Kind kind, int blockSize, long discSize, uint numBlocks,
        long indexOffset, byte version, byte indexShift, bool jisoBlockHeaders, byte jisoMethod,
        long daxSizeOffset, bool[] daxNc, bool daxWithoutNc)
        : base(discSize, blockSize)
    {
        this.file = file;
        this.kind = kind;
        this.numBlocks = numBlocks;
        this.indexOffset = indexOffset;
        this.version = version;
        this.indexShift = indexShift;
        this.jisoBlockHeaders = jisoBlockHeaders;
        this.jisoMethod = jisoMethod;
        this.daxSizeOffset = daxSizeOffset;
        this.daxNc = daxNc;
        this.daxWithoutNc = daxWithoutNc;
        blockCache = new byte[blockSize];
        zBuffer = new byte[daxWithoutNc ? blockSize * 2 : blockSize];
    }

    internal static CisoPspReader TryOpen(GameBytes file, ReadOnlySpan<byte> head)
    {
        if (head.Length < 0x18) return null;
        uint magic = GameText.U32Big(head, 0);
        if (magic == MagicCiso || magic == MagicZiso) return TryOpenCisoZiso(file, head, magic == MagicZiso);
        if (magic == MagicJiso) return TryOpenJiso(file, head);
        if (magic == MagicDax) return TryOpenDax(file, head);
        return null;
    }

    static CisoPspReader TryOpenCisoZiso(GameBytes file, ReadOnlySpan<byte> head, bool isZiso)
    {
        uint headerSize = GameText.U32(head, 4);
        ulong uncompSize = GameText.U64(head, 8);
        uint blockSize = GameText.U32(head, 16);
        byte version = head[20];
        byte indexShift = head[21];

        if (headerSize == 0)
        {
            if (isZiso || version >= 2) return null;
        }
        else if (headerSize != 0x18) return null;

        if (isZiso ? version != 1 : version > 2) return null;
        if (indexShift > 31) return null;
        if (!DiscImages.IsPow2(blockSize) || blockSize < 2048 || blockSize > 16 * 1024 * 1024) return null;
        if (uncompSize < blockSize || uncompSize > MaxDiscSize || uncompSize % blockSize != 0) return null;

        ulong blocks = uncompSize / blockSize;
        if (blocks == 0 || blocks >= uint.MaxValue) return null;
        long tableEnd = 0x18 + (long)(blocks + 1) * 4;
        if (tableEnd > file.Length) return null;

        return new CisoPspReader(file, isZiso ? Kind.Ziso : Kind.Ciso, (int)blockSize, (long)uncompSize,
            (uint)blocks, 0x18, version, indexShift, false, 0, 0, null, false);
    }

    static CisoPspReader TryOpenJiso(GameBytes file, ReadOnlySpan<byte> head)
    {
        if (head.Length < 0x30) return null;
        if (GameText.U32(head, 0x20) != 0x30) return null;
        uint blockSize = GameText.U16(head, 6);
        byte blockHeaders = head[8];
        byte method = head[10];
        uint uncompSize = GameText.U32(head, 12);

        if (!DiscImages.IsPow2(blockSize) || blockSize < 2048 || blockSize > 65536) return null;
        if (uncompSize < DaxBlockSize || uncompSize % blockSize != 0) return null;
        if (method != 1) return null; // 0 = LZO (not supported), 1 = zlib/raw deflate

        uint blocks = uncompSize / blockSize;
        long tableEnd = 0x30 + (long)(blocks + 1) * 4;
        if (tableEnd > file.Length) return null;

        return new CisoPspReader(file, Kind.Jiso, (int)blockSize, uncompSize, blocks,
            0x30, 0, 0, blockHeaders != 0, method, 0, null, false);
    }

    static CisoPspReader TryOpenDax(GameBytes file, ReadOnlySpan<byte> head)
    {
        if (head.Length < 0x20) return null;
        uint uncompSize = GameText.U32(head, 4);
        uint version = GameText.U32(head, 8);
        uint ncAreas = GameText.U32(head, 12);
        if (version > 1 || uncompSize < DaxBlockSize || uncompSize % DaxBlockSize != 0) return null;
        if (ncAreas > 65536) return null;

        uint blocks = uncompSize / DaxBlockSize;
        long sizeOff = 0x20 + (long)blocks * 4;
        long ncOff = sizeOff + (long)blocks * 2;
        long ncEnd = ncOff + (long)ncAreas * 8;
        if (ncEnd > file.Length) return null;

        bool[] ncTable = null;
        if (ncAreas > 0)
        {
            byte[] ncRaw = file.Take(ncOff, (int)(ncAreas * 8));
            if (ncRaw is null) return null;
            ncTable = new bool[blocks];
            for (int a = 0; a < ncAreas; a++)
            {
                uint start = GameText.U32(ncRaw, a * 8);
                uint count = GameText.U32(ncRaw, a * 8 + 4);
                if (start > blocks || count > blocks - start) return null;
                for (uint i = start; i < start + count; i++) ncTable[i] = true;
            }
        }

        return new CisoPspReader(file, Kind.Dax, (int)DaxBlockSize, uncompSize, blocks,
            0x20, (byte)version, 0, false, 0, sizeOff, ncTable, ncAreas == 0);
    }

    protected override int ReadBlock(uint blockIdx, int offsetInBlock, Span<byte> dst)
    {
        if (blockIdx >= numBlocks) return 0;
        if (blockIdx != cachedBlock && !LoadBlock(blockIdx)) return 0;
        blockCache.AsSpan(offsetInBlock, dst.Length).CopyTo(dst);
        return dst.Length;
    }

    bool LoadBlock(uint blockIdx)
    {
        cachedBlock = uint.MaxValue;
        long physAddr;
        int zSize;
        int mode; // 0=none, 1=raw deflate, 2=zlib, 3=lz4

        if (kind == Kind.Dax)
        {
            byte[] idxBytes = file.Take(indexOffset + (long)blockIdx * 4, 4);
            byte[] szBytes = file.Take(daxSizeOffset + (long)blockIdx * 2, 2);
            if (idxBytes is null || szBytes is null) return false;
            physAddr = GameText.U32(idxBytes, 0);
            zSize = GameText.U16(szBytes, 0);
            mode = (daxNc is not null && daxNc[blockIdx]) ? 0 : 2;
        }
        else
        {
            byte[] idxBytes = file.Take(indexOffset + (long)blockIdx * 4, 8);
            if (idxBytes is null) return false;
            uint e0 = GameText.U32(idxBytes, 0);
            uint e1 = GameText.U32(idxBytes, 4);
            if (kind == Kind.Jiso)
            {
                if (e1 < e0) return false;
                physAddr = e0;
                long diff = (long)e1 - e0;
                if (jisoBlockHeaders) { if (diff <= 4) return false; physAddr += 4; diff -= 4; }
                if (diff > zBuffer.Length) return false;
                zSize = (int)diff;
                mode = zSize == BlockSize ? 0 : (jisoMethod == 1 ? 1 : -1);
            }
            else
            {
                long s0 = (long)(e0 & ~HighBit) << indexShift;
                long s1 = (long)(e1 & ~HighBit) << indexShift;
                if (s1 < s0 || s1 - s0 > zBuffer.Length) return false;
                physAddr = s0;
                zSize = (int)(s1 - s0);
                if (kind == Kind.Ziso)
                    mode = (e0 & HighBit) != 0 ? 0 : 3;
                else if (version < 2)
                    mode = (e0 & HighBit) != 0 ? 0 : 1;
                else
                    mode = zSize == BlockSize ? 0 : ((e0 & HighBit) != 0 ? 3 : 1);
            }
        }

        if (mode < 0 || zSize <= 0 || zSize > zBuffer.Length) return false;
        if (mode == 0)
        {
            if (zSize != BlockSize) return false;
            if (file.Read(physAddr, blockCache) != BlockSize) return false;
            cachedBlock = blockIdx;
            return true;
        }

        if (file.Read(physAddr, zBuffer.AsSpan(0, zSize)) != zSize) return false;
        int got = mode switch
        {
            1 => DiscImages.InflateRaw(zBuffer, zSize, blockCache, BlockSize),
            2 => DiscImages.InflateZlib(zBuffer, zSize, blockCache, BlockSize),
            3 => DiscImages.DecodeLz4Block(zBuffer.AsSpan(0, zSize), blockCache),
            _ => -1,
        };
        if (got != BlockSize) return false;
        cachedBlock = blockIdx;
        return true;
    }
}
