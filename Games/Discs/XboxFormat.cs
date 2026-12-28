// GAME-15, GAME-07 (docs/GAMES-PICTURES.md): Microsoft Xbox programs (.xbe) and discs (.iso, .xiso).
// Ported from rom-properties v2.9 (Console/Xbox_XBE.cpp, xbox_xbe_structs.h, Console/XboxDisc.cpp).
using System.Text;

namespace FileExplorer.Games;

internal sealed class XboxFormat : IGameFormat
{
    const int HeaderSize = 0x178, SectionSize = 0x38;
    /// The sections are described in here; the reference looks no further either.
    const int HeadSize = 64 * 1024;

    public string[] Extensions { get; } = [".xbe", ".iso", ".xiso"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file is null) return null;
        if (Program(file) is { } program) return program;
        if (XboxFiles.TryOpen(DiscImages.Open(file)) is not { } disc) return null;
        // The program may be damaged; what the disc is stays certain.
        if (disc.Open("default.xbe") is { } xbe) return Program(xbe) ?? new GameInfo("Xbox");
        return disc.Open("default.xex") is null ? null : new GameInfo("Xbox 360");
    }

    static GameInfo Program(GameBytes xbe)
    {
        byte[] header = xbe.Take(0, HeaderSize);
        if (header is null || !header.AsSpan(0, 4).SequenceEqual("XBEH"u8)) return null;
        // Places are those in memory, where the file is loaded as it is.
        uint loadedAt = GameText.U32(header, 0x104);
        long certificateAt = (long)GameText.U32(header, 0x118) - loadedAt;
        byte[] certificate = certificateAt > 0 ? xbe.Take(certificateAt, 0xB0) : null;

        var picture = GameBytes.Optional(() => Picture(xbe, header, loadedAt));
        if (certificate is null) return new GameInfo("Xbox") { Icon = picture?.Icon, Banner = picture?.Banner };

        uint id = GameText.U32(certificate, 8), version = GameText.U32(certificate, 0xAC);
        char first = (char)(id >> 24), second = (char)(id >> 16 & 255);
        return new GameInfo("Xbox", GameText.Clean(certificate.AsSpan(0x0C, 80), Encoding.Unicode)) { Icon = picture?.Icon, Banner = picture?.Banner }
            .With("Title ID", id == 0 ? null : $"{id:X8} ({XboxPublishers.Letters(first, second)}-{id & 0xFFFF:D3})")
            .With("Region", Region(GameText.U32(certificate, 0xA0)))
            .With("Version", version == 0 ? null : version.ToString())
            .With("Publisher", XboxPublishers.Named(first, second));
    }

    static string Region(uint flags)
    {
        var names = new List<string>(4);
        if ((flags & 1) != 0) names.Add("North America");
        if ((flags & 2) != 0) names.Add("Japan");
        if ((flags & 4) != 0) names.Add("Rest of World");
        if ((flags & 0x80000000) != 0) names.Add("Manufacturing");
        return string.Join(", ", names);
    }

    static TitlePicture Picture(GameBytes xbe, byte[] header, uint loadedAt)
    {
        long table = (long)GameText.U32(header, 0x120) - loadedAt;
        byte[] head = xbe.Take(0, (int)Math.Min(HeadSize, xbe.Length));
        if (head is null || table <= 0 || table > head.Length - SectionSize) return null;
        long count = Math.Min(GameText.U32(header, 0x11C), (head.Length - table) / SectionSize);
        ReadOnlySpan<byte> wanted = "$$XTIMAGE\0"u8;
        for (int i = 0; i < count; i++)
        {
            var section = head.AsSpan((int)table + i * SectionSize, SectionSize);
            long nameAt = (long)GameText.U32(section, 0x14) - loadedAt;
            if (nameAt <= 0) continue;
            var name = nameAt <= head.Length - wanted.Length ? head.AsSpan((int)nameAt, wanted.Length) : xbe.Take(nameAt, wanted.Length);
            if (!name.SequenceEqual(wanted)) continue;
            // these two are places in the file
            long at = GameText.U32(section, 0x0C), size = GameText.U32(section, 0x10);
            return at + size > xbe.Length ? null : Picture(xbe.Part(at, size));
        }
        return null;
    }

    static TitlePicture Picture(GameBytes section)
    {
        byte[] start = section.Take(0, 8);
        if (start is null) return null;
        if (XprPicture.Is(start)) return XprPicture.Read(section) is { } picture ? TitlePicture.Of(picture, (uint)picture.Width, (uint)picture.Height) : null;
        // a few games have a PNG in its place
        if (!TitlePicture.IsPng(start) || section.Length > TitlePicture.MostBytes) return null;
        var png = new byte[(int)section.Length];
        return section.Read(0, png) == png.Length ? TitlePicture.Png(png) : null;
    }
}
