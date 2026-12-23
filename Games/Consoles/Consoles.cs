// GAME-03, GAME-05 (docs/GAMES.md): home-console cartridge and patch readers.
namespace FileExplorer.Games;

internal static class Consoles
{
    internal static readonly IGameFormat[] All =
    [
        new NesFormat(),
        new SnesFormat(),
        new N64Format(),
        new MegaDriveFormat(),
        new Sega8BitFormat(),
        new Atari7800Format(),
        new PatchFormat(),
    ];
}
