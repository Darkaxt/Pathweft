// GAME-04, GAME-07 (docs/GAMES.md): CHD version 5 container reader returning 2048-byte user data.
// Ported after MAME src/lib/util/chd.cpp, huffman.cpp, chdcodec.cpp, cdrom.cpp.
using System.Text;
using ZstdSharp;

namespace FileExplorer.Games;

internal sealed class ChdImage : SparseDisc
{
    static readonly byte[] Magic = "MComprHD"u8.ToArray();
    const int MaxHunkBytes = 1 << 20;
    // A dual-layer DVD in chdman's hunks of 4,096 bytes: 2.1 million hunks, about 8 MB of packed map.
    const long MaxHunks = 2_600_000;
    const int MaxMapBytes = 10 << 20;
    const int CacheSlots = 4;

    readonly GameBytes raw;
    readonly uint[] codecs;
    readonly int hunkBytes;
    readonly int unitBytes;
    readonly bool isCd;
    readonly int dataOffsetInSector;
    readonly long startSector;
    readonly byte[] map; // null: not packed, each hunk's place is read when it is asked for
    readonly long mapOffset;
    readonly uint hunkCount;
    readonly (uint Hunk, byte[] Data)[] cache = new (uint, byte[])[CacheSlots];
    int cacheNext;

    internal string Holds { get; }
    internal string Compression { get; }

    ChdImage(GameBytes raw, uint[] codecs, int hunkBytes, int unitBytes, bool isCd,
        int dataOffsetInSector, long startSector, long sectorCount, long discFirstSector, byte[] map, long mapOffset, uint hunkCount,
        string holds, string compression)
        : base(sectorCount * 2048L, 2048)
    {
        this.raw = raw;
        this.codecs = codecs;
        this.hunkBytes = hunkBytes;
        this.unitBytes = unitBytes;
        this.isCd = isCd;
        this.dataOffsetInSector = dataOffsetInSector;
        this.startSector = startSector;
        this.map = map;
        this.mapOffset = mapOffset;
        this.hunkCount = hunkCount;
        FirstSector = discFirstSector;
        Holds = holds;
        Compression = compression;
        for (int i = 0; i < CacheSlots; i++) cache[i] = (uint.MaxValue, null);
    }

    /// Only GameCube and PSP discs give a picture through a CHD, and both are under 2 GB; the map of a DVD alone is megabytes.
    internal static bool TooLargeForAPicture(GameBytes file) =>
        file.Take(0, 40) is { } h && h.AsSpan(0, 8).SequenceEqual(Magic) && GameText.U64Big(h, 32) > 2UL << 30;

    internal static ChdImage TryOpen(GameBytes file)
    {
        if (file is null || file.Length < 124) return null;
        byte[] h = file.Take(0, 124);
        if (h is null || !h.AsSpan(0, 8).SequenceEqual(Magic)) return null;
        if (GameText.U32Big(h, 8) < 124 || GameText.U32Big(h, 12) != 5) return null;

        uint[] codecs = [GameText.U32Big(h, 16), GameText.U32Big(h, 20), GameText.U32Big(h, 24), GameText.U32Big(h, 28)];
        long logicalBytes = (long)GameText.U64Big(h, 32);
        long mapOffset = (long)GameText.U64Big(h, 40);
        long metaOffset = (long)GameText.U64Big(h, 48);
        int hunkBytes = (int)GameText.U32Big(h, 56);
        int unitBytes = (int)GameText.U32Big(h, 60);

        if (logicalBytes <= 0 || hunkBytes <= 0 || hunkBytes > MaxHunkBytes || unitBytes <= 0 || hunkBytes % unitBytes != 0)
            return null;

        long hunkCountLong = (logicalBytes + hunkBytes - 1) / hunkBytes;
        if (hunkCountLong <= 0 || hunkCountLong > MaxHunks) return null;
        uint hunkCount = (uint)hunkCountLong;

        bool compressed = codecs[0] != 0;
        byte[] map = compressed ? ReadCompressedMap(file, mapOffset, hunkCount, (uint)hunkBytes, (uint)unitBytes) : null;
        if (compressed ? map is null : mapOffset <= 0 || mapOffset > file.Length - hunkCount * 4L) return null;

        var meta = ReadMetadata(file, metaOffset, unitBytes, logicalBytes);
        string compStr = FormatCodecs(codecs);
        return new ChdImage(file, codecs, hunkBytes, unitBytes, meta.IsCd, meta.DataOffset,
            meta.StartSector, meta.SectorCount, meta.DiscFirstSector, map, mapOffset, hunkCount, meta.Holds, compStr);
    }

