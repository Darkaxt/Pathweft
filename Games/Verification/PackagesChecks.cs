// GAME-04 (docs/GAMES.md): synthetic in-memory checks for Packages readers.
#if DEBUG
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FileExplorer.Games;

internal static class PackagesChecks
{
    internal static void Run(Action<bool, string> check)
    {
        CheckDreamcast(check);
        CheckSaturn(check);
        CheckMegaCd(check);
        CheckChd(check);
        CheckChdAsMame(check);
        CheckChdDualLayer(check);
        CheckLzma(check);
        CheckCdi(check);
        CheckPkgAndVpk(check);
        CheckSwitch(check);
    }

    static GameBytes Mem(byte[] data) => new GameStream(new MemoryStream(data, false), CancellationToken.None);

    static string Row(GameInfo info, string name) =>
        info?.Rows.FirstOrDefault(r => r.Name == name).Value;

    static void CheckDreamcast(Action<bool, string> check)
    {
        var fmt = new DreamcastFormat();
        byte[] ip = new byte[2048];
        "SEGA SEGAKATANA "u8.CopyTo(ip.AsSpan(0x00));
        "SEGA ENTERPRISES"u8.CopyTo(ip.AsSpan(0x10));
        "1234 GD-ROM1/1  "u8.CopyTo(ip.AsSpan(0x20));
        "JUE     "u8.CopyTo(ip.AsSpan(0x30));
        "0000810 "u8.CopyTo(ip.AsSpan(0x38));
        "HDR-0001  "u8.CopyTo(ip.AsSpan(0x40));
        "V1.000"u8.CopyTo(ip.AsSpan(0x4A));
        "20000102        "u8.CopyTo(ip.AsSpan(0x50));
        "TEST PUB        "u8.CopyTo(ip.AsSpan(0x70));
        "Test Game"u8.CopyTo(ip.AsSpan(0x80));

        var info = fmt.Read(Mem(ip), "test.gdi");
        check(info is not null && info.Console == "Sega Dreamcast" && info.Title == "Test Game" &&
              Row(info, "Product code") == "HDR-0001" && Row(info, "Version") == "V1.000" &&
              Row(info, "Release date") == "2000-01-02" && Row(info, "Disc") == "1/1", "Dreamcast: good IP.BIN");

        check(fmt.Read(Mem(ip[..100]), "cut.gdi") is null, "Dreamcast: cut off");
        check(fmt.Read(Mem(new byte[2048]), "wrong.iso") is null, "Dreamcast: wrong type");
    }

    static void CheckSaturn(Action<bool, string> check)
    {
        var fmt = new SaturnFormat();
        byte[] ip = new byte[2048];
        "SEGA SEGASATURN "u8.CopyTo(ip.AsSpan(0x00));
        "SEGA ENTERPRISES"u8.CopyTo(ip.AsSpan(0x10));
        "GS-9001   "u8.CopyTo(ip.AsSpan(0x20));
        "V1.000"u8.CopyTo(ip.AsSpan(0x2A));
        "19960506"u8.CopyTo(ip.AsSpan(0x30));
        "CD-1/2  "u8.CopyTo(ip.AsSpan(0x38));
        "JU        "u8.CopyTo(ip.AsSpan(0x40));
        "J               "u8.CopyTo(ip.AsSpan(0x50));
        "Test Game"u8.CopyTo(ip.AsSpan(0x60));

        var info = fmt.Read(Mem(ip), "test.bin");
        check(info is not null && info.Console == "Sega Saturn" && info.Title == "Test Game" &&
              Row(info, "Product code") == "GS-9001" && Row(info, "Publisher") == "Sega" &&
              Row(info, "Disc") == "1/2", "Saturn: good IP0000.BIN");

        check(fmt.Read(Mem(ip[..64]), "cut.bin") is null, "Saturn: cut off");
        check(fmt.Read(Mem(new byte[2048]), "wrong.bin") is null, "Saturn: wrong type");
    }

    static void CheckMegaCd(Action<bool, string> check)
    {
        var fmt = new MegaCdFormat();
        byte[] cd = new byte[2048];
        "SEGADISCSYSTEM  "u8.CopyTo(cd.AsSpan(0x00));
        "SEGA MEGA DRIVE "u8.CopyTo(cd.AsSpan(0x100));
        "Test Game"u8.CopyTo(cd.AsSpan(0x150));
        "GM MK-4401 -00"u8.CopyTo(cd.AsSpan(0x180));
        "U               "u8.CopyTo(cd.AsSpan(0x1F0));

        var info = fmt.Read(Mem(cd), "test.bin");
        check(info is not null && info.Console == "Sega Mega-CD" && info.Title == "Test Game" &&
              Row(info, "Product code") == "GM MK-4401 -00" && Row(info, "Region") == "USA", "Mega-CD: good header");

        check(fmt.Read(Mem(cd[..0x120]), "cut.bin") is null, "Mega-CD: cut off");
        check(fmt.Read(Mem(new byte[2048]), "wrong.bin") is null, "Mega-CD: wrong type");
    }

