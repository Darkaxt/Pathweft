// Ported from rom-properties v2.9: Handheld/NintendoDS.cpp, NintendoDS_BNR.cpp, nds_structs.h,
// librptexture/decoder/ImageDecoder_NDS.cpp.
using System.Text;

namespace FileExplorer.Games;

internal sealed class NintendoDS : IGameFormat
{
    static readonly byte[] LogoSlot1 =
    [
        0x24, 0xFF, 0xAE, 0x51, 0x69, 0x9A, 0xA2, 0x21,
        0x3D, 0x84, 0x82, 0x0A, 0x84, 0xE4, 0x09, 0xAD
    ];

    static readonly byte[] LogoSlot2 =
    [
        0xC8, 0x60, 0x4F, 0xE2, 0x01, 0x70, 0x8F, 0xE2,
        0x17, 0xFF, 0x2F, 0xE1, 0x12, 0x4F, 0x11, 0x48
    ];

    static readonly string[] LangNames =
    [
        "Japanese", "English", "French", "German", "Italian", "Spanish",
        "Simplified Chinese", "Korean"
    ];

    public string[] Extensions { get; } = [".nds", ".dsi", ".srl"];

    public GameInfo Read(GameBytes file, string name)
    {
        var hdr = file.Take(0, 0x240);
        if (hdr is null) return null;

        bool slot1 = hdr.AsSpan(0xC0, 16).SequenceEqual(LogoSlot1) && GameText.U16(hdr, 0x15C) == 0xCF56;
        bool slot2 = !slot1 && hdr.AsSpan(0xC0, 16).SequenceEqual(LogoSlot2) && GameText.U16(hdr, 0x15C) == 0x9E1A;
        uint cc13 = GameText.U32(hdr, 0x60);
        uint ccBF = GameText.U32(hdr, 0x64);
        bool ntrboot = !slot1 && !slot2 &&
            ((cc13 == 0x00586000 && ccBF == 0x001808F8) || (cc13 == 0x00416657 && ccBF == 0x081808F8));
        if (!slot1 && !slot2 && !ntrboot) return null;

        byte unitCode = hdr[0x12];
        bool isDsi = slot1 && (unitCode == 2 || unitCode == 3);
        string console = unitCode == 3 ? "Nintendo DSi" : (isDsi ? "Nintendo DS / DSi" : "Nintendo DS");

        string headerTitle = GameText.Ascii(hdr.AsSpan(0, 12));
        string gameCode = GameText.Ascii(hdr.AsSpan(0x0C, 4));
        string company = GameText.Ascii(hdr.AsSpan(0x10, 2));
        byte ndsRegion = hdr[0x1D];
        byte romVer = hdr[0x1E];
        uint iconOffset = GameText.U32(hdr, 0x68);

        string title = null, languages = null;
        GamePicture icon = null;
        if (iconOffset >= 0x200 && iconOffset < file.Length)
            ReadBanner(file, iconOffset, out title, out languages, out icon);

        string region = isDsi ? FormatDsiRegion(GameText.U32(hdr, 0x1B0)) : null;
        region ??= ndsRegion switch
        {
            0x40 => "South Korea",
            0x80 => "China",
            _ => gameCode is { Length: 4 } ? GameTables.NintendoRegionFromGameCode(gameCode[3]) : null
        };

        ulong? titleId = isDsi ? GameText.U64(hdr, 0x230) : null;
        if (titleId == 0) titleId = null;

        var info = new GameInfo(console, title ?? headerTitle) { Icon = icon };
        return info
            .With("Product code", gameCode)
            .With("Title ID", titleId is ulong tid ? $"{tid:X16}" : null)
            .With("Region", region)
            .With("Version", $"v{romVer}")
            .With("Publisher", GameTables.NintendoPublisher(company))
            .With("Languages", languages);
    }

