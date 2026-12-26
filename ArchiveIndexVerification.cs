#if DEBUG
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using FileExplorer.Search;

namespace FileExplorer;

// ARCS-01..08 against archives made here and an in-process substitute for a protocol-3 index service on a private pipe:
// the lists read, the real worker process, the crash guard, Settings, searching and acting on what was found.
// The installed service is never asked to change anything.
public partial class MainWindow
{
    static readonly DateTime ArchiveTime = new(2024, 5, 6, 7, 8, 10);
    static byte[] ArchiveText(string text) => Encoding.UTF8.GetBytes(text);
    static string Crc(byte[] data) => Crc32.HashToUInt32(data).ToString("x8");

    static void MakeZip(string path, params (string Name, byte[] Data)[] entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, data) in entries)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            entry.LastWriteTime = new DateTimeOffset(DateTime.SpecifyKind(ArchiveTime, DateTimeKind.Unspecified), TimeSpan.Zero);
            if (name.EndsWith('/')) continue;
            using var stream = entry.Open(); stream.Write(data);
        }
    }

    // RAR 5 as RARLAB's format text lays it out, files stored unpacked.
    static byte[] Vint(ulong value) { var bytes = new List<byte>(); do { byte b = (byte)(value & 0x7F); value >>= 7; bytes.Add(value > 0 ? (byte)(b | 0x80) : b); } while (value > 0); return bytes.ToArray(); }
    static byte[] Bytes(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    static byte[] Rar5Block(ulong type, ulong flags, byte[] fields, byte[] extra, byte[] data)
    {
        if (extra.Length > 0) flags |= 1;
        if (data != null) flags |= 2;
        var body = Bytes(Vint(type), Vint(flags), extra.Length > 0 ? Vint((ulong)extra.Length) : [], data != null ? Vint((ulong)data.Length) : [], fields, extra);
        var sized = Bytes(Vint((ulong)body.Length), body);
        return Bytes(BitConverter.GetBytes(Crc32.HashToUInt32(sized)), sized, data ?? []);
    }
    static byte[] Rar5File(string name, byte[] data, bool folder = false, byte[] blake = null, byte[] part = null, ulong split = 0, bool encrypted = false)
    {
        var raw = Encoding.UTF8.GetBytes(name);
        bool crc = !folder && blake == null;
        var fields = Bytes(Vint((folder ? 1u : 0u) | 2u | (crc ? 4u : 0u)), Vint((ulong)(data?.Length ?? 0)), Vint(folder ? 0x10u : 0x20u),
            BitConverter.GetBytes((uint)new DateTimeOffset(DateTime.SpecifyKind(ArchiveTime, DateTimeKind.Utc)).ToUnixTimeSeconds()),
            crc ? BitConverter.GetBytes(Crc32.HashToUInt32(data)) : [], Vint(0), Vint(0), Vint((ulong)raw.Length), raw);
        byte[] Record(params byte[][] content) { var c = Bytes(content); return Bytes(Vint((ulong)c.Length), c); }
        var extra = Bytes(blake == null ? [] : Record(Vint(2), Vint(0), blake), encrypted ? Record(Vint(1), Vint(0), Vint(0), new byte[33]) : []);
        return Rar5Block(2, split, fields, extra, folder ? null : part ?? data);
    }
    static byte[] Rar5(bool more, int volume, params byte[][] blocks) => Bytes([0x52, 0x61, 0x72, 0x21, 0x1A, 7, 1, 0],
        Rar5Block(1, 0, volume < 0 ? Vint(0) : volume == 0 ? Vint(1) : Bytes(Vint(3), Vint((ulong)volume)), [], null), Bytes(blocks), Rar5Block(5, 0, Vint(more ? 1u : 0u), [], null));

    // RAR 4: CRC16, type, flags, size.
    static byte[] Rar4Block(byte type, ushort flags, byte[] fields, byte[] data = null)
    {
        var body = Bytes([type], BitConverter.GetBytes(flags), BitConverter.GetBytes((ushort)(7 + fields.Length)), fields);
        return Bytes(BitConverter.GetBytes((ushort)Crc32.HashToUInt32(body)), body, data ?? []);
    }
    static byte[] Rar4File(string name, byte[] data)
    {
        uint dos = (uint)((ArchiveTime.Year - 1980) << 25 | ArchiveTime.Month << 21 | ArchiveTime.Day << 16 | ArchiveTime.Hour << 11 | ArchiveTime.Minute << 5 | ArchiveTime.Second / 2);
        var raw = Encoding.ASCII.GetBytes(name);
        return Rar4Block(0x74, 0x8000, Bytes(BitConverter.GetBytes(data.Length), BitConverter.GetBytes(data.Length), [2], BitConverter.GetBytes(Crc32.HashToUInt32(data)),
            BitConverter.GetBytes(dos), [29, 0x30], BitConverter.GetBytes((ushort)raw.Length), BitConverter.GetBytes(0x20), raw), data);
    }
    static byte[] Rar4(params byte[][] files) => Bytes([0x52, 0x61, 0x72, 0x21, 0x1A, 7, 0], Rar4Block(0x73, 0, new byte[6]), Bytes(files), Rar4Block(0x7B, 0x4000, []));

    internal async Task VerifyArchiveIndex(string root, Action<bool, string> check)
    {
        Directory.CreateDirectory(root);
        await Task.Run(() => VerifyArchiveLists(root, check));
        VerifyArchiveGuard(check);
        await VerifyArchiveSearching(root, check);
        await VerifyArchiveRepairs(Path.Combine(root, "repairs"), check);
    }

    static ArchiveList Listed(string path, ArchiveLimits? limits = null) => ArchiveLister.Read(path, limits ?? ArchiveLimits.Default, CancellationToken.None);
    static string Shown(ArchiveList list) => list == null ? "gone" : list.Outcome + " " + string.Join(" | ", list.Entries.Take(8).Select(e => $"{e.Stored}>{e.Search} {e.Size} {e.Checksum} {(e.Modified is { } m ? DateTime.FromFileTimeUtc(m).ToString("s") : "-")}{(e.Local ? "L" : "")} [{string.Join(",", e.Flags)}]")) + " " + list.Error;

    static void VerifyArchiveLists(string root, Action<bool, string> check)
    {
        string At(string name) => Path.Combine(root, name);
        byte[] one = ArchiveText("the first file"), two = ArchiveText("a second one, longer than the first"), large = new byte[3_000_000];
        new Random(5).NextBytes(large);
        long local = DateTime.SpecifyKind(ArchiveTime, DateTimeKind.Utc).ToFileTimeUtc();

        // zip: names, checksums, wall-clock times, odd entries, and only the list is read
        MakeZip(At("plain.zip"), ("docs/", null), ("docs/été.txt", one), ("large.bin", large), ("../out.txt", two), ("C:/drive.txt", two), ("docs/été.txt", two), ("empty.txt", []));
        var list = Listed(At("plain.zip")); var e = list.Entries;
        check(list.Outcome == "complete" && e.Count == 7 && e[0] is { Stored: "docs/", Folder: true, Checksum: null } && e[1].Checksum == Crc(one) && e[1].Size == one.Length && e[1].Local && e[1].Modified == local && e[6].Checksum == "00000000",
            "ARCS-01: a zip's entries carry size, stored checksum and wall-clock time: " + Shown(list));
        check(e[3].Search == "out.txt" && e[3].Flags.SequenceEqual(["unsafe"]) && e[4].Search == @"C_\drive.txt" && e[4].Flags.SequenceEqual(["unsafe"]) && e[5].Flags.SequenceEqual(["duplicate"]) && e[1].Flags.Length == 0,
            "ARCS-01: a path that leads out of the archive and a repeated one are marked: " + Shown(list));
        check(list.BytesRead < 400_000 && new FileInfo(At("plain.zip")).Length > large.Length, $"ARCS-01: listing a zip of {new FileInfo(At("plain.zip")).Length:N0} bytes reads {list.BytesRead:N0}");

        // 7z through 7-Zip
        File.WriteAllBytes(At("one.txt"), one); File.WriteAllBytes(At("large.bin"), large);
        File.SetLastWriteTimeUtc(At("one.txt"), DateTime.SpecifyKind(ArchiveTime, DateTimeKind.Utc));
        Archive.Create(At("plain.7z"), new() { ["in/one.txt"] = At("one.txt"), ["large.bin"] = At("large.bin") });
        list = Listed(At("plain.7z")); var file = list.Entries.FirstOrDefault(x => x.Stored.EndsWith("one.txt"));
        check(list.Outcome == "complete" && file is { Local: false } && file.Checksum == Crc(one) && file.Modified == local && list.BytesRead < 400_000, "ARCS-01: a 7z is listed with checksums and real times, from its headers: " + Shown(list) + " read " + list.BytesRead);
        Archive.Create(At("hidden.7z"), new() { ["one.txt"] = At("one.txt") }, null, new ArchiveOptions { Password = "sample", EncryptNames = true });
        Archive.Create(At("locked.7z"), new() { ["one.txt"] = At("one.txt") }, null, new ArchiveOptions { Password = "sample" });
        check(Listed(At("hidden.7z")) is { Outcome: "names_encrypted", Entries.Count: 0 } && Listed(At("locked.7z")) is { Outcome: "complete" } locked && locked.Entries[0].Flags.Contains("encrypted"),
            "ARCS-02: a 7z with hidden names says so; one with only its contents encrypted is listed: " + Shown(Listed(At("hidden.7z"))) + " / " + Shown(Listed(At("locked.7z"))));
        var whole = File.ReadAllBytes(At("plain.7z"));
        File.WriteAllBytes(At("split.7z.001"), whole[..1_000_000]); File.WriteAllBytes(At("split.7z.002"), whole[1_000_000..2_000_000]); File.WriteAllBytes(At("split.7z.003"), whole[2_000_000..]);
        var split = Listed(At("split.7z.001"));
        File.Delete(At("split.7z.003")); var missing = Listed(At("split.7z.001"));
        check(split.Outcome == "complete" && split.Entries.Count == Listed(At("plain.7z")).Entries.Count && missing.Outcome == "partial", "ARCS-01/02: a split 7z is listed across its parts, and says when one is missing: " + Shown(split) + " / " + Shown(missing));

        VerifyRarLists(root, check, one, two, local);

        // damage, limits, an archive in use, one that is gone
        var zip = File.ReadAllBytes(At("plain.zip"));
        File.WriteAllBytes(At("cut.zip"), zip[..(zip.Length / 2)]); File.WriteAllBytes(At("nothing.zip"), []); File.WriteAllBytes(At("cut.7z"), whole[..1000]);
        int directory = BinaryPrimitives.ReadInt32LittleEndian(zip.AsSpan(zip.Length - 6));
        var broken = zip.ToArray(); int second = directory + 46 + 5 + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(directory + 30)) + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(directory + 32));
        second += 46 + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(second + 28)) + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(second + 30));
        broken[second] = 0; File.WriteAllBytes(At("broken.zip"), broken);
        check(Listed(At("cut.zip")).Outcome == "unreadable" && Listed(At("nothing.zip")).Outcome == "unreadable" && Listed(At("cut.7z")).Outcome == "unreadable" && Listed(At("broken.zip")) is { Outcome: "partial", Entries.Count: 2 },
            "ARCS-02: an archive cut short is unreadable, one with a damaged list keeps what stands before the damage: " + Shown(Listed(At("cut.zip"))) + " / " + Shown(Listed(At("cut.7z"))) + " / " + Shown(Listed(At("broken.zip"))));
        var huge = whole.ToArray(); BinaryPrimitives.WriteInt64LittleEndian(huge.AsSpan(20), 1L << 40); File.WriteAllBytes(At("huge.7z"), huge);
        check(Listed(At("huge.7z")).Outcome == "unreadable" && Listed(At("plain.zip"), new ArchiveLimits(3, 1 << 20, 5000, 32767)) is { Outcome: "truncated", Entries.Count: 3 },
            "ARCS-02: a list that claims a terabyte is refused, and one over the service's limit is cut there: " + Shown(Listed(At("huge.7z"))));
        using (new FileStream(At("cut.zip"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            check(Listed(At("cut.zip")) is { Outcome: "busy" } busy && busy.Error.Contains("Another program") && Listed(At("absent.zip")) == null, "ARCS-02: an archive another program holds is busy, one that is gone has no list");
        foreach (string name in new[] { "cut.zip", "nothing.zip", "cut.7z", "broken.zip", "huge.7z", "split.7z.001", "split.7z.002", "large.bin", "one.txt" }) File.Delete(At(name));
    }

    static void VerifyRarLists(string root, Action<bool, string> check, byte[] one, byte[] two, long local)
    {
        string At(string name) => Path.Combine(root, name);
        var blake = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        File.WriteAllBytes(At("five.rar"), Rar5(false, -1, Rar5File("in", null, folder: true), Rar5File("in/été.txt", one), Rar5File("sum.txt", two, blake: blake), Rar5File("locked.txt", two, encrypted: true)));
        var list = Listed(At("five.rar")); var e = list.Entries;
        check(list.Outcome == "complete" && e.Count == 4 && e[0].Folder && e[1].Checksum == Crc(one) && e[1].Modified == local && !e[1].Local && e[2] is { Algorithm: "blake2sp" } && e[2].Checksum == Convert.ToHexString(blake).ToLowerInvariant() && e[3].Flags.SequenceEqual(["encrypted"]),
            "ARCS-01: a RAR 5 is listed with CRC-32 or BLAKE2sp and real times: " + Shown(list));
        File.WriteAllBytes(At("four.rar"), Rar4(Rar4File(@"in\one.txt", one), Rar4File("two.txt", two)));
        list = Listed(At("four.rar")); e = list.Entries;
        check(list.Outcome == "complete" && e.Count == 2 && e[0].Stored == @"in\one.txt" && e[0].Checksum == Crc(one) && e[0].Local && e[0].Modified == local, "ARCS-01: a RAR 4 is listed with its wall-clock times: " + Shown(list));
        int half = two.Length / 2;
        File.WriteAllBytes(At("set.part1.rar"), Rar5(true, 0, Rar5File("one.txt", one), Rar5File("two.txt", two, part: two[..half], split: 16)));
        File.WriteAllBytes(At("set.part2.rar"), Rar5(false, 1, Rar5File("two.txt", two, part: two[half..], split: 8), Rar5File("three.txt", one)));
        list = Listed(At("set.part1.rar"));
        File.Move(At("set.part2.rar"), At("away.bin")); var alone = Listed(At("set.part1.rar"));
        check(list.Outcome == "complete" && list.Entries.Select(x => x.Stored).SequenceEqual(["one.txt", "two.txt", "three.txt"]) && list.Entries[1].Checksum == Crc(two) && list.Entries[1].Packed == two.Length
            && alone.Outcome == "partial" && alone.Entries.Count == 2 && alone.Entries[1].Checksum == null, "ARCS-01/02: a RAR set is listed across its volumes, and in part without the second: " + Shown(list) + " / " + Shown(alone));
        File.WriteAllBytes(At("hidden.rar"), Bytes([0x52, 0x61, 0x72, 0x21, 0x1A, 7, 1, 0], Rar5Block(4, 0, new byte[20], [], null)));
        var five = File.ReadAllBytes(At("five.rar")); File.WriteAllBytes(At("cut.rar"), five[..^30]);
        check(Listed(At("hidden.rar")).Outcome == "names_encrypted" && Listed(At("cut.rar")) is { Outcome: "partial", Entries.Count: > 0 }, "ARCS-02: a RAR with hidden names says so, one cut short is listed in part: " + Shown(Listed(At("cut.rar"))));
        foreach (string name in new[] { "away.bin", "set.part1.rar", "cut.rar", "hidden.rar" }) File.Delete(At(name));
    }

    // ARCS-02: an archive that ends the worker is tried three times, not for ever.
    static void VerifyArchiveGuard(Action<bool, string> check)
    {
        var stamp = new ContentStamp(10, 20); const string path = @"X:\made-up\hostile.7z";
        void Ended(bool failed)
        {
            string run = ArchiveGuard.NewRun();
            ArchiveGuard.Begin(path, stamp, 2, run).CrashForVerification(); ArchiveGuard.WorkerEnded(run, failed);
        }
        Ended(failed: false);
        bool closing = ArchiveGuard.GivenUp(path, stamp, 2);
        Ended(failed: true); Ended(failed: true);
        bool twice = ArchiveGuard.GivenUp(path, stamp, 2);
        ArchiveGuard.WorkerEnded(ArchiveGuard.NewRun(), failed: true); // ended while it read nothing
        Ended(failed: true);
        check(!closing && !twice && ArchiveGuard.GivenUp(path, stamp, 2) && !ArchiveGuard.GivenUp(path, new(11, 20), 2) && !ArchiveGuard.GivenUp(path, stamp, 3),
            "ARCS-02: an archive whose reading ended the worker three times is given up until it or the reader changes; closing Pathweft does not count");
    }
}
#endif
