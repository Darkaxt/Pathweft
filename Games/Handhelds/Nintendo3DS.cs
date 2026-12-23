// Ported from rom-properties v2.9: Handheld/Nintendo3DS.cpp, Nintendo3DS_SMDH.cpp, n3ds_structs.h,
// disc/NCCHReader.cpp, disc/CIAReader.cpp, librptexture/decoder/ImageDecoder_N3DS.cpp.
using System.Text;

namespace FileExplorer.Games;

internal sealed class Nintendo3DS : IGameFormat
{
    const uint MagicNcsd = 0x4E435344; // 'NCSD'
    const uint MagicNcch = 0x4E434348; // 'NCCH'
    const uint Magic3dsx = 0x33445358; // '3DSX'
    const uint MagicSmdh = 0x534D4448; // 'SMDH'
    const int SmdhSize = 0x36C0;       // 8256 header + 5760 icons

    static readonly byte[] TileOrder =
    [
         0,  1,  8,  9,  2,  3, 10, 11, 16, 17, 24, 25, 18, 19, 26, 27,
         4,  5, 12, 13,  6,  7, 14, 15, 20, 21, 28, 29, 22, 23, 30, 31,
        32, 33, 40, 41, 34, 35, 42, 43, 48, 49, 56, 57, 50, 51, 58, 59,
        36, 37, 44, 45, 38, 39, 46, 47, 52, 53, 60, 61, 54, 55, 62, 63
    ];

    static readonly string[] LangNames =
    [
        "Japanese", "English", "French", "German", "Italian", "Spanish",
        "Simplified Chinese", "Korean", "Dutch", "Portuguese", "Russian", "Traditional Chinese"
    ];

    public string[] Extensions { get; } = [".3ds", ".cci", ".cia", ".cxi", ".3dsx", ".zcci", ".zcia", ".zcxi", ".z3dsx"];

    public GameInfo Read(GameBytes file, string name)
    {
        var z3ds = Z3DSBytes.Open(file);
        GameBytes src = z3ds ?? file;
        var head = src.Take(0, 512);
        if (head is null) return null;

        if (GameText.U32Big(head, 0) == Magic3dsx)
            return Read3dsx(src, head);
        if (GameText.U32Big(head, 0x100) == MagicNcsd)
            return ReadNcsd(src, head);
        if (GameText.U32Big(head, 0x100) == MagicNcch)
            return ReadNcch(src, 0, src.Length, 9);
        if (IsCia(head, name, z3ds))
            return ReadCia(src, head);
        return null;
    }

    static bool IsCia(byte[] head, string name, Z3DSBytes z3ds)
    {
        bool extOk = (z3ds is not null && z3ds.UnderlyingMagic == 0x43494100)
            || name.EndsWith(".cia", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".zcia", StringComparison.OrdinalIgnoreCase);
        if (!extOk) return false;
        uint hdrSize = GameText.U32(head, 0);
        ushort type = GameText.U16(head, 4);
        ushort ver = GameText.U16(head, 6);
        uint certSize = GameText.U32(head, 8);
        uint ticketSize = GameText.U32(head, 12);
        uint tmdSize = GameText.U32(head, 16);
        return hdrSize == 0x2020 && type == 0 && ver == 0 && certSize == 0xA00
            && (ticketSize % 4 == 0) && ticketSize >= 0x290
            && (tmdSize % 4 == 0) && tmdSize >= 0xA44;
    }

    static GameInfo Read3dsx(GameBytes src, byte[] head)
    {
        ushort hdrSize = GameText.U16(head, 4);
        if (hdrSize < 32) return null;
        SmdhData smdh = null;
        if (hdrSize >= 44)
        {
            uint smdhOff = GameText.U32(head, 0x20);
            uint smdhLen = GameText.U32(head, 0x24);
            if (smdhLen >= SmdhSize) smdh = ReadSmdh(src, smdhOff);
        }
        var info = new GameInfo("Nintendo 3DS", smdh?.Title) { Icon = smdh?.Icon };
        return info
            .With("Publisher", smdh?.Publisher)
            .With("Region", smdh?.Region)
            .With("Languages", smdh?.Languages);
    }

