// GAME-11, GAME-14 (docs/GAMES-PICTURES.md): in-memory verification checks for PSP, Wii U and Dreamcast disc pictures.
#if DEBUG
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FileExplorer.Games;

internal static class DiscPicturesChecks
{
    static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    internal static void Run(Action<bool, string> check)
    {
        CheckPspPictures(check);
        CheckWiiUBanner(check);
        CheckPvrDecoder(check);
        CheckDreamcastBanner(check);
    }

    static void CheckPspPictures(Action<bool, string> check)
    {
        var fmt = new PlayStationFormat();
        byte[] sfo = DiscsChecks.BuildTestSfo([("DISC_ID", "ULUS90001"), ("DISC_VERSION", "1.00"), ("TITLE", "Made-Up PSP")]);
        byte[] iconPng = XboxChecks.Png(144, 80), pic0Png = XboxChecks.Png(310, 180), pic1Png = XboxChecks.Png(480, 272);
        byte[] badPng = [0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88];

        // 1. Icon + PIC0, no PIC1
        byte[] iso1 = DiscsChecks.BuildMinimalIso("PSP_1", [], "PSP_GAME", [("PARAM.SFO;1", sfo), ("ICON0.PNG;1", iconPng), ("PIC0.PNG;1", pic0Png)]);
        GameInfo g1 = fmt.Read(new MemBytes(iso1), "p1.iso");
        check(g1 is not null && g1.Icon is not null && g1.Banner is not null && g1.Banner.Bgra.SequenceEqual(pic0Png),
            "PSP with icon and PIC0 (no PIC1)");

        // 2. Only PIC1
        byte[] iso2 = DiscsChecks.BuildMinimalIso("PSP_2", [], "PSP_GAME", [("PARAM.SFO;1", sfo), ("PIC1.PNG;1", pic1Png)]);
        GameInfo g2 = fmt.Read(new MemBytes(iso2), "p2.iso");
        check(g2 is not null && g2.Icon is null && g2.Banner is not null && g2.Banner.Bgra.SequenceEqual(pic1Png),
            "PSP with only PIC1");

        // 3. Damaged PIC0 falls back to PIC1
        byte[] iso3 = DiscsChecks.BuildMinimalIso("PSP_3", [], "PSP_GAME", [("PARAM.SFO;1", sfo), ("ICON0.PNG;1", iconPng), ("PIC0.PNG;1", badPng), ("PIC1.PNG;1", pic1Png)]);
        GameInfo g3 = fmt.Read(new MemBytes(iso3), "p3.iso");
        check(g3 is not null && g3.Icon is not null && g3.Banner is not null && g3.Banner.Bgra.SequenceEqual(pic1Png),
            "PSP damaged PIC0 falls back to PIC1");

        // signed as a PNG, but its pixels are not there
        g3 = fmt.Read(new MemBytes(DiscsChecks.BuildMinimalIso("PSP_4", [], "PSP_GAME", [("PARAM.SFO;1", sfo), ("PIC0.PNG;1", pic0Png[..60]), ("PIC1.PNG;1", pic1Png)])), "p4.iso");
        check(g3?.Banner != null && g3.Banner.Bgra.SequenceEqual(pic1Png), "PSP: a PIC0 that only begins like a picture falls back to PIC1 as well");

        // 4. Film disc (UMD_VIDEO/PARAM.SFO, no PSP_GAME)
        byte[] filmSfo = DiscsChecks.BuildTestSfo([("DISC_ID", "ULUS90002"), ("TITLE", "Made-Up Film")]);
        byte[] isoFilm = DiscsChecks.BuildMinimalIso("UMD_FILM", [], "UMD_VIDEO", [("PARAM.SFO;1", filmSfo), ("ICON0.PNG;1", iconPng), ("PIC0.PNG;1", pic0Png)]);
        GameInfo gf = fmt.Read(new MemBytes(isoFilm), "film.iso");
        check(gf is not null && gf.Console == "PlayStation Portable" && gf.Title == "Made-Up Film"
            && DiscsChecks.HasRow(gf, "Type", "Film")
            && gf.Icon is not null && gf.Icon.Bgra.SequenceEqual(iconPng)
            && gf.Banner is not null && gf.Banner.Bgra.SequenceEqual(pic0Png),
            "PSP UMD_VIDEO film disc with icon and PIC0");
    }

