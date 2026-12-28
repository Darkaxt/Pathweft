// GAME-15 (docs/GAMES-PICTURES.md): XPR0, the Xbox's texture file, as the title picture of its games.
// Ported from rom-properties v2.9 (src/librptexture/fileformat/XboxXPR.cpp, xbox_xpr_structs.h, decoder/ImageDecoder_S3TC.cpp,
// PixelConversion.hpp); the order of swizzled pixels there comes from Cxbx-Reloaded.
using System.Buffers.Binary;

namespace FileExplorer.Games;

internal static class XprPicture
{
    const int HeaderSize = 32, LongestSide = 1024;

    /// Named as the reference does: the first letter is the highest bit of the number.
    enum Pixel { L8, A8, A8L8, L16, Argb1555, Rgb555, Rgb565, Argb4444, Rgba5551, Rgba4444, Argb8888, Xrgb8888, Abgr8888, Bgra8888, Rgba8888, Dxt1, Dxt2, Dxt4 }

    internal static bool Is(ReadOnlySpan<byte> bytes) => bytes.StartsWith("XPR0"u8);

    /// Null for a format the reference cannot read either, a size over 1024 x 1024 and pixels that are not all there.
    internal static GamePicture Read(GameBytes xpr)
    {
        byte[] header = xpr.Take(0, HeaderSize);
        if (header is null || !Is(header) || (GameText.U16(header, 0x0E) & 7) != 4) return null; // 4: a texture
        if (Format(header[0x19]) is not var (pixel, swizzled)) return null;

        int powerX = header[0x1A] >> 4, powerY = header[0x1B] & 15;
        bool powers = powerX != 0 && powerY != 0;
        int width = powers ? 1 << powerX : (header[0x1F] + 1) * 16, height = powers ? 1 << powerY : (header[0x1E] + 1) * 16;
        if (width > LongestSide || height > LongestSide) return null;
        // a swizzled place is made of the bits of x and y, so there is one for every pixel only when both sides are powers of two
        if (swizzled && !(DiscImages.IsPow2((uint)width) && DiscImages.IsPow2((uint)height))) return null;

        bool blocks = pixel is Pixel.Dxt1 or Pixel.Dxt2 or Pixel.Dxt4;
        int size = blocks ? (width + 3) / 4 * ((height + 3) / 4) * (pixel == Pixel.Dxt1 ? 8 : 16) : width * height * BytesOf(pixel);
        byte[] data = xpr.Take(GameText.U32(header, 8), size);
        if (data is null) return null;

        var bgra = new byte[width * height * 4];
        if (blocks) Blocks(data, pixel, width, height, bgra);
        else Pixels(data, pixel, swizzled, width, height, bgra);
        return new GamePicture(width, height, bgra);
    }

    static (Pixel, bool Swizzled)? Format(byte number) => number switch
    {
        0x00 => (Pixel.L8, true), 0x02 => (Pixel.Argb1555, true), 0x03 => (Pixel.Rgb555, true), 0x04 => (Pixel.Argb4444, true),
        0x05 => (Pixel.Rgb565, true), 0x06 => (Pixel.Argb8888, true), 0x07 => (Pixel.Xrgb8888, true),
        0x0C => (Pixel.Dxt1, false), 0x0E => (Pixel.Dxt2, false), 0x0F => (Pixel.Dxt4, false),
        0x10 => (Pixel.Argb1555, false), 0x11 => (Pixel.Rgb565, false), 0x12 => (Pixel.Argb8888, false), 0x13 => (Pixel.L8, false),
        0x19 => (Pixel.A8, true), 0x1A => (Pixel.A8L8, true), 0x1C => (Pixel.Rgb555, false), 0x1D => (Pixel.Argb4444, false),
        0x1E => (Pixel.Xrgb8888, false), 0x1F => (Pixel.A8, false), 0x20 => (Pixel.A8L8, false),
        0x32 => (Pixel.L16, true), 0x35 => (Pixel.L16, false), // the reference names 0x35 but gives it no size, so there it stays unread
        0x38 => (Pixel.Rgba5551, true), 0x39 => (Pixel.Rgba4444, true), 0x3A => (Pixel.Abgr8888, true), 0x3B => (Pixel.Bgra8888, true),
        0x3C => (Pixel.Rgba8888, true), 0x3D => (Pixel.Rgba5551, false), 0x3E => (Pixel.Rgba4444, false), 0x3F => (Pixel.Abgr8888, false),
        0x40 => (Pixel.Bgra8888, false), 0x41 => (Pixel.Rgba8888, false),
        _ => null,
    };

    static int BytesOf(Pixel pixel) => pixel switch
    {
        Pixel.L8 or Pixel.A8 => 1,
        Pixel.Argb8888 or Pixel.Xrgb8888 or Pixel.Abgr8888 or Pixel.Bgra8888 or Pixel.Rgba8888 => 4,
        _ => 2,
    };

    static void Pixels(byte[] data, Pixel pixel, bool swizzled, int width, int height, byte[] bgra)
    {
        int bytes = BytesOf(pixel);
        int[] column = new int[width], row = new int[height];
        if (swizzled) Swizzle(column, row);
        else
        {
            for (int x = 0; x < width; x++) column[x] = x;
            for (int y = 0; y < height; y++) row[y] = y * width;
        }
        for (int y = 0, to = 0; y < height; y++)
            for (int x = 0; x < width; x++, to += 4)
            {
                var from = data.AsSpan((row[y] + column[x]) * bytes, bytes);
                uint value = bytes switch { 1 => from[0], 2 => GameText.U16(from, 0), _ => GameText.U32(from, 0) };
                BinaryPrimitives.WriteUInt32LittleEndian(bgra.AsSpan(to), Argb(pixel, value));
            }
    }