    static void CheckChd(Action<bool, string> check)
    {
        var fmt = new ChdFormat();

        // 1. Uncompressed-map CHD v5 holding a Saturn disc header in hunk 0
        byte[] hunk0 = new byte[2048];
        "SEGA SEGASATURN "u8.CopyTo(hunk0.AsSpan(0));
        "Test Game"u8.CopyTo(hunk0.AsSpan(0x60));

        byte[] uncomp = new byte[4096];
        "MComprHD"u8.CopyTo(uncomp);
        BinaryPrimitives.WriteUInt32BigEndian(uncomp.AsSpan(8), 124);
        BinaryPrimitives.WriteUInt32BigEndian(uncomp.AsSpan(12), 5);
        BinaryPrimitives.WriteUInt64BigEndian(uncomp.AsSpan(32), 2048); // logicalbytes
        BinaryPrimitives.WriteUInt64BigEndian(uncomp.AsSpan(40), 128);  // mapoffset
        BinaryPrimitives.WriteUInt32BigEndian(uncomp.AsSpan(56), 2048); // hunkbytes
        BinaryPrimitives.WriteUInt32BigEndian(uncomp.AsSpan(60), 2048); // unitbytes
        BinaryPrimitives.WriteUInt32BigEndian(uncomp.AsSpan(128), 1);   // hunk 0 at block 1 (offset 2048)
        hunk0.CopyTo(uncomp, 2048);

        var uInfo = fmt.Read(Mem(uncomp), "uncomp.chd");
        check(uInfo is not null && uInfo.Console == "Sega Saturn" && uInfo.Title == "Test Game", "CHD: uncompressed map");

        // 2. Compressed-map CHD v5: 2 hunks (hunk 0 = zlib, hunk 1 = SELF -> hunk 0)
        byte[] compChd = BuildCompressedChd(hunk0);
        var cInfo = fmt.Read(Mem(compChd), "comp.chd");
        check(cInfo is not null && cInfo.Console == "Sega Saturn" && cInfo.Title == "Test Game", "CHD: compressed map + zlib + self");

        // 3. Truncated & wrong type & header promising huge hunk
        check(fmt.Read(Mem(uncomp[..60]), "cut.chd") is null, "CHD: cut off");
        byte[] bad = (byte[])uncomp.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(bad.AsSpan(56), 64 << 20);
        check(fmt.Read(Mem(bad), "over.chd") is null, "CHD: oversized hunk rejected");
        check(fmt.Read(Mem(new byte[256]), "wrong.chd") is null, "CHD: wrong type");
    }