    static GameInfo ReadNcsd(GameBytes src, byte[] head)
    {
        // Reject eMMC dumps (crypt_type[0..7] must be all zero for CCI).
        for (int i = 0x118; i < 0x120; i++)
            if (head[i] != 0) return null;

        int unitShift = 9 + head[0x188 + 6];
        if (unitShift > 20) return null;
        long part0Off = (long)GameText.U32(head, 0x120) << unitShift;
        long part0Len = (long)GameText.U32(head, 0x124) << unitShift;
        if (part0Off > 0x2000 && part0Len >= 0x200 && part0Off + part0Len <= src.Length)
        {
            var ncch = ReadNcch(src, part0Off, part0Len, unitShift);
            if (ncch is not null) return ncch;
        }

        ulong mediaId = GameText.U64(head, 0x108);
        return new GameInfo("Nintendo 3DS")
            .With("Title ID", $"{mediaId:X16}");
    }

    static GameInfo ReadNcch(GameBytes src, long offset, long length, int defaultUnitShift)
    {
        var hdr = src.Take(offset, 0x200);
        if (hdr is null || GameText.U32Big(hdr, 0x100) != MagicNcch) return null;

        ulong titleId = GameText.U64(hdr, 0x108);
        string maker = GameText.Ascii(hdr.AsSpan(0x110, 2));
        ushort version = GameText.U16(hdr, 0x112);
        string productCode = GameText.Ascii(hdr.AsSpan(0x150, 16));
        byte unitShiftByte = hdr[0x188 + 6];
        int unitShift = unitShiftByte != 0 ? 9 + unitShiftByte : defaultUnitShift;
        if (unitShift > 20) unitShift = 9;
        bool noCrypto = (hdr[0x188 + 7] & 0x04) != 0;

        // Many decrypted dumps still carry the flag of the encrypted cartridge: what can be read decides.
        SmdhData smdh = null;
        long exefsOff = (long)GameText.U32(hdr, 0x1A0) << unitShift;
        long exefsSize = (long)GameText.U32(hdr, 0x1A4) << unitShift;
        if (exefsOff > 0 && exefsSize >= 0x200 && exefsOff + exefsSize <= length)
            smdh = ReadExeFsIcon(src, offset + exefsOff, exefsSize);

        var info = new GameInfo("Nintendo 3DS", smdh?.Title) { Icon = smdh?.Icon, Encrypted = !noCrypto && smdh is null };
        return info
            .With("Product code", productCode)
            .With("Title ID", $"{titleId:X16}")
            .With("Region", smdh?.Region)
            .With("Version", FormatVersion(version))
            .With("Publisher", smdh?.Publisher ?? GameTables.NintendoPublisher(maker))
            .With("Languages", smdh?.Languages);
    }

