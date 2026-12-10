#if DEBUG
using System.Windows;
using System.Windows.Threading;

namespace FileExplorer;

// #48 WU-10: the Windows Update page against a fake agent. Nothing searches, installs, hides, removes or registers
// anything on this PC: WindowsUpdate.Current is the fake for the whole block and the real agent comes back afterwards.
public partial class MainWindow
{
    internal async Task VerifyWindowsUpdate(string root, Action<bool, string> check)
    {
        var saved = WindowsUpdate.Current;
        var fake = new FakeWindowsUpdateAgent();
        WindowsUpdate.Current = fake;
        string savedSource = Settings.WindowsUpdateSource;
        bool savedSuperseded = Settings.WindowsUpdateSuperseded;
        Settings.WindowsUpdateSource = "wu";
        Settings.WindowsUpdateSuperseded = false;
        var view = maintenance.UpdateViewForVerification;
        var asked = new List<string>();
        try
        {
            Width = 1400;
            Height = 850;
            UpdateLayout();
            var before = maintenance.CardForVerification("Windows Update");
            check(MaintenancePanel.Categories.Length == 7 && MaintenancePanel.Categories[6] == "Windows Update" && before.Value == "—" && before.Subtitle == "Open to check" && fake.Searches == 0,
                $"WU-01 Maintenance has a seventh card, Windows Update, which does not search before it is opened ({before.Value}, {before.Subtitle}, {fake.Searches} searches)");

            // Opening shows the page at once and searches afterwards, with the searching strip and Stop.
            var searchHold = fake.SearchHold = new TaskCompletionSource();
            maintenance.SelectCategoryForVerification("Windows Update");
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            var searching = view.SearchingForVerification;
            check(view.IsVisible && searching.Shown && searching.Text == "Searching Windows Update…" && maintenance.CardForVerification("Windows Update").Subtitle == "Searching…",
                $"WU-01 opening Windows Update shows its page at once and searches afterwards with the searching strip ({view.IsVisible}, {searching.Shown}, {searching.Text})");
            searchHold.SetResult();
            await view.SearchTaskForVerification;
            UpdateLayout();
            check(fake.Searches == 1 && fake.LastSource == WuSource.WindowsUpdate && !fake.LastSuperseded && !view.SearchingForVerification.Shown,
                $"WU-01 one search of Windows Update without superseded updates (option off by default): {fake.Searches} searches, {fake.LastSource}, superseded {fake.LastSuperseded}");
            check(view.TabCountsForVerification.SequenceEqual(["6", "2", "1", "4"]) && view.ActiveTabForVerification == "Available",
                "WU-01 the Available, Installed, Hidden and History tabs show their counts: " + string.Join(", ", view.TabCountsForVerification));
            check(view.GroupHeadersForVerification.SequenceEqual(["Security: 1", "Cumulative: 1", "Drivers: 1", "Definitions: 1", "Optional and preview: 1", "Other: 1"]),
                "WU-01 Available groups the updates under Security, Cumulative, Drivers, Definitions, Optional and preview, and Other with counts: " + string.Join(", ", view.GroupHeadersForVerification));
            var cumulative = view.PillsForVerification(FakeWindowsUpdateAgent.Cumulative);
            var preview = view.PillsForVerification(FakeWindowsUpdateAgent.Preview);
            string facts = view.FactsForVerification(FakeWindowsUpdateAgent.Cumulative);
            check(cumulative.Contains(("Downloaded", "Accent")) && cumulative.Contains(("Restart needed", "TransferWarn")) && cumulative.Contains(("Mandatory", "TransferWarn")) && cumulative.Contains(("Security Updates", "Muted"))
                    && preview.Contains(("Preview", "Muted")) && facts.Contains("KB5070002") && facts.Contains("Max size ") && facts.Contains(new DateTime(2026, 12, 9).ToString("d")),
                $"WU-01 a row shows its KB, category chip, Max size, date and state pills in their tones: {facts} | " + string.Join(", ", cumulative.Concat(preview).Select(p => p.Text + "=" + p.Tone)));
            var card = maintenance.CardForVerification("Windows Update");
            check(card.Value == "6" && card.Subtitle == "available updates" && card.Segments == 6,
                $"WU-01 the card shows the available updates with a bar of their groups ({card.Value}, {card.Subtitle}, {card.Segments} segments)");
            var none = view.ActionsForVerification;
            check(!none.Install && !none.Download && !none.Hide, "WU-03 nothing is selected on its own: Install, Download only and Hide wait for a choice");
            await S1Verification.Snapshot(this, root, "windows-update-available");

            // WU-03: the review card, then a held install with live progress.
            string[] picked = [FakeWindowsUpdateAgent.Security, FakeWindowsUpdateAgent.Cumulative, FakeWindowsUpdateAgent.Driver];
            view.ChooseForVerification(picked);
            check(view.ActionsForVerification.Install && view.ActionsForVerification.Download && view.ActionsForVerification.Hide, "WU-03 choosing updates enables Install, Download only and Hide");
            view.ReviewForVerification("install");
            UpdateLayout();
            var review = view.ReviewCardForVerification;
            check(review.Shown && review.Title == "Install 3 updates" && review.Lines.Length == 3 && review.Lines.Any(l => l.Contains("[License terms]")) && review.Lines.Count(l => l.Contains("[Restart needed]")) == 2
                    && review.Total.StartsWith("Up to ") && review.Total.Contains("1 with license terms") && review.Go == "Install 3 updates" && fake.Operations.Count == 0,
                $"WU-03 the review card lists each update's KB, size, license terms and restart before anything runs: {review.Title} | {string.Join(" / ", review.Lines)} | {review.Total}");
            await S1Verification.Snapshot(this, root, "windows-update-review");
            var runHold = fake.RunHold = new TaskCompletionSource();
            view.ConfirmForVerification = op => { asked.Add(op); return false; };
            view.ConfirmReviewForVerification();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            UpdateLayout();
            var overall = view.OverallForVerification;
            var downloading = view.RowProgressForVerification(FakeWindowsUpdateAgent.Cumulative);
            check(overall.Shown && overall.Value == 47 && overall.Step == "2 / 3" && overall.Text.StartsWith("Downloading ") && downloading.Shown && downloading.Value == 42 && downloading.Phase == "Downloading 42%" && downloading.Tone == "Accent",
                $"WU-03 an install shows the overall bar with i / N and the row's Downloading n% bar ({overall.Value}, {overall.Step}, {overall.Text}; row {downloading.Value} {downloading.Phase} {downloading.Tone})");
            check(fake.Operations.Count == 1 && fake.Operations[0].Op == "install" && fake.Operations[0].Ids.SequenceEqual(picked),
                "WU-03 Install runs one install operation for exactly the chosen updates");
            await S1Verification.Snapshot(this, root, "windows-update-progress");
            view.StopForVerification();
            check(asked.SequenceEqual(["stop"]) && !fake.RunCancelled, "WU-03 Stop asks first; declining keeps the operation running");
            runHold.SetResult();
            await view.OperationTaskForVerification;
            await view.SearchTaskForVerification;
            UpdateLayout();
            var summary = view.SummaryForVerification;
            check(summary.Pills.SequenceEqual(["1 installed", "1 need a restart", "1 failed"]) && summary.Tones.SequenceEqual(["NetworkAllowed", "TransferWarn", "TransferError"])
                    && summary.Brushes.Zip(summary.Tones).All(b => ReferenceEquals(b.First, TryFindResource(b.Second))) && summary.Note.Contains("0x80070643"),
                "WU-03 the summary shows MAINT-93 pills in their tones and the first failure: " + string.Join(", ", summary.Pills.Zip(summary.Tones).Select(p => p.First + "=" + p.Second)) + " | " + summary.Note);
            var failed = view.PillsForVerification(FakeWindowsUpdateAgent.Driver);
            check(failed.Contains(("Failed", "TransferError")) && view.TabCountsForVerification.SequenceEqual(["4", "4", "1", "4"]),
                "WU-03 the failed update stays in Available with a red Failed pill, the installed ones move to Installed: " + string.Join(", ", view.TabCountsForVerification));
            var banner = view.RestartBannerForVerification;
            check(banner.Shown && banner.Text == "Windows needs a restart to finish 1 update." && ReferenceEquals(banner.Border, TryFindResource("TransferWarn")),
                "WU-03 a result that needs a restart shows the amber restart banner: " + banner.Text);
            view.RestartForVerification();
            check(asked.SequenceEqual(["stop", "restart"]), "WU-03 Restart now asks before restarting (the scenario's answer hook restarts nothing)");
            view.TabForVerification("Installed");
            UpdateLayout();
            var installedPills = view.PillsForVerification(FakeWindowsUpdateAgent.Cumulative);
            check(installedPills.Contains(("Installed, restart needed", "TransferWarn")) && view.PillsForVerification(FakeWindowsUpdateAgent.Security).Contains(("Installed", "NetworkAllowed")),
                "WU-03 the installed updates keep their result pills: " + string.Join(", ", installedPills.Select(p => p.Text + "=" + p.Tone)));
            await S1Verification.Snapshot(this, root, "windows-update-results");

            // WU-05: Uninstall only when every chosen update can be removed.
            var permanent = view.PillsForVerification(FakeWindowsUpdateAgent.Permanent);
            view.ChooseForVerification(FakeWindowsUpdateAgent.Permanent, FakeWindowsUpdateAgent.Removable);
            bool mixed = view.ActionsForVerification.Uninstall;
            view.ChooseForVerification(FakeWindowsUpdateAgent.Removable);
            bool removable = view.ActionsForVerification.Uninstall;
            check(permanent.Contains(("Cannot be uninstalled", "Muted")) && !mixed && removable,
                $"WU-05 a permanent update shows Cannot be uninstalled; Uninstall is enabled only when every chosen update is removable (mixed {mixed}, removable {removable})");
            view.ConfirmForVerification = op => { asked.Add(op); return true; };
            view.UninstallForVerification();
            await view.OperationTaskForVerification;
            await view.SearchTaskForVerification;
            check(asked.Last() == "uninstall" && fake.Operations.Last().Op == "uninstall" && fake.Operations.Last().Ids.SequenceEqual([FakeWindowsUpdateAgent.Removable])
                    && view.SummaryForVerification.Pills.SequenceEqual(["1 need a restart"]),
                "WU-05 Uninstall asks, then removes only the chosen update and reports Removed, restart needed: " + string.Join(", ", view.SummaryForVerification.Pills));

            // WU-04: hide and unhide.
            view.TabForVerification("Hidden");
            view.ChooseForVerification(FakeWindowsUpdateAgent.HiddenOne);
            check(view.ActionsForVerification.Unhide, "WU-04 Hidden lists the hidden update with Unhide");
            view.ActionForVerification("Unhide");
            await view.OperationTaskForVerification;
            await view.SearchTaskForVerification;
            check(fake.Operations.Last().Op == "unhide" && view.TabCountsForVerification[2] == "0", "WU-04 Unhide unhides the chosen update: " + string.Join(", ", view.TabCountsForVerification));

            // WU-06: the history table.
            view.TabForVerification("History");
            UpdateLayout();
            var history = view.HistoryRowsForVerification;
            check(history.Length == 4 && history.Select(h => h.Result).SequenceEqual(["Succeeded", "Succeeded with errors", "Failed", "Aborted"])
                    && history.Select(h => h.Tone).SequenceEqual(["NetworkAllowed", "TransferWarn", "TransferError", "Muted"]) && history[2].Why.StartsWith("0x80070643:") && history[0].Why == "",
                "WU-06 History lists newest first with result pills in their tones and the HRESULT message for failures: " + string.Join(", ", history.Select(h => h.Result + "=" + h.Tone)));
            await S1Verification.Snapshot(this, root, "windows-update-history");
            view.HistoryFilterForVerification("Failed");
            var onlyFailed = view.HistoryRowsForVerification;
            view.HistoryFilterForVerification("All results");
            view.HistorySortForVerification("Title");
            var byTitle = view.HistoryRowsForVerification.Select(h => h.Title).ToArray();
            check(onlyFailed.Length == 1 && onlyFailed[0].Result == "Failed" && byTitle.SequenceEqual(byTitle.Order(StringComparer.CurrentCultureIgnoreCase)),
                "WU-06 History filters by result and sorts by title: " + string.Join(" / ", byTitle));
            view.HistorySortForVerification("Date");

            // WU-01, WU-02: a search error is a red callout with the HRESULT; Microsoft Update offers registration.
            fake.SearchError = true;
            view.TabForVerification("Available");
            view.SourceForVerification("mu");
            await view.SearchTaskForVerification;
            UpdateLayout();
            var error = view.ErrorForVerification;
            check(error.Shown && error.Title == "Windows Update search failed" && error.Text.StartsWith("0x80070422:") && error.Text.Contains("service is disabled") && ReferenceEquals(error.Border, TryFindResource("TransferError"))
                    && view.SourceTagForVerification == "mu" && Settings.WindowsUpdateSource == "mu" && view.RegistrationShownForVerification,
                $"WU-01/WU-02 a search error shows a red callout with its HRESULT and message; Microsoft Update is remembered and offers registration: {error.Text}");
            await S1Verification.Snapshot(this, root, "windows-update-error");
            fake.SearchError = false;
            int operations = fake.Operations.Count;
            await view.RegisterForVerification(true);
            await view.SearchTaskForVerification;
            check(fake.Operations.Count == operations + 1 && fake.Operations.Last().Op == "register" && fake.Registered && fake.LastSource == WuSource.MicrosoftUpdate && !view.RegistrationShownForVerification && !view.ErrorForVerification.Shown,
                $"WU-02 Register Microsoft Update runs elevated, then searches Microsoft Update ({fake.LastSource})");
            check(ReferenceEquals(WindowsUpdate.Current, fake) && fake.Searches == 6, $"WU-10 every search and change went to the fake agent ({fake.Searches} searches, {fake.Operations.Count} operations)");
        }
        finally
        {
            view.ConfirmForVerification = null;
            WindowsUpdate.Current = saved;
            Settings.WindowsUpdateSource = savedSource;
            Settings.WindowsUpdateSuperseded = savedSuperseded;
        }
    }
}

