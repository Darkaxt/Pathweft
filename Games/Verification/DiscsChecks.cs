// GAME-04, GAME-07 (docs/GAMES.md): in-memory verification checks for disc containers and Nintendo/Sony disc readers.
#if DEBUG
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using ZstdSharp;

namespace FileExplorer.Games;

internal static class DiscsChecks
{
    internal static void Run(Action<bool, string> check)
    {
        CheckContainers(check);
        CheckGameCubeAndWii(check);
        CheckRvzAndWia(check);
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

    static void CheckRvzAndWia(Action<bool, string> check)
    {
        var fmt = new GameCubeWiiFormat();
        check(GameFiles.MayHavePicture("x.rvz") && GameFiles.MayHavePicture("x.wia"), "GameFiles.Pictured includes .rvz and .wia");

        byte[] disc32k = MakeGcnDisc(0x8000, "Made-Up Title", 0x2000);

        // 1. RVZ NONE (32 KB chunk)
        byte[] rvzNone = BuildRvzWia(isRvz: true, comp: 0, chunkSize: 0x8000, disc32k, [disc32k], null);
        CheckGcnCard(check, fmt.Read(new MemBytes(rvzNone), "none.rvz"), "Made-Up Title", "RVZ NONE 32 KB");

        // 2. RVZ Zstandard (32 KB chunk, compressed with ZstdSharp)
        byte[] rvzZstd = BuildRvzWia(isRvz: true, comp: 5, chunkSize: 0x8000, disc32k, [disc32k], null);
        CheckGcnCard(check, fmt.Read(new MemBytes(rvzZstd), "zstd.rvz"), "Made-Up Title", "RVZ Zstd 32 KB");

        // 3. WIA NONE (2 MB chunk)
        var disc2m = new byte[0x200000];
        disc32k.CopyTo(disc2m, 0);
        byte[] wiaNone = BuildRvzWia(isRvz: false, comp: 0, chunkSize: 0x200000, disc2m, [disc2m], null);
        CheckGcnCard(check, fmt.Read(new MemBytes(wiaNone), "none.wia"), "Made-Up Title", "WIA NONE 2 MB");

        // 4. WIA PURGE (2 MB chunk)
        byte[] wiaPurge = BuildRvzWia(isRvz: false, comp: 1, chunkSize: 0x200000, disc2m, [disc2m], null);
        CheckGcnCard(check, fmt.Read(new MemBytes(wiaPurge), "purge.wia"), "Made-Up Title", "WIA PURGE 2 MB");

        // 5-7. RVZ bzip2, LZMA (lc=2,lp=1,pb=1), LZMA2: fixed arrays made with Python stdlib bz2/lzma on disc32k.
        byte[] bzRaw = [0x42, 0x5A, 0x68, 0x31, 0x31, 0x41, 0x59, 0x26, 0x53, 0x59, 0x54, 0x54, 0x84, 0x0B, 0x00, 0x00, 0x01, 0x40, 0xC0, 0x78, 0x00, 0x00, 0x00, 0xC0, 0x00, 0x20, 0x00, 0x30, 0xC0, 0x04, 0x93, 0x4C, 0x51, 0xB4, 0x13, 0x94, 0x77, 0x0B, 0xB9, 0x22, 0x9C, 0x28, 0x48, 0x2A, 0x2A, 0x42, 0x05, 0x80];
        byte[] bzGrp = [0x42, 0x5A, 0x68, 0x31, 0x31, 0x41, 0x59, 0x26, 0x53, 0x59, 0xC3, 0x0D, 0x28, 0xB5, 0x00, 0x00, 0x02, 0xC0, 0x60, 0x40, 0x00, 0x40, 0x00, 0x40, 0x00, 0x20, 0x00, 0x30, 0xCC, 0x09, 0x32, 0x49, 0xA4, 0x53, 0x8B, 0xB9, 0x22, 0x9C, 0x28, 0x48, 0x61, 0x86, 0x94, 0x5A, 0x80];
        byte[] bzChunk = [0x42, 0x5A, 0x68, 0x31, 0x31, 0x41, 0x59, 0x26, 0x53, 0x59, 0x62, 0xFA, 0xAC, 0xA7, 0x00, 0x01, 0x19, 0xFF, 0xAD, 0xF0, 0x00, 0x40, 0x60, 0x40, 0x0B, 0x68, 0x0A, 0x52, 0x87, 0x16, 0x10, 0x76, 0xA5, 0xD4, 0x00, 0x00, 0x00, 0x81, 0x00, 0x10, 0x00, 0x00, 0x40, 0x00, 0x4C, 0x20, 0x00, 0x75, 0x15, 0x1A, 0x1A, 0x06, 0x80, 0x00, 0x69, 0x91, 0xA0, 0x32, 0x79, 0x41, 0x24, 0xA9, 0xE8, 0x9A, 0x68, 0x62, 0x69, 0x89, 0xA0, 0x30, 0x86, 0x26, 0x98, 0x39, 0xCE, 0xE1, 0x26, 0x7B, 0x58, 0x4A, 0xB6, 0x12, 0x1F, 0x60, 0x2F, 0x60, 0x04, 0x68, 0xFA, 0xE2, 0xC2, 0x10, 0x06, 0xE6, 0x01, 0x04, 0x24, 0xCD, 0x28, 0xBA, 0xE1, 0xD8, 0x53, 0xF5, 0x92, 0x6F, 0x03, 0x03, 0xA2, 0xA4, 0x72, 0x95, 0x2E, 0xE4, 0xEE, 0xA5, 0xEF, 0xDB, 0x59, 0x8F, 0xC4, 0xF0, 0x41, 0x00, 0x00, 0x31, 0x18, 0x7C, 0x66, 0xC9, 0x24, 0x96, 0x9A, 0x8B, 0xB9, 0x22, 0x9C, 0x28, 0x48, 0x31, 0x7D, 0x56, 0x53, 0x80];
        byte[] rvzBz2 = AssembleFixedRvz(2, null, disc32k, bzRaw, bzGrp, bzChunk);
        CheckGcnCard(check, fmt.Read(new MemBytes(rvzBz2), "bz2.rvz"), "Made-Up Title", "RVZ bzip2 32 KB");

        // LZMA with 4 GB dictionary size in compr_data[1..4] to verify we never allocate by it.
        byte[] lzRaw = [0x00, 0x00, 0x6A, 0x1E, 0x7B, 0x93, 0xEE, 0xF4, 0x63, 0xE6, 0xFE, 0x9F, 0x2E, 0xFB, 0xFF, 0xFE, 0xDF, 0x60, 0x00];
        byte[] lzGrp = [0x00, 0x00, 0x68, 0x1E, 0x91, 0x80, 0x09, 0x7C, 0xC8, 0x1A, 0xA6, 0x0A, 0x9F, 0xFF, 0xFB, 0xC1, 0x40, 0x00];
        byte[] lzChunk = [0x00, 0x23, 0x96, 0x85, 0xD0, 0x9C, 0x1E, 0x45, 0x48, 0x61, 0x8F, 0xAD, 0xCF, 0x7F, 0x7A, 0xFA, 0xE8, 0xEC, 0x08, 0xDC, 0x7D, 0x2A, 0x59, 0x28, 0x79, 0xBB, 0x0D, 0xA9, 0x24, 0x35, 0x30, 0x6E, 0x30, 0x08, 0x81, 0x04, 0xA1, 0x76, 0x4C, 0x7B, 0x71, 0xE4, 0x4B, 0xC6, 0x53, 0x49, 0xCB, 0x99, 0xBB, 0x50, 0x3A, 0xCB, 0xD6, 0x2C, 0xCA, 0x26, 0x50, 0x64, 0x41, 0xDF, 0xA4, 0xB6, 0x58, 0x09, 0x2D, 0xC6, 0x88, 0xD3, 0x07, 0x0E, 0xB6, 0xF4, 0x79, 0x06, 0x7D, 0x48, 0x44, 0x16, 0x24, 0xEA, 0x36, 0x28, 0xF8, 0x1E, 0xC5, 0x79, 0xF5, 0xCB, 0x48, 0x4F, 0x3D, 0x6D, 0x4B, 0x2D, 0x3A, 0x36, 0xA2, 0x37, 0x76, 0x29, 0xF9, 0x22, 0x89, 0xAD, 0xD4, 0x0F, 0xAA, 0xC9, 0xCF, 0xCC, 0x42, 0x2C, 0xF6, 0x3E, 0xA4, 0x5D, 0x99, 0x21, 0xE7, 0x3D, 0xD8, 0xC8, 0x3F, 0xFB, 0xA9, 0x1A, 0xBA, 0x84, 0xD3, 0x95, 0xC8, 0xC9, 0x05, 0x6B, 0xFF, 0xFF, 0x14, 0xD0, 0x00, 0x00];
        byte[] rvzLzma = AssembleFixedRvz(3, [56, 0xFF, 0xFF, 0xFF, 0xFF], disc32k, lzRaw, lzGrp, lzChunk);
        CheckGcnCard(check, fmt.Read(new MemBytes(rvzLzma), "lzma.rvz"), "Made-Up Title", "RVZ LZMA 32 KB + 4 GB dict");

        byte[] lz2Raw = [0xE0, 0x00, 0x17, 0x00, 0x0D, 0x5D, 0x00, 0x00, 0x6A, 0x1E, 0x7B, 0x93, 0xEE, 0xF4, 0x63, 0xE6, 0xFC, 0x7E, 0xC0, 0x00, 0x00];
        byte[] lz2Grp = [0x01, 0x00, 0x0B, 0x00, 0x00, 0x00, 0x80, 0x80, 0x00, 0x00, 0x92, 0x00, 0x00, 0x00, 0x00, 0x00];
        byte[] lz2Chunk = [0xE0, 0x7F, 0xFF, 0x00, 0x8A, 0x5D, 0x00, 0x23, 0x96, 0x85, 0x9A, 0x94, 0x79, 0xCD, 0xC5, 0x21, 0x6C, 0xFD, 0x70, 0xB9, 0xD0, 0xB8, 0x43, 0x19, 0xC3, 0x64, 0xF5, 0xE4, 0x05, 0xB5, 0x91, 0xC0, 0x61, 0x0D, 0x2E, 0x73, 0x2E, 0x54, 0x3E, 0x58, 0x98, 0xF9, 0x14, 0xC6, 0x04, 0xF7, 0xF6, 0xD4, 0xD5, 0x51, 0x54, 0x0D, 0x5B, 0x75, 0x61, 0x54, 0xEE, 0xDE, 0x13, 0x6E, 0x24, 0x42, 0x0E, 0xA3, 0x18, 0xF7, 0x39, 0x25, 0xD1, 0x41, 0x5D, 0x20, 0xC5, 0x03, 0xAA, 0xB6, 0xBE, 0xEF, 0x18, 0xFF, 0xA5, 0xDB, 0x3A, 0x56, 0x1E, 0x14, 0xDF, 0x15, 0x37, 0x01, 0x0D, 0x70, 0x32, 0xD2, 0x5E, 0x49, 0x97, 0xF3, 0x47, 0x31, 0xB6, 0x81, 0xD2, 0xD5, 0xF3, 0x3A, 0x3C, 0x43, 0x07, 0xF3, 0x7F, 0x48, 0x55, 0x64, 0x09, 0xF1, 0xBF, 0xA0, 0x9F, 0x77, 0xA1, 0x13, 0xFB, 0xC0, 0x40, 0x5C, 0x66, 0x3E, 0xAC, 0x15, 0xDE, 0x61, 0x89, 0xC5, 0x39, 0x8B, 0x2B, 0x8E, 0xD3, 0x3D, 0xA8, 0x9F, 0xB4, 0xD4, 0x00, 0x00];
        byte[] rvzLzma2 = AssembleFixedRvz(4, [40], disc32k, lz2Raw, lz2Grp, lz2Chunk);
        CheckGcnCard(check, fmt.Read(new MemBytes(rvzLzma2), "lzma2.rvz"), "Made-Up Title", "RVZ LZMA2 32 KB + 4 GB dict");

        // 8. Banner across two 32 KB groups + group of size 0 (zeros)
        byte[] disc96k = MakeGcnDisc(0x18000, "Split Banner", 0x7800);
        byte[] rvzSplit = BuildRvzWia(isRvz: true, comp: 0, chunkSize: 0x8000, disc96k,
            [disc96k[..0x8000], disc96k[0x8000..0x10000], []], null);
        GameBytes splitDisc = DiscImages.Open(new MemBytes(rvzSplit));
        byte[] zeroTail = splitDisc.Take(0x10000, 16);
        CheckGcnCard(check, fmt.Read(new MemBytes(rvzSplit), "split.rvz"), "Split Banner", "RVZ banner across two groups");
        check(zeroTail is not null && zeroTail.All(b => b == 0), "RVZ group of size 0 reads as zeros");

        // 9. RVZ packed data with a padding run (real data + 0x1000 padding + real data)
        var packedMs = new MemoryStream();
        void WriteBe32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); packedMs.Write(b); }
        WriteBe32(0x1800); packedMs.Write(disc32k, 0, 0x1800);
        WriteBe32(0x80000800); packedMs.Write(new byte[68]); // 0x800 bytes of PRNG padding -> zeros
        WriteBe32(0x6000); packedMs.Write(disc32k, 0x2000, 0x6000);
        byte[] rvzPacked = BuildRvzWia(isRvz: true, comp: 0, chunkSize: 0x8000, disc32k, [packedMs.ToArray()], [(int)packedMs.Length]);
        CheckGcnCard(check, fmt.Read(new MemBytes(rvzPacked), "packed.rvz"), "Made-Up Title", "RVZ packed with padding run");