    protected override int ReadBlock(uint blockIdx, int offsetInBlock, Span<byte> dst)
    {
        long logicalSector = startSector + blockIdx;
        int unitsPerHunk = hunkBytes / unitBytes;
        long hunkIdx = logicalSector / unitsPerHunk;
        if (hunkIdx < 0 || hunkIdx >= hunkCount) return 0;
        int unitInHunk = (int)(logicalSector % unitsPerHunk);

        byte[] hunkData = GetHunk((uint)hunkIdx, 0);
        if (hunkData is null) return 0;

        int srcOff = unitInHunk * unitBytes + (isCd ? dataOffsetInSector : 0) + offsetInBlock;
        if (srcOff < 0 || srcOff >= hunkData.Length) return 0;
        int copy = Math.Min(dst.Length, hunkData.Length - srcOff);
        hunkData.AsSpan(srcOff, copy).CopyTo(dst);
        return copy;
    }

    byte[] GetHunk(uint hunkIdx, int depth)
    {
        if (hunkIdx >= hunkCount || depth > 8) return null;
        for (int i = 0; i < CacheSlots; i++)
            if (cache[i].Hunk == hunkIdx) return cache[i].Data;

        byte[] decoded = DecodeHunk(hunkIdx, depth);
        if (decoded is null) return null;
        cache[cacheNext] = (hunkIdx, decoded);
        cacheNext = (cacheNext + 1) % CacheSlots;
        return decoded;
    }

    byte[] DecodeHunk(uint hunkIdx, int depth)
    {
        if (codecs[0] == 0)
        {
            byte[] place = raw.Take(mapOffset + hunkIdx * 4L, 4);
            if (place is null) return null;
            uint block = GameText.U32Big(place, 0);
            if (block == 0) return new byte[hunkBytes];
            return raw.Take((long)block * hunkBytes, hunkBytes);
        }

        int m = (int)hunkIdx * 12;
        byte compType = map[m];
        int compLen = (map[m + 1] << 16) | (map[m + 2] << 8) | map[m + 3];
        long offset = ReadU48Big(map, m + 4);

        if (compType == 4) // COMPRESSION_NONE
            return raw.Take(offset, hunkBytes);
        if (compType == 5) // COMPRESSION_SELF
            return GetHunk((uint)offset, depth + 1);
        if (compType >= 6) // PARENT or unknown
            return null;

        uint codec = codecs[compType];
        if (compLen <= 0 || compLen > MaxHunkBytes) return null;
        byte[] src = raw.Take(offset, compLen);
        if (src is null) return null;

        return DecompressCodec(codec, src);
    }

    byte[] DecompressCodec(uint codec, byte[] src)
    {
        byte[] dst = new byte[hunkBytes];
        switch (codec)
        {
            case 0x7A6C6962u: // zlib
                return DiscImages.InflateRaw(src, src.Length, dst, dst.Length) == dst.Length ? dst : null;
            case 0x6C7A6D61u: // lzma
                return ChdLzma.Decode(src, dst) == dst.Length ? dst : null;
            case 0x7A737464u: // zstd
                return TryZstd(src, dst) == dst.Length ? dst : null;
            case 0x63647A6Cu: // cdzl
            case 0x63646C7Au: // cdlz
            case 0x63647A73u: // cdzs
                return DecodeCdHunk(codec, src, dst);
            default: // flac, cdfl, huff, unknown
                return null;
        }
    }

