// GAME-04 (docs/GAMES.md): Sega Saturn (.cue, .bin, .iso).
// Ported from rom-properties v2.9: src/libromdata/Console/SegaSaturn.cpp, saturn_structs.h.
namespace FileExplorer.Games;

internal sealed class SaturnFormat : IGameFormat
{
    static readonly byte[] HwId = "SEGA SEGASATURN "u8.ToArray();

    public string[] Extensions { get; } = [".cue", ".bin", ".iso"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file is null || file.Length < 256) return null;
        GameBytes data = DiscImages.Open(file);
        byte[] h = data.Take(0, 256);
        if (h is null || !h.AsSpan(0, 16).SequenceEqual(HwId)) return null;

        string title = GameText.Clean(h.AsSpan(0x60, 112), GameText.ShiftJis);
        string maker = GameText.Ascii(h.AsSpan(0x10, 16));
        string publisher = maker is not null && maker.StartsWith("SEGA ENTERPRISES", StringComparison.OrdinalIgnoreCase)
            ? "Sega"
            : maker;
        string product = GameText.Ascii(h.AsSpan(0x20, 10));
        string version = GameText.Ascii(h.AsSpan(0x2A, 6));
        string release = FormatDate(GameText.Ascii(h.AsSpan(0x30, 8)));
        string discNum = ParseDiscNumber(GameText.Ascii(h.AsSpan(0x38, 8)));
        string region = ParseArea(h.AsSpan(0x40, 10));
        string peripherals = GameText.Ascii(h.AsSpan(0x50, 16));

        var info = new GameInfo("Sega Saturn", title)
            .With("Product code", product)
            .With("Version", version)
            .With("Release date", release)
            .With("Region", region)
            .With("Publisher", publisher)
            .With("Disc", discNum);

        if (peripherals is { Length: <= 16 }) info.With("Peripherals", peripherals);
        return info;
    }

    static string FormatDate(string s) =>
        s is { Length: 8 } && s.All(char.IsDigit) ? $"{s[..4]}-{s[4..6]}-{s[6..8]}" : s;

    static string ParseDiscNumber(string devInfo)
    {
        if (string.IsNullOrEmpty(devInfo)) return null;
        int slash = devInfo.IndexOf('/');
        if (slash <= 0 || slash + 1 >= devInfo.Length) return null;
        char cur = devInfo[slash - 1], tot = devInfo[slash + 1];
        return char.IsDigit(cur) && char.IsDigit(tot) ? $"{cur}/{tot}" : null;
    }

    static string ParseArea(ReadOnlySpan<byte> area)
    {
        var parts = new List<string>(4);
        foreach (byte b in area)
        {
            if (b == (byte)'J' && !parts.Contains("Japan")) parts.Add("Japan");
            else if (b == (byte)'T' && !parts.Contains("Asia")) parts.Add("Asia");
            else if (b == (byte)'U' && !parts.Contains("USA")) parts.Add("USA");
            else if (b == (byte)'E' && !parts.Contains("Europe")) parts.Add("Europe");
        }
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }
}