// The fake agent: six available updates (one per group), two installed (one permanent), one hidden and four history entries.
internal sealed class FakeWindowsUpdateAgent : IWindowsUpdateAgent
{
    internal const string Security = "11111111-1111-4111-8111-000000000001", Cumulative = "11111111-1111-4111-8111-000000000002", Driver = "11111111-1111-4111-8111-000000000003",
        Definitions = "11111111-1111-4111-8111-000000000004", Preview = "11111111-1111-4111-8111-000000000005", Tool = "11111111-1111-4111-8111-000000000006",
        Removable = "11111111-1111-4111-8111-000000000007", Permanent = "11111111-1111-4111-8111-000000000008", HiddenOne = "11111111-1111-4111-8111-000000000009";
    internal int Searches;
    internal WuSource LastSource;
    internal bool LastSuperseded, SearchError, RunCancelled, Registered;
    internal TaskCompletionSource SearchHold, RunHold;
    internal readonly List<WuOperation> Operations = [];
    readonly List<WuUpdate> available, installed, hidden;

    internal FakeWindowsUpdateAgent()
    {
        static WuUpdate U(string id, string title, string group, string classification, long size, int day, bool downloaded = false, bool mandatory = false, bool reboot = false,
            bool beta = false, bool installed = false, bool hidden = false, bool uninstallable = false, bool eula = false) =>
            new(id, title, WindowsUpdate.Kb(title), group, classification, "Windows 11", size, new DateTime(2026, 12, day), downloaded, mandatory, reboot, beta, installed, hidden, uninstallable, eula,
                "Fixture update for the scenario.");
        available =
        [
            U(Security, "2026-12 Security Update for Windows 11 (KB5070001)", "Security", "Security Updates", 48L << 20, 9, reboot: true),
            U(Cumulative, "2026-12 Cumulative Update for Windows 11 for x64-based Systems (KB5070002)", "Cumulative", "Security Updates", 812L << 20, 9, downloaded: true, mandatory: true, reboot: true, eula: true),
            U(Driver, "Fixture Display Adapter - 31.0.101.5", "Drivers", "Drivers", 410L << 20, 2),
            U(Definitions, "Security Intelligence Update for Microsoft Defender Antivirus - KB2267602 (Version 1.441.12.0)", "Definitions", "Definition Updates", 92L << 20, 10),
            U(Preview, "2026-11 Cumulative Update Preview for .NET Framework for Windows 11 (KB5070003)", "Optional and preview", "Updates", 71L << 20, 25),
            U(Tool, "Windows Malicious Software Removal Tool x64 - v5.137 (KB890830)", "Other", "Update Rollups", 76L << 20, 9),
        ];
        installed =
        [
            U(Removable, "2026-11 Update for Windows 11 (KB5069001)", "Other", "Updates", 30L << 20, 12, installed: true, uninstallable: true),
            U(Permanent, "2026-11 Servicing Stack Update for Windows 11 (KB5069002)", "Security", "Security Updates", 18L << 20, 12, installed: true),
        ];
        hidden = [U(HiddenOne, "Fixture Audio Driver - 6.0.9", "Drivers", "Drivers", 22L << 20, 1, hidden: true)];
    }

