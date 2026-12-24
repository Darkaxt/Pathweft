// Ported from rom-properties v2.9: Handheld/GameBoyAdvance.cpp, gba_structs.h.
namespace FileExplorer.Games;

internal sealed class GameBoyAdvance : IGameFormat
{
    static readonly byte[] NintendoLogo =
    [
        0x24, 0xFF, 0xAE, 0x51, 0x69, 0x9A, 0xA2, 0x21,
        0x3D, 0x84, 0x82, 0x0A, 0x84, 0xE4, 0x09, 0xAD
    ];

    public string[] Extensions { get; } = [".gba", ".agb"];

    public GameInfo Read(GameBytes file, string name)
    {
        var hdr = file.Take(0, 0xC0);
        if (hdr is null) return null;

        bool hasLogo = hdr.AsSpan(0x04, 16).SequenceEqual(NintendoLogo);
        if (!hasLogo)
        {
            if (hdr[0xB2] != 0x96 || hdr[0xB4] != 0x00) return null;
            byte chk = 0;
            for (int i = 0xA0; i <= 0xBC; i++) chk = (byte)(chk - hdr[i]);
            chk = (byte)(chk - 0x19);
            if (chk != hdr[0xBD]) return null;
        }

        string title = GameText.Ascii(hdr.AsSpan(0xA0, 12));
        string gameCode = GameText.Ascii(hdr.AsSpan(0xAC, 4));
        string company = GameText.Ascii(hdr.AsSpan(0xB0, 2));
        string region = gameCode is { Length: 4 } ? GameTables.NintendoRegionFromGameCode(gameCode[3]) : null;

        return new GameInfo("Game Boy Advance", title)
            .With("Product code", gameCode)
            .With("Region", region)
            .With("Version", GameText.Revision(hdr[0xBC]))
            .With("Publisher", GameTables.NintendoPublisher(company));
    }
}
