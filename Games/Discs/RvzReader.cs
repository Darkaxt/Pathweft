// GAME-10 (docs/GAMES-PICTURES.md): Dolphin WIA and RVZ compressed GameCube disc container reader.
// Written from Dolphin's public WIA/RVZ format specification (docs/WiaAndRvz.md).
using System.IO;
using ZstdSharp;

namespace FileExplorer.Games;

internal sealed class RvzReader : SparseDisc
{
    const uint WiaMagic = 0x57494101; // "WIA\x01"
    const uint RvzMagic = 0x52565A01; // "RVZ\x01"
    const uint DiscTypeGameCube = 1;
    const uint CompNone = 0, CompPurge = 1, CompBzip2 = 2, CompLzma = 3, CompLzma2 = 4, CompZstd = 5;
    const uint MinRvzChunk = 32 * 1024;
    const uint MinWiaChunk = 2 * 1024 * 1024;
    const uint MaxChunk = 16 * 1024 * 1024;
    internal const long MaxWorkingSet = 64L << 20;
    const int MaxTableSize = 1 * 1024 * 1024;
    const ulong MaxDiscSize = 16UL * 1024 * 1024 * 1024;
    const int HeaderSize = 0x48 + 0xDC; // wia_file_head_t + wia_disc_t

    readonly record struct RawDataEntry(ulong Off, ulong Size, uint GroupIndex, uint GroupCount);

    readonly GameBytes file;
    readonly bool isRvz;
    readonly uint compression;
    readonly int lzmaLc, lzmaLp, lzmaPb;
    readonly byte[] dhead;
    readonly RawDataEntry[] rawData;
    readonly byte[] groupTable;
    readonly uint groupCount;
    readonly byte[] chunkCache;
    uint cachedGroup = uint.MaxValue;

    RvzReader(GameBytes file, bool isRvz, uint compression, int lc, int lp, int pb,
        long discSize, int chunkSize, byte[] dhead, RawDataEntry[] rawData, byte[] groupTable, uint groupCount)
        : base(discSize, chunkSize)
    {
        this.file = file;
        this.isRvz = isRvz;
        this.compression = compression;
        lzmaLc = lc; lzmaLp = lp; lzmaPb = pb;
        this.dhead = dhead;
        this.rawData = rawData;
        this.groupTable = groupTable;
        this.groupCount = groupCount;
        chunkCache = new byte[chunkSize];
    }

    internal static RvzReader TryOpen(GameBytes file, ReadOnlySpan<byte> head)
    {
        if (head.Length < 4 || file.Length < HeaderSize) return null;
        uint magic = GameText.U32Big(head, 0);
        bool isRvz = magic == RvzMagic;
        if (!isRvz && magic != WiaMagic) return null;

        byte[] hdr = file.Take(0, HeaderSize);
        if (hdr is null) return null;

        ulong isoSize = GameText.U64Big(hdr, 0x24);
        if (isoSize == 0 || isoSize > MaxDiscSize) return null;

        // wia_disc_t starts at 0x48; only GameCube (disc_type == 1) is opened.
        if (GameText.U32Big(hdr, 0x48) != DiscTypeGameCube) return null;

        uint comp = GameText.U32Big(hdr, 0x4C);
        if (isRvz ? (comp > CompZstd || comp == CompPurge) : comp > CompLzma2) return null;

        uint chunkSize = GameText.U32Big(hdr, 0x54);
        if (!ValidChunkSize(isRvz, chunkSize)) return null;

        if (!ParseCompressorData(comp, hdr.AsSpan(0x11C, 8), out int lc, out int lp, out int pb)) return null;

        uint nRaw = GameText.U32Big(hdr, 0xFC);
        ulong rawOff = GameText.U64Big(hdr, 0x100);
        uint rawSize = GameText.U32Big(hdr, 0x108);
        uint nGroups = GameText.U32Big(hdr, 0x10C);
        ulong groupOff = GameText.U64Big(hdr, 0x110);
        uint groupSize = GameText.U32Big(hdr, 0x118);

        int groupEntrySize = isRvz ? 12 : 8;
        if (nRaw == 0 || (ulong)nRaw * 24 > MaxTableSize) return null;
        if (nGroups == 0 || (ulong)nGroups * (ulong)groupEntrySize > MaxTableSize) return null;

        byte[] rawTable = ReadTable(file, comp, lc, lp, pb, rawOff, rawSize, (int)(nRaw * 24));
        byte[] grpTable = ReadTable(file, comp, lc, lp, pb, groupOff, groupSize, (int)(nGroups * (uint)groupEntrySize));
        if (rawTable is null || grpTable is null) return null;

        var entries = ParseRawData(rawTable, nRaw, nGroups, chunkSize);
        if (entries is null) return null;

        byte[] dhead = hdr.AsSpan(0x58, 0x80).ToArray();
        return new RvzReader(file, isRvz, comp, lc, lp, pb, (long)isoSize, (int)chunkSize, dhead, entries, grpTable, nGroups);
    }

