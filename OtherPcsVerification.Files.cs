#if DEBUG
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using FileExplorer.StartMenu;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace FileExplorer;

// PC-01 to PC-09 (docs/OTHER-PCS.md).
public partial class MainWindow
{
    async Task CheckFilesPcsAsync(string root, Action<bool, string> check)
    {
        static Func<Action<bool, string>, Task> Part(Action<Action<bool, string>> run) => c => { run(c); return Task.CompletedTask; };
        await EveryPart(check, Part(c => CheckPc01(root, c)), Part(c => CheckPc02(root, c)), Part(c => CheckPc03(root, c)), Part(c => CheckPc04(root, c)), Part(c => CheckPc05(root, c)), Part(c => CheckPc06(root, c)), Part(c => CheckPc07(root, c)), Part(c => CheckPc08(c)), Part(c => CheckPc09(root, c)));
    }

    // PC-01: remote move verifies each file, keeps skipped, case siblings, unreadable, unlistable and arrived-since members.
    static void CheckPc01(string root, Action<bool, string> check)
    {
        string work = Path.Combine(root, "pc01");
        string dest = Path.Combine(work, "dest");
        Directory.CreateDirectory(dest);
        Directory.CreateDirectory(Path.Combine(dest, "box"));
        File.WriteAllText(Path.Combine(dest, "box", "existing.txt"), "old");

        var fakeFs = new FakeRemoteFs();
        fakeFs.AddDir("/box");
        fakeFs.AddFile("/box/ok.txt", "hello");
        fakeFs.AddFile("/box/existing.txt", "new");
        fakeFs.AddFile("/box/Case.txt", "upper");
        fakeFs.AddFile("/box/case.txt", "lower");
        fakeFs.AddFile("/box/unreadable.txt", "secret", failDownload: true);
        fakeFs.AddFile("/box/nosize.txt", "unknown-size", unknownSize: true);
        fakeFs.AddFile("/box/changing.txt", "v1", mutateOnDownload: "v2-changed");
        fakeFs.AddDir("/box/denied", failList: true);
        fakeFs.InjectOnSecondList("/box", new RemoteItem("arrived.txt", "/box/arrived.txt", false, 4, DateTime.UtcNow));

        var prevOverride = FolderCaseSensitivity.OverrideForTests;
        try
        {
            FolderCaseSensitivity.OverrideForTests = _ => false;
            var res = RemoteMoveEngine.Execute(
                [fakeFs.Connection.Address("/box")],
                dest,
                isMove: true,
                _ => fakeFs,
                (_, _) => false, // Skip existing
                CancellationToken.None,
                deleteLocalFile: File.Delete,
                deleteLocalEmptyDir: p => Directory.Delete(p, false));

            check(File.Exists(Path.Combine(dest, "box", "ok.txt")) && !fakeFs.Has("/box/ok.txt"),
                "PC-01: verified moved file arrived and was removed from source");
            check(fakeFs.Has("/box/existing.txt") && fakeFs.Has("/box/Case.txt") && fakeFs.Has("/box/case.txt")
                  && fakeFs.Has("/box/unreadable.txt") && fakeFs.Has("/box/denied") && fakeFs.Has("/box"),
                "PC-01: skipped, case siblings, unreadable, unlistable and non-empty parent folder stayed");
            check(File.Exists(Path.Combine(dest, "box", "nosize.txt")) && fakeFs.Has("/box/nosize.txt")
                  && res.Errors.Any(e => e.Contains("the server does not tell its size", StringComparison.Ordinal)),
                "PC-01: unknown remote size copies but keeps source on move");
            check(fakeFs.Has("/box/changing.txt")
                  && res.Errors.Any(e => e.Contains("changed during the transfer", StringComparison.Ordinal)),
                "PC-01: source changed during transfer stays and is named");
            check(!fakeFs.AnyRecursiveDelete,
                "PC-01: move never called recursive delete on source");
            check(res.Errors.Count > 0,
                "PC-01: transfer reported why items stayed");

            // Round 2 #1: uploading 3 files into one remote folder lists that target folder once for verification (plus initial top-clash check).
            string uploadSrc = Path.Combine(work, "upload-src");
            Directory.CreateDirectory(uploadSrc);
            File.WriteAllText(Path.Combine(uploadSrc, "f1.txt"), "one");
            File.WriteAllText(Path.Combine(uploadSrc, "f2.txt"), "two");
            File.WriteAllText(Path.Combine(uploadSrc, "f3.txt"), "three");
            var uploadDst = new FakeRemoteFs("pc01-up");
            uploadDst.AddDir("/target");
            var upRes = RemoteMoveEngine.Execute(
                [Path.Combine(uploadSrc, "f1.txt"), Path.Combine(uploadSrc, "f2.txt"), Path.Combine(uploadSrc, "f3.txt")],
                uploadDst.Connection.Address("/target"),
                isMove: false,
                _ => uploadDst,
                (_, _) => true,
                CancellationToken.None);
            // 1 List for top-clash check + 1 List for batch post-upload verification (not 1 per file).
            check(upRes.CopiedFiles == 3 && uploadDst.ListCount("/target") == 2,
                "PC-01: remote upload verifies once per target folder rather than once per file");

            // Round 2 #2: server-to-server move where source server reports size -1 and target reports real size keeps source.
            var s2sSrc = new FakeRemoteFs("pc01-s2s-src", "127.0.0.1");
            var s2sDst = new FakeRemoteFs("pc01-s2s-dst", "127.0.0.2");
            s2sSrc.AddDir("/src");
            s2sSrc.AddFile("/src/nosize.bin", "payload", unknownSize: true);
            s2sDst.AddDir("/dst");
            var s2sRes = RemoteMoveEngine.Execute(
                [s2sSrc.Connection.Address("/src/nosize.bin")],
                s2sDst.Connection.Address("/dst"),
                isMove: true,
                at => at.Host == "127.0.0.1" ? s2sSrc : s2sDst,
                (_, _) => true,
                CancellationToken.None);
            check(s2sDst.Has("/dst/nosize.bin") && s2sSrc.Has("/src/nosize.bin")
                  && s2sRes.Errors.Any(e => e.Contains("the server does not tell its size", StringComparison.Ordinal)),
                "PC-01: server-to-server move with unknown source size keeps source");

            // Round 2 #3: two sources with the same exact name from different folders to a remote server clash and neither is deleted.
            string dirA = Path.Combine(work, "dupA"), dirB = Path.Combine(work, "dupB");
            Directory.CreateDirectory(dirA); Directory.CreateDirectory(dirB);
            string dupA = Path.Combine(dirA, "same.txt"), dupB = Path.Combine(dirB, "same.txt");
            File.WriteAllText(dupA, "fromA"); File.WriteAllText(dupB, "fromB");
            var dupDst = new FakeRemoteFs("pc01-dup");
            dupDst.AddDir("/dst");
            var dupRes = RemoteMoveEngine.Execute(
                [dupA, dupB],
                dupDst.Connection.Address("/dst"),
                isMove: true,
                _ => dupDst,
                (_, _) => true,
                CancellationToken.None,
                deleteLocalFile: File.Delete,
                deleteLocalEmptyDir: p => Directory.Delete(p, false));
            check(File.Exists(dupA) && File.Exists(dupB) && !dupDst.Has("/dst/same.txt") && dupRes.SkippedFiles == 2,
                "PC-01: two sources with the same name from different folders clash on remote target and both stay");
        }
        finally
        {
            FolderCaseSensitivity.OverrideForTests = prevOverride;
        }
        CheckPc01Servers(work, check);
    }