    public async Task<WuSearchResult> Search(WuSource source, bool includeSuperseded, CancellationToken cancel)
    {
        Searches++;
        LastSource = source;
        LastSuperseded = includeSuperseded;
        if (SearchHold != null) { var hold = SearchHold; SearchHold = null; await hold.Task.WaitAsync(cancel); }
        await Task.Yield();
        if (SearchError) throw new WindowsUpdateException(unchecked((int)0x80070422), WindowsUpdateErrors.Describe(unchecked((int)0x80070422)));
        return new([.. available], [.. installed], [.. hidden]);
    }

    public Task<WuHistoryEntry[]> History(CancellationToken cancel) => Task.FromResult<WuHistoryEntry[]>(
    [
        new(new DateTime(2026, 12, 9, 10, 30, 0), "Security Intelligence Update for Microsoft Defender Antivirus - KB2267602 (Version 1.441.10.0)", "KB2267602", "Install", "Succeeded", 0),
        new(new DateTime(2026, 12, 8, 9, 0, 0), "2026-11 Update for Windows 11 (KB5069001)", "KB5069001", "Install", "Succeeded with errors", unchecked((int)0x80240022)),
        new(new DateTime(2026, 12, 7, 18, 45, 0), "Fixture Display Adapter - 31.0.100.9", "", "Install", "Failed", unchecked((int)0x80070643)),
        new(new DateTime(2026, 12, 6, 8, 15, 0), "2026-10 Update for Windows 11 (KB5068001)", "KB5068001", "Uninstall", "Aborted", 0),
    ]);

