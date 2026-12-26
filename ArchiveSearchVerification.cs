#if DEBUG
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FileExplorer.Search;

namespace FileExplorer;

// ARCS-03..08: the worker, Settings, the search box and the actions on what was found, against a made-up index service.
public partial class MainWindow
{
    sealed class FakeArchive
    {
        internal long Id; internal string Path, Lease, Outcome, Error; internal ContentStamp Stamp;
        internal bool Refuse, Done; internal int Begun, Batches, Version; internal readonly List<JsonObject> Entries = new();
    }
    /// The archive half of a protocol-3 service: it hands out what it holds and keeps what is sent.
    sealed class FakeArchiveService
    {
        internal readonly object Gate = new();
        internal int Protocol = 3;
        internal readonly List<FakeArchive> Archives = new();
        internal readonly Dictionary<string, bool> Scopes = new(StringComparer.OrdinalIgnoreCase); // root, paused
        internal string LocalRoot; internal JsonObject LastQuery; internal Func<JsonObject, JsonArray> Hits = _ => new();
        internal string RefuseScope; internal Action<FakeArchive> AfterPut;
        static bool Due(FakeArchive a, JsonObject request) => a.Done ? a.Outcome is "partial" or "unreadable" && a.Version < (int?)request["version"] : a.Lease == null;
        internal string Broken; // what the worker did against the protocol
        static JsonObject Ok() => new() { ["ok"] = true };
        static JsonObject No(string error) => new() { ["ok"] = false, ["error"] = error };