    static bool ValidChunkSize(bool isRvz, uint size)
    {
        if (size == 0 || size > MaxChunk) return false;
        if (size >= MinWiaChunk) return size % MinWiaChunk == 0;
        return isRvz && size >= MinRvzChunk && DiscImages.IsPow2(size);
    }

    static bool ParseCompressorData(uint comp, ReadOnlySpan<byte> data, out int lc, out int lp, out int pb)
    {
        lc = lp = pb = 0;
        byte len = data[0];
        if (len > 7) return false;
        if (comp == CompLzma)
        {
            if (len < 5) return false;
            int d = data[1];
            if (d >= 225) return false;
            lc = d % 9; d /= 9;
            lp = d % 5; pb = d / 5;
            return true;
        }
        if (comp == CompLzma2)
            return len >= 1 && data[1] <= 40;
        return true;
    }

    static byte[] ReadTable(GameBytes file, uint comp, int lc, int lp, int pb, ulong off, uint packedSize, int unpackedSize)
    {
        if (packedSize == 0 || packedSize > MaxTableSize * 2) return null;
        if (off > (ulong)file.Length || packedSize > (ulong)file.Length - off) return null;

        byte[] packed = file.Take((long)off, (int)packedSize);
        if (packed is null) return null;

        if (comp == CompNone) return packedSize == (uint)unpackedSize ? packed : null;

        // The tables are packed as the disc's data is, with PURGE too (Dolphin's WIABlob.cpp, ReadCompressedData).
        var unpacked = new byte[unpackedSize];
        if (comp == CompPurge) return DecodePurge(packed, unpacked) ? unpacked : null;
        return Decompress(comp, lc, lp, pb, packed, unpacked) == unpackedSize ? unpacked : null;
    }

    static RawDataEntry[] ParseRawData(byte[] table, uint count, uint nGroups, uint chunkSize)
    {
        var entries = new RawDataEntry[count];
        for (int i = 0; i < count; i++)
        {
            int at = i * 24;
            ulong off = GameText.U64Big(table, at);
            ulong size = GameText.U64Big(table, at + 8);
            uint groupIdx = GameText.U32Big(table, at + 16);
            uint groupCnt = GameText.U32Big(table, at + 20);

            // Round offset down to 0x8000 and grow size by the same amount so the end offset stays fixed.
            ulong align = off & 0x7FFFUL;
            off -= align;
            if (size > ulong.MaxValue - align) return null;
            size += align;
            if (off > ulong.MaxValue - size) return null;
            // In order and apart: overlapping entries could have the same large chunks unpacked again and again.
            if (i > 0 && off < entries[i - 1].Off + entries[i - 1].Size) return null;

            if (groupIdx > nGroups || groupCnt > nGroups - groupIdx) return null;
            ulong needed = size == 0 ? 0 : (size - 1) / chunkSize + 1;
            if (groupCnt < needed) return null;

            entries[i] = new RawDataEntry(off, size, groupIdx, groupCnt);
        }
        return entries;
    }

