// Ported from rom-properties v2.9: Handheld/DMG.cpp, dmg_structs.h.
namespace FileExplorer.Games;

internal sealed class GameBoy : IGameFormat
{
    static readonly byte[] NintendoLogoTop =
    [
        0xCE, 0xED, 0x66, 0x66, 0xCC, 0x0D, 0x00, 0x0B,
        0x03, 0x73, 0x00, 0x83, 0x00, 0x0C, 0x00, 0x0D,
        0x00, 0x08, 0x11, 0x1F, 0x88, 0x89, 0x00, 0x0E
    ];

    static readonly byte[] AnalogueLogoTop =
    [
        0x01, 0x10, 0xCE, 0xEF, 0x00, 0x00, 0x44, 0xAA,
        0x00, 0x74, 0x00, 0x18, 0x11, 0x95, 0x00, 0x34,
        0x00, 0x1A, 0x00, 0xD5, 0x00, 0x22, 0x00, 0x69
    ];

    public string[] Extensions { get; } = [".gb", ".gbc", ".sgb"];

    public GameInfo Read(GameBytes file, string name)
    {
        var hdr = file.Take(0x100, 0x50);
        if (hdr is null) return null;

        var logo = hdr.AsSpan(0x04, 0x18);
        bool isNintendo = logo.SequenceEqual(NintendoLogoTop);
        bool isAnalogue = !isNintendo && logo.SequenceEqual(AnalogueLogoTop);
        if (!isNintendo && !isAnalogue) return null;

        byte cgbFlag = hdr[0x43];
        byte sgbFlag = hdr[0x46];
        string console = (cgbFlag & 0x80) != 0
            ? (cgbFlag == 0xC0 ? "Game Boy Color" : "Game Boy / Game Boy Color")
            : (sgbFlag == 0x03 ? "Super Game Boy" : "Game Boy");

        string title;
        string gameCode = null;
        if ((cgbFlag & 0x80) != 0)
        {
            string candidate = GameText.Ascii(hdr.AsSpan(0x3F, 4));
            if (candidate is { Length: 4 } && candidate.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)))
            {
                title = GameText.Ascii(hdr.AsSpan(0x34, 11));
                gameCode = candidate;
            }
            else
            {
                title = GameText.Ascii(hdr.AsSpan(0x34, 15));
            }
        }
        else
        {
            title = GameText.Ascii(hdr.AsSpan(0x34, 16));
        }

        byte oldPub = hdr[0x4B];
        string publisher = oldPub == 0x33
            ? GameTables.NintendoPublisher(GameText.Ascii(hdr.AsSpan(0x44, 2)))
            : GameTables.NintendoOldPublisher(oldPub);

        string region = hdr[0x4A] switch
        {
            0x00 => "Japan",
            0x01 => "Overseas",
            _ => $"0x{hdr[0x4A]:X2}"
        };

        return new GameInfo(console, title)
            .With("Product code", gameCode)
            .With("Region", region)
            .With("Version", GameText.Revision(hdr[0x4C]))
            .With("Publisher", publisher);
    }
}
