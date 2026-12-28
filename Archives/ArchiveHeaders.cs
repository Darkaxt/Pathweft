using System.Buffers.Binary;
using System.IO;
using System.IO.Hashing;
using System.Text;
using System.Text.RegularExpressions;

namespace FileExplorer;

// ARCS-01: the lists of zip (its central directory) and RAR 4 and 5 (the header in front of every file), read by
// Pathweft itself, since 7-Zip's library keeps back whether a checksum is there and in which clock a time was written.
// Formats: PKWARE's APPNOTE.TXT, RARLAB's "RAR 5.0 archive format" and technote.txt; names of old archives as 7-Zip
// (https://www.7-zip.org) decodes them, RAR 4's packed Unicode names after RARLAB's unrar.

static class ZipDirectory
{
    const uint Entry = 0x02014B50, End = 0x06054B50, End64 = 0x06064B50, Locator64 = 0x07064B50;

    /// Null when the whole list was read, otherwise what is wrong with the rest.
    internal static string List(ArchiveSource source, ArchiveSink sink)
    {
        var (start, end, total) = Find(source);
        if (total == 0 && start == end) return null;
        var window = new HeaderWindow(source, 256 * 1024); // the longest entry fits
        long at = start; ulong read = 0;
        while (at + 46 <= end)
        {
            var fixedPart = window.At(at, 46);
            if (BinaryPrimitives.ReadUInt32LittleEndian(fixedPart) != Entry) break;
            int name = U16(fixedPart, 28), extra = U16(fixedPart, 30), comment = U16(fixedPart, 32);
            Add(window.At(at, 46 + name + extra), name, sink);
            at += 46 + name + extra + comment; read++;
        }
        // the count wraps at 65,536 in archives without the zip64 record
        return read == total || total <= 0xFFFF && (read & 0xFFFF) == total && at >= end ? null : "The archive's list is damaged or incomplete.";
    }

    static (long Start, long End, ulong Total) Find(ArchiveSource source)
    {
        long length = source.Length;
        var tail = new byte[(int)Math.Min(length, 22 + 0xFFFF)];
        long tailStart = length - tail.Length;
        if (source.ReadAt(tailStart, tail) < tail.Length) throw new ArchiveDamagedException("The archive is cut short.");
        int found = -1;
        for (int i = tail.Length - 22; i >= 0; i--)
        {
            if (tail[i] != 'P' || U32(tail, i) != End) continue;
            int after = i + 22 + U16(tail, i + 20);
            if (after == tail.Length) { found = i; break; }
            if (after < tail.Length && found < 0) found = i; // data behind the archive
        }
        if (found < 0) throw source.EndMissing("The archive's list is missing: it is cut short, or not a zip.");
        long endAt = tailStart + found, recordAt = endAt;
        int disk = U16(tail, found + 4), startDisk = U16(tail, found + 6);
        ulong total = U16(tail, found + 10), size = U32(tail, found + 12), offset = U32(tail, found + 16);
        if ((total == 0xFFFF || size == 0xFFFFFFFF || offset == 0xFFFFFFFF || disk == 0xFFFF) && endAt >= 20)
        {
            var locator = new byte[20];
            if (source.ReadAt(endAt - 20, locator) == 20 && U32(locator, 0) == Locator64)
            {
                var record = new byte[56];
                // where it says, or right in front of the locator when data stands before the archive
                foreach (long at in new[] { (long)Math.Min(U64(locator, 8), long.MaxValue), endAt - 76 })
                    if (at >= 0 && at <= length - 56 && source.ReadAt(at, record) == 56 && U32(record, 0) == End64)
                    {
                        (disk, startDisk) = ((int)U32(record, 16), (int)U32(record, 20));
                        (total, size, offset, recordAt) = (U64(record, 32), U64(record, 40), U64(record, 48), at);
                        break;
                    }
            }
        }
        if (total == 0 && size == 0) return (recordAt, recordAt, 0);
        if (size > (ulong)recordAt && startDisk == disk) throw new ArchiveDamagedException("The archive's list is damaged.");
        // The list stands right in front of its end record, wherever the archive itself begins; some writers leave a gap.
        foreach (long at in new[] { size <= (ulong)recordAt ? recordAt - (long)size : -1, offset <= (ulong)recordAt ? (long)offset : -1 })
        {
            var mark = new byte[4];
            if (at >= 0 && source.ReadAt(at, mark) == 4 && U32(mark, 0) == Entry) return (at, Math.Min(recordAt, at + (long)Math.Min(size, (ulong)recordAt)), total);
        }
        throw new ArchiveDamagedException(startDisk != disk || disk > 0 ? "The archive's list lies in another volume." : "The archive's list is damaged.");
    }

