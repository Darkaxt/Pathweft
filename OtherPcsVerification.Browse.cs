#if DEBUG
using System.Diagnostics;
using System.IO;
using System.IO.Compression;

namespace FileExplorer;

// CORE-50, CORE-51 and ARCHIVE-16: a drive that answers slowly, a Google Drive whose files carry no mark, and Ctrl+C in an archive.
public partial class MainWindow
{
    async Task CheckBrowsingWaitsAsync(string root, Action<bool, string> check)
    {
        string place = Directory.CreateDirectory(Path.Combine(root, "waits")).FullName;
        string slow = Directory.CreateDirectory(Path.Combine(place, "slow")).FullName, start = Directory.CreateDirectory(Path.Combine(place, "start")).FullName;
        File.WriteAllText(Path.Combine(slow, "one.txt"), "same");
        File.WriteAllText(Path.Combine(slow, "two.txt"), "same");
        bool editor = Settings.InternalEditor;
        try
        {
            // The 3D viewer's list of types is the engine's own.
            {
                var known = Preview.F3dViewer.SupportedExtensions.Where(e => e != ".blend").ToHashSet(StringComparer.OrdinalIgnoreCase);
                var engine = await Task.Run(Preview.F3dViewer.ExtensionsOfEngine);
                check(known.SetEquals(engine), "CORE-50: the known 3D file types are the engine's own: only here " + string.Join(" ", known.Except(engine)) + "; only there " + string.Join(" ", engine.Except(known)));
            }

            // Every question about the path takes 1.2 s: the window goes on, and all of it arrives.
            await S1Verification.Navigate(Left, start);
            BrowsedPath.SlowForVerification = () => Thread.Sleep(1200);
            var clock = Stopwatch.StartNew();
            Left.Navigate(slow);
            long held = clock.ElapsedMilliseconds;
            check(held < 900 && Left.Dir == slow, $"CORE-50: opening a folder on a drive that takes 1.2 s for each answer holds the window {held} ms");
            check(await Until(() => Left.Listed && Left.Items.Count(e => !e.IsDir) == 2), "CORE-50: its files are listed");
            await Task.Delay(1500);
            BrowsedPath.SlowForVerification = null;
            File.WriteAllText(Path.Combine(slow, "three.txt"), "later");
            check(await Until(() => Left.Items.Any(e => e.Name == "three.txt"), 12), "CORE-50: the watch that came late is in force: a new file appears by itself");

            // Opening a file: the row says so meanwhile, a second double-click does not open it twice.
            Settings.InternalEditor = false;
            var opened = new List<string>();
            Left.ExternalOpenForVerification = info => opened.Add(info.FileName);
            Left.List.SelectedItem = Left.Items.Single(e => e.Name == "one.txt");
            var row = (Entry)Left.List.SelectedItem;
            BrowsedPath.SlowForVerification = () => Thread.Sleep(1200);
            clock.Restart();
            Left.OpenSelected();
            held = clock.ElapsedMilliseconds;
            string said = row.Message;
            Left.OpenSelected();
            check(held < 600 && said == "Opening…", $"CORE-50: opening a file there holds the window {held} ms and the row says: {said}");
            check(await Until(() => opened.Count > 0) && row.Message == "", "CORE-50: the file then opens and the note goes");
            await Task.Delay(1500);
            check(opened.Count == 1, $"CORE-50: two double-clicks while waiting open it once ({opened.Count})");
            BrowsedPath.SlowForVerification = null;

            // A folder shortcut answered late does not pull a pane back that went elsewhere meanwhile.
            string target = Directory.CreateDirectory(Path.Combine(place, "target")).FullName, link = Path.Combine(slow, "to-target.lnk");
            SaveShortcut(link, target, target);
            Left.Refresh(force: true);
            if (await Until(() => Left.Items.Any(e => e.Name == "to-target.lnk")))
            {
                Left.List.SelectedItem = Left.Items.Single(e => e.Name == "to-target.lnk");
                BrowsedPath.SlowForVerification = () => Thread.Sleep(900);
                Left.OpenSelected();
                BrowsedPath.SlowForVerification = null;
                Left.Navigate(start);
                await Task.Delay(1600);
                check(Left.Dir == start, "CORE-50: a folder shortcut that answers late leaves a pane alone that has moved on");
                await S1Verification.Navigate(Left, slow);
            }
            else check(false, "CORE-50: the shortcut fixture is listed");

            // A folder that went missing on a drive that was slow to say so: its parent is shown, as before.
            string gone = Path.Combine(slow, "gone", "deeper");
            BrowsedPath.SlowForVerification = () => Thread.Sleep(700);
            Left.Navigate(gone);
            check(await Until(() => Left.Dir == slow && Left.Listed), "CORE-50: a missing folder on a slow drive ends at the nearest one that exists: " + (Left.Dir == slow));
            BrowsedPath.SlowForVerification = null;

            // Rename all: names are asked together on a worker, and Rename waits for the answer.
            {
                string many = Directory.CreateDirectory(Path.Combine(place, "many")).FullName;
                foreach (string name in new[] { "a.txt", "b.txt", "taken-b.txt" }) File.WriteAllText(Path.Combine(many, name), name);
                await S1Verification.Navigate(Left, many);
                var two = Left.Items.Where(e => e.Name is "a.txt" or "b.txt").ToList();
                BrowsedPath.SlowForVerification = () => Thread.Sleep(900);
                MultiRenameDialog.VerificationAnswer = d => { d.NameBox.Text = "taken-[N]"; return true; };
                var plan = MultiRenameDialog.Ask(this, two);
                BrowsedPath.SlowForVerification = null; MultiRenameDialog.VerificationAnswer = null;
                check(MultiRenameDialog.VerificationWaited && plan == null && MultiRenameDialog.VerificationLast.Problem.Contains("already exists"),
                    "CORE-50: Rename all on a slow drive waits for its answer and still refuses a name that exists: " + MultiRenameDialog.VerificationLast.Problem);

                // Renaming one file: the window goes on, the new name and its Undo arrive.
                var one = Left.Items.Single(e => e.Name == "a.txt");
                BrowsedPath.SlowForVerification = () => Thread.Sleep(900);
                clock.Restart();
                RenameCommitted(Left, one, "renamed.txt");
                held = clock.ElapsedMilliseconds;
                BrowsedPath.SlowForVerification = null;
                check(held < 600, $"CORE-50: renaming a file there holds the window {held} ms");
                check(await Until(() => File.Exists(Path.Combine(many, "renamed.txt")) && undo.LastOrDefault()?.What == "rename to renamed.txt"), "CORE-50: the rename is done and can be undone");
                Undo(undo.Last()); await undoCompletion;
                check(File.Exists(Path.Combine(many, "a.txt")) && !File.Exists(Path.Combine(many, "renamed.txt")), "CORE-50: Undo puts the name back");
                await S1Verification.Navigate(Left, slow);
            }

            // Google Drive: no file is marked as online, so none is read unasked.
            CloudVolumes.GoogleDrivesForVerification(Path.GetPathRoot(place));
            var file = Left.Items.First(e => e.Name == "one.txt");
            long reads = HashCache.Reads;
            var unasked = HashCache.OfFile(file.Path, ["SHA-256"], CancellationToken.None);
            var content = DuplicatesWindow.Find([slow], true, false, null, CancellationToken.None);
            var named = DuplicatesWindow.Find([place], true, false, null, CancellationToken.None, DuplicatesWindow.Match.NameAndSize);
            check(PaneView.HashSkipReason(file) == "Online-only" && unasked.GetValueOrDefault("SHA-256") == null && HashCache.Reads == reads && content.Count == 0,
                $"CORE-51: on Google Drive neither a hash column nor the duplicate finder reads a file by itself ({PaneView.HashSkipReason(file)}, {HashCache.Reads - reads} reads, {content.Count} groups)");
            check(HashCache.OfFile(file.Path, ["SHA-256"], CancellationToken.None, recall: true).GetValueOrDefault("SHA-256") is { Length: 64 } && named != null, "CORE-51: a hash asked for is still calculated");

            // The right-click menu there: other programs answer on their own thread, late ones in a submenu.
            var release = new ManualResetEventSlim();
            int ran = 0, menuThread = 0;
            ShellMenu.LoadForVerification = () =>
            {
                release.Wait(10_000);
                var answer = new ShellMenu.Extensions();
                answer.Others.Add(new ShellMenu.Node("From another program", null, null, null, () => { menuThread = Environment.CurrentManagedThreadId; ran++; }));
                return answer;
            };
            clock.Restart();
            using (var menu = ShellMenu.LoadExtensions(this, [file.Path]))
            {
                held = clock.ElapsedMilliseconds;
                var late = menu.Others.Single();
                bool empty = late.Fill?.Invoke().Count == 0;
                release.Set();
                IReadOnlyList<ShellMenu.Node> nodes = null;
                bool came = await Until(() => (nodes = late.Fill()).Count == 1);
                nodes?.FirstOrDefault()?.Run();
                check(held < 1600 && late.Waiting != null && empty && came && await Until(() => ran == 1) && menuThread != Environment.CurrentManagedThreadId,
                    $"CORE-50: a program that does not answer holds the menu {held} ms; its commands follow and run on their own thread");
            }

            // Ctrl+C in an archive: a clipboard watcher's request while Pathweft is in front unpacks nothing. No clipboard is opened here,
            // so the files prepared for the second request reach none.
            string zip = Path.Combine(place, "fixture.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            using (var text = new StreamWriter(archive.CreateEntry("inside.txt").Open())) text.Write("inside");
            int Copies() => Directory.Exists(ArchiveContent.Root) ? Directory.GetDirectories(ArchiveContent.Root).Length : 0;
            int before = Copies(), transfers = jobs.Count;
            pendingArchiveExport = ([zip + @"\inside.txt"], GetClipboardSequenceNumber());
            PathweftInFrontForVerification = true;
            RenderArchiveFiles();
            check(Copies() == before && jobs.Count == transfers && pendingArchiveExport != null, "ARCHIVE-16: a program that reads the clipboard after Ctrl+C in an archive starts no transfer, and the files stay offered");
            PathweftInFrontForVerification = false;
            RenderArchiveFiles();
            check(Copies() == before + 1, "ARCHIVE-16: a paste into another program still gets the files");
        }
        finally
        {
            BrowsedPath.SlowForVerification = null; ShellMenu.LoadForVerification = null; PathweftInFrontForVerification = null; pendingArchiveExport = null;
            Left.ExternalOpenForVerification = null; Settings.InternalEditor = editor; CloudVolumes.GoogleDrivesForVerification(null);
        }

        static async Task<bool> Until(Func<bool> done, int seconds = 8)
        {
            for (int i = 0; i < seconds * 10; i++) { if (done()) return true; await Task.Delay(100); }
            return done();
        }
    }
}
#endif
