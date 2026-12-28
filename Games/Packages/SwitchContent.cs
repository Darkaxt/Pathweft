// GAME-09b to GAME-09f (docs/GAMES-PICTURES.md): Switch NCA, RomFS, NACP, CNMT and Ticket readers.
// Written from switchbrew.org NCA, NACP and Ticket specifications; references nspindexer (9108bf5f) without its layout bugs.
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace FileExplorer.Games;

internal sealed record SwitchFsEntry(string Name, long Offset, long Size);

internal sealed record SwitchTicket(byte[] RightsId, byte[] EncryptedTitleKey, bool Common);

internal sealed record SwitchMeta(string TitleId, uint Version, string Type, string BelongsTo);

internal sealed record SwitchControl(string Title, string Publisher, string Version, string Languages, GamePicture Icon);

internal sealed class SwitchNcaHeader
{
    internal byte ContentType { get; init; }
    internal byte KeyAreaIndex { get; init; }
    internal int KeyGenerationRaw { get; init; }
    internal int KeyGenerationIndex { get; init; }
    internal string SdkVersion { get; init; }
    internal ulong ProgramId { get; init; }
    internal byte[] RightsId { get; init; }
    internal byte[] EncryptedKeyArea { get; init; }
    internal byte[] Raw { get; init; }

    internal bool HasRightsId
    {
        get
        {
            foreach (byte b in RightsId) if (b != 0) return true;
            return false;
        }
    }
}

internal static class SwitchContent
{
    const int HeaderSize = 0xC00;
    const int SectorSize = 0x200;
    const int MaxFileTableBytes = 1 << 20;
    const int MaxIconBytes = 1 << 20;
    const int MaxNacpUnpacked = 64 * 1024;
    const int MaxCnmtBytes = 64 * 1024;

    static readonly (string Display, string IconName)[] Languages =
    [
        ("American English", "AmericanEnglish"),
        ("British English", "BritishEnglish"),
        ("Japanese", "Japanese"),
        ("French", "French"),
        ("German", "German"),
        ("Latin American Spanish", "LatinAmericanSpanish"),
        ("Spanish", "Spanish"),
        ("Italian", "Italian"),
        ("Dutch", "Dutch"),
        ("Canadian French", "CanadianFrench"),
        ("Portuguese", "Portuguese"),
        ("Russian", "Russian"),
        ("Korean", "Korean"),
        ("Traditional Chinese", "TraditionalChinese"),
        ("Simplified Chinese", "SimplifiedChinese"),
        ("Brazilian Portuguese", "BrazilianPortuguese"),
        ("Polish", "Polish"),
        ("Thai", "Thai"),
    ];

    internal static List<SwitchFsEntry> ReadFsEntries(GameBytes file, long offset, ReadOnlySpan<byte> magic, int entrySize)
    {
        if (offset < 0 || offset > file.Length - 16) return null;
        byte[] hdr = file.Take(offset, 16);
        if (hdr is null || !hdr.AsSpan(0, 4).SequenceEqual(magic)) return null;
        uint count = GameText.U32(hdr, 4);
        uint strSize = GameText.U32(hdr, 8);
        if (count > 4096 || strSize > (2 << 20)) return null;

        long tableBytes = count * (long)entrySize;
        long dataBase = offset + 16 + tableBytes + strSize;
        if (dataBase < offset || dataBase > file.Length) return null;

        byte[] tbl = file.Take(offset + 16, (int)tableBytes);
        byte[] strs = file.Take(offset + 16 + tableBytes, (int)strSize);
        if (tbl is null || strs is null) return null;

        var entries = new List<SwitchFsEntry>((int)count);
        for (int i = 0; i < count; i++)
        {
            int e = i * entrySize;
            ulong relOff = GameText.U64(tbl, e);
            ulong size = GameText.U64(tbl, e + 8);
            uint nameOff = GameText.U32(tbl, e + 16);
            string name = ReadNullString(strs, (int)nameOff);
            if (name is null) continue;
            if (relOff > (ulong)long.MaxValue || size > (ulong)long.MaxValue) continue;
            long absOff = dataBase + (long)relOff;
            if (absOff < dataBase || absOff > file.Length) continue;
            long clampedSize = Math.Min((long)size, file.Length - absOff);
            entries.Add(new SwitchFsEntry(name, absOff, clampedSize));
        }
        return entries;
    }

