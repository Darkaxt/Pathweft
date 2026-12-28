// GAME-04, GAME-14 (docs/GAMES.md, docs/GAMES-PICTURES.md): Sega Dreamcast (.gdi, .cue, .cdi, .bin, .iso).
// Ported from rom-properties v2.9: src/libromdata/Console/Dreamcast.cpp, dc_structs.h.
namespace FileExplorer.Games;

internal sealed class DreamcastFormat : IGameFormat
{
    static readonly byte[] HwId = "SEGA SEGAKATANA "u8.ToArray();
    const int MaxPvrBytes = 4 << 20;
    /// Pause: the 2 seconds before a track.
    const long HighDensityStart = 45000, Pause = 150;

    public string[] Extensions { get; } = [".gdi", ".cue", ".cdi", ".bin", ".iso"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file is null || file.Length < 256) return null;
        GameBytes data = name.EndsWith(".cdi", StringComparison.OrdinalIgnoreCase)
            ? CdiReader.TryOpenLastDataTrack(file)
            : DiscImages.Open(file);
        if (data is null) return null;

        byte[] h = data.Take(0, 256);
        if (h is null || !h.AsSpan(0, 16).SequenceEqual(HwId)) return null;

        string title = GameText.Clean(h.AsSpan(0x80, 128), GameText.ShiftJis);
        string product = GameText.Ascii(h.AsSpan(0x40, 10));
        string version = GameText.Ascii(h.AsSpan(0x4A, 6));
        string release = FormatDate(GameText.Ascii(h.AsSpan(0x50, 8)));
        string publisher = GameText.Ascii(h.AsSpan(0x70, 16));
        string region = ParseArea(h.AsSpan(0x30, 8));
        string discNum = ParseDiscNumber(GameText.Ascii(h.AsSpan(0x20, 16)));
        string peripherals = ParsePeripherals(GameText.Ascii(h.AsSpan(0x38, 8)));

        GamePicture banner = GameBytes.Optional(() => ReadBanner(file, data));

        var info = new GameInfo("Sega Dreamcast", title) { Banner = banner }
            .With("Product code", product)
            .With("Version", version)
            .With("Release date", release)
            .With("Region", region)
            .With("Publisher", publisher)
            .With("Disc", discNum);

        if (peripherals is { Length: <= 48 }) info.With("Peripherals", peripherals);
        return info;
    }

    static GamePicture ReadBanner(GameBytes file, GameBytes data)
    {
        // What an image states may or may not count the pause before the track, so the root folder, which names its own place, decides.
        long stated = file.FirstSector >= 0 ? file.FirstSector : data.FirstSector, firstSector = -1;
        IsoFiles iso = null;
        foreach (long candidate in (ReadOnlySpan<long>)[stated, stated - Pause, 0, HighDensityStart])
        {
            if (candidate < 0 || IsoFiles.TryOpen(data, candidate) is not { } tried || !tried.RootNamesItself()) continue;
            (iso, firstSector) = (tried, candidate);
            break;
        }
        // the root folder of a sheet's disc can lie in a later track
        if (iso is null && stated >= 0 && file.TrackAt is not null) (iso, firstSector) = (IsoFiles.TryOpen(data, stated), stated);
        if (iso is null) return null;

        GameBytes cachedTrack = null;
        long cachedFirst = -1;
        (GameBytes Track, long FirstSector) OpenTrackAt(long sector)
        {
            if (cachedTrack is not null && sector >= cachedFirst && (sector - cachedFirst) * iso.BlockSize < cachedTrack.Length)
                return (cachedTrack, cachedFirst);
            GameBytes raw = file.TrackAt?.Invoke(sector);
            if (raw is null || raw.FirstSector < 0) return (null, -1);
            cachedTrack = DiscImages.Open(raw);
            cachedFirst = raw.FirstSector;
            return (cachedTrack, cachedFirst);
        }

        if (!iso.TryLocate("0GDTEX.PVR", OpenTrackAt, out uint lba, out uint size)) return null;
        if (size == 0 || size > MaxPvrBytes) return null;

        byte[] pvrBytes = null;
        long rel = (long)lba - firstSector;
        if (rel >= 0 && rel <= long.MaxValue / iso.BlockSize)
        {
            long off = rel * iso.BlockSize;
            if (off <= data.Length - size) pvrBytes = data.Take(off, (int)size);
        }
        if (pvrBytes is null)
        {
            var (other, otherFirst) = OpenTrackAt(lba);
            if (other is not null && otherFirst >= 0)
            {
                long otherRel = (long)lba - otherFirst;
                if (otherRel >= 0 && otherRel <= long.MaxValue / iso.BlockSize)
                {
                    long otherOff = otherRel * iso.BlockSize;
                    if (otherOff <= other.Length - size) pvrBytes = other.Take(otherOff, (int)size);
                }
            }
        }

        return pvrBytes is not null ? PvrPicture.Decode(pvrBytes) : null;
    }

    static string FormatDate(string s) =>
        s is { Length: 8 } && s.All(char.IsDigit) ? $"{s[..4]}-{s[4..6]}-{s[6..8]}" : s;

    static string ParseArea(ReadOnlySpan<byte> area)
    {
        var parts = new List<string>(3);
        foreach (byte b in area)
        {
            if (b == (byte)'J' && !parts.Contains("Japan")) parts.Add("Japan");
            else if (b == (byte)'U' && !parts.Contains("USA")) parts.Add("USA");
            else if (b == (byte)'E' && !parts.Contains("Europe")) parts.Add("Europe");
        }
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    static string ParseDiscNumber(string devInfo)
    {
        if (string.IsNullOrEmpty(devInfo)) return null;
        int slash = devInfo.IndexOf('/');
        if (slash <= 0 || slash + 1 >= devInfo.Length) return null;
        char cur = devInfo[slash - 1], tot = devInfo[slash + 1];
        return char.IsDigit(cur) && char.IsDigit(tot) ? $"{cur}/{tot}" : null;
    }

    static string ParsePeripherals(string hex)
    {
        if (string.IsNullOrEmpty(hex) || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out uint p))
            return null;
        var list = new List<string>();
        if ((p & (1u << 0)) != 0) list.Add("Windows CE");
        if ((p & (1u << 4)) != 0) list.Add("VGA");
        if ((p & (1u << 11)) != 0) list.Add("VMU");
        if ((p & (1u << 9)) != 0) list.Add("Jump Pack");
        if ((p & (1u << 25)) != 0) list.Add("Light Gun");
        if ((p & (1u << 26)) != 0) list.Add("Keyboard");
        if ((p & (1u << 27)) != 0) list.Add("Mouse");
        return list.Count == 0 ? null : string.Join(", ", list);
    }
}
