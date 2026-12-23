// GAME-04 (docs/GAMES.md): CHD disc image reader (.chd).
namespace FileExplorer.Games;

internal sealed class ChdFormat : IGameFormat
{
    public string[] Extensions { get; } = [".chd"];

    public GameInfo Read(GameBytes file, string name)
    {
        ChdImage chd = ChdImage.TryOpen(file);
        if (chd is null) return null;

        IGameFormat[] inner =
        [
            .. Discs.All,
            new DreamcastFormat(),
            new SaturnFormat(),
            new MegaCdFormat(),
        ];

        foreach (IGameFormat fmt in inner)
        {
            if (!fmt.Extensions.Contains(".iso") && !fmt.Extensions.Contains(".bin"))
                continue;
            GameInfo info = fmt.Read(chd, "disc.iso");
            if (info is not null)
                return info;
        }

        return new GameInfo("CHD disc image")
            .With("Compression", chd.Compression)
            .With("Holds", chd.Holds);
    }
}