    static GameInfo ReadCia(GameBytes src, byte[] head)
    {
        long hdrSize = Align64(GameText.U32(head, 0));
        long certSize = Align64(GameText.U32(head, 8));
        long ticketSize = Align64(GameText.U32(head, 12));
        long tmdSize = Align64(GameText.U32(head, 16));
        uint metaSize = GameText.U32(head, 20);
        ulong contentSizeU = GameText.U64(head, 24);
        if (contentSizeU > long.MaxValue - 64) return null;
        long contentSize = Align64((long)contentSizeU);

        long tmdStart = hdrSize + certSize + ticketSize;
        long contentStart = tmdStart + tmdSize;
        long metaStart = contentStart + contentSize;

        ulong? titleId = null;
        ushort? titleVer = null;
        bool contentEncrypted = false;
        long bootOff = contentStart;
        long bootLen = 0;

        var tmdSig = src.Take(tmdStart, 4);
        if (tmdSig is not null)
        {
            int sigLen = SigPayloadSize(GameText.U32Big(tmdSig, 0));
            if (sigLen > 0)
            {
                long tmdHdrAt = tmdStart + 4 + sigLen;
                var tmdHdr = src.Take(tmdHdrAt, 0xC4);
                if (tmdHdr is not null)
                {
                    titleId = GameText.U64Big(tmdHdr, 0x4C);
                    titleVer = GameText.U16Big(tmdHdr, 0x9C);
                    ushort count = Math.Min(GameText.U16Big(tmdHdr, 0x9E), (ushort)255);
                    ushort bootIdx = GameText.U16Big(tmdHdr, 0xA0);
                    long chunksAt = tmdHdrAt + 0xC4 + (0x24 * 64);
                    var chunks = count > 0 ? src.Take(chunksAt, count * 0x30) : null;
                    if (chunks is not null)
                    {
                        long curOff = 0;
                        for (int i = 0; i < count; i++)
                        {
                            int p = i * 0x30;
                            ushort idx = GameText.U16Big(chunks, p + 4);
                            ushort type = GameText.U16Big(chunks, p + 6);
                            ulong sz = GameText.U64Big(chunks, p + 8);
                            if (sz > (ulong)src.Length) break;
                            if (idx == bootIdx)
                            {
                                contentEncrypted = (type & 1) != 0;
                                bootOff = contentStart + curOff;
                                bootLen = (long)sz;
                                break;
                            }
                            curOff += Align64((long)sz);
                        }
                    }
                }
            }
        }

        SmdhData smdh = null;
        if (metaSize >= SmdhSize + 0x400 && metaStart + 0x400 + SmdhSize <= src.Length)
            smdh = ReadSmdh(src, metaStart + 0x400);

        GameInfo ncchInfo = !contentEncrypted && bootLen >= 0x200
            ? ReadNcch(src, bootOff, bootLen, 9)
            : null;

        if (ncchInfo is not null)
        {
            if (smdh is not null && (ncchInfo.Title is null || ncchInfo.Icon is null))
            {
                var merged = new GameInfo("Nintendo 3DS", ncchInfo.Title ?? smdh.Title)
                {
                    Icon = ncchInfo.Icon ?? smdh.Icon,
                    Encrypted = ncchInfo.Encrypted
                };
                foreach (var row in ncchInfo.Rows) merged.Rows.Add(row);
                if (!merged.Rows.Any(r => r.Name == "Publisher")) merged.With("Publisher", smdh.Publisher);
                if (!merged.Rows.Any(r => r.Name == "Region")) merged.With("Region", smdh.Region);
                if (!merged.Rows.Any(r => r.Name == "Languages")) merged.With("Languages", smdh.Languages);
                return merged;
            }
            return ncchInfo;
        }

        var info = new GameInfo("Nintendo 3DS", smdh?.Title) { Icon = smdh?.Icon, Encrypted = contentEncrypted };
        return info
            .With("Title ID", titleId is ulong tid ? $"{tid:X16}" : null)
            .With("Region", smdh?.Region)
            .With("Version", titleVer is ushort v ? FormatVersion(v) : null)
            .With("Publisher", smdh?.Publisher)
            .With("Languages", smdh?.Languages);
    }

    static SmdhData ReadExeFsIcon(GameBytes src, long exefsAt, long exefsSize)
    {
        var hdr = src.Take(exefsAt, 0x200);
        if (hdr is null) return null;
        for (int i = 0; i < 10; i++)
        {
            string name = GameText.Ascii(hdr.AsSpan(i * 16, 8));
            if (name != "icon") continue;
            uint off = GameText.U32(hdr, i * 16 + 8);
            uint size = GameText.U32(hdr, i * 16 + 12);
            if (size < SmdhSize || (long)off + size > exefsSize - 0x200) return null;
            return ReadSmdh(src, exefsAt + 0x200 + off);
        }
        return null;
    }

    sealed record SmdhData(string Title, string Publisher, string Region, string Languages, GamePicture Icon);