    internal static SwitchTicket ReadTicket(GameBytes file, SwitchFsEntry entry)
    {
        if (entry.Size < 0x1B0 || entry.Size > 0x10000) return null;
        byte[] data = file.Take(entry.Offset, (int)entry.Size);
        if (data is null) return null;

        int sigTotal = GameText.U32(data, 0) switch
        {
            0x010000 or 0x010003 => 0x240,
            0x010001 or 0x010004 => 0x140,
            0x010002 or 0x010005 => 0x80,
            0x010006 => 0x40,
            _ => -1
        };
        if (sigTotal < 0 || sigTotal + 0x170 > data.Length) return null;

        byte keyType = data[sigTotal + 0x141];
        byte[] encKey = data.AsSpan(sigTotal + 0x40, 16).ToArray();
        byte[] rightsId = data.AsSpan(sigTotal + 0x160, 16).ToArray();
        return new SwitchTicket(rightsId, encKey, keyType == 0);
    }

    internal static SwitchNcaHeader ReadNcaHeader(GameBytes nca, SwitchKeys keys, out bool wrongHeaderKey)
    {
        wrongHeaderKey = false;
        if (nca.Length < HeaderSize || keys?.HeaderKey is null) return null;
        byte[] enc = nca.Take(0, HeaderSize);
        if (enc is null) return null;

        byte[] dec = new byte[HeaderSize];
        DecryptXtsSectors(enc.AsSpan(0, 0x400), dec.AsSpan(0, 0x400), keys.HeaderKey, 0);

        bool nca3 = dec.AsSpan(0x200, 4).SequenceEqual("NCA3"u8);
        bool nca2 = !nca3 && dec.AsSpan(0x200, 4).SequenceEqual("NCA2"u8);
        if (!nca3 && !nca2)
        {
            wrongHeaderKey = true;
            return null;
        }

        if (nca3)
        {
            DecryptXtsSectors(enc.AsSpan(0x400, 0x800), dec.AsSpan(0x400, 0x800), keys.HeaderKey, 2);
        }
        else
        {
            for (int s = 0; s < 4; s++)
                DecryptXtsSectors(enc.AsSpan(0x400 + s * SectorSize, SectorSize), dec.AsSpan(0x400 + s * SectorSize, SectorSize), keys.HeaderKey, 0);
        }

        int rawGen = Math.Max(dec[0x206], dec[0x220]);
        int keyGenIdx = rawGen > 0 ? rawGen - 1 : 0;
        string sdk = $"{dec[0x21F]}.{dec[0x21E]}.{dec[0x21D]}";
        return new SwitchNcaHeader
        {
            ContentType = dec[0x205],
            KeyAreaIndex = dec[0x207],
            KeyGenerationRaw = rawGen,
            KeyGenerationIndex = keyGenIdx,
            SdkVersion = sdk,
            ProgramId = GameText.U64(dec, 0x210),
            RightsId = dec.AsSpan(0x230, 16).ToArray(),
            EncryptedKeyArea = dec.AsSpan(0x300, 0x40).ToArray(),
            Raw = dec
        };
    }

    internal static byte[] ResolveSectionKey(SwitchNcaHeader header, SwitchKeys keys, IReadOnlyList<SwitchTicket> tickets, out string missingKey)
    {
        missingKey = null;
        if (header.HasRightsId)
        {
            SwitchTicket tik = null;
            if (tickets is not null)
            {
                foreach (var t in tickets)
                    if (t.Common && t.RightsId.AsSpan().SequenceEqual(header.RightsId)) { tik = t; break; }
            }
            // none, or one made for a single console, whose key only that console can open
            if (tik is null) { missingKey = "a shared ticket with the title key"; return null; }
            byte[] tkek = keys.TitleKek(header.KeyGenerationIndex);
            if (tkek is null) { missingKey = $"titlekek_{header.KeyGenerationIndex:x2}"; return null; }
            return DecryptEcb(tik.EncryptedTitleKey, tkek);
        }

        if (header.KeyAreaIndex != 0)
        {
            missingKey = $"key_area_key_{(header.KeyAreaIndex == 1 ? "ocean" : "system")}_{header.KeyGenerationIndex:x2}";
            return null;
        }
        byte[] kak = keys.KeyAreaKeyApplication(header.KeyGenerationIndex);
        if (kak is null)
        {
            missingKey = $"key_area_key_application_{header.KeyGenerationIndex:x2}";
            return null;
        }
        return DecryptEcb(header.EncryptedKeyArea.AsSpan(0x20, 16), kak);
    }

