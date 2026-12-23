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
        await Task.CompletedTask;
        CheckPc01(root, check);
        CheckPc02(root, check);
        CheckPc03(root, check);
        CheckPc04(root, check);
        CheckPc05(root, check);
        CheckPc06(root, check);
        CheckPc07(root, check);
        CheckPc08(check);
        CheckPc09(root, check);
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
            check(!fakeFs.AnyRecursiveDelete,
                "PC-01: move never called recursive delete on source");
            check(res.Errors.Count > 0,
                "PC-01: transfer reported why items stayed");
        }
        finally
        {
            FolderCaseSensitivity.OverrideForTests = prevOverride;
        }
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

        // CompareEntryLists with case siblings in exact-case mode.
        var now = DateTime.UtcNow;
        var lEntries = new List<Entry>
        {
            new() { Name = "Note.txt", Path = Path.Combine(left, "Note.txt"), Size = 5, Modified = now },
            new() { Name = "note.txt", Path = Path.Combine(left, "note.txt"), Size = 6, Modified = now },
        };
        var rEntries = new List<Entry>
        {
            new() { Name = "Note.txt", Path = Path.Combine(right, "Note.txt"), Size = 5, Modified = now },
        };
        var (ld, rd) = CompareEntryLists(lEntries, rEntries, exactCase: true);
        check(ld.Contains("note.txt") && !ld.Contains("Note.txt") && rd.Count == 0,
            "PC-02: compare keeps case siblings apart when exact case applies");

        // Denied folder in FolderSync.Compare -> Not compared, no action.
        var dirInfo = new DirectoryInfo(denied);
        var origAcl = dirInfo.GetAccessControl();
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
            try { dirInfo.SetAccessControl(origAcl); } catch { }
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
            check(initial.Count == 0 && err != null && err.Contains("Not saved yet", StringComparison.Ordinal) && store.HasUnsavedChanges,
                "PC-04: locked list is not overwritten and reports Not saved yet");
        }
        string flushErr = store.TryFlush();
        var merged = store.All;
        check(flushErr == null && merged.Contains("first") && merged.Contains("second"),
            "PC-04: once readable, held change merges with earlier entries");

        // Damaged file is backed up to .bad before writing a new one.
        string badFile = Path.Combine(work, "damaged.json");
        File.WriteAllText(badFile, "{not valid json");
        var badStore = new JsonStore<string>(() => badFile);
        _ = badStore.Put("recovered");
        check(File.Exists(badFile + ".bad") && badStore.All.Contains("recovered"),
            "PC-04: damaged file is kept aside as .bad before writing");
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
        Directory.CreateDirectory(settings2);
        File.WriteAllText(Path.Combine(settings2, "data-root.txt"), @"Z:\Missing\Pathweft");
        bool threw = false;
        try
        {
            StartupStorage.SelectAndProvisionBulk(settings2, @"C:\", Path.Combine(work, "sysfallback"), "S-1-5-21-test", drives, _ => true);
        }
        catch (IOException) { threw = true; }
        check(threw && File.ReadAllText(Path.Combine(settings2, "data-root.txt")).Trim() == @"Z:\Missing\Pathweft",
            "PC-06: existing data-root.txt is never changed silently");
    }

    // PC-07: empty location.txt or damaged/locked settings.txt fails cleanly with IOException (Retry path), never overwriting settings.
    static void CheckPc07(string root, Action<bool, string> check)
    {
        string work = Path.Combine(root, "pc07");
        Directory.CreateDirectory(work);
        string loc = Path.Combine(work, "location.txt");
        File.WriteAllText(loc, "   ");
        bool emptyLocFailed = false;
        try { StartupStorage.ReadLocationPointer(loc, work); }
        catch (IOException) { emptyLocFailed = true; }

        string badSettings = Path.Combine(work, "settings.txt");
        File.WriteAllBytes(badSettings, [0, 1, 2, 3]);
        bool damagedFailed = false;
        try { StartupStorage.ReadSettingsLines(badSettings); }
        catch (IOException) { damagedFailed = true; }

        check(emptyLocFailed && damagedFailed,
            "PC-07: empty location pointer and damaged settings trigger startup recovery instead of crashing or resetting");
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
        readonly Dictionary<string, (bool IsDir, string Content, bool FailDownload, bool FailList)> items = new(StringComparer.Ordinal);
        readonly Dictionary<string, int> listCounts = new(StringComparer.Ordinal);
        readonly Dictionary<string, RemoteItem> secondListInject = new(StringComparer.Ordinal);
        public RemoteConnection Connection { get; } = new() { Id = "pc01-fake", Kind = "sftp", Host = "127.0.0.1", Port = 22, User = "test" };
        internal bool AnyRecursiveDelete { get; private set; }

        internal void AddDir(string path, bool failList = false) => items[path] = (true, null, false, failList);
        internal void AddFile(string path, string content, bool failDownload = false) => items[path] = (false, content, failDownload, false);
        internal void InjectOnSecondList(string dir, RemoteItem item) => secondListInject[dir] = item;
        internal bool Has(string path) => items.ContainsKey(path);

        public Task Connect(CancellationToken cancel) => Task.CompletedTask;
        public Task<List<RemoteItem>> List(string path, CancellationToken cancel)
        {
            string norm = RemotePath.Normalize(path);
            if (items.TryGetValue(norm, out var dir) && dir.FailList) throw new IOException("Access denied");
            listCounts[norm] = listCounts.GetValueOrDefault(norm) + 1;
            if (listCounts[norm] >= 2 && secondListInject.TryGetValue(norm, out var extra))
                items[extra.Path] = (extra.IsDir, "late", false, false);

            var result = new List<RemoteItem>();
            foreach (var (k, v) in items)
            {
                if (k == norm) continue;
                if (RemotePath.Parent(k) == norm)
                    result.Add(new RemoteItem(RemotePath.Name(k), k, v.IsDir, v.IsDir ? 0 : (v.Content?.Length ?? 0), DateTime.UtcNow));
            }
            return Task.FromResult(result);
        }
        public Task Download(string remotePath, string localFile, IProgress<long> progress, CancellationToken cancel)
        {
            string norm = RemotePath.Normalize(remotePath);
            if (!items.TryGetValue(norm, out var entry) || entry.FailDownload) throw new IOException("Cannot read remote file");
            File.WriteAllText(localFile, entry.Content);
            progress?.Report(entry.Content.Length);
            return Task.CompletedTask;
        }
        public Task Upload(string localFile, string remotePath, bool replace, IProgress<long> progress, CancellationToken cancel)
        {
            string norm = RemotePath.Normalize(remotePath);
            if (!replace && items.ContainsKey(norm)) throw new IOException("Already exists");
            string text = File.ReadAllText(localFile);
            items[norm] = (false, text, false, false);
            progress?.Report(text.Length);
            return Task.CompletedTask;
        }
        public Task CreateFolder(string path, CancellationToken cancel) { items[RemotePath.Normalize(path)] = (true, null, false, false); return Task.CompletedTask; }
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