    protected override int ReadBlock(uint blockIdx, int offsetInBlock, Span<byte> dst)
    {
        long pos = (long)blockIdx * BlockSize + offsetInBlock;
        int done = 0;
        while (done < dst.Length)
        {
            if (pos < 0x80)
            {
                int n = (int)Math.Min(dst.Length - done, 0x80 - pos);
                dhead.AsSpan((int)pos, n).CopyTo(dst.Slice(done, n));
                pos += n; done += n;
                continue;
            }

            int idx = FindRawEntry((ulong)pos);
            if (idx < 0)
            {
                int n = GapLength((ulong)pos, dst.Length - done);
                dst.Slice(done, n).Clear();
                pos += n; done += n;
                continue;
            }

            RawDataEntry r = rawData[idx];
            ulong rel = (ulong)pos - r.Off;
            uint localGroup = (uint)(rel / (ulong)BlockSize);
            int inGroup = (int)(rel % (ulong)BlockSize);
            int groupLen = (int)Math.Min((ulong)BlockSize, r.Size - (ulong)localGroup * (ulong)BlockSize);
            int nCopy = Math.Min(dst.Length - done, groupLen - inGroup);

            uint groupIndex = r.GroupIndex + localGroup;
            if (groupIndex != cachedGroup && !LoadGroup(groupIndex, groupLen)) return done;

            chunkCache.AsSpan(inGroup, nCopy).CopyTo(dst.Slice(done, nCopy));
            pos += nCopy; done += nCopy;
        }
        return done;
    }

    int FindRawEntry(ulong pos)
    {
        for (int i = 0; i < rawData.Length; i++)
            if (pos >= rawData[i].Off && pos < rawData[i].Off + rawData[i].Size)
                return i;
        return -1;
    }

    int GapLength(ulong pos, int want)
    {
        ulong next = (ulong)Length;
        for (int i = 0; i < rawData.Length; i++)
            if (rawData[i].Off > pos && rawData[i].Off < next)
                next = rawData[i].Off;
        return (int)Math.Min((ulong)want, next - pos);
    }

    bool LoadGroup(uint groupIndex, int expectedSize)
    {
        cachedGroup = uint.MaxValue;
        if (groupIndex >= groupCount) return false;

        uint dataOff4, dataSize, rvzPackedSize = 0;
        bool compressed;
        if (isRvz)
        {
            int at = (int)groupIndex * 12;
            dataOff4 = GameText.U32Big(groupTable, at);
            uint rawSize = GameText.U32Big(groupTable, at + 4);
            compressed = (rawSize & 0x80000000u) != 0;
            dataSize = rawSize & 0x7FFFFFFFu;
            rvzPackedSize = GameText.U32Big(groupTable, at + 8);
        }
        else
        {
            int at = (int)groupIndex * 8;
            dataOff4 = GameText.U32Big(groupTable, at);
            dataSize = GameText.U32Big(groupTable, at + 4);
            compressed = compression != CompNone;
        }

        if (expectedSize < 0 || expectedSize > BlockSize) return false;
        if (dataSize == 0)
        {
            chunkCache.AsSpan(0, expectedSize).Clear();
            cachedGroup = groupIndex;
            return true;
        }

        bool needsRaw = compressed && compression != CompNone;
        if (WorkingSetBytes(rvzPackedSize, dataSize, needsRaw) > MaxWorkingSet)
            throw new InvalidDataException("RVZ/WIA group exceeds the 64 MiB working-memory limit.");

        ulong dataOff = (ulong)dataOff4 * 4UL;
        if (dataOff > (ulong)file.Length || dataSize > (ulong)file.Length - dataOff) return false;

        int maxPacked = BlockSize + (BlockSize >> 2) + 1024;
        if (rvzPackedSize > (uint)maxPacked) return false;
        int decompTarget = rvzPackedSize != 0 ? (int)rvzPackedSize : expectedSize;
        if (dataSize > (uint)(Math.Max(decompTarget, BlockSize) + 65536)) return false;

        byte[] packedDst = rvzPackedSize != 0 ? new byte[rvzPackedSize] : null;
        Span<byte> target = packedDst is not null ? packedDst.AsSpan() : chunkCache.AsSpan(0, expectedSize);

        if (!needsRaw)
        {
            if (dataSize != (uint)decompTarget) return false;
            if (file.Read((long)dataOff, target) != decompTarget) return false;
        }
        else if (!ReadAndDecompress(dataOff, (int)dataSize, target, decompTarget))
            return false;

        if (packedDst is not null && !UnpackRvz(packedDst, chunkCache.AsSpan(0, expectedSize)))
            return false;

        cachedGroup = groupIndex;
        return true;
    }

