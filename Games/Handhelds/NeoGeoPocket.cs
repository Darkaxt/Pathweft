// Ported from rom-properties v2.9: Handheld/NGPC.cpp, ngpc_structs.h.
namespace FileExplorer.Games;

internal sealed class NeoGeoPocket : IGameFormat
{
    public string[] Extensions { get; } = [".ngp", ".ngc"];

    public GameInfo Read(GameBytes file, string name)
    {
        var hdr = file.Take(0, 64);
        if (hdr is null) return null;

        string copy = GameText.Ascii(hdr.AsSpan(0, 28));
        bool isSnk = copy == "COPYRIGHT BY SNK CORPORATION";
        bool isLicensed = copy == "LICENSED BY SNK CORPORATION";
        if (!isSnk && !isLicensed) return null;

        byte machine = hdr[0x23];
        if (machine != 0x00 && machine != 0x10) return null;
        string console = machine == 0x10 ? "Neo Geo Pocket Color" : "Neo Geo Pocket";

        string title = GameText.Ascii(hdr.AsSpan(0x24, 12));
        string productCode = $"{hdr[0x21]:X2}{hdr[0x20]:X2}";
        byte ver = hdr[0x22];

        return new GameInfo(console, title)
            .With("Product code", productCode)
            .With("Version", GameText.Revision(ver))
            .With("Publisher", isSnk ? "SNK" : null);
    }
}
