// GAME-15, GAME-17 (docs/GAMES-PICTURES.md): Xbox programs and discs, Xbox 360 packages and game.com cartridges, all made here with made-up titles.
#if DEBUG
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FileExplorer.Games;

internal static class XboxChecks
{
    internal static void Run(Action<bool, string> check)
    {
        CheckProgram(check);
        CheckPixels(check);
        CheckBlocks(check);
        CheckPictureSizes(check);
        CheckDisc(check);
        CheckPackage(check);
        CheckPackageRefused(check);
        CheckGameCom(check);
        CheckGameComPacked(check);
        CheckHostile(check);
    }

    /// Zeros but for the parts given, however long; counts what is read.
    sealed class Sparse(long length, params (long At, byte[] Data)[] parts) : GameBytes
    {
        internal long Asked { get; private set; }
        internal override long Length => length;
        internal override int Read(long at, Span<byte> into)
        {
            if (at < 0 || at >= length) return 0;
            into = into[..(int)Math.Min(into.Length, length - at)];
            into.Clear();
            foreach (var (start, data) in parts)
            {
                long from = Math.Max(at, start), to = Math.Min(at + into.Length, start + data.Length);
                if (from < to) data.AsSpan((int)(from - start), (int)(to - from)).CopyTo(into[(int)(from - at)..]);
            }
            Asked += into.Length;
            return into.Length;
        }
    }