        internal JsonObject Reply(JsonObject request)
        {
            lock (Gate)
            {
                string op = (string)request["op"];
                if (op.StartsWith("archive_", StringComparison.Ordinal) && Protocol < 3) { Broken ??= "asked an older service " + op; return No("bad request: unknown variant"); }
                switch (op)
                {
                    case "status":
                        return new() { ["ok"] = true, ["status"] = new JsonObject { ["version"] = "0.3.0", ["protocol"] = Protocol, ["stores"] = new JsonArray(
                            new JsonObject { ["name"] = LocalRoot, ["kind"] = "ntfs", ["state"] = "ready", ["items"] = 10 },
                            new JsonObject { ["name"] = @"\\server\share", ["kind"] = "folder", ["state"] = "ready", ["items"] = 10 }) } };
                    case "content_scopes": return new() { ["ok"] = true, ["scopes"] = new JsonArray() };
                    case "content_status": return new() { ["ok"] = true, ["content"] = new JsonObject { ["scopes"] = new JsonArray(), ["store_bytes"] = 0, ["waiting"] = 0 } };
                    case "content_next": return new() { ["ok"] = true, ["files"] = new JsonArray() };
                    case "content_state": return new() { ["ok"] = true, ["files"] = new JsonArray() };
                    case "archive_scope_pause":
                        if (RefuseScope != null) return No(RefuseScope);
                        Scopes[(string)request["path"]] = (bool)request["paused"]; return Ok();
                    case "archive_status": return Status(request);
                    case "archive_next":
                        var next = Scopes.Count == 0 ? null : Archives.FirstOrDefault(a => Due(a, request));
                        if (next == null) return new() { ["ok"] = true, ["archives"] = new JsonArray() };
                        next.Done = false; next.Lease = Guid.NewGuid().ToString("N");
                        return new() { ["ok"] = true, ["archives"] = new JsonArray(new JsonObject { ["id"] = next.Id, ["lease"] = next.Lease, ["path"] = next.Path, ["size"] = next.Stamp.Size, ["modified"] = next.Stamp.Modified, ["cloud"] = false }) };
                    case "query":
                        LastQuery = (JsonObject)request.DeepClone();
                        var hits = Hits(request);
                        return new() { ["ok"] = true, ["total"] = hits.Count, ["hits"] = hits };
                    case "archive_begin" or "archive_put" or "archive_commit": return Listing(op, request);
                    default: return No("bad request: unknown variant `" + op + "`");
                }
            }
        }
        JsonObject Listing(string op, JsonObject request)
        {
            var archive = Archives.FirstOrDefault(a => a.Id == (long)request["id"]);
            if (archive == null || archive.Lease != (string)request["lease"] || archive.Done) { Broken ??= op + " without its lease"; return No("the lease has ended"); }
            if (archive.Refuse) return No("the lease on archive has ended");
            if (op == "archive_begin")
            {
                archive.Begun++; archive.Version = (int)request["version"]; archive.Entries.Clear(); archive.Batches = 0;
                return new() { ["ok"] = true, ["limits"] = new JsonObject { ["entries"] = 200_000, ["path_bytes"] = 64L << 20, ["batch"] = 100, ["path_chars"] = 32_767 } };
            }
            if (op == "archive_put")
            {
                var entries = request["entries"].AsArray();
                if ((int)request["seq"] != archive.Batches++ || entries.Count is 0 or > 100) Broken ??= "a batch out of order or too large";
                foreach (var entry in entries) archive.Entries.Add((JsonObject)entry.DeepClone());
                AfterPut?.Invoke(archive);
                return new() { ["ok"] = true, ["entries"] = archive.Entries.Count };
            }
            if ((int)request["batches"] != archive.Batches) Broken ??= "a wrong number of batches";
            archive.Done = true; archive.Outcome = (string)request["outcome"]; archive.Error = (string)request["error"];
            return new() { ["ok"] = true, ["state"] = "current" };
        }
        JsonObject Status(JsonObject request) => new()
        {
            ["ok"] = true,
            ["archives"] = new JsonObject
            {
                ["scopes"] = new JsonArray(Scopes.Select(s => (JsonNode)new JsonObject
                {
                    ["path"] = s.Key, ["archives"] = Archives.Count, ["pending"] = Archives.Count(a => !a.Done), ["current"] = Archives.Count(a => a.Done), ["stale"] = 0, ["online_only"] = 0, ["unavailable"] = 0,
                    ["entries"] = Archives.Sum(a => a.Entries.Count), ["paused"] = s.Value, ["reconciled"] = 133700000000000000L, ["error"] = null,
                }).ToArray()),
                ["outcomes"] = new JsonObject(Archives.Where(a => a.Done).GroupBy(a => a.Outcome).Select(g => KeyValuePair.Create(g.Key, (JsonNode)g.Count()))),
                ["store_bytes"] = 2L << 20, ["waiting"] = Scopes.Count == 0 ? 0 : Archives.Count(a => Due(a, request)),
            },
        };
    }