    static void ReadBanner(GameBytes file, long at, out string title, out string languages, out GamePicture icon)
    {
        title = null;
        languages = null;
        icon = null;
        var verBytes = file.Take(at, 2);
        if (verBytes is null) return;
        ushort ver = GameText.U16(verBytes, 0);
        int maxLang = ver >= 0x0003 ? 8 : (ver >= 0x0002 ? 7 : 6);
        int need = 0x240 + maxLang * 256;
        var data = file.Take(at, need);
        if (data is null) return;

        int[] order = [1, 0, 2, 3, 4, 5, 6, 7];
        foreach (int lang in order)
        {
            if (lang >= maxLang) continue;
            string t = GameText.Clean(data.AsSpan(0x240 + lang * 256, 256), Encoding.Unicode);
            if (t is not null) { title = t; break; }
        }

        var langs = new List<string>(maxLang);
        for (int i = 0; i < maxLang; i++)
        {
            if (GameText.Clean(data.AsSpan(0x240 + i * 256, 256), Encoding.Unicode) is not null)
                langs.Add(LangNames[i]);
        }
        if (langs.Count > 0) languages = string.Join(", ", langs);

        icon = DecodeIcon32(data.AsSpan(0x20, 0x200), data.AsSpan(0x220, 0x20));
    }

    internal static GamePicture DecodeIcon32(ReadOnlySpan<byte> tiles, ReadOnlySpan<byte> palBytes)
    {
        var palette = new uint[16];
        palette[0] = 0; // Color 0 is always transparent.
        for (int i = 1; i < 16; i++)
        {
            ushort c = GameText.U16(palBytes, i * 2);
            int r5 = c & 0x1F;
            int g5 = (c >> 5) & 0x1F;
            int b5 = (c >> 10) & 0x1F;
            byte r = (byte)((r5 << 3) | (r5 >> 2));
            byte g = (byte)((g5 << 3) | (g5 >> 2));
            byte b = (byte)((b5 << 3) | (b5 >> 2));
            palette[i] = (uint)(b | (g << 8) | (r << 16) | (255 << 24));
        }

        const int w = 32, h = 32;
        var bgra = new byte[w * h * 4];
        int src = 0;
        for (int ty = 0; ty < 4; ty++)
        {
            for (int tx = 0; tx < 4; tx++)
            {
                for (int py = 0; py < 8; py++)
                {
                    int y = ty * 8 + py;
                    for (int px = 0; px < 8; px += 2)
                    {
                        byte b = tiles[src++];
                        WritePixel(bgra, (y * w + tx * 8 + px) * 4, palette[b & 0x0F]);
                        WritePixel(bgra, (y * w + tx * 8 + px + 1) * 4, palette[b >> 4]);
                    }
                }
            }
        }
        return new GamePicture(w, h, bgra);
    }

    static void WritePixel(byte[] bgra, int dst, uint packed)
    {
        bgra[dst + 0] = (byte)(packed & 0xFF);
        bgra[dst + 1] = (byte)((packed >> 8) & 0xFF);
        bgra[dst + 2] = (byte)((packed >> 16) & 0xFF);
        bgra[dst + 3] = (byte)((packed >> 24) & 0xFF);
    }

    static string FormatDsiRegion(uint bits)
    {
        if (bits == 0) return null;
        if ((bits & 0x3F) == 0x3F) return "Region-Free";
        var parts = new List<string>(6);
        if ((bits & (1u << 0)) != 0) parts.Add("Japan");
        if ((bits & (1u << 1)) != 0) parts.Add("USA");
        if ((bits & (1u << 2)) != 0) parts.Add("Europe");
        if ((bits & (1u << 3)) != 0) parts.Add("Australia");
        if ((bits & (1u << 4)) != 0) parts.Add("China");
        if ((bits & (1u << 5)) != 0) parts.Add("South Korea");
        return parts.Count > 0 ? string.Join(", ", parts) : null;
    }
}
