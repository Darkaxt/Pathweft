// GAME-03 (docs/GAMES.md): Atari 7800 (.a78).
// Ported from rom-properties v2.9: src/libromdata/Console/Atari7800.cpp, atari_7800_structs.h.
namespace FileExplorer.Games;

internal sealed class Atari7800Format : IGameFormat
{
    static readonly byte[] Magic = "ATARI7800"u8.ToArray();
    static readonly byte[] EndMagic = "ACTUAL CART DATA STARTS HERE"u8.ToArray();

    public string[] Extensions { get; } = [".a78"];

    public GameInfo Read(GameBytes file, string name)
    {
        byte[] h = file.Take(0, 0x80);
        if (h is null) return null;
        if (!h.AsSpan(0x01, 9).SequenceEqual(Magic)) return null;
        if (!h.AsSpan(0x64, 28).SequenceEqual(EndMagic)) return null;

        string title = GameText.Ascii(h.AsSpan(0x11, 32));
        uint romSize = GameText.U32Big(h, 0x31);
        string tv = (h[0x39] & 0x01) != 0 ? "PAL" : "NTSC";

        var info = new GameInfo("Atari 7800", title)
            .With("TV system", tv)
            .With("Version", $"A78 v{h[0]}");

        if (romSize > 0) info.With("ROM size", GameTables.Size(romSize));
        return info;
    }
}