    /// The bits of x and y take turns, x first; when the shorter side has none left, the longer one's follow each other.
    static void Swizzle(int[] column, int[] row)
    {
        int place = 1;
        for (int bit = 1; bit < column.Length || bit < row.Length; bit <<= 1)
            foreach (int[] side in (ReadOnlySpan<int[]>)[column, row])
            {
                if (bit >= side.Length) continue;
                for (int i = 0; i < side.Length; i++) if ((i & bit) != 0) side[i] |= place;
                place <<= 1;
            }
    }

    static uint Argb(Pixel pixel, uint v) => pixel switch
    {
        Pixel.L8 => Color(255, v, v, v),
        Pixel.A8 => v << 24,
        Pixel.A8L8 => Color(v >> 8, v & 255, v & 255, v & 255),
        Pixel.L16 => Color(255, v >> 8, v >> 8, v >> 8),
        Pixel.Argb1555 => Color((v >> 15) * 255, Five(v >> 10), Five(v >> 5), Five(v)),
        Pixel.Rgb555 => Color(255, Five(v >> 10), Five(v >> 5), Five(v)),
        Pixel.Rgb565 => Rgb565(v),
        Pixel.Argb4444 => Color(Four(v >> 12), Four(v >> 8), Four(v >> 4), Four(v)),
        Pixel.Rgba5551 => Color((v & 1) * 255, Five(v >> 11), Five(v >> 6), Five(v >> 1)),
        Pixel.Rgba4444 => Color(Four(v), Four(v >> 12), Four(v >> 8), Four(v >> 4)),
        Pixel.Xrgb8888 => v | 0xFF000000,
        Pixel.Abgr8888 => (v & 0xFF00FF00) | (v & 255) << 16 | v >> 16 & 255,
        Pixel.Bgra8888 => BinaryPrimitives.ReverseEndianness(v),
        Pixel.Rgba8888 => v >> 8 | v << 24,
        _ => v,
    };
    static uint Color(uint a, uint r, uint g, uint b) => a << 24 | r << 16 | g << 8 | b;
    static uint Four(uint v) => (v & 15) * 17;
    static uint Five(uint v) => (v & 31) << 3 | (v & 31) >> 2;
    static uint Rgb565(uint v) => Color(255, Five(v >> 11), (v >> 5 & 63) << 2 | (v >> 5 & 63) >> 4, Five(v));

    /// Blocks of 4 x 4 pixels: two colors and those between them, for DXT2 and DXT4 with transparency before them.
    static void Blocks(byte[] data, Pixel pixel, int width, int height, byte[] bgra)
    {
        Span<uint> colors = stackalloc uint[4];
        int from = 0;
        for (int top = 0; top < height; top += 4)
            for (int left = 0; left < width; left += 4)
            {
                ulong alpha = 0;
                if (pixel != Pixel.Dxt1) { alpha = GameText.U64(data, from); from += 8; }
                Palette(colors, GameText.U16(data, from), GameText.U16(data, from + 2), pixel);
                uint indexes = GameText.U32(data, from + 4);
                from += 8;
                for (int i = 0; i < 16; i++, indexes >>= 2)
                {
                    int x = left + (i & 3), y = top + (i >> 2);
                    if (x >= width || y >= height) continue; // sides of 2 pixels
                    uint color = colors[(int)(indexes & 3)];
                    if (pixel == Pixel.Dxt2) color = Straight(color, Four((uint)(alpha >> i * 4)));
                    else if (pixel == Pixel.Dxt4) color = Straight(color, Between((uint)alpha & 255, (uint)(alpha >> 8) & 255, (uint)(alpha >> 16 + i * 3) & 7));
                    BinaryPrimitives.WriteUInt32LittleEndian(bgra.AsSpan((y * width + x) * 4), color);
                }
            }
    }

    static void Palette(Span<uint> colors, ushort first, ushort second, Pixel pixel)
    {
        colors[0] = Rgb565(first);
        colors[1] = Rgb565(second);
        if (first > second || pixel == Pixel.Dxt2)
        {
            colors[2] = Mix(colors[0], colors[1], 2, 1, 3);
            colors[3] = Mix(colors[1], colors[0], 2, 1, 3);
        }
        else
        {
            colors[2] = Mix(colors[0], colors[1], 1, 1, 2);
            colors[3] = pixel == Pixel.Dxt1 ? 0 : 0xFF000000;
        }
    }
    static uint Mix(uint one, uint other, uint ones, uint others, uint all)
    {
        uint Part(int shift) => ((one >> shift & 255) * ones + (other >> shift & 255) * others) / all;
        return Color(255, Part(16), Part(8), Part(0));
    }

    /// One of eight steps between two values, or of six with none and full after them.
    static uint Between(uint first, uint second, uint step) => step switch
    {
        0 => first,
        1 => second,
        _ when first > second => ((8 - step) * first + (step - 1) * second) / 7,
        6 => 0,
        7 => 255,
        _ => ((6 - step) * first + (step - 1) * second) / 5,
    };

    /// DXT2 and DXT4 store colors already darkened by their transparency; Windows gets them as they were.
    static uint Straight(uint color, uint alpha)
    {
        if (alpha is 0 or 255) return color & 0xFFFFFF | alpha << 24;
        uint Part(int shift) => Math.Min(255, ((color >> shift & 255) * 255 + alpha / 2) / alpha);
        return Color(alpha, Part(16), Part(8), Part(0));
    }
}