    static byte[] BuildCompressedChd(byte[] hunk0)
    {
        byte[] zdata;
        using (var ms = new MemoryStream())
        {
            using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                ds.Write(hunk0, 0, hunk0.Length);
            zdata = ms.ToArray();
        }

        // Expected rawmap for 2 hunks: [0]=type0(zlib), [1]=type5(self->0)
        byte[] rawMap = new byte[24];
        rawMap[0] = 0;
        rawMap[1] = (byte)(zdata.Length >> 16); rawMap[2] = (byte)(zdata.Length >> 8); rawMap[3] = (byte)zdata.Length;
        rawMap[9] = 128; // firstoffs = 128
        rawMap[10] = 0x12; rawMap[11] = 0x34; // crc16
        rawMap[12] = 5; // SELF
        // offset 0
        ushort mapCrc = ChdImage.Crc16Ccitt(rawMap);

        // Huffman tree: sym 0 -> len 1 (code 0), sym 5 -> len 1 (code 1), others 0
        var bw = new BitWriter();
        bw.Write(1, 4); bw.Write(1, 4); // sym 0 = 1 (double 1 escape)
        bw.Write(1, 4); bw.Write(0, 4); bw.Write(1, 4); // sym 1..4 = 0 (rep 1+3=4)
        bw.Write(1, 4); bw.Write(1, 4); // sym 5 = 1
        bw.Write(1, 4); bw.Write(0, 4); bw.Write(7, 4); // sym 6..15 = 0 (rep 7+3=10)
        // Hunk types: sym 0 (bit 0), sym 5 (bit 1)
        bw.Write(0, 1);
        bw.Write(1, 1);
        // Hunk 0: length (16 bits), crc (16 bits)
        bw.Write((uint)zdata.Length, 16);
        bw.Write(0x1234, 16);
        // Hunk 1: self index (4 bits) = 0
        bw.Write(0, 4);
        byte[] mapBody = bw.ToArray();

        int mapOff = 128 + zdata.Length;
        byte[] chd = new byte[mapOff + 16 + mapBody.Length];
        "MComprHD"u8.CopyTo(chd);
        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(8), 124);
        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(12), 5);
        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(16), 0x7A6C6962u); // zlib
        BinaryPrimitives.WriteUInt64BigEndian(chd.AsSpan(32), 4096); // 2 hunks
        BinaryPrimitives.WriteUInt64BigEndian(chd.AsSpan(40), (ulong)mapOff);
        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(56), 2048);
        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(60), 2048);
        zdata.CopyTo(chd, 128);

        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(mapOff), (uint)mapBody.Length);
        chd[mapOff + 9] = 128; // firstoffs = 128
        BinaryPrimitives.WriteUInt16BigEndian(chd.AsSpan(mapOff + 10), mapCrc);
        chd[mapOff + 12] = 16; // lengthbits
        chd[mapOff + 13] = 4;  // selfbits
        chd[mapOff + 14] = 4;  // parentbits
        mapBody.CopyTo(chd, mapOff + 16);
        return chd;
    }

    /// The map as MAME writes it, its codes worked out by hand from huffman.cpp: lengths 1, 2, 3, 4, 4 for the symbols 0, 5, 7, 9, 10 are 1, 01, 001, 0000, 0001.
    static void CheckChdAsMame(Action<bool, string> check)
    {
        byte[] hunk = new byte[2048];
        "SEGA SEGASATURN "u8.CopyTo(hunk);
        "Orbit Example"u8.CopyTo(hunk.AsSpan(0x60));
        byte[] packed;
        using (var ms = new MemoryStream())
        {
            using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true)) ds.Write(hunk);
            packed = ms.ToArray();
        }
        var bits = new BitWriter();
        bits.Write(1, 4); bits.Write(1, 4); // symbol 0: one bit (a one is written twice)
        foreach (uint length in new uint[] { 0, 0, 0, 0, 2, 0, 3, 0, 4, 4, 0, 0, 0, 0, 0 }) bits.Write(length, 4);
        bits.Write(0b1, 1);                        // hunk 0: the first codec
        bits.Write(0b01, 2);                       // hunk 1: the same as another hunk
        bits.Write(0b001, 3); bits.Write(0b1, 1);  // and so are the next three (a run of 2 + 0 after this one)
        bits.Write(0b0000, 4);                     // hunk 5: the same as the last time
        bits.Write(0b0001, 4);                     // hunk 6: the one after it
        bits.Write((uint)packed.Length, 16); bits.Write(0x1234, 16);
        for (int i = 0; i < 4; i++) bits.Write(0, 4);
        byte[] body = bits.ToArray();

        byte[] map = new byte[7 * 12];
        map[2] = (byte)(packed.Length >> 8); map[3] = (byte)packed.Length; map[9] = 128; map[10] = 0x12; map[11] = 0x34;
        for (int i = 1; i < 7; i++) map[i * 12] = 5;
        map[6 * 12 + 9] = 1;

        int mapAt = 128 + packed.Length;
        byte[] chd = ChdHeader(mapAt + 16 + body.Length, 0x7A6C6962u, 7 * 2048, mapAt, 0, 2048, 2048);
        packed.CopyTo(chd, 128);
        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(mapAt), (uint)body.Length);
        chd[mapAt + 9] = 128;
        BinaryPrimitives.WriteUInt16BigEndian(chd.AsSpan(mapAt + 10), ChdImage.Crc16Ccitt(map));
        chd[mapAt + 12] = 16; chd[mapAt + 13] = 4; chd[mapAt + 14] = 4;
        body.CopyTo(chd, mapAt + 16);
        var image = ChdImage.TryOpen(Mem(chd));
        bool all = image is not null;
        for (int i = 0; all && i < 7; i++) all = image.Take(i * 2048, 2048)?.AsSpan().SequenceEqual(hunk) == true;
        check(all, "CHD: a map with codes of unequal length, a run and repeated hunks, as MAME packs it");

        // An audio track first: its line also says MODE1, as the type of its pregap.
        const int Frames = 4, Hunk = Frames * 2448;
        byte[] cd = ChdHeader(3 * Hunk, 0, 2 * Hunk, 128, 256, Hunk, 2448);
        BinaryPrimitives.WriteUInt32BigEndian(cd.AsSpan(128), 1);
        BinaryPrimitives.WriteUInt32BigEndian(cd.AsSpan(132), 2);
        WriteTrack(cd, 256, 512, "TRACK:1 TYPE:AUDIO SUBTYPE:NONE FRAMES:4 PREGAP:0 PGTYPE:MODE1 PGSUB:RW POSTGAP:0");
        WriteTrack(cd, 512, 0, "TRACK:2 TYPE:MODE1_RAW SUBTYPE:NONE FRAMES:4 PREGAP:2 PGTYPE:VMODE1_RAW PGSUB:RW POSTGAP:0");
        hunk.CopyTo(cd, 2 * Hunk + 2 * 2448 + 16);
        check(new ChdFormat().Read(Mem(cd), "cd.chd") is { Console: "Sega Saturn", Title: "Orbit Example" }, "CHD: the data track after an audio track, behind its pregap");
    }

    /// 8.5 GB in hunks of 4,096 bytes, as chdman packs a DVD; every hunk is stored as it is. Only the first is there.
    static void CheckChdDualLayer(Action<bool, string> check)
    {
        check(ChdImage.Crc16Ccitt("123456789"u8) == 0x29B1, "CHD: CRC-16 gives its known answer");
        const int Hunks = 2_090_000, Hunk = 4096;
        var bits = new BitWriter();
        for (int i = 0; i < 4; i++) bits.Write(0, 4);
        for (int i = 0; i < 4; i++) bits.Write(1, 4); // symbols 4 and 5: one bit each, so "stored" is a 0
        for (int i = 0; i < 10; i++) bits.Write(0, 4);
        byte[] codes = bits.ToArray();
        var body = new byte[codes.Length + (Hunks * 17L + 7) / 8]; // a bit for the kind and 16 for a checksum of 0
        codes.CopyTo(body, 0);
        var map = new byte[Hunks * 12];
        for (int i = 0; i < Hunks; i++)
        {
            map[i * 12] = 4; map[i * 12 + 2] = Hunk >> 8;
            long at = 128 + (long)i * Hunk;
            BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(i * 12 + 4), (ushort)(at >> 32)); BinaryPrimitives.WriteUInt32BigEndian(map.AsSpan(i * 12 + 6), (uint)at);
        }
        const int MapAt = 128 + Hunk;
        byte[] chd = ChdHeader(MapAt + 16 + body.Length, 0x7A6C6962u, (long)Hunks * Hunk, MapAt, 0, Hunk, 2048);
        "SEGA SEGASATURN "u8.CopyTo(chd.AsSpan(128));
        BinaryPrimitives.WriteInt32BigEndian(chd.AsSpan(MapAt), body.Length);
        chd[MapAt + 9] = 128;
        BinaryPrimitives.WriteUInt16BigEndian(chd.AsSpan(MapAt + 10), ChdImage.Crc16Ccitt(map));
        chd[MapAt + 12] = 12; chd[MapAt + 13] = 1; chd[MapAt + 14] = 1;
        body.CopyTo(chd, MapAt + 16);
        var counted = new GameStream(new MemoryStream(chd, false), CancellationToken.None);
        check(ChdImage.TooLargeForAPicture(counted) && counted.Used <= 64 && !ChdImage.TooLargeForAPicture(Mem(ChdHeader(256, 0, 1800L << 20, 128, 0, Hunk, 2048))) && !ChdImage.TooLargeForAPicture(Mem(new byte[256])),
            "CHD: a list leaves a DVD's image alone after its header; one of a PSP disc's size is read");
        long started = Environment.TickCount64;
        var image = ChdImage.TryOpen(Mem(chd));
        long took = Environment.TickCount64 - started;
        check(body.Length > GameBytes.MostAtOnce && image?.Length == (long)Hunks * Hunk && image.Take(0, 16)?.AsSpan().SequenceEqual("SEGA SEGASATURN "u8) == true,
            $"CHD: a dual-layer DVD with a map of {body.Length:N0} bytes opens ({took} ms)");
    }

    static byte[] ChdHeader(int size, uint codec, long logical, long mapAt, long metaAt, int hunk, int unit)
    {
        byte[] chd = new byte[size];
        "MComprHD"u8.CopyTo(chd);
        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(8), 124);
        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(12), 5);
        BinaryPrimitives.WriteUInt32BigEndian(chd.AsSpan(16), codec);
        BinaryPrimitives.WriteInt64BigEndian(chd.AsSpan(32), logical);
        BinaryPrimitives.WriteInt64BigEndian(chd.AsSpan(40), mapAt);
        BinaryPrimitives.WriteInt64BigEndian(chd.AsSpan(48), metaAt);
        BinaryPrimitives.WriteInt32BigEndian(chd.AsSpan(56), hunk);
        BinaryPrimitives.WriteInt32BigEndian(chd.AsSpan(60), unit);
        return chd;
    }

    static void WriteTrack(byte[] chd, int at, long next, string line)
    {
        "CHT2"u8.CopyTo(chd.AsSpan(at));
        chd[at + 7] = (byte)(line.Length + 1);
        BinaryPrimitives.WriteInt64BigEndian(chd.AsSpan(at + 8), next);
        Encoding.ASCII.GetBytes(line).CopyTo(chd, at + 16);
    }

    /// 6,000 bytes packed by liblzma (raw LZMA1, lc 3, lp 0, pb 2), so not by anything of ours.
    static void CheckLzma(Action<bool, string> check)
    {
        byte[] packed = Convert.FromBase64String(
            "AAACD1cCaMZ4ztgPkObrtt0fcGh4Hqvlnn3BOutZ7gWXnVOtTzb1AME3olbM/jwMK4pg7b1Iy8Rdg4ra5Ww4Hd2fOdyER6/4p1M4Js4cUdiW5FsQnEiPGpo0af+k0o1xS2TUWdzqf1zVClYS1QRB0u" +
            "nXCp1xDxMwSviBbHZNMVpUpxGRVFzFu/JhD8usk2op0fXaDZLP9qSoZUgZwkQp8tWvuJ6Xvlb7jOBZh0yoXBUDgxNAq8KEn3F+cKMas27LvEgw2CjZZ8euhNmXcP1l+D4HyXgXX8y4pR0jwqzim0fQ" +
            "6CN4db8a4S9I4JXPzWEsGnEHbeXgb1izQOIAHfq21LYNojrziAyd4RY1m2CujOzmc7dH6TtmkQvn7eTeRSSH+3FZ3468QE3kYrAvzLHuhJz1a+vpe1GcAstXQf2Ikbl5lFu1yvuRNHHRqgt99Vvedz" +
            "Fn6ON2cds7MR8S+UD2MV6BgX4LJMbn/XgmbyGEPEVlITJ1BF4Js238Lveb3ZNGwOLR3AwHxMJ5Lloc8Yr74Vbr/6iUYjPYKVXfq4HtnWM8Ni53ACRLNomI5m6WP0N5f50VDrFr6Yh5BmjZyLpCYn8K" +
            "kxaceH6y+djNafO30pLyFwsBekSaK8OU7x2Emytx8y3XfUo8Z/Fwvm/TIXdqZZizZfz1x0pK11ouAvxP8NWVsVVwjTnqGVzlQu8IWJijk4e5xLhuE09bLqVUd1tHiwizWMvyPMzj3vGQVwgZZXQ3rd" +
            "T/s2RcAb/Kd/tWv3xzOXOteJArb/TTWOZ7QkS29tU2y4m5tqrVMcviNh5rVy5DfpCNX+BLIWfGZxKGW70JEB9zATzNBdgscG+IpZ694N4otj0M/pzqVWK8llkn2qyhHEWBKRdNks5ywzo8C6P9F1nN" +
            "unIqlASJjGCrv/EWfJkICnBjJlXnvikgtien/+chAZfOAw6v1FvrS/vy/bEUFRNmnEAKgvYOd/mWWBxBOVLL2kVKoHEBI8GFUiMB5gU8i8lBU0x1FIO5BAo/yoPWuxF+JkiN35Mo9ja9Q8Pz7vigQ+" +
            "b1h/bwqlJFCUshw6ROn6qavA2bB3lrQS+jWeyJbkZqeJ6zxcxMSIO90OWWWENTYJz63YqhVTF6FTbl3btxkQB0L6D47ZtDGZKiEw7hy5ex0rusGAvona03XW1tlrM+KiwjLrk8DJMcwDoanQIfq4jE" +
            "Mgtor7ultPmDj3dQ6NZEALqo+WkGwanSREB9NgbU4bUirJ0LT+GWngoykVTvfW8rmFCmttJNy3TBRApt+87DY6UT6+pgIEucup2CI3Z5YThk4XZOEgdWqEcEzUtRtvF348xX2V+mgzBHwGXMmXph3G" +
            "7p/bLY6UbjWfuUVbwVLnmZh+DX4JG7e1zz7SoCd8LP2sMltzzOgoR+5/KJ2E9huvb6kaCXmCvVSDIlEdYtZ5MX6aPCDPFZGMh+a4+8Ww3GUvh/M9mT8yGxcaRnPDJvs/gsdXOPfJM584pNUktmzM6u" +
            "DoE4GjKuZCnoxoxo73xzgbFOBj9I9bJzRHdkHLu0ifCGQ22kaBqXU5S9nO7lKeoHU9o/LbCsP7gQRMD36L3sTSvmebPQKBClrEXBsP6bmE4ttj4ASxrW25d8Gfjbo73hqAgcA/gozG1EJ1EHYNr+KS" +
            "utwUII4fGDizCO5eCJjP3SeY3xqByITFk403Rr9GAKaWifAVektWXYbYLRrvS2bJB7J5Pj4v+y5CcFbzTamvHEO60QRyKConMFS88Q9LQth43DCFCWC/rK/jy+4LeC9EjZXKogRuQx90qUCr+Cb5BD" +
            "U3+4Dj+lt9gQRfcpt2Ho2wb2AQ9GaQ5vs5jM9mP1IZG3QHIE7ptGoDXtkvHJnpN4yXj9a60BbGqby7JRju37v8XsfIfFRfScWvdsTszUqrc4DiD6tbSgdxLqFk3BoUR9sBHTwvd+T/cKJ7myUqZHTx" +
            "5olyJ9zjKpa8VTJ2wANo+He4ISO4eqUPhztl2JfDWxnBECj+t3JpdgVgBn170zhFrRwYTukO+VOmthZf5V6lbYYNFyfcGEvSiPYyN5PiE2S7/wdDGqhMyit0Or/V27s++y/78IaF60nn6cJkVy4v0C" +
            "c8XFrLnAtZ/13iaWCbWNC3gfL4LecTfJbxvnWRMgbRhXOpBz5L6bTWrCjO9NwaBdbkdPBlnp4vkZWM1nRUZtIjUF4eFX4qmq+7315woJWUcYBZCN2J0CxUOdFvenEt5zjS0tpi8+g/iKLiRaCPsXYg" +
            "TPy9nFCSbXhsE9oUXcd5U+omaP7mwgupWfSNXPrEA5aw7uNbqRRt6vUtjebD9ldUfh53+58o+b1ky3RpwodI+bPdNP4ng5fy9dRNAuQSCk+Sm4+FukzKBTj1n1V++DJ1ADvyUV6NjA0yVy6L7wKqP7" +
            "tSZd7az1c+5BDVDbG4UIb5ASEsKryH7ER1LSEB4lyL791lANexVgBhAQ9y+2INOtgLYYZtom8u32qVJR9HR4um9fhpHfwWtblx3BE18FtZF2LrdojaM9uRRe8pgeLmm73aJuan+wTGJv5vOJPKxvnx" +
            "iM48AdwHpbE2dxFKuD2ITyCZjxD7WJBusaWiGnyxt9EstjQ5j51Ddo+msrrlLi1vBXg7U3QzCYGAa3mkjZm3zFEXaZrkzIXo9kAdtLk1PEKYeCWxz2/ppC2FUeSDSjdL0Rkjkee0riGE2RLlbCLYOs" +
            "E2Q8YPNqeiblKONIloaN6ciEZSqP3dDYBm4FeKKKAUok8cJLZu4dl6f+IcITkO+7UYvz54TbUy8grSJpYlF3Q2LZEDSFl9F4SX4iUTOi7LE8tdf4YNgCikznIwUrOrciRzTutfxwwUN5xIeIy8j6aN" +
            "nVfvF4qPVCx9yxPuPZIsAPI5xTo/wiQJo59IbAqFX9XP90wt4V4FTJb0BMK3P1ZHjubAWZnJPpF1p8ZFkSeAhmVxPf+79fMMpfQe2u1bfsarQQ5WkryB+BTU7bDBGZKUfODEmtG6Iu/1TksO+yiYNz" +
            "elgiyAfUsaOMGY5yjjWq6xsa8BY7ZkqfTfvvXZQ82/Zsq74/xo3Ll2i52vdxMW11PueAP9bP8lSQFj6WJAzzIM92yKCv9/kJ7eXPs3fr0iiS8Yrt8QsWUhMpOZoU6Sy7B/n2+8R0/gfovf7ysIR6HA" +
            "5nZDB0vO+KvILC9nReM1PXkypq9ks6RkIoSoktng57xaQPVq5MuMDrp+3VoFTTRMwSgTfnc0QP7XoU/45JAN4sveegCthG1Ea/bC2ZNekHxxa5KNIAerO5h+XqoF1nJtun3Vibq38BPZJ5G/v0yF1i" +
            "DquVXO46rkTiGPcvgcxDebjV9f/8ENKG");
        byte[] want = new byte[6000], got = new byte[6000];
        for (int i = 0; i < want.Length; i++) want[i] = i % 700 < 500 ? (byte)(i * 7 ^ i >> 4) : "PATHWEFT"u8[i % 8];
        check(ChdLzma.Decode(packed, got) == 6000 && got.AsSpan().SequenceEqual(want), "CHD: LZMA data packed by liblzma");
        check(ChdLzma.Decode(packed.AsSpan(0, packed.Length / 2), got) < 6000, "CHD: LZMA data cut off");
    }

    /// Two sessions of a version 3.5 image, laid out as cdirip and rom-properties read it: an audio track, then the game in 2336-byte sectors.
    static void CheckCdi(Action<bool, string> check)
    {
        byte[] ip = new byte[2048];
        "SEGA SEGAKATANA "u8.CopyTo(ip);
        "Orbit Example"u8.CopyTo(ip.AsSpan(0x80));
        var cdi = new MemoryStream();
        cdi.Write(new byte[(2 + 3) * 2352]);
        cdi.Write(new byte[2 * 2336 + 8]); cdi.Write(ip); cdi.Write(new byte[2336 - 8 - 2048 + 2336]);
        long header = cdi.Length;
        var w = new BinaryWriter(cdi);
        w.Write((ushort)2);
        Session(0, 2, 3, 2); Session(2, 2, 2, 1);
        w.Write(0x80000006u); w.Write((uint)(cdi.Length + 4 - header));
        check(new DreamcastFormat().Read(Mem(cdi.ToArray()), "test.cdi") is { Title: "Orbit Example" }, "Dreamcast: the last data track of a .cdi image");

        void Session(uint mode, uint pregap, uint length, uint readMode)
        {
            w.Write((ushort)1); w.Write(0u);
            for (int i = 0; i < 2; i++) w.Write([0, 0, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF]);
            w.Write(0u); w.Write((byte)5); w.Write("a.cdi"u8); w.Write(new byte[19]);
            w.Write(0x80000000u); w.Write(new byte[8]);
            w.Write((ushort)2); w.Write(pregap); w.Write(length);
            w.Write(0u); w.Write((ushort)0); w.Write(mode); w.Write(new byte[16]); w.Write(pregap + length); w.Write(new byte[16]); w.Write(readMode);
            w.Write(new byte[29 + 5]); w.Write(uint.MaxValue); w.Write(new byte[78]);
            w.Write(new byte[13]);
        }
    }

    static void CheckPkgAndVpk(Action<bool, string> check)
    {
        var fmt = new PlayStationPackageFormat();

        // Good PS3 PKG
        byte[] pkg = new byte[0x60];
        pkg[0] = 0x7F; pkg[1] = (byte)'P'; pkg[2] = (byte)'K'; pkg[3] = (byte)'G';
        BinaryPrimitives.WriteUInt16BigEndian(pkg.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt64BigEndian(pkg.AsSpan(0x18), 65536);
        "UP0001-NPUB00001_00-TESTGAME00000000"u8.CopyTo(pkg.AsSpan(0x30));
        var pkgInfo = fmt.Read(Mem(pkg), "test.pkg");
        check(pkgInfo is not null && pkgInfo.Console == "PlayStation 3" && pkgInfo.Encrypted &&
              Row(pkgInfo, "Title ID") == "NPUB00001", "PKG: good PS3");

        // Good Vita VPK (ZIP with sce_sys/param.sfo and sce_sys/icon0.png)
        byte[] sfo = BuildParamSfo(("TITLE", "Test Game"), ("TITLE_ID", "PCSE00001"), ("APP_VER", "01.00"), ("CATEGORY", "gd"));
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0];
        byte[] vpk;
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var s = zip.CreateEntry("sce_sys/param.sfo", CompressionLevel.NoCompression).Open()) s.Write(sfo);
                using (var s = zip.CreateEntry("sce_sys/icon0.png", CompressionLevel.Fastest).Open()) s.Write(png);
            }
            vpk = ms.ToArray();
        }
        var vpkInfo = fmt.Read(Mem(vpk), "test.vpk");
        check(vpkInfo is not null && vpkInfo.Console == "PlayStation Vita" && vpkInfo.Title == "Test Game" &&
              Row(vpkInfo, "Title ID") == "PCSE00001" && vpkInfo.Icon is not null, "VPK: good Vita");

        check(fmt.Read(Mem(pkg[..16]), "cut.pkg") is null, "PKG: cut off");
        check(fmt.Read(Mem(new byte[128]), "wrong.vpk") is null, "VPK: wrong type");
    }

    static byte[] BuildParamSfo(params (string Key, string Value)[] pairs)
    {
        var keys = new MemoryStream();
        var data = new MemoryStream();
        var keyOffs = new ushort[pairs.Length];
        var dataOffs = new uint[pairs.Length];
        var dataLens = new uint[pairs.Length];
        for (int i = 0; i < pairs.Length; i++)
        {
            keyOffs[i] = (ushort)keys.Position;
            keys.Write(Encoding.ASCII.GetBytes(pairs[i].Key));
            keys.WriteByte(0);
            dataOffs[i] = (uint)data.Position;
            byte[] val = Encoding.UTF8.GetBytes(pairs[i].Value + "\0");
            dataLens[i] = (uint)val.Length;
            data.Write(val);
        }
        int keyStart = 20 + pairs.Length * 16;
        int dataStart = keyStart + (int)keys.Length;
        byte[] buf = new byte[dataStart + (int)data.Length];
        buf[0] = 0; buf[1] = (byte)'P'; buf[2] = (byte)'S'; buf[3] = (byte)'F';
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8), (uint)keyStart);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12), (uint)dataStart);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16), (uint)pairs.Length);
        for (int i = 0; i < pairs.Length; i++)
        {
            int e = 20 + i * 16;
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(e), keyOffs[i]);
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(e + 2), 0x0204);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(e + 4), dataLens[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(e + 8), dataLens[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(e + 12), dataOffs[i]);
        }
        keys.ToArray().CopyTo(buf, keyStart);
        data.ToArray().CopyTo(buf, dataStart);
        return buf;
    }

    static void CheckSwitch(Action<bool, string> check)
    {
        var fmt = new SwitchFormat();

        // Good NSP (PFS0 with 1 .tik file)
        byte[] tikName = "0100123456789abc0000000000000005.tik\0"u8.ToArray();
        byte[] nsp = new byte[16 + 24 + tikName.Length];
        "PFS0"u8.CopyTo(nsp);
        BinaryPrimitives.WriteUInt32LittleEndian(nsp.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(nsp.AsSpan(8), (uint)tikName.Length);
        tikName.CopyTo(nsp, 40);

        var nspInfo = fmt.Read(Mem(nsp), "test.nsp");
        check(nspInfo is not null && nspInfo.Console == "Nintendo Switch" && nspInfo.Title is null &&
              nspInfo.Encrypted && Row(nspInfo, "Title ID") == "0100123456789ABC" &&
              Row(nspInfo, "Key generation") == "5" && Row(nspInfo, "Files") == "1", "Switch: good NSP");

        // Good XCI
        byte[] xci = new byte[0x200];
        "HEAD"u8.CopyTo(xci.AsSpan(0x100));
        xci[0x10D] = 0xE0; // 8 GiB
        var xciInfo = fmt.Read(Mem(xci), "test.xci");
        check(xciInfo is not null && xciInfo.Console == "Nintendo Switch" && xciInfo.Encrypted &&
              Row(xciInfo, "Cartridge size") == "8 GiB", "Switch: good XCI");

        check(fmt.Read(Mem(nsp[..10]), "cut.nsp") is null, "Switch: cut off");
        byte[] over = (byte[])nsp.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(over.AsSpan(4), 5000);
        check(fmt.Read(Mem(over), "over.nsp") is null, "Switch: oversized file count rejected");
        check(fmt.Read(Mem(new byte[64]), "wrong.nsp") is null, "Switch: wrong type");
    }

    sealed class BitWriter
    {
        readonly List<byte> bytes = [];
        int cur, bits;

        public void Write(uint val, int n)
        {
            for (int i = n - 1; i >= 0; i--)
            {
                cur = (cur << 1) | (int)((val >> i) & 1);
                if (++bits == 8) { bytes.Add((byte)cur); cur = 0; bits = 0; }
            }
        }

        public byte[] ToArray()
        {
            if (bits > 0) bytes.Add((byte)(cur << (8 - bits)));
            return [.. bytes];
        }
    }
}
#endif
