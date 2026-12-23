// Ported from rom-properties v2.9: src/libromdata/disc/Z3DSReader.cpp, z3ds_structs.h.
using System.IO;
using ZstdSharp;

namespace FileExplorer.Games;

/// Z3DS seekable zstd container as a GameBytes view. Decompresses only needed frames with strict limits.
internal sealed class Z3DSBytes : GameBytes
{
    const uint Z3dsMagic = 0x5A334453; // 'Z3DS' big-endian
    const uint SeekableMagic = 0x8F92EAB1;
    const uint SkippableMagic = 0x184D2A5E;
    const int MaxFrames = 131072;
    const int MaxFrameDecompressed = 16 << 20;
    const long MaxTotalDecompressed = 16 << 20;

    readonly GameBytes raw;
    readonly long streamStart;
    readonly Frame[] frames;
    readonly long uncompressedLength;
    long totalDecompressed;
    int cachedIndex = -1;
    byte[] cachedData;

    readonly record struct Frame(long CompOffset, int CompSize, long DecompOffset, int DecompSize);

    internal uint UnderlyingMagic { get; }
    internal override long Length => uncompressedLength;

    Z3DSBytes(GameBytes raw, long streamStart, uint underlyingMagic, Frame[] frames, long uncompressedLength)
    {
        this.raw = raw;
        this.streamStart = streamStart;
        UnderlyingMagic = underlyingMagic;
        this.frames = frames;
        this.uncompressedLength = uncompressedLength;
    }

    internal static Z3DSBytes Open(GameBytes file)
    {
        var hdr = file.Take(0, 32);
        if (hdr is null || GameText.U32Big(hdr, 0) != Z3dsMagic || hdr[8] != 1) return null;

        uint underlying = GameText.U32Big(hdr, 4);
        ushort headerSize = GameText.U16(hdr, 10);
        uint metadataSize = GameText.U32(hdr, 12);
        ulong compressedSize = GameText.U64(hdr, 16);
        ulong uncompressedSize = GameText.U64(hdr, 24);
        if (headerSize < 32 || uncompressedSize == 0 || uncompressedSize > long.MaxValue) return null;

        long start = (long)headerSize + metadataSize;
        if (start >= file.Length) return null;

        long streamEnd = compressedSize > 0 && compressedSize <= (ulong)(file.Length - start)
            ? start + (long)compressedSize
            : file.Length;
        var frames = ReadSeekTable(file, start, streamEnd, out long totalUncomp);
        if (frames is null) return null;

        long finalLen = Math.Min((long)uncompressedSize, totalUncomp);
        return new Z3DSBytes(file, start, underlying, frames, finalLen);
    }

    static Frame[] ReadSeekTable(GameBytes file, long start, long end, out long totalUncomp)
    {
        totalUncomp = 0;
        if (end - start < 17) return null;
        var footer = file.Take(end - 9, 9);
        if (footer is null || GameText.U32(footer, 5) != SeekableMagic) return null;

        uint numFrames = GameText.U32(footer, 0);
        byte desc = footer[4];
        if ((desc & 0x7C) != 0 || numFrames == 0 || numFrames > MaxFrames) return null;

        int entrySize = (desc & 0x80) != 0 ? 12 : 8;
        long tableBytes = (long)numFrames * entrySize;
        long frameHeaderAt = end - 9 - tableBytes - 8;
        if (frameHeaderAt < start) return null;

        var fh = file.Take(frameHeaderAt, 8);
        if (fh is null || GameText.U32(fh, 0) != SkippableMagic) return null;
        if (GameText.U32(fh, 4) != (ulong)(tableBytes + 9)) return null;

        if (tableBytes > MostAtOnce) return null;
        var table = file.Take(frameHeaderAt + 8, (int)tableBytes);
        if (table is null) return null;

        var frames = new Frame[numFrames];
        long compOff = 0, decompOff = 0;
        for (int i = 0; i < numFrames; i++)
        {
            int pos = i * entrySize;
            uint cSize = GameText.U32(table, pos);
            uint dSize = GameText.U32(table, pos + 4);
            if (cSize > MostAtOnce || dSize > MaxFrameDecompressed) return null;
            if (compOff + cSize > frameHeaderAt - start) return null;
            frames[i] = new Frame(compOff, (int)cSize, decompOff, (int)dSize);
            compOff += cSize;
            decompOff += dSize;
        }
        totalUncomp = decompOff;
        return frames;
    }

    internal override int Read(long at, Span<byte> into)
    {
        if (at < 0 || at >= uncompressedLength || into.IsEmpty) return 0;
        int want = (int)Math.Min(into.Length, uncompressedLength - at);
        int copied = 0;
        while (copied < want)
        {
            long pos = at + copied;
            int idx = FindFrame(pos);
            if (idx < 0) break;
            var frame = frames[idx];
            var data = DecompressFrame(idx, frame);
            if (data is null) break;
            int inFrame = (int)(pos - frame.DecompOffset);
            int take = Math.Min(want - copied, data.Length - inFrame);
            if (take <= 0) break;
            data.AsSpan(inFrame, take).CopyTo(into.Slice(copied, take));
            copied += take;
        }
        return copied;
    }

    int FindFrame(long pos)
    {
        int lo = 0, hi = frames.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            var f = frames[mid];
            if (pos < f.DecompOffset) hi = mid - 1;
            else if (pos >= f.DecompOffset + f.DecompSize) lo = mid + 1;
            else return mid;
        }
        return -1;
    }

    byte[] DecompressFrame(int idx, Frame frame)
    {
        if (cachedIndex == idx) return cachedData;
        if (frame.DecompSize == 0) return [];
        if (totalDecompressed + frame.DecompSize > MaxTotalDecompressed)
            throw new InvalidDataException("Z3DS decompression limit exceeded.");

        var comp = raw.Take(streamStart + frame.CompOffset, frame.CompSize);
        if (comp is null) return null;

        var output = new byte[frame.DecompSize];
        using var decompressor = new Decompressor();
        if (!decompressor.TryUnwrap(comp, output, out int written) || written != frame.DecompSize)
            throw new InvalidDataException("Invalid Z3DS zstd frame.");

        totalDecompressed += written;
        cachedIndex = idx;
        cachedData = output;
        return output;
    }
}
