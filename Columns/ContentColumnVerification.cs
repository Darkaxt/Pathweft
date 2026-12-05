#if DEBUG
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using FileExplorer.Search;

namespace FileExplorer;

// COLS-07: the Content column against a substituted index service, for the private-desktop indexed-sizes profile.
// A folder row shows its folders and files at any depth, an empty tree is marked, files the caller cannot list are
// shown with the shield, and an .exe whose first bytes are HTML is flagged with what its extension says.
public partial class MainWindow
{
    async Task VerifyContentColumn110(string root, Action<bool, string> check)
    {
        async Task Settle() => await Dispatcher.InvokeAsync(UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        string fixture = Directory.CreateDirectory(Path.Combine(root, "content column")).FullName;
        string emptyTree = Directory.CreateDirectory(Path.Combine(fixture, "emptytree", "a", "b")).FullName;
        emptyTree = Path.Combine(fixture, "emptytree");
        string guarded = Directory.CreateDirectory(Path.Combine(fixture, "guarded")).FullName;
        File.WriteAllText(Path.Combine(guarded, "seen.txt"), "seen", Encoding.ASCII);
        string full = Directory.CreateDirectory(Path.Combine(fixture, "full", "inner")).FullName;
        File.WriteAllText(Path.Combine(full, "one.txt"), "one", Encoding.ASCII);
        full = Path.Combine(fixture, "full");
        string page = Path.Combine(fixture, "page.exe"), note = Path.Combine(fixture, "note.txt");
        File.WriteAllText(page, "<!DOCTYPE html>\n<html><body>not a program</body></html>\n", Encoding.ASCII);
        File.WriteAllText(note, "plain text", Encoding.ASCII);

        int guardedFiles = 3;
        using var fake = new FakeIndexService();
        // The index knows "guarded": one file the caller sees and two inside a folder the caller cannot list.
        // The other folders are not indexed, so they are counted on disk.
        fake.Reply = request => (string)request["op"] switch
        {
            "status" => new JsonObject { ["ok"] = true, ["status"] = new JsonObject { ["protocol"] = 2, ["stores"] = new JsonArray(new JsonObject { ["name"] = Path.GetPathRoot(fixture).TrimEnd('\\'), ["kind"] = "ntfs", ["state"] = "ready" }) } },
            "folder_sizes" => new JsonObject { ["ok"] = true, ["sizes"] = new JsonArray(request["paths"].AsArray().Select(p => (JsonNode)((string)p == guarded
                ? new JsonObject { ["path"] = guarded, ["size"] = 4, ["files"] = guardedFiles, ["dirs"] = 1, ["hidden_files"] = 2, ["hidden_dirs"] = 0 }
                : new JsonObject { ["path"] = (string)p })).ToArray()) },
            "file_kinds" => new JsonObject { ["ok"] = true, ["kinds"] = new JsonArray(request["paths"].AsArray().Select(p => (JsonNode)((string)p == page
                ? new JsonObject { ["path"] = page, ["kind"] = "html", ["label"] = "HTML", ["mismatch"] = "Windows program" }
                : (string)p == note ? new JsonObject { ["path"] = note, ["kind"] = "text", ["label"] = "Text" } : new JsonObject { ["path"] = (string)p })).ToArray()) },
            _ => new JsonObject { ["ok"] = true, ["total"] = 0, ["hits"] = new JsonArray() },
        };
        var previous = IndexedSearch.ServiceOverride; IndexedSearch.ServiceOverride = new IndexServiceClient(fake.Name);
        try
        {
            SetSinglePane(true); SetActive(Left);
            ColumnCatalog.SetLayout(ColumnCatalog.Folder, new[] { "Size", "Content" });
            await S1Verification.Navigate(Left, fixture); await Settle();
            for (var until = DateTime.UtcNow.AddSeconds(30); DateTime.UtcNow < until; await Task.Delay(50))
            {
                await Settle();
                if (Left.HashesPending == 0 && Left.Items.Where(e => !e.IsUp).All(e => e.HasCell(PaneView.ContentKey))) break;
            }
            await Settle();
            Entry Row(string name) => Left.Items.Single(e => e.Name == name);
            string Copy(string name) => ColumnCatalog.Value(Row(name), "Content");
            string Tip(string name) => Row(name).Cell("~Content") ?? "";
            string Shown(string name) => Row(name).Cell(PaneView.ContentKey) ?? "";

            check(ColumnCatalog.Common(ColumnCatalog.Folder).Contains("Content") && Left.ShownColumns.Contains("Content"), "COLS-07: Content is offered with the common folder columns and can be shown");
            check(Copy("full") == "1 folders | 1 files" && !Row("full").Offered("!Content") && Shown("full").Contains('|'),
                  "COLS-07: a folder row shows the folders and files inside it at any depth (" + Shown("full") + ")");
            check(Copy("emptytree") == "2 folders | 0 files" && Row("emptytree").Offered("!Content") && Tip("emptytree").Contains("empty folder tree"),
                  "COLS-07: a folder tree with no file at any depth is marked (" + Copy("emptytree") + ")");
            check(Copy("guarded") == "1 folders | 3 files" && Shown("guarded").StartsWith("\uEA18") && Tip("guarded").Contains("0 folders and 2 files need administrator access") && !Row("guarded").Offered("!Content"),
                  "COLS-07: files inside folders the caller cannot list are counted and shown with the shield, so the branch is not reported empty (" + Tip("guarded").Replace('\n', ' ') + ")");
            check(Copy("page.exe") == "HTML" && Row("page.exe").Offered("!Content") && Tip("page.exe") == "Content is HTML; the extension says Windows program",
                  "COLS-07: an .exe whose first bytes are HTML is flagged with what its extension says");
            check(Copy("note.txt") == "Text" && !Row("note.txt").Offered("!Content"), "COLS-07: a file whose content matches its extension shows its kind unmarked");
            var asked = fake.Requests.Where(r => (string)r["op"] == "file_kinds").SelectMany(r => r["paths"].AsArray().Select(p => (string)p)).ToList();
            check(asked.Contains(page) && asked.Contains(note) && !asked.Any(p => Directory.Exists(p)), "COLS-07: content kinds are asked of the index service for the listed files only");
            // COLS-08 (owner on 1.1.156: "more delayed update issues"): a folder whose contents change shows its new
            // counts with its new size, from the index and, outside it, counted on disk again
            guardedFiles = 4;
            File.WriteAllText(Path.Combine(guarded, "added.txt"), "added", Encoding.ASCII);
            File.WriteAllText(Path.Combine(full, "added.txt"), "added", Encoding.ASCII);
            for (var until = DateTime.UtcNow.AddSeconds(30); DateTime.UtcNow < until && !(Copy("guarded") == "1 folders | 4 files" && Copy("full") == "1 folders | 2 files"); await Task.Delay(100)) await Settle();
            check(Copy("guarded") == "1 folders | 4 files", "COLS-08: an indexed folder whose contents change shows its new counts with its size (" + Copy("guarded") + ")");
            check(Copy("full") == "1 folders | 2 files", "COLS-08: a folder outside the index whose contents change is counted again (" + Copy("full") + ")");
            Left.SetSort("Content", false); await Settle();
            var order = Left.List.Items.Cast<Entry>().Where(e => !e.IsUp).Select(e => e.Name).ToList();
            check(order.IndexOf("emptytree") < order.IndexOf("full") && order.IndexOf("full") < order.IndexOf("guarded") && order.TakeWhile(n => Directory.Exists(Path.Combine(fixture, n))).Count() == 3,
                  "COLS-07: sorting by Content puts folders first, by files then folders inside (" + string.Join(", ", order) + ")");
            Left.SetSort("Name", false);
        }
        finally
        {
            IndexedSearch.ServiceOverride = previous;
            Settings.ColumnSets.Clear(); Settings.Save();
            await S1Verification.Navigate(Left, root);
        }
    }
}
#endif