        // 10. Hostile files: bad chunk size, oversized table, overflow data_off4
        var badChunk = (byte[])rvzNone.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(badChunk.AsSpan(0x54), 32 * 1024 * 1024);
        check(RvzReader.TryOpen(new MemBytes(badChunk), badChunk) is null, "RVZ chunk > 16 MB -> null");
        var badTable = (byte[])rvzNone.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(badTable.AsSpan(0xFC), 100_000);
        check(RvzReader.TryOpen(new MemBytes(badTable), badTable) is null, "RVZ table > 1 MB -> null");
        var badOffset = (byte[])rvzNone.Clone();
        long groups = (long)BinaryPrimitives.ReadUInt64BigEndian(badOffset.AsSpan(0x110));
        BinaryPrimitives.WriteUInt32BigEndian(badOffset.AsSpan((int)groups), uint.MaxValue);
        check(fmt.Read(new MemBytes(badOffset), "far.rvz") is not { Banner: not null }, "RVZ chunk outside the file -> no banner");

        // 11. Three-group budget boundary through GameStream: fitting vs over budget.
        byte[] fitRvz = BuildThreeGroupRvz(compressible: true);
        using (var fitStream = new CountingStream(fitRvz))
        {
            var fitGs = new GameStream(fitStream, CancellationToken.None);
            GameInfo fitInfo = fmt.Read(fitGs, "fit3.rvz");
            check(fitInfo is not null && fitInfo.Banner is not null && fitInfo.Title == "Three Groups"
                && HasRow(fitInfo, "Product code", "GZLE01") && HasRow(fitInfo, "Region", "USA")
                && fitStream.BytesRead <= GameStream.Budget && fitStream.BytesRead == fitGs.Used
                && fitStream.BytesRead >= fitRvz.Length - 16,
                "GAME-10: three-group RVZ under 16 MB budget shows banner and reads all three groups");
        }