    bool ReadAndDecompress(ulong dataOff, int dataSize, Span<byte> target, int decompTarget)
    {
        // Scoped here so the packed input is no longer referenced once decoded.
        var raw = new byte[dataSize];
        if (file.Read((long)dataOff, raw) != dataSize) return false;
        if (compression == CompPurge) return DecodePurge(raw, target);
        return Decompress(compression, lzmaLc, lzmaLp, lzmaPb, raw, target) == decompTarget;
    }

    long WorkingSetBytes(uint rvzPackedSize, uint dataSize, bool needsRaw)
    {
        ulong total = (ulong)BlockSize + rvzPackedSize;
        if (needsRaw) total += dataSize + (ulong)MethodWorkspace(compression, lzmaLc, lzmaLp);
        return total > (ulong)long.MaxValue ? long.MaxValue : (long)total;
    }

    static long MethodWorkspace(uint comp, int lc, int lp) => comp switch
    {
        CompBzip2 => Bzip2Decoder.MaxWorkspace,
        CompLzma => ChdLzma.WorkspaceBytes(lc, lp),
        CompLzma2 => ChdLzma.MaxLzma2Workspace,
        CompZstd => 256 * 1024, // ZstdSharp single-shot DCtx
        _ => 0,
    };

    static int Decompress(uint comp, int lc, int lp, int pb, byte[] src, Span<byte> dst)
    {
        if (comp == CompBzip2) return Bzip2Decoder.Decode(src, dst);
        if (comp == CompLzma) return ChdLzma.Decode(src, dst, lc, lp, pb);
        if (comp == CompLzma2) return ChdLzma.DecodeLzma2(src, dst);
        if (comp == CompZstd)
        {
            try
            {
                using var dec = new Decompressor();
                return dec.TryUnwrap(src, dst, out int written) ? written : -1;
            }
            catch (ZstdException) { return -1; }
        }
        return -1;
    }

    static bool DecodePurge(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        if (src.Length < 20) return false; // trailing 20-byte SHA-1 hash
        dst.Clear();
        int end = src.Length - 20, pos = 0;
        while (pos < end)
        {
            if (pos + 8 > end) return false;
            uint segOff = GameText.U32Big(src, pos);
            uint segSize = GameText.U32Big(src, pos + 4);
            pos += 8;
            if (segSize > (uint)(end - pos)) return false;
            if (segOff > (uint)dst.Length || segSize > (uint)dst.Length - segOff) return false;
            src.Slice(pos, (int)segSize).CopyTo(dst.Slice((int)segOff, (int)segSize));
            pos += (int)segSize;
        }
        return true;
    }

    static bool UnpackRvz(ReadOnlySpan<byte> packed, Span<byte> dst)
    {
        int si = 0, di = 0;
        while (si < packed.Length)
        {
            if (si + 4 > packed.Length) return false;
            uint hdr = GameText.U32Big(packed, si);
            si += 4;
            bool isPadding = (hdr & 0x80000000u) != 0;
            uint runSize = hdr & 0x7FFFFFFFu;
            if (runSize > (uint)(dst.Length - di)) return false;

            if (isPadding)
            {
                // Skip the 68-byte PRNG seed and write zeros: no banner lies in padding.
                if (si + 68 > packed.Length) return false;
                si += 68;
                dst.Slice(di, (int)runSize).Clear();
                di += (int)runSize;
            }
            else
            {
                if (runSize > (uint)(packed.Length - si)) return false;
                packed.Slice(si, (int)runSize).CopyTo(dst.Slice(di, (int)runSize));
                si += (int)runSize;
                di += (int)runSize;
            }
        }
        return di == dst.Length;
    }
}
