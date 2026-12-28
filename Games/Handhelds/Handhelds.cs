// Handheld game format registry (GAME-02 and handheld part of GAME-03).
namespace FileExplorer.Games;

internal static class Handhelds
{
    internal static readonly IGameFormat[] All =
    [
        new Nintendo3DS(),
        new NintendoDS(),
        new GameBoy(),
        new GameBoyAdvance(),
        new NeoGeoPocket(),
        new WonderSwan(),
        new AtariLynx(),
        new VirtualBoy(),
        new PokemonMini(),
        new GameCom()
    ];
}