        byte[] overRvz = BuildThreeGroupRvz(compressible: false);
        using (var overStream = new CountingStream(overRvz))
        {
            var overGs = new GameStream(overStream, CancellationToken.None);
            GameInfo overInfo = fmt.Read(overGs, "over3.rvz");
            check(overInfo is not null && overInfo.Banner is null && overInfo.Title == "Three Groups"
                && HasRow(overInfo, "Product code", "GZLE01") && HasRow(overInfo, "Region", "USA")
                && overStream.BytesRead <= GameStream.Budget && overStream.BytesRead == overGs.Used,
                "GAME-10: three-group RVZ over 16 MB budget drops banner, keeps title/code/region and respects budget");
        }

        // 12. Group whose working-set total exceeds 64 MiB is refused without the big allocation.
        var overMem = (byte[])rvzNone.Clone();
        long omGroups = (long)BinaryPrimitives.ReadUInt64BigEndian(overMem.AsSpan(0x110));
        BinaryPrimitives.WriteUInt32BigEndian(overMem.AsSpan((int)omGroups + 8), 65u << 20);
        RvzReader omReader = RvzReader.TryOpen(new MemBytes(overMem), overMem);
        bool refused = false;
        long beforeOm = GC.GetAllocatedBytesForCurrentThread();
        try { omReader?.Take(0x458, 4); }
        catch (InvalidDataException) { refused = true; }
        long omAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeOm;
        check(omReader is not null && refused && omAlloc < (1L << 20),
            "GAME-10: RVZ group exceeding 64 MiB working set is refused without allocating");

