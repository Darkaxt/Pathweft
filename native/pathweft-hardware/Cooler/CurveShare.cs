// THERM-32: THRM's curve share codes (THRM internal/curveprofiles/curveprofiles.go Export, Import, AppendImportedProfiles,
// https://github.com/TIANLI0/THRM at 655646e): "B2C1." + unpadded base64url of zlib-compressed JSON, so codes pass both ways
// between THRM and Pathweft.
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pathweft.Hardware.Cooler;

internal static class CurveShare
{
    public const string Prefix = "B2C1.";
    /// THRM maxImportPayloadBytes: a pasted code never unpacks to more than 1 MiB.
    public const int MaxPayload = 1 << 20;

    private sealed class Payload
    {
        [JsonPropertyName("v")] public int V { get; set; }
        [JsonPropertyName("a")] public string Active { get; set; }
        [JsonPropertyName("p")] public List<Profile> Profiles { get; set; }
    }

    private sealed class Profile
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("curve")] public List<Point> Curve { get; set; }
    }

    private sealed class Point
    {
        [JsonPropertyName("temperature")] public int Temperature { get; set; }
        [JsonPropertyName("rpm")] public int Rpm { get; set; }
    }

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static string Export(CoolerConfig config)
    {
        var payload = new Payload
        {
            V = 1, Active = config.ActiveProfile,
            Profiles = config.Profiles.Select(p => new Profile
            {
                Id = p.Id, Name = p.Name, Curve = p.Points.Select(x => new Point { Temperature = x[0], Rpm = x[1] }).ToList(),
            }).ToList(),
        };
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(payload, Options);
        using var buffer = new MemoryStream();
        using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(plain);
        return Prefix + Convert.ToBase64String(buffer.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// The curves in a code, in order, and the code's active curve id. Spaces and line breaks from pasting are ignored.
    public static (List<(string Id, string Name, int[][] Points)> Curves, string Active) Decode(string code)
    {
        string text = new((code ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (text.Length == 0) throw new CoolerException("The share code is empty.");
        if (!text.StartsWith(Prefix, StringComparison.Ordinal)) throw new CoolerException("This is not a curve share code (it starts with B2C1.).");
        byte[] packed;
        try
        {
            // Audit issue 98: base64url only (THRM's RawURLEncoding); + / and = are refused.
            string raw = text[Prefix.Length..];
            if (!raw.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) throw new FormatException();
            string body = raw.Replace('-', '+').Replace('_', '/');
            packed = Convert.FromBase64String(body + new string('=', (4 - body.Length % 4) % 4));
        }
        catch (FormatException) { throw new CoolerException("The share code could not be decoded."); }
        // Audit issue 98: a zlib header (deflate, no preset dictionary) and its Adler-32 checksum, which must match: a code
        // cut short is refused even when the deflate data before the cut unpacks.
        if (packed.Length < 6 || (packed[0] & 0x0F) != 8 || packed[0] >> 4 > 7 || (packed[0] << 8 | packed[1]) % 31 != 0 || (packed[1] & 0x20) != 0)
            throw new CoolerException("The share code could not be unpacked.");
        byte[] plain;
        try
        {
            using var zlib = new DeflateStream(new MemoryStream(packed, 2, packed.Length - 6), CompressionMode.Decompress);
            using var output = new MemoryStream();
            var chunk = new byte[16384];
            int read;
            while ((read = zlib.Read(chunk)) > 0)
            {
                if (output.Length + read > MaxPayload) throw new CoolerException("The share code holds too much data.");
                output.Write(chunk, 0, read);
            }
            plain = output.ToArray();
        }
        catch (InvalidDataException) { throw new CoolerException("The share code could not be unpacked."); }
        if (Adler32(plain) != BinaryPrimitives.ReadUInt32BigEndian(packed.AsSpan(packed.Length - 4))) throw new CoolerException("The share code could not be unpacked.");
        Payload payload;
        try { payload = JsonSerializer.Deserialize<Payload>(plain, Options); }
        catch (JsonException) { throw new CoolerException("The share code's data is not valid."); }
        if (payload == null) throw new CoolerException("The share code's data is not valid.");
        if (payload.V != 1) throw new CoolerException("This share code's version is not supported.");
        var curves = (payload.Profiles ?? []).Where(p => p != null)
            .Select(p => (p.Id, p.Name, (p.Curve ?? []).Where(x => x != null).Select(x => new[] { x.Temperature, x.Rpm }).ToArray())).ToList();
        return (curves, payload.Active?.Trim());
    }

    /// THRM AppendImportedProfiles: every valid curve is added with a new id and a unique name; the code's active curve (else
    /// the first added) becomes active. No valid curve: refused, nothing changes.
    public static string Import(CoolerConfig next, string code)
    {
        var (curves, active) = Decode(code);
        var usedIds = next.Profiles.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var usedNames = next.Profiles.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        string activeId = null, firstId = null;
        for (int i = 0; i < curves.Count; i++)
        {
            var (id, name, points) = curves[i];
            try { CoolerConfig.ValidateCurve(points); }
            catch (CoolerException) { continue; }
            string newId;
            do newId = "p" + Guid.NewGuid().ToString("N")[..8]; while (!usedIds.Add(newId));
            next.Profiles.Add(new() { Id = newId, Name = UniqueName(name, $"Import{i + 1}", usedNames), Points = points, Offsets = [] });
            firstId ??= newId;
            if (id != null && id.Trim() == active) activeId ??= newId;
        }
        if (firstId == null) throw new CoolerException("The share code holds no curve Pathweft can use.");
        next.ActiveProfile = activeId ?? firstId;
        return next.ActiveProfile;
    }

    /// RFC 1950 Adler-32.
    internal static uint Adler32(ReadOnlySpan<byte> data)
    {
        uint a = 1, b = 0;
        while (data.Length > 0)
        {
            int n = Math.Min(data.Length, 5552);
            foreach (byte x in data[..n]) { a += x; b += a; }
            a %= 65521; b %= 65521;
            data = data[n..];
        }
        return b << 16 | a;
    }

    /// THRM uniqueImportedProfileName, with Pathweft's 32-character names.
    internal static string UniqueName(string name, string fallback, HashSet<string> used)
    {
        const int Max = 32;
        string trimmed = string.IsNullOrWhiteSpace(name) ? fallback : name.Trim();
        string baseName = trimmed.Length > Max ? trimmed[..Max] : trimmed;
        if (used.Add(baseName)) return baseName;
        for (int suffix = 2; ; suffix++)
        {
            string text = suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string candidate = baseName[..Math.Min(baseName.Length, Max - text.Length)] + text;
            if (used.Add(candidate)) return candidate;
        }
    }
}