    // PC-01: a server that ignores case, a replaced file whose download breaks, and Pause.
    static void CheckPc01Servers(string work, Action<bool, string> check)
    {
        var from = new FakeRemoteFs("pc01-case-src", "127.0.0.1");
        foreach (string file in new[] { "/src/Case.txt", "/src/case.txt", "/src/Box/x.txt", "/src/box/x.txt", "/src/single.txt" }) from.AddFile(file, file[^9..]);
        foreach (string dir in new[] { "/src", "/src/Box", "/src/box" }) from.AddDir(dir);
        var to = new FakeRemoteFs("pc01-case-dst", "127.0.0.2", ignoresCase: true);
        to.AddDir("/dst");
        to.AddDir("/dst/src"); // there already: the files are replaced
        var threads = new List<int>();
        bool paused = false;
        var moved = RemoteMoveEngine.Execute([from.Connection.Address("/src")], to.Connection.Address("/dst"), isMove: true, at => at.Host == "127.0.0.1" ? from : to,
            (_, _) => true, CancellationToken.None, onFileProgress: (_, _) => threads.Add(Environment.CurrentManagedThreadId), waitWhilePaused: () => paused = true);
        check(from.Has("/src/Case.txt") && from.Has("/src/case.txt") && from.Has("/src/Box/x.txt") && from.Has("/src/box/x.txt") && !from.Has("/src/single.txt")
              && moved.Errors.Count(e => e.Contains("apart by case", StringComparison.Ordinal)) == 4,
            "PC-01: on a server that ignores case, files whose names or folders differ only in case keep their sources; others move: " + string.Join(" / ", moved.Errors));
        check(paused && threads.Count == 5 && threads.All(t => t == Environment.CurrentManagedThreadId),
            $"PC-01: progress is reported on the transferring thread before Execute returns, so Pause holds the transfer ({threads.Count})");

        string keep = Path.Combine(work, "keep");
        Directory.CreateDirectory(keep);
        File.WriteAllText(Path.Combine(keep, "doc.txt"), "the old one");
        var broken = new FakeRemoteFs("pc01-short");
        broken.AddFile("/doc.txt", "new", shortDownload: true);
        RemoteMoveEngine.Execute([broken.Connection.Address("/doc.txt")], keep, isMove: true, _ => broken, (_, _) => true, CancellationToken.None);
        check(File.ReadAllText(Path.Combine(keep, "doc.txt")) == "the old one" && broken.Has("/doc.txt") && Directory.GetFiles(keep).Length == 1,
            "PC-01: a replacement that arrives short leaves the file that was there, and its source");
    }