    byte[] DecodeCdHunk(uint codec, byte[] src, byte[] dst)
    {
        int frames = hunkBytes / 2448;
        int eccBytes = (frames + 7) / 8;
        int lenBytes = hunkBytes < 65536 ? 2 : 3;
        if (src.Length < eccBytes + lenBytes) return null;

        int baseCompLen = lenBytes == 2
            ? (src[eccBytes] << 8) | src[eccBytes + 1]
            : (src[eccBytes] << 16) | (src[eccBytes + 1] << 8) | src[eccBytes + 2];
        int dataStart = eccBytes + lenBytes;
        if (baseCompLen <= 0 || dataStart + baseCompLen > src.Length) return null;

        byte[] baseBuf = new byte[frames * 2352];
        int got = codec switch
        {
            0x63647A6Cu => DiscImages.InflateRaw(src.AsSpan(dataStart, baseCompLen).ToArray(), baseCompLen, baseBuf, baseBuf.Length),
            0x63646C7Au => ChdLzma.Decode(src.AsSpan(dataStart, baseCompLen), baseBuf),
            0x63647A73u => TryZstd(src.AsSpan(dataStart, baseCompLen), baseBuf),
            _ => -1
        };
        if (got != baseBuf.Length) return null;

        for (int f = 0; f < frames; f++)
            baseBuf.AsSpan(f * 2352, 2352).CopyTo(dst.AsSpan(f * 2448, 2352));
        return dst;
    }

    static int TryZstd(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        try
        {
            using var z = new Decompressor();
            return z.Unwrap(src, dst);
        }
        catch (ZstdException) { return -1; }
    }

    static byte[] ReadCompressedMap(GameBytes file, long mapOffset, uint hunkCount, uint hunkBytes, uint unitBytes)
    {
        byte[] hdr = file.Take(mapOffset, 16);
        if (hdr is null) return null;

        uint mapBytes = GameText.U32Big(hdr, 0);
        long firstOff = ReadU48Big(hdr, 4);
        ushort mapCrc = GameText.U16Big(hdr, 10);
        int lengthBits = hdr[12], selfBits = hdr[13], parentBits = hdr[14];
        if (mapBytes == 0 || mapBytes > MaxMapBytes || lengthBits > 32 || selfBits > 32 || parentBits > 48)
            return null;

        if (mapOffset + 16 > file.Length - mapBytes) return null;
        byte[] comp = new byte[mapBytes]; // more than Take gives at once
        if (file.Read(mapOffset + 16, comp) != comp.Length) return null;

        var bits = new BitReader(comp);
        if (!Huffman16.TryImportRle(ref bits, out var huff)) return null;

        byte[] rawMap = new byte[hunkCount * 12];
        byte lastComp = 0;
        int rep = 0;
        for (uint i = 0; i < hunkCount; i++)
        {
            if (rep > 0) { rawMap[i * 12] = lastComp; rep--; continue; }
            int val = huff.Decode(ref bits);
            if (val < 0) return null;
            if (val == RleSmall) { rawMap[i * 12] = lastComp; int n = huff.Decode(ref bits); if (n < 0) return null; rep = 2 + n; }
            else if (val == RleLarge) { rawMap[i * 12] = lastComp; int hi = huff.Decode(ref bits), lo = huff.Decode(ref bits); if (hi < 0 || lo < 0) return null; rep = 18 + (hi << 4) + lo; }
            else rawMap[i * 12] = lastComp = (byte)val;
        }

        long curOff = firstOff, lastParent = 0;
        uint lastSelf = 0;
        for (uint i = 0; i < hunkCount; i++)
        {
            int m = (int)i * 12;
            long off = curOff;
            uint len = 0, crc = 0;
            switch (rawMap[m])
            {
                case 0 or 1 or 2 or 3:
                    len = (uint)bits.Read(lengthBits); curOff += len; crc = (uint)bits.Read(16); break;
                case 4:
                    len = hunkBytes; curOff += len; crc = (uint)bits.Read(16); break;
                case 5:
                    lastSelf = (uint)bits.Read(selfBits); off = lastSelf; break;
                case 6:
                    lastParent = (long)bits.Read(parentBits); off = lastParent; break;
                case 9: // the same hunk as the last time
                    rawMap[m] = 5; off = lastSelf; break;
                case 10: // the one after it
                    rawMap[m] = 5; lastSelf++; off = lastSelf; break;
                case 11: // the same place in the parent
                    rawMap[m] = 6; lastParent = (long)i * hunkBytes / unitBytes; off = lastParent; break;
                case 12:
                    rawMap[m] = 6; off = lastParent; break;
                case 13:
                    rawMap[m] = 6; lastParent += hunkBytes / unitBytes; off = lastParent; break;
            }
            rawMap[m + 1] = (byte)(len >> 16); rawMap[m + 2] = (byte)(len >> 8); rawMap[m + 3] = (byte)len;
            WriteU48Big(rawMap, m + 4, off);
            rawMap[m + 10] = (byte)(crc >> 8); rawMap[m + 11] = (byte)crc;
        }

        return Crc16Ccitt(rawMap) == mapCrc ? rawMap : null;
    }