    static void Add(ReadOnlySpan<byte> entry, int nameLength, ArchiveSink sink)
    {
        int host = entry[5], flags = U16(entry, 8), method = U16(entry, 10);
        uint crc = U32(entry, 16), attributes = U32(entry, 38);
        long packed = U32(entry, 20), size = U32(entry, 24);
        if ((flags & 0x2000) != 0) throw new ArchiveNamesEncryptedException(); // the list was masked by strong encryption
        var raw = entry.Slice(46, nameLength);
        var extra = entry[(46 + nameLength)..];
        long? modified = ArchiveSink.DosTime((uint)(U16(entry, 14) << 16 | U16(entry, 12)));
        bool local = true, precise = false;
        string name = null;
        while (extra.Length >= 4)
        {
            int id = U16(extra, 0), length = U16(extra, 2);
            if (length > extra.Length - 4) break;
            var data = extra.Slice(4, length);
            extra = extra[(4 + length)..];
            switch (id)
            {
                case 0x0001: // sizes over 4 GB, those that did not fit, in this order
                    int at = 0;
                    if (size == 0xFFFFFFFF && data.Length >= at + 8) { size = (long)Math.Min(U64(data, at), long.MaxValue); at += 8; }
                    if (packed == 0xFFFFFFFF && data.Length >= at + 8) packed = (long)Math.Min(U64(data, at), long.MaxValue);
                    break;
                case 0x5455 when !precise && data.Length >= 5 && (data[0] & 1) != 0: // Unix time
                    if (ArchiveSink.UnixTime(BinaryPrimitives.ReadInt32LittleEndian(data[1..])) is { } unix) (modified, local) = (unix, false);
                    break;
                case 0x000A when data.Length >= 32 && U16(data, 4) == 1 && U16(data, 6) >= 24: // NTFS times
                    if (U64(data, 8) is > 0 and < long.MaxValue and var ntfs) (modified, local, precise) = ((long)ntfs, false, true);
                    break;
                case 0x7075 when data.Length > 5 && data[0] == 1 && U32(data, 1) == Crc32.HashToUInt32(raw): // the name in Unicode
                    name = Encoding.UTF8.GetString(data[5..]);
                    break;
            }
        }
        name ??= Name(raw, (flags & 0x800) != 0, host);
        bool unix_ = host == 3;
        uint mode = attributes >> 16 & 0xF000;
        bool folder = name.EndsWith('/') || host is 0 or 10 or 11 or 14 && (name.EndsWith('\\') || (attributes & 0x10) != 0) || unix_ && mode == 0x4000;
        // AES archives leave the checksum out, and so do some writers: then it reads as 0 for a file that is not empty
        uint? checksum = crc == 0 && (size > 0 || method == 99) ? null : crc;
        sink.Add(name, folder, size, packed, checksum, null, modified, local, (flags & 1) != 0, unix_ && mode == 0xA000);
    }

    static string Name(ReadOnlySpan<byte> raw, bool utf8, int host)
    {
        if (utf8) return Encoding.UTF8.GetString(raw);
        if (host == 3) // written on Unix, often UTF-8 without saying so
            try { return strict.GetString(raw); }
            catch (DecoderFallbackException) { }
        return ArchiveSink.Oem.GetString(raw);
    }
    static readonly UTF8Encoding strict = new(false, true);

