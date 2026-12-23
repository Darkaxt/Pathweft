// GAME-03 (docs/GAMES.md): Sega Mega Drive, Genesis, 32X, Pico (.md, .gen, .smd, .32x, .pco, .bin).
// Ported from rom-properties v2.9: src/libromdata/Console/MegaDrive.cpp, MegaDriveRegions.cpp, md_structs.h.
namespace FileExplorer.Games;

internal sealed class MegaDriveFormat : IGameFormat
{
    const int SmdHeaderSize = 512;
    const int SmdBlockSize = 16384;

    public string[] Extensions { get; } = [".md", ".gen", ".smd", ".32x", ".pco", ".bin"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file.Take(0, 14)?.AsSpan().SequenceEqual("SEGADISCSYSTEM"u8) == true) return null; // a Mega-CD disc: its own reader
        byte[] header = ReadHeader(file, out bool isSmd);
        if (header is null) return null;

        string system = GameText.Ascii(header.AsSpan(0x00, 16));
        if (system is null || !HasSegaMark(system)) return null;

        string console = DetectConsole(system);
        string titleExport = GameText.Clean(header.AsSpan(0x50, 48), GameText.Western);
        string titleDomestic = GameText.Clean(header.AsSpan(0x20, 48), GameText.ShiftJis);
        string title = titleExport ?? titleDomestic;

        string serial = GameText.Ascii(header.AsSpan(0x80, 14));
        string copyright = GameText.Ascii(header.AsSpan(0x10, 16));
        string publisher = copyright is not null && copyright.StartsWith("(C)SEGA", StringComparison.OrdinalIgnoreCase)
            ? "Sega"
            : copyright;

        uint regionMask = ParseRegionCodes(header.AsSpan(0xF0, 16));
        string region = FormatRegion(regionMask);

        var info = new GameInfo(console, title)
            .With("Product code", serial)
            .With("Publisher", publisher)
            .With("Region", region);

        if (isSmd) info.With("Format", "Super Magic Drive (SMD)");
        return info;
    }

    static byte[] ReadHeader(GameBytes file, out bool isSmd)
    {
        isSmd = false;
        if (file.Length >= SmdHeaderSize + SmdBlockSize)
        {
            byte[] smdHead = file.Take(0, 16);
            if (smdHead is not null && smdHead[8] == 0xAA && smdHead[9] == 0xBB && smdHead[10] == 0x06)
            {
                byte[] block = file.Take(SmdHeaderSize, SmdBlockSize);
                if (block is not null)
                {
                    byte[] decoded = DecodeSmdBlock(block);
                    isSmd = true;
                    return decoded.AsSpan(0x100, 256).ToArray();
                }
            }
        }

        return file.Take(0x100, 256);
    }

    static byte[] DecodeSmdBlock(byte[] smd)
    {
        const int half = SmdBlockSize / 2;
        byte[] bin = new byte[SmdBlockSize];
        for (int i = 0; i < half; i++)
        {
            bin[i * 2 + 1] = smd[i];
            bin[i * 2] = smd[half + i];
        }
        return bin;
    }

    static bool HasSegaMark(string system) =>
        system.StartsWith("SEGA", StringComparison.Ordinal) ||
        system.StartsWith("SEGA", StringComparison.OrdinalIgnoreCase) && system.Contains("MEGA", StringComparison.OrdinalIgnoreCase);

    static string DetectConsole(string system)
    {
        if (system.Contains("32X", StringComparison.OrdinalIgnoreCase)) return "Sega 32X";
        if (system.Contains("PICO", StringComparison.OrdinalIgnoreCase)) return "Sega Pico";
        if (system.Contains("GENESIS", StringComparison.OrdinalIgnoreCase)) return "Sega Genesis";
        return "Sega Mega Drive";
    }

    static uint ParseRegionCodes(ReadOnlySpan<byte> codes)
    {
        for (int i = 0; i < codes.Length; i++)
            if ((codes[i] & 0x80) != 0) return 0;

        uint ret = 0;
        byte c0 = codes[0], c1 = codes[1];
        if (ConsoleUtil.IsAlphaNumByte(c0) && (c1 == 0 || c1 == (byte)' '))
        {
            char ch = char.ToUpperInvariant((char)c0);
            if (ch >= '0' && ch <= '9') ret = (uint)(ch - '0');
            else if (ch == 'E') ret = 8;
            else if (ch >= 'A' && ch <= 'F') ret = (uint)(ch - 'A' + 10);
            else if (ch == 'W') ret = 1 | 2 | 4 | 8;
        }
        else if ((c0 == (byte)'8' || c0 == (byte)'E') && (codes[2] == 0 || codes[2] == (byte)' '))
        {
            ret = 8;
        }
        else if (c0 < 16)
        {
            ret = c0;
        }

        if (ret != 0) return ret;

        string s = GameText.Ascii(codes) ?? "";
        if (s.StartsWith("EUR", StringComparison.OrdinalIgnoreCase)) return 8;
        if (s.StartsWith("USA", StringComparison.OrdinalIgnoreCase)) return 4;
        if (s.StartsWith("JPN", StringComparison.OrdinalIgnoreCase) || s.StartsWith("JAP", StringComparison.OrdinalIgnoreCase))
            return 1 | 2;

        for (int i = 0; i < codes.Length; i++)
        {
            if (i >= 3 && (codes[i] == 0 || codes[i] == (byte)' ')) break;
            switch ((char)codes[i])
            {
                case 'J' or 'K': ret |= 1 | 2; break;
                case 'U': ret |= 4; break;
                case 'E' or 'G' or 'S': ret |= 8; break;
            }
        }
        return ret;
    }

    static string FormatRegion(uint mask)
    {
        if (mask == 0) return null;
        if ((mask & 0x0F) == 0x0F) return "Worldwide";
        var parts = new List<string>(4);
        if ((mask & 1) != 0) parts.Add("Japan");
        if ((mask & 2) != 0 && (mask & 1) == 0) parts.Add("Asia");
        if ((mask & 4) != 0) parts.Add("USA");
        if ((mask & 8) != 0) parts.Add("Europe");
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }
}
