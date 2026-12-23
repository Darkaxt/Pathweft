// GAME-03 (docs/GAMES.md): Nintendo 64 (.z64, .n64, .v64).
// Ported from rom-properties v2.9: src/libromdata/Console/N64.cpp, n64_structs.h.
namespace FileExplorer.Games;

internal sealed class N64Format : IGameFormat
{
    public string[] Extensions { get; } = [".z64", ".n64", ".v64"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file.Length < 64) return null;
        byte[] raw = file.Take(0, 64);
        if (raw is null) return null;

        ulong magic = GameText.U64Big(raw, 0);
        string order;
        byte[] h = new byte[64];

        if ((magic & 0xFFFFFFFF0000000FUL) == 0x803712400000000FUL)
        {
            order = "Big-Endian (z64)";
            raw.CopyTo(h, 0);
        }
        else if ((magic & 0xFFFFFFFF00000F00UL) == 0x3780401200000F00UL)
        {
            order = "Byte-Swapped (v64)";
            for (int i = 0; i < 64; i += 2)
            {
                h[i] = raw[i + 1];
                h[i + 1] = raw[i];
            }
        }
        else if ((magic & 0xFFFFFFFF000F0000UL) == 0x12408037000F0000UL)
        {
            order = "Word-Swapped";
            for (int i = 0; i < 64; i += 4)
            {
                h[i] = raw[i + 2];
                h[i + 1] = raw[i + 3];
                h[i + 2] = raw[i];
                h[i + 3] = raw[i + 1];
            }
        }
        else if ((magic & 0xFFFFFFFF0F000000UL) == 0x401237800F000000UL)
        {
            order = "Little-Endian (n64)";
            for (int i = 0; i < 64; i += 4)
            {
                h[i] = raw[i + 3];
                h[i + 1] = raw[i + 2];
                h[i + 2] = raw[i + 1];
                h[i + 3] = raw[i];
            }
        }
        else
        {
            return null;
        }

        string title = GameText.Clean(h.AsSpan(0x20, 0x14), GameText.ShiftJis);
        string id4 = GameText.Ascii(h.AsSpan(0x3B, 4));
        string region = id4 is { Length: 4 } ? RegionName(id4[3]) : null;
        string version = $"1.{h[0x3F]}";

        return new GameInfo("Nintendo 64", title)
            .With("Product code", id4)
            .With("Region", region)
            .With("Version", version)
            .With("Format", order);
    }

    static string RegionName(char code) => char.ToUpperInvariant(code) switch
    {
        'A' => "All",
        'B' => "Brazil",
        'C' => "China",
        'D' => "Germany",
        'E' => "North America",
        'F' => "France",
        'G' => "Gateway 64 (NTSC)",
        'I' => "Italy",
        'J' => "Japan",
        'L' => "Gateway 64 (PAL)",
        'P' or 'X' or 'Y' => "Europe",
        'S' => "Spain",
        'U' => "Australia",
        _ => code.ToString()
    };
}