    // The values of enum in MAME's chd.cpp: 0-3 a codec, 4 none, 5 self, 6 parent, then those only the packed map has.
    const int RleSmall = 7, RleLarge = 8;

    readonly record struct MetaInfo(bool IsCd, int DataOffset, long StartSector, long SectorCount, long DiscFirstSector, string Holds);

    static MetaInfo ReadMetadata(GameBytes file, long metaOffset, int unitBytes, long logicalBytes)
    {
        long totalUnits = logicalBytes / unitBytes;
        bool isCd = unitBytes == 2448;
        int dataOff = 16;
        long startSec = 0;
        long discFirstSec = -1;
        string holds = isCd ? "CD" : (unitBytes == 2048 ? "DVD" : "Hard disk");

        long pos = metaOffset;
        long curLba = 0, onDisc = 0; // in the file every track is filled up to four frames
        bool foundDataTrack = false;
        for (int iter = 0; iter < 128 && pos > 0 && pos + 16 <= file.Length; iter++)
        {
            byte[] mh = file.Take(pos, 16);
            if (mh is null) break;
            uint tag = GameText.U32Big(mh, 0);
            int len = (mh[5] << 16) | (mh[6] << 8) | mh[7];
            long next = (long)GameText.U64Big(mh, 8);
            if (len > 0 && len <= 4096)
            {
                byte[] body = file.Take(pos + 16, len);
                if (body is not null)
                {
                    if (tag == 0x44564420u) { holds = "DVD"; isCd = false; } // "DVD "
                    else if (tag is 0x43485432u or 0x43485452u or 0x43484744u) // CHT2, CHTR, CHGD
                    {
                        bool isGd = tag == 0x43484744u;
                        holds = isGd ? "GD-ROM" : "CD";
                        isCd = true;
                        string s = Encoding.ASCII.GetString(body);
                        int frames = ParseIntField(s, "FRAMES:");
                        // "V": the pregap is in the file; otherwise it only counts.
                        int pregap = Field(s, "PGTYPE").StartsWith('V') ? ParseIntField(s, "PREGAP:") : 0;
                        string type = Field(s, "TYPE");
                        int tOff = type switch { "MODE1_RAW" => 16, "MODE2_RAW" => 24, "MODE2" or "MODE2_FORM_MIX" => 8, _ => 0 };
                        bool isData = type.StartsWith("MODE", StringComparison.Ordinal);
                        // The game of a GD-ROM is in its high-density area, from sector 45000.
                        if (!foundDataTrack && isData && (!isGd || onDisc >= HighDensity))
                        {
                            startSec = curLba + pregap;
                            discFirstSec = onDisc + pregap;
                            dataOff = tOff;
                            foundDataTrack = true;
                        }
                        curLba += ((frames + 3) / 4) * 4;
                        onDisc += frames;
                    }
                }
            }
            if (next <= pos) break;
            pos = next;
        }

        long sectors = Math.Max(0, totalUnits - startSec);
        return new MetaInfo(isCd, dataOff, startSec, sectors, discFirstSec, holds);
    }

    const int HighDensity = 45000;

    /// The value of one "NAME:value" of a track line; PGTYPE and SUBTYPE are other names than TYPE.
    static string Field(string line, string name) =>
        line.Split(' ', '\0').FirstOrDefault(p => p.StartsWith(name + ":", StringComparison.Ordinal))?[(name.Length + 1)..] ?? "";

