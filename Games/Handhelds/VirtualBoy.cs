// Ported from rom-properties v2.9: Handheld/VirtualBoy.cpp, vb_structs.h.
namespace FileExplorer.Games;

internal sealed class VirtualBoy : IGameFormat
{
    public string[] Extensions { get; } = [".vb"];

    public GameInfo Read(GameBytes file, string name)
    {
        long len = file.Length;
        if (len < 4 * 1024 || len > 16 * 1024 * 1024 || (len & (len - 1)) != 0) return null;

        var footer = file.Take(len - 0x220, 32);
        if (footer is null || footer[20] != 0) return null;

        // Reserved bytes [21..24] must be 0.
        for (int i = 21; i < 25; i++)
            if (footer[i] != 0) return null;

        // Title bytes [0..19] must be valid JIS X 0201 (printable ASCII or half-width katakana) up to NUL.
        for (int i = 0; i < 20; i++)
        {
            byte b = footer[i];
            if (b == 0) break;
            if (!((b >= 0x20 && b <= 0x7E) || (b >= 0xA1 && b <= 0xDF))) return null;
        }

        // Publisher [25..26] and Game ID [27..30] must be uppercase ASCII alphanumeric.
        for (int i = 25; i < 31; i++)
        {
            byte b = footer[i];
            if (!((b >= '0' && b <= '9') || (b >= 'A' && b <= 'Z'))) return null;
        }

        string title = GameText.Clean(footer.AsSpan(0, 20), GameText.ShiftJis);
        string pubCode = GameText.Ascii(footer.AsSpan(25, 2));
        string gameId = GameText.Ascii(footer.AsSpan(27, 4));
        byte ver = footer[31];
        string region = gameId is { Length: 4 } ? GameTables.NintendoRegionFromGameCode(gameId[3]) : null;

        return new GameInfo("Virtual Boy", title)
            .With("Product code", gameId)
            .With("Region", region)
            .With("Version", GameText.Revision(ver))
            .With("Publisher", GameTables.NintendoPublisher(pubCode));
    }
}