    // PC-02: compare/sync keeps case siblings apart in case-sensitive folders and marks unreadable folders Not compared.
    static void CheckPc02(string root, Action<bool, string> check)
    {
        string work = Path.Combine(root, "pc02");
        string left = Path.Combine(work, "left");
        string right = Path.Combine(work, "right");
        string denied = Path.Combine(left, "locked");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        Directory.CreateDirectory(denied);
        Directory.CreateDirectory(Path.Combine(right, "locked"));
        File.WriteAllText(Path.Combine(left, "same.txt"), "1");
        File.WriteAllText(Path.Combine(right, "same.txt"), "1");

        // CompareEntryLists: Photo.jpg vs photo.jpg (unambiguous) matches ignoring case;
        // Note.txt + note.txt (ambiguous siblings) matches exact names and leaves leftover unselected.
        var now = DateTime.UtcNow;
        var lEntries = new List<Entry>
        {
            new() { Name = "Photo.jpg", Path = Path.Combine(left, "Photo.jpg"), Size = 10, Modified = now },
            new() { Name = "Note.txt", Path = Path.Combine(left, "Note.txt"), Size = 5, Modified = now },
            new() { Name = "note.txt", Path = Path.Combine(left, "note.txt"), Size = 6, Modified = now },
        };
        var rEntries = new List<Entry>
        {
            new() { Name = "photo.jpg", Path = Path.Combine(right, "photo.jpg"), Size = 10, Modified = now },
            new() { Name = "Note.txt", Path = Path.Combine(right, "Note.txt"), Size = 5, Modified = now },
        };
        var (ld, rd) = CompareEntryLists(lEntries, rEntries);
        check(!ld.Contains("Photo.jpg") && !rd.Contains("photo.jpg") && !ld.Contains("Note.txt") && !ld.Contains("note.txt") && rd.Count == 0,
            "PC-02: unambiguous names match ignoring case while case-sibling leftovers stay unselected");

        // Denied folder in FolderSync.Compare -> Not compared, no action.
        var dirInfo = new DirectoryInfo(denied);
        var user = WindowsIdentity.GetCurrent().User;
        var denyRule = new FileSystemAccessRule(user, FileSystemRights.ListDirectory, AccessControlType.Deny);
        try
        {
            var acl = dirInfo.GetAccessControl();
            acl.AddAccessRule(denyRule);
            dirInfo.SetAccessControl(acl);

            var rows = FolderSync.Compare(left, right, deep: true, byContent: false, progress: null, CancellationToken.None);
            var lockedRow = rows.FirstOrDefault(r => r.Relative.Equals("locked", StringComparison.OrdinalIgnoreCase));
            check(lockedRow != null && lockedRow.NotCompared && !lockedRow.CanAct && lockedRow.Kind.StartsWith("Not compared", StringComparison.Ordinal),
                "PC-02: denied folder is marked Not compared and offers no action");
        }
        finally
        {
            var acl = dirInfo.GetAccessControl();
            acl.RemoveAccessRule(denyRule); // the ACL read before counts as unchanged, so writing it back did nothing
            dirInfo.SetAccessControl(acl);
        }
    }