    public Task<bool> MicrosoftUpdateRegistered(CancellationToken cancel) => Task.FromResult(Registered);

    public async Task<WuOperationResult> Run(WuOperation operation, Action<WuProgress> progress, CancellationToken cancel)
    {
        Operations.Add(operation);
        var ids = operation.Ids;
        var items = new List<WuItemResult>();
        string Title(string id) => available.Concat(installed).Concat(hidden).FirstOrDefault(u => u.Id == id)?.Title ?? "";
        switch (operation.Op)
        {
            case "install":
                progress(new(0, ids.Length, ids[0], "Installing", 100, 33));
                progress(new(1, ids.Length, ids[1], "Downloading", 42, 47));
                if (RunHold != null)
                {
                    var hold = RunHold;
                    RunHold = null;
                    try { await hold.Task.WaitAsync(cancel); }
                    catch (OperationCanceledException) { RunCancelled = true; }
                }
                items.Add(new(ids[0], Title(ids[0]), "Installed", 0, ""));
                items.Add(new(ids[1], Title(ids[1]), "InstalledRestart", 0, ""));
                for (int i = 2; i < ids.Length; i++)
                    items.Add(RunCancelled ? new WuItemResult(ids[i], Title(ids[i]), "NotStarted", 0, "") : new WuItemResult(ids[i], Title(ids[i]), "Failed", unchecked((int)0x80070643), WindowsUpdateErrors.Describe(unchecked((int)0x80070643))));
                foreach (var done in items.Where(i => i.Result is "Installed" or "InstalledRestart"))
                {
                    var update = available.Single(u => u.Id == done.Id);
                    available.Remove(update);
                    installed.Add(update with { Installed = true, Uninstallable = true });
                }
                return new([.. items], true, RunCancelled);
            case "uninstall":
                progress(new(0, ids.Length, ids[0], "Removing", 0, 0));
                await Task.Yield();
                foreach (string id in ids) { items.Add(new(id, Title(id), "RemovedRestart", 0, "")); installed.RemoveAll(u => u.Id == id); }
                return new([.. items], true, false);
            case "unhide":
                foreach (string id in ids)
                {
                    items.Add(new(id, Title(id), "Shown", 0, ""));
                    var update = hidden.Single(u => u.Id == id);
                    hidden.Remove(update);
                    available.Add(update with { Hidden = false });
                }
                return new([.. items], false, false);
            case "hide":
                foreach (string id in ids) items.Add(new(id, Title(id), "Hidden", 0, ""));
                return new([.. items], false, false);
            case "register":
                Registered = true;
                return new([new(WindowsUpdate.MicrosoftUpdateService, "Microsoft Update", "Registered", 0, "")], false, false);
            case "unregister":
                Registered = false;
                return new([new(WindowsUpdate.MicrosoftUpdateService, "Microsoft Update", "Unregistered", 0, "")], false, false);
            default:
                throw new InvalidOperationException("Unknown Windows Update operation " + operation.Op);
        }
    }
}
#endif
