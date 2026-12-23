// GAME-04 (docs/GAMES.md): PlayStation 3 / Vita packages (.pkg, .vpk).
using System.Text;

namespace FileExplorer.Games;

internal sealed class PlayStationPackageFormat : IGameFormat
{
    static readonly byte[] PkgMagic = [0x7F, 0x50, 0x4B, 0x47];
    static readonly byte[] PngMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public string[] Extensions { get; } = [".pkg", ".vpk"];

    public GameInfo Read(GameBytes file, string name)
    {
        if (file is null || file.Length < 22) return null;
        byte[] head = file.Take(0, (int)Math.Min(0x60, file.Length));
        if (head is null) return null;

        if (head.Length >= 0x54 && head.AsSpan(0, 4).SequenceEqual(PkgMagic))
            return ReadPkg(file, head);

        if (head[0] == (byte)'P' && head[1] == (byte)'K')
            return ReadVpk(file);

        return null;
    }

    static GameInfo ReadPkg(GameBytes file, byte[] h)
    {
        ushort pkgType = GameText.U16Big(h, 6);
        string contentId = GameText.Ascii(h.AsSpan(0x30, 36));
        string titleId = contentId is { Length: >= 16 } && contentId[6] == '-'
            ? contentId.Substring(7, 9)
            : null;

        string console = pkgType switch
        {
            1 => "PlayStation 3",
            2 => titleId?.StartsWith("PCS", StringComparison.Ordinal) == true
                ? "PlayStation Vita"
                : "PlayStation Portable / Vita",
            _ => "PlayStation package"
        };

        var info = new GameInfo(console) { Encrypted = true }
            .With("Content ID", contentId)
            .With("Title ID", titleId);
        return info;
    }

    static GameInfo ReadVpk(GameBytes file)
    {
        var entries = ReadZipCentralDirectory(file);
        if (entries is null) return null;

        if (!entries.TryGetValue("sce_sys/param.sfo", out var sfoEntry))
            return null;

        byte[] sfoBytes = ReadZipEntry(file, sfoEntry, 256 * 1024);
        var fields = ParamSfo.Parse(sfoBytes);
        if (fields is null) return null;

        fields.TryGetValue("TITLE", out string title);
        fields.TryGetValue("TITLE_ID", out string titleId);
        if (!fields.TryGetValue("APP_VER", out string version))
            fields.TryGetValue("VERSION", out version);
        fields.TryGetValue("CATEGORY", out string category);

        GamePicture icon = null;
        if (entries.TryGetValue("sce_sys/icon0.png", out var iconEntry))
        {
            byte[] png = ReadZipEntry(file, iconEntry, 2 << 20);
            if (png is { Length: >= 8 } && png.AsSpan(0, 8).SequenceEqual(PngMagic))
                icon = new GamePicture(0, 0, png);
        }

        return new GameInfo("PlayStation Vita", title) { Icon = icon }
            .With("Title ID", titleId)
            .With("Version", version)
            .With("Category", category);
    }

    readonly record struct ZipEntry(ushort Method, uint CompSize, uint UncompSize, long LocalOffset);

    static Dictionary<string, ZipEntry> ReadZipCentralDirectory(GameBytes file)
    {
        int tailLen = (int)Math.Min(file.Length, 65536 + 22);
        long tailStart = file.Length - tailLen;
        byte[] tail = file.Take(tailStart, tailLen);
        if (tail is null) return null;

        int eocd = -1;
        for (int i = tail.Length - 22; i >= 0; i--)
        {
            if (tail[i] == 0x50 && tail[i + 1] == 0x4B && tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
            {
                eocd = i;
                break;
            }
        }
        if (eocd < 0) return null;

        uint cdSize = GameText.U32(tail, eocd + 12);
        uint cdOffset = GameText.U32(tail, eocd + 16);
        if (cdSize == 0 || cdSize > (4 << 20) || (long)cdOffset + cdSize > file.Length) return null;

        byte[] cd = file.Take(cdOffset, (int)cdSize);
        if (cd is null) return null;

        var map = new Dictionary<string, ZipEntry>(StringComparer.OrdinalIgnoreCase);
        int pos = 0;
        for (int count = 0; count < 65536 && pos + 46 <= cd.Length; count++)
        {
            if (GameText.U32(cd, pos) != 0x02014B50u) break;
            ushort method = GameText.U16(cd, pos + 10);
            uint comp = GameText.U32(cd, pos + 20);
            uint uncomp = GameText.U32(cd, pos + 24);
            ushort nameLen = GameText.U16(cd, pos + 28);
            ushort extraLen = GameText.U16(cd, pos + 30);
            ushort commentLen = GameText.U16(cd, pos + 32);
            uint localOff = GameText.U32(cd, pos + 42);

            int next = pos + 46 + nameLen + extraLen + commentLen;
            if (next > cd.Length) break;
            string entryName = Encoding.UTF8.GetString(cd, pos + 46, nameLen).Replace('\\', '/');
            if (entryName.Equals("sce_sys/param.sfo", StringComparison.OrdinalIgnoreCase) ||
                entryName.Equals("sce_sys/icon0.png", StringComparison.OrdinalIgnoreCase))
            {
                map[entryName] = new ZipEntry(method, comp, uncomp, localOff);
            }
            pos = next;
        }
        return map;
    }

    static byte[] ReadZipEntry(GameBytes file, ZipEntry e, int maxBytes)
    {
        if (e.UncompSize == 0 || e.UncompSize > (uint)maxBytes || e.CompSize > (uint)maxBytes)
            return null;
        byte[] lfh = file.Take(e.LocalOffset, 30);
        if (lfh is null || GameText.U32(lfh, 0) != 0x04034B50u) return null;

        int nameLen = GameText.U16(lfh, 26);
        int extraLen = GameText.U16(lfh, 28);
        long dataOff = e.LocalOffset + 30 + nameLen + extraLen;
        byte[] raw = file.Take(dataOff, (int)e.CompSize);
        if (raw is null) return null;

        if (e.Method == 0) return raw;
        if (e.Method == 8)
        {
            byte[] dst = new byte[e.UncompSize];
            return DiscImages.InflateRaw(raw, raw.Length, dst, dst.Length) == dst.Length ? dst : null;
        }
        return null;
    }
}
