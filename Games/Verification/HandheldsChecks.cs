// Self-contained verification checks for Handhelds (GAME-02 and handheld part of GAME-03).
#if DEBUG
using System.Buffers.Binary;
using System.IO;
using System.Text;
using ZstdSharp;

namespace FileExplorer.Games;

internal static class HandheldsChecks
{
    sealed class MemBytes(byte[] data) : GameBytes
    {
        internal override long Length => data.Length;
        internal override int Read(long at, Span<byte> into)
        {
            if (at < 0 || at >= data.Length || into.IsEmpty) return 0;
            int n = (int)Math.Min(into.Length, data.Length - at);
            data.AsSpan((int)at, n).CopyTo(into);
            return n;
        }
    }

    internal static void Run(Action<bool, string> check)
    {
        check(Handhelds.All.Length == 10, "Handhelds.All has 10 readers");
        CheckNintendo3DS(check);
        CheckNintendoDS(check);
        CheckGameBoy(check);
        CheckGameBoyAdvance(check);
        CheckNeoGeoPocket(check);
        CheckWonderSwan(check);
        CheckAtariLynx(check);
        CheckVirtualBoy(check);
        CheckPokemonMini(check);
    }

    static string Row(GameInfo info, string name)
        => info?.Rows.FirstOrDefault(r => r.Name == name).Value;

    static void CheckNintendo3DS(Action<bool, string> check)
    {
        var fmt = new Nintendo3DS();

        // 1. 3DSX with SMDH and known Morton-ordered RGB565 icon pixels
        var smdh = BuildSmdh("Test Game", "Test Pub", 0x02);
        // Set tile (0,0) Morton index 2 -> pixel (0,1) to pure red RGB565 (0xF800)
        // Morton table: index 0=(0,0), 1=(1,0), 2=(0,1), 3=(1,1)
        BinaryPrimitives.WriteUInt16LittleEndian(smdh.AsSpan(0x2040 + 24 * 24 * 2 + 2 * 2), 0xF800);
        // Set tile (0,0) Morton index 1 -> pixel (1,0) to pure green RGB565 (0x07E0)
        BinaryPrimitives.WriteUInt16LittleEndian(smdh.AsSpan(0x2040 + 24 * 24 * 2 + 1 * 2), 0x07E0);

        var buf3dsx = new byte[0x100 + smdh.Length];
        "3DSX"u8.CopyTo(buf3dsx);
        BinaryPrimitives.WriteUInt16LittleEndian(buf3dsx.AsSpan(4), 44);
        BinaryPrimitives.WriteUInt32LittleEndian(buf3dsx.AsSpan(0x20), 0x100);
        BinaryPrimitives.WriteUInt32LittleEndian(buf3dsx.AsSpan(0x24), (uint)smdh.Length);
        smdh.CopyTo(buf3dsx, 0x100);

        var info3dsx = fmt.Read(new MemBytes(buf3dsx), "test.3dsx");
        check(info3dsx is { Console: "Nintendo 3DS", Title: "Test Game", Encrypted: false }, "3DSX good title");
        check(Row(info3dsx, "Publisher") == "Test Pub", "3DSX publisher");
        check(Row(info3dsx, "Region") == "USA", "3DSX region");
        check(info3dsx?.Icon is { Width: 48, Height: 48 }, "3DSX icon 48x48");
        if (info3dsx?.Icon is { } ic)
        {
            int pRed = (1 * 48 + 0) * 4;
            int pGrn = (0 * 48 + 1) * 4;
            check(ic.Bgra[pRed + 2] == 255 && ic.Bgra[pRed + 1] == 0 && ic.Bgra[pRed + 0] == 0 && ic.Bgra[pRed + 3] == 255, "3DSX icon red pixel (0,1)");
            check(ic.Bgra[pGrn + 1] == 255 && ic.Bgra[pGrn + 2] == 0 && ic.Bgra[pGrn + 0] == 0 && ic.Bgra[pGrn + 3] == 255, "3DSX icon green pixel (1,0)");
        }

        // 2. Z3DS wrapping the 3DSX
        var z3dsBuf = WrapZ3ds(buf3dsx, "3DSX"u8);
        var infoZ = fmt.Read(new MemBytes(z3dsBuf), "test.z3dsx");
        check(infoZ is { Console: "Nintendo 3DS", Title: "Test Game" }, "Z3DSX decompressed title");
        check(infoZ?.Icon is { Width: 48, Height: 48 }, "Z3DSX decompressed icon");

        // 3. Encrypted NCCH (.cxi) without NoCrypto bit
        var enc = new byte[0x400];
        "NCCH"u8.CopyTo(enc.AsSpan(0x100));
        BinaryPrimitives.WriteUInt64LittleEndian(enc.AsSpan(0x108), 0x0004000000123400UL);
        "01"u8.CopyTo(enc.AsSpan(0x110));
        BinaryPrimitives.WriteUInt16LittleEndian(enc.AsSpan(0x112), 0x0400);
        "CTR-P-TEST"u8.CopyTo(enc.AsSpan(0x150));
        enc[0x188 + 7] = 0x00; // Encrypted (NoCrypto bit 0x04 not set)
        var infoEnc = fmt.Read(new MemBytes(enc), "test.cxi");
        check(infoEnc is { Encrypted: true, Icon: null }, "3DS encrypted NCCH");
        check(Row(infoEnc, "Product code") == "CTR-P-TEST", "3DS encrypted product code");
        check(Row(infoEnc, "Title ID") == "0004000000123400", "3DS encrypted title ID");
        check(Row(infoEnc, "Publisher") == "Nintendo", "3DS encrypted publisher");

        // A decrypted dump often keeps the flag of the encrypted cartridge: a readable icon says otherwise.
        var plain = new byte[0x800 + 0x3800];
        enc.CopyTo(plain, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(0x1A0), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(0x1A4), 0x1D);
        "icon"u8.CopyTo(plain.AsSpan(0x400));
        BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(0x40C), 0x36C0);
        "SMDH"u8.CopyTo(plain.AsSpan(0x600));
        System.Text.Encoding.Unicode.GetBytes("Orbit Example").CopyTo(plain, 0x600 + 8 + 512 + 128);
        check(fmt.Read(new MemBytes(plain), "plain.cxi") is { Title: "Orbit Example", Encrypted: false, Icon: not null }, "3DS decrypted dump that still carries the flag");

