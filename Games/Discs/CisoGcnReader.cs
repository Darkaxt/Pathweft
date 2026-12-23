// GAME-04, GAME-07 (docs/GAMES.md): GameCube/Wii CISO container reader.
// Ported from rom-properties v2.9 (src/libromdata/disc/CisoGcnReader.cpp, disc/ciso_gcn.h).
namespace FileExplorer.Games;

internal sealed class CisoGcnReader : SparseDisc
{
    const int HeaderSize = 0x8000;
    const int MapSize = HeaderSize - 8;
    const uint MinBlockSize = 32768;
    const uint MaxBlockSize = 16 * 1024 * 1024;
    const uint Magic = 0x4349534F; // 'CISO'

    readonly GameBytes file;
    readonly ushort[] blockMap;

    CisoGcnReader(GameBytes file, int blockSize, long discSize, ushort[] blockMap)
        : base(discSize, blockSize)
    {
        this.file = file;
        this.blockMap = blockMap;
    }

    internal static CisoGcnReader TryOpen(GameBytes file, ReadOnlySpan<byte> head)
    {
        if (head.Length < 8 || file.Length < HeaderSize) return null;
        if (GameText.U32Big(head, 0) != Magic) return null;

        uint blockSize = GameText.U32(head, 4);
        if (!DiscImages.IsPow2(blockSize) || blockSize < MinBlockSize || blockSize > MaxBlockSize)
            return null;

        byte[] raw = file.Take(0, HeaderSize);
        if (raw is null) return null;

        var map = new ushort[MapSize];
        ushort physIdx = 0;
        int maxLogical = -1;
        for (int i = 0; i < MapSize; i++)
        {
            byte v = raw[8 + i];
            if (v == 0) { map[i] = 0xFFFF; }
            else if (v == 1)
            {
                if (physIdx == 0xFFFF) return null;
                map[i] = physIdx++;
                maxLogical = i;
            }
            else return null;
        }

        long discSize = (maxLogical + 1L) * blockSize;
        if (discSize <= 0) return null;
        return new CisoGcnReader(file, (int)blockSize, discSize, map);
    }

    protected override int ReadBlock(uint blockIdx, int offsetInBlock, Span<byte> dst)
    {
        if (blockIdx >= (uint)blockMap.Length) return 0;
        ushort phys = blockMap[blockIdx];
        if (phys == 0xFFFF)
        {
            dst.Clear();
            return dst.Length;
        }
        long addr = HeaderSize + (long)phys * BlockSize + offsetInBlock;
        return file.Read(addr, dst);
    }
}
