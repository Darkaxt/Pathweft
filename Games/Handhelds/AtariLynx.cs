// Ported from rom-properties v2.9: Handheld/Lynx.cpp, lnx_structs.h.
namespace FileExplorer.Games;

internal sealed class AtariLynx : IGameFormat
{
    const uint LynxMagic = 0x4C594E58; // 'LYNX'

    public string[] Extensions { get; } = [".lnx"];

    public GameInfo Read(GameBytes file, string name)
    {
        var hdr = file.Take(0, 64);
        if (hdr is null || GameText.U32Big(hdr, 0) != LynxMagic) return null;

        ushort version = GameText.U16(hdr, 8);
        string title = GameText.Ascii(hdr.AsSpan(10, 32));
        string publisher = GameText.Ascii(hdr.AsSpan(42, 16));

        return new GameInfo("Atari Lynx", title)
            .With("Version", $"v{version}")
            .With("Publisher", publisher);
    }
}
