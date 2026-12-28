// GAME-14 (docs/GAMES-PICTURES.md): Sega Dreamcast PVR texture decoder (0GDTEX.PVR).
// Ported from rom-properties v2.9: src/librptexture/fileformat/SegaPVR.cpp, decoder/ImageDecoder_DC.cpp.
namespace FileExplorer.Games;

internal static class PvrPicture
{
    const int MaxDimension = 1024;
    static readonly int[] TwiddleMap = BuildTwiddleMap();

    static int[] BuildTwiddleMap()
    {
        var map = new int[MaxDimension];
        for (int i = 0; i < MaxDimension; i++)
        {
            int v = 0;
            for (int j = 0, k = 1; k <= i; j++, k <<= 1)
                v |= (i & k) << j;
            map[i] = v;
        }
        return map;
    }

    internal static GamePicture Decode(byte[] data)
    {
        if (data is null || data.Length < 16) return null;

        int pvrOff = 0;
        if (data[0] == 'G' && data[1] == 'B' && data[2] == 'I' && data[3] == 'X')
        {
            if (data.Length < 12) return null;
            uint gbixLen = GameText.U32(data, 4);
            if (gbixLen < 4 || gbixLen > 128) return null;
            pvrOff = 8 + (int)gbixLen;
            if (pvrOff + 16 > data.Length) return null;
        }

        if (data[pvrOff] != 'P' || data[pvrOff + 1] != 'V' || data[pvrOff + 2] != 'R' || data[pvrOff + 3] != 'T')
            return null;

        byte pxFormat = data[pvrOff + 8];
        byte imgType = data[pvrOff + 9];
        int width = GameText.U16(data, pvrOff + 12);
        int height = GameText.U16(data, pvrOff + 14);
        if (pxFormat > 2 || width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension)
            return null;

        int dataStart = pvrOff + 16;
        return imgType switch
        {
            0x01 => DecodeSquareTwiddled(data, dataStart, pxFormat, width, height, mipmapStart: -1),
            0x02 => DecodeSquareTwiddled(data, dataStart, pxFormat, width, height, mipmapStart: 2),
            0x12 => DecodeSquareTwiddled(data, dataStart, pxFormat, width, height, mipmapStart: 6),
            0x09 => DecodeRectangle(data, dataStart, pxFormat, width, height),
            0x03 => DecodeVq(data, dataStart, pxFormat, width, height, smallVq: false, hasMipmaps: false),
            0x04 => DecodeVq(data, dataStart, pxFormat, width, height, smallVq: false, hasMipmaps: true),
            0x10 => DecodeVq(data, dataStart, pxFormat, width, height, smallVq: true, hasMipmaps: false),
            0x11 => DecodeVq(data, dataStart, pxFormat, width, height, smallVq: true, hasMipmaps: true),
            _ => null,
        };
    }

    static GamePicture DecodeRectangle(byte[] data, int dataStart, byte pxFormat, int width, int height)
    {
        long expected = (long)width * height * 2;
        if (dataStart + expected > data.Length) return null;

        var bgra = new byte[width * height * 4];
        int si = dataStart;
        for (int i = 0; i < bgra.Length; i += 4, si += 2)
            WritePixel(bgra, i, pxFormat, GameText.U16(data, si));
        return new GamePicture(width, height, bgra);
    }

    static GamePicture DecodeSquareTwiddled(byte[] data, int dataStart, byte pxFormat, int width, int height, int mipmapStart)
    {
        if (width != height || !DiscImages.IsPow2((uint)width)) return null;

        long skip = 0;
        if (mipmapStart >= 0)
        {
            skip = mipmapStart;
            for (int size = 1; size < width; size <<= 1)
                skip += Math.Max(((long)size * size * 16) >> 3, 1L);
        }

        long imgOff = dataStart + skip;
        long expected = (long)width * height * 2;
        if (imgOff + expected > data.Length) return null;

        var bgra = new byte[width * height * 4];
        int di = 0;
        for (int y = 0; y < height; y++)
        {
            int ty = TwiddleMap[y];
            for (int x = 0; x < width; x++, di += 4)
            {
                int srcIdx = (TwiddleMap[x] << 1) | ty;
                WritePixel(bgra, di, pxFormat, GameText.U16(data, (int)imgOff + srcIdx * 2));
            }
        }
        return new GamePicture(width, height, bgra);
    }