    static SmdhData ReadSmdh(GameBytes src, long at)
    {
        var data = src.Take(at, SmdhSize);
        if (data is null || GameText.U32Big(data, 0) != MagicSmdh) return null;

        string title = null, publisher = null;
        var langs = new List<string>();
        int[] order = [1, 0, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
        foreach (int lang in order)
        {
            int off = 8 + lang * 512;
            string shortDesc = GameText.Clean(data.AsSpan(off, 128), Encoding.Unicode);
            string longDesc = GameText.Clean(data.AsSpan(off + 128, 256), Encoding.Unicode);
            string pub = GameText.Clean(data.AsSpan(off + 384, 128), Encoding.Unicode);
            string chosen = longDesc ?? shortDesc;
            if (chosen is not null)
            {
                if (title is null) { title = chosen; publisher = pub; }
            }
        }
        for (int i = 0; i < LangNames.Length; i++)
        {
            int off = 8 + i * 512;
            if (GameText.Clean(data.AsSpan(off, 128), Encoding.Unicode) is not null)
                langs.Add(LangNames[i]);
        }

        uint regionBits = GameText.U32(data, 0x2008 + 16);
        string region = FormatRegion(regionBits);
        var icon = DecodeIcon48(data.AsSpan(0x2040 + 24 * 24 * 2, 48 * 48 * 2));
        return new SmdhData(title, publisher, region, langs.Count > 0 ? string.Join(", ", langs) : null, icon);
    }

    internal static GamePicture DecodeIcon48(ReadOnlySpan<byte> rgb565)
    {
        const int w = 48, h = 48;
        var bgra = new byte[w * h * 4];
        int srcPos = 0;
        for (int ty = 0; ty < h / 8; ty++)
        {
            for (int tx = 0; tx < w / 8; tx++)
            {
                for (int i = 0; i < 64; i++)
                {
                    ushort px = GameText.U16(rgb565, srcPos);
                    srcPos += 2;
                    int tileIdx = TileOrder[i];
                    int x = tx * 8 + (tileIdx & 7);
                    int y = ty * 8 + (tileIdx >> 3);
                    int dst = (y * w + x) * 4;
                    int r5 = (px >> 11) & 0x1F;
                    int g6 = (px >> 5) & 0x3F;
                    int b5 = px & 0x1F;
                    bgra[dst + 0] = (byte)((b5 << 3) | (b5 >> 2));
                    bgra[dst + 1] = (byte)((g6 << 2) | (g6 >> 4));
                    bgra[dst + 2] = (byte)((r5 << 3) | (r5 >> 2));
                    bgra[dst + 3] = 255;
                }
            }
        }
        return new GamePicture(w, h, bgra);
    }

    static string FormatRegion(uint bits)
    {
        if (bits == 0) return null;
        if ((bits & 0x7F) == 0x7F) return "Region-Free";
        var parts = new List<string>(7);
        if ((bits & (1u << 0)) != 0) parts.Add("Japan");
        if ((bits & (1u << 1)) != 0) parts.Add("USA");
        if ((bits & (1u << 2)) != 0) parts.Add("Europe");
        if ((bits & (1u << 3)) != 0) parts.Add("Australia");
        if ((bits & (1u << 4)) != 0) parts.Add("China");
        if ((bits & (1u << 5)) != 0) parts.Add("South Korea");
        if ((bits & (1u << 6)) != 0) parts.Add("Taiwan");
        return parts.Count > 0 ? string.Join(", ", parts) : $"0x{bits:X}";
    }

    static string FormatVersion(ushort v) => $"v{v >> 10}.{(v >> 4) & 0x3F}.{v & 0xF}";
    static long Align64(long v) => (v + 63) & ~63L;

    static int SigPayloadSize(uint sigType) => sigType switch
    {
        0x00010000 or 0x00010003 => 0x200 + 0x3C,
        0x00010001 or 0x00010004 => 0x100 + 0x3C,
        0x00010002 or 0x00010005 => 0x3C + 0x40,
        _ => 0
    };
}
