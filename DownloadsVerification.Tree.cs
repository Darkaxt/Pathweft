#if DEBUG
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FileExplorer;

// docs/DOWNLOADS-TORRENTS.md: a torrent is one row of the Downloads list that opens like a folder. The service is scripted.
internal static partial class DownloadsVerification
{
    const string TreeHash = "00112233445566778899aabbccddeeff00112233", TreeGid = "00000000000000a1";

    static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    static DownloadTorrentFile TreeFile(int index, string name, long length = 100, long done = 0, string state = "active", string error = "") =>
        new(index, name, @"D:\Out\Set\" + name.Replace('/', '\\'), length, done, state, error, "normal");

    static DownloadItem TreeTorrent(string gid, string name, params DownloadTorrentFile[] files) =>
        new(gid, name, "active", 5000, 50, 10, 0, @"D:\Out", [.. files.Select(f => f.Place)], "", "", true, "", InfoHash: TreeHash + gid, SelectedFileCount: files.Length, TorrentFiles: files) { TorrentFileCount = 14000 };

    static DownloadItem TreePlain(string gid, string name, long length = 10) => new(gid, name, "waiting", length, 0, 0, 0, @"D:\Out", [@"D:\Out\" + name], "", "", false, "");

    static string Lines(IEnumerable<DownloadNode> nodes) => string.Join(" | ", nodes.Select(n => new string('>', n.Depth) + n.Item.Name));

    static async Task RunTreeAsync(string profile, Action<bool, string> check)
    {
        string scratch = Path.Combine(profile, "tree");
        Directory.CreateDirectory(scratch);
        CheckTreeRows(check);
        CheckTreeReading(check);
        CheckTreeFinished(check);
        try
        {
            await CheckTreePageAsync(Path.Combine(scratch, "page"), check);
            await CheckTreeParityAsync(Path.Combine(scratch, "parity"), check);
            await TreePictureAsync(Path.Combine(scratch, "picture"), check);
            await CheckTreeAddBoxAsync(Path.Combine(scratch, "box"), check);
            await CheckTreeUnpackAsync(Path.Combine(scratch, "unpack"), check);
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    static void CheckTreeRows(Action<bool, string> check)
    {
        HashSet<string> closed = [], open = new(StringComparer.OrdinalIgnoreCase) { TreeHash + "a" };
        var none = DownloadTree.Rows([TreeTorrent("a", "Set") with { TorrentFiles = null, Chooses = "a", ModuleNote = "Choose files" }], open);
        var one = DownloadTree.Rows([TreeTorrent("a", "Set", TreeFile(7, "Set/deep/b.bin", 100, 25))], open);
        check(none is [{ HasChildren: false, Kind: DownloadRowKind.Download }] && Lines(one) == @"Set\deep\b.bin" && one[0] is { HasChildren: false, Key: "a", Item: { TotalLength: 100, CompletedLength: 25, Dir: @"D:\Out\Set\Set\deep" } },
            "TORR-04 a torrent without a choice is one row, and one chosen file is a line with the torrent's name before it: " + Lines(none) + " / " + Lines(one));

        var two = TreeTorrent("a", "Set", TreeFile(1, "b.bin", 100, 100, "complete"), TreeFile(2, "sub/a.bin", 300, 0, "error", "Disk full"));
        var shut = DownloadTree.Rows([two], closed);
        var opened = DownloadTree.Rows([two], open);
        check(Lines(shut) == "Set" && shut[0] is { HasChildren: true, Open: false, Failed: 1, Item: { TotalLength: 400, CompletedLength: 100 } } && Lines(opened) == "Set | >sub | >b.bin" && opened[1] is { HasChildren: true, Open: false, Failed: 1 },
            "TORR-04 two chosen files are a row that is closed at first, with the sums of the chosen files, and folders stand first: " + Lines(shut) + " / " + Lines(opened));
        open.Add(TreeHash + "a/sub");
        opened = DownloadTree.Rows([two], open);
        var row = new DownloadRow { Gid = "x" };
        row.Update(opened[0], true);
        string torrentSays = row.StatusText;
        row.Update(opened[2], true);
        check(Lines(opened) == "Set | >sub | >>a.bin | >b.bin" && opened[2] is { Key: "a#2", ParentKey: "a/sub", Item.Dir: @"D:\Out\Set\sub" } && torrentSays == "Downloading · 1 file has an error" && row.StatusText == "Error: Disk full" && row is { IsPart: true, Engine.Gid: "a", Indent.Left: 32 },
            $"TORR-04 a file with an error says it, and its torrent that one has: {Lines(opened)}; {torrentSays}; {row.StatusText}");

        // Search and order.
        DownloadItem[] list = [TreePlain("p", "zebra.zip", 900), two, TreePlain("q", "apple.zip", 5)];
        check(Lines(DownloadTree.Rows(list, closed, "a.bin")) == "Set | >sub | >>a.bin" && Lines(DownloadTree.Rows(list, closed, "zip")) == "zebra.zip | apple.zip" && Lines(DownloadTree.Rows(list, closed, "set")) == "Set"
            && Lines(DownloadTree.Rows(list, closed)) == "zebra.zip | Set | apple.zip", "TORR-05 the search finds files under a closed torrent and opens it while it stands: " + Lines(DownloadTree.Rows(list, closed, "a.bin")));
        var three = TreeTorrent("a", "Set", TreeFile(1, "f10.bin", 5), TreeFile(2, "f9.bin", 50), TreeFile(3, "f1.bin", 20));
        string byName = Lines(DownloadTree.Rows([list[0], three, list[2]], open, sort: "Name")), bySize = Lines(DownloadTree.Rows([list[0], three, list[2]], open, sort: "Size", descending: true)), queue = Lines(DownloadTree.Rows([list[0], three, list[2]], open));
        check(byName == "apple.zip | Set | >f1.bin | >f9.bin | >f10.bin | zebra.zip" && bySize == "zebra.zip | Set | >f9.bin | >f1.bin | >f10.bin | apple.zip" && queue == "zebra.zip | Set | >f1.bin | >f9.bin | >f10.bin | apple.zip",
            $"TORR-05 sorting orders the downloads and the files in each: {byName} / {bySize} / {queue}");

        // TORR-10.
        var set = new DownloadSet("7", "Box", "ff");
        DownloadItem Fetched(string gid, string path, string status) => TreePlain(gid, "x.bin", 100) with { Status = status, CompletedLength = status == "complete" ? 100 : 0, Set = set, SetPath = path };
        DownloadItem[] box = [TreePlain("p", "first.zip"), Fetched("job-1", "Box/s/a.bin", "complete"), Fetched("0b", "Box/b.bin", "waiting")];
        var boxed = DownloadTree.Rows(box, new HashSet<string> { "torbox:7", "torbox:7/s" });
        row.Update(boxed[1], true);
        check(Lines(boxed) == "first.zip | Box | >s | >>a.bin | >b.bin" && boxed[1] is { Kind: DownloadRowKind.Set, Item: { TotalLength: 200, CompletedLength: 100, Status: "waiting" } } && row.Downloads.Select(d => d.Gid).SequenceEqual(["job-1", "0b"]) && boxed[3].Key == "job-1"
            && Lines(DownloadTree.Rows(box[..2], closed)) == @"first.zip | Box\s\a.bin", "TORR-10 the files TorBox fetches of a torrent stand under one row that is all of them: " + Lines(boxed));

        // 500 chosen of 14,000, laid out and put into the list as each second.
        var many = TreeTorrent("a", "Set", [.. Enumerable.Range(1, 500).Select(n => TreeFile(n * 28, $"d{n % 10}/f{n}.bin", 1000, n))]);
        foreach (int n in Enumerable.Range(0, 10)) open.Add($"{TreeHash}a/d{n}");
        var rows = new ObservableCollection<DownloadRow>();
        DownloadTree.Arrange(rows, DownloadTree.Rows([many], open));
        var before = rows.ToArray();
        int events = 0;
        rows.CollectionChanged += (_, _) => events++;
        var watch = Stopwatch.StartNew();
        for (int n = 0; n < 10; n++) DownloadTree.Arrange(rows, DownloadTree.Rows([many with { DownloadSpeed = n }], open));
        watch.Stop();
        check(rows.Count == 511 && events == 0 && before.SequenceEqual(rows) && watch.ElapsedMilliseconds < 1000, $"TORR-04 500 files keep their rows at a refresh ({rows.Count} rows, {events} changes, {watch.ElapsedMilliseconds / 10.0} ms each)");
        DownloadTree.Arrange(rows, DownloadTree.Rows([TreePlain("n", "new.zip"), many], open, sort: "Name", descending: true));
        check(events > 0 && rows.Count == 512 && before.All(rows.Contains) && rows.Select(r => r.Gid).SequenceEqual(DownloadTree.Rows([TreePlain("n", "new.zip"), many], open, sort: "Name", descending: true).Select(n => n.Key)),
            "TORR-05 another order moves the same rows");
    }

    static void CheckTreeReading(Action<bool, string> check)
    {
        DownloadItem Read(object files) => DownloadsClient.ParseItemForVerification(Json(new Dictionary<string, object>
        {
            ["gid"] = TreeGid, ["status"] = "active", ["dir"] = "D:/Out", ["infoHash"] = TreeHash, ["bittorrent"] = new { info = new { name = "Set" } }, ["totalLength"] = "99999", ["pathweftFiles"] = files,
        }));
        // An earlier service tells neither name nor state of a file.
        var old = Read(new { count = 5, selectedCount = 2, selected = new object[] { new { index = "1", path = "D:/Out/Set/a.bin", length = "10", completedLength = "10" }, new { index = "4", path = "D:/Out/Set/s/b.bin", length = "30", completedLength = "0" } } });
        check(old.TorrentFileCount == 5 && old.TorrentFiles is [{ Name: "a.bin", State: "complete" }, { Index: 4, Name: "s/b.bin", State: "active", Priority: "normal" }], "TORR-04 the answer of an earlier service still gives the files: " + string.Join(", ", (old.TorrentFiles ?? []).Select(f => $"{f.Name} {f.State}")));
        var now = Read(new { count = 5, selectedCount = 2, selected = new object[] { new { index = "1", path = "E:/Else/a.bin", name = "a.bin", length = "10", completedLength = "4", paused = true, priority = "high" }, new { index = "4", path = "D:/Out/Set/s/b.bin", name = "s/b.bin", length = "30", completedLength = "0", error = "Disk full" } } });
        check(now.TorrentFiles is [{ State: "paused", Priority: "high", Place: @"E:\Else\a.bin" }, { State: "error", Error: "Disk full" }], "TORR-04 a file has its own place, state, priority and error");
        check(DownloadFileId.TryParse("a1#12", out string gid, out int n) && gid == "a1" && n == 12 && !DownloadFileId.TryParse("a1", out _, out _) && !DownloadFileId.TryParse("a1#0", out _, out _)
            && DownloadFileId.Name("magnet:?xt=urn:btih:ab&so=1&dn=x", [3, 1]) == "magnet:?xt=urn:btih:ab&dn=x&so=0,2" && DownloadFileId.NamedIn("magnet:?xt=urn:btih:ab&so=0,2-4") is { } named && named.SetEquals([1, 3, 4, 5]),
            "TORR-06, TORR-14 a file's id and a magnet for some files are read and written");
        check(DownloadJoin.Said([new("a", true, [1, 2], []), new("b", false, null, null)]) == "The torrent is in the list already; 2 files were added to it." && DownloadJoin.Said([new("a", true, [], [1])], _ => "\"Set\"") == "\"Set\" is in the list already, with the files you chose."
            && DownloadJoin.Said([new("b", false, [1], [])]) == null, "TORR-02 the line after an add says how many files were added to a torrent that was there");
    }

    static void CheckTreeFinished(Action<bool, string> check)
    {
        var at = DateTimeOffset.UnixEpoch.AddDays(1);
        var files = Enumerable.Range(1, 30).Select(n => new FinishedDownload(at.AddSeconds(n * 60), $"f{n}.bin", 10, n % 2 == 0 ? @"D:\Out\Set\a" : @"D:\Out\Set\b", $"g#{n}")).ToList();
        var told = FinishedDownload.Grouped([.. files, new(at.AddSeconds(90), "x.zip", 5, @"D:\Out", "h"), new(at.AddHours(9), "f31.bin", 10, @"D:\Out\Set", "g#31")]);
        check(told is [{ Name: "x.zip" }, { Name: "30 files of a torrent", Size: 300, Dir: @"D:\Out\Set" }, { Name: "f31.bin" }], "TORR-09 30 files of a torrent that finish together are told once: " + string.Join(", ", told.Select(t => t.Name)));

        // #994: another file had the name of the torrent.
        static FinishedDownload Read(string json) { using var d = System.Text.Json.JsonDocument.Parse(json); return DownloadsClient.ReadFinished(d.RootElement); }
        var renamed = Read("""{ "time": 60, "name": "set.iso", "size": 5, "dir": "D:/Out", "path": "D:/Out/set.1.iso", "id": "ab" }""");
        var older = Read("""{ "time": 60, "name": "set.iso", "size": 5, "dir": "D:\\Out", "id": "ab" }""");
        string PathOf(FinishedDownload f) => (string)DownloadProgramsCommand.FinishedRow(f)["path"];
        check(FinishedDownload.Grouped([renamed]) is [{ Name: "set.iso", Path: @"D:\Out\set.1.iso" }] && told[1].Path == null && PathOf(renamed) == @"D:\Out\set.1.iso" && PathOf(older) == @"D:\Out\set.iso",
            $"PROG-20 a program gets the path of a finished file that has another name than its torrent: {PathOf(renamed)}, {PathOf(older)}");
    }

    static async Task CheckTreePageAsync(string dir, Action<bool, string> check)
    {
        Directory.CreateDirectory(dir);
        var client = new DownloadsClient(dir);
        var calls = new List<string>();
        int[] cleared = [3], paused = [];
        bool set = false;
        bool above = false;
        string rank = "normal";
        object Files() => Enumerable.Range(1, 39).Select(n => new { index = n.ToString(), path = $"D:/Out/Set/f{n}.bin", name = $"f{n}.bin", length = "10", completedLength = n < 4 ? "10" : "0", paused = paused.Contains(n), priority = n == 5 ? rank : "normal" }).ToArray();
        object Plain(string gid) => new { gid, status = "waiting", dir = "D:/Out", totalLength = "10", completedLength = "0", pathweftFiles = new { count = 1, selectedCount = 1, first = new { index = "1", path = $"D:/Out/{gid}.zip", length = "10", completedLength = "0", uris = Array.Empty<object>() } } };
        client.RpcReadOverrideForVerification = (method, args) => Task.FromResult<JsonElement?>(method switch
        {
            "aria2.tellActive" => Json((object[])[.. above ? new[] { Plain("00000000000000b1") } : [], new { gid = TreeGid, status = "active", dir = "D:/Out", infoHash = TreeHash, bittorrent = new { info = new { name = "Set" } }, totalLength = "9999", completedLength = "30", downloadSpeed = "1", pathweftFiles = new { count = 14000, selectedCount = 39, selected = Files() } }]),
            "aria2.tellWaiting" => Json(new[] { Plain("00000000000000b0") }),
            "aria2.tellStatus" => Json(new { gid = TreeGid, status = "active", dir = "D:/Out", infoHash = TreeHash, bittorrent = new { info = new { name = "Set" } }, totalLength = "9999", completedLength = "30" }),
            _ => Json(Array.Empty<object>()),
        });
        client.RpcWriteOverrideForVerification = (method, args) => { calls.Add(method + " " + args[0]); return Task.FromResult<JsonElement?>(Json("OK")); };
        client.ResolverOverrideForVerification = (method, args) =>
        {
            if (method == "pathweft.jobs") return Task.FromResult(Json(new
            {
                jobs = set ? new[] { new { id = "job-1", name = "a.bin", state = "waiting", size = "5", dir = "D:/Out" }, new { id = "job-2", name = "b.bin", state = "waiting", size = "5", dir = "D:/Out" } } : [],
                notes = new { }, torrents = new Dictionary<string, object> { [TreeGid] = new { cleared, own = Array.Empty<int>(), whole = false } },
                torboxSets = new Dictionary<string, object> { ["9"] = new { name = "Box", hash = "ee", files = new Dictionary<string, string> { ["job-1"] = "a.bin", ["job-2"] = "b.bin" } } },
            }));
            var sent = Json(args);
            if (method == "pathweft.fileChange")
            {
                string[] ids = [.. sent.GetProperty("ids").EnumerateArray().Select(i => i.GetString())];
                calls.Add($"{sent.GetProperty("action").GetString()} {string.Join("+", ids)}" + (sent.GetProperty("delete").GetBoolean() ? " delete" : "") + (sent.GetProperty("priority").GetString() is { } p ? " " + p : ""));
                if (ids is [TreeGid]) return Task.FromResult(Json(new { changed = ids, errors = new { }, moved = new { }, deleted = new[] { @"D:\Out\Set\f1.bin" }, kept = new[] { new { path = @"D:\Out\Set\f2.bin", reason = "another file lies there now" } } }));
                if (sent.GetProperty("action").GetString() == "priority") rank = sent.GetProperty("priority").GetString();
                return Task.FromResult(Json(new { changed = ids, errors = new { } }));
            }
            if (method == "pathweft.resume") calls.Add("resume " + (sent.TryGetProperty("ids", out var many) ? string.Join("+", many.EnumerateArray().Select(i => i.GetString())) : sent.GetProperty("id").GetString()));
            return Task.FromResult(Json(new { id = "", errors = Array.Empty<string>(), waiting = 0, left = Array.Empty<string>(), ids = new { }, held = 0 }));
        };
        client.ServiceProcessRunningForVerification = true;
        client.Enabled = true;
        var (panel, window) = DownloadsPageShown(client);
        try
        {
            panel.CloseDetailsForVerification();
            await panel.RefreshDownloadsAsync();
            var list = panel.DownloadsListForVerification;
            var rows = panel.DownloadsRowsForVerification;
            DownloadRow Row(string id) => rows.FirstOrDefault(r => r.Gid == id);
            string First() => string.Join(" | ", rows.Take(3).Select(r => r.Name));
            void Choose(params string[] ids) { list.SelectedItems.Clear(); foreach (string id in ids) list.SelectedItems.Add(Row(id)); }

            // Keys.
            Choose(TreeGid);
            bool closed = rows.Count == 2 && Row(TreeGid).SizeText == MainWindow.Fmt(380);
            bool opened = panel.TreeKeyForVerification(Key.Right) && rows.Count == 40 && First() == "Set | f1.bin | f2.bin" && Row(TreeGid + "#3") == null;
            bool down = panel.TreeKeyForVerification(Key.Right) && ReferenceEquals(list.SelectedItem, Row(TreeGid + "#1")) && !panel.TreeKeyForVerification(Key.Right);
            bool up = panel.TreeKeyForVerification(Key.Left) && ReferenceEquals(list.SelectedItem, Row(TreeGid)) && rows.Count == 40;
            check(closed && opened && down && up, $"TORR-05 Right opens a torrent and goes to its first file, Left goes back; a cleared file is not shown (closed {closed}, open {opened}, down {down}, up {up}, {rows.Count} rows)");

            // A refresh with a download that came above.
            var kept = rows.ToArray();
            Choose(TreeGid + "#5", TreeGid + "#9");
            for (int n = 0; n < 3; n++) panel.SortDownloadsForVerification("Status");
            list.UpdateLayout();
            panel.DownloadsScrollForVerification = 12;
            double place = panel.DownloadsScrollForVerification;
            string top = rows[(int)Math.Max(0, place)].Gid;
            above = true;
            await panel.RefreshDownloadsAsync();
            list.UpdateLayout();
            double after = panel.DownloadsScrollForVerification;
            check(place == 12 && after == 13 && rows[(int)Math.Max(0, after)].Gid == top && rows.Count == 41 && kept.All(rows.Contains) && list.SelectedItems.OfType<DownloadRow>().Select(r => r.Gid).Order(StringComparer.Ordinal).SequenceEqual([TreeGid + "#5", TreeGid + "#9"]),
                $"TORR-05 a refresh keeps the rows, the open torrent, the selection and the place ({place} to {after}, {top}, {rows.Count} rows, {list.SelectedItems.Count} selected)");
            check(panel.DownloadColumnsForVerification is ["Name", ..] headers && headers.All(h => !h.Contains('⌃') && !h.Contains('⌄')), "TORR-05 the third click on a column brings the order of the queue back");

            // What is asked for.
            Choose(TreeGid, TreeGid + "#5", TreeGid + "#9", "00000000000000b0");
            await panel.PauseSelectedForVerificationAsync();
            string both = string.Join(", ", calls.Order(StringComparer.Ordinal));
            calls.Clear();
            Choose(TreeGid + "#5", TreeGid + "#9");
            await panel.PauseSelectedForVerificationAsync();
            string files = string.Join(", ", calls);
            calls.Clear();
            check(both.Split(", ").Length == 2 && !both.Contains('#') && files == $"pause {TreeGid}#5+{TreeGid}#9", $"TORR-06 a torrent selected with some of its files is paused once, and files alone in one request: {both} / {files}");
            paused = [5];
            await panel.RefreshDownloadsAsync();
            string state = Row(TreeGid + "#5").StatusText;
            Choose(TreeGid + "#5");
            await panel.ResumeSelectedForVerificationAsync();
            await panel.DownloadsRemoveSelectedAsync(deleteFiles: true, skipConfirm: true);
            Choose(TreeGid + "#1", TreeGid + "#6");
            await panel.ClearSelectedFilesForVerificationAsync();
            Choose(TreeGid);
            await panel.DownloadsRemoveSelectedAsync(deleteFiles: true, skipConfirm: true);
            string whole = calls[^1], named = panel.DownloadsMessageForVerification;
            string rest = string.Join(", ", calls.Take(calls.Count - 1));
            check(state == "Paused" && rest == $"resume {TreeGid}#5, remove {TreeGid}#5 delete, clear {TreeGid}#1" && whole == $"remove {TreeGid} delete" && named == "Kept: f2.bin (another file lies there now)",
                $"TORR-06 resume, remove and clear go to the file, and the service removes a whole torrent in one request and names what stays (#1003): {state}; {rest}; {whole}; {named}");
            var gone = await client.RemoveAndDeleteAsync(TreeGid, true);
            check(gone is { Removed: true, Stopped: true, Uncertain: false, Deleted: [@"D:\Out\Set\f1.bin"], Kept: [{ Path: @"D:\Out\Set\f2.bin", Reason: "another file lies there now" }] } && !calls.Any(c => c.StartsWith("aria2.", StringComparison.Ordinal)),
                $"TORR-06 programs and agents get the same answer of a whole torrent, and nothing is removed beside it: {string.Join(", ", calls)}");
            calls.Clear();
            await panel.ClearFinishedForVerificationAsync();
            check(string.Join(", ", calls) == $"clear {TreeGid}#1+{TreeGid}#2", "TORR-09 Clear finished clears the finished files of a torrent that goes on: " + string.Join(", ", calls));

            calls.Clear();
            await CheckTreeMenuAsync(panel, calls, Choose, check);

            // Details of a file, and closing with a file selected.
            Choose(TreeGid + "#5");
            panel.OpenDetailsForVerification();
            await panel.RefreshDownloadDetailsAsync();
            check(panel.OverviewStateForVerification == "Paused" && panel.OverviewFolderForVerification == @"D:\Out\Set" && panel.OverviewOfWholeForVerification && panel.OverviewSizesForVerification.EndsWith(MainWindow.Fmt(10), StringComparison.Ordinal),
                $"TORR-06 Details of a file has its own state, folder and size, and names what is of the whole torrent: {panel.OverviewStateForVerification}, {panel.OverviewFolderForVerification}, {panel.OverviewSizesForVerification}");
            panel.CloseDetailsForVerification();
            panel.DownloadsSearchForVerification.Text = "f39";
            bool found = rows.Count == 2 && rows[1].Name == "f39.bin";
            // A torrent that is there already, while the search hides it.
            panel.DownloadsSearchForVerification.Text = "nothing like it";
            bool hidden = rows.Count == 0;
            await panel.ShowAddedForVerificationAsync(new(1, [TreeGid], [], false, 0, null, [new(TreeGid, true, [4], [5])]));
            check(found && hidden && ReferenceEquals(list.SelectedItem, Row(TreeGid)) && list.SelectedItems.Count == 1 && panel.DownloadsMessageForVerification == "\"Set\" is in the list already; 1 file was added to it.", "TORR-02 adding a torrent that is there shows and selects its row: " + panel.DownloadsMessageForVerification);
            Choose(TreeGid);
            panel.TreeKeyForVerification(Key.Left);
            check(rows.Count == 3 && ReferenceEquals(list.SelectedItem, Row(TreeGid)), $"TORR-05 Left closes the torrent ({rows.Count} rows)");

            // TORR-10.
            set = true;
            calls.Clear();
            await panel.RefreshDownloadsAsync();
            Choose("torbox:9");
            await panel.ResumeSelectedForVerificationAsync();
            check(Row("torbox:9") is { Name: "Box" } && Row("job-1") == null && string.Join(", ", calls) == "resume job-1+job-2", "TORR-10 acting on the row of a torrent TorBox fetches acts on all its files: " + string.Join(", ", calls));

            var there = await client.TorrentsInListAsync([TreeHash.ToUpperInvariant(), "ee", null]);
            check(there.Count == 2 && there[TreeHash].Count == 38 && there[TreeHash].Contains("#5") && !there[TreeHash].Contains("#3") && there["ee"].Contains("a.bin"), $"TORR-02 the Add box knows what the list has of a torrent ({there.Count} torrents)");
        }
        finally { window.Close(); }
    }

    /// The menu: a priority for files, and what a file has only through its torrent.
    static async Task CheckTreeMenuAsync(PerformancePanel panel, List<string> calls, Action<string[]> choose, Action<bool, string> check)
    {
        var menu = panel.DownloadsListForVerification.ContextMenu;
        DownloadRow Fifth() => panel.DownloadsRowsForVerification.First(r => r.Gid == TreeGid + "#5");
        MenuItem Line(string header) => menu.Items.OfType<MenuItem>().First(m => ((string)m.Header).StartsWith(header, StringComparison.Ordinal));
        string[] OfWhole(params string[] ids) { choose(ids); menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent)); return [.. menu.Items.OfType<MenuItem>().Select(m => (string)m.Header).Where(h => h.Contains("of the whole torrent", StringComparison.Ordinal))]; }
        string Ticked() => string.Join(",", Line("Priority").Items.OfType<MenuItem>().Select(m => (string)m.Header + (m.IsChecked ? "*" : "")));
        string[] ofFile = OfWhole(TreeGid + "#5", "00000000000000b0");
        string first = Ticked();
        bool offered = Line("Priority").Visibility == Visibility.Visible;
        Line("Priority").Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await WaitUntilAsync(() => Task.FromResult(Fifth().Engine.TorrentFiles.Any(f => f.Priority == "high")), TimeSpan.FromSeconds(5));
        OfWhole(TreeGid + "#5");
        string then = Ticked();
        string[] ofDownload = OfWhole(TreeGid);
        string plain = (string)Line("Move up").Header;
        bool gone = Line("Priority").Visibility == Visibility.Collapsed;
        OfWhole(TreeGid, TreeGid + "#5");
        gone &= Line("Priority").Visibility == Visibility.Collapsed;
        check(offered && gone && first == "High,Normal*,Low" && then == "High*,Normal,Low" && string.Join(", ", calls) == $"priority {TreeGid}#5 high", $"TORR-06 the Priority menu has three levels with a tick at the present one, and is for files only: {first}; {then}; {string.Join(", ", calls)} (offered {offered}, gone {gone})");
        check(ofFile.Length == 6 && ofFile.Contains("Limit speed… of the whole torrent") && ofFile.Contains("Move up of the whole torrent\tAlt+Up") && ofDownload.Length == 0 && plain == "Move up\tAlt+Up",
            "TORR-06 the menu names what is of the whole torrent while a file is selected, and only then: " + string.Join(", ", ofFile));
    }

    /// The Add box with a torrent that is in the list, and with magnets that name their files.
    static async Task CheckTreeAddBoxAsync(string dir, Action<bool, string> check)
    {
        Directory.CreateDirectory(dir);
        const string other = "ffeeddccbbaa99887766554433221100ffeeddcc";
        var client = new DownloadsClient(dir);
        string sent = null;
        int looks = 0;
        var asked = new Dictionary<string, string>();
        client.RpcReadOverrideForVerification = (method, args) => Task.FromResult<JsonElement?>(method == "aria2.tellActive" ? Json(new[] { new
        {
            gid = TreeGid, status = "active", dir = "D:/Out", infoHash = TreeHash.ToUpperInvariant(), bittorrent = new { info = new { name = "Set" } }, totalLength = "40", completedLength = "0",
            pathweftFiles = new { count = 4, selectedCount = 2, selected = new[] { 1, 2 }.Select(n => new { index = n.ToString(), path = $"D:/Out/Set/f{n}.bin", name = $"f{n}.bin", length = "10", completedLength = "0" }).ToArray() },
        } }) : Json(Array.Empty<object>()));
        client.ResolverOverrideForVerification = (method, args) =>
        {
            var given = Json(args);
            switch (method)
            {
                case "pathweft.resolve":
                    string id = "list-" + ++looks;
                    asked[id] = given.GetProperty("text").GetString();
                    return Task.FromResult(Json(new { id }));
                case "pathweft.resolveStatus":
                    string url = asked[given.GetProperty("id").GetString()];
                    return Task.FromResult(Json(new { state = "done", @checked = 1, total = 1, packages = new[] { new { name = (string)null, links = new[] { new
                    {
                        id = 0, name = "Set", folder = "", size = 40, state = "online", host = "Magnet", url, torbox = "no", hash = url.Contains(other, StringComparison.Ordinal) ? other : TreeHash, kind = "magnet", chosen = true,
                        files = Enumerable.Range(1, 4).Select(n => new { index = n, path = $"f{n}.bin", size = 10 }).ToArray(),
                    } } } } }));
                case "pathweft.addResolved":
                    sent = given.GetProperty("files").GetRawText();
                    return Task.FromResult(Json(new { gids = new[] { TreeGid }, jobs = Array.Empty<string>(), errors = Array.Empty<object>() }));
                default:
                    return Task.FromResult(Json(new { jobs = Array.Empty<object>(), notes = new { }, cancelled = true, waits = false }));
            }
        };
        client.ServiceProcessRunningForVerification = true;
        client.Enabled = true;
        static string Ticks(DownloadAddDialog box) => string.Join(" ", box.RowsForVerification.Select(r => (r.Take ? "+" : "-") + r.TorrentFile.Index + (r.CanTake ? "" : "!") + (r.StateText == "In the list" ? "=" : "")));
        async Task<DownloadAddDialog> BoxAsync(string magnet)
        {
            var box = DownloadAddDialog.MakeForVerification(client, @"D:\Out");
            box.LinksForVerification.Text = magnet;
            await box.LookForVerification();
            return box;
        }

        var there = await BoxAsync("magnet:?xt=urn:btih:" + TreeHash);
        try
        {
            string first = Ticks(there);
            there.AllForVerification = false;
            string none = Ticks(there);
            there.RowsForVerification[2].Take = true;
            await there.LookForVerification();
            string again = Ticks(there);
            await there.AddForVerification();
            if (there.Request is { } request) await request.AddAsync(client);
            check(first == "+1!= +2!= -3 -4" && none == first && again == "+1!= +2!= +3 -4" && sent == "{\"0\":[3]}", $"TORR-02 the Add box shows what the list has of a torrent as ticked and fixed, keeps the user's ticks at a second look and sends only the new files: {first} / {none} / {again} / {sent}");
        }
        finally { there.Close(); }

        var named = await BoxAsync($"magnet:?xt=urn:btih:{other}&so=1,3");
        try
        {
            string first = Ticks(named);
            (named.RowsForVerification[0].Take, named.RowsForVerification[1].Take) = (true, false);
            await named.LookForVerification();
            string again = Ticks(named);
            check(first == "-1 +2 -3 +4" && again == "+1 -2 -3 +4", $"TORR-14 a magnet that names files has just those ticked, and the user's own ticks stay at a second look: {first} / {again}");
        }
        finally { named.Close(); }
    }

    static async Task CheckTreeUnpackAsync(string dir, Action<bool, string> check)
    {
        Directory.CreateDirectory(dir);
        foreach (string name in new[] { "one", "two", "three" })
        {
            using var zip = ZipFile.Open(Path.Combine(dir, name + ".zip"), ZipArchiveMode.Create);
            using var text = new StreamWriter(zip.CreateEntry(name + ".txt").Open());
            text.Write(name);
        }
        var client = new DownloadsClient(Path.Combine(dir, "service"));
        string gid = TreeGid;
        int done = 1;
        client.RpcReadOverrideForVerification = (method, args) => Task.FromResult<JsonElement?>(method == "aria2.tellActive" ? Json(new[] { new
        {
            gid, status = "active", dir, infoHash = TreeHash, bittorrent = new { info = new { name = "Set" } }, totalLength = "30", completedLength = "10",
            pathweftFiles = new { count = 9, selectedCount = 3, selected = new[] { "one", "two", "three" }.Select((name, n) => new { index = (n + 1).ToString(), path = Path.Combine(dir, name + ".zip"), name = name + ".zip", length = "10", completedLength = n < done ? "10" : "0" }).ToArray() },
        } }) : Json(Array.Empty<object>()));
        client.ResolverOverrideForVerification = (_, _) => Task.FromResult(Json(new { jobs = Array.Empty<object>(), notes = new { } }));
        client.ServiceProcessRunningForVerification = true;
        client.Enabled = true;
        client.UpdateSettings(s => { s.Unpack ??= new(); s.Unpack.Enabled = true; });
        var unpack = new DownloadUnpack(client, null);
        await unpack.CheckOnceAsync(); // what had finished before is left alone
        done = 2;
        await unpack.CheckOnceAsync();
        bool second = !Directory.Exists(Path.Combine(dir, "one")) && File.Exists(Path.Combine(dir, "two", "two.txt")) && !Directory.Exists(Path.Combine(dir, "three")) && DownloadUnpack.NoteFor(TreeGid + "#2") == "Unpacked";
        gid = "00000000000000a2"; // started again
        await unpack.CheckOnceAsync();
        check(second && !Directory.Exists(Path.Combine(dir, "two (2)")) && !Directory.Exists(Path.Combine(dir, "one")), $"TORR-09 a file of a torrent is unpacked once when it has finished, while the others go on ({second})");
    }
}
#endif
