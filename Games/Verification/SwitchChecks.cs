// GAME-09a to GAME-09f (docs/GAMES-PICTURES.md): synthetic checks for Switch key parsing, NCA/RomFS/NACP/CNMT/Ticket decryption.
#if DEBUG
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace FileExplorer.Games;

internal static class SwitchChecks
{
    static readonly byte[] TinyJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0xFF, 0xD9];

    internal static void Run(Action<bool, string> check)
    {
        var savedKeys = SwitchFormat.Keys;
        try
        {
            CheckKeyParser(check);
            CheckNspAndXci(check);
            CheckWrongAndMissingKeys(check);
            CheckTicketAndDlcAndUpdate(check);
            CheckDeflateAndBomb(check);
            CheckHashType6AndMultiGame(check);
            CheckCnmtXmlWithoutKeys(check);
            CheckBudgetLimit(check);
        }
        finally
        {
            SwitchFormat.Keys = savedKeys;
        }
    }

    static GameBytes Mem(byte[] data) => new GameStream(new MemoryStream(data, false), CancellationToken.None);
    static string Row(GameInfo info, string name) => info?.Rows.FirstOrDefault(r => r.Name == name).Value;

    static void CheckKeyParser(Action<bool, string> check)
    {
        byte[] hk = RandomNumberGenerator.GetBytes(32);
        byte[] ak = RandomNumberGenerator.GetBytes(16);
        byte[] tk = RandomNumberGenerator.GetBytes(16);
        string text = $"; comment\r\n# hash comment\r\nHEADER_KEY = {Convert.ToHexString(hk)} ; inline\r\n" +
                      $"key_area_key_application_05 = {Convert.ToHexString(ak).ToLowerInvariant()}\r\n" +
                      $"titlekek_05 = {Convert.ToHexString(tk)}\r\n" +
                      "header_key = deadbeef\r\n" + // wrong length ignored
                      "key_area_key_application_06 = zzzz\r\n";

        var keys = SwitchKeys.Parse(text);
        check(keys.Missing is null && keys.HeaderKey.AsSpan().SequenceEqual(hk) &&
              keys.KeyAreaKeyApplication(5).AsSpan().SequenceEqual(ak) &&
              keys.TitleKek(5).AsSpan().SequenceEqual(tk) &&
              keys.KeyAreaKeyApplication(6) is null &&
              !keys.ToString().Contains(Convert.ToHexString(hk), StringComparison.OrdinalIgnoreCase),
            "Switch keys: CRLF, comments, upper/lower case, wrong lengths ignored, safe ToString");

        var noHk = SwitchKeys.Parse($"key_area_key_application_00 = {Convert.ToHexString(ak)}");
        check(noHk.Missing == "header_key", "Switch keys: missing header_key reported");
    }

    static void CheckNspAndXci(Action<bool, string> check)
    {
        byte[] hk = RandomNumberGenerator.GetBytes(32);
        byte[] ak = RandomNumberGenerator.GetBytes(16);
        byte[] tk = RandomNumberGenerator.GetBytes(16);
        var keys = SwitchKeys.Parse($"header_key = {Convert.ToHexString(hk)}\nkey_area_key_application_04 = {Convert.ToHexString(ak)}\ntitlekek_04 = {Convert.ToHexString(tk)}");
        SwitchFormat.Keys = () => keys;

        byte[] metaNca = BuildMetaNca(hk, ak, null, 5, 0x0100AABBCCDDEE00UL, 65536, 0x80, 0);
        byte[] ctrlNca = BuildControlNca(hk, ak, null, 5, 3, BuildNacp(false, ("Orbit Game", "Orbit Pub"), ("Orbit UK", "Orbit Pub")), ("icon_AmericanEnglish.dat", TinyJpeg), 0x0100AABBCCDDEE00UL);
        byte[] nsp = BuildPfs0(("meta.cnmt.nca", metaNca), ("ctrl.nca", ctrlNca));

        var fmt = new SwitchFormat();
        var info = fmt.Read(Mem(nsp), "game.nsp");
        check(info is not null && !info.Encrypted && info.Title == "Orbit Game" &&
              Row(info, "Publisher") == "Orbit Pub" && Row(info, "Title ID") == "0100AABBCCDDEE00" &&
              Row(info, "Type") == "Game" && Row(info, "Version") == "1.0.0" &&
              Row(info, "Version number") == "v65536" && Row(info, "SDK") == "14.3.0" &&
              Row(info, "Key generation") == "5" && Row(info, "Title key (encrypted)") == "No ticket" &&
              info.Icon is { Width: 0 } && info.Icon.Bgra.AsSpan().SequenceEqual(TinyJpeg),
            "Switch NSP: right keys read title, publisher, icon, version, SDK, meta");

        byte[] xci = BuildXci(("meta.cnmt.nca", metaNca), ("ctrl.nca", ctrlNca));
        var xInfo = fmt.Read(Mem(xci), "game.xci");
        check(xInfo is not null && !xInfo.Encrypted && xInfo.Title == "Orbit Game" &&
              Row(xInfo, "Cartridge size") == "8 GiB" && xInfo.Icon is not null,
            "Switch XCI: secure partition HFS0 decrypted");

        // the art of another game in the same package
        byte[] other = BuildControlNca(hk, ak, null, 5, 3, BuildNacp(false, ("Other Game", "Orbit Pub")), ("icon_AmericanEnglish.dat", TinyJpeg), 0x0100112233440000UL);
        var alone = fmt.Read(Mem(BuildPfs0(("meta.cnmt.nca", metaNca), ("other.nca", other))), "alone.nsp");
        check(alone is { Title: null, Icon: null, Encrypted: false } && Row(alone, "Title ID") == "0100AABBCCDDEE00" && Row(alone, "Keys") is null, "Switch: a game without title and picture of its own does not take another game's");
        byte[] addOn = BuildMetaNca(hk, ak, null, 5, 0x0100AABBCCDDF001UL, 0, 0x82, 0x0100AABBCCDDEE00UL);
        check(fmt.Read(Mem(BuildPfs0(("add.cnmt.nca", addOn), ("other.nca", other))), "add.nsp") is { Title: null, Icon: null }, "Switch: nor does an add-on");
        check(fmt.Read(Mem(BuildPfs0(("add.cnmt.nca", addOn), ("other.nca", other), ("ctrl.nca", ctrlNca))), "add.nsp") is { Title: "Orbit Game", Icon: not null }, "Switch: an add-on shows the game it belongs to");

        // what follows the sixteen plain titles is no language
        byte[] nacp = BuildNacp(false, ("Plain Game", "Orbit Pub"));
        "Ghost Name"u8.CopyTo(nacp.AsSpan(0x3000)); "Ghost Maker"u8.CopyTo(nacp.AsSpan(0x3200)); nacp[0x3215] = 0;
        var plain = fmt.Read(Mem(BuildPfs0(("ctrl.nca", BuildControlNca(hk, ak, null, 5, 3, nacp, ("icon_AmericanEnglish.dat", TinyJpeg))))), "plain.nsp");
        check(plain?.Title == "Plain Game" && !plain.Rows.Any(r => r.Value.Contains("Ghost") || r.Value.Contains("Chinese") || r.Value.Contains("Portuguese")), "Switch: what follows sixteen plain titles is not taken for more languages");
    }

    static void CheckWrongAndMissingKeys(Action<bool, string> check)
    {
        byte[] hk = RandomNumberGenerator.GetBytes(32);
        byte[] wrongHk = RandomNumberGenerator.GetBytes(32);
        byte[] ak = RandomNumberGenerator.GetBytes(16);
        byte[] metaNca = BuildMetaNca(hk, ak, null, 5, 0x0100112233445500UL, 0, 0x80, 0);
        byte[] nsp = BuildPfs0(("meta.cnmt.nca", metaNca));
        var fmt = new SwitchFormat();

        SwitchFormat.Keys = () => SwitchKeys.Parse($"header_key = {Convert.ToHexString(wrongHk)}\nkey_area_key_application_04 = {Convert.ToHexString(ak)}");
        var bad = fmt.Read(Mem(nsp), "bad.nsp");
        check(bad is not null && bad.Encrypted && Row(bad, "Keys") == "The key file does not fit",
            "Switch: wrong header key reported");

        SwitchFormat.Keys = () => SwitchKeys.Parse($"header_key = {Convert.ToHexString(hk)}");
        var miss = fmt.Read(Mem(nsp), "miss.nsp");
        check(miss is not null && miss.Encrypted && Row(miss, "Keys") == "Missing key_area_key_application_04",
            "Switch: missing application key reported");
    }

    static void CheckTicketAndDlcAndUpdate(Action<bool, string> check)
    {
        byte[] hk = RandomNumberGenerator.GetBytes(32);
        byte[] ak = RandomNumberGenerator.GetBytes(16);
        byte[] tk = RandomNumberGenerator.GetBytes(16);
        byte[] titleKeyPlain = RandomNumberGenerator.GetBytes(16);
        byte[] titleKeyEnc = EncryptEcb(titleKeyPlain, tk);
        byte[] rightsId = new byte[16];
        BinaryPrimitives.WriteUInt64BigEndian(rightsId, 0x0100556677889900UL);
        rightsId[15] = 5;

        SwitchFormat.Keys = () => SwitchKeys.Parse($"header_key = {Convert.ToHexString(hk)}\nkey_area_key_application_04 = {Convert.ToHexString(ak)}\ntitlekek_04 = {Convert.ToHexString(tk)}");
        var fmt = new SwitchFormat();

        // Ticket-encrypted game
        byte[] tik = BuildTicket(rightsId, titleKeyEnc);
        byte[] ctrlNca = BuildControlNca(hk, titleKeyPlain, rightsId, 5, 3, BuildNacp(false, ("Ticket Game", "Tik Pub")), ("icon_AmericanEnglish.dat", TinyJpeg), 0x0100556677889900UL);
        byte[] metaNca = BuildMetaNca(hk, ak, null, 5, 0x0100556677889900UL, 0, 0x80, 0);
        byte[] nsp = BuildPfs0(($"{Convert.ToHexString(rightsId).ToLowerInvariant()}.tik", tik), ("meta.cnmt.nca", metaNca), ("ctrl.nca", ctrlNca));
        var tInfo = fmt.Read(Mem(nsp), "tik.nsp");
        check(tInfo is not null && !tInfo.Encrypted && tInfo.Title == "Ticket Game" &&
              Row(tInfo, "Title key (encrypted)") == Convert.ToHexString(titleKeyEnc),
            "Switch: ticket-encrypted game decrypted with titlekek and shows encrypted title key");
        var none = fmt.Read(Mem(BuildPfs0(("meta.cnmt.nca", metaNca), ("ctrl.nca", ctrlNca))), "untik.nsp");
        check(none is { Encrypted: true, Title: null } && Row(none, "Title ID") == "0100556677889900" && Row(none, "Keys") == "Missing a shared ticket with the title key",
            "Switch: a game whose ticket is not in the package says so and keeps what its description tells");

        // DLC without control part
        byte[] dlcMeta = BuildMetaNca(hk, ak, null, 5, 0x0100556677889901UL, 0, 0x82, 0x0100556677889900UL);
        var dlcInfo = fmt.Read(Mem(BuildPfs0(("dlc.cnmt.nca", dlcMeta))), "dlc.nsp");
        check(dlcInfo is not null && !dlcInfo.Encrypted && dlcInfo.Title is null && dlcInfo.Icon is null &&
              Row(dlcInfo, "Type") == "DLC" && Row(dlcInfo, "Belongs to") == "0100556677889900",
            "Switch: DLC without control part is not marked encrypted and shows Belongs to");

        // Update
        byte[] updMeta = BuildMetaNca(hk, ak, null, 5, 0x0100556677889800UL, 131072, 0x81, 0x0100556677889900UL);
        var updInfo = fmt.Read(Mem(BuildPfs0(("upd.cnmt.nca", updMeta))), "upd.nsp");
        check(updInfo is not null && !updInfo.Encrypted && Row(updInfo, "Type") == "Update" &&
              Row(updInfo, "Version number") == "v131072" && Row(updInfo, "Belongs to") == "0100556677889900",
            "Switch: Update shows Type, Version number and Belongs to");
    }

    static void CheckDeflateAndBomb(Action<bool, string> check)
    {
        byte[] hk = RandomNumberGenerator.GetBytes(32);
        byte[] ak = RandomNumberGenerator.GetBytes(16);
        SwitchFormat.Keys = () => SwitchKeys.Parse($"header_key = {Convert.ToHexString(hk)}\nkey_area_key_application_04 = {Convert.ToHexString(ak)}");
        var fmt = new SwitchFormat();

        // Deflate titles (format 1)
        byte[] defCtrl = BuildControlNca(hk, ak, null, 5, 3, BuildNacp(true, ("Deflate Title", "Deflate Pub")), ("icon_AmericanEnglish.dat", TinyJpeg));
        var dInfo = fmt.Read(Mem(BuildPfs0(("ctrl.nca", defCtrl))), "def.nsp");
        check(dInfo is not null && dInfo.Title == "Deflate Title" && Row(dInfo, "Publisher") == "Deflate Pub",
            "Switch: Deflate NACP titles unpacked");

        // Deflate bomb (> 64 KB)
        byte[] bombNacp = new byte[0x4000];
        bombNacp[0x3215] = 1;
        "1.0.0"u8.CopyTo(bombNacp.AsSpan(0x3060));
        using (var ms = new MemoryStream())
        {
            using (var ds = new DeflateStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
                ds.Write(new byte[128 * 1024]);
            byte[] comp = ms.ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(bombNacp, (ushort)comp.Length);
            comp.CopyTo(bombNacp, 2);
        }
        byte[] bombCtrl = BuildControlNca(hk, ak, null, 5, 3, bombNacp, ("icon_AmericanEnglish.dat", TinyJpeg));
        var bInfo = fmt.Read(Mem(BuildPfs0(("ctrl.nca", bombCtrl))), "bomb.nsp");
        check(bInfo is not null && bInfo.Title is null && Row(bInfo, "Version") == "1.0.0",
            "Switch: oversized Deflate NACP rejected without throwing");
    }

    static void CheckHashType6AndMultiGame(Action<bool, string> check)
    {
        byte[] hk = RandomNumberGenerator.GetBytes(32);
        byte[] ak = RandomNumberGenerator.GetBytes(16);
        SwitchFormat.Keys = () => SwitchKeys.Parse($"header_key = {Convert.ToHexString(hk)}\nkey_area_key_application_04 = {Convert.ToHexString(ak)}");
        var fmt = new SwitchFormat();

        byte[] ctrl1 = BuildControlNca(hk, ak, null, 5, 6, BuildNacp(false, ("First Game", "Pub 1")), ("icon_AmericanEnglish.dat", TinyJpeg), 0x0100000000000000UL);
        byte[] ctrl2 = BuildControlNca(hk, ak, null, 5, 6, BuildNacp(false, ("Second Game", "Pub 2")), ("icon_AmericanEnglish.dat", TinyJpeg), 0x0100000000002000UL);
        byte[] meta1 = BuildMetaNca(hk, ak, null, 5, 0x0100000000000001UL, 0, 0x80, 0);
        byte[] xci = BuildXci(("c2.nca", ctrl2), ("m1.cnmt.nca", meta1), ("c1.nca", ctrl1));
        var info = fmt.Read(Mem(xci), "multi.xci");
        check(info is not null && info.Title == "First Game" && Row(info, "Title ID") == "0100000000000001",
            "Switch: hash type 6 and multi-game cartridge shows first described game");
    }

    static void CheckCnmtXmlWithoutKeys(Action<bool, string> check)
    {
        SwitchFormat.Keys = null;
        byte[] xml = Encoding.UTF8.GetBytes("<ContentMeta><Id>0x0100abcdef012345</Id><Version>196608</Version></ContentMeta>");
        byte[] nsp = BuildPfs0(("game.cnmt.xml", xml));
        var info = new SwitchFormat().Read(Mem(nsp), "xml.nsp");
        check(info is not null && info.Encrypted && Row(info, "Title ID") == "0100ABCDEF012345" &&
              Row(info, "Version number") == "v196608",
            "Switch: .cnmt.xml read without keys");
    }

    static void CheckBudgetLimit(Action<bool, string> check)
    {
        byte[] hk = RandomNumberGenerator.GetBytes(32);
        byte[] ak = RandomNumberGenerator.GetBytes(16);
        SwitchFormat.Keys = () => SwitchKeys.Parse($"header_key = {Convert.ToHexString(hk)}\nkey_area_key_application_04 = {Convert.ToHexString(ak)}");

        byte[] metaNca = BuildMetaNca(hk, ak, null, 5, 0x0100998877665500UL, 0, 0x80, 0);
        byte[] ctrlNca = BuildControlNca(hk, ak, null, 5, 3, BuildNacp(false, ("Budget Game", "Pub")), ("icon_AmericanEnglish.dat", TinyJpeg), 0x0100998877665500UL);
        byte[] nsp = BuildPfs0(("meta.cnmt.nca", metaNca), ("ctrl.nca", ctrlNca));

        // Wrap in a GameBytes that throws InvalidDataException when reading the control NCA's data (simulating 16 MB budget).
        var limited = new BudgetCutBytes(nsp, nsp.Length - ctrlNca.Length + 0xC00);
        var info = new SwitchFormat().Read(limited, "budget.nsp");
        check(info is not null && Row(info, "Title ID") == "0100998877665500" && info.Icon is null && !info.Encrypted && Row(info, "Keys") == SwitchFormat.Unreadable,
            "Switch: control part beyond budget keeps meta rows without throwing, and says that content could not be read");
    }

    sealed class BudgetCutBytes(byte[] data, long cutAt) : GameBytes
    {
        internal override long Length => data.Length;
        internal override int Read(long at, Span<byte> into)
        {
            if (at >= cutAt) throw new InvalidDataException("Budget exceeded");
            int n = (int)Math.Min(into.Length, data.Length - at);
            data.AsSpan((int)at, n).CopyTo(into);
            return n;
        }
    }

    internal static byte[] BuildNacp(bool deflate, params (string Name, string Pub)[] titles)
    {
        byte[] nacp = new byte[0x4000];
        "1.0.0"u8.CopyTo(nacp.AsSpan(0x3060));
        byte[] raw = new byte[Math.Max(16, titles.Length) * 0x300];
        for (int i = 0; i < titles.Length; i++)
        {
            Encoding.UTF8.GetBytes(titles[i].Name).CopyTo(raw, i * 0x300);
            Encoding.UTF8.GetBytes(titles[i].Pub).CopyTo(raw, i * 0x300 + 0x200);
        }
        if (!deflate)
        {
            raw.AsSpan(0, 0x3000).CopyTo(nacp);
        }
        else
        {
            nacp[0x3215] = 1;
            using var ms = new MemoryStream();
            using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true)) ds.Write(raw);
            byte[] comp = ms.ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(nacp, (ushort)comp.Length);
            comp.CopyTo(nacp, 2);
        }
        return nacp;
    }

    static byte[] BuildTicket(byte[] rightsId, byte[] encTitleKey)
    {
        byte[] tik = new byte[0x2C0];
        BinaryPrimitives.WriteUInt32LittleEndian(tik, 0x010004);
        encTitleKey.CopyTo(tik, 0x180);
        tik[0x140 + 0x141] = 0; // common
        rightsId.CopyTo(tik, 0x2A0);
        return tik;
    }

    internal static byte[] BuildMetaNca(byte[] headerKey, byte[] appKey, byte[] rightsId, byte keyGen, ulong titleId, uint version, byte cnmtType, ulong otherId)
    {
        byte[] cnmt = new byte[0x30];
        BinaryPrimitives.WriteUInt64LittleEndian(cnmt, titleId);
        BinaryPrimitives.WriteUInt32LittleEndian(cnmt.AsSpan(8), version);
        cnmt[0x0C] = cnmtType;
        BinaryPrimitives.WriteUInt64LittleEndian(cnmt.AsSpan(0x20), otherId);

        byte[] pfs0 = BuildPfs0(("title.cnmt", cnmt));
        int secLen = ((pfs0.Length + 0x1FF) / 0x200) * 0x200;
        byte[] sec = new byte[secLen];
        pfs0.CopyTo(sec, 0);

        byte[] sb = new byte[0xF8];
        BinaryPrimitives.WriteUInt64LittleEndian(sb.AsSpan(0x38), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(sb.AsSpan(0x40), (ulong)pfs0.Length);

        return BuildNca(headerKey, appKey, rightsId, 1, keyGen, 1, 2, sb, sec);
    }

    internal static byte[] BuildControlNca(byte[] headerKey, byte[] keyOrTitleKey, byte[] rightsId, byte keyGen, byte hashType, byte[] nacp, (string Name, byte[] Data) icon, ulong programId = 0)
    {
        var files = new (string Name, byte[] Data)[] { ("control.nacp", nacp), icon };
        using var metaMs = new MemoryStream();
        using var dataMs = new MemoryStream();
        foreach (var f in files)
        {
            byte[] nameBytes = Encoding.UTF8.GetBytes(f.Name);
            byte[] entry = new byte[(0x20 + nameBytes.Length + 3) & ~3];
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(4), uint.MaxValue);
            BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(8), (ulong)dataMs.Position);
            BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(0x10), (ulong)f.Data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(0x1C), (uint)nameBytes.Length);
            nameBytes.CopyTo(entry, 0x20);
            metaMs.Write(entry);
            dataMs.Write(f.Data);
        }
        byte[] metaBytes = metaMs.ToArray();
        byte[] dataBytes = dataMs.ToArray();
        byte[] romfs = new byte[0x50 + metaBytes.Length + dataBytes.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(romfs, 0x50);
        BinaryPrimitives.WriteUInt64LittleEndian(romfs.AsSpan(0x38), 0x50);
        BinaryPrimitives.WriteUInt64LittleEndian(romfs.AsSpan(0x40), (ulong)metaBytes.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(romfs.AsSpan(0x48), (ulong)(0x50 + metaBytes.Length));
        metaBytes.CopyTo(romfs, 0x50);
        dataBytes.CopyTo(romfs, 0x50 + metaBytes.Length);

        int secLen = ((romfs.Length + 0x1FF) / 0x200) * 0x200;
        byte[] sec = new byte[secLen];
        romfs.CopyTo(sec, 0);

        byte[] sb = new byte[0xF8];
        "IVFC"u8.CopyTo(sb);
        BinaryPrimitives.WriteUInt64LittleEndian(sb.AsSpan(0x88), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(sb.AsSpan(0x90), (ulong)romfs.Length);

        return BuildNca(headerKey, keyOrTitleKey, rightsId, 2, keyGen, 0, hashType, sb, sec, programId);
    }

    static byte[] BuildNca(byte[] headerKey, byte[] keyOrTitleKey, byte[] rightsId, byte contentType, byte keyGen, byte fsType, byte hashType, byte[] superblock, byte[] sectionPlain, ulong programId = 0)
    {
        byte[] hdr = new byte[0xC00];
        "NCA3"u8.CopyTo(hdr.AsSpan(0x200));
        hdr[0x205] = contentType;
        hdr[0x206] = keyGen;
        hdr[0x21D] = 0; hdr[0x21E] = 3; hdr[0x21F] = 14; // SDK 14.3.0
        hdr[0x220] = keyGen;
        BinaryPrimitives.WriteUInt64LittleEndian(hdr.AsSpan(0x210), programId);

        byte[] secKey;
        if (rightsId is not null)
        {
            rightsId.CopyTo(hdr, 0x230);
            secKey = keyOrTitleKey;
        }
        else
        {
            secKey = RandomNumberGenerator.GetBytes(16);
            EncryptEcb(secKey, keyOrTitleKey).CopyTo(hdr, 0x320);
        }

        uint startBlk = 0xC00 / 0x200;
        uint endBlk = startBlk + (uint)(sectionPlain.Length / 0x200);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x240), startBlk);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x244), endBlk);

        hdr[0x400] = 2;
        hdr[0x402] = fsType;
        hdr[0x403] = hashType;
        hdr[0x404] = 3; // AES-CTR
        superblock.CopyTo(hdr, 0x408);
        byte[] secCtr = [1, 2, 3, 4, 5, 6, 7, 8];
        secCtr.CopyTo(hdr, 0x400 + 0x140);

        byte[] nca = new byte[0xC00 + sectionPlain.Length];
        EncryptXtsSectors(hdr, nca.AsSpan(0, 0xC00), headerKey, 0);
        XorAesCtr(sectionPlain, nca.AsSpan(0xC00), secKey, secCtr, 0xC00);
        return nca;
    }

    internal static byte[] BuildPfs0(params (string Name, byte[] Data)[] files)
    {
        using var strs = new MemoryStream();
        var nameOffs = new uint[files.Length];
        for (int i = 0; i < files.Length; i++)
        {
            nameOffs[i] = (uint)strs.Position;
            strs.Write(Encoding.UTF8.GetBytes(files[i].Name));
            strs.WriteByte(0);
        }
        byte[] strBytes = strs.ToArray();
        int headerLen = 16 + files.Length * 24 + strBytes.Length;
        long totalData = 0;
        foreach (var f in files) totalData += f.Data.Length;

        byte[] buf = new byte[headerLen + totalData];
        "PFS0"u8.CopyTo(buf);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), (uint)files.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8), (uint)strBytes.Length);
        long cur = 0;
        for (int i = 0; i < files.Length; i++)
        {
            int e = 16 + i * 24;
            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(e), (ulong)cur);
            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(e + 8), (ulong)files[i].Data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(e + 16), nameOffs[i]);
            files[i].Data.CopyTo(buf, headerLen + (int)cur);
            cur += files[i].Data.Length;
        }
        strBytes.CopyTo(buf, 16 + files.Length * 24);
        return buf;
    }

    static byte[] BuildHfs0(params (string Name, byte[] Data)[] files)
    {
        using var strs = new MemoryStream();
        var nameOffs = new uint[files.Length];
        for (int i = 0; i < files.Length; i++)
        {
            nameOffs[i] = (uint)strs.Position;
            strs.Write(Encoding.UTF8.GetBytes(files[i].Name));
            strs.WriteByte(0);
        }
        byte[] strBytes = strs.ToArray();
        int headerLen = 16 + files.Length * 64 + strBytes.Length;
        long totalData = 0;
        foreach (var f in files) totalData += f.Data.Length;

        byte[] buf = new byte[headerLen + totalData];
        "HFS0"u8.CopyTo(buf);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), (uint)files.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8), (uint)strBytes.Length);
        long cur = 0;
        for (int i = 0; i < files.Length; i++)
        {
            int e = 16 + i * 64;
            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(e), (ulong)cur);
            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(e + 8), (ulong)files[i].Data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(e + 16), nameOffs[i]);
            files[i].Data.CopyTo(buf, headerLen + (int)cur);
            cur += files[i].Data.Length;
        }
        strBytes.CopyTo(buf, 16 + files.Length * 64);
        return buf;
    }

    static byte[] BuildXci(params (string Name, byte[] Data)[] secureFiles)
    {
        byte[] secure = BuildHfs0(secureFiles);
        byte[] root = BuildHfs0(("secure", secure));
        byte[] xci = new byte[0x200 + root.Length];
        "HEAD"u8.CopyTo(xci.AsSpan(0x100));
        xci[0x10D] = 0xE0; // 8 GiB
        BinaryPrimitives.WriteUInt64LittleEndian(xci.AsSpan(0x130), 0x200);
        root.CopyTo(xci, 0x200);
        return xci;
    }

    static byte[] EncryptEcb(ReadOnlySpan<byte> plain, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptEcb(plain, PaddingMode.None);
    }

    static void EncryptXtsSectors(ReadOnlySpan<byte> src, Span<byte> dst, byte[] key32, ulong firstSector)
    {
        using var aes1 = Aes.Create(); aes1.Key = key32[..16];
        using var aes2 = Aes.Create(); aes2.Key = key32[16..32];
        Span<byte> tweak = stackalloc byte[16];
        Span<byte> buf = stackalloc byte[16];
        for (int s = 0; s < src.Length / 0x200; s++)
        {
            tweak.Clear();
            BinaryPrimitives.WriteUInt64BigEndian(tweak[8..], firstSector + (ulong)s);
            aes2.EncryptEcb(tweak, tweak, PaddingMode.None);
            int sOff = s * 0x200;
            for (int b = 0; b < 0x200; b += 16)
            {
                for (int k = 0; k < 16; k++) buf[k] = (byte)(src[sOff + b + k] ^ tweak[k]);
                aes1.EncryptEcb(buf, buf, PaddingMode.None);
                for (int k = 0; k < 16; k++) dst[sOff + b + k] = (byte)(buf[k] ^ tweak[k]);
                SwitchContent.Gf128MulX(tweak);
            }
        }
    }

    static void XorAesCtr(ReadOnlySpan<byte> src, Span<byte> dst, byte[] key, byte[] sectionCtr, long ncaStart)
    {
        using var aes = Aes.Create(); aes.Key = key;
        Span<byte> counter = stackalloc byte[16];
        for (int j = 0; j < 8; j++) counter[j] = sectionCtr[7 - j];
        Span<byte> pad = stackalloc byte[16];
        for (int i = 0; i < src.Length; i += 16)
        {
            BinaryPrimitives.WriteUInt64BigEndian(counter[8..], (ulong)((ncaStart + i) >> 4));
            aes.EncryptEcb(counter, pad, PaddingMode.None);
            int take = Math.Min(16, src.Length - i);
            for (int k = 0; k < take; k++) dst[i + k] = (byte)(src[i + k] ^ pad[k]);
        }
    }
}
#endif