        // 13. bzip2, LZMA and LZMA2 decode without copying the packed input.
        var decDst = new byte[0x8000];
        long b0 = GC.GetAllocatedBytesForCurrentThread();
        int bzGot = Bzip2Decoder.Decode(bzChunk, decDst);
        long bzAlloc = GC.GetAllocatedBytesForCurrentThread() - b0;
        long l0 = GC.GetAllocatedBytesForCurrentThread();
        int lzGot = ChdLzma.Decode(lzChunk, decDst, 2, 1, 1);
        long lzAlloc = GC.GetAllocatedBytesForCurrentThread() - l0;
        var lz2Big = new byte[4 * (3 + 65536) + 1];
        for (int i = 0; i < 4; i++)
        {
            int p = i * (3 + 65536);
            lz2Big[p] = 1; lz2Big[p + 1] = 0xFF; lz2Big[p + 2] = 0xFF;
        }
        var bigDst = new byte[4 * 65536];
        long l20 = GC.GetAllocatedBytesForCurrentThread();
        int lz2Got = ChdLzma.DecodeLzma2(lz2Big, bigDst);
        long lz2Alloc = GC.GetAllocatedBytesForCurrentThread() - l20;
        check(bzGot == 0x8000 && bzAlloc < Bzip2Decoder.MaxWorkspace
            && lzGot == 0x8000 && lzAlloc < ChdLzma.WorkspaceBytes(2, 1) + 4096
            && lz2Got == bigDst.Length && lz2Alloc < 4096,
            "GAME-10: bzip2, LZMA and LZMA2 decode without copying packed input");
    }

    /// 3 x 8 MiB Zstd RVZ: header/region in group 0, FST in group 1, opening.bnr in group 2.
    static byte[] BuildThreeGroupRvz(bool compressible)
    {
        const int Chunk = 8 << 20;
        var g0 = new byte[Chunk];
        if (!compressible) new Random(3).NextBytes(g0.AsSpan(0x1000, 0x10000)); // the three together: just over 16 MB
        Encoding.ASCII.GetBytes("GZLE01").CopyTo(g0, 0);
        g0[6] = 0; g0[7] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(g0.AsSpan(0x1C), 0xC2339F3D);
        Encoding.ASCII.GetBytes("Three Groups").CopyTo(g0, 0x20);
        BinaryPrimitives.WriteUInt32BigEndian(g0.AsSpan(0x424), (uint)Chunk); // FST in group 1
        BinaryPrimitives.WriteUInt32BigEndian(g0.AsSpan(0x428), 0x40);
        BinaryPrimitives.WriteUInt32BigEndian(g0.AsSpan(0x458), 1); // USA

        var g1 = new byte[Chunk];
        BinaryPrimitives.WriteUInt32BigEndian(g1.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt32BigEndian(g1.AsSpan(16), (uint)(2 * Chunk)); // opening.bnr in group 2
        BinaryPrimitives.WriteUInt32BigEndian(g1.AsSpan(20), 0x1960);
        Encoding.ASCII.GetBytes("opening.bnr\0").CopyTo(g1, 24);
        if (!compressible) new Random(1).NextBytes(g1.AsSpan(0x100));

        var g2 = new byte[Chunk];
        Encoding.ASCII.GetBytes("BNR1").CopyTo(g2, 0);
        BinaryPrimitives.WriteUInt16BigEndian(g2.AsSpan(0x20), 0xFC00);
        if (!compressible) new Random(2).NextBytes(g2.AsSpan(0x2000));

        return BuildRvzWia(isRvz: true, comp: 5, chunkSize: (uint)Chunk, g0, [g0, g1, g2], null, discLength: 3L * Chunk);
    }

    internal static byte[] MakeGcnDisc(int size, string title, int bnrOff)
    {
        var gcn = new byte[size];
        Encoding.ASCII.GetBytes("GZLE01").CopyTo(gcn, 0);
        gcn[6] = 0; gcn[7] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x1C), 0xC2339F3D);
        Encoding.ASCII.GetBytes(title).CopyTo(gcn, 0x20);
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x424), 0x1000);
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x428), 0x40);
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x458), 1); // USA
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x1008), 2);
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x1010), (uint)bnrOff);
        BinaryPrimitives.WriteUInt32BigEndian(gcn.AsSpan(0x1014), 0x1960);
        Encoding.ASCII.GetBytes("opening.bnr\0").CopyTo(gcn, 0x1018);
        Encoding.ASCII.GetBytes("BNR1").CopyTo(gcn, bnrOff);
        BinaryPrimitives.WriteUInt16BigEndian(gcn.AsSpan(bnrOff + 0x20), 0xFC00);
        return gcn;
    }

    static void CheckGcnCard(Action<bool, string> check, GameInfo gi, string title, string label) =>
        check(gi is not null && gi.Console == "Nintendo GameCube" && gi.Title == title
            && HasRow(gi, "Region", "USA") && gi.Banner is not null && gi.Banner.Width == 96 && gi.Banner.Height == 32, label);

    static byte[] AssembleFixedRvz(uint comp, byte[] comprData, byte[] disc, byte[] rawTable, byte[] grpTable, byte[] chunk)
    {
        var buf = new byte[0x200 + chunk.Length];
        Encoding.ASCII.GetBytes("RVZ\x01").CopyTo(buf, 0);
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(0x24), (ulong)disc.Length);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0x48), 1);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0x4C), comp);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0x54), 0x8000);
        disc.AsSpan(0, 0x80).CopyTo(buf.AsSpan(0x58));
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0xFC), 1);
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(0x100), 0x124);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0x108), (uint)rawTable.Length);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0x10C), 1);
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(0x110), (ulong)(0x124 + rawTable.Length));
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0x118), (uint)grpTable.Length);
        if (comprData is not null) { buf[0x11C] = (byte)comprData.Length; comprData.CopyTo(buf, 0x11D); }
        rawTable.CopyTo(buf, 0x124);
        grpTable.CopyTo(buf, 0x124 + rawTable.Length);
        chunk.CopyTo(buf, 0x200);
        return buf;
    }

    /// PURGE: one segment with the first 0x4000 bytes, the rest zeros, then room for a SHA-1.
    static byte[] Purge(byte[] data)
    {
        int length = Math.Min(0x4000, data.Length);
        var packed = new byte[8 + length + 20];
        BinaryPrimitives.WriteUInt32BigEndian(packed.AsSpan(4), (uint)length);
        data.AsSpan(0, length).CopyTo(packed.AsSpan(8));
        return packed;
    }

    internal static byte[] BuildRvzWia(bool isRvz, uint comp, uint chunkSize, byte[] disc, byte[][] groups, int[] rvzPackedSizes, long discLength = 0)
    {
        long discLen = discLength > 0 ? discLength : disc.Length;
        using var ms = new MemoryStream();
        ms.Write(new byte[0x124]);
        var grpTable = new byte[groups.Length * (isRvz ? 12 : 8)];
        for (int i = 0; i < groups.Length; i++)
        {
            while ((ms.Position & 3) != 0) ms.WriteByte(0);
            uint off4 = (uint)(ms.Position / 4);
            byte[] payload = groups[i];
            if (payload.Length > 0)
            {
                if (comp == 5) { using var c = new Compressor(); payload = c.Wrap(payload).ToArray(); }
                else if (comp == 1)
                {
                    payload = Purge(payload);
                }
                ms.Write(payload);
            }
            if (isRvz)
            {
                BinaryPrimitives.WriteUInt32BigEndian(grpTable.AsSpan(i * 12), off4);
                uint sz = (uint)payload.Length | (comp != 0 && payload.Length > 0 ? 0x80000000u : 0u);
                BinaryPrimitives.WriteUInt32BigEndian(grpTable.AsSpan(i * 12 + 4), sz);
                BinaryPrimitives.WriteUInt32BigEndian(grpTable.AsSpan(i * 12 + 8), rvzPackedSizes is not null ? (uint)rvzPackedSizes[i] : 0u);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(grpTable.AsSpan(i * 8), off4);
                BinaryPrimitives.WriteUInt32BigEndian(grpTable.AsSpan(i * 8 + 4), (uint)payload.Length);
            }
        }
        var rawTable = new byte[24];
        BinaryPrimitives.WriteUInt64BigEndian(rawTable.AsSpan(0), 0x80);
        BinaryPrimitives.WriteUInt64BigEndian(rawTable.AsSpan(8), (ulong)(discLen - 0x80));
        BinaryPrimitives.WriteUInt32BigEndian(rawTable.AsSpan(16), 0);
        BinaryPrimitives.WriteUInt32BigEndian(rawTable.AsSpan(20), (uint)groups.Length);

        byte[] rawOut = rawTable, grpOut = grpTable;
        if (comp == 5) { using var c = new Compressor(); rawOut = c.Wrap(rawTable).ToArray(); grpOut = c.Wrap(grpTable).ToArray(); }

        else if (comp == 1) { rawOut = Purge(rawTable); grpOut = Purge(grpTable); }

        long rawOff = ms.Position; ms.Write(rawOut);
        long grpOff = ms.Position; ms.Write(grpOut);
        byte[] file = ms.ToArray();
        Encoding.ASCII.GetBytes(isRvz ? "RVZ\x01" : "WIA\x01").CopyTo(file, 0);
        BinaryPrimitives.WriteUInt64BigEndian(file.AsSpan(0x24), (ulong)discLen);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(0x48), 1);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(0x4C), comp);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(0x54), chunkSize);
        disc.AsSpan(0, 0x80).CopyTo(file.AsSpan(0x58));
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(0xFC), 1);
        BinaryPrimitives.WriteUInt64BigEndian(file.AsSpan(0x100), (ulong)rawOff);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(0x108), (uint)rawOut.Length);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(0x10C), (uint)groups.Length);
        BinaryPrimitives.WriteUInt64BigEndian(file.AsSpan(0x110), (ulong)grpOff);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(0x118), (uint)grpOut.Length);
        return file;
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

    internal static bool HasRow(GameInfo info, string name, string value) =>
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

    internal static byte[] BuildMinimalIso(string volId, (string name, byte[] data)[] rootFiles, string subDirName, (string name, byte[] data)[] subFiles)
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

    internal static int WriteIsoEntry(byte[] iso, int pos, string name, uint lba, uint size, bool isDir)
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

    internal static byte[] BuildTestSfo((string key, string val)[] entries)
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
    sealed class CountingStream(byte[] data) : MemoryStream(data, writable: false)
    {
        internal long BytesRead { get; private set; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = base.Read(buffer, offset, count);
            BytesRead += n;
            return n;
        }
        // a read into a span comes here too, through the one above
    }
}
#endif
