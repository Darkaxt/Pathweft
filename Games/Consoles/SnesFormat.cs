// GAME-03 (docs/GAMES.md): Super Nintendo / Super Famicom / Satellaview (.sfc, .smc, .bs).
// Ported from rom-properties v2.9: src/libromdata/Console/SNES.cpp, snes_structs.h.
namespace FileExplorer.Games;

internal sealed class SnesFormat : IGameFormat
{
    const int HeaderSize = 80;

    public string[] Extensions { get; } = [".sfc", ".smc", ".bs"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file.Length < 0x8000) return null;

        long copier = (file.Length & 0x3FF) == 512 ? 512 : 0;
        var best = FindBestHeader(file, copier);
        if (best is null && copier != 0)
            best = FindBestHeader(file, 0);
        if (best is null) return null;

        return best.Value.IsBsx
            ? BuildBsxInfo(file, best.Value.Header)
            : BuildSnesInfo(file, best.Value.Header);
    }

    readonly record struct Candidate(byte[] Header, bool IsBsx, int Score);

    static Candidate? FindBestHeader(GameBytes file, long copier)
    {
        Candidate? best = null;
        (long Offset, bool IsHiRom, bool IsExHiRom)[] places =
        [
            (copier + 0x7FB0, false, false),
            (copier + 0xFFB0, true, false),
            (copier + 0x40FFB0, true, true)
        ];

        foreach (var (offset, isHiRom, isExHiRom) in places)
        {
            byte[] h = file.Take(offset, HeaderSize);
            if (h is null) continue;

            int snesScore = ScoreSnesHeader(h, isHiRom, isExHiRom);
            if (snesScore > 0 && (best is null || snesScore > best.Value.Score))
                best = new Candidate(h, false, snesScore);

            if (!isExHiRom)
            {
                int bsxScore = ScoreBsxHeader(h, isHiRom, (file.Length - copier) % 0x20000 == 0);
                if (bsxScore > 0 && (best is null || bsxScore > best.Value.Score))
                    best = new Candidate(h, true, bsxScore);
            }
        }

        return best;
    }

    static int ScoreSnesHeader(byte[] h, bool isHiRom, bool isExHiRom)
    {
        byte mapping = h[0x25];
        if (!IsValidSnesMapping(mapping, isHiRom, isExHiRom)) return 0;

        ushort comp = GameText.U16(h, 0x2C);
        ushort sum = GameText.U16(h, 0x2E);
        bool sumOk = (ushort)(sum ^ 0xFFFF) == comp;
        bool sumZero = sum == 0 && comp == 0;
        if (!sumOk && !sumZero) return 0;

        if (h[0x2A] == 0x33)
        {
            if (!ValidExtField(h[0], h[1])) return 0;
        }

        int score = sumOk ? 4 : 1;
        if ((mapping & 0x20) != 0) score += 2;
        if (GameText.Ascii(h.AsSpan(0x10, 21)) is not null) score += 1;
        return score;
    }

    static bool IsValidSnesMapping(byte mapping, bool isHiRom, bool isExHiRom) => mapping switch
    {
        0x20 or 0x22 or 0x23 or 0x30 or 0x32 => !isHiRom && !isExHiRom,
        0x21 or 0x31 or 0x3A => isHiRom && !isExHiRom,
        0x25 or 0x35 => isExHiRom,
        _ => false
    };

    /// wholeMemory: a dump of the memory pack; without a valid checksum only such a file counts, .bs is also a type of source code.
    static int ScoreBsxHeader(byte[] h, bool isHiRom, bool wholeMemory)
    {
        if (h[0x10] == 0 || h[0x10] == (byte)' ') return 0;
        byte mapping = h[0x28];
        bool mapOk = mapping switch
        {
            0x20 or 0x22 or 0x23 or 0x30 => !isHiRom,
            0x21 or 0x31 => isHiRom,
            _ => false
        };
        if (!mapOk) return 0;

        byte oldPub = h[0x2A];
        if (oldPub != 0x33 && oldPub != 0x00 && oldPub != 0xFF) return 0;

        ushort comp = GameText.U16(h, 0x2C);
        ushort sum = GameText.U16(h, 0x2E);
        return (ushort)(sum ^ 0xFFFF) == comp ? 5 : wholeMemory ? 2 : 0;
    }

    static bool ValidExtField(byte a, byte b) =>
        (a == 0 && b == 0) || (ConsoleUtil.IsAlphaNumByte(a) && ConsoleUtil.IsAlphaNumByte(b));

    static GameInfo BuildSnesInfo(GameBytes file, byte[] h)
    {
        byte dest = h[0x29];
        bool sjis = dest == 0x00 || dest == 0x0D;
        string title = GameText.Clean(h.AsSpan(0x10, 21), sjis ? GameText.ShiftJis : GameText.Western);

        string productCode = null;
        string publisher;
        if (h[0x2A] == 0x33)
        {
            string pubCode = GameText.Ascii(h.AsSpan(0x00, 2));
            publisher = GameTables.NintendoPublisher(pubCode);
            productCode = ReadGameCode(h.AsSpan(0x02, 4));
        }
        else
        {
            publisher = GameTables.NintendoOldPublisher(h[0x2A]);
        }

        string region = DestinationName(dest);
        string console = dest == 0x00 ? "Super Famicom" : "Super Nintendo Entertainment System";

        return new GameInfo(console, title)
            .With("Product code", productCode)
            .With("Publisher", publisher)
            .With("Region", region)
            .With("Version", $"1.{h[0x2B]}");
    }

    static GameInfo BuildBsxInfo(GameBytes file, byte[] h)
    {
        string title = GameText.Clean(h.AsSpan(0x10, 16), GameText.ShiftJis);
        string publisher = h[0x2B] != 0x01
            ? GameTables.NintendoPublisher(GameText.Ascii(h.AsSpan(0x00, 2)))
            : null;

        return new GameInfo("Satellaview BS-X", title)
            .With("Publisher", publisher)
            .With("Region", "Japan");
    }

    static string ReadGameCode(ReadOnlySpan<byte> id4)
    {
        if (id4[0] == 0 && id4[1] == 0 && id4[2] == 0 && id4[3] == 0) return null;
        for (int i = 0; i < 4; i++)
        {
            if (ConsoleUtil.IsAlphaNumByte(id4[i])) continue;
            if (i >= 2 && (id4[i] == (byte)' ' || id4[i] == 0)) continue;
            return null;
        }
        return GameText.Ascii(id4);
    }

    static string DestinationName(byte code) => code switch
    {
        0x00 => "Japan",
        0x01 => "North America",
        0x02 => "Europe",
        0x03 => "Scandinavia",
        0x06 => "France",
        0x07 => "Netherlands",
        0x08 => "Spain",
        0x09 => "Germany",
        0x0A => "Italy",
        0x0B => "China",
        0x0D => "South Korea",
        0x0E => "All",
        0x0F => "Canada",
        0x10 => "Brazil",
        0x11 => "Australia",
        _ => $"0x{code:X2}"
    };
}
