// GAME-03, GAME-05 (docs/GAMES.md): synthetic in-memory checks for home-console and patch readers.
#if DEBUG
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FileExplorer.Games;

internal static class ConsolesChecks
{
    internal static void Run(Action<bool, string> check)
    {
        CheckNes(check);
        CheckSnes(check);
        CheckN64(check);
        CheckMegaDrive(check);
        CheckSega8Bit(check);
        CheckAtari7800(check);
        CheckPatches(check);
    }

    static GameBytes Mem(byte[] data) => new GameStream(new MemoryStream(data, false), CancellationToken.None);

    static string Row(GameInfo info, string name) =>
        info?.Rows.FirstOrDefault(r => r.Name == name).Value;

    static void CheckNes(Action<bool, string> check)
    {
        var fmt = new NesFormat();

        // Good NES 2.0
        byte[] nes2 = new byte[16 + 32768 + 8192];
        "NES\x1A"u8.CopyTo(nes2);
        nes2[4] = 2; // 32 KiB PRG
        nes2[5] = 1; // 8 KiB CHR
        nes2[6] = 0x12; // mapper lo=1, battery=1
        nes2[7] = 0x08; // NES 2.0
        nes2[12] = 1; // PAL
        var info = fmt.Read(Mem(nes2), "test.nes");
        check(info is not null && info.Title is null && Row(info, "Format") == "NES 2.0" &&
              Row(info, "Mapper") == "1" && Row(info, "PRG ROM") == "32 KiB" &&
              Row(info, "CHR ROM") == "8 KiB" && Row(info, "Battery") == "Yes" &&
              Row(info, "TV system") == "PAL", "NES: good NES 2.0");

        // Good FDS with fwNES header
        byte[] fds = new byte[16 + 58];
        "FDS\x1A"u8.CopyTo(fds);
        fds[4] = 2;
        fds[16] = 0x01;
        "*NINTENDO-HVC*"u8.CopyTo(fds.AsSpan(17));
        fds[16 + 15] = 0x01; // Nintendo
        "TST"u8.CopyTo(fds.AsSpan(16 + 16));
        fds[16 + 20] = 2; // rev 2
        fds[16 + 34] = 0x49; // Japan
        var fdsInfo = fmt.Read(Mem(fds), "test.fds");
        check(fdsInfo is not null && fdsInfo.Console == "Famicom Disk System" &&
              Row(fdsInfo, "Product code") == "TST" && Row(fdsInfo, "Publisher") == "Nintendo" &&
              Row(fdsInfo, "Version") == "1.2" && Row(fdsInfo, "Disk sides") == "2", "NES: good FDS");

        // Cut off in middle
        check(fmt.Read(Mem(nes2[..10]), "cut.nes") is null, "NES: cut off");
        // Header promises more than there is (NES 2.0 falls back to iNES safely, no crash)
        byte[] over = new byte[32];
        "NES\x1A"u8.CopyTo(over);
        over[4] = 200;
        over[7] = 0x08;
        var overInfo = fmt.Read(Mem(over), "over.nes");
        check(overInfo is not null && Row(overInfo, "Format") == "iNES", "NES: header promises more");
        // Wrong type
        check(fmt.Read(Mem("not a nes file at all!"u8.ToArray()), "wrong.nes") is null, "NES: wrong type");
    }

