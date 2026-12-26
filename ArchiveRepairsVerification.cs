#if DEBUG
using System.Buffers.Binary;
using System.IO;
using System.IO.Hashing;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using FileExplorer.Search;

namespace FileExplorer;

// ARCS-01, 02, 03, 08: what the audit of 2026-12-26 found (#406, #408, #409, #411, #433, #437), one check or more for each.
public partial class MainWindow
{
    async Task VerifyArchiveRepairs(string root, Action<bool, string> check)
    {
        Directory.CreateDirectory(root);
        await EveryPart(check, c => Task.Run(() => VerifySplitTails(root, c)), c => Task.Run(() => VerifySevenZipProperties(root, c)), c => Task.Run(() => VerifyGuardCounts(c)),
            VerifyLateReader, c => VerifyArchiveService(root, c));
    }

    // #409: a set without its last volume is partial, a file that is cut short is unreadable.
    static void VerifySplitTails(string root, Action<bool, string> check)
    {
        string At(string name) => Path.Combine(root, name);
        MakeZip(At("whole.zip"), Enumerable.Range(0, 40).Select(i => ($"f{i:00}.txt", ArchiveText("file " + i))).ToArray());
        var zip = File.ReadAllBytes(At("whole.zip")); int part = zip.Length / 3;
        File.WriteAllBytes(At("set.zip.001"), zip[..part]); File.WriteAllBytes(At("set.zip.002"), zip[part..(2 * part)]); File.WriteAllBytes(At("set.zip.003"), zip[(2 * part)..^1]);
        // every part is there, but the last one is shorter than the archive needs
        File.WriteAllBytes(At("short.zip.001"), zip[..part]); File.WriteAllBytes(At("short.zip.002"), zip[part..(part + part / 2)]);
        File.WriteAllBytes(At("alone.zip"), zip[..part]);
        File.WriteAllBytes(At("full.zip.001"), zip[..part]); File.WriteAllBytes(At("full.zip.002"), zip[part..(2 * part)]); File.WriteAllBytes(At("full.zip.003"), zip[(2 * part)..]);
        File.Delete(At("set.zip.003"));
        var (full, two, cut, alone) = (Listed(At("full.zip.001")), Listed(At("set.zip.001")), Listed(At("short.zip.001")), Listed(At("alone.zip")));
        File.Delete(At("set.zip.002")); var one = Listed(At("set.zip.001"));
        check(full is { Outcome: "complete", Entries.Count: 40 } && two is { Outcome: "partial", Entries.Count: 0 } && two.Error.Contains("missing") && one is { Outcome: "partial", Entries.Count: 0 } && cut.Outcome == "unreadable" && alone.Outcome == "unreadable",
            $"ARCS-02: a split zip without its last volume is partial, one that is cut short unreadable: {Shown(full)} / {Shown(two)} / {Shown(one)} / {Shown(cut)} / {Shown(alone)}");
    }

    // A 7z with files stored unpacked in one block and a plain header, after 7-Zip's 7zFormat.txt: a time only where one is given.
    static byte[] SevenZipBytes(params (string Name, byte[] Data, long? Modified)[] files)
    {
        var data = Bytes(files.Select(f => f.Data).ToArray());
        var names = Bytes([0], Bytes(files.Select(f => Encoding.Unicode.GetBytes(f.Name + "\0")).ToArray()));
        int mask = 0; for (int i = 0; i < files.Length; i++) if (files[i].Modified != null) mask |= 0x80 >> i;
        var times = Bytes([0, (byte)mask, 0], Bytes(files.Where(f => f.Modified != null).Select(f => BitConverter.GetBytes(f.Modified.Value)).ToArray()));
        byte count = (byte)files.Length, total = checked((byte)data.Length);
        if (total > 127 || names.Length > 127 || times.Length > 127) throw new ArgumentException("Too large for one-byte numbers.");
        var header = Bytes([1, 4, 6, 0, 1, 9, total, 0, 7, 0x0B, 1, 0, 1, 1, 0, 0x0C, total, 0, 8, 0x0D, count, 9], files[..^1].Select(f => (byte)f.Data.Length).ToArray(),
            [0x0A, 1], Bytes(files.Select(f => BitConverter.GetBytes(Crc32.HashToUInt32(f.Data))).ToArray()), [0, 0, 5, count, 0x11, (byte)names.Length], names, [0x14, (byte)times.Length], times, [0, 0]);
        var start = Bytes(BitConverter.GetBytes((long)data.Length), BitConverter.GetBytes((long)header.Length), BitConverter.GetBytes(Crc32.HashToUInt32(header)));
        return Bytes([0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4], BitConverter.GetBytes(Crc32.HashToUInt32(start)), start, data, header);
    }