    internal static SwitchMeta ReadMeta(GameBytes nca, SwitchNcaHeader header, byte[] sectionKey)
    {
        for (int i = 0; i < 4; i++)
        {
            if (!TryOpenSection(nca, header, i, sectionKey, out byte fsType, out byte hashType, out ReadOnlySpan<byte> superblock, out GameBytes section))
                continue;
            if (fsType != 1 || hashType != 2) continue;

            ulong pfs0Off = GameText.U64(superblock, 0x38);
            ulong pfs0Size = GameText.U64(superblock, 0x40);
            if (pfs0Off > (ulong)section.Length || pfs0Size < 16 || pfs0Size > (ulong)(section.Length - (long)pfs0Off)) continue;

            var entries = ReadFsEntries(section, (long)pfs0Off, "PFS0"u8, 0x18);
            if (entries is null) continue;
            foreach (var e in entries)
            {
                if (!e.Name.EndsWith(".cnmt", StringComparison.OrdinalIgnoreCase)) continue;
                if (e.Size < 0x28 || e.Size > MaxCnmtBytes) continue;
                byte[] cnmt = section.Take(e.Offset, (int)e.Size);
                if (cnmt is null) continue;

                ulong titleId = GameText.U64(cnmt, 0);
                uint version = GameText.U32(cnmt, 0x08);
                string type = cnmt[0x0C] switch
                {
                    0x80 => "Game",
                    0x81 => "Update",
                    0x82 => "DLC",
                    _ => null
                };
                ulong otherId = GameText.U64(cnmt, 0x20);
                string belongsTo = otherId != 0 && (cnmt[0x0C] is 0x81 or 0x82 || otherId != titleId) ? $"{otherId:X16}" : null;
                return new SwitchMeta($"{titleId:X16}", version, type, belongsTo);
            }
        }
        return null;
    }

    internal static SwitchControl ReadControl(GameBytes nca, SwitchNcaHeader header, byte[] sectionKey)
    {
        for (int i = 0; i < 4; i++)
        {
            if (!TryOpenSection(nca, header, i, sectionKey, out byte fsType, out byte hashType, out ReadOnlySpan<byte> superblock, out GameBytes section))
                continue;
            if (fsType != 0 || (hashType != 3 && hashType != 6)) continue;
            if (!superblock[..4].SequenceEqual("IVFC"u8)) continue;

            // Level 6 (the data level holding RomFS) is at offset 0x88 of the IVFC superblock.
            ulong romfsOff = GameText.U64(superblock, 0x88);
            ulong romfsSize = GameText.U64(superblock, 0x90);
            if (romfsOff > (ulong)section.Length || romfsSize < 0x50 || romfsSize > (ulong)(section.Length - (long)romfsOff)) continue;

            return ReadControlRomFs(section.Part((long)romfsOff, (long)romfsSize));
        }
        return null;
    }

    static SwitchControl ReadControlRomFs(GameBytes romfs)
    {
        byte[] hdr = romfs.Take(0, 0x50);
        if (hdr is null) return null;

        ulong fileMetaOff = GameText.U64(hdr, 0x38);
        ulong fileMetaSize = GameText.U64(hdr, 0x40);
        ulong dataOff = GameText.U64(hdr, 0x48);
        if (fileMetaSize == 0 || fileMetaSize > MaxFileTableBytes) return null;
        if (fileMetaOff > (ulong)romfs.Length || fileMetaSize > (ulong)(romfs.Length - (long)fileMetaOff)) return null;
        if (dataOff > (ulong)romfs.Length) return null;

        byte[] meta = romfs.Take((long)fileMetaOff, (int)fileMetaSize);
        if (meta is null) return null;

        var files = new List<(string Name, long Offset, long Size)>();
        int pos = 0;
        for (int guard = 0; guard < 4096 && pos + 0x20 <= meta.Length; guard++)
        {
            ulong fOff = GameText.U64(meta, pos + 8);
            ulong fSize = GameText.U64(meta, pos + 0x10);
            uint nameSize = GameText.U32(meta, pos + 0x1C);
            if (nameSize > 512 || pos + 0x20 + (int)nameSize > meta.Length) break;

            string name = Encoding.UTF8.GetString(meta, pos + 0x20, (int)nameSize);
            if (fOff <= (ulong)long.MaxValue && fSize <= (ulong)long.MaxValue)
            {
                long abs = (long)dataOff + (long)fOff;
                if (abs >= (long)dataOff && abs <= romfs.Length)
                    files.Add((name, abs, Math.Min((long)fSize, romfs.Length - abs)));
            }
            int step = (0x20 + (int)nameSize + 3) & ~3;
            if (step <= 0) break;
            pos += step;
        }

        string title = null, publisher = null, version = null, languages = null, chosenIconName = null;
        foreach (var f in files)
        {
            if (!f.Name.Equals("control.nacp", StringComparison.OrdinalIgnoreCase)) continue;
            if (f.Size < 0x3216 || f.Size > MaxNacpUnpacked) break;
            byte[] nacp = romfs.Take(f.Offset, (int)f.Size);
            if (nacp is not null) ParseNacp(nacp, out title, out publisher, out version, out languages, out chosenIconName);
            break;
        }

        GamePicture icon = GameBytes.Optional(() => ReadIcon(romfs, files, chosenIconName));
        if (title is null && publisher is null && version is null && icon is null) return null;
        return new SwitchControl(title, publisher, version, languages, icon);
    }

