#if DEBUG
namespace FileExplorer;

/// Selecting and searching packages, on fixtures ("maintenance-packages" scenario).
public partial class MainWindow
{
    /// #894: the name and ID as the search compares them are made once per package and options.
    static void VerifyPackageSearchKeys894(Action<bool, string> check)
    {
        PackageEntry[] entries =
        [
            new(PackageManagerId.WinGet, "Fixture.Cafe-Tool", "Fixture Café Tool", "1.0.0", Source: "winget"),
            new(PackageManagerId.Scoop, "fixture-editor", "Fixture Editor", "2.0.0", Source: "main"),
        ];
        string Found(string query, bool caseSensitive = false, bool ignoreSpecial = true) =>
            string.Join(",", entries.Where(e => PackageEngine.MatchesFilter(e, new(query, CaseSensitive: caseSensitive, IgnoreSpecialChars: ignoreSpecial))).Select(e => e.Id));
        int before = PackageEngine.SearchKeysMadeForVerification;
        int Made() => PackageEngine.SearchKeysMadeForVerification - before;

        string first = Found("cafetool"), second = Found("editor");
        check(first == "Fixture.Cafe-Tool" && second == "fixture-editor" && Made() == 2, $"#894 a second search uses the names and IDs the first one prepared ({first}; {second}; prepared {Made()})");
        string plain = Found("cafetool", ignoreSpecial: false), exactCase = Found("editor", caseSensitive: true, ignoreSpecial: false);
        check(plain == "" && exactCase == "fixture-editor" && Made() == 6, $"#894 a changed option prepares them again and decides the result ({plain}; {exactCase}; prepared {Made()})");
        entries[1] = entries[1] with { Name = "Fixture Painter", Id = "fixture-painter" };
        string old = Found("editor", caseSensitive: true, ignoreSpecial: false), changed = Found("painter", caseSensitive: true, ignoreSpecial: false);
        check(old == "" && changed == "fixture-painter" && Made() == 7, $"#894 a changed package is found by its new name only ({old}; {changed}; prepared {Made()})");
    }

    /// #893: the read of a package's details ends with every change of the selection, not only when another read starts.
    async Task VerifyPackageDetailsSelection893(Action<bool, string> check)
    {
        static MaintenanceRow Row(string id) => new(id, "Fixture " + id, "WinGet", "Installed", "", Version: "1.0") { Entry = new(PackageManagerId.WinGet, id, "Fixture " + id, "1.0") };
        MaintenanceRow slow = Row("s893-slow"), cached = Row("s893-cached");
        var reads = new List<CancellationToken>();
        maintenance.LoadPackageDetailsLoaderForVerification = async (row, cancel) =>
        {
            if (row.Id == cached.Id) return "details of the cached one";
            reads.Add(cancel);
            await Task.Delay(Timeout.Infinite, cancel);
            return "";
        };
        var table = maintenance.TableForVerification;
        // Selects the slow one, which starts a read, does the step and tells whether that read was running before and has ended after.
        bool Ends(Action step)
        {
            int before = reads.Count;
            table.SelectedItem = slow;
            bool running = reads.Count == before + 1 && !reads[^1].IsCancellationRequested;
            step();
            return running && reads[^1].IsCancellationRequested;
        }
        try
        {
            maintenance.ExplainForVerification("Windows apps", cached);
            table.ItemsSource = new[] { slow, cached };
            table.SelectedItem = cached;
            check(maintenance.PackageDetailsCachedForVerification(cached) == "details of the cached one", "#893 the details of one package are read already");
            check(Ends(() => table.SelectedItem = cached) && maintenance.ExplanationForVerification.Contains("details of the cached one", StringComparison.Ordinal), "#893 selecting a package whose details are known ends the read of the one before");
            check(Ends(() => table.SelectedItem = null), "#893 selecting nothing ends the read");
            int count = reads.Count;
            table.SelectedItem = slow;
            maintenance.SearchForVerification("fixture");
            maintenance.SearchForVerification("");
            check(reads.Count == count + 1 && !reads[^1].IsCancellationRequested, "#893 the read of the package that stays selected goes on");
            table.SelectedItem = cached;
            check(Ends(maintenance.GoBack), "#893 leaving the page ends the read");
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        finally { maintenance.LoadPackageDetailsLoaderForVerification = null; }
    }
}
#endif