    // PC-03: leftovers removal refuses non-recyclable items on normal path and counts only what landed in the bin.
    static void CheckPc03(string root, Action<bool, string> check)
    {
        string work = Path.Combine(root, "pc03");
        Directory.CreateDirectory(work);
        string okFile = Path.Combine(work, "ok.txt");
        string noBinFile = Path.Combine(work, "nobin.txt");
        string notInBinFile = Path.Combine(work, "gone-not-binned.txt");
        File.WriteAllText(okFile, "a");
        File.WriteAllText(noBinFile, "b");
        File.WriteAllText(notInBinFile, "c");

        var prevElig = MaintenanceLeftovers.TestRecycleEligibility;
        var prevRecycle = MaintenanceLeftovers.TestShellRecycle;
        var prevPerm = MaintenanceLeftovers.TestPermanentDelete;
        try
        {
            MaintenanceLeftovers.TestRecycleEligibility = p =>
                p.Equals(noBinFile, StringComparison.OrdinalIgnoreCase)
                    ? MaintenanceLeftovers.RecycleEligibility.BinDisabled
                    : MaintenanceLeftovers.RecycleEligibility.Recyclable;
            MaintenanceLeftovers.TestShellRecycle = list =>
            {
                // Simulate okFile landing in the bin, while notInBinFile disappeared without a bin entry.
                var binned = list.Where(p => p.Equals(okFile, StringComparison.OrdinalIgnoreCase)).ToList();
                return (binned.Count, null, binned);
            };
            MaintenanceLeftovers.TestPermanentDelete = p => { File.Delete(p); return true; };

            var (removed, skipped, details) = MaintenanceLeftovers.RemoveFiles([okFile, noBinFile, notInBinFile], allowPermanent: false, CancellationToken.None);
            check(removed == 1 && skipped == 2 && File.Exists(noBinFile) && details.Contains("Would be deleted for good", StringComparison.Ordinal),
                "PC-03: normal leftovers removal skips non-recyclable targets and counts only items confirmed in the bin");

            var (permRemoved, permSkipped, _) = MaintenanceLeftovers.RemoveFiles([noBinFile], allowPermanent: true, CancellationToken.None);
            check(permRemoved == 1 && permSkipped == 0 && !File.Exists(noBinFile),
                "PC-03: confirmed permanent removal deletes non-recyclable target");
        }
        finally
        {
            MaintenanceLeftovers.TestRecycleEligibility = prevElig;
            MaintenanceLeftovers.TestShellRecycle = prevRecycle;
            MaintenanceLeftovers.TestPermanentDelete = prevPerm;
        }
    }

