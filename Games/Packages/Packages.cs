// GAME-04 (docs/GAMES.md): Dreamcast, Saturn, Mega-CD, CHD, PS3/Vita packages, and Switch readers.
namespace FileExplorer.Games;

internal static class Packages
{
    internal static readonly IGameFormat[] All =
    [
        new DreamcastFormat(),
        new SaturnFormat(),
        new MegaCdFormat(),
        new ChdFormat(),
        new PlayStationPackageFormat(),
        new SwitchFormat(),
    ];
}
