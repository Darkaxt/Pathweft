using System.Globalization;

namespace FileExplorer;

/// The options of one download as a person or a program gives them, and as the engine wants them (DL-26, PROG-18): the Add box, Details and
/// the command for other programs all go through here. Empty texts are options that were not given.
internal sealed record DownloadOptions
{
    internal string Name, Connections, DownloadLimit, UploadLimit, Referer, UserAgent, Cookies, Headers, Sum, SeedRatio, SeedMinutes, MaxPeers, PieceOrder;

    /// All that the engine has.
    internal static readonly (string Text, string Value)[] PieceOrders =
    [
        ("As they come", "default"), ("In order (for watching)", "sequential"), ("Rarest first", "rarest-first"), ("At random", "random"),
        ("Longest gap first", "longest-sequence"), ("By priority", "priority"), ("At random, the beginning sooner", "geometric"),
    ];

    /// Null when nothing was given, or with an error.
    internal Dictionary<string, string> Build(out string error)
    {
        error = null;
        var opts = new Dictionary<string, string>(StringComparer.Ordinal);
        void Put(string name, string value) { if (!string.IsNullOrWhiteSpace(value)) opts[name] = value.Trim(); }
        Put("out", Name);
        Put("max-connection-per-server", Connections);
        Put("split", Connections);
        Put("max-download-limit", Limit(DownloadLimit));
        Put("max-upload-limit", Limit(UploadLimit));
        Put("referer", Referer);
        Put("user-agent", UserAgent);
        Put("seed-ratio", SeedRatio);
        Put("seed-time", SeedMinutes);
        Put("bt-max-peers", MaxPeers);
        Put("bt-piece-selection-strategy", PieceOrder);
        var headers = new List<string>();
        if (!string.IsNullOrWhiteSpace(Cookies)) headers.Add("Cookie: " + Cookies.Trim());
        headers.AddRange((Headers ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (headers.Count > 0) opts["header"] = string.Join("\n", headers);
        if (!string.IsNullOrWhiteSpace(Sum))
        {
            if (Checksum(Sum) is not { } sum) { error = "Checksum must be a valid MD5, SHA-1, SHA-256 or SHA-512 hex value."; return null; }
            opts["checksum"] = sum;
        }
        return opts.Count > 0 ? opts : null;
    }

    /// A bare hex value is known by its length.
    internal static string Checksum(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        if (s.Contains('=')) return s;
        string hex = s.Replace(" ", "").Replace("-", "");
        if (!hex.All(Uri.IsHexDigit)) return null;
        string algo = hex.Length switch { 32 => "md5", 40 => "sha-1", 64 => "sha-256", 128 => "sha-512", _ => null };
        return algo == null ? null : $"{algo}={hex.ToLowerInvariant()}";
    }

    /// Typed in KB/s; 0 is none. Anything else goes on as it is, for the engine's own check to name.
    internal static string Limit(string typed) => int.TryParse(typed?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int kb) && kb >= 0 ? kb == 0 ? "0" : $"{kb}K" : typed;
}