    // PC-04: list store locked at first look holds changes, reports unsaved, and merges with earlier entries once readable.
    static void CheckPc04(string root, Action<bool, string> check)
    {
        string work = Path.Combine(root, "pc04");
        Directory.CreateDirectory(work);
        string file = Path.Combine(work, "list.json");
        File.WriteAllText(file, "[\"first\"]");

        var store = new JsonStore<string>(() => file);
        using (var locker = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var initial = store.All;
            string err = store.Put("second");
            check(initial.Count == 0 && err != null && err.Contains("Not saved yet", StringComparison.Ordinal) && store.HasUnsavedChanges && JsonStoreRegistry.PendingStoreCount > 0,
                $"PC-04: locked list is not overwritten, reports Not saved yet, and registers for retry ({initial.Count}, {err}, {store.HasUnsavedChanges}, {JsonStoreRegistry.PendingStoreCount})");
        }
        // FlushAll (timer / exit path) merges and writes without needing another read first.
        JsonStoreRegistry.FlushAll();
        var merged = store.All;
        check(!store.HasUnsavedChanges && merged.Contains("first") && merged.Contains("second"),
            "PC-04: registry flush merges held change with earlier entries once readable");

        // Damaged files use .bad, .bad2 without overwriting the first .bad.
        string badFile = Path.Combine(work, "damaged.json");
        File.WriteAllText(badFile, "{first damaged");
        var badStore = new JsonStore<string>(() => badFile);
        _ = badStore.Put("recovered");
        File.WriteAllText(badFile, "{second damaged");
        badStore.Reload();
        _ = badStore.Put("recovered2");
        check(File.Exists(badFile + ".bad") && File.ReadAllText(badFile + ".bad").Contains("first damaged")
              && File.Exists(badFile + ".bad2"),
            "PC-04: damaged files are kept aside under .bad then .bad2 without losing the oldest");
        string watchedFile = Path.Combine(work, "watched.json");
        File.WriteAllText(watchedFile, "{damaged");
        var watching = new JsonStore<string>(() => watchedFile, watchExternal: true);
        for (int i = 0; i < 4; i++) _ = watching.All;
        check(File.Exists(watchedFile + ".bad") && !File.Exists(watchedFile + ".bad2"), "PC-04: a damaged file is kept aside once, not at every look");

        // A write that fails is written later; what it removed stays removed.
        string later = Path.Combine(work, "later.json");
        File.WriteAllText(later, "[\"one\",\"two\"]");
        var failing = new JsonStore<string>(() => later);
        _ = failing.All;
        Directory.CreateDirectory(later + ".tmp"); // the temporary file cannot be written
        string said = failing.Replace(["two", "three"]);
        failing.TryFlush();
        bool held = failing.HasUnsavedChanges && File.ReadAllText(later).Contains("one", StringComparison.Ordinal);
        Directory.Delete(later + ".tmp");
        JsonStoreRegistry.FlushAll();
        string text = File.ReadAllText(later);
        check(said != null && held && !failing.HasUnsavedChanges && text.Contains("three", StringComparison.Ordinal) && !text.Contains("one", StringComparison.Ordinal),
            "PC-04: a failed write is kept and written later, removals included");

        // A drive that has not answered yet is not an empty list.
        string absent = Enumerable.Range('D', 23).Select(c => (char)c + @":\").FirstOrDefault(p => !Directory.Exists(p));
        if (absent != null)
        {
            string place = Path.Combine(absent, "profile", "list.json");
            var away = new JsonStore<string>(() => place);
            string answer = away.Put("new");
            string back = Path.Combine(work, "back.json");
            File.WriteAllText(back, "[\"earlier\"]");
            place = back;
            JsonStoreRegistry.FlushAll();
            check(answer?.Contains("Not saved yet", StringComparison.Ordinal) == true && away.All.Contains("earlier") && away.All.Contains("new") && File.ReadAllText(back).Contains("earlier", StringComparison.Ordinal),
                "PC-04: a list on a drive that is not there yet is unknown, not empty, and keeps its entries when the drive comes");
        }
    }

    // PC-05: case siblings in a case-sensitive folder keep separate notes; reading, changing and clearing one leaves the other intact.
    static void CheckPc05(string root, Action<bool, string> check)
    {
        string work = Path.Combine(root, "pc05");
        Directory.CreateDirectory(work);
        string dbPath = Path.Combine(work, "notes.sqlite");

        // Seed an old-format (COLLATE NOCASE) database to verify migration keeps existing notes working.
        SqliteRuntime.Ensure();
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString()))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "CREATE TABLE notes(path TEXT PRIMARY KEY COLLATE NOCASE,volume INTEGER NOT NULL DEFAULT 0,fileid TEXT,tags TEXT NOT NULL DEFAULT '',rating INTEGER NOT NULL DEFAULT 0,comment TEXT NOT NULL DEFAULT '');"
                + "INSERT INTO notes(path,tags,rating,comment) VALUES('X:\\old\\file.txt','legacy',3,'kept');";
            cmd.ExecuteNonQuery();
        }

        var prevOverride = FolderCaseSensitivity.OverrideForTests;
        try
        {
            FileNotes.SetFilePathForTests(dbPath);
            FolderCaseSensitivity.OverrideForTests = dir => dir?.EndsWith("cs", StringComparison.OrdinalIgnoreCase) == true ? true : false;

            string upper = Path.Combine(work, "cs", "Item.txt");
            string lower = Path.Combine(work, "cs", "item.txt");
            FileNotes.Set(upper, new FileNote(["upper"], 5, "U"));
            FileNotes.Set(lower, new FileNote(["lower"], 2, "L"));

            bool bothKept = FileNotes.Find(upper)?.Comment == "U" && FileNotes.Find(lower)?.Comment == "L";
            FileNotes.Set(upper, null); // clear upper
            bool lowerIntact = FileNotes.Find(upper) == null && FileNotes.Find(lower)?.Comment == "L";
            bool legacyKept = FileNotes.Find(@"X:\OLD\FILE.TXT")?.Comment == "kept";
            check(bothKept && lowerIntact && legacyKept,
                "PC-05: case siblings stay apart in case-sensitive folders and existing notes keep working");
        }
        finally
        {
            FolderCaseSensitivity.OverrideForTests = prevOverride;
            FileNotes.SetFilePathForTests(null);
        }
    }

    // PC-06: first start passes over an unwritable drive and picks the next suitable one; existing choice is never changed silently.
    static void CheckPc06(string root, Action<bool, string> check)
    {
        string work = Path.Combine(root, "pc06");
        string settings1 = Path.Combine(work, "s1");
        Directory.CreateDirectory(settings1);
        var drives = new[]
        {
            new DataDriveCandidate(@"C:\", DriveType.Fixed, true),
            new DataDriveCandidate(@"D:\", DriveType.Fixed, true),
            new DataDriveCandidate(@"E:\", DriveType.Fixed, true),
        };
        string chosen = StartupStorage.SelectAndProvisionBulk(
            settings1, @"C:\", Path.Combine(work, "sysfallback"), "S-1-5-21-test", drives,
            tryProvision: p => p.StartsWith(@"E:\", StringComparison.OrdinalIgnoreCase));
        check(chosen.StartsWith(@"E:\", StringComparison.OrdinalIgnoreCase)
              && File.ReadAllText(Path.Combine(settings1, "data-root.txt")).Trim() == chosen,
            "PC-06: unwritable first data drive is passed over for the next suitable one");

        // Existing choice is never changed silently.
        string settings2 = Path.Combine(work, "s2");
        // A program that mounts a drive takes a free letter from the end.
        const string missing = @"A:\Missing\Pathweft";
        Directory.CreateDirectory(settings2);
        File.WriteAllText(Path.Combine(settings2, "data-root.txt"), missing);
        bool threw = false;
        try
        {
            StartupStorage.SelectAndProvisionBulk(settings2, @"C:\", Path.Combine(work, "sysfallback"), "S-1-5-21-test", drives, _ => true);
        }
        catch (IOException) { threw = true; }
        check(threw && File.ReadAllText(Path.Combine(settings2, "data-root.txt")).Trim() == missing,
            "PC-06: existing data-root.txt is never changed silently");

        // User-picked folder on Windows system drive is rejected and asked again until a data drive folder is chosen.
        string settings3 = Path.Combine(work, "s3");
        Directory.CreateDirectory(settings3);
        int pickStep = 0, rejectedCount = 0;
        string pickedRoot = StartupStorage.SelectAndProvisionBulk(
            settings3, @"C:\", Path.Combine(work, "sysfallback"), "S-1-5-21-test", drives,
            tryProvision: p => p.StartsWith(@"F:\", StringComparison.OrdinalIgnoreCase),
            chooseFolder: () => ++pickStep == 1 ? @"C:\BadChoice" : @"F:\PickedData",
            notifyRejectedFolder: _ => rejectedCount++);
        check(rejectedCount == 1 && pickedRoot.Equals(@"F:\PickedData", StringComparison.OrdinalIgnoreCase)
              && File.ReadAllText(Path.Combine(settings3, "data-root.txt")).Trim() == pickedRoot,
            "PC-06: picked folder on system drive is rejected and asked again");
    }

    // PC-07: empty location.txt, damaged settings.txt recovery with defaults, and hidden-start retry up to 60s.
    static void CheckPc07(string root, Action<bool, string> check)
    {
        string work = Path.Combine(root, "pc07");
        Directory.CreateDirectory(work);
        string loc = Path.Combine(work, "location.txt");
        File.WriteAllText(loc, "   ");
        bool emptyLocFailed = false;
        try { StartupStorage.ReadLocationPointer(loc, work); }
        catch (IOException) { emptyLocFailed = true; }

        // Damaged settings.txt offers UseDefaults, backs up to .bad, and startup succeeds.
        string badSettings = Path.Combine(work, "settings.txt");
        File.WriteAllBytes(badSettings, [0, 1, 2, 3]);
        bool offeredDefaults = false;
        bool recovered = StartupStorage.Initialize(
            hidden: false,
            askRecovery: (_, canUseDefaults) => { offeredDefaults = canUseDefaults; return StartupRecoveryChoice.UseDefaults; },
            waitMs: _ => { },
            loadAndPrepare: () => { _ = StartupStorage.ReadSettingsLines(badSettings); });
        check(emptyLocFailed && offeredDefaults && recovered && File.Exists(badSettings + ".bad") && !File.Exists(badSettings),
            "PC-07: damaged settings offers default-settings recovery, backs up to .bad, and starts");

        // Hidden start retries with waitMs for slow-waking drive, then prompts only after max attempts.
        int waits = 0, hiddenPrompts = 0;
        bool woke = StartupStorage.Initialize(
            hidden: true,
            askRecovery: (_, _) => { hiddenPrompts++; return StartupRecoveryChoice.Cancel; },
            waitMs: _ => waits++,
            loadAndPrepare: () => { if (waits < 3) throw new IOException("Drive waking"); });
        check(woke && waits == 3 && hiddenPrompts == 0,
            "PC-07: hidden start retries silently until slow-waking drive responds");

        int failWaits = 0, failPrompts = 0;
        bool gaveUp = StartupStorage.Initialize(
            hidden: true,
            askRecovery: (_, _) => { failPrompts++; return StartupRecoveryChoice.Cancel; },
            waitMs: _ => failWaits++,
            loadAndPrepare: () => throw new IOException("Drive still missing"));
        check(!gaveUp && failWaits == StartupStorage.HiddenRetryMaxAttempts && failPrompts == 1,
            "PC-07: hidden start shows recovery message after 60s of retries");
    }

    // PC-08: portable copy in drive root uses that drive's own Data folder.
    static void CheckPc08(Action<bool, string> check)
    {
        string driveRoot = StartupStorage.ResolvePortableDataDir(@"E:\");
        string subfolder = StartupStorage.ResolvePortableDataDir(@"E:\Tools\Pathweft\");
        check(driveRoot.Equals(@"E:\Data", StringComparison.OrdinalIgnoreCase)
              && subfolder.Equals(@"E:\Tools\Pathweft\Data", StringComparison.OrdinalIgnoreCase),
            "PC-08: portable drive root resolves to E:\\Data regardless of working directory");
    }

    // PC-09: Copy from StartAllBack does nothing and keeps startmenu.txt byte-for-byte when StartAllBack key is absent.
    static void CheckPc09(string root, Action<bool, string> check)
    {
        const string testKey = @"Software\Pathweft\Tests\PC09-Absent";
        Registry.CurrentUser.DeleteSubKeyTree(testKey, throwOnMissingSubKey: false);
        bool hasAbsent = StartMenuSettings.HasStartAllBackSettings(testKey, includeCustomFolders: false);
        bool copiedAbsent = StartMenuSettings.CopyFromStartAllBack(testKey, testKey, includeCustomFolders: false);
        check(!hasAbsent && !copiedAbsent,
            "PC-09: Copy from StartAllBack is not offered and does nothing when StartAllBack settings are absent");
    }

    // Minimal in-memory IRemoteFileSystem fake for PC-01.
    sealed class FakeRemoteFs : IRemoteFileSystem
    {
        readonly Dictionary<string, (bool IsDir, string Content, bool FailDownload, bool FailList, bool UnknownSize, string MutateOnDownload, DateTime Modified)> items;
        readonly Dictionary<string, int> listCounts = new(StringComparer.Ordinal);
        readonly Dictionary<string, RemoteItem> secondListInject = new(StringComparer.Ordinal);
        public RemoteConnection Connection { get; }
        internal bool AnyRecursiveDelete { get; private set; }
        string cutShort;

        internal FakeRemoteFs(string id = "pc01-fake", string host = "127.0.0.1", bool ignoresCase = false)
        {
            items = new(ignoresCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            Connection = new() { Id = id, Kind = "sftp", Host = host, Port = 22, User = "test" };
        }

        internal int ListCount(string path) => listCounts.GetValueOrDefault(RemotePath.Normalize(path));

        internal void AddDir(string path, bool failList = false) => items[path] = (true, null, false, failList, false, null, DateTime.UtcNow);
        internal void AddFile(string path, string content, bool failDownload = false, bool unknownSize = false, string mutateOnDownload = null, bool shortDownload = false)
        {
            items[path] = (false, content, failDownload, false, unknownSize, mutateOnDownload, DateTime.UtcNow);
            if (shortDownload) cutShort = path;
        }
        internal void InjectOnSecondList(string dir, RemoteItem item) => secondListInject[dir] = item;
        internal bool Has(string path) => items.ContainsKey(path);

        public Task Connect(CancellationToken cancel) => Task.CompletedTask;
        public Task<List<RemoteItem>> List(string path, CancellationToken cancel)
        {
            string norm = RemotePath.Normalize(path);
            if (items.TryGetValue(norm, out var dir) && dir.FailList) throw new IOException("Access denied");
            listCounts[norm] = listCounts.GetValueOrDefault(norm) + 1;
            if (listCounts[norm] >= 2 && secondListInject.TryGetValue(norm, out var extra))
                items[extra.Path] = (extra.IsDir, "late", false, false, false, null, DateTime.UtcNow);

            var result = new List<RemoteItem>();
            foreach (var (k, v) in items)
            {
                if (k == norm) continue;
                if (RemotePath.Parent(k) == norm)
                {
                    long sz = v.IsDir ? 0 : v.UnknownSize ? -1 : (v.Content?.Length ?? 0);
                    result.Add(new RemoteItem(RemotePath.Name(k), k, v.IsDir, sz, v.Modified));
                }
            }
            return Task.FromResult(result);
        }
        public Task Download(string remotePath, string localFile, IProgress<long> progress, CancellationToken cancel)
        {
            string norm = RemotePath.Normalize(remotePath);
            if (!items.TryGetValue(norm, out var entry) || entry.FailDownload) throw new IOException("Cannot read remote file");
            File.WriteAllText(localFile, norm == cutShort ? entry.Content[..1] : entry.Content);
            progress?.Report(entry.Content.Length);
            if (entry.MutateOnDownload != null)
                items[norm] = (false, entry.MutateOnDownload, false, false, entry.UnknownSize, null, entry.Modified.AddSeconds(5));
            return Task.CompletedTask;
        }
        public Task Upload(string localFile, string remotePath, bool replace, IProgress<long> progress, CancellationToken cancel)
        {
            string norm = RemotePath.Normalize(remotePath);
            if (!replace && items.ContainsKey(norm)) throw new IOException("Already exists");
            string text = File.ReadAllText(localFile);
            items[norm] = (false, text, false, false, false, null, DateTime.UtcNow);
            progress?.Report(text.Length);
            return Task.CompletedTask;
        }
        public Task CreateFolder(string path, CancellationToken cancel) { items[RemotePath.Normalize(path)] = (true, null, false, false, false, null, DateTime.UtcNow); return Task.CompletedTask; }
        public Task Delete(string path, bool isDir, bool recursive, CancellationToken cancel)
        {
            if (recursive) AnyRecursiveDelete = true;
            items.Remove(RemotePath.Normalize(path));
            return Task.CompletedTask;
        }
        public Task Move(string from, string to, CancellationToken cancel) => Task.CompletedTask;
        public void Dispose() { }
    }
}
#endif