    static void CheckSnes(Action<bool, string> check)
    {
        var fmt = new SnesFormat();

        // Good LoROM with 512-byte copier header
        byte[] rom = new byte[512 + 0x8000];
        int h = 512 + 0x7FB0;
        "01"u8.CopyTo(rom.AsSpan(h + 0x00));
        "TEST"u8.CopyTo(rom.AsSpan(h + 0x02));
        "Test Game"u8.CopyTo(rom.AsSpan(h + 0x10));
        rom[h + 0x25] = 0x20; // LoROM
        rom[h + 0x29] = 0x01; // North America
        rom[h + 0x2A] = 0x33; // extended header
        rom[h + 0x2B] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(h + 0x2C), 0xEDCB);
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(h + 0x2E), 0x1234);

        var info = fmt.Read(Mem(rom), "test.smc");
        check(info is not null && info.Title == "Test Game" &&
              Row(info, "Product code") == "TEST" && Row(info, "Publisher") == "Nintendo" &&
              Row(info, "Region") == "North America" && Row(info, "Version") == "1.1", "SNES: good LoROM+copier");

        // Cut off
        check(fmt.Read(Mem(rom[..0x4000]), "cut.sfc") is null, "SNES: cut off");
        // Header promises ExHiROM but file is small (invalid mapping at LoROM)
        byte[] over = new byte[0x8000];
        over[0x7FB0 + 0x25] = 0x25;
        check(fmt.Read(Mem(over), "over.sfc") is null, "SNES: header promises more");
        // Wrong type
        check(fmt.Read(Mem(new byte[0x8000]), "wrong.sfc") is null, "SNES: wrong type");
    }

    static void CheckN64(Action<bool, string> check)
    {
        var fmt = new N64Format();

        // Good z64 (big-endian)
        byte[] z64 = new byte[64];
        z64[0] = 0x80; z64[1] = 0x37; z64[2] = 0x12; z64[3] = 0x40; z64[7] = 0x0F;
        "Test Game"u8.CopyTo(z64.AsSpan(0x20));
        "NTSE"u8.CopyTo(z64.AsSpan(0x3B));
        z64[0x3F] = 1;
        var info = fmt.Read(Mem(z64), "test.z64");
        check(info is not null && info.Title == "Test Game" &&
              Row(info, "Product code") == "NTSE" && Row(info, "Region") == "North America" &&
              Row(info, "Version") == "1.1", "N64: good z64");

        // Good v64 (byte-swapped)
        byte[] v64 = new byte[64];
        for (int i = 0; i < 64; i += 2) { v64[i] = z64[i + 1]; v64[i + 1] = z64[i]; }
        var vInfo = fmt.Read(Mem(v64), "test.v64");
        check(vInfo is not null && vInfo.Title == "Test Game" && Row(vInfo, "Product code") == "NTSE", "N64: good v64");

        // Cut off
        check(fmt.Read(Mem(z64[..32]), "cut.z64") is null, "N64: cut off");
        // Header promises more (64-byte header only, still valid header)
        check(fmt.Read(Mem(z64), "small.z64") is not null, "N64: header-only");
        // Wrong type
        check(fmt.Read(Mem(new byte[64]), "wrong.z64") is null, "N64: wrong type");
    }

    static void CheckMegaDrive(Action<bool, string> check)
    {
        var fmt = new MegaDriveFormat();

        // Good Mega Drive
        byte[] md = new byte[0x200];
        "SEGA MEGA DRIVE "u8.CopyTo(md.AsSpan(0x100));
        "(C)SEGA 1995.JAN"u8.CopyTo(md.AsSpan(0x110));
        "Test Game"u8.CopyTo(md.AsSpan(0x150));
        "GM 00001009-00"u8.CopyTo(md.AsSpan(0x180));
        "JUE             "u8.CopyTo(md.AsSpan(0x1F0));
        var info = fmt.Read(Mem(md), "test.md");
        check(info is not null && info.Console == "Sega Mega Drive" && info.Title == "Test Game" &&
              Row(info, "Product code") == "GM 00001009-00" && Row(info, "Publisher") == "Sega" &&
              Row(info, "Region") == "Worldwide", "MegaDrive: good .md");

        // Cut off
        check(fmt.Read(Mem(md[..0x180]), "cut.md") is null, "MegaDrive: cut off");
        // SMD header promises 16 KB block that isn't there
        byte[] smdShort = new byte[600];
        smdShort[8] = 0xAA; smdShort[9] = 0xBB; smdShort[10] = 0x06;
        check(fmt.Read(Mem(smdShort), "over.smd") is null, "MegaDrive: SMD truncated");
        // Markdown file with .md extension
        check(fmt.Read(Mem(Encoding.UTF8.GetBytes("# Heading\n\nSome markdown text\n" + new string('x', 500))), "readme.md") is null, "MegaDrive: markdown .md");
    }

    static void CheckSega8Bit(Action<bool, string> check)
    {
        var fmt = new Sega8BitFormat();

        // Good SMS
        byte[] sms = new byte[0x8000];
        "TMR SEGA"u8.CopyTo(sms.AsSpan(0x7FF0));
        sms[0x7FF0 + 12] = 0x34;
        sms[0x7FF0 + 13] = 0x12;
        sms[0x7FF0 + 14] = 0x01; // version 1
        sms[0x7FF0 + 15] = 0x4C; // SMS Export, 32KB
        var info = fmt.Read(Mem(sms), "test.sms");
        check(info is not null && info.Console == "Sega Master System" &&
              Row(info, "Product code") == "1234" && Row(info, "Region") == "Export" &&
              Row(info, "Version") == "1.1", "Sega8Bit: good .sms");

        // Cut off
        check(fmt.Read(Mem(sms[..0x1000]), "cut.sms") is null, "Sega8Bit: cut off");
        // Header promises SDSC string past end
        byte[] over = (byte[])sms.Clone();
        "SDSC"u8.CopyTo(over.AsSpan(0x7FE0));
        BinaryPrimitives.WriteUInt16LittleEndian(over.AsSpan(0x7FE0 + 12), 0xFFF0);
        check(fmt.Read(Mem(over), "over.sms") is not null, "Sega8Bit: out-of-range SDSC pointer safe");
        // Wrong type
        check(fmt.Read(Mem(new byte[0x8000]), "wrong.sms") is null, "Sega8Bit: wrong type");
    }

    static void CheckAtari7800(Action<bool, string> check)
    {
        var fmt = new Atari7800Format();

        // Good A78
        byte[] a78 = new byte[0x80];
        a78[0] = 3;
        "ATARI7800"u8.CopyTo(a78.AsSpan(0x01));
        "Test Game"u8.CopyTo(a78.AsSpan(0x11));
        BinaryPrimitives.WriteUInt32BigEndian(a78.AsSpan(0x31), 32768);
        a78[0x39] = 0; // NTSC
        "ACTUAL CART DATA STARTS HERE"u8.CopyTo(a78.AsSpan(0x64));
        var info = fmt.Read(Mem(a78), "test.a78");
        check(info is not null && info.Console == "Atari 7800" && info.Title == "Test Game" &&
              Row(info, "TV system") == "NTSC" && Row(info, "ROM size") == "32 KiB", "Atari7800: good .a78");

        // Cut off
        check(fmt.Read(Mem(a78[..64]), "cut.a78") is null, "Atari7800: cut off");
        // Header promises large ROM size
        BinaryPrimitives.WriteUInt32BigEndian(a78.AsSpan(0x31), 0xFFFFFFFF);
        check(fmt.Read(Mem(a78), "over.a78") is not null, "Atari7800: large ROM size safe");
        // Wrong type
        check(fmt.Read(Mem(new byte[0x80]), "wrong.a78") is null, "Atari7800: wrong type");
    }

    static void CheckPatches(Action<bool, string> check)
    {
        var fmt = new PatchFormat();

        // Good IPS (1 record)
        byte[] ips = [.. "PATCH"u8, 0x00, 0x00, 0x10, 0x00, 0x02, 0xAA, 0xBB, .. "EOF"u8];
        var ipsInfo = fmt.Read(Mem(ips), "test.ips");
        check(ipsInfo is not null && ipsInfo.Console == "IPS patch" && Row(ipsInfo, "Records") == "1", "Patch: good IPS");
        // IPS promises more than there is
        byte[] ipsOver = [.. "PATCH"u8, 0x00, 0x00, 0x10, 0xFF, 0xFF, 0xAA];
        check(fmt.Read(Mem(ipsOver), "over.ips") is null, "Patch: IPS truncated record");

        // Good BPS (source=100, target=200, metadata=0)
        byte[] bps = new byte[4 + 1 + 2 + 1 + 12];
        "BPS1"u8.CopyTo(bps);
        bps[4] = 0x80 | 100; // 100
        bps[5] = 72;         // 72 + 128 = 200 (wait: (72) + ((0+1)<<7) = 200)
        bps[6] = 0x80 | 0;
        bps[7] = 0x80 | 0;
        BinaryPrimitives.WriteUInt32LittleEndian(bps.AsSpan(8), 0x12345678);
        BinaryPrimitives.WriteUInt32LittleEndian(bps.AsSpan(12), 0x9ABCDEF0);
        var bpsInfo = fmt.Read(Mem(bps), "test.bps");
        check(bpsInfo is not null && bpsInfo.Console == "BPS patch" &&
              Row(bpsInfo, "Source size") == "100 bytes" && Row(bpsInfo, "Target size") == "200 bytes" &&
              Row(bpsInfo, "Source CRC-32") == "12345678" && Row(bpsInfo, "Target CRC-32") == "9ABCDEF0", "Patch: good BPS");
        // Cut off BPS
        check(fmt.Read(Mem(bps[..10]), "cut.bps") is null, "Patch: cut off BPS");

        // Good PPF 3.0
        byte[] ppf = new byte[60];
        "PPF30"u8.CopyTo(ppf);
        "Test Game Patch"u8.CopyTo(ppf.AsSpan(6));
        var ppfInfo = fmt.Read(Mem(ppf), "test.ppf");
        check(ppfInfo is not null && ppfInfo.Console == "PPF patch" &&
              ppfInfo.Title == "Test Game Patch" && Row(ppfInfo, "Version") == "3.0", "Patch: good PPF");

        // Wrong type
        check(fmt.Read(Mem("not a patch file"u8.ToArray()), "wrong.bps") is null, "Patch: wrong type");
    }
}
#endif