    static int ParseIntField(string s, string key)
    {
        int i = s.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return 0;
        i += key.Length;
        int end = i;
        while (end < s.Length && char.IsDigit(s[end])) end++;
        return int.TryParse(s.AsSpan(i, end - i), out int v) ? v : 0;
    }

    static string FormatCodecs(uint[] codecs)
    {
        var names = new List<string>(4);
        foreach (uint c in codecs)
        {
            if (c == 0) continue;
            byte[] b = [(byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c];
            names.Add(Encoding.ASCII.GetString(b).Trim());
        }
        return names.Count == 0 ? "None" : string.Join(", ", names);
    }

    static long ReadU48Big(byte[] b, int at) =>
        ((long)b[at] << 40) | ((long)b[at + 1] << 32) | ((long)b[at + 2] << 24) |
        ((long)b[at + 3] << 16) | ((long)b[at + 4] << 8) | b[at + 5];

    static void WriteU48Big(byte[] b, int at, long v)
    {
        b[at] = (byte)(v >> 40); b[at + 1] = (byte)(v >> 32); b[at + 2] = (byte)(v >> 24);
        b[at + 3] = (byte)(v >> 16); b[at + 4] = (byte)(v >> 8); b[at + 5] = (byte)v;
    }

    internal static ushort Crc16Ccitt(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in data) crc = (ushort)((crc << 8) ^ CrcTable[(crc >> 8) ^ b]);
        return crc;
    }
    static readonly ushort[] CrcTable = [.. Enumerable.Range(0, 256).Select(n =>
    {
        int crc = n << 8;
        for (int i = 0; i < 8; i++) crc = (crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1;
        return (ushort)crc;
    })];

    struct BitReader(byte[] data)
    {
        readonly byte[] data = data;
        int bytePos;
        uint buf;
        int bits;

        public ulong Read(int n)
        {
            ulong res = 0;
            while (n > 0)
            {
                if (bits == 0)
                {
                    buf = bytePos < data.Length ? data[bytePos++] : 0u;
                    bits = 8;
                }
                int take = Math.Min(n, bits);
                res = (res << take) | ((buf >> (bits - take)) & ((1u << take) - 1u));
                bits -= take;
                n -= take;
            }
            return res;
        }
    }

    sealed class Huffman16
    {
        readonly ushort[] lut = new ushort[256];

        internal static bool TryImportRle(ref BitReader bits, out Huffman16 tree)
        {
            tree = null;
            int[] lens = new int[16];
            for (int i = 0; i < 16;)
            {
                int v = (int)bits.Read(4);
                if (v != 1) lens[i++] = v;
                else
                {
                    v = (int)bits.Read(4);
                    if (v == 1) lens[i++] = 1;
                    else
                    {
                        int rep = (int)bits.Read(4) + 3;
                        if (i + rep > 16) return false;
                        while (rep-- > 0) lens[i++] = v;
                    }
                }
            }

            int[] hist = new int[9];
            foreach (int l in lens) { if (l > 8) return false; hist[l]++; }
            // MAME's order (huffman.cpp, assign_canonical_codes): the longest codes get the lowest values.
            int[] nextCode = new int[9];
            int start = 0;
            for (int l = 8; l >= 1; l--)
            {
                int next = (start + hist[l]) >> 1;
                if (l != 1 && next * 2 != start + hist[l]) return false;
                nextCode[l] = start;
                start = next;
            }

            var h = new Huffman16();
            for (int sym = 0; sym < 16; sym++)
            {
                int l = lens[sym];
                if (l == 0) continue;
                int c = nextCode[l]++;
                int shift = 8 - l;
                int first = c << shift;
                int count = 1 << shift;
                if (first + count > 256) return false;
                ushort entry = (ushort)((sym << 8) | l);
                for (int k = 0; k < count; k++) h.lut[first + k] = entry;
            }
            tree = h;
            return true;
        }

        internal int Decode(ref BitReader bits)
        {
            int cur = 0;
            for (int len = 1; len <= 8; len++)
            {
                cur = (cur << 1) | (int)bits.Read(1);
                int idx = cur << (8 - len);
                ushort e = lut[idx];
                if ((e & 0xFF) == len) return e >> 8;
            }
            return -1;
        }
    }
}
