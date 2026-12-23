// GAME-03 (docs/GAMES.md): Sega Master System and Game Gear (.sms, .gg).
// Ported from rom-properties v2.9: src/libromdata/Console/Sega8Bit.cpp, sega8_structs.h.
namespace FileExplorer.Games;

internal sealed class Sega8BitFormat : IGameFormat
{
    static readonly byte[] TmrSega = "TMR SEGA"u8.ToArray();
    static readonly byte[] SdscMagic = "SDSC"u8.ToArray();

    public string[] Extensions { get; } = [".sms", ".gg"];

    public GameInfo Read(GameBytes file, string name)
    {
        long copier = (file.Length & 0x3FF) == 512 ? 512 : 0;
        if (!FindHeader(file, copier, out byte[] h, out long baseOffset))
        {
            if (copier == 0 || !FindHeader(file, 0, out h, out baseOffset))
                return null;
        }

        byte regSize = h[15];
        int regCode = regSize >> 4;
        (string console, string region) = regCode switch
        {
            3 => ("Sega Master System", "Japan"),
            4 => ("Sega Master System", "Export"),
            5 => ("Sega Game Gear", "Japan"),
            6 => ("Sega Game Gear", "Export"),
            7 => ("Sega Game Gear", "International"),
            _ => (name.EndsWith(".gg", StringComparison.OrdinalIgnoreCase) ? "Sega Game Gear" : "Sega Master System", $"0x{regCode:X}")
        };

        int hiDigit = h[14] >> 4;
        string productCode = (hiDigit > 0 ? hiDigit.ToString() : "") + $"{h[13]:X2}{h[12]:X2}";
        string version = $"1.{h[14] & 0x0F}";

        string title = null, publisher = null;
        byte[] sdsc = file.Take(baseOffset + 0x7FE0, 16);
        if (sdsc is not null && sdsc.AsSpan(0, 4).SequenceEqual(SdscMagic))
        {
            title = ReadSdscString(file, baseOffset, GameText.U16(sdsc, 12));
            publisher = ReadSdscString(file, baseOffset, GameText.U16(sdsc, 10));
        }

        return new GameInfo(console, title)
            .With("Product code", productCode)
            .With("Publisher", publisher)
            .With("Region", region)
            .With("Version", version);
    }

    static bool FindHeader(GameBytes file, long baseOffset, out byte[] header, out long foundBase)
    {
        long[] offsets = [0x7FF0, 0x3FF0, 0x1FF0];
        foreach (long off in offsets)
        {
            byte[] h = file.Take(baseOffset + off, 16);
            if (h is not null && h.AsSpan(0, 8).SequenceEqual(TmrSega))
            {
                header = h;
                foundBase = baseOffset;
                return true;
            }
        }
        header = null;
        foundBase = 0;
        return false;
    }

    static string ReadSdscString(GameBytes file, long baseOffset, ushort ptr)
    {
        if (ptr == 0 || ptr == 0xFFFF) return null;
        byte[] buf = file.Take(baseOffset + ptr, (int)Math.Min(128, Math.Max(0, file.Length - (baseOffset + ptr))));
        return buf is null ? null : GameText.Ascii(buf);
    }
}
