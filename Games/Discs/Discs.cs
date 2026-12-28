// GAME-04 (docs/GAMES.md): registered disc format readers.
namespace FileExplorer.Games;

internal static class Discs
{
    internal static readonly IGameFormat[] All =
    [
        new GameCubeWiiFormat(),
        new WiiUFormat(),
        new PlayStationFormat(),
        new XboxFormat(),
    ];
}