    static void CheckWiiUBanner(Action<bool, string> check)
    {
        var fmt = new WiiUFormat();
        byte[] xml = Encoding.UTF8.GetBytes("<menu><title_id>0005000010200000</title_id><title_version>32</title_version><longname_en>Made-Up Wii U</longname_en><publisher_en>Studio</publisher_en><region>00000002</region></menu>");

        // Square 4x4 32-bit icon
        byte[] iconTga = new byte[18 + 4 * 4 * 4];
        iconTga[2] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(iconTga.AsSpan(12), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(iconTga.AsSpan(14), 4);
        iconTga[16] = 32;
        iconTga[17] = 0x20; // top-down

        // 1280x720 24-bit TGA (2,764,818 bytes -> crosses 43 ZArchive 64 KB blocks), bottom-up
        const int w = 1280, h = 720;
        byte[] tvTga = new byte[18 + w * h * 3];
        tvTga[2] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(tvTga.AsSpan(12), w);
        BinaryPrimitives.WriteUInt16LittleEndian(tvTga.AsSpan(14), h);
        tvTga[16] = 24;
        tvTga[17] = 0x00; // bottom-up: row 0 in file is bottom row (y = h - 1)

        void SetTgaPixel(int x, int y, byte b, byte g, byte r)
        {
            int srcY = h - 1 - y;
            int off = 18 + (srcY * w + x) * 3;
            tvTga[off] = b; tvTga[off + 1] = g; tvTga[off + 2] = r;
        }
        SetTgaPixel(0, 0, 0x10, 0x20, 0x30);             // top-left
        SetTgaPixel(w - 1, 0, 0x40, 0x50, 0x60);         // top-right
        SetTgaPixel(0, h - 1, 0x70, 0x80, 0x90);         // bottom-left
        SetTgaPixel(w - 1, h - 1, 0xA0, 0xB0, 0xC0);     // bottom-right
        SetTgaPixel(w / 2, h / 2, 0x11, 0x22, 0x33);     // middle

        byte[] wua = BuildWuaWithBanner("0005000010200000_v32", xml, iconTga, tvTga);
        GameInfo gi = fmt.Read(new MemBytes(wua), "wide.wua");
        bool pxOk = gi?.Banner is { Width: w, Height: h } b
            && PixelIs(b, 0, 0, 0x10, 0x20, 0x30, 0xFF)
            && PixelIs(b, w - 1, 0, 0x40, 0x50, 0x60, 0xFF)
            && PixelIs(b, 0, h - 1, 0x70, 0x80, 0x90, 0xFF)
            && PixelIs(b, w - 1, h - 1, 0xA0, 0xB0, 0xC0, 0xFF)
            && PixelIs(b, w / 2, h / 2, 0x11, 0x22, 0x33, 0xFF);
        check(gi is not null && gi.Icon is { Width: 4, Height: 4 } && pxOk,
            "Wii U WUA 1280x720 24-bit bootTvTex.tga across 64 KB blocks + square icon");

        // Damaged wide picture -> banner null, icon and text stay
        byte[] badTv = [0x00, 0x00, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x05, 0xD0, 0x02, 24, 0x00, 0x01];
        byte[] wuaBad = BuildWuaWithBanner("0005000010200000_v32", xml, iconTga, badTv);
        GameInfo gib = fmt.Read(new MemBytes(wuaBad), "badwide.wua");
        check(gib is not null && gib.Title == "Made-Up Wii U" && gib.Icon is { Width: 4, Height: 4 } && gib.Banner is null,
            "Wii U WUA damaged bootTvTex.tga keeps icon and text");
    }

    static void CheckPvrDecoder(Action<bool, string> check)
    {
        // Colour values worked out independently:
        // ARGB1555: 0xFC00 -> A=FF, R=FF, G=00, B=00; 0x03E0 -> A=00, R=00, G=FF, B=00; 0x801F -> A=FF, R=00, G=00, B=FF
        // RGB565:   0xF800 -> A=FF, R=FF, G=00, B=00; 0x07E0 -> A=FF, R=00, G=FF, B=00; 0x001F -> A=FF, R=00, G=00, B=FF
        // ARGB4444: 0xF842 -> A=FF, R=88, G=44, B=22

        // 1. Rectangle 2x1 ARGB1555 (with GBIX header)
        byte[] rect = BuildPvr(withGbix: true, pxFormat: 0, imgType: 0x09, w: 2, h: 1, [0x00, 0xFC, 0xE0, 0x03]);
        GamePicture pRect = PvrPicture.Decode(rect);
        check(pRect is { Width: 2, Height: 1 }
            && PixelIs(pRect, 0, 0, 0x00, 0x00, 0xFF, 0xFF)
            && PixelIs(pRect, 1, 0, 0x00, 0xFF, 0x00, 0x00),
            "PVR Rectangle ARGB1555 + GBIX");

        // 2. Square Twiddled 2x2 RGB565: twiddle order (0,0)=0, (0,1)=1, (1,0)=2, (1,1)=3
        byte[] twidPayload = new byte[4 * 2];
        BinaryPrimitives.WriteUInt16LittleEndian(twidPayload.AsSpan(0), 0xF800); // (0,0) red
        BinaryPrimitives.WriteUInt16LittleEndian(twidPayload.AsSpan(2), 0x07E0); // (0,1) green
        BinaryPrimitives.WriteUInt16LittleEndian(twidPayload.AsSpan(4), 0x001F); // (1,0) blue
        BinaryPrimitives.WriteUInt16LittleEndian(twidPayload.AsSpan(6), 0xFFFF); // (1,1) white
        GamePicture pTwid = PvrPicture.Decode(BuildPvr(false, pxFormat: 1, imgType: 0x01, w: 2, h: 2, twidPayload));
        check(pTwid is { Width: 2, Height: 2 }
            && PixelIs(pTwid, 0, 0, 0x00, 0x00, 0xFF, 0xFF)
            && PixelIs(pTwid, 0, 1, 0x00, 0xFF, 0x00, 0xFF)
            && PixelIs(pTwid, 1, 0, 0xFF, 0x00, 0x00, 0xFF)
            && PixelIs(pTwid, 1, 1, 0xFF, 0xFF, 0xFF, 0xFF),
            "PVR Square Twiddled RGB565");

        // 3. Square Twiddled Mipmap (0x02) 2x2 ARGB4444: skip = 2 + 2 = 4 bytes before 2x2 level
        byte[] mip2 = new byte[4 + 8];
        BinaryPrimitives.WriteUInt16LittleEndian(mip2.AsSpan(4), 0xF842); // (0,0)
        GamePicture pMip = PvrPicture.Decode(BuildPvr(false, pxFormat: 2, imgType: 0x02, w: 2, h: 2, mip2));
        check(pMip is { Width: 2, Height: 2 } && PixelIs(pMip, 0, 0, 0x22, 0x44, 0x88, 0xFF),
            "PVR Square Twiddled Mipmap (0x02) ARGB4444");

        // 4. Square Twiddled Mipmap Alt (0x12) 2x2 ARGB4444: skip = 6 + 2 = 8 bytes before 2x2 level
        byte[] mip12 = new byte[8 + 8];
        BinaryPrimitives.WriteUInt16LittleEndian(mip12.AsSpan(8), 0xF842); // (0,0)
        GamePicture pMipAlt = PvrPicture.Decode(BuildPvr(false, pxFormat: 2, imgType: 0x12, w: 2, h: 2, mip12));
        check(pMipAlt is { Width: 2, Height: 2 } && PixelIs(pMipAlt, 0, 0, 0x22, 0x44, 0x88, 0xFF),
            "PVR Square Twiddled Mipmap Alt (0x12) ARGB4444");

        // 5. VQ (0x03) 2x2 RGB565: 1024*2 byte palette + 1 index byte; entry 1 -> (0,0)=p0, (0,1)=p1, (1,0)=p2, (1,1)=p3
        byte[] vq = new byte[2048 + 1];
        BinaryPrimitives.WriteUInt16LittleEndian(vq.AsSpan(8), 0xF800);  // pal[4] -> (0,0) red
        BinaryPrimitives.WriteUInt16LittleEndian(vq.AsSpan(10), 0x07E0); // pal[5] -> (0,1) green
        BinaryPrimitives.WriteUInt16LittleEndian(vq.AsSpan(12), 0x001F); // pal[6] -> (1,0) blue
        BinaryPrimitives.WriteUInt16LittleEndian(vq.AsSpan(14), 0xFFFF); // pal[7] -> (1,1) white
        vq[2048] = 1;
        GamePicture pVq = PvrPicture.Decode(BuildPvr(false, pxFormat: 1, imgType: 0x03, w: 2, h: 2, vq));
        check(pVq is { Width: 2, Height: 2 }
            && PixelIs(pVq, 0, 0, 0x00, 0x00, 0xFF, 0xFF)
            && PixelIs(pVq, 0, 1, 0x00, 0xFF, 0x00, 0xFF)
            && PixelIs(pVq, 1, 0, 0xFF, 0x00, 0x00, 0xFF)
            && PixelIs(pVq, 1, 1, 0xFF, 0xFF, 0xFF, 0xFF),
            "PVR VQ (0x03) RGB565");

        // 6. VQ Mipmap (0x04) 2x2 ARGB1555: 2048-byte palette + 1-byte mipmap + 1 index byte
        byte[] vqMip = new byte[2048 + 1 + 1];
        BinaryPrimitives.WriteUInt16LittleEndian(vqMip.AsSpan(0), 0x801F); // pal[0] -> (0,0) blue
        vqMip[2049] = 0;
        GamePicture pVqMip = PvrPicture.Decode(BuildPvr(false, pxFormat: 0, imgType: 0x04, w: 2, h: 2, vqMip));
        check(pVqMip is { Width: 2, Height: 2 } && PixelIs(pVqMip, 0, 0, 0xFF, 0x00, 0x00, 0xFF),
            "PVR VQ Mipmap (0x04) ARGB1555");

        // 7. Small VQ (0x10) 2x2 ARGB4444: 32*2 = 64-byte palette + 1 index byte
        byte[] svq = new byte[64 + 1];
        BinaryPrimitives.WriteUInt16LittleEndian(svq.AsSpan(0), 0xF842);
        svq[64] = 0;
        GamePicture pSvq = PvrPicture.Decode(BuildPvr(false, pxFormat: 2, imgType: 0x10, w: 2, h: 2, svq));
        check(pSvq is { Width: 2, Height: 2 } && PixelIs(pSvq, 0, 0, 0x22, 0x44, 0x88, 0xFF),
            "PVR Small VQ (0x10) ARGB4444");

        // 8. Small VQ Mipmap (0x11) 2x2 ARGB4444: 64*2 = 128-byte palette + 1 mipmap byte + 1 index byte
        byte[] svqMip = new byte[128 + 1 + 1];
        BinaryPrimitives.WriteUInt16LittleEndian(svqMip.AsSpan(0), 0xF842);
        svqMip[129] = 0;
        GamePicture pSvqMip = PvrPicture.Decode(BuildPvr(false, pxFormat: 2, imgType: 0x11, w: 2, h: 2, svqMip));
        check(pSvqMip is { Width: 2, Height: 2 } && PixelIs(pSvqMip, 0, 0, 0x22, 0x44, 0x88, 0xFF),
            "PVR Small VQ Mipmap (0x11) ARGB4444");

        // 9. Hostile inputs -> null
        check(PvrPicture.Decode(BuildPvr(false, 0, 0x09, 2048, 2, new byte[2048 * 2 * 2])) is null, "PVR > 1024 -> null");
        check(PvrPicture.Decode(BuildPvr(false, 0, 0x01, 3, 3, new byte[18])) is null, "PVR non-pow2 twiddled -> null");
        byte[] badSvq = (byte[])svq.Clone();
        badSvq[64] = 200; // out of 8-codebook SmallVQ range
        check(PvrPicture.Decode(BuildPvr(false, 2, 0x10, 2, 2, badSvq)) is null, "PVR SmallVQ out-of-range index -> null");
    }

    static void CheckDreamcastBanner(Action<bool, string> check)
    {
        var fmt = new DreamcastFormat();
        byte[] pvr = BuildPvr(true, pxFormat: 1, imgType: 0x09, w: 2, h: 2, [0x00, 0xF8, 0xE0, 0x07, 0x1F, 0x00, 0xFF, 0xFF]);

        // 1. Found by FirstSector = 45000
        byte[] dc45 = BuildDreamcastTrack("DC FIRST", firstSector: 45000, rootLba: 45018, fileLba: 45020, pvr, includeSelfDot: true);
        var track45 = new MemBytes(dc45) { FirstSector = 45000 };
        GameInfo g1 = fmt.Read(track45, "disc.gdi");
        check(g1 is not null && g1.Title == "DC FIRST" && g1.Banner is { Width: 2, Height: 2 } && PixelIs(g1.Banner, 0, 0, 0, 0, 255, 255),
            "Dreamcast 0GDTEX.PVR found by FirstSector 45000");

        // 2. Found by self-naming root entry (".") when FirstSector is unknown (-1)
        byte[] dcDot = BuildDreamcastTrack("DC SELF", firstSector: 45000, rootLba: 45018, fileLba: 45020, pvr, includeSelfDot: true);
        GameInfo g2 = fmt.Read(new MemBytes(dcDot), "lone.bin");
        check(g2 is not null && g2.Title == "DC SELF" && g2.Banner is { Width: 2, Height: 2 },
            "Dreamcast 0GDTEX.PVR found by self-naming root entry");

        // 3. In a later track through TrackAt (both root folder and file in later track)
        byte[] dcTrack1 = BuildDreamcastTrack("DC LATER", firstSector: 45000, rootLba: 60000, fileLba: 60002, null, includeSelfDot: false);
        var laterTrack = new byte[4 * 2048];
        DiscsChecks.WriteIsoEntry(laterTrack, 0, "0GDTEX.PVR;1", 60002, (uint)pvr.Length, isDir: false);
        pvr.CopyTo(laterTrack, 2 * 2048);
        var trackWithLater = new MemBytes(dcTrack1)
        {
            FirstSector = 45000,
            TrackAt = sector => sector >= 60000 ? new MemBytes(laterTrack) { FirstSector = 60000 } : null,
        };
        GameInfo g3 = fmt.Read(trackWithLater, "multi.gdi");
        check(g3 is not null && g3.Title == "DC LATER" && g3.Banner is { Width: 2, Height: 2 },
            "Dreamcast 0GDTEX.PVR and root folder in later track through TrackAt");

        // 4. Through a CDI (start_lba = 11702, pregap = 0)
        byte[] dcCdiTrack = BuildDreamcastTrack("DC CDI", firstSector: 11702, rootLba: 11720, fileLba: 11722, pvr, includeSelfDot: true);
        byte[] cdi = BuildMinimalCdi(dcCdiTrack, startLba: 11702);
        GameInfo g4 = fmt.Read(new MemBytes(cdi), "game.cdi");
        check(g4 is not null && g4.Title == "DC CDI" && g4.Banner is { Width: 2, Height: 2 },
            "Dreamcast 0GDTEX.PVR through CDI with track FirstSector");
        GameInfo g4b = fmt.Read(new MemBytes(BuildMinimalCdi(dcCdiTrack, startLba: 11852)), "game.cdi");
        check(g4b?.Banner is { Width: 2, Height: 2 }, "Dreamcast: a CDI that counts the pause before the track; the root folder's own entry decides");

        // 5. Without the picture
        byte[] dcNoPic = BuildDreamcastTrack("DC NOPIC", firstSector: 45000, rootLba: 45018, fileLba: 45020, null, includeSelfDot: true);
        GameInfo g5 = fmt.Read(new MemBytes(dcNoPic) { FirstSector = 45000 }, "nopic.gdi");
        check(g5 is not null && g5.Title == "DC NOPIC" && g5.Banner is null,
            "Dreamcast without 0GDTEX.PVR keeps text rows");
    }

    static bool PixelIs(GamePicture pic, int x, int y, byte b, byte g, byte r, byte a)
    {
        int i = (y * pic.Width + x) * 4;
        return pic.Bgra[i] == b && pic.Bgra[i + 1] == g && pic.Bgra[i + 2] == r && pic.Bgra[i + 3] == a;
    }

    internal static byte[] BuildPvr(bool withGbix, byte pxFormat, byte imgType, ushort w, ushort h, byte[] payload)
    {
        int gbixLen = withGbix ? 16 : 0;
        var buf = new byte[gbixLen + 16 + payload.Length];
        if (withGbix)
        {
            Encoding.ASCII.GetBytes("GBIX").CopyTo(buf, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), 8);
        }
        Encoding.ASCII.GetBytes("PVRT").CopyTo(buf, gbixLen);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(gbixLen + 4), (uint)(8 + payload.Length));
        buf[gbixLen + 8] = pxFormat;
        buf[gbixLen + 9] = imgType;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(gbixLen + 12), w);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(gbixLen + 14), h);
        payload.CopyTo(buf, gbixLen + 16);
        return buf;
    }

    internal static byte[] BuildDreamcastTrack(string title, long firstSector, uint rootLba, uint fileLba, byte[] pvr, bool includeSelfDot)
    {
        var track = new byte[24 * 2048];
        Encoding.ASCII.GetBytes("SEGA SEGAKATANA ").CopyTo(track, 0);
        Encoding.ASCII.GetBytes(title).CopyTo(track, 0x80);

        int pvd = 16 * 2048;
        track[pvd] = 1;
        Encoding.ASCII.GetBytes("CD001").CopyTo(track, pvd + 1);
        track[pvd + 6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(track.AsSpan(pvd + 128), 2048);
        track[pvd + 156] = 34;
        BinaryPrimitives.WriteUInt32LittleEndian(track.AsSpan(pvd + 156 + 2), rootLba);
        BinaryPrimitives.WriteUInt32LittleEndian(track.AsSpan(pvd + 156 + 10), 2048);

        long relRoot = (long)rootLba - firstSector;
        if (relRoot >= 0 && (relRoot + 1) * 2048 <= track.Length)
        {
            int pos = (int)(relRoot * 2048);
            if (includeSelfDot)
                pos += DiscsChecks.WriteIsoEntry(track, pos, "\0", rootLba, 2048, isDir: true);
            if (pvr is not null)
            {
                DiscsChecks.WriteIsoEntry(track, pos, "0GDTEX.PVR;1", fileLba, (uint)pvr.Length, isDir: false);
                long relFile = (long)fileLba - firstSector;
                if (relFile >= 0 && relFile * 2048 + pvr.Length <= track.Length)
                    pvr.CopyTo(track, (int)(relFile * 2048));
            }
        }
        return track;
    }

    internal static byte[] BuildMinimalCdi(byte[] trackData, uint startLba)
    {
        uint sectors = (uint)(trackData.Length / 2048);
        using var meta = new MemoryStream();
        void W16(ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); meta.Write(b); }
        void W32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); meta.Write(b); }

        W16(1); // sessions
        W16(1); // tracks
        W32(0); // temp
        byte[] mark = [0, 0, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF];
        meta.Write(mark);
        meta.Write(mark);
        meta.Write(new byte[4]);
        meta.WriteByte(0); // filename_length = 0
        meta.Write(new byte[19]);
        W32(0); // marker != 0x80000000
        W16(1); // num_indexes = 1 (no pregap)
        W32(sectors);
        // 50-byte lengthFields
        var lf = new byte[50];
        BinaryPrimitives.WriteUInt32LittleEndian(lf.AsSpan(6), 1);         // mode = 1 (data)
        BinaryPrimitives.WriteUInt32LittleEndian(lf.AsSpan(22), startLba); // start_lba
        BinaryPrimitives.WriteUInt32LittleEndian(lf.AsSpan(26), sectors);  // total_length
        BinaryPrimitives.WriteUInt32LittleEndian(lf.AsSpan(46), 0);        // read_mode = 0 (2048)
        meta.Write(lf);
        meta.Write(new byte[29 + 5]);
        W32(0); // extra != 0xFFFFFFFF
        meta.Write(new byte[13]); // session footer (v3.5)

        byte[] metaBytes = meta.ToArray();
        var cdi = new byte[trackData.Length + metaBytes.Length + 8];
        trackData.CopyTo(cdi, 0);
        metaBytes.CopyTo(cdi, trackData.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(cdi.AsSpan(cdi.Length - 8), 0x80000006u); // CDI_V35
        BinaryPrimitives.WriteUInt32LittleEndian(cdi.AsSpan(cdi.Length - 4), (uint)(metaBytes.Length + 8));
        return cdi;
    }

    internal static byte[] BuildWuaWithBanner(string titleDir, byte[] xml, byte[] iconTga, byte[] bannerTga)
    {
        int totalData = xml.Length + iconTga.Length + bannerTga.Length;
        int blockCount = (totalData + 65535) / 65536;
        var data = new byte[blockCount * 65536];
        xml.CopyTo(data, 0);
        iconTga.CopyTo(data, xml.Length);
        bannerTga.CopyTo(data, xml.Length + iconTga.Length);

        int recCount = (blockCount + 15) / 16;
        var recs = new byte[recCount * 40];
        for (int r = 0; r < recCount; r++)
        {
            BinaryPrimitives.WriteUInt64BigEndian(recs.AsSpan(r * 40), (ulong)r * 16 * 65536);
            for (int s = 0; s < 16 && r * 16 + s < blockCount; s++)
                BinaryPrimitives.WriteUInt16BigEndian(recs.AsSpan(r * 40 + 8 + s * 2), 65535); // uncompressed 64 KB
        }

        using var namesMs = new MemoryStream();
        int AddName(string s)
        {
            int pos = (int)namesMs.Position;
            byte[] b = Encoding.UTF8.GetBytes(s);
            namesMs.WriteByte((byte)b.Length);
            namesMs.Write(b);
            return pos;
        }
        int nTitle = AddName(titleDir), nMeta = AddName("meta");
        int nXml = AddName("meta.xml"), nIcon = AddName("iconTex.tga"), nTv = AddName("bootTvTex.tga");
        byte[] names = namesMs.ToArray();

        var tree = new byte[6 * 16];
        void PutDir(int idx, int nameOff, uint start, uint count)
        {
            BinaryPrimitives.WriteUInt32BigEndian(tree.AsSpan(idx * 16), (uint)nameOff);
            BinaryPrimitives.WriteUInt32BigEndian(tree.AsSpan(idx * 16 + 4), start);
            BinaryPrimitives.WriteUInt32BigEndian(tree.AsSpan(idx * 16 + 8), count);
        }
        void PutFile(int idx, int nameOff, uint off, uint sz)
        {
            BinaryPrimitives.WriteUInt32BigEndian(tree.AsSpan(idx * 16), 0x80000000U | (uint)nameOff);
            BinaryPrimitives.WriteUInt32BigEndian(tree.AsSpan(idx * 16 + 4), off);
            BinaryPrimitives.WriteUInt32BigEndian(tree.AsSpan(idx * 16 + 8), sz);
        }
        PutDir(0, 0, 1, 1);
        PutDir(1, nTitle, 2, 1);
        PutDir(2, nMeta, 3, 3);
        PutFile(3, nXml, 0, (uint)xml.Length);
        PutFile(4, nIcon, (uint)xml.Length, (uint)iconTga.Length);
        PutFile(5, nTv, (uint)(xml.Length + iconTga.Length), (uint)bannerTga.Length);

        long dataOff = 0, recOff = data.Length, nameOff = recOff + recs.Length, treeOff = nameOff + names.Length;
        long footerOff = treeOff + tree.Length;
        var wua = new byte[footerOff + 144];
        data.CopyTo(wua, (int)dataOff);
        recs.CopyTo(wua, (int)recOff);
        names.CopyTo(wua, (int)nameOff);
        tree.CopyTo(wua, (int)treeOff);

        void PutSec(int fOff, long off, long sz)
        {
            BinaryPrimitives.WriteUInt64BigEndian(wua.AsSpan((int)footerOff + fOff), (ulong)off);
            BinaryPrimitives.WriteUInt64BigEndian(wua.AsSpan((int)footerOff + fOff + 8), (ulong)sz);
        }
        PutSec(0, dataOff, data.Length);
        PutSec(16, recOff, recs.Length);
        PutSec(32, nameOff, names.Length);
        PutSec(48, treeOff, tree.Length);
        BinaryPrimitives.WriteUInt64BigEndian(wua.AsSpan((int)footerOff + 128), (ulong)wua.Length);
        BinaryPrimitives.WriteUInt32BigEndian(wua.AsSpan((int)footerOff + 136), 0x61BF3A01);
        BinaryPrimitives.WriteUInt32BigEndian(wua.AsSpan((int)footerOff + 140), 0x169F52D6);
        return wua;
    }

    sealed class MemBytes(byte[] data) : GameBytes
    {
        internal override long Length => data.Length;
        internal override int Read(long at, Span<byte> into)
        {
            if (at < 0 || at >= data.Length) return 0;
            int n = (int)Math.Min(into.Length, data.Length - at);
            data.AsSpan((int)at, n).CopyTo(into);
            return n;
        }
    }
}
#endif