        // 4. Truncated, over-promising, and wrong-type files
        check(fmt.Read(new MemBytes(buf3dsx[..16]), "cut.3dsx") is null, "3DS truncated");
        var over = new byte[512];
        "3DSX"u8.CopyTo(over);
        BinaryPrimitives.WriteUInt16LittleEndian(over.AsSpan(4), 44);
        BinaryPrimitives.WriteUInt32LittleEndian(over.AsSpan(0x20), 0x7FFFFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(over.AsSpan(0x24), 0x36C0);
        var infoOver = fmt.Read(new MemBytes(over), "over.3dsx");
        check(infoOver is not null && infoOver.Icon is null, "3DSX over-promising SMDH safe");
        check(fmt.Read(new MemBytes(Encoding.UTF8.GetBytes("not a 3ds file" + new string('x', 600))), "fake.3ds") is null, "3DS wrong type");
    }

    static byte[] BuildSmdh(string title, string pub, uint regionBits)
    {
        var b = new byte[0x36C0];
        "SMDH"u8.CopyTo(b);
        int enOff = 8 + 1 * 512;
        Encoding.Unicode.GetBytes(title).CopyTo(b, enOff);
        Encoding.Unicode.GetBytes(title).CopyTo(b, enOff + 128);
        Encoding.Unicode.GetBytes(pub).CopyTo(b, enOff + 384);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x2008 + 16), regionBits);
        return b;
    }

    static byte[] WrapZ3ds(byte[] payload, ReadOnlySpan<byte> underlyingMagic)
    {
        using var comp = new Compressor();
        byte[] frame = comp.Wrap(payload).ToArray();
        // Z3DS header (32) + compressed frame + skippable seek table (8 + 8 + 9 = 25)
        int seekTableLen = 8 + 8 + 9;
        var outBuf = new byte[32 + frame.Length + seekTableLen];
        "Z3DS"u8.CopyTo(outBuf);
        underlyingMagic.CopyTo(outBuf.AsSpan(4));
        outBuf[8] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(outBuf.AsSpan(10), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(12), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(outBuf.AsSpan(16), (ulong)(frame.Length + seekTableLen));
        BinaryPrimitives.WriteUInt64LittleEndian(outBuf.AsSpan(24), (ulong)payload.Length);
        frame.CopyTo(outBuf, 32);

        int st = 32 + frame.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(st), 0x184D2A5E);
        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(st + 4), 17);
        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(st + 8), (uint)frame.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(st + 12), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(st + 16), 1);
        outBuf[st + 20] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(st + 21), 0x8F92EAB1);
        return outBuf;
    }

    static void CheckNintendoDS(Action<bool, string> check)
    {
        var fmt = new NintendoDS();
        var buf = new byte[0x1200];
        "TEST GAME"u8.CopyTo(buf);
        "ATGE01"u8.CopyTo(buf.AsSpan(0x0C));
        buf[0x12] = 0x00;
        buf[0x1E] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x68), 0x400);
        byte[] logo = [0x24, 0xFF, 0xAE, 0x51, 0x69, 0x9A, 0xA2, 0x21, 0x3D, 0x84, 0x82, 0x0A, 0x84, 0xE4, 0x09, 0xAD];
        logo.CopyTo(buf, 0xC0);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x15C), 0xCF56);

        // Banner at 0x400
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x400), 0x0001);
        // Pixel (0,0) = index 0 (transparent), Pixel (1,0) = index 1 (pure blue BGR555 = 0x7C00)
        buf[0x420] = 0x10; // low nibble = 0, high nibble = 1
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x620 + 2), 0x7C00);
        Encoding.Unicode.GetBytes("Test Game").CopyTo(buf, 0x640 + 256); // English

        var info = fmt.Read(new MemBytes(buf), "test.nds");
        check(info is { Console: "Nintendo DS", Title: "Test Game" }, "NDS good title");
        check(Row(info, "Product code") == "ATGE", "NDS product code");
        check(Row(info, "Publisher") == "Nintendo", "NDS publisher");
        check(Row(info, "Region") == "USA", "NDS region");
        check(Row(info, "Version") == "Revision 2" && Row(info, "Languages") == "English", "NDS version");
        var first = (byte[])buf.Clone();
        first[0x1E] = 0;
        for (int i = 0; i < 6; i++) Encoding.Unicode.GetBytes("Test Game").CopyTo(first, 0x640 + i * 256);
        var repeated = fmt.Read(new MemBytes(first), "first.nds");
        check(Row(repeated, "Version") == "Original release" && Row(repeated, "Languages") == null, "NDS first release; one title repeated in every place names no languages");
        check(info?.Icon is { Width: 32, Height: 32 }, "NDS icon 32x32");
        if (info?.Icon is { } ic)
        {
            check(ic.Bgra[3] == 0, "NDS icon pixel (0,0) transparent");
            check(ic.Bgra[4] == 255 && ic.Bgra[5] == 0 && ic.Bgra[6] == 0 && ic.Bgra[7] == 255, "NDS icon pixel (1,0) blue");
        }

        check(fmt.Read(new MemBytes(buf[..0x100]), "cut.nds") is null, "NDS truncated");
        var over = (byte[])buf.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(over.AsSpan(0x68), 0x7FFFFFFF);
        check(fmt.Read(new MemBytes(over), "over.nds")?.Icon is null, "NDS over-promising banner safe");
        check(fmt.Read(new MemBytes(new byte[0x400]), "fake.nds") is null, "NDS wrong type");
    }

    static void CheckGameBoy(Action<bool, string> check)
    {
        var fmt = new GameBoy();
        var buf = new byte[0x200];
        byte[] logo = [0xCE, 0xED, 0x66, 0x66, 0xCC, 0x0D, 0x00, 0x0B, 0x03, 0x73, 0x00, 0x83, 0x00, 0x0C, 0x00, 0x0D, 0x00, 0x08, 0x11, 0x1F, 0x88, 0x89, 0x00, 0x0E];
        logo.CopyTo(buf, 0x104);
        "TEST GAME"u8.CopyTo(buf.AsSpan(0x134));
        buf[0x143] = 0xC0;
        "01"u8.CopyTo(buf.AsSpan(0x144));
        buf[0x14A] = 0x01;
        buf[0x14B] = 0x33;
        buf[0x14C] = 1;

        var info = fmt.Read(new MemBytes(buf), "test.gbc");
        check(info is { Console: "Game Boy Color", Title: "TEST GAME" }, "GBC good");
        check(Row(info, "Publisher") == "Nintendo", "GBC publisher");
        check(Row(info, "Region") == "Overseas", "GBC region");
        check(fmt.Read(new MemBytes(buf[..0x120]), "cut.gbc") is null, "GBC truncated");
        check(fmt.Read(new MemBytes(new byte[0x200]), "fake.gb") is null, "GB wrong type");
    }

    static void CheckGameBoyAdvance(Action<bool, string> check)
    {
        var fmt = new GameBoyAdvance();
        var buf = new byte[0x100];
        byte[] logo = [0x24, 0xFF, 0xAE, 0x51, 0x69, 0x9A, 0xA2, 0x21, 0x3D, 0x84, 0x82, 0x0A, 0x84, 0xE4, 0x09, 0xAD];
        logo.CopyTo(buf, 0x04);
        "TEST GAME"u8.CopyTo(buf.AsSpan(0xA0));
        "ATGE01"u8.CopyTo(buf.AsSpan(0xAC));
        buf[0xBC] = 3;

        var info = fmt.Read(new MemBytes(buf), "test.gba");
        check(info is { Console: "Game Boy Advance", Title: "TEST GAME" }, "GBA good");
        check(Row(info, "Product code") == "ATGE", "GBA code");
        check(Row(info, "Publisher") == "Nintendo", "GBA publisher");
        check(fmt.Read(new MemBytes(buf[..0x40]), "cut.gba") is null, "GBA truncated");
        check(fmt.Read(new MemBytes(new byte[0x100]), "fake.gba") is null, "GBA wrong type");
    }

    static void CheckNeoGeoPocket(Action<bool, string> check)
    {
        var fmt = new NeoGeoPocket();
        var buf = new byte[0x100];
        "COPYRIGHT BY SNK CORPORATION"u8.CopyTo(buf);
        buf[0x20] = 0x34;
        buf[0x21] = 0x12;
        buf[0x22] = 1;
        buf[0x23] = 0x10;
        "TEST GAME"u8.CopyTo(buf.AsSpan(0x24));

        var info = fmt.Read(new MemBytes(buf), "test.ngc");
        check(info is { Console: "Neo Geo Pocket Color", Title: "TEST GAME" }, "NGPC good");
        check(Row(info, "Product code") == "1234", "NGPC code");
        check(Row(info, "Publisher") == "SNK", "NGPC publisher");
        check(Row(info, "Version") == "Revision 1", "NGPC version");
        check(fmt.Read(new MemBytes(buf[..16]), "cut.ngc") is null, "NGPC truncated");
        check(fmt.Read(new MemBytes(new byte[0x100]), "fake.ngp") is null, "NGP wrong type");
    }

    static void CheckWonderSwan(Action<bool, string> check)
    {
        var fmt = new WonderSwan();
        var buf = new byte[16 * 1024];
        int f = buf.Length - 11;
        buf[f + 0] = 0;
        buf[f + 1] = 0x01; // Bandai
        buf[f + 2] = 0x01; // Color
        buf[f + 3] = 0x2A;
        buf[f + 4] = 1;

        var info = fmt.Read(new MemBytes(buf), "test.wsc");
        check(info is { Console: "WonderSwan Color" }, "WSC good");
        check(Row(info, "Publisher") == "Bandai", "WSC publisher");
        check(Row(info, "Product code") == "2A", "WSC code");
        check(fmt.Read(new MemBytes(buf[..1000]), "cut.wsc") is null, "WSC truncated");
        check(fmt.Read(new MemBytes(Encoding.UTF8.GetBytes("not a ws rom")), "fake.ws") is null, "WS wrong type");
    }

    static void CheckAtariLynx(Action<bool, string> check)
    {
        var fmt = new AtariLynx();
        var buf = new byte[0x80];
        "LYNX"u8.CopyTo(buf);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8), 1);
        "Test Game"u8.CopyTo(buf.AsSpan(10));
        "Atari"u8.CopyTo(buf.AsSpan(42));

        var info = fmt.Read(new MemBytes(buf), "test.lnx");
        check(info is { Console: "Atari Lynx", Title: "Test Game" }, "Lynx good");
        check(Row(info, "Publisher") == "Atari", "Lynx publisher");
        check(fmt.Read(new MemBytes(buf[..16]), "cut.lnx") is null, "Lynx truncated");
        check(fmt.Read(new MemBytes(new byte[0x80]), "fake.lnx") is null, "Lynx wrong type");
    }

    static void CheckVirtualBoy(Action<bool, string> check)
    {
        var fmt = new VirtualBoy();
        var buf = new byte[4096];
        int f = buf.Length - 0x220;
        "TEST GAME"u8.CopyTo(buf.AsSpan(f));
        "01"u8.CopyTo(buf.AsSpan(f + 25));
        "VTGE"u8.CopyTo(buf.AsSpan(f + 27));
        buf[f + 31] = 0;

        var info = fmt.Read(new MemBytes(buf), "test.vb");
        check(info is { Console: "Virtual Boy", Title: "TEST GAME" }, "VB good");
        check(Row(info, "Product code") == "VTGE", "VB code");
        check(Row(info, "Publisher") == "Nintendo", "VB publisher");
        check(fmt.Read(new MemBytes(buf[..1000]), "cut.vb") is null, "VB truncated");
        check(fmt.Read(new MemBytes(Encoding.UTF8.GetBytes("Module Program\nSub Main()\nEnd Sub\nEnd Module\n")), "script.vb") is null, "VB script rejected");
    }

    static void CheckPokemonMini(Action<bool, string> check)
    {
        var fmt = new PokemonMini();
        var buf = new byte[0x2200];
        "MN"u8.CopyTo(buf.AsSpan(0x2100));
        "NINTENDO"u8.CopyTo(buf.AsSpan(0x2100 + 0xA4));
        "MPTE"u8.CopyTo(buf.AsSpan(0x2100 + 0xAC));
        "TEST GAME"u8.CopyTo(buf.AsSpan(0x2100 + 0xB0));

        var info = fmt.Read(new MemBytes(buf), "test.min");
        check(info is { Console: "Pokémon Mini", Title: "TEST GAME" }, "PokemonMini good");
        check(Row(info, "Product code") == "MPTE", "PokemonMini code");
        check(Row(info, "Region") == "USA", "PokemonMini region");
        check(fmt.Read(new MemBytes(buf[..0x1000]), "cut.min") is null, "PokemonMini truncated");
        check(fmt.Read(new MemBytes(Encoding.UTF8.GetBytes("function a(){return 1;}//minified")), "app.min") is null, "PokemonMini minified text rejected");
    }
}
#endif
