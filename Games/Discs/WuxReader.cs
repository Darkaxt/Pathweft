// GAME-04, GAME-07 (docs/GAMES.md): Wii U WUX deduplicated disc container reader.
// Ported from rom-properties v2.9 (src/libromdata/disc/WuxReader.cpp, disc/wux_structs.h).
namespace FileExplorer.Games;

internal sealed class WuxReader : SparseDisc
{
    const uint Magic0 = 0x57555830; // 'WUX0'
    const uint Magic1 = 0x2ED09910;
    const uint MinBlockSize = 256;
    const uint MaxBlockSize = 128 * 1024 * 1024;
    const long MaxDiscSize = 50L * 1024 * 1024 * 1024;
    const int HeaderSize = 32;

    readonly GameBytes file;
    readonly uint idxCount;
    readonly long dataOffset;

    WuxReader(GameBytes file, int blockSize, long discSize, uint idxCount, long dataOffset)
        : base(discSize, blockSize)
    {
        this.file = file;
        this.idxCount = idxCount;
        this.dataOffset = dataOffset;
    }

    internal static WuxReader TryOpen(GameBytes file, ReadOnlySpan<byte> head)
    {
        if (head.Length < HeaderSize) return null;
        if (GameText.U32Big(head, 0) != Magic0 || GameText.U32Big(head, 4) != Magic1)
            return null;

        uint blockSize = GameText.U32(head, 8);
        if (!DiscImages.IsPow2(blockSize) || blockSize < MinBlockSize || blockSize > MaxBlockSize)
            return null;

        ulong rawSize = GameText.U64(head, 16);
        if (rawSize == 0 || rawSize > (ulong)MaxDiscSize) return null;
        long discSize = (long)rawSize;

        long count = (discSize + blockSize - 1) / blockSize;
        if (count <= 0 || count > uint.MaxValue) return null;
        long tableEnd = HeaderSize + count * 4;
        long dataOffset = (tableEnd + blockSize - 1) & ~(long)(blockSize - 1);
        if (tableEnd > file.Length || dataOffset < tableEnd) return null;

        return new WuxReader(file, (int)blockSize, discSize, (uint)count, dataOffset);
    }

    protected override int ReadBlock(uint blockIdx, int offsetInBlock, Span<byte> dst)
    {
        if (blockIdx >= idxCount) return 0;
        byte[] entry = file.Take(HeaderSize + (long)blockIdx * 4, 4);
        if (entry is null) return 0;
        uint phys = GameText.U32(entry, 0);
        long addr = dataOffset + (long)phys * BlockSize + offsetInBlock;
        return file.Read(addr, dst);
    }
}
