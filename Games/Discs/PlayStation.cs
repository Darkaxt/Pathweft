// GAME-04, GAME-07 (docs/GAMES.md): PlayStation, PS2, and PSP disc reader (.iso, .bin, .img, .cso, .zso, .jso, .dax).
// Ported from rom-properties v2.9 (Console/PlayStationDisc.cpp, Handheld/PSP.cpp).
using System.Text;

namespace FileExplorer.Games;

internal sealed class PlayStationFormat : IGameFormat
{
    static readonly byte[] PngMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public string[] Extensions { get; } = [".iso", ".bin", ".img", ".cso", ".zso", ".jso", ".dax"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file is null || file.Length < 0x8800) return null;

        GameBytes disc = DiscImages.Open(file);
        IsoFiles iso = IsoFiles.TryOpen(disc);
        if (iso is null) return null;

        // Check PSP first (/PSP_GAME/PARAM.SFO).
        GameBytes sfoFile = iso.Open("PSP_GAME/PARAM.SFO");
        if (sfoFile is not null)
            return ReadPsp(iso, sfoFile);

        // Check PS1 / PS2 (SYSTEM.CNF).
        GameBytes cnfFile = iso.Open("SYSTEM.CNF");
        if (cnfFile is not null)
            return ReadPs1OrPs2(iso, cnfFile);

        return null;
    }

    static GameInfo ReadPsp(IsoFiles iso, GameBytes sfoFile)
    {
        if (sfoFile.Length < 20 || sfoFile.Length > 256 * 1024) return null;
        byte[] sfoBytes = sfoFile.Take(0, (int)sfoFile.Length);
        if (sfoBytes is null) return null;

        var fields = ParamSfo.Parse(sfoBytes);
        if (fields is null) return null;

        fields.TryGetValue("TITLE", out string title);
        fields.TryGetValue("DISC_ID", out string discId);
        if (!fields.TryGetValue("DISC_VERSION", out string version))
            fields.TryGetValue("APP_VER", out version);
        fields.TryGetValue("PSP_SYSTEM_VER", out string firmware);

        string productCode = FormatSerial(discId);
        string region = RegionFromSerial(productCode);

        GamePicture icon = null;
        GameBytes iconFile = iso.Open("PSP_GAME/ICON0.PNG");
        if (iconFile is not null && iconFile.Length >= 8 && iconFile.Length <= 1024 * 1024)
        {
            byte[] png = iconFile.Take(0, (int)iconFile.Length);
            if (png is not null && png.AsSpan(0, 8).SequenceEqual(PngMagic))
                icon = new GamePicture(0, 0, png);
        }

        var info = new GameInfo("PlayStation Portable", title ?? iso.VolumeId) { Icon = icon };
        info.With("Product code", productCode)
            .With("Region", region)
            .With("Version", version)
            .With("Firmware", firmware);
        return info;
    }

    static GameInfo ReadPs1OrPs2(IsoFiles iso, GameBytes cnfFile)
    {
        if (cnfFile.Length <= 0 || cnfFile.Length > 65536) return null;
        byte[] raw = cnfFile.Take(0, (int)cnfFile.Length);
        if (raw is null) return null;

        string boot = null, boot2 = null, ver = null;
        string text = Encoding.Latin1.GetString(raw);
        foreach (string line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string k = line[..eq].Trim();
            string v = line[(eq + 1)..].Trim();
            if (k.Equals("BOOT2", StringComparison.OrdinalIgnoreCase)) boot2 = v;
            else if (k.Equals("BOOT", StringComparison.OrdinalIgnoreCase)) boot = v;
            else if (k.Equals("VER", StringComparison.OrdinalIgnoreCase)) ver = v;
        }

        if (boot2 is null && boot is null) return null;
        bool isPs2 = boot2 is not null;
        string bootVal = boot2 ?? boot;
        string productCode = ExtractBootSerial(bootVal);
        string region = RegionFromSerial(productCode);

        var info = new GameInfo(isPs2 ? "PlayStation 2" : "PlayStation", iso.VolumeId);
        info.With("Product code", productCode)
            .With("Region", region)
            .With("Version", ver);
        return info;
    }

    static string ExtractBootSerial(string boot)
    {
        if (string.IsNullOrWhiteSpace(boot)) return null;
        int semi = boot.IndexOf(';');
        if (semi >= 0) boot = boot[..semi];
        int slash = boot.LastIndexOfAny(['\\', '/', ':']);
        string file = slash >= 0 ? boot[(slash + 1)..] : boot;
        file = file.Trim();
        // Convert SLUS_200.62 -> SLUS-20062.
        if (file.Length == 11 && file[4] == '_' && file[8] == '.')
            return $"{file[..4].ToUpperInvariant()}-{file[5..8]}{file[9..11]}";
        return file.Length > 0 ? file : null;
    }

    static string FormatSerial(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        id = id.Trim();
        if (id.Length == 9 && id[4] != '-')
            return $"{id[..4].ToUpperInvariant()}-{id[4..]}";
        return id;
    }

    static string RegionFromSerial(string serial)
    {
        if (string.IsNullOrEmpty(serial) || serial.Length < 4) return null;
        return char.ToUpperInvariant(serial[2]) switch
        {
            'U' => "USA",
            'E' => "Europe",
            'J' or 'P' => "Japan",
            'K' => "South Korea",
            'A' or 'H' => "Asia",
            'C' => "China",
            _ => null,
        };
    }
}