    static async Task<bool> ArchiveUntil(Func<bool> condition, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition()) { if (DateTime.UtcNow > end) return false; await Task.Delay(50); }
        return true;
    }

    async Task VerifyArchiveSearching(string root, Action<bool, string> check)
    {
        string At(string name) => Path.Combine(root, name);
        MakeZip(At("many.zip"), Enumerable.Range(0, 250).Select(i => ($"f{i:000}.txt", ArchiveText("file " + i))).ToArray());
        File.WriteAllBytes(At("damaged.rar"), ArchiveText("this is no archive at all"));
        MakeZip(At("comic.cbz"), ("page1.txt", ArchiveText("page one")));
        // older than the two seconds a file must have been still
        foreach (string file in Directory.GetFiles(root)) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
        string drive = Path.GetPathRoot(root);
        var service = new FakeArchiveService { LocalRoot = drive.TrimEnd('\\'), Protocol = 2 };
        long id = 1;
        foreach (string name in new[] { "damaged.rar", "refused.zip", "many.zip", "hidden.7z", "five.rar" })
        {
            if (name == "refused.zip") File.Copy(At("many.zip"), At(name));
            var info = new FileInfo(At(name));
            service.Archives.Add(new() { Id = id++, Path = info.FullName, Stamp = new(info.Length, info.LastWriteTimeUtc.ToFileTimeUtc()), Refuse = name == "refused.zip" });
        }
        using var fake = new FakeIndexService { Reply = service.Reply };
        bool editor = Settings.InternalEditor;
        ContentIndexing.ResetForVerification();
        IndexedSearch.ServiceOverride = new IndexServiceClient(fake.Name);
        try
        {
            await VerifyArchiveSettings(root, drive, service, check);
            Settings.InternalEditor = false;
            await EveryPart(check, c => VerifyArchiveHits(root, service, c), c => VerifyArchiveTool(root, service, c));
            check(service.Broken == null, "ARCS-03: every request followed the service's protocol: " + service.Broken);
        }
        finally
        {
            Settings.InternalEditor = editor; ArchiveConsumerForVerification = null;
            await S1Verification.Navigate(Left, root); Left.MatchArchives.IsChecked = false; Left.VerificationSearchScope = null;
            ContentIndexing.ResetForVerification();
            IndexedSearch.ServiceOverride = null;
        }
    }

    // ARCS-03, ARCS-04, ARCS-08: Settings, and the real worker process reading what the service queued.
    async Task VerifyArchiveSettings(string root, string drive, FakeArchiveService service, Action<bool, string> check)
    {
        await ContentIndexing.Check();
        var settings = new SettingsWindow(this);
        try
        {
            settings.ShowPage(SettingsWindow.SettingsPage.Index); settings.Show();
            await ArchiveUntil(() => settings.Body.IsVisible, 5);
            await settings.RefreshIndex();
            check(settings.ArchivePanel.Visibility == Visibility.Collapsed && !ArchiveIndexing.Available && Left.MatchArchives.Visibility == Visibility.Collapsed && service.Broken == null,
                "ARCS-08: with an older index service neither Settings nor the search box shows archives, and it is asked nothing: " + service.Broken);

            lock (service.Gate) service.Protocol = 3;
            await ContentIndexing.Check(); await settings.RefreshIndex();
            check(settings.ArchivePanel.Visibility == Visibility.Collapsed && settings.ArchiveRowsForVerification.Length == 0 && Left.MatchArchives.Visibility == Visibility.Collapsed && ContentIndexing.WorkerForVerification == null,
                "ARCS-04: with no local drive in the index nothing is shown and nothing is read: " + string.Join(" || ", settings.ArchiveRowsForVerification));
            lock (service.Gate) service.Scopes[drive] = false; // the service follows its name index
            await ContentIndexing.Check(); await settings.RefreshIndex();
            var pause = settings.ArchivePauseForVerification(drive);
            check(settings.ArchivePanel.Visibility == Visibility.Visible && settings.ArchiveRowsForVerification.Length == 1 && pause != null, "ARCS-04: every drive the service follows has a row, with nothing to switch on: " + string.Join(" || ", settings.ArchiveRowsForVerification));
            var process = await ArchiveUntil(() => ContentIndexing.WorkerForVerification != null, 10) ? ContentIndexing.WorkerForVerification : null;
            bool exited = process != null && await Task.WhenAny(process.WaitForExitAsync(), Task.Delay(60_000)) != null && process.HasExited;
            var by = service.Archives.ToDictionary(a => Path.GetFileName(a.Path));
            check(exited && process.ExitCode == 0 && by["many.zip"] is { Outcome: "complete", Batches: 3, Entries.Count: 250 } && by["five.rar"] is { Outcome: "complete", Entries.Count: 4 }
                && by["hidden.7z"] is { Outcome: "names_encrypted", Batches: 0 } && by["damaged.rar"] is { Outcome: "unreadable", Batches: 0, Error.Length: > 0 } && !by["refused.zip"].Done,
                "ARCS-03: the worker lists every archive in batches, reports what it cannot read, passes over a refused one and ends by itself: " + string.Join(", ", service.Archives.Select(a => Path.GetFileName(a.Path) + " " + a.Outcome + " " + a.Entries.Count)));
            var sent = by["five.rar"].Entries[1];
            check((string)sent["stored"] == "in/été.txt" && (string)sent["sum"]["algo"] == "crc32" && sent["zone"] == null && sent["flags"] == null && by["five.rar"].Entries[0]["sum"] == null && (string)by["many.zip"].Entries[0]["zone"] == "local",
                "ARCS-01: what is missing is left out of the request: " + sent.ToJsonString());

            await settings.RefreshIndex();
            string row = settings.ArchiveRowsForVerification.Single();
            var chips = ((IEnumerable<SettingsWindow.ServiceChip>)settings.ArchiveChips.ItemsSource).Select(c => c.Text).ToArray();
            check(row.Contains(" | 4 of 5 archives read") && row.Contains("254 files inside") && row.EndsWith("Pause") && chips.SequenceEqual(["1 with hidden names", "1 could not be read"]) && ReferenceEquals(settings.ArchivePauseForVerification(drive), pause),
                "ARCS-04: the row shows the progress and what could not be read: " + row + " / " + string.Join(", ", chips));
            settings.ArchivePanel.BringIntoView(); settings.UpdateLayout();
            await S1Verification.Snapshot(settings, root, "archives-settings");
            lock (service.Gate) service.RefuseScope = "the store could not be opened";
            pause.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await ArchiveUntil(() => settings.IndexActionStatus.Text == "the store could not be opened", 10);
            check(settings.IndexActionStatus.Text == "the store could not be opened" && settings.ArchiveRowsForVerification.Single().EndsWith("Pause"), "ARCS-04: a pause the service refuses says why: " + settings.IndexActionStatus.Text);
            lock (service.Gate) service.RefuseScope = null;
            settings.ArchivePauseForVerification(drive).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await ArchiveUntil(() => settings.ArchiveRowsForVerification.Single().Contains("Paused") && settings.IndexActionStatus.Text.StartsWith("Paused"), 10);
            check(service.Scopes[drive] && settings.ArchiveRowsForVerification.Single().EndsWith("Resume"), "ARCS-04: Pause stops the reading and offers Resume: " + settings.ArchiveRowsForVerification.Single());
            check(Left.MatchArchives.Visibility == Visibility.Visible, "ARCS-05: the search box offers archives once a drive's archives are followed");
            settings.ArchivePauseForVerification(drive).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await ArchiveUntil(() => settings.ArchiveRowsForVerification.Single().EndsWith("Pause"), 10);
            check(!service.Scopes[drive], "ARCS-04: Resume reads on");
        }
        finally { settings.Close(); }
    }

    static JsonObject ArchiveHit(string archive, string stored, long index, byte[] data, bool folder = false) => new()
    {
        ["path"] = archive + "\\" + stored.TrimEnd('/').Replace('/', '\\'), ["visible"] = true, ["folder"] = folder, ["size"] = folder ? -1 : data.Length, ["modified"] = folder ? 0L : 133700000000000000L, ["attributes"] = 0,
        ["archive"] = new JsonObject { ["id"] = 1, ["path"] = archive, ["stored"] = stored, ["index"] = index, ["zone"] = "local", ["flags"] = new JsonArray(), ["sum"] = folder ? null : new JsonObject { ["algo"] = "crc32", ["value"] = Crc(data) } },
    };

    // ARCS-05, ARCS-06: searching, and every action on a result.
    async Task VerifyArchiveHits(string root, FakeArchiveService service, Action<bool, string> check)
    {
        string At(string name) => Path.Combine(root, name);
        byte[] report = ArchiveText("needle report"), other = ArchiveText("needle second");
        MakeZip(At("found.zip"), ("docs/", null), ("docs/needle.txt", report));
        MakeZip(At("double.zip"), ("docs/twice.txt", report), ("docs/twice.txt", other));
        MakeZip(At("gone.zip"), ("needle.txt", report)); string gone = At("gone.zip"); File.Delete(gone);
        File.WriteAllText(At("needle-disk.txt"), "on the disk");
        string target = At("target"); Directory.CreateDirectory(target);
        service.Hits = request =>
        {
            var hits = new JsonArray();
            string asked = (string)request["archives"];
            if (asked != "only") hits.Add(new JsonObject { ["path"] = At("needle-disk.txt"), ["visible"] = true, ["folder"] = false, ["size"] = 11, ["modified"] = 133700000000000000L, ["attributes"] = 32 });
            if (asked is not ("only" or "include")) return hits;
            hits.Add(ArchiveHit(At("found.zip"), "docs/needle.txt", 1, report)); hits.Add(ArchiveHit(At("found.zip"), "docs/", 0, null, folder: true));
            hits.Add(ArchiveHit(At("double.zip"), "docs/twice.txt", 0, report)); hits.Add(ArchiveHit(At("double.zip"), "docs/twice.txt", 1, other));
            hits.Add(ArchiveHit(At("comic.cbz"), "page1.txt", 0, ArchiveText("page one"))); hits.Add(ArchiveHit(gone, "needle.txt", 0, report));
            return hits;
        };
        SetSinglePane(false); SetActive(Left);
        await S1Verification.Navigate(Right, target);
        async Task<List<Entry>> Search(string text, bool? archives)
        {
            await S1Verification.Navigate(Left, root);
            Left.MatchArchives.IsChecked = archives; Left.VerificationSearchScope = 0;
            ((TextBox)Left.FindName("FilterBox")).Text = text; Left.Search(text); await Left.SearchCompletion;
            return Left.IndexedResultsForVerification.ToList();
        }
        void Select(params Entry[] entries) { SetActive(Left); Left.ListForVerification.SelectedItems.Clear(); foreach (var entry in entries) Left.ListForVerification.SelectedItems.Add(entry); }

        var found = await Search("needle", false);
        check(service.LastQuery["archives"] == null && found.Count == 1 && !found[0].InArchive, "ARCS-05: with the option off the search asks for files only");
        found = await Search("crc32:" + Crc(report), false);
        check((string)service.LastQuery["archives"] == "include", "ARCS-05: a checksum is searched inside archives by itself");
        found = await Search("needle", null);
        check((string)service.LastQuery["archives"] == "only" && found.Count == 5 && found.All(x => x.InArchive), "ARCS-05: the third state asks only for what is inside archives");
        found = await Search("needle", true);
        var hit = found.FirstOrDefault(x => x.Name == "needle.txt" && x.InArchive); var folder = found.FirstOrDefault(x => x.IsDir); var disk = found.FirstOrDefault(x => !x.InArchive); var page = found.FirstOrDefault(x => x.Name == "page1.txt");
        check((string)service.LastQuery["archives"] == "include" && found.Count == 6 && hit?.Location == At("found.zip") + @"\docs" && hit.Size == report.Length && found.Count(x => x.Name == "twice.txt") == 2 && !found.Any(x => x.Path.StartsWith(gone)),
            "ARCS-05: results inside archives name the archive, two entries of one path are both shown, and one whose archive is gone is not: " + string.Join(", ", found.Select(x => x.Location + "|" + x.Name)));
        await S1Verification.Snapshot(this, root, "archives-search");
        var saved = Left.SearchRequest; await S1Verification.Navigate(Left, root); Left.MatchArchives.IsChecked = false; Left.ApplySearchRequest(saved); await Left.SearchCompletion;
        check(saved.Match.HasFlag(SearchMatchOptions.Archives) && Left.MatchArchives.IsChecked == true && (string)service.LastQuery["archives"] == "include", "ARCS-05: a saved search keeps the option");

        found = await Search("needle", true);
        hit = found.First(x => x.Name == "needle.txt" && x.InArchive); folder = found.First(x => x.IsDir); disk = found.First(x => !x.InArchive); page = found.First(x => x.Name == "page1.txt");
        // the menu, and what is refused: the mixed selection keeps the file on the disk too
        Select(hit); ShowArchiveMenu(out var headers);
        check(new[] { "Open", "Open file location", "Show the archive", "Quick View", "Copy", "Copy to other pane", "Copy details", "Find files with the same checksum" }.All(headers.Contains) && !headers.Any(h => h is "Delete" or "Rename" or "Cut" or "Edit" or "Move to other pane"),
            "ARCS-06: the menu of a result inside an archive holds what works on it: " + string.Join(", ", headers));
        Select(disk, hit); var before = File.ReadAllBytes(At("found.zip"));
        var refusals = new List<string>();
        foreach (Action change in new Action[] { () => Delete(), () => Delete(permanent: true), () => Transfer(true), () => ClipboardPut(cut: true), Rename, EditSelected }) { Status.Text = ""; change(); refusals.Add(Status.Text); }
        check(refusals.All(r => r.Contains("lies inside found.zip")) && File.Exists(At("needle-disk.txt")) && File.ReadAllBytes(At("found.zip")).SequenceEqual(before), "ARCS-06: Delete, Move, Cut, Rename and Edit are refused with a reason, and touch nothing, also for a mixed selection: " + string.Join(" / ", refusals));
        Select(disk, hit); Transfer(false);
        bool copied = await ArchiveUntil(() => File.Exists(Path.Combine(target, "needle.txt")) && File.Exists(Path.Combine(target, "needle-disk.txt")), 20);
        check(copied && File.ReadAllBytes(Path.Combine(target, "needle.txt")).SequenceEqual(report) && File.Exists(At("needle-disk.txt")), "ARCS-06: Copy to the other pane takes the file from the archive and the one beside it: " + lastArchiveJob?.ErrorSummary);

        found = await Search("needle", true); hit = found.First(x => x.HitKey == hit.HitKey); // the finished copy lists the results again
        string opened = null; ArchiveConsumerForVerification = path => { opened = path; return null; };
        Select(hit); Left.OpenSelected();
        await ArchiveUntil(() => opened != null, 15);
        check(opened != null && !opened.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.ReadAllBytes(opened).SequenceEqual(report), "ARCS-06: Enter opens a copy of the file inside the archive: " + hit.Message + (opened == null ? "not opened" : ""));

        // a finished copy or drag lists the results again: the row shown now is the one to choose
        async Task<Entry> SelectShown(Entry entry)
        {
            Entry shown = null;
            if (!await ArchiveUntil(() => (shown = Left.ListForVerification.Items.OfType<Entry>().FirstOrDefault(x => x.HitKey == entry.HitKey)) != null, 15))
                throw new InvalidOperationException("The result is not listed any more: " + entry.Name);
            Select(shown);
            return shown;
        }
        async Task OpenAfterReplacement(string why, bool shouldOpen, params (string Name, byte[] Data)[] entries)
        {
            string replacement = At("replacement.zip");
            MakeZip(replacement, entries); File.Move(replacement, At("found.zip"), overwrite: true);
            opened = null; hit = await SelectShown(hit); Left.OpenSelected();
            await ArchiveUntil(() => opened != null || !string.IsNullOrEmpty(hit.Message), 15);
            check(shouldOpen ? opened != null && File.ReadAllBytes(opened).SequenceEqual(report)
                : opened == null && hit.Message?.Contains("Run the search again") == true, "ARCS-06: " + why);
            // the same result dragged: into Pathweft it takes what the search knew along, another program gets the file or nothing
            hit = await SelectShown(hit);
            var drag = Left.CreateDragData();
            string[] given = (string[])drag.GetData(DataFormats.FileDrop);
            check(ArchiveDragData.Hits(drag) is [{ } carried] && carried == ArchiveHitSnapshot.From(hit)
                && (shouldOpen ? given is [var file] && File.ReadAllBytes(file).SequenceEqual(report) : given.Length == 0), "ARCS-06: dragged, " + why + ": " + given.Length);
            Left.CompleteDrag(DragDropEffects.None);
        }
        await OpenAfterReplacement("a same-size change to the selected member refuses the old hit", false, ("docs/", null),
            ("docs/needle.txt", report.Select(b => (byte)(b ^ 1)).ToArray()));
        await OpenAfterReplacement("a removed member refuses the old hit", false, ("docs/", null), ("docs/else.txt", other));
        await OpenAfterReplacement("an unchanged member still opens when another member changes", true, ("docs/", null), ("docs/needle.txt", report), ("docs/else.txt", other));

        // ARCS-06: outer archive stamp (size + last write time) refuses a replacement even when member metadata matches
        string stampedArchive = At("found.zip");
        var stampedInfo = new FileInfo(stampedArchive);
        var stampedHit = ArchiveHitSnapshot.From(hit) with { ArchiveSize = stampedInfo.Length, ArchiveModified = stampedInfo.LastWriteTimeUtc };
        var stampedFolder = ArchiveHitSnapshot.From(folder) with { ArchiveSize = stampedInfo.Length, ArchiveModified = stampedInfo.LastWriteTimeUtc };
        bool untouchedOk = true;
        try { ArchiveHitSnapshot.RequireCurrent(stampedArchive, [stampedHit, stampedFolder]); }
        catch (IOException) { untouchedOk = false; }
        File.SetLastWriteTimeUtc(stampedArchive, stampedInfo.LastWriteTimeUtc.AddSeconds(5));
        bool fileRefused = false, folderRefused = false;
        try { ArchiveHitSnapshot.RequireCurrent(stampedArchive, [stampedHit]); }
        catch (IOException ex) { fileRefused = ex.Message.Contains("Run the search again", StringComparison.Ordinal); }
        try { ArchiveHitSnapshot.RequireCurrent(stampedArchive, [stampedFolder]); }
        catch (IOException ex) { folderRefused = ex.Message.Contains("Run the search again", StringComparison.Ordinal); }
        check(untouchedOk && fileRefused && folderRefused,
            $"ARCS-06: outer archive stamp allows untouched archive and refuses file and folder hits after a time change ({untouchedOk}, {fileRefused}, {folderRefused})");

        // ARCS-06: a listing made while the archive was being written is of no version of it; an older service sends neither stamp nor mark
        string Refusal(ArchiveHitSnapshot snapshot)
        {
            try { ArchiveHitSnapshot.RequireCurrent(stampedArchive, [snapshot]); return ""; }
            catch (IOException ex) { return ex.Message; }
        }
        var bare = ArchiveHitSnapshot.From(hit) with { ArchiveSize = null, ArchiveModified = null, Unstable = false };
        string unmarked = Refusal(bare), marked = Refusal(bare with { Unstable = true });
        check(unmarked == "" && marked.Contains("Run the search again", StringComparison.Ordinal), $"ARCS-06: a hit marked unstable is refused, one without stamp and mark is compared by its member ({unmarked}; {marked})");

        // the pane opens no archive that holds one path twice, and says so
        opened = null; var twice = await SelectShown(found.First(x => x.Name == "twice.txt")); Left.OpenSelected();
        await ArchiveUntil(() => !string.IsNullOrEmpty(twice.Message) || opened != null, 15);
        check(opened == null && twice.Message?.StartsWith("Could not open archive entry: ") == true, "ARCS-06: a result in an archive the pane cannot open says why: " + twice.Message);

        var same = SameChecksum(hit); Left.VerificationSearchScope = null; Left.ApplySearchRequest(same); await Left.SearchCompletion;
        check(((string)service.LastQuery["query"]).Contains($"crc32:{Crc(report)}") && ((string)service.LastQuery["query"]).Contains("size:" + report.Length) && (string)service.LastQuery["archives"] == "include" && SameChecksum(folder) == null,
            "ARCS-06: the same checksum is searched with the size: " + service.LastQuery["query"]);

        async Task Open(Entry entry, bool location, string expected)
        {
            found = await Search("needle", true); entry = found.First(x => x.HitKey == entry.HitKey); Select(entry);
            if (location) Left.OpenArchiveLocation(entry); else Left.OpenSelected();
            await ArchiveUntil(() => Left.Listed && !Left.InSearch && Left.Dir.Equals(expected, StringComparison.OrdinalIgnoreCase) && Left.ArchiveRoot != null, 15);
        }
        await Open(folder, false, At("found.zip") + @"\docs");
        check(Left.Dir == At("found.zip") + @"\docs" && Left.Items.Any(x => x.Name == "needle.txt"), "ARCS-06: a folder inside an archive opens in place: " + Left.Dir);
        await Open(hit, true, At("found.zip") + @"\docs");
        await ArchiveUntil(() => Left.Selected.Any(x => x.Name == "needle.txt"), 5);
        check(Left.Selected.Count == 1 && Left.Selected[0].Name == "needle.txt", "ARCS-06: Open file location shows the folder inside the archive with the file selected");
        bool comicBefore = PaneView.ArchiveOf(At("comic.cbz")) != null;
        await Open(page, true, At("comic.cbz"));
        check(!comicBefore && Left.Dir == At("comic.cbz") && Left.Items.Any(x => x.Name == "page1.txt"), "ARCS-06: a comic archive is entered from a result inside it, and is no folder before: " + Left.Dir);

        // changed between the search and Enter
        found = await Search("needle", true); Select(found.First(x => x.Name == "page1.txt")); File.Delete(At("comic.cbz")); Left.OpenSelected();
        await ArchiveUntil(() => ((TextBlock)Left.FindName("SearchCoverage")).Text.Contains("unavailable"), 10);
        check(((TextBlock)Left.FindName("SearchCoverage")).Text.Contains("unavailable"), "ARCS-06: an archive removed since the search is said to be unavailable");
    }

    void ShowArchiveMenu(out List<string> headers)
    {
        archiveMenuForVerification = null; captureS4Menu = true;
        try { Left.S4ContextAction(); } finally { captureS4Menu = false; }
        headers = archiveMenuForVerification?.Items.OfType<MenuItem>().Select(i => i.Header as string).ToList() ?? [];
    }

    // ARCS-07: search_files.
    static async Task VerifyArchiveTool(string root, FakeArchiveService service, Action<bool, string> check)
    {
        async Task<JsonNode> Ask(object arguments) => JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(
            await McpTools.Query("search_files", System.Text.Json.JsonSerializer.SerializeToElement(arguments), CancellationToken.None)));
        var hidden = await Ask(new { query = "needle" }); bool files = service.LastQuery["archives"] == null;
        var rows = (await Ask(new { query = "needle", archives = "include" }))["rows"].AsArray();
        var inside = rows.First(r => ((string)r["path"]).EndsWith(@"found.zip\docs\needle.txt")); var gone = rows.First(r => ((string)r["path"]).Contains("gone.zip"));
        check(files && hidden["rows"].AsArray().All(r => r["archive"] == null) && (string)service.LastQuery["archives"] == "include" && (string)inside["archive"]["checksum_type"] == "crc32" && (string)inside["archive"]["path"] == Path.Combine(root, "found.zip")
            && (bool)inside["exists"] && !(bool)gone["exists"], "ARCS-07: search_files gives the archive and checksum when asked, and whether the archive is there: " + inside.ToJsonString());
        await Ask(new { query = "crc32:00000000" });
        string bad = null, old = null; bool byItself = (string)service.LastQuery["archives"] == "include";
        try { await Ask(new { query = "x", archives = "all" }); } catch (ArgumentException error) { bad = error.Message; }
        lock (service.Gate) service.Protocol = 2;
        try { await Ask(new { query = "x", archives = "only" }); } catch (InvalidOperationException error) { old = error.Message; }
        lock (service.Gate) service.Protocol = 3;
        check(byItself && bad?.Contains("hide, include or only") == true && old?.Contains("does not list") == true, "ARCS-07: a checksum looks inside archives by itself; a wrong value and an older service are refused in words: " + bad + " / " + old);
    }
}
#endif