    internal static ushort U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
    internal static uint U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
    internal static ulong U64(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt64LittleEndian(data[at..]);
}

static partial class RarHeaders
{
    const int MaxVolumes = 10_000, MaxHeader = 2 << 20;
    // A file that runs on into the next volume: its first header names it, its last one has its checksum.
    sealed class Open
    {
        internal string Name; internal bool Folder, Encrypted, Link, Local; internal long Size, Packed; internal long? Modified; internal uint? Crc; internal byte[] Blake;
    }

    internal static string List(ArchiveSource first, string path, ArchiveSink sink, CancellationToken token)
    {
        Open open = null;
        string volume = path;
        var source = first;
        try
        {
            for (int number = 0; number < MaxVolumes; number++)
            {
                var head = new byte[8];
                int read = source.ReadAt(0, head);
                bool five = read == 8 && head[6] == 1 && head[7] == 0;
                if (read < 7 || head[0] != 'R' || head[1] != 'a' || head[2] != 'r' || head[3] != '!' || !five && head[6] != 0)
                    throw new ArchiveDamagedException(number == 0 ? "This RAR format is not known." : "A later volume is damaged.");
                bool more, numbered;
                try { (more, numbered) = five ? Five(source, sink, ref open) : Four(source, sink, ref open); }
                catch (ArchiveDamagedException) { Close(sink, ref open, whole: false); throw; }
                if (!more) { bool cut = open != null; Close(sink, ref open, whole: !cut); return cut ? "The last file is cut short." : null; }
                volume = Next(volume, five || numbered);
                if (source != first) source.Dispose();
                source = null;
                if (volume == null || !File.Exists(volume)) { Close(sink, ref open, whole: false); throw new ArchiveVolumeMissingException(); }
                source = ArchiveSource.Open(volume, token);
            }
            return "The archive has too many volumes.";
        }
        finally { if (source != first) source?.Dispose(); }
    }

    /// What of this one volume does not lie in it whole, by its headers alone; null: no RAR, or one that is no volume.
    internal static HashSet<string> SplitIn(Stream volume, CancellationToken token)
    {
        var source = ArchiveSource.Over(volume, token);
        var head = new byte[64];
        int read = source.ReadAt(0, head);
        if (read < 20 || !head.AsSpan(0, 6).SequenceEqual("Rar!\u001a\u0007"u8)) return null;
        bool five = head[6] == 1, more;
        if (five)
        {
            int at = 12; // after the signature and the first header's checksum
            _ = Vint(head, ref at);
            ulong type = Vint(head, ref at), flags = Vint(head, ref at);
            if ((flags & 1) != 0) _ = Vint(head, ref at);
            if ((flags & 2) != 0) _ = Vint(head, ref at);
            more = type == 1 && (Vint(head, ref at) & 1) != 0;
        }
        else more = head[9] == 0x73 && (ZipDirectory.U16(head, 10) & 1) != 0;
        if (!more) return null;
        var sink = new ArchiveSink(ArchiveLimits.Default) { Split = [] };
        Open open = null;
        _ = five ? Five(source, sink, ref open) : Four(source, sink, ref open);
        return [.. sink.Split.Select(Archive.Clean)];
    }

    static void Close(ArchiveSink sink, ref Open open, bool whole)
    {
        if (open is not { } f) return;
        open = null;
        sink.Add(f.Name, f.Folder, f.Size, f.Packed, whole && !(f.Crc == 0 && f.Size > 0) ? f.Crc : null, whole ? f.Blake : null, f.Modified, f.Local, f.Encrypted, f.Link);
    }

    // One header for each part of a file: the first starts it, the last ends it.
    static void Part(ArchiveSink sink, ref Open open, Open part, bool before, bool after)
    {
        if (before || after) sink.Split?.Add(part.Name);
        if (before && open != null) { open.Packed += part.Packed; open.Crc = part.Crc; open.Blake = part.Blake; }
        else { Close(sink, ref open, whole: false); open = part; if (before) return; } // its first volume was never seen
        if (!after) Close(sink, ref open, whole: true);
    }