    // #411: a time in the future is kept, an absent one is absent, the packed size is there, a device name is marked.
    static void VerifySevenZipProperties(string root, Action<bool, string> check)
    {
        string path = Path.Combine(root, "properties.7z");
        long future = DateTime.UtcNow.AddDays(400).ToFileTimeUtc();
        byte[] one = ArchiveText("one"), two = ArchiveText("second"), three = ArchiveText("third file");
        File.WriteAllBytes(path, SevenZipBytes(("future.txt", one, future), ("absent.txt", two, null), ("docs/con.txt", three, future - 5)));
        var list = Listed(path); var e = list.Entries;
        check(list.Outcome == "complete" && e.Count == 3 && e[0].Modified == future && e[1].Modified == null && e[2].Modified == future - 5 && e[1].Checksum == Crc(two) && e[2].Size == three.Length,
            "ARCS-01: a 7z's time is kept also when it lies in the future, and left out when the archive has none: " + Shown(list));
        check(e[0].Packed == one.Length + two.Length + three.Length && e[1].Packed == null, "ARCS-01: files packed together have their packed size once: " + string.Join(", ", e.Select(x => x.Packed?.ToString() ?? "-")));
        string zip = Path.Combine(root, "names.zip");
        MakeZip(zip, ("nul", one), ("a/LPT1.log", one), ("console.txt", one), ("a/dot./x.txt", one));
        var named = Listed(zip).Entries;
        check(e[2].Flags.SequenceEqual(["unsafe"]) && e[0].Flags.Length == 0 && named.Select(x => x.Flags.Contains("unsafe")).SequenceEqual([true, true, false, true]) && named[1].Search == null,
            "ARCS-01: a device's name and one Windows cannot store are marked and stay searchable: " + string.Join(", ", named.Select(x => x.Stored + " " + string.Join("+", x.Flags))));
    }