    static GamePicture DecodeVq(byte[] data, int dataStart, byte pxFormat, int width, int height, bool smallVq, bool hasMipmaps)
    {
        if (width != height || width < 2 || !DiscImages.IsPow2((uint)width)) return null;

        int palEntries = smallVq ? SmallVqPaletteEntries(width, hasMipmaps) : 1024;
        int palBytes = palEntries * 2;

        long mipmapSkip = 0;
        if (hasMipmaps)
        {
            for (int size = 1; size < width; size <<= 1)
                mipmapSkip += Math.Max(((long)size * size * 2) >> 3, 1L);
        }

        long idxOff = dataStart + palBytes + mipmapSkip;
        long idxBytes = ((long)width * height) / 4;
        if (idxOff + idxBytes > data.Length) return null;

        var palette = new byte[palEntries * 4];
        for (int i = 0; i < palEntries; i++)
            WritePixel(palette, i * 4, pxFormat, GameText.U16(data, dataStart + i * 2));

        var bgra = new byte[width * height * 4];
        int stride = width * 4;
        for (int y = 0; y < height; y += 2)
        {
            int ty = TwiddleMap[y >> 1];
            int row0 = y * stride;
            int row1 = row0 + stride;
            for (int x = 0; x < width; x += 2)
            {
                int srcIdx = (TwiddleMap[x >> 1] << 1) | ty;
                int palIdx = data[(int)idxOff + srcIdx] * 4;
                if (palIdx + 3 >= palEntries) return null;

                int xOff = x * 4;
                CopyPixel(palette, (palIdx + 0) * 4, bgra, row0 + xOff);
                CopyPixel(palette, (palIdx + 2) * 4, bgra, row0 + xOff + 4);
                CopyPixel(palette, (palIdx + 1) * 4, bgra, row1 + xOff);
                CopyPixel(palette, (palIdx + 3) * 4, bgra, row1 + xOff + 4);
            }
        }
        return new GamePicture(width, height, bgra);
    }

    static int SmallVqPaletteEntries(int width, bool hasMipmaps) =>
        hasMipmaps
            ? (width <= 16 ? 16 * 4 : width <= 32 ? 64 * 4 : width <= 64 ? 128 * 4 : 256 * 4)
            : (width <= 16 ? 8 * 4 : width <= 32 ? 32 * 4 : width <= 64 ? 128 * 4 : 256 * 4);

    static void CopyPixel(byte[] src, int si, byte[] dst, int di)
    {
        dst[di] = src[si];
        dst[di + 1] = src[si + 1];
        dst[di + 2] = src[si + 2];
        dst[di + 3] = src[si + 3];
    }

    static void WritePixel(byte[] bgra, int at, byte pxFormat, ushort p)
    {
        byte b, g, r, a;
        switch (pxFormat)
        {
            case 0: // ARGB1555
                a = (p & 0x8000) != 0 ? (byte)0xFF : (byte)0x00;
                r = Expand5((p >> 10) & 0x1F);
                g = Expand5((p >> 5) & 0x1F);
                b = Expand5(p & 0x1F);
                break;
            case 1: // RGB565
                a = 0xFF;
                r = Expand5((p >> 11) & 0x1F);
                g = Expand6((p >> 5) & 0x3F);
                b = Expand5(p & 0x1F);
                break;
            default: // ARGB4444
                a = Expand4((p >> 12) & 0x0F);
                r = Expand4((p >> 8) & 0x0F);
                g = Expand4((p >> 4) & 0x0F);
                b = Expand4(p & 0x0F);
                break;
        }
        bgra[at] = b;
        bgra[at + 1] = g;
        bgra[at + 2] = r;
        bgra[at + 3] = a;
    }

    static byte Expand4(int v) => (byte)((v << 4) | v);
    static byte Expand5(int v) => (byte)((v << 3) | (v >> 2));
    static byte Expand6(int v) => (byte)((v << 2) | (v >> 4));
}
