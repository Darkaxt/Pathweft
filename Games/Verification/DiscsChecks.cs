// GAME-04, GAME-07 (docs/GAMES.md): in-memory verification checks for disc containers and Nintendo/Sony disc readers.
#if DEBUG
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FileExplorer.Games;

internal static class DiscsChecks
{
    internal static void Run(Action<bool, string> check)
    {
        CheckContainers(check);
        CheckGameCubeAndWii(check);
        CheckWiiU(check);
        CheckPlayStation(check);
    }

    static void CheckContainers(Action<bool, string> check)
    {
        // 1. CisoGcnReader: 2 logical blocks (32 KB each), only block 0 read.
        var ciso = new byte[0x8000 + 2 * 0x8000];
        Encoding.ASCII.GetBytes("CISO").CopyTo(ciso, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(ciso.AsSpan(4), 0x8000);
        ciso[8] = 1; ciso[9] = 1;
        ciso[0x8000] = 0xAB; ciso[0x10000] = 0xCD;
        var cisoTrack = new CountingBytes(ciso);
        GameBytes cisoDisc = DiscImages.Open(cisoTrack);
        byte[] b0 = cisoDisc.Take(0, 4);
        check(b0 is not null && b0[0] == 0xAB && cisoTrack.MaxOffsetRead <= 0x10000, "CisoGcnReader reads only needed block");

        // 2. GczReader: 2 blocks (16 KB each), block 0 zlib-compressed, block 1 uncompressed.
        byte[] rawBlock0 = new byte[16384];
        rawBlock0[0] = 0x5A;
        byte[] z0 = CompressZlib(rawBlock0);
        byte[] rawBlock1 = new byte[16384];
        rawBlock1[0] = 0x99;
        var gcz = new byte[32 + 2 * 8 + 2 * 4 + z0.Length + 16384];
        BinaryPrimitives.WriteUInt32LittleEndian(gcz.AsSpan(0), 0xB10BC001);
        BinaryPrimitives.WriteUInt64LittleEndian(gcz.AsSpan(8), (ulong)(z0.Length + 16384));
        BinaryPrimitives.WriteUInt64LittleEndian(gcz.AsSpan(16), 32768);
        BinaryPrimitives.WriteUInt32LittleEndian(gcz.AsSpan(24), 16384);
        BinaryPrimitives.WriteUInt32LittleEndian(gcz.AsSpan(28), 2);
        BinaryPrimitives.WriteUInt64LittleEndian(gcz.AsSpan(32), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(gcz.AsSpan(40), (1UL << 63) | (ulong)z0.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(gcz.AsSpan(48), DiscImages.Adler32(z0));
        z0.CopyTo(gcz, 56);
        rawBlock1.CopyTo(gcz, 56 + z0.Length);
        var gczTrack = new CountingBytes(gcz);
        GameBytes gczDisc = DiscImages.Open(gczTrack);
        byte[] gb0 = gczDisc.Take(0, 4);
        check(gb0 is not null && gb0[0] == 0x5A && gczTrack.MaxOffsetRead <= 56 + z0.Length, "GczReader reads only needed block");

        // 3. WbfsReader: 2 WBFS sectors of 2 MB, as real files have.
        const int Sector = 2 << 20;
        var wbfs = new byte[2 * Sector + 0x100];
        Encoding.ASCII.GetBytes("WBFS").CopyTo(wbfs, 0);
        BinaryPrimitives.WriteUInt32BigEndian(wbfs.AsSpan(4), (uint)(wbfs.Length / 512));
        wbfs[8] = 9;  // hd_sec_sz = 512
        wbfs[9] = 21; // wbfs_sec_sz = 2 MB
        wbfs[12] = 1; // disc 0 present
        // disc_info at offset 512; wlba_table at 512 + 0x100
        BinaryPrimitives.WriteUInt16BigEndian(wbfs.AsSpan(512 + 0x100), 1);     // block 0 -> phys 1
        BinaryPrimitives.WriteUInt16BigEndian(wbfs.AsSpan(512 + 0x102), 2);     // block 1 -> phys 2
        wbfs[Sector] = 0x77; wbfs[2 * Sector] = 0x88;
        var wbfsTrack = new CountingBytes(wbfs);
        GameBytes wbfsDisc = DiscImages.Open(wbfsTrack);
        byte[] wb0 = wbfsDisc.Take(0, 4);
        check(wb0 is not null && wb0[0] == 0x77 && wbfsTrack.MaxOffsetRead <= 2 * Sector, "WbfsReader reads only needed block");

        // 4. WuxReader: 2 sectors (256 bytes each).
        var wux = new byte[256 + 2 * 256];
        Encoding.ASCII.GetBytes("WUX0").CopyTo(wux, 0);
        BinaryPrimitives.WriteUInt32BigEndian(wux.AsSpan(4), 0x2ED09910);
        BinaryPrimitives.WriteUInt32LittleEndian(wux.AsSpan(8), 256);
        BinaryPrimitives.WriteUInt64LittleEndian(wux.AsSpan(16), 512);
        BinaryPrimitives.WriteUInt32LittleEndian(wux.AsSpan(32), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(wux.AsSpan(36), 1);
        wux[256] = 0x42; wux[512] = 0x43;
        var wuxTrack = new CountingBytes(wux);
        GameBytes wuxDisc = DiscImages.Open(wuxTrack);
        byte[] wub0 = wuxDisc.Take(0, 4);
        check(wub0 is not null && wub0[0] == 0x42 && wuxTrack.MaxOffsetRead <= 512, "WuxReader reads only needed block");

        // 5. CisoPspReader (CISO v1 raw deflate): 2 blocks of 2048 bytes.
        byte[] pspBlk0 = new byte[2048]; pspBlk0[0] = 0x33;
        byte[] pspZ0 = CompressRawDeflate(pspBlk0);
        int pspDataOff = 0x18 + 3 * 4;
        var cso = new byte[pspDataOff + pspZ0.Length + 2048];
        Encoding.ASCII.GetBytes("CISO").CopyTo(cso, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(cso.AsSpan(4), 0x18);
        BinaryPrimitives.WriteUInt64LittleEndian(cso.AsSpan(8), 4096);
        BinaryPrimitives.WriteUInt32LittleEndian(cso.AsSpan(16), 2048);
        cso[20] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(cso.AsSpan(0x18), (uint)pspDataOff);
        BinaryPrimitives.WriteUInt32LittleEndian(cso.AsSpan(0x1C), 0x80000000U | (uint)(pspDataOff + pspZ0.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(cso.AsSpan(0x20), (uint)cso.Length);
        pspZ0.CopyTo(cso, pspDataOff);
        var csoTrack = new CountingBytes(cso);
        GameBytes csoDisc = DiscImages.Open(csoTrack);
        byte[] cb0 = csoDisc.Take(0, 4);
        check(cb0 is not null && cb0[0] == 0x33 && csoTrack.MaxOffsetRead <= pspDataOff + pspZ0.Length, "CisoPspReader reads only needed block");

        // 6. Cdrom2352Reader: 2 raw 2352-byte Mode 1 sectors.
        var rawCd = new byte[2 * 2352];
        byte[] sync = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];
        sync.CopyTo(rawCd, 0); rawCd[15] = 1; rawCd[16] = 0x61;
        sync.CopyTo(rawCd, 2352); rawCd[2352 + 15] = 1; rawCd[2352 + 16] = 0x62;
        var cdTrack = new CountingBytes(rawCd);
        GameBytes cdDisc = DiscImages.Open(cdTrack);
        byte[] cdb0 = cdDisc.Take(0, 4);
        check(cdb0 is not null && cdb0[0] == 0x61 && cdTrack.MaxOffsetRead <= 2352, "Cdrom2352Reader reads only needed sector");
    }

    static void CheckGameCubeAndWii(Action<bool, string> check)
    {
        var fmt = new GameCubeWiiFormat();

        // Good GameCube ISO with opening.bnr
        var gcn = new byte[0x4000];
        Encoding.ASCII.GetBytes("GALE01").CopyTo(gcn, 0);
        gcn[6] = 0; gcn[7] = 2;
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x1C), 0xC2339F3D);
        Encoding.ASCII.GetBytes("Test Game").CopyTo(gcn, 0x20);
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x424), 0x1000); // FST offset
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x428), 0x40);   // FST size
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x458), 1);      // USA
        // FST at 0x1000: 2 entries (root + opening.bnr)
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x1008), 2);
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x100C), 0);      // file, nameOff=0
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x1010), 0x2000); // bnr offset
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x1014), 0x1960); // bnr size
        Encoding.ASCII.GetBytes("opening.bnr\0").CopyTo(gcn, 0x1018);
        Encoding.ASCII.GetBytes("BNR1").CopyTo(gcn, 0x2000);
        BinaryPrimitives.WriteUInt16BigEndian(gcn.AsSpan(0x2020), 0xFC00); // opaque red pixel

        GameInfo gi = fmt.Read(new MemBytes(gcn), "test.gcm");
        check(gi is not null && gi.Console == "Nintendo GameCube" && gi.Title == "Test Game"
            && HasRow(gi, "Product code", "GALE01") && HasRow(gi, "Publisher", "Nintendo")
            && HasRow(gi, "Region", "USA") && HasRow(gi, "Version", "1.02")
            && gi.Banner is not null && gi.Banner.Width == 96 && gi.Banner.Height == 32, "GameCube ISO good + banner");

        // Good Wii RVZ header-only
        var rvz = new byte[0x100];
        Encoding.ASCII.GetBytes("RVZ\x01").CopyTo(rvz, 0);
        Encoding.ASCII.GetBytes("RMGE01").CopyTo(rvz, 0x58);
        BinaryPrimitives.WriteUInt32BigEndian(rvz.AsSpan(0x58 + 0x18), 0x5D1C9EA3);
        Encoding.ASCII.GetBytes("Test Wii Game").CopyTo(rvz, 0x58 + 0x20);
        GameInfo wi = fmt.Read(new MemBytes(rvz), "test.rvz");
        check(wi is not null && wi.Console == "Nintendo Wii" && wi.Title == "Test Wii Game" && wi.Encrypted, "Wii RVZ header-only");

        // Truncated, over-promising FST, and non-game ISO
        check(fmt.Read(new MemBytes(gcn[..0x40]), "cut.gcm") is null, "GameCube truncated -> null");
        var badFst = (byte[])gcn.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(badFst.AsSpan(0x424), 0x7FFF0000);
        GameInfo bfi = fmt.Read(new MemBytes(badFst), "badfst.gcm");
        check(bfi is not null && bfi.Banner is null, "GameCube over-promising FST -> safe without banner");
        check(fmt.Read(new MemBytes(new byte[0x1000]), "other.iso") is null, "Non-game .iso -> null for GameCubeWii");
    }

    static void CheckWiiU(Action<bool, string> check)
    {
        var fmt = new WiiUFormat();

        // Good WUD header
        var wud = new byte[0x20000];
        Encoding.ASCII.GetBytes("WUP-P-TEST-00-551USA-0").CopyTo(wud, 0);
        BinaryPrimitives.WriteUInt32BigEndian(wud.AsSpan(0x10000), 0xCC549EB9);
        GameInfo wudi = fmt.Read(new MemBytes(wud), "test.wud");
        check(wudi is not null && wudi.Console == "Nintendo Wii U" && HasRow(wudi, "Product code", "WUP-P-TEST")
            && HasRow(wudi, "Region", "USA") && HasRow(wudi, "Version", "00"), "Wii U WUD good");

        // Good WUA (ZArchive with uncompressed 64 KB block containing meta.xml and 2x2 iconTex.tga)
        byte[] xml = Encoding.UTF8.GetBytes("<menu><title_id>0005000010100000</title_id><title_version>16</title_version><longname_en>Test Wii U Game</longname_en><publisher_en>Nintendo</publisher_en><region>00000002</region></menu>");
        byte[] tga = new byte[18 + 2 * 2 * 4];
        tga[2] = 2; BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(14), 2); tga[16] = 32; tga[17] = 0x20;
        byte[] wua = BuildTestWua("0005000010100000_v16", xml, tga);
        GameInfo wuai = fmt.Read(new MemBytes(wua), "test.wua");
        check(wuai is not null && wuai.Title == "Test Wii U Game" && HasRow(wuai, "Title ID", "0005000010100000")
            && HasRow(wuai, "Publisher", "Nintendo") && HasRow(wuai, "Region", "USA")
            && wuai.Icon is not null && wuai.Icon.Width == 2 && wuai.Icon.Height == 2, "Wii U WUA good + icon");

        // Truncated, over-promising, non-game
        check(fmt.Read(new MemBytes(wud[..0x100]), "cut.wud") is null, "Wii U WUD truncated -> null");
        var badWua = (byte[])wua.Clone();
        BinaryPrimitives.WriteUInt64BigEndian(badWua.AsSpan(badWua.Length - 16), (ulong)badWua.Length * 10);
        check(fmt.Read(new MemBytes(badWua), "bad.wua") is null, "Wii U WUA over-promising -> null");
        check(fmt.Read(new MemBytes(new byte[0x20000]), "other.wud") is null, "Non-game .wud -> null");
    }

    static void CheckPlayStation(Action<bool, string> check)
    {
        var fmt = new PlayStationFormat();

        // Good PS2 ISO
        byte[] cnf = Encoding.ASCII.GetBytes("BOOT2 = cdrom0:\\SLUS_200.62;1\r\nVER = 1.00\r\n");
        byte[] ps2Iso = BuildMinimalIso("TEST_PS2", [("SYSTEM.CNF;1", cnf)], null, null);
        GameInfo ps2 = fmt.Read(new MemBytes(ps2Iso), "test.iso");
        check(ps2 is not null && ps2.Console == "PlayStation 2" && HasRow(ps2, "Product code", "SLUS-20062")
            && HasRow(ps2, "Region", "USA") && HasRow(ps2, "Version", "1.00"), "PS2 ISO good");

        // Good PSP ISO with PARAM.SFO and ICON0.PNG
        byte[] sfo = BuildTestSfo([("DISC_ID", "ULUS10001"), ("DISC_VERSION", "1.01"), ("PSP_SYSTEM_VER", "2.00"), ("TITLE", "Test PSP Game")]);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00];
        byte[] pspIso = BuildMinimalIso("TEST_PSP", [], "PSP_GAME", [("PARAM.SFO;1", sfo), ("ICON0.PNG;1", png)]);
        GameInfo psp = fmt.Read(new MemBytes(pspIso), "test.iso");
        check(psp is not null && psp.Console == "PlayStation Portable" && psp.Title == "Test PSP Game"
            && HasRow(psp, "Product code", "ULUS-10001") && HasRow(psp, "Region", "USA")
            && HasRow(psp, "Firmware", "2.00") && psp.Icon is not null && psp.Icon.Width == 0 && psp.Icon.Bgra.Length == png.Length,
            "PSP ISO good + raw PNG icon");

        // Truncated, over-promising, and plain non-game ISO
        check(fmt.Read(new MemBytes(ps2Iso[..0x4000]), "cut.iso") is null, "PlayStation truncated -> null");
        byte[] nonGameIso = BuildMinimalIso("WIN_DISC", [("README.TXT;1", "hello"u8.ToArray())], null, null);
        check(fmt.Read(new MemBytes(nonGameIso), "windows.iso") is null, "Plain non-game ISO -> null");
    }

    static bool HasRow(GameInfo info, string name, string value) =>
        info.Rows.Any(r => r.Name == name && r.Value == value);

    static byte[] CompressZlib(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var zs = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true)) zs.Write(data);
        return ms.ToArray();
    }

    static byte[] CompressRawDeflate(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true)) ds.Write(data);
        return ms.ToArray();
    }

    static byte[] BuildTestWua(string titleDir, byte[] xml, byte[] tga)
    {
        var block = new byte[65536];
        xml.CopyTo(block, 0);
        tga.CopyTo(block, xml.Length);

        var rec = new byte[40];
        BinaryPrimitives.WriteUInt16BigEndian(rec.AsSpan(8), 65535); // size - 1 = 65535 -> uncompressed

        using var namesMs = new MemoryStream();
        int AddName(string s)
        {
            int pos = (int)namesMs.Position;
            byte[] b = Encoding.UTF8.GetBytes(s);
            namesMs.WriteByte((byte)b.Length);
            namesMs.Write(b);
            return pos;
        }
        int nTitle = AddName(titleDir), nMeta = AddName("meta"), nXml = AddName("meta.xml"), nIcon = AddName("iconTex.tga");
        byte[] names = namesMs.ToArray();

        // Tree: 0=root(1,1), 1=titleDir(2,1), 2=meta(3,2), 3=meta.xml, 4=iconTex.tga
        var tree = new byte[5 * 16];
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
        PutDir(0, 0, 1, 1); PutDir(1, nTitle, 2, 1); PutDir(2, nMeta, 3, 2);
        PutFile(3, nXml, 0, (uint)xml.Length); PutFile(4, nIcon, (uint)xml.Length, (uint)tga.Length);

        long dataOff = 0, recOff = block.Length, nameOff = recOff + rec.Length, treeOff = nameOff + names.Length;
        long footerOff = treeOff + tree.Length;
        var wua = new byte[footerOff + 144];
        block.CopyTo(wua, (int)dataOff); rec.CopyTo(wua, (int)recOff);
        names.CopyTo(wua, (int)nameOff); tree.CopyTo(wua, (int)treeOff);

        void PutSec(int fOff, long off, long sz)
        {
            BinaryPrimitives.WriteUInt64BigEndian(wua.AsSpan((int)footerOff + fOff), (ulong)off);
            BinaryPrimitives.WriteUInt64BigEndian(wua.AsSpan((int)footerOff + fOff + 8), (ulong)sz);
        }
        PutSec(0, dataOff, block.Length); PutSec(16, recOff, rec.Length);
        PutSec(32, nameOff, names.Length); PutSec(48, treeOff, tree.Length);
        BinaryPrimitives.WriteUInt64BigEndian(wua.AsSpan((int)footerOff + 128), (ulong)wua.Length);
        BinaryPrimitives.WriteUInt32BigEndian(wua.AsSpan((int)footerOff + 136), 0x61BF3A01);
        BinaryPrimitives.WriteUInt32BigEndian(wua.AsSpan((int)footerOff + 140), 0x169F52D6);
        return wua;
    }

    static byte[] BuildMinimalIso(string volId, (string name, byte[] data)[] rootFiles, string subDirName, (string name, byte[] data)[] subFiles)
    {
        var iso = new byte[32 * 2048];
        int pvd = 16 * 2048;
        iso[pvd] = 1; Encoding.ASCII.GetBytes("CD001").CopyTo(iso, pvd + 1); iso[pvd + 6] = 1;
        Encoding.ASCII.GetBytes(volId).CopyTo(iso, pvd + 40);
        BinaryPrimitives.WriteUInt16LittleEndian(iso.AsSpan(pvd + 128), 2048);
        iso[pvd + 156] = 34;
        BinaryPrimitives.WriteUInt32LittleEndian(iso.AsSpan(pvd + 156 + 2), 18);   // root LBA
        BinaryPrimitives.WriteUInt32LittleEndian(iso.AsSpan(pvd + 156 + 10), 2048); // root size

        int nextLba = 20;
        int rootPos = 18 * 2048;
        foreach (var (fn, fd) in rootFiles)
        {
            fd.CopyTo(iso, nextLba * 2048);
            rootPos += WriteIsoEntry(iso, rootPos, fn, (uint)nextLba, (uint)fd.Length, isDir: false);
            nextLba++;
        }
        if (subDirName is not null && subFiles is not null)
        {
            WriteIsoEntry(iso, rootPos, subDirName, 19, 2048, isDir: true);
            int subPos = 19 * 2048;
            foreach (var (fn, fd) in subFiles)
            {
                fd.CopyTo(iso, nextLba * 2048);
                subPos += WriteIsoEntry(iso, subPos, fn, (uint)nextLba, (uint)fd.Length, isDir: false);
                nextLba++;
            }
        }
        return iso;
    }

    static int WriteIsoEntry(byte[] iso, int pos, string name, uint lba, uint size, bool isDir)
    {
        byte[] nb = Encoding.ASCII.GetBytes(name);
        int len = 33 + nb.Length;
        if ((len & 1) != 0) len++;
        iso[pos] = (byte)len;
        BinaryPrimitives.WriteUInt32LittleEndian(iso.AsSpan(pos + 2), lba);
        BinaryPrimitives.WriteUInt32LittleEndian(iso.AsSpan(pos + 10), size);
        iso[pos + 25] = isDir ? (byte)0x02 : (byte)0x00;
        iso[pos + 32] = (byte)nb.Length;
        nb.CopyTo(iso, pos + 33);
        return len;
    }

    static byte[] BuildTestSfo((string key, string val)[] entries)
    {
        using var keys = new MemoryStream();
        using var vals = new MemoryStream();
        var kOffs = new int[entries.Length];
        var vOffs = new int[entries.Length];
        var vLens = new int[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            kOffs[i] = (int)keys.Position;
            keys.Write(Encoding.ASCII.GetBytes(entries[i].key)); keys.WriteByte(0);
            vOffs[i] = (int)vals.Position;
            byte[] vb = Encoding.UTF8.GetBytes(entries[i].val);
            vals.Write(vb); vals.WriteByte(0);
            vLens[i] = vb.Length + 1;
        }
        int keyStart = 20 + entries.Length * 16;
        int dataStart = keyStart + (int)keys.Length;
        var sfo = new byte[dataStart + (int)vals.Length];
        sfo[0] = 0; sfo[1] = (byte)'P'; sfo[2] = (byte)'S'; sfo[3] = (byte)'F';
        BinaryPrimitives.WriteUInt32LittleEndian(sfo.AsSpan(8), (uint)keyStart);
        BinaryPrimitives.WriteUInt32LittleEndian(sfo.AsSpan(12), (uint)dataStart);
        BinaryPrimitives.WriteUInt32LittleEndian(sfo.AsSpan(16), (uint)entries.Length);
        for (int i = 0; i < entries.Length; i++)
        {
            int e = 20 + i * 16;
            BinaryPrimitives.WriteUInt16LittleEndian(sfo.AsSpan(e), (ushort)kOffs[i]);
            BinaryPrimitives.WriteUInt16LittleEndian(sfo.AsSpan(e + 2), 0x0204);
            BinaryPrimitives.WriteUInt32LittleEndian(sfo.AsSpan(e + 4), (uint)vLens[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(sfo.AsSpan(e + 8), (uint)vLens[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(sfo.AsSpan(e + 12), (uint)vOffs[i]);
        }
        keys.ToArray().CopyTo(sfo, keyStart);
        vals.ToArray().CopyTo(sfo, dataStart);
        return sfo;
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

    sealed class CountingBytes(byte[] data) : GameBytes
    {
        internal long MaxOffsetRead { get; private set; }
        internal override long Length => data.Length;
        internal override int Read(long at, Span<byte> into)
        {
            if (at < 0 || at >= data.Length) return 0;
            int n = (int)Math.Min(into.Length, data.Length - at);
            data.AsSpan((int)at, n).CopyTo(into);
            if (at + n > MaxOffsetRead) MaxOffsetRead = at + n;
            return n;
        }
    }
}
#endif