    // #406: overlapping sessions touch only their own workers' markers, and no count is lost between them.
    static void VerifyGuardCounts(Action<bool, string> check)
    {
        var stamp = new ContentStamp(10, 20); const string first = @"X:\made-up\first.7z", second = @"X:\made-up\second.7z";
        for (int i = 0; i < 3; i++)
        {
            string mine = ArchiveGuard.NewRun(), other = ArchiveGuard.NewRun();
            var reading = ArchiveGuard.Begin(first, stamp, 2, mine);
            ArchiveGuard.WorkerEnded(other, failed: true); // a competing launch that never got to read
            using (ArchiveGuard.Begin(second, stamp, 2, other)) { }
            ArchiveGuard.WorkerEnded(other, failed: false); ArchiveGuard.Sweep();
            reading.CrashForVerification();
            if (i == 2) check(!ArchiveGuard.GivenUp(first, stamp, 2), "ARCS-02: two crashes do not give an archive up, whatever another session does");
            ArchiveGuard.WorkerEnded(mine, failed: true); ArchiveGuard.WorkerEnded(mine, failed: true); // told twice, counted once
        }
        check(ArchiveGuard.GivenUp(first, stamp, 2) && !ArchiveGuard.GivenUp(second, stamp, 2), "ARCS-02: a crash counts against the archive its worker was reading, also while another session starts and ends workers");

        string Many(int i) => $@"X:\made-up\many{i}.7z";
        Parallel.For(0, 24, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            string run = ArchiveGuard.NewRun();
            ArchiveGuard.Begin(Many(i % 8), stamp, 2, run).CrashForVerification();
            ArchiveGuard.WorkerEnded(run, failed: true);
        });
        check(Enumerable.Range(0, 8).All(i => ArchiveGuard.GivenUp(Many(i), stamp, 2)), "ARCS-02: sessions that count at the same moment lose no count: " + string.Join(", ", Enumerable.Range(0, 8).Select(i => ArchiveGuard.GivenUp(Many(i), stamp, 2))));
    }

    // #406: a reading the worker no longer waits for keeps its marker until it really ends, and is the one that counts.
    static async Task VerifyLateReader(Action<bool, string> check)
    {
        var (lister, timeout) = (ArchiveIndexer.Lister, ArchiveIndexer.ReadTimeout);
        using var release = new ManualResetEventSlim();
        var stamp = new ContentStamp(30, 40); const string late = @"X:\made-up\late.7z", next = @"X:\made-up\next.7z";
        try
        {
            ArchiveIndexer.Lister = (path, _, _) => { if (path == late) release.Wait(); return new("complete", [], 0, null, 0); };
            ArchiveIndexer.ReadTimeout = TimeSpan.FromMilliseconds(200);
            var busy = await ArchiveIndexer.Read(late, stamp, ArchiveLimits.Default, CancellationToken.None);
            int going = ArchiveGuard.MarkersForVerification(ArchiveGuard.Run);
            ArchiveIndexer.ReadTimeout = timeout;
            var after = await ArchiveIndexer.Read(next, stamp, ArchiveLimits.Default, CancellationToken.None);
            int still = ArchiveGuard.MarkersForVerification(ArchiveGuard.Run);
            for (int i = 0; i < 3; i++) ArchiveGuard.WorkerEnded(ArchiveGuard.Run, failed: true); // the late reading holds its marker, so it is there each time
            bool blamed = ArchiveGuard.GivenUp(late, stamp, ArchiveIndexer.Version), innocent = !ArchiveGuard.GivenUp(next, stamp, ArchiveIndexer.Version);
            release.Set();
            bool gone = await ArchiveUntil(() => ArchiveGuard.MarkersForVerification(ArchiveGuard.Run) == 0, 10);
            check(busy.Outcome == "busy" && after.Outcome == "complete" && going == 1 && still == 1 && blamed && innocent && gone,
                $"ARCS-02: a reader that outlives its time limit is still the one a crash counts against: {busy.Outcome}, {after.Outcome}, markers {going} and {still}, blamed {blamed}, next spared {innocent}, removed at its end {gone}");
        }
        finally { release.Set(); (ArchiveIndexer.Lister, ArchiveIndexer.ReadTimeout) = (lister, timeout); }
    }

    // #437, #408, #433, against a made-up service of its own.
    async Task VerifyArchiveService(string root, Action<bool, string> check)
    {
        string At(string name) => Path.Combine(root, name);
        string drive = Path.GetPathRoot(root);
        MakeZip(At("vanishes.zip"), ("a.txt", ArchiveText("a"))); File.WriteAllBytes(At("old.rar"), ArchiveText("this is no archive at all"));
        File.WriteAllText(At("needle.txt"), "on the disk");
        foreach (string name in new[] { "vanishes.zip", "old.rar" }) File.SetLastWriteTimeUtc(At(name), DateTime.UtcNow.AddMinutes(-5));
        FakeArchive Queued(long id, string name) { var info = new FileInfo(At(name)); return new() { Id = id, Path = info.FullName, Stamp = new(info.Length, info.LastWriteTimeUtc.ToFileTimeUtc()) }; }
        var service = new FakeArchiveService { LocalRoot = drive.TrimEnd('\\') };
        using var fake = new FakeIndexService { Reply = service.Reply };
        ContentIndexing.ResetForVerification();
        IndexedSearch.ServiceOverride = new IndexServiceClient(fake.Name);
        try
        {
            // #437: the file is gone, as on a drive that went away, when it is looked at after the reading
            var vanishes = Queued(1, "vanishes.zip");
            lock (service.Gate) { service.Archives.Add(vanishes); service.Scopes[drive] = false; service.AfterPut = a => File.Delete(a.Path); }
            bool handed = await ArchiveIndexer.Next(IndexedSearch.Service, CancellationToken.None);
            check(handed && vanishes.Batches == 1 && !vanishes.Done, "ARCS-03: a list whose archive cannot be looked at afterwards is not reported as read: " + vanishes.Outcome);

            // #408: all that is left is what the previous reader could not read
            var old = Queued(2, "old.rar"); (old.Done, old.Outcome, old.Version) = (true, "unreadable", ArchiveIndexer.Version - 1);
            lock (service.Gate) { service.AfterPut = null; service.Archives.Clear(); service.Archives.Add(old); }
            await ContentIndexing.Check();
            bool read = await ArchiveUntil(() => { lock (service.Gate) return old.Done && old.Version == ArchiveIndexer.Version; }, 30);
            var worker = ContentIndexing.WorkerForVerification;
            check(read && worker != null, "ARCS-03: a newer reader alone starts the worker for what the older one could not read: " + (worker == null ? "no worker" : "version " + old.Version));
            ContentIndexing.ResetForVerification(); // a restart with nothing left
            await ContentIndexing.Check();
            check(ArchiveIndexing.HasScopes && ContentIndexing.WorkerForVerification == null, "ARCS-03: once read again it starts nothing");

            await VerifyOlderService(root, drive, service, check);
            check(service.Broken == null, "ARCS-03: every request followed the service's protocol: " + service.Broken);
        }
        finally
        {
            await S1Verification.Navigate(Left, root); Left.MatchArchives.IsChecked = false; Left.VerificationSearchScope = null;
            ContentIndexing.ResetForVerification();
            IndexedSearch.ServiceOverride = null;
        }
    }

    // #433: a saved "only inside archives" with a service that cannot do it, and with one that can again.
    async Task VerifyOlderService(string root, string drive, FakeArchiveService service, Action<bool, string> check)
    {
        service.Hits = request => (string)request["archives"] == "only" ? new() : new(new JsonObject { ["path"] = Path.Combine(root, "needle.txt"), ["visible"] = true, ["folder"] = false, ["size"] = 11, ["modified"] = 133700000000000000L, ["attributes"] = 32 });
        lock (service.Gate) service.Protocol = 2;
        await ContentIndexing.Check();
        await S1Verification.Navigate(Left, root);
        Left.VerificationSearchScope = 0; Left.ApplySearchRequest(Left.SearchRequest with { Query = "needle", Match = SearchMatchOptions.OnlyArchives }); await Left.SearchCompletion;
        string note = ((TextBlock)Left.FindName("SearchCoverage")).Text;
        bool hidden = await ArchiveUntil(() => Left.MatchArchives.Visibility == Visibility.Collapsed, 5);
        check(hidden && !ArchiveIndexing.Offered(true) && service.LastQuery["archives"] == null && Left.IndexedResultsForVerification.Count == 1 && note.Contains("only files were searched") && Left.SearchRequest.Match == SearchMatchOptions.OnlyArchives,
            $"ARCS-08: with an older service a saved archive search shows no archive option, says that only files were searched, and stays what it was: {Left.MatchArchives.Visibility}, {note}, {Left.SearchRequest.Match}");
        lock (service.Gate) service.Protocol = 3;
        await ContentIndexing.Check();
        bool shown = await ArchiveUntil(() => Left.MatchArchives.Visibility == Visibility.Visible, 5);
        Left.Search("needle"); await Left.SearchCompletion;
        check(shown && Left.MatchArchives.IsChecked == null && (string)service.LastQuery["archives"] == "only", $"ARCS-08: with a capable service the choice is back and used: {Left.MatchArchives.Visibility}, {service.LastQuery["archives"]}");
    }
}
#endif