    static GamePicture ReadIcon(GameBytes romfs, List<(string Name, long Offset, long Size)> files, string preferredName)
    {
        (string Name, long Offset, long Size)? chosen = null, first = null;
        foreach (var f in files)
        {
            if (!f.Name.StartsWith("icon_", StringComparison.OrdinalIgnoreCase) || !f.Name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase))
                continue;
            first ??= f;
            if (preferredName is not null && f.Name.Equals(preferredName, StringComparison.OrdinalIgnoreCase))
            {
                chosen = f;
                break;
            }
        }
        var target = chosen ?? first;
        if (target is null || target.Value.Size <= 0 || target.Value.Size > MaxIconBytes) return null;
        byte[] bytes = romfs.Take(target.Value.Offset, (int)target.Value.Size);
        return bytes is null ? null : new GamePicture(0, 0, bytes);
    }

    static void ParseNacp(byte[] nacp, out string title, out string publisher, out string version, out string languages, out string iconName)
    {
        title = null; publisher = null; languages = null; iconName = null;
        version = GameText.Clean(nacp.AsSpan(0x3060, 0x10), Encoding.UTF8);

        byte format = nacp[0x3215];
        byte[] titleBuf;
        if (format == 0)
        {
            titleBuf = nacp[..(16 * 0x300)]; // what follows is no title: only the packed form has more languages
        }
        else if (format == 1)
        {
            int compSize = GameText.U16(nacp, 0);
            if (compSize == 0 || compSize > 0x2FFE) return;
            titleBuf = UnpackDeflateBounded(nacp, 2, compSize, MaxNacpUnpacked);
            if (titleBuf is null) return;
        }
        else
        {
            return;
        }

        int maxLangs = Math.Min(Languages.Length, titleBuf.Length / 0x300);
        if (maxLangs == 0) return;

        string TitleAt(int i) => GameText.Clean(titleBuf.AsSpan(i * 0x300, 0x200), Encoding.UTF8);
        string PubAt(int i) => GameText.Clean(titleBuf.AsSpan(i * 0x300 + 0x200, 0x100), Encoding.UTF8);

        int chosen = -1;
        for (int i = 0; i < maxLangs; i++)
        {
            if (TitleAt(i) is not null) { chosen = i; break; }
        }
        if (chosen >= 0)
        {
            title = TitleAt(chosen);
            publisher = PubAt(chosen);
            iconName = $"icon_{Languages[chosen].IconName}.dat";
        }

        string[] names = new string[maxLangs];
        for (int i = 0; i < maxLangs; i++) names[i] = Languages[i].Display;
        languages = GameText.TitleLanguages(names, TitleAt);
    }

    static byte[] UnpackDeflateBounded(byte[] data, int offset, int length, int maxBytes)
    {
        try
        {
            using var src = new MemoryStream(data, offset, length, false);
            using var ds = new DeflateStream(src, CompressionMode.Decompress);
            using var dst = new MemoryStream();
            byte[] buf = new byte[4096];
            int total = 0;
            while (true)
            {
                int n = ds.Read(buf, 0, buf.Length);
                if (n == 0) break;
                total += n;
                if (total > maxBytes) return null;
                dst.Write(buf, 0, n);
            }
            return dst.ToArray();
        }
        catch (InvalidDataException) { return null; }
    }

    static bool TryOpenSection(GameBytes nca, SwitchNcaHeader header, int index, byte[] sectionKey,
        out byte fsType, out byte hashType, out ReadOnlySpan<byte> superblock, out GameBytes section)
    {
        fsType = 0; hashType = 0; superblock = default; section = null;
        int entryOff = 0x240 + index * 0x10;
        long start = GameText.U32(header.Raw, entryOff) * (long)SectorSize;
        long end = GameText.U32(header.Raw, entryOff + 4) * (long)SectorSize;
        if (start < HeaderSize || end <= start || end > nca.Length) return false;

        int hdrOff = 0x400 + index * SectorSize;
        fsType = header.Raw[hdrOff + 2];
        hashType = header.Raw[hdrOff + 3];
        byte encType = header.Raw[hdrOff + 4];
        superblock = header.Raw.AsSpan(hdrOff + 8, 0xF8);

        if (encType == 1)
        {
            section = nca.Part(start, end - start);
            return true;
        }
        if (encType == 3 && sectionKey is not null)
        {
            byte[] ctrUpper = header.Raw.AsSpan(hdrOff + 0x140, 8).ToArray();
            section = new AesCtrBytes(nca, start, end - start, sectionKey, ctrUpper);
            return true;
        }
        return false;
    }

    internal static void DecryptXtsSectors(ReadOnlySpan<byte> src, Span<byte> dst, byte[] key32, ulong firstSector)
    {
        using var aes1 = Aes.Create();
        aes1.Key = key32[..16];
        using var aes2 = Aes.Create();
        aes2.Key = key32[16..32];

        Span<byte> tweak = stackalloc byte[16];
        Span<byte> buf = stackalloc byte[16];
        int sectors = src.Length / SectorSize;
        for (int s = 0; s < sectors; s++)
        {
            tweak.Clear();
            BinaryPrimitives.WriteUInt64BigEndian(tweak[8..], firstSector + (ulong)s);
            aes2.EncryptEcb(tweak, tweak, PaddingMode.None);

            int sOff = s * SectorSize;
            for (int b = 0; b < SectorSize; b += 16)
            {
                for (int k = 0; k < 16; k++) buf[k] = (byte)(src[sOff + b + k] ^ tweak[k]);
                aes1.DecryptEcb(buf, buf, PaddingMode.None);
                for (int k = 0; k < 16; k++) dst[sOff + b + k] = (byte)(buf[k] ^ tweak[k]);
                Gf128MulX(tweak);
            }
        }
    }

    internal static void Gf128MulX(Span<byte> tweak)
    {
        byte carry = 0;
        for (int k = 0; k < 16; k++)
        {
            byte next = (byte)(tweak[k] >> 7);
            tweak[k] = (byte)((tweak[k] << 1) | carry);
            carry = next;
        }
        if (carry != 0) tweak[0] ^= 0x87;
    }

    static byte[] DecryptEcb(ReadOnlySpan<byte> cipher, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptEcb(cipher, PaddingMode.None);
    }

    static string ReadNullString(byte[] buf, int off)
    {
        if (off < 0 || off >= buf.Length) return null;
        int end = Array.IndexOf(buf, (byte)0, off);
        if (end < 0) end = buf.Length;
        return end > off ? Encoding.UTF8.GetString(buf, off, end - off) : null;
    }

    /// Decrypts AES-CTR blocks on demand so only the bytes actually read are fetched from the underlying GameBytes.
    sealed class AesCtrBytes(GameBytes nca, long sectionStart, long sectionLength, byte[] key, byte[] sectionCtr) : GameBytes
    {
        internal override long Length => sectionLength;

        internal override int Read(long at, Span<byte> into)
        {
            if (at < 0 || at >= sectionLength || into.IsEmpty) return 0;
            int want = (int)Math.Min(into.Length, sectionLength - at);
            int got = nca.Read(sectionStart + at, into[..want]);
            if (got <= 0) return 0;

            using var aes = Aes.Create();
            aes.Key = key;
            Span<byte> counter = stackalloc byte[16];
            for (int j = 0; j < 8; j++) counter[j] = sectionCtr[7 - j];
            Span<byte> pad = stackalloc byte[16];

            long ncaPos = sectionStart + at;
            int done = 0;
            while (done < got)
            {
                ulong block = (ulong)((ncaPos + done) >> 4);
                int inBlock = (int)((ncaPos + done) & 0xF);
                BinaryPrimitives.WriteUInt64BigEndian(counter[8..], block);
                aes.EncryptEcb(counter, pad, PaddingMode.None);

                int take = Math.Min(16 - inBlock, got - done);
                for (int k = 0; k < take; k++) into[done + k] ^= pad[inBlock + k];
                done += take;
            }
            return got;
        }
    }
}
