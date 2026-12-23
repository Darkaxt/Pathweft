// GAME-04, GAME-07 (docs/GAMES.md): Dolphin GCZ compressed disc container reader.
// Ported from rom-properties v2.9 (src/libromdata/disc/GczReader.cpp, disc/gcz_structs.h).
namespace FileExplorer.Games;

internal sealed class GczReader : SparseDisc
{
    const uint Magic = 0xB10BC001;
    const uint MinBlockSize = 16384;
    const uint MaxBlockSize = 16 * 1024 * 1024;
    const ulong MaxDiscSize = 16UL * 1024 * 1024 * 1024;
    const ulong NotCompressedFlag = 1UL << 63;

    readonly GameBytes file;
    readonly ulong zDataSize;
    readonly uint numBlocks;
    readonly long pointersOffset;
    readonly long hashesOffset;
    readonly long dataOffset;
    readonly byte[] blockCache;
    readonly byte[] zBuffer;
    uint cachedBlock = uint.MaxValue;

    GczReader(GameBytes file, int blockSize, long discSize, ulong zDataSize, uint numBlocks)
        : base(discSize, blockSize)
    {
        this.file = file;
        this.zDataSize = zDataSize;
        this.numBlocks = numBlocks;
        pointersOffset = 32;
        hashesOffset = pointersOffset + (long)numBlocks * 8;
        dataOffset = hashesOffset + (long)numBlocks * 4;
        blockCache = new byte[blockSize];
        zBuffer = new byte[blockSize];
    }

    internal static GczReader TryOpen(GameBytes file, ReadOnlySpan<byte> head)
    {
        if (head.Length < 32) return null;
        if (GameText.U32(head, 0) != Magic) return null;

        ulong zDataSize = GameText.U64(head, 8);
        ulong dataSize = GameText.U64(head, 16);
        uint blockSize = GameText.U32(head, 24);
        uint numBlocks = GameText.U32(head, 28);

        if (!DiscImages.IsPow2(blockSize) || blockSize < MinBlockSize || blockSize > MaxBlockSize)
            return null;
        if (numBlocks == 0) return null;

        ulong expected = dataSize % blockSize == 0
            ? dataSize
            : dataSize + (blockSize - (dataSize % blockSize));
        if ((ulong)blockSize * numBlocks != expected || expected > MaxDiscSize)
            return null;

        long dataStart = 32L + (long)numBlocks * 12;
        if (dataStart <= 0 || dataStart >= 1L << 30 || dataStart > file.Length)
            return null;

        return new GczReader(file, (int)blockSize, (long)expected, zDataSize, numBlocks);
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
        bool isLast = blockIdx + 1 == numBlocks;
        byte[] ptrs = file.Take(pointersOffset + (long)blockIdx * 8, isLast ? 8 : 16);
        if (ptrs is null) return false;

        ulong rawPtr = GameText.U64(ptrs, 0);
        bool compressed = (rawPtr & NotCompressedFlag) == 0;
        ulong start = rawPtr & ~NotCompressedFlag;
        ulong end = isLast ? zDataSize : (GameText.U64(ptrs, 8) & ~NotCompressedFlag);
        if (end < start) return false;
        ulong zSize = end - start;
        if (zSize == 0 || zSize > (ulong)BlockSize) return false;

        long physAddr = dataOffset + (long)start;
        if (physAddr < dataOffset || physAddr > file.Length) return false;

        if (!compressed)
        {
            if (zSize != (ulong)BlockSize) return false;
            if (isLast) Array.Clear(blockCache);
            int got = file.Read(physAddr, blockCache);
            if (got != BlockSize && !isLast) return false;
            cachedBlock = blockIdx;
            return true;
        }

        byte[] hashBytes = file.Take(hashesOffset + (long)blockIdx * 4, 4);
        if (hashBytes is null) return false;
        uint expectedHash = GameText.U32(hashBytes, 0);

        int read = file.Read(physAddr, zBuffer.AsSpan(0, (int)zSize));
        if (read != (int)zSize) return false;

        if (DiscImages.Adler32(zBuffer.AsSpan(0, (int)zSize)) != expectedHash)
            return false;

        if (DiscImages.InflateZlib(zBuffer, (int)zSize, blockCache, BlockSize) != BlockSize)
            return false;

        cachedBlock = blockIdx;
        return true;
    }
}