    /// x.part1.rar → x.part2.rar with as many digits; before RAR 3, x.rar → x.r00 … x.r99 → x.s00.
    internal static string Next(string volume, bool numbered)
    {
        if (numbered && Numbered().Match(volume) is { Success: true } match)
        {
            string digits = match.Groups[2].Value;
            return long.TryParse(digits, out long number) ? match.Groups[1].Value + (number + 1).ToString().PadLeft(digits.Length, '0') + match.Groups[3].Value : null;
        }
        string extension = Path.GetExtension(volume);
        if (extension.Length != 4) return null;
        string stem = volume[..^3];
        if (extension.Equals(".rar", StringComparison.OrdinalIgnoreCase)) return stem + extension[1] + "00";
        if (!char.IsAsciiDigit(extension[2]) || !char.IsAsciiDigit(extension[3])) return null;
        int part = (extension[2] - '0') * 10 + extension[3] - '0' + 1;
        return part < 100 ? stem + extension[1] + part.ToString("00") : extension[1] is 'z' or 'Z' ? null : stem + (char)(extension[1] + 1) + "00";
    }
    [GeneratedRegex(@"^(.*\D)(\d+)(\.[^.\\]+)$", RegexOptions.Singleline)] private static partial Regex Numbered();

    static ulong Vint(ReadOnlySpan<byte> bytes, ref int at)
    {
        ulong value = 0;
        for (int shift = 0; shift < 70; shift += 7)
        {
            if (at >= bytes.Length) throw new ArchiveDamagedException("A header of the archive is damaged.");
            byte b = bytes[at++];
            if (shift < 64) value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
        }
        throw new ArchiveDamagedException("A header of the archive is damaged.");
    }
    static long Size(ulong value) => value > long.MaxValue ? long.MaxValue : (long)value;
    static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> bytes, ref int at, int count)
    {
        if (count < 0 || count > bytes.Length - at) throw new ArchiveDamagedException("A header of the archive is damaged.");
        var part = bytes.Slice(at, count); at += count;
        return part;
    }

    // RAR 5: CRC32, size, type, flags, then the block's own fields and its extra records; the data follows.
    static (bool More, bool Numbered) Five(ArchiveSource source, ArchiveSink sink, ref Open open)
    {
        var window = new HeaderWindow(source, 4096);
        long at = 8;
        while (true)
        {
            var lead = window.At(at, (int)Math.Min(source.Length - at, 7)); // the CRC and at most three bytes of size
            if (lead.Length < 7) throw new ArchiveDamagedException("The archive ends before its last header.");
            uint crc = ZipDirectory.U32(lead, 0);
            int p = 4;
            ulong length = Vint(lead, ref p);
            if (length is 0 or > MaxHeader) throw new ArchiveDamagedException("A header of the archive is damaged.");
            int sizeBytes = p - 4;
            var block = window.At(at + 4, sizeBytes + (int)length);
            if (Crc32.HashToUInt32(block) != crc) throw new ArchiveDamagedException("A header of the archive is damaged.");
            var body = block[sizeBytes..];
            p = 0;
            ulong type = Vint(body, ref p), flags = Vint(body, ref p);
            ulong extra = (flags & 1) != 0 ? Vint(body, ref p) : 0, data = (flags & 2) != 0 ? Vint(body, ref p) : 0;
            if (type == 4) throw new ArchiveNamesEncryptedException();
            if (type == 5) return ((Vint(body, ref p) & 1) != 0, true);
            if (extra > (ulong)(body.Length - p)) throw new ArchiveDamagedException("A header of the archive is damaged.");
            if (type == 2) Part(sink, ref open, File5(body[p..], (int)extra, Size(data)), (flags & 8) != 0, (flags & 16) != 0);
            long next = at + 4 + sizeBytes + (long)length;
            if (data > (ulong)(source.Length - next)) throw new ArchiveDamagedException("The archive is cut short.");
            at = next + (long)data;
        }
    }

