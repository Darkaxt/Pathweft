// GAME-09a, GAME-09f (docs/GAMES-PICTURES.md): parser for a user-supplied Nintendo Switch key file (prod.keys).
using System.Globalization;

namespace FileExplorer.Games;

internal sealed class SwitchKeys
{
    readonly Dictionary<int, byte[]> appKeys = [];
    readonly Dictionary<int, byte[]> titleKeks = [];

    internal byte[] HeaderKey { get; private set; }
    internal byte[] KeyAreaKeyApplication(int generation) => appKeys.TryGetValue(generation, out byte[] key) ? key : null;
    internal byte[] TitleKek(int generation) => titleKeks.TryGetValue(generation, out byte[] key) ? key : null;

    /// Names the first required key kind that is absent (never a value), or null when all kinds are present.
    internal string Missing =>
        HeaderKey is null ? "header_key" :
        appKeys.Count == 0 ? "key_area_key_application" :
        titleKeks.Count == 0 ? "titlekek" :
        null;

    public override string ToString() => nameof(SwitchKeys);

    internal static SwitchKeys Parse(string text)
    {
        var keys = new SwitchKeys();
        if (string.IsNullOrEmpty(text)) return keys;

        int pos = 0;
        while (pos < text.Length)
        {
            int end = text.IndexOfAny(['\r', '\n'], pos);
            ReadOnlySpan<char> line = end < 0 ? text.AsSpan(pos) : text.AsSpan(pos, end - pos);
            pos = end < 0 ? text.Length : end + 1;

            int comment = line.IndexOfAny(';', '#');
            if (comment >= 0) line = line[..comment];
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;

            string name = line[..eq].Trim().ToString().ToLowerInvariant();
            ReadOnlySpan<char> hex = line[(eq + 1)..].Trim();

            if (name == "header_key")
            {
                if (TryParseHex(hex, 32) is { } k) keys.HeaderKey = k;
            }
            else if (name.StartsWith("key_area_key_application_", StringComparison.Ordinal))
            {
                if (TryParseIndex(name.AsSpan("key_area_key_application_".Length), out int gen) && TryParseHex(hex, 16) is { } k)
                    keys.appKeys[gen] = k;
            }
            else if (name.StartsWith("titlekek_", StringComparison.Ordinal))
            {
                if (TryParseIndex(name.AsSpan("titlekek_".Length), out int gen) && TryParseHex(hex, 16) is { } k)
                    keys.titleKeks[gen] = k;
            }
        }
        return keys;
    }

    static bool TryParseIndex(ReadOnlySpan<char> span, out int index)
    {
        index = 0;
        return span.Length is >= 1 and <= 2 && int.TryParse(span, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out index) && index >= 0;
    }

    static byte[] TryParseHex(ReadOnlySpan<char> hex, int byteCount)
    {
        if (hex.Length != byteCount * 2) return null;
        byte[] result = new byte[byteCount];
        for (int i = 0; i < byteCount; i++)
        {
            int hi = HexVal(hex[i * 2]), lo = HexVal(hex[i * 2 + 1]);
            if (hi < 0 || lo < 0) return null;
            result[i] = (byte)((hi << 4) | lo);
        }
        return result;
    }

    static int HexVal(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1
    };
}
