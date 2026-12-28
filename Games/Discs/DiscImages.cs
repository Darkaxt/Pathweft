// GAME-04, GAME-07 (docs/GAMES.md): disc container dispatch and shared block-reading helpers.
// Ported from rom-properties v2.9 (src/libromdata/disc/).
using System.IO;
using System.IO.Compression;

namespace FileExplorer.Games;

internal static class DiscImages
{
    internal static GameBytes Open(GameBytes file) => file is null || file.Length < 12 ? file : file.Disc ??= Find(file);

    static GameBytes Find(GameBytes file)
    {
        int headLen = (int)Math.Min(48, file.Length);
        byte[] head = file.Take(0, headLen);
        if (head is null) return file;

        return (GameBytes)CisoGcnReader.TryOpen(file, head)
            ?? (GameBytes)GczReader.TryOpen(file, head)
            ?? (GameBytes)RvzReader.TryOpen(file, head)
            ?? (GameBytes)WbfsReader.TryOpen(file, head)
            ?? (GameBytes)WuxReader.TryOpen(file, head)
            ?? (GameBytes)CisoPspReader.TryOpen(file, head)
            ?? (GameBytes)Cdrom2352Reader.TryOpen(file, head)
            ?? file;
    }

    internal static bool IsPow2(uint value) => value != 0 && (value & (value - 1)) == 0;

    internal static int InflateRaw(byte[] src, int srcLen, byte[] dst, int dstLen)
    {
        try
        {
            using var ms = new MemoryStream(src, 0, srcLen, writable: false);
            using var ds = new DeflateStream(ms, CompressionMode.Decompress);
            return ReadExact(ds, dst, dstLen);
        }
        catch (InvalidDataException) { return -1; }
    }

    internal static int InflateZlib(byte[] src, int srcLen, byte[] dst, int dstLen)
    {
        try
        {
            using var ms = new MemoryStream(src, 0, srcLen, writable: false);
            using var zs = new ZLibStream(ms, CompressionMode.Decompress);
            return ReadExact(zs, dst, dstLen);
        }
        catch (InvalidDataException) { return -1; }
    }

    static int ReadExact(Stream stream, byte[] dst, int dstLen)
    {
        int total = 0;
        while (total < dstLen)
        {
            int n = stream.Read(dst, total, dstLen - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    internal static uint Adler32(ReadOnlySpan<byte> data)
    {
        const uint Mod = 65521;
        uint s1 = 1, s2 = 0;
        foreach (byte b in data)
        {
            s1 += b;
            if (s1 >= Mod) s1 -= Mod;
            s2 += s1;
            if (s2 >= Mod) s2 -= Mod;
        }
        return (s2 << 16) | s1;
    }

    internal static int DecodeLz4Block(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        int si = 0, di = 0;
        while (si < src.Length)
        {
            byte token = src[si++];
            int litLen = token >> 4;
            if (litLen == 15)
            {
                byte b;
                do
                {
                    if (si >= src.Length) return -1;
                    b = src[si++];
                    litLen += b;
                    if (litLen > dst.Length - di) return -1;
                } while (b == 255);
            }
            if (litLen > src.Length - si || litLen > dst.Length - di) return -1;
            src.Slice(si, litLen).CopyTo(dst.Slice(di, litLen));
            si += litLen;
            di += litLen;
            if (si == src.Length) break;

            if (si + 2 > src.Length) return -1;
            int offset = src[si] | (src[si + 1] << 8);
            si += 2;
            if (offset == 0 || offset > di) return -1;

            int matchLen = (token & 0x0F) + 4;
            if ((token & 0x0F) == 15)
            {
                byte b;
                do
                {
                    if (si >= src.Length) return -1;
                    b = src[si++];
                    matchLen += b;
                    if (matchLen > dst.Length - di) return -1;
                } while (b == 255);
            }
            if (matchLen > dst.Length - di) return -1;
            int matchPos = di - offset;
            for (int i = 0; i < matchLen; i++) dst[di++] = dst[matchPos++];
        }
        return di;
    }
}

/// Base for block-addressed disc containers; reads only the blocks touched by each request.
internal abstract class SparseDisc(long length, int blockSize) : GameBytes
{
    internal override long Length { get; } = length;
    protected int BlockSize { get; } = blockSize;

    protected abstract int ReadBlock(uint blockIdx, int offsetInBlock, Span<byte> dst);

    internal override int Read(long at, Span<byte> into)
    {
        if (at < 0 || at >= Length || into.IsEmpty) return 0;
        int want = (int)Math.Min(into.Length, Length - at);
        int done = 0;
        long pos = at;
        while (done < want)
        {
            long idx = pos / BlockSize;
            if (idx > uint.MaxValue) break;
            int off = (int)(pos % BlockSize);
            int chunk = Math.Min(want - done, BlockSize - off);
            int got = ReadBlock((uint)idx, off, into.Slice(done, chunk));
            if (got <= 0) break;
            done += got;
            pos += got;
            if (got < chunk) break;
        }
        return done;
    }
}