    static Open File5(ReadOnlySpan<byte> body, int extraSize, long packed)
    {
        var fields = body[..^extraSize]; var extra = body[^extraSize..];
        int at = 0;
        ulong flags = Vint(fields, ref at);
        var file = new Open { Packed = packed, Folder = (flags & 1) != 0 };
        long size = Size(Vint(fields, ref at));
        file.Size = (flags & 8) != 0 ? 0 : size;
        ulong attributes = Vint(fields, ref at);
        if ((flags & 2) != 0) file.Modified = ArchiveSink.UnixTime(ZipDirectory.U32(Take(fields, ref at, 4), 0));
        if ((flags & 4) != 0) file.Crc = ZipDirectory.U32(Take(fields, ref at, 4), 0);
        _ = Vint(fields, ref at); // how it is packed
        ulong host = Vint(fields, ref at), nameLength = Vint(fields, ref at);
        file.Name = Encoding.UTF8.GetString(Take(fields, ref at, (int)Math.Min(nameLength, int.MaxValue)));
        file.Link = host == 1 && (attributes & 0xF000) == 0xA000 || host == 0 && (attributes & (ulong)FileAttributes.ReparsePoint) != 0;
        bool tweaked = false;
        for (at = 0; at < extra.Length;)
        {
            int length = (int)Math.Min(Vint(extra, ref at), int.MaxValue);
            var record = Take(extra, ref at, length);
            int p = 0;
            switch (Vint(record, ref p))
            {
                case 1: // encrypted; with a password-dependent checksum the stored one is of no use
                    _ = Vint(record, ref p); file.Encrypted = true;
                    if ((Vint(record, ref p) & 2) != 0) { file.Crc = null; file.Blake = null; tweaked = true; }
                    break;
                case 2 when !tweaked && Vint(record, ref p) == 0:
                    file.Blake = Take(record, ref p, 32).ToArray();
                    break;
                case 3:
                    ulong times = Vint(record, ref p);
                    if ((times & 2) == 0) break;
                    if ((times & 1) == 0) { if (ZipDirectory.U64(Take(record, ref p, 8), 0) is > 0 and < long.MaxValue and var windows) file.Modified = (long)windows; break; }
                    long seconds = ZipDirectory.U32(Take(record, ref p, 4), 0), nanoseconds = 0;
                    if ((times & 16) != 0)
                    {
                        _ = Take(record, ref p, ((times & 4) != 0 ? 4 : 0) + ((times & 8) != 0 ? 4 : 0));
                        nanoseconds = ZipDirectory.U32(Take(record, ref p, 4), 0) & 0x3FFFFFFF;
                    }
                    file.Modified = ArchiveSink.UnixTime(seconds, nanoseconds / 100);
                    break;
                case 5: // a link, except a copy of another file in the archive
                    file.Link |= Vint(record, ref p) is >= 1 and <= 4;
                    break;
            }
        }
        return file;
    }

    // RAR 1.5 to 4: CRC16, type, flags, size, and for a file its fixed fields, name and extended time.
    static (bool More, bool Numbered) Four(ArchiveSource source, ArchiveSink sink, ref Open open)
    {
        var window = new HeaderWindow(source, 4096);
        long at = 7; bool numbered = false, volume = false;
        while (true)
        {
            if (at == source.Length && !volume) return (false, numbered); // old archives have no end block
            var lead = window.At(at, 7);
            int type = lead[2], flags = ZipDirectory.U16(lead, 3), size = ZipDirectory.U16(lead, 5);
            if (size < 7 || type is < 0x72 or > 0x7B) throw new ArchiveDamagedException("A header of the archive is damaged.");
            var block = window.At(at, size);
            long data = 0;
            if (type == 0x73)
            {
                if ((flags & 0x80) != 0) throw new ArchiveNamesEncryptedException();
                (volume, numbered) = ((flags & 1) != 0, (flags & 0x10) != 0);
            }
            else if (type == 0x7B) return ((flags & 1) != 0, numbered);
            else if (type is 0x74 or 0x7A)
            {
                if (size < 32 || (flags & 0x100) != 0 && size < 40) throw new ArchiveDamagedException("A header of the archive is damaged.");
                data = ZipDirectory.U32(block, 7) | ((flags & 0x100) != 0 ? (long)ZipDirectory.U32(block, 32) << 32 : 0);
                if (type == 0x74)
                {
                    if ((flags & 8) == 0 && (ushort)Crc32.HashToUInt32(block[2..]) != ZipDirectory.U16(block, 0)) throw new ArchiveDamagedException("A header of the archive is damaged.");
                    Part(sink, ref open, File4(block, flags, data), (flags & 1) != 0, (flags & 2) != 0);
                }
            }
            else if ((flags & 0x8000) != 0 && size >= 11) data = ZipDirectory.U32(block, 7);
            long next = at + size;
            if (data < 0 || data > source.Length - next) throw new ArchiveDamagedException("The archive is cut short.");
            at = next + data;
        }
    }

