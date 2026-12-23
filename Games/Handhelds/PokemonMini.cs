// Ported from rom-properties v2.9: Handheld/PokemonMini.cpp, pkmnmini_structs.h.
using System.Text;

namespace FileExplorer.Games;

internal sealed class PokemonMini : IGameFormat
{
    public string[] Extensions { get; } = [".min"];

    public GameInfo Read(GameBytes file, string name)
    {
        var hdr = file.Take(0x2100, 208);
        if (hdr is null) return null;

        // Magic at 0x2100: 'MN' (0x4D, 0x4E) and "NINTENDO" at +0xA4.
        if (hdr[0] != (byte)'M' || hdr[1] != (byte)'N') return null;
        if (!hdr.AsSpan(0xA4, 8).SequenceEqual("NINTENDO"u8)) return null;

        string gameId = GameText.Ascii(hdr.AsSpan(0xAC, 4));
        string title = GameText.Clean(hdr.AsSpan(0xB0, 12), GameText.ShiftJis);
        string region = gameId is { Length: 4 } ? GameTables.NintendoRegionFromGameCode(gameId[3]) : null;

        return new GameInfo("Pokémon Mini", title)
            .With("Product code", gameId)
            .With("Region", region)
            .With("Publisher", "Nintendo");
    }
}
