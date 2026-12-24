// Ported from rom-properties v2.9: Handheld/WonderSwan.cpp, ws_structs.h.
namespace FileExplorer.Games;

internal sealed class WonderSwan : IGameFormat
{
    public string[] Extensions { get; } = [".ws", ".wsc"];

    public GameInfo Read(GameBytes file, string name)
    {
        long len = file.Length;
        if (len < 16 * 1024 || len > 16 * 1024 * 1024 || (len & (len - 1)) != 0) return null;

        var footer = file.Take(len - 11, 11);
        if (footer is null || footer[0] != 0) return null;

        byte pubId = footer[1];
        byte sysId = footer[2];
        if (sysId != 0 && sysId != 1) return null;

        string console = sysId == 1 ? "WonderSwan Color" : "WonderSwan";
        byte gameId = footer[3];
        byte rev = footer[4];

        return new GameInfo(console)
            .With("Product code", $"{gameId:X2}")
            .With("Version", GameText.Revision(rev))
            .With("Publisher", GameTables.WonderSwanPublisher(pubId));
    }
}