    static GameBytes Mem(byte[] data) => new GameStream(new MemoryStream(data, false), CancellationToken.None);
    static string Row(GameInfo info, string name) => info?.Rows.FirstOrDefault(r => r.Name == name).Value;
    static void Put16(byte[] to, int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(to.AsSpan(at), (ushort)value);
    static void Put32(byte[] to, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(to.AsSpan(at), value);
    static void Put32Big(byte[] to, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(to.AsSpan(at), value);
    static bool Is(GamePicture picture, int x, int y, params byte[] bgra) => picture != null && picture.Bgra.AsSpan((y * picture.Width + x) * 4, 4).SequenceEqual(bgra);

    /// A real PNG, all black, with a part in it that readers skip; filler makes it as large as wanted.
    internal static byte[] Png(int width, int height, int filler = 0)
    {
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        Put32Big(header, 0, (uint)width); Put32Big(header, 4, (uint)height);
        header[8] = 8; // bits of a gray pixel
        using var pixels = new MemoryStream();
        using (var packer = new ZLibStream(pixels, CompressionLevel.Fastest, leaveOpen: true)) packer.Write(new byte[(width + 1) * height]);
        Part("IHDR", header); Part("fiLl", new byte[filler]); Part("IDAT", pixels.ToArray()); Part("IEND", []);
        return png.ToArray();

        void Part(string name, byte[] data)
        {
            var part = new byte[data.Length + 12];
            Put32Big(part, 0, (uint)data.Length);
            Encoding.ASCII.GetBytes(name).CopyTo(part, 4);
            data.CopyTo(part, 8);
            uint crc = uint.MaxValue;
            foreach (byte b in part.AsSpan(4, data.Length + 4))
            {
                crc ^= b;
                for (int bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
            }
            Put32Big(part, data.Length + 8, ~crc);
            png.Write(part);
        }
    }

    /// Loaded at 0x10000: certificate at 0x178, two sections at 0x348, their names at 0x3B8, the picture at 0x1000.
    internal static byte[] Xbe(byte[] picture, uint id = 0x4D53FFF0)
    {
        const uint Loaded = 0x10000;
        var xbe = new byte[0x1000 + picture.Length];
        "XBEH"u8.CopyTo(xbe);
        Put32(xbe, 0x104, Loaded); Put32(xbe, 0x118, Loaded + 0x178); Put32(xbe, 0x11C, 2); Put32(xbe, 0x120, Loaded + 0x348);
        Put32(xbe, 0x178, 0x1D0); Put32(xbe, 0x178 + 8, id);
        Encoding.Unicode.GetBytes("Orbit Example \u00E9").CopyTo(xbe, 0x178 + 0x0C);
        Put32(xbe, 0x178 + 0xA0, 5); Put32(xbe, 0x178 + 0xAC, 3);
        Put32(xbe, 0x348 + 0x0C, 0x400); Put32(xbe, 0x348 + 0x10, 0x100); Put32(xbe, 0x348 + 0x14, Loaded + 0x3B8);
        Put32(xbe, 0x380 + 0x0C, 0x1000); Put32(xbe, 0x380 + 0x10, (uint)picture.Length); Put32(xbe, 0x380 + 0x14, Loaded + 0x3C0);
        ".text"u8.CopyTo(xbe.AsSpan(0x3B8)); "$$XTIMAGE"u8.CopyTo(xbe.AsSpan(0x3C0));
        picture.CopyTo(xbe, 0x1000);
        return xbe;
    }

    /// Sides as powers of two; the pixels start at 0x800, as in games.
    internal static byte[] Xpr(byte format, int powerX, int powerY, byte[] data)
    {
        var xpr = new byte[0x800 + data.Length];
        "XPR0"u8.CopyTo(xpr);
        Put32(xpr, 4, (uint)xpr.Length); Put32(xpr, 8, 0x800); Put16(xpr, 0x0C, 1); Put16(xpr, 0x0E, 4);
        xpr[0x19] = format; xpr[0x1A] = (byte)(powerX << 4); xpr[0x1B] = (byte)powerY;
        data.CopyTo(xpr, 0x800);
        return xpr;
    }
    static GamePicture Decode(byte[] xpr) => new XboxFormat().Read(Mem(Xbe(xpr)), "default.xbe")?.Icon;

    static void CheckProgram(Action<bool, string> check)
    {
        var format = new XboxFormat();
        byte[] png = Png(128, 128);
        var info = format.Read(Mem(Xbe([.. png, 1, 2, 3])), "default.xbe");
        check(info is { Console: "Xbox", Title: "Orbit Example \u00E9" } && Row(info, "Title ID") == "4D53FFF0 (MS-65520)" && Row(info, "Region") == "North America, Rest of World"
            && Row(info, "Version") == "3" && Row(info, "Publisher") == "Microsoft Game Studios (MS)", "Xbox: title, ID, region, version and publisher of a program");
        check(info?.Icon is { Width: 0 } icon && icon.Bgra.AsSpan().SequenceEqual(png), "Xbox: a title picture that is a PNG is handed over as it is, without what follows it");
        info = format.Read(Mem(Xbe(png, 0x5A5A0007)), "a.xbe");
        check(Row(info, "Title ID") == "5A5A0007 (ZZ-007)" && Row(info, "Publisher") == "ZZ", "Xbox: a publisher nobody knows is shown by its code");
        info = format.Read(Mem(Xbe(png, 0x00410007)), "a.xbe");
        check(Row(info, "Title ID") == @"00410007 (\x00A-007)" && Row(info, "Publisher") == null, "Xbox: letters that are none are written as numbers");
        check(format.Read(Mem(Xbe(png, 0)), "a.xbe") is { Title: not null } none && Row(none, "Title ID") == null, "Xbox: a program without an ID has no row for it");

        byte[] outside = Xbe(png);
        Put32(outside, 0x380 + 0x0C, 0xFFFFFF00);
        check(format.Read(Mem(outside), "a.xbe") is { Title: not null, Icon: null, Banner: null, Rows.Count: 4 }, "Xbox: a picture outside the file is missing, the text stays");
        byte[] cut = Xbe(png)[..0x1010];
        check(format.Read(Mem(cut), "a.xbe") is { Title: not null, Icon: null, Rows.Count: 4 }, "Xbox: a file cut off in its picture keeps the text");
        check(format.Read(Mem(Xbe(png)[..0x1A0]), "a.xbe") is { Console: "Xbox", Title: null, Rows.Count: 0 }, "Xbox: one cut off in its certificate is still an Xbox program");
        check(format.Read(Mem(Xbe(png)[..0x100]), "a.xbe") is null && format.Read(Mem(new byte[0x2000]), "a.xbe") is null, "Xbox: one cut off in its header, and another file of that name");
    }

    /// One color in each format, worked out by hand; it is the third pixel of the data: the third of the first line, or swizzled the first of the second.
    static void CheckPixels(Action<bool, string> check)
    {
        // 5 bits: 16 is 132 and 8 is 66 of 255; 6 bits: 32 is 130. 4 bits: 5, A, 3, C are 55, AA, 33, CC.
        (byte Format, int Bytes, uint Value, bool Swizzled, byte[] Bgra)[] samples =
        [
            (0x00, 1, 0x77, true, [0x77, 0x77, 0x77, 255]), (0x13, 1, 0x77, false, [0x77, 0x77, 0x77, 255]),
            (0x19, 1, 0x77, true, [0, 0, 0, 0x77]), (0x1F, 1, 0x77, false, [0, 0, 0, 0x77]),
            (0x1A, 2, 0x5A3C, true, [0x3C, 0x3C, 0x3C, 0x5A]), (0x20, 2, 0x5A3C, false, [0x3C, 0x3C, 0x3C, 0x5A]),
            (0x32, 2, 0x5A3C, true, [0x5A, 0x5A, 0x5A, 255]), (0x35, 2, 0x5A3C, false, [0x5A, 0x5A, 0x5A, 255]),
            (0x02, 2, 0xC208, true, [66, 132, 132, 255]), (0x10, 2, 0x4208, false, [66, 132, 132, 0]),
            (0x03, 2, 0x4208, true, [66, 132, 132, 255]), (0x1C, 2, 0x4208, false, [66, 132, 132, 255]),
            (0x05, 2, 0x8408, true, [66, 130, 132, 255]), (0x11, 2, 0x8408, false, [66, 130, 132, 255]),
            (0x04, 2, 0x5A3C, true, [0xCC, 0x33, 0xAA, 0x55]), (0x1D, 2, 0x5A3C, false, [0xCC, 0x33, 0xAA, 0x55]),
            (0x38, 2, 0x8411, true, [66, 132, 132, 255]), (0x3D, 2, 0x8410, false, [66, 132, 132, 0]),
            (0x39, 2, 0xA3C5, true, [0xCC, 0x33, 0xAA, 0x55]), (0x3E, 2, 0xA3C5, false, [0xCC, 0x33, 0xAA, 0x55]),
            (0x06, 4, 0x11223344, true, [0x44, 0x33, 0x22, 0x11]), (0x12, 4, 0x11223344, false, [0x44, 0x33, 0x22, 0x11]),
            (0x07, 4, 0x11223344, true, [0x44, 0x33, 0x22, 255]), (0x1E, 4, 0x11223344, false, [0x44, 0x33, 0x22, 255]),
            (0x3A, 4, 0x11223344, true, [0x22, 0x33, 0x44, 0x11]), (0x3F, 4, 0x11223344, false, [0x22, 0x33, 0x44, 0x11]),
            (0x3B, 4, 0x11223344, true, [0x11, 0x22, 0x33, 0x44]), (0x40, 4, 0x11223344, false, [0x11, 0x22, 0x33, 0x44]),
            (0x3C, 4, 0x11223344, true, [0x33, 0x22, 0x11, 0x44]), (0x41, 4, 0x11223344, false, [0x33, 0x22, 0x11, 0x44]),
        ];
        var wrong = new List<string>();
        foreach (var sample in samples)
        {
            var data = new byte[16 * sample.Bytes];
            for (int i = 0; i < sample.Bytes; i++) data[2 * sample.Bytes + i] = (byte)(sample.Value >> 8 * i);
            var picture = Decode(Xpr(sample.Format, 2, 2, data));
            var (x, y) = sample.Swizzled ? (0, 1) : (2, 0);
            if (picture is not { Width: 4, Height: 4 } || !Is(picture, x, y, sample.Bgra) || Is(picture, 2 - x, 1 - y, sample.Bgra)) wrong.Add($"{sample.Format:X2}");
        }
        check(wrong.Count == 0, "Xbox: every pixel format of a title picture (wrong: " + string.Join(", ", wrong) + ")");

        // the order of a swizzled 4 x 4 picture, and of one with a longer side, whose last bit has no partner
        int[] order = [0, 1, 4, 5, 2, 3, 6, 7, 8, 9, 12, 13, 10, 11, 14, 15];
        byte[] counted = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
        var square = Decode(Xpr(0x00, 2, 2, counted));
        check(square != null && Enumerable.Range(0, 16).All(i => square.Bgra[i * 4] == order[i] + 1), "Xbox: swizzled pixels in their places");
        var wide = Decode(Xpr(0x00, 3, 2, counted));
        check(wide is { Width: 8, Height: 4 } && Is(wide, 4, 0, 17, 17, 17, 255) && Is(wide, 0, 2, 9, 9, 9, 255) && Is(wide, 7, 3, 32, 32, 32, 255), "Xbox: swizzled, twice as wide as high");
        var tall = Decode(Xpr(0x00, 2, 3, counted));
        check(tall is { Width: 4, Height: 8 } && Is(tall, 0, 4, 17, 17, 17, 255) && Is(tall, 1, 0, 2, 2, 2, 255), "Xbox: swizzled, twice as high as wide");
    }

    static void CheckBlocks(Action<bool, string> check)
    {
        // red, blue and what is between them, one after another in the first line
        var one = Decode(Xpr(0x0C, 2, 2, [0x00, 0xF8, 0x1F, 0x00, 0xE4, 0, 0, 0]));
        check(Is(one, 0, 0, 0, 0, 255, 255) && Is(one, 1, 0, 255, 0, 0, 255) && Is(one, 2, 0, 85, 0, 170, 255) && Is(one, 3, 0, 170, 0, 85, 255) && Is(one, 3, 3, 0, 0, 255, 255), "Xbox: DXT1 with four colors");
        // the smaller color first: three colors and none
        one = Decode(Xpr(0x0C, 2, 2, [0x1F, 0x00, 0x00, 0xF8, 0xE4, 0, 0, 0]));
        check(Is(one, 0, 0, 255, 0, 0, 255) && Is(one, 2, 0, 127, 0, 127, 255) && Is(one, 3, 0, 0, 0, 0, 0), "Xbox: DXT1 with a transparent color");
        // the second of two blocks lies right of the first
        one = Decode(Xpr(0x0C, 3, 2, [0x00, 0xF8, 0x1F, 0x00, 0, 0, 0, 0, 0x00, 0xF8, 0x1F, 0x00, 0x55, 0x55, 0x55, 0x55]));
        check(Is(one, 3, 3, 0, 0, 255, 255) && Is(one, 4, 0, 255, 0, 0, 255) && Is(one, 7, 3, 255, 0, 0, 255), "Xbox: DXT1 blocks in their places");
        // transparency F, 8, 0, F; blue 8 of 31 (66) at 136 of 255 was 124 before it was darkened
        one = Decode(Xpr(0x0E, 2, 2, [0x8F, 0xF0, 0, 0, 0, 0, 0, 0, 0x00, 0xF8, 0x08, 0x00, 0xE4, 0, 0, 0]));
        check(Is(one, 0, 0, 0, 0, 255, 255) && Is(one, 1, 0, 124, 0, 0, 136) && one.Bgra[2 * 4 + 3] == 0 && Is(one, 3, 0, 44, 0, 85, 255) && Is(one, 0, 1, 0, 0, 255, 0), "Xbox: DXT2, its colors as they were before their transparency");
        // from 136 to 0 in eight steps: the first, the last, 116 and 19; codes 0, 1, 2, 7
        one = Decode(Xpr(0x0F, 2, 2, [136, 0, 0x88, 0x0E, 0, 0, 0, 0, 0x00, 0xF8, 0x08, 0x00, 0x55, 0x55, 0x55, 0x55]));
        check(Is(one, 0, 0, 124, 0, 0, 136) && one.Bgra[4 + 3] == 0 && Is(one, 2, 0, 145, 0, 0, 116) && Is(one, 3, 0, 255, 0, 0, 19), "Xbox: DXT4, eight steps of transparency");
        // from 0 to 255 in six steps, then none and full; codes 2, 5, 6, 7 are 51, 204, 0, 255
        one = Decode(Xpr(0x0F, 2, 2, [0, 255, 0xAA, 0x0F, 0, 0, 0, 0, 0x00, 0xF8, 0x08, 0x00, 0, 0, 0, 0]));
        check(one != null && one.Bgra[3] == 51 && one.Bgra[7] == 204 && one.Bgra[11] == 0 && one.Bgra[15] == 255, "Xbox: DXT4, six steps, none and full");
    }

    static void CheckPictureSizes(Action<bool, string> check)
    {
        var data = new byte[32 * 16 * 4];
        Put32(data, 33 * 4, 0xFF102030);
        byte[] other = Xpr(0x12, 0, 0, data);
        other[0x1E] = 0; other[0x1F] = 1;
        check(Decode(other) is { Width: 32, Height: 16 } picture && Is(picture, 1, 1, 0x30, 0x20, 0x10, 255), "Xbox: sides given in steps of 16");

        var format = new XboxFormat();
        var large = format.Read(Mem(Xbe(Xpr(0x0C, 10, 9, new byte[1024 * 512 / 2]))), "a.xbe");
        check(large is { Icon: null, Banner: { Width: 1024, Height: 512 } }, "Xbox: a picture too large for an icon is the wide one");
        bool Refused(byte[] xpr) => format.Read(Mem(Xbe(xpr)), "a.xbe") is { Title: not null, Icon: null, Banner: null, Rows.Count: 4 };
        byte[] vertices = Xpr(0x0C, 2, 2, new byte[8]), far = Xpr(0x0C, 2, 2, new byte[8]);
        Put16(vertices, 0x0E, 0); Put32(far, 8, 0xFFFFFFFF);
        byte[] uneven = Xpr(0x06, 0, 0, new byte[48 * 16 * 4]);
        uneven[0x1F] = 2;
        check(Refused(Xpr(0x0C, 11, 2, new byte[2048 * 4 / 2])) && Refused(Xpr(0x0C, 5, 5, new byte[100])) && Refused(Xpr(0x0B, 2, 2, new byte[64])) && Refused(Xpr(0xFF, 2, 2, new byte[64]))
            && Refused(vertices) && Refused(far) && Refused(uneven), "Xbox: too large, too short, an unread format, no texture, data outside, swizzled without powers of two: no picture, the text stays");
        byte[] broken = Png(16, 16);
        Put32Big(broken, 33, 0x7FFFFFFF);
        check(Refused(broken) && Refused(Png(2000, 1)) && Refused(Png(16, 16)[..40]), "Xbox: a PNG with a part longer than itself, too wide, and one cut off");
    }

    /// An entry of a folder on an Xbox disc; the places of the next ones count in 4 bytes.
    static void Entry(byte[] folder, int place, int left, int right, uint sector, uint size, string name, byte attributes = 0x80)
    {
        int at = place * 4;
        Put16(folder, at, left); Put16(folder, at + 2, right); Put32(folder, at + 4, sector); Put32(folder, at + 8, size);
        folder[at + 12] = attributes; folder[at + 13] = (byte)name.Length;
        Encoding.ASCII.GetBytes(name).CopyTo(folder, at + 14);
    }
    static byte[] Volume(uint rootSize = 2048)
    {
        var volume = new byte[2048];
        "MICROSOFT*XBOX*MEDIA"u8.CopyTo(volume); "MICROSOFT*XBOX*MEDIA"u8.CopyTo(volume.AsSpan(0x7EC));
        Put32(volume, 0x14, 40); Put32(volume, 0x18, rootSize);
        return volume;
    }
    /// Five entries; the program is right of the left one.
    static byte[] Folder(uint size, string program = "DEFAULT.xbe")
    {
        var folder = new byte[2048];
        folder.AsSpan().Fill(0xFF);
        Entry(folder, 0, 16, 32, 60, 2048, "maps", 0x10);
        Entry(folder, 16, 0, 48, 61, 100, "attract.bin");
        Entry(folder, 32, 0xFFFF, 64, 62, 100, "music.bin");
        Entry(folder, 48, 0, 0, 50, size, program);
        Entry(folder, 64, 0, 0, 63, 100, "video.bin");
        return folder;
    }
    static Sparse Disc(long start, byte[] folder, byte[] program, byte[] volume = null) =>
        new(start + (4 << 20), (start + 32 * 2048, volume ?? Volume()), (start + 40 * 2048, folder), (start + 50 * 2048, program));

    static void CheckDisc(Action<bool, string> check)
    {
        var format = new XboxFormat();
        byte[] png = Png(64, 64), xbe = Xbe(png);
        foreach (long start in new[] { 0L, 0x30600L * 2048, 0x1FB20L * 2048, 0x4100L * 2048 })
        {
            var disc = Disc(start, Folder((uint)xbe.Length), xbe);
            var info = GameFiles.Read(disc, "disc.iso");
            check(info is { Console: "Xbox", Title: "Orbit Example \u00E9", Icon.Width: 0 } && Row(info, "Publisher") == "Microsoft Game Studios (MS)" && disc.Asked < 256 * 1024, $"Xbox: a disc whose game starts at {start:N0}, for {disc.Asked:N0} bytes");
        }
        check(GameFiles.Read(Disc(0, Folder((uint)xbe.Length), xbe), "disc.xiso") is { Console: "Xbox", Title: not null }, "Xbox: .xiso");
        check(format.Read(Disc(0, Folder(500, "default.xex"), new byte[500]), "a.iso") is { Console: "Xbox 360", Title: null, Rows.Count: 0 }, "Xbox: a disc with only default.xex is one of the Xbox 360");
        check(format.Read(Disc(0, Folder(500), new byte[500]), "a.iso") is { Console: "Xbox", Title: null, Rows.Count: 0 }, "Xbox: a disc with a damaged program is still an Xbox disc");
        check(format.Read(Disc(0, Folder(500, "readme.txt"), xbe), "a.iso") is null, "Xbox: a disc without a program is no game");

        byte[] loop = Folder(500, "other.xbe"), self = Folder(500, "other.xbe"), named = Folder(500), far = Folder(500);
        Put16(loop, 48 * 4, 16); Put16(loop, 48 * 4 + 2, 32); Put16(loop, 64 * 4, 48);
        Put16(self, 48 * 4, 48); Put16(self, 48 * 4 + 2, 0xFFFE);
        named[48 * 4 + 12] = 0x10;
        Put32(far, 48 * 4 + 4, 0xFFFFFFFF);
        check(format.Read(Disc(0, loop, xbe), "a.iso") is null && format.Read(Disc(0, self, xbe), "a.iso") is null, "Xbox: a tree that leads back to itself ends");
        check(format.Read(Disc(0, named, xbe), "a.iso") is null && format.Read(Disc(0, far, xbe), "a.iso") is null, "Xbox: a folder by the program's name, and a program outside the disc");
        check(format.Read(Disc(0, Folder((uint)xbe.Length), xbe, Volume(0)), "a.iso") is null && format.Read(Disc(0, Folder((uint)xbe.Length), xbe, Volume(0xFFFFFFFF)), "a.iso") is { Title: not null }, "Xbox: a root folder without a size, and one of 4 GB of which only what can be reached is read");
        byte[] halfMagic = Volume();
        halfMagic[0x7EC] = 0;
        check(format.Read(Disc(0, Folder((uint)xbe.Length), xbe, halfMagic), "a.iso") is null, "Xbox: a volume without its closing magic");

        var iso = new byte[2048];
        iso[0] = 1; "CD001"u8.CopyTo(iso.AsSpan(1)); iso[6] = 1;
        var film = new Sparse(8L << 30, (16 * 2048, iso));
        check(format.Read(film, "film.iso") is null && film.Asked < 4096, $"Xbox: a disc that is no game costs {film.Asked} bytes");
    }

    /// version: of the description; from 2 on the pictures have 0x3D00 bytes each, before that 0x4000.
    internal static byte[] Package(string magic, uint type, uint version, byte[] titlePicture, byte[] ownPicture)
    {
        var package = new byte[0x971A];
        Encoding.ASCII.GetBytes(magic).CopyTo(package, 0);
        if (magic == "CON ") { package[0x1F] = 2; "01-02-10"u8.CopyTo(package.AsSpan(0x20)); package.AsSpan(0x28, 0x200).Fill(0x5A); }
        Put32Big(package, 0x344, type); Put32Big(package, 0x348, version); Put32Big(package, 0x354, 0x1234ABCD); Put32Big(package, 0x358, 0x21012304); Put32Big(package, 0x360, 0x5A5A0007);
        package[0x366] = 1; package[0x367] = 2;
        Encoding.BigEndianUnicode.GetBytes("Comet Example").CopyTo(package, 0x411);
        Encoding.BigEndianUnicode.GetBytes("Example Works").CopyTo(package, 0x1611);
        Encoding.BigEndianUnicode.GetBytes("Comet Series").CopyTo(package, 0x1691);
        ownPicture?.CopyTo(package, 0x171A);
        titlePicture?.CopyTo(package, 0x571A);
        return package;
    }
    static bool Shows(GameInfo info, byte[] png) => info?.Icon is { Width: 0 } icon && icon.Bgra.AsSpan().SequenceEqual(png);

    static void CheckPackage(Action<bool, string> check)
    {
        byte[] title = Png(64, 64), own = Png(32, 32);
        foreach (string magic in new[] { "LIVE", "PIRS", "CON " })
        {
            var file = new Sparse(5L << 30, (0, Package(magic, 0xD0000, 2, title, own)));
            var info = Xbox360Package.Read(file);
            check(info is { Console: "Xbox 360", Title: "Comet Example" } && Row(info, "Type") == "Arcade game" && Row(info, "Title ID") == "5A5A0007 (ZZ-0007)" && Row(info, "Media ID") == "1234ABCD"
                && Row(info, "Version") == "2.1.291.4" && Row(info, "Publisher") == "Example Works" && Row(info, "Disc") == "1/2" && Row(info, "Belongs to") == null, $"Xbox 360: a package signed {magic}");
            check(Shows(info, title) && file.Asked <= 64 * 1024, $"Xbox 360: the title's picture comes first, for {file.Asked:N0} bytes");
        }
        check(Shows(Xbox360Package.Read(Mem(Package("LIVE", 0x7000, 2, null, own))), own), "Xbox 360: without the title's picture the package's own is shown");
        byte[] broken = Png(64, 64);
        Put32Big(broken, 33, 0x01000000);
        check(Shows(Xbox360Package.Read(Mem(Package("LIVE", 0x7000, 2, broken, own))), own), "Xbox 360: also when the title's is damaged");
        check(Xbox360Package.Read(Mem(Package("LIVE", 0x7000, 2, null, null))) is { Title: "Comet Example", Icon: null, Rows.Count: 6 }, "Xbox 360: a package without pictures");

        // the older description leaves each picture 0x4000 bytes: this one needs more than the newer one's 0x3D00
        byte[] full = Png(64, 64, 0x3E00);
        check(full.Length is > 0x3D00 and <= 0x4000 && Shows(Xbox360Package.Read(Mem(Package("LIVE", 0x1000, 0, full, own))), full) && Shows(Xbox360Package.Read(Mem(Package("LIVE", 0x1000, 1, null, full))), full),
            "Xbox 360: the older description with its longer pictures");

        var addOn = Xbox360Package.Read(Mem(Package("LIVE", 2, 2, title, own)));
        check(addOn is { Title: "Comet Example" } && Row(addOn, "Type") == "Add-on" && Row(addOn, "Belongs to") == "Comet Series", "Xbox 360: an add-on names its game");
        byte[] unnamed = Package("LIVE", 0x7000, 2, title, own);
        unnamed.AsSpan(0x411, 128).Clear();
        check(Xbox360Package.Read(Mem(unnamed)) is { Title: "Comet Series" }, "Xbox 360: without a name of its own a package has its title's");
        Encoding.BigEndianUnicode.GetBytes("Kom\u00E4t").CopyTo(unnamed, 0x411 + 2 * 128);
        check(Xbox360Package.Read(Mem(unnamed)) is { Title: "Kom\u00E4t" }, "Xbox 360: a name in another language, with its own letters");
        // "é" as UTF-8 is C3 A9, which was taken for two western letters
        Encoding.BigEndianUnicode.GetBytes("Com\u00C3\u00A9te").CopyTo(unnamed, 0x411);
        check(Xbox360Package.Read(Mem(unnamed)) is { Title: "Com\u00E9te" }, "Xbox 360: a name packed with the wrong letters is put right");
    }

    static void CheckPackageRefused(Action<bool, string> check)
    {
        byte[] title = Png(64, 64), own = Png(32, 32);
        check(new uint[] { 0, 1, 3, 0x9000, 0x10000, 0x30000, 0x60000, 0x90000, 0xB0000, 0x100000, 0xFFFFFFFF }.All(type => Xbox360Package.Read(Mem(Package("CON ", type, 2, title, own))) is null),
            "Xbox 360: a saved game, a profile, a theme or a film is no game");
        byte[] package = Package("LIVE", 0xD0000, 2, title, own);
        check(Xbox360Package.Read(Mem(package[..0x1000])) is null && Xbox360Package.Read(Mem(package[..2])) is null && Xbox360Package.Read(Mem([])) is null, "Xbox 360: a package cut off in its description");
        check(Shows(Xbox360Package.Read(Mem(package[..0x5730])), own) && Xbox360Package.Read(Mem(package[..0x1720])) is { Title: "Comet Example", Icon: null, Rows.Count: 6 }, "Xbox 360: cut off in the first or in both pictures");
        byte[] cartridge = Package("LIVE", 0xD0000, 2, title, own), undated = Package("CON ", 0xD0000, 2, title, own);
        cartridge[0x180] = 1; undated[0x22] = 0;
        check(Xbox360Package.Read(Mem(cartridge)) is null && Xbox360Package.Read(Mem(undated)) is null && Xbox360Package.Read(Mem(new byte[0x971A])) is null, "Xbox 360: a cartridge that starts with the same letters, and another file");
        check(Xbox360Package.ContentFolder("000D0000") && Xbox360Package.ContentFolder("00007000") && Xbox360Package.ContentFolder("00000002") && Xbox360Package.ContentFolder("000d0000")
            && !Xbox360Package.ContentFolder("00000001") && !Xbox360Package.ContentFolder("D0000") && !Xbox360Package.ContentFolder("0x0D0000") && !Xbox360Package.ContentFolder(" 00D0000") && !Xbox360Package.ContentFolder("Pictures") && !Xbox360Package.ContentFolder(null),
            "Xbox 360: the folders the console keeps games in");
    }

    static byte[] Cartridge(int size, int headerAt, byte flags, byte bank, byte x, byte y)
    {
        var rom = new byte[size];
        rom[headerAt + 4] = flags; "TigerDMGC"u8.CopyTo(rom.AsSpan(headerAt + 5));
        rom[headerAt + 0x0E] = bank; rom[headerAt + 0x0F] = x; rom[headerAt + 0x10] = y;
        "Meteor Ex"u8.CopyTo(rom.AsSpan(headerAt + 0x11)); Put16(rom, headerAt + 0x1A, 0x00B7);
        return rom;
    }

    static void CheckGameCom(Action<bool, string> check)
    {
        var format = new GameCom();
        const byte White = 255;
        // size of the dump, bank in the header, where that bank is
        foreach (var (size, bank, at, what) in new[] { (512, 2, 0x8000, "a whole dump"), (768, 40, 0x60000, "a dump that lacks its first 256 KB"), (512, 40, 0x20000, "a dump shorter than its cartridge") })
        {
            // the icon at 64, 6 of the bank: a byte holds four pixels of a column, so its first line is the third pixel of a byte
            byte[] rom = Cartridge(size * 1024, 0x40000, 2, (byte)bank, 64, 6);
            rom[at + 64 * 64 + 1] = 0x04;      // 0, 0: light gray
            rom[at + 65 * 64 + 2] = 0x80;      // 1, 2: dark gray
            rom[at + 127 * 64 + 17] = 0x30;    // 63, 63: black
            var info = GameFiles.Read(Mem(rom), "orbit.bin");
            check(info is { Console: "Tiger game.com", Title: "Meteor Ex", Icon: { Width: 64, Height: 64 } } && Row(info, "Game ID") == "0x00B7", $"game.com: title, ID and icon of {what}");
            check(Is(info?.Icon, 0, 0, 0xC0, 0xC0, 0xC0, 255) && Is(info.Icon, 1, 2, 0x80, 0x80, 0x80, 255) && Is(info.Icon, 63, 63, 0, 0, 0, 255) && Is(info.Icon, 0, 1, White, White, White, 255) && Is(info.Icon, 1, 0, White, White, White, 255),
                $"game.com: the icon's pixels in {what}");
        }
        check(format.Read(Mem(Cartridge(0x10000, 0, 0, 1, 0, 0)), "a.tgc") is { Title: "Meteor Ex", Icon: null }, "game.com: a cartridge without an icon, its header at the start");
        check(format.Read(Mem(Cartridge(0x10000, 0, 2, 1, 193, 0)), "a.tgc") is { Title: not null, Icon: null } && format.Read(Mem(Cartridge(0x10000, 0, 2, 255, 0, 0)), "a.tgc") is { Title: not null, Icon: null }
            && format.Read(Mem(Cartridge(0x2000, 0, 2, 1, 0, 0)), "a.tgc") is { Title: not null, Icon: null } && format.Read(Mem(Cartridge(0x10000, 0, 2, 3, 192, 200)), "a.tgc") is { Title: not null, Icon: null }, "game.com: an icon outside its bank or the file is missing, the text stays");
        var noise = new byte[0x50000];
        new Random(15).NextBytes(noise);
        check(format.Read(Mem(noise), "a.bin") is null && format.Read(Mem(new byte[20]), "a.bin") is null && format.Read(Mem([]), "a.bin") is null, "game.com: another .bin is none");
    }

    static void CheckGameComPacked(Action<bool, string> check)
    {
        var format = new GameCom();
        // four pixels of all four greys, 768 bytes of black, 63 of light gray, 192 of white: 1,024
        byte[] packed = [0x1B, 0xC0, 0x00, 0x03, 0xFF, 0xFF, 0x55, 0xFF, 0x00, 0xFF, 0x00, 0xFF, 0x00, 0xC3, 0x00];
        byte[] Rom(byte bank, byte[] data, int size = 0x10000)
        {
            byte[] rom = Cartridge(size, 0, 2 | 8, bank, 1, 0x10);
            data.AsSpan(0, Math.Min(data.Length, size - 0x2110)).CopyTo(rom.AsSpan(0x2110));
            return rom;
        }
        foreach (byte bank in new byte[] { 1, 4 }) // 0x8110 is read 0x6000 earlier
        {
            var icon = format.Read(Mem(Rom(bank, packed)), "a.tgc")?.Icon;
            check(Is(icon, 0, 0, 255, 255, 255, 255) && Is(icon, 0, 1, 0xC0, 0xC0, 0xC0, 255) && Is(icon, 0, 2, 0x80, 0x80, 0x80, 255) && Is(icon, 0, 3, 0, 0, 0, 255) && Is(icon, 0, 4, 0, 0, 0, 255) && Is(icon, 47, 63, 0, 0, 0, 255)
                && Is(icon, 48, 3, 0, 0, 0, 255) && Is(icon, 48, 4, 0xC0, 0xC0, 0xC0, 255) && Is(icon, 51, 63, 0xC0, 0xC0, 0xC0, 255) && Is(icon, 52, 0, 255, 255, 255, 255), $"game.com: a packed icon in bank {bank}");
        }
        check(format.Read(Mem(Rom(1, [0xC0, 0xFF, 0xFF, 0x00])), "a.tgc") is { Title: "Meteor Ex", Icon: null }, "game.com: a packed icon that would run over is missing, the text stays");
        check(format.Read(Mem(Rom(1, [0x1B], 0x2111)), "a.tgc")?.Icon is { } half && Is(half, 0, 3, 0, 0, 0, 255) && Is(half, 63, 63, 255, 255, 255, 255), "game.com: what a short dump lacks of a packed icon is white");
        var idle = new byte[4096];
        for (int i = 0; i < idle.Length; i += 4) idle[i] = 0xC0; // runs of no bytes
        check(format.Read(Mem(Rom(1, idle)), "a.tgc") is { Title: not null, Icon: null }, "game.com: runs of nothing end with the data");
    }

    /// Every number of the headers made as large as it can be, and every sample cut at many places.
    static void CheckHostile(Action<bool, string> check)
    {
        byte[] png = Png(16, 16), xbe = Xbe(Xpr(0x0C, 3, 3, new byte[32]));
        byte[] volume = Volume(), folder = Folder((uint)xbe.Length), package = Package("LIVE", 2, 2, png, png), rom = Cartridge(0x4000, 0, 2 | 8, 0, 1, 0x10);
        var disc = new byte[50 * 2048 + xbe.Length];
        volume.CopyTo(disc, 32 * 2048); folder.CopyTo(disc, 40 * 2048); xbe.CopyTo(disc, 50 * 2048);
        var xbox = new XboxFormat(); var tiger = new GameCom();
        (string Name, byte[] File, int From, int Count, Func<GameBytes, GameInfo> Read)[] samples =
        [
            ("program", xbe, 0, 0x400, f => xbox.Read(f, "a.xbe")), ("picture", xbe, 0x1000, 0x20, f => xbox.Read(f, "a.xbe")),
            ("volume", disc, 32 * 2048, 0x20, f => xbox.Read(f, "a.iso")), ("folder", disc, 40 * 2048, 0x140, f => xbox.Read(f, "a.iso")),
            ("package", package, 0, 0x400, Xbox360Package.Read), ("package's picture", package, 0x571A, png.Length, Xbox360Package.Read),
            ("cartridge", rom, 0, 0x20, f => tiger.Read(f, "a.tgc")), ("cartridge's icon", rom, 0x110, 0x20, f => tiger.Read(f, "a.tgc")),
        ];
        var failed = new List<string>();
        foreach (var (name, file, from, count, read) in samples)
        {
            void Try(byte[] bytes, string how)
            {
                try { read(Mem(bytes)); }
                catch (InvalidDataException) { }
                catch (Exception ex) { failed.Add($"{name}, {how}: {ex.GetType().Name}"); }
            }
            check(read(Mem(file)) is not null, $"GAME-07: the {name} reads before it is damaged");
            foreach (byte value in new byte[] { 0xFF, 0x7F, 0x00 })
                for (int at = from; at < from + count; at++)
                {
                    int length = Math.Min(at % 2 == 0 ? 4 : 1, file.Length - at);
                    var damaged = (byte[])file.Clone();
                    damaged.AsSpan(at, length).Fill(value);
                    Try(damaged, $"{length} x {value:X2} at {at:X}");
                }
            for (int length = 0; length < file.Length; length += 1 + length / 40) Try(file[..length], $"cut at {length:X}");
        }
        check(failed.Count == 0, $"GAME-07: damaged and cut files of the Xbox, the Xbox 360 and the game.com end quietly ({failed.Count}: {string.Join("; ", failed.Take(8))})");
    }
}
#endif
