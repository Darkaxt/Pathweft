// GAME-04 (docs/GAMES.md): Sega Mega-CD / Sega CD (.bin, .cue, .iso).
// Ported from rom-properties v2.9: src/libromdata/Console/MegaDrive.cpp, md_structs.h.
namespace FileExplorer.Games;

internal sealed class MegaCdFormat : IGameFormat
{
    static readonly byte[] Sig = "SEGADISCSYSTEM"u8.ToArray();

    public string[] Extensions { get; } = [".bin", ".cue", ".iso"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file is null || file.Length < 0x200) return null;
        GameBytes data = DiscImages.Open(file);
        byte[] head = data.Take(0, 0x200);
        if (head is null || !head.AsSpan(0, 14).SequenceEqual(Sig)) return null;

        ReadOnlySpan<byte> md = head.AsSpan(0x100, 0x100);
        string titleExport = GameText.Clean(md.Slice(0x50, 48), GameText.Western);
        string titleDomestic = GameText.Clean(md.Slice(0x20, 48), GameText.ShiftJis);
        string title = titleExport ?? titleDomestic;
        string serial = GameText.Ascii(md.Slice(0x80, 14));
        string region = ParseRegion(md.Slice(0xF0, 16));

        return new GameInfo("Sega Mega-CD", title)
            .With("Product code", serial)
            .With("Region", region);
    }

    static string ParseRegion(ReadOnlySpan<byte> codes)
    {
        var parts = new List<string>(3);
        foreach (byte b in codes)
        {
            if (b == (byte)'J' && !parts.Contains("Japan")) parts.Add("Japan");
            else if (b == (byte)'U' && !parts.Contains("USA")) parts.Add("USA");
            else if (b == (byte)'E' && !parts.Contains("Europe")) parts.Add("Europe");
        }
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }
}