    static Open File4(ReadOnlySpan<byte> block, int flags, long packed)
    {
        uint low = ZipDirectory.U32(block, 11), crc = ZipDirectory.U32(block, 16), time = ZipDirectory.U32(block, 20), attributes = ZipDirectory.U32(block, 28);
        int host = block[15], nameLength = ZipDirectory.U16(block, 26), at = 32;
        long size = low;
        if ((flags & 0x100) != 0) { size |= (long)ZipDirectory.U32(block, 36) << 32; at = 40; }
        if (size < 0 || low == 0xFFFFFFFF && (flags & 0x100) == 0) size = 0; // not known when it was packed
        string name = Name4(Take(block, ref at, nameLength), (flags & 0x200) != 0);
        if ((flags & 0x400) != 0) at += 8;
        int addSeconds = 0; long ticks = 0;
        if ((flags & 0x1000) != 0 && at + 2 <= block.Length)
        {
            int mode = ZipDirectory.U16(block, at) >> 12, count = mode & 3; at += 2;
            if ((mode & 8) != 0 && at + count <= block.Length)
            {
                addSeconds = (mode & 4) != 0 ? 1 : 0;
                for (int i = 0; i < count; i++) ticks |= (long)block[at + i] << (i + 3 - count) * 8;
            }
        }
        bool folder = (flags & 0xE0) == 0xE0 || host is 0 or 2 && (attributes & 0x10) != 0;
        return new Open
        {
            Name = name, Folder = folder, Size = size, Packed = packed, Crc = crc, Modified = ArchiveSink.DosTime(time, addSeconds, ticks), Local = true, Encrypted = (flags & 4) != 0,
            Link = host == 3 ? (attributes & 0xF000) == 0xA000 : host == 2 && (attributes & (uint)FileAttributes.ReparsePoint) != 0,
        };
    }

    // The name in the packer's code page, then, after a 0, how to make the Unicode one from it.
    internal static string Name4(ReadOnlySpan<byte> raw, bool unicode)
    {
        int zero = unicode ? raw.IndexOf((byte)0) : -1;
        if (unicode && zero < 0) return Encoding.UTF8.GetString(raw);
        var plain = zero < 0 ? raw : raw[..zero];
        if (zero < 0 || zero + 1 >= raw.Length) return ArchiveSink.Oem.GetString(plain);
        var packed = raw[(zero + 1)..];
        var name = new StringBuilder();
        int at = 0, bits = 0; byte flags = 0, high = packed[at++];
        while (at < packed.Length && name.Length <= 0xFFFF)
        {
            if (bits == 0) { flags = packed[at++]; bits = 8; if (at >= packed.Length) break; }
            switch (flags >> 6)
            {
                case 0: name.Append((char)packed[at++]); break;
                case 1: name.Append((char)(packed[at++] | high << 8)); break;
                case 2: if (at + 1 >= packed.Length) return name.ToString(); name.Append((char)(packed[at] | packed[at + 1] << 8)); at += 2; break;
                default:
                    int run = packed[at++];
                    bool corrected = (run & 0x80) != 0;
                    if (corrected && at >= packed.Length) return name.ToString();
                    byte correction = corrected ? packed[at++] : (byte)0;
                    for (run = (run & 0x7F) + 2; run > 0 && name.Length < plain.Length; run--)
                        name.Append(corrected ? (char)((byte)(plain[name.Length] + correction) | high << 8) : (char)plain[name.Length]);
                    break;
            }
            flags <<= 2; bits -= 2;
        }
        return name.ToString();
    }
}
