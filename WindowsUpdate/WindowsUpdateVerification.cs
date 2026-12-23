#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FileExplorer;

// #48 WU-10: the Windows Update page against a fake agent. Nothing searches, installs, hides, removes or registers
// anything on this PC: WindowsUpdate.Current is the fake for the whole block and the real agent comes back afterwards.
// S166: the policies write only a test-owned HKEY_CURRENT_USER key with a scratch journal (WindowsUpdatePolicies.UseFixture);
// the offline scan file, manual downloads and installs from a folder are the fake's, inside the scenario's scratch folder.
public partial class MainWindow
{
    internal async Task VerifyWindowsUpdate(string root, Action<bool, string> check)
    {
        var saved = WindowsUpdate.Current;
        var fake = new FakeWindowsUpdateAgent { Root = root };
        WindowsUpdate.Current = fake;
        string savedSource = Settings.WindowsUpdateSource;
        bool savedSuperseded = Settings.WindowsUpdateSuperseded, savedManual = Settings.WindowsUpdateManual;
        string savedFolder = Settings.WindowsUpdateFolder;
        string fixtureKey = @"Software\PathweftTests\WindowsUpdatePolicies-" + Guid.NewGuid().ToString("N");
        Settings.WindowsUpdateSource = "wu";
        Settings.WindowsUpdateSuperseded = false;
        Settings.WindowsUpdateManual = false;
        var view = maintenance.UpdateViewForVerification;
        var asked = new List<string>();
        view.DownloadsSizeForVerification = 3L << 30;
        try
        {
            Width = 1400;
            Height = 850;
            UpdateLayout();
            var before = maintenance.CardForVerification("Windows Update");
            check(MaintenancePanel.Categories.Length == 7 && MaintenancePanel.Categories[0] == "Windows Update" && before.Value == "—" && before.Subtitle == "Open to check" && fake.Searches == 0,
                $"WU-01 Maintenance has a Windows Update card, first since MAINT-110, which does not search before it is opened ({before.Value}, {before.Subtitle}, {fake.Searches} searches)");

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
            check(view.TabCountsForVerification.SequenceEqual(["6", "2", "1", "4", ""]) && view.ActiveTabForVerification == "Available",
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
            var free = view.FreeDownloadsForVerification;
            check(free.Shown && free.Text == $"Free {MainWindow.Fmt(3L << 30)} of update downloads…",
                $"MAINT-96 after a search the page offers to free Windows Update's downloaded files with their size ({free.Shown}, {free.Text})");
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
                    && review.Total.StartsWith("Up to ") && review.Total.Contains(" to download · 1 with license terms · Restart needed") && review.Go == "Install 3 updates" && fake.Operations.Count == 0,
                $"WU-03 the review card lists each update's KB, size, license terms and restart before anything runs: {review.Title} | {string.Join(" / ", review.Lines)} | {review.Total}");
            await S1Verification.Snapshot(this, root, "windows-update-review");
            var runHold = fake.RunHold = new TaskCompletionSource();
            view.ConfirmForVerification = op => { asked.Add(op); return false; };
            view.ConfirmReviewForVerification();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            UpdateLayout();
            var overall = view.OverallForVerification;
            var downloading = view.RowProgressForVerification(FakeWindowsUpdateAgent.Cumulative);
            check(overall.Shown && overall.Value == 47 && overall.Step == "2 / 3" && overall.Phase == "Downloading" && overall.Percent == "47%" && overall.Text.Length > 0 && downloading.Shown && downloading.Value == 42 && downloading.Phase == "Downloading 42%" && downloading.Tone == "Accent",
                $"WU-03/WU-15 an install shows the overall bar with i / N, a phase chip and its percent, and the row's Downloading n% bar ({overall.Value}, {overall.Step}, {overall.Phase} {overall.Percent}, {overall.Text}; row {downloading.Value} {downloading.Phase} {downloading.Tone})");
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
            var failedCallout = view.ErrorForVerification;
            check(summary.Pills.SequenceEqual(["1 installed", "1 need a restart", "1 failed"]) && summary.Tones.SequenceEqual(["NetworkAllowed", "TransferWarn", "TransferError"])
                    && summary.Brushes.Zip(summary.Tones).All(b => ReferenceEquals(b.First, TryFindResource(b.Second))) && summary.Note == ""
                    && failedCallout.Shown && failedCallout.Title == "Fixture Display Adapter - 31.0.101.5" && failedCallout.Text.StartsWith("0x80070643:") && ReferenceEquals(failedCallout.Border, TryFindResource("TransferError")),
                "WU-03/WU-15 the summary shows MAINT-93 pills in their tones; the first failure is a red callout titled with the update, kept after the search that follows: " + string.Join(", ", summary.Pills.Zip(summary.Tones).Select(p => p.First + "=" + p.Second)) + " | " + failedCallout.Title + ": " + failedCallout.Text);
            var failed = view.PillsForVerification(FakeWindowsUpdateAgent.Driver);
            check(failed.Contains(("Failed", "TransferError")) && view.TabCountsForVerification.SequenceEqual(["4", "4", "1", "4", ""]),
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

            // WU-07: the Policies tab against the test-owned key.
            string journal = Path.Combine(root, "wu-policies", "changes.json");
            Directory.CreateDirectory(Path.GetDirectoryName(journal));
            using (WindowsUpdatePolicies.UseFixture(fixtureKey, journal))
            {
                string Under(string path) => fixtureKey + "\\" + path;
                object Value(string path, string name) { using var key = Registry.CurrentUser.OpenSubKey(Under(path)); return key?.GetValue(name); }
                void Write(string path, string name, object value) { using var key = Registry.CurrentUser.CreateSubKey(Under(path)); key.SetValue(name, value); }
                const string Au = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", Update = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", Explorer = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer";
                view.EditionForVerification = ("Professional", 26300, false);
                // The facilitator services' keys as Windows sets them, so that row reads Windows default.
                Write(@"SYSTEM\CurrentControlSet\Services\UsoSvc", "Start", 2);
                Write(@"SYSTEM\CurrentControlSet\Services\WaaSMedicSvc", "Start", 3);
                view.TabForVerification("Policies");
                UpdateLayout();
                var au = view.PolicyCardForVerification("au");
                var tabActions = view.ManualActionsForVerification;
                check(au.Now == "Now: Windows default" && au.NowTone == "Muted" && au.Saved == "" && au.Pending == "Windows default" && !au.Apply && !au.Restore
                        && au.Recommended == "Recommended: Download, notify before install" && !tabActions.Install && !tabActions.DownloadFilesShown && !tabActions.InstallFolderShown
                        && !view.PolicyNotesForVerification.Any(n => n.Contains("Home")) && view.TabsFitForVerification,
                    $"WU-07 the Policies tab (shown whole in the tab strip: {view.TabsFitForVerification}) shows each policy's state, the recommended state and no update actions ({au.Now}, {au.NowTone}, {au.Recommended}, apply {au.Apply}, restore {au.Restore})");
                view.PolicyChooseForVerification("au", "Download, notify before install");
                var pending = view.PolicyCardForVerification("au");
                check(pending.Pending == "Download, notify before install" && pending.Apply && Value(Au, "AUOptions") == null,
                    "WU-07 choosing a state only marks it; nothing is written before Apply");
                await view.PolicyApplyForVerification("au");
                UpdateLayout();
                au = view.PolicyCardForVerification("au");
                var setSummary = view.SummaryForVerification;
                check(au.Now == "Now: Download, notify before install" && au.NowTone == "NetworkAllowed" && au.Saved == "Original saved" && au.SavedTone == "Accent" && au.Restore && !au.Apply
                        && Value(Au, "NoAutoUpdate") is 0 && Value(Au, "AUOptions") is 3 && setSummary.Pills.SequenceEqual(["Automatic updates", "Policy set"]) && setSummary.Tones.SequenceEqual(["Muted", "NetworkAllowed"]),
                    $"WU-07 Apply sets the policy through the administrator path, saves the original and shows the recommended state in green ({au.Now}, {au.Saved}, {string.Join(", ", setSummary.Pills)})");
                // A value set outside Pathweft: custom, amber, with what is set.
                Write(Update, "ExcludeWUDriversInQualityUpdate", 5);
                Write(Explorer, "SettingsPageVisibility", "hide:bluetooth");
                view.TabForVerification("Policies");
                UpdateLayout();
                var drivers = view.PolicyCardForVerification("drivers");
                var settingsPage = view.PolicyCardForVerification("settings");
                check(drivers.Now == "Now: Custom value" && drivers.NowTone == "TransferWarn" && drivers.Saved == Maintenance.OutsideState && drivers.SavedTone == "TransferWarn"
                        && drivers.Detail.Contains("ExcludeWUDriversInQualityUpdate = 5") && drivers.Pending == "" && !drivers.Apply
                        && settingsPage.Now == "Now: Shown" && settingsPage.Saved == Maintenance.OutsideState && settingsPage.Detail.Contains("hide:bluetooth"),
                    $"WU-07 a policy set outside Pathweft reads as a custom value in amber with what is set ({drivers.Now}, {drivers.Saved}, {drivers.Detail}; {settingsPage.Now}, {settingsPage.Detail})");
                await S1Verification.Snapshot(this, root, "windows-update-policies");
                // Another state keeps the first original; a change outside Pathweft since then is refused.
                view.PolicyChooseForVerification("au", "Off");
                await view.PolicyApplyForVerification("au");
                var auRecord = Maintenance.Undo(journal).GetValueOrDefault(WindowsUpdatePolicies.IdOf("au"));
                check(Value(Au, "NoAutoUpdate") is 1 && Value(Au, "AUOptions") == null && auRecord != null && auRecord.Before.All(b => !b.Exists),
                    "WU-07 choosing another state later keeps the values from before Pathweft's first change");
                Write(Au, "AUOptions", 4);
                view.PolicyChooseForVerification("au", "Notify before download");
                await view.PolicyApplyForVerification("au");
                var refused = view.ErrorForVerification;
                check(refused.Shown && refused.Title == "Automatic updates not changed" && refused.Text.Contains("changed outside Pathweft") && view.SummaryForVerification.Pills.SequenceEqual(["Failed"])
                        && Value(Au, "AUOptions") is 4 && view.SearchError == null,
                    "WU-07 a policy changed outside Pathweft since Pathweft set it is not overwritten: " + refused.Text);
                using (var key = Registry.CurrentUser.OpenSubKey(Under(Au), true)) key.DeleteValue("AUOptions");
                await view.PolicyRestoreForVerification("au");
                au = view.PolicyCardForVerification("au");
                check(au.Now == "Now: Windows default" && au.Saved == "" && Value(Au, "NoAutoUpdate") == null && !Maintenance.Undo(journal).ContainsKey(WindowsUpdatePolicies.IdOf("au"))
                        && view.SummaryForVerification.Pills.SequenceEqual(["Automatic updates", "Original restored"]),
                    $"WU-07 Restore puts back the values from before Pathweft and forgets the saved state ({au.Now})");
                // The drivers row keeps the old Windows tweak's journal identity.
                view.PolicyChooseForVerification("drivers", "Exclude");
                await view.PolicyApplyForVerification("drivers");
                bool driversSaved = Maintenance.Undo(journal).ContainsKey("tweak:" + Maintenance.Id("tweak", "Drivers in Windows Update"));
                bool excluded = Value(Update, "ExcludeWUDriversInQualityUpdate") is 1;
                await view.PolicyRestoreForVerification("drivers");
                check(driversSaved && excluded && Value(Update, "ExcludeWUDriversInQualityUpdate") is 5,
                    "WU-07 the drivers policy is journaled under the former Windows tweak's identity and Restore puts back the value set outside Pathweft");
                // Hiding the Settings page keeps the other hidden pages.
                view.PolicyChooseForVerification("settings", "Hidden");
                await view.PolicyApplyForVerification("settings");
                object hiddenList = Value(Explorer, "SettingsPageVisibility");
                settingsPage = view.PolicyCardForVerification("settings");
                await view.PolicyRestoreForVerification("settings");
                check(hiddenList as string == "hide:bluetooth;windowsupdate" && settingsPage.Now == "Now: Hidden" && Value(Explorer, "SettingsPageVisibility") as string == "hide:bluetooth",
                    $"WU-07 hiding the Windows Update page keeps the other hidden pages, and Restore returns the list ({hiddenList})");
                check(WindowsUpdatePolicies.SetHidden("showonly:display;windowsupdate", "windowsupdate", true) == "showonly:display" && WindowsUpdatePolicies.IsHidden("showonly:display", "windowsupdate")
                        && WindowsUpdatePolicies.SetHidden("showonly:display", "windowsupdate", false) == "showonly:display;windowsupdate" && WindowsUpdatePolicies.SetHidden("hide:windowsupdate", "windowsupdate", false) == ""
                        && !WindowsUpdatePolicies.IsHidden("", "windowsupdate"),
                    "WU-07 the Settings page list follows the fork's hide: and showonly: forms");
                // WU-11: Install on a schedule, from a journal record saved before the row managed the day and hour.
                check(WindowsUpdatePolicies.Schedule("scheduled:7:23") == (7, 23) && WindowsUpdatePolicies.Schedule("scheduled") == (0, 3) && WindowsUpdatePolicies.ScheduleText(0, 3) == "Every day at 03:00"
                        && WindowsUpdatePolicies.ScheduleText(2, 14) == "Every Monday at 14:00" && Throws(() => WindowsUpdatePolicies.Schedule("scheduled:8:0")) && Throws(() => WindowsUpdatePolicies.Edits("drivers", "exclude:1:2")),
                    "WU-11 a schedule is a day (every day or Sunday to Saturday) and an hour; anything else is refused");
                static bool Throws(Action action) { try { action(); return false; } catch (ArgumentException) { return true; } }
                string auId = WindowsUpdatePolicies.IdOf("au");
                var oldAfter = WindowsUpdatePolicies.Edits("au", "download").Take(2).ToArray();
                var oldBefore = WindowsUpdatePolicies.Targets("au").Take(2).Select(t => t.Read()).ToArray();
                foreach (var edit in oldAfter) edit.Write();
                var records = Maintenance.Undo(journal);
                records[auId] = new MaintenanceUndo(auId, oldBefore, oldAfter, Phase: "applied");
                Maintenance.Save(records, journal);
                view.TabForVerification("Policies");
                UpdateLayout();
                au = view.PolicyCardForVerification("au");
                bool pickersBefore = view.ScheduleShownForVerification("au");
                view.PolicyChooseForVerification("au", "Install on a schedule");
                bool pickers = view.ScheduleShownForVerification("au");
                view.ScheduleForVerification("au", 2, 4);
                string applyLabel = view.ApplyLabelForVerification("au");
                check(au.Now == "Now: Download, notify before install" && au.Saved == "Original saved" && !pickersBefore && pickers && applyLabel == "Apply: Install on a schedule, every monday at 04:00",
                    $"WU-11 Automatic updates offers Install on a schedule with day and hour pickers, and Apply names the schedule ({applyLabel})");
                await view.PolicyApplyForVerification("au");
                au = view.PolicyCardForVerification("au");
                var migrated = Maintenance.Undo(journal).GetValueOrDefault(auId);
                check(Value(Au, "NoAutoUpdate") is 0 && Value(Au, "AUOptions") is 4 && Value(Au, "ScheduledInstallDay") is 2 && Value(Au, "ScheduledInstallTime") is 4
                        && au.Now == "Now: Install on a schedule" && au.NowTone == "Muted" && au.Detail == "Every Monday at 04:00"
                        && migrated != null && migrated.Before.Length == 4 && migrated.After.Length == 4 && migrated.Before.All(b => !b.Exists),
                    $"WU-11 Apply writes AUOptions 4 with the day and hour; a record saved before the schedule existed keeps its original values ({au.Now}, {au.Detail}, {migrated?.Before.Length} saved)");
                // WU-12: the facilitator services, on fixture service keys under the test-owned key.
                const string Uso = @"SYSTEM\CurrentControlSet\Services\UsoSvc", Medic = @"SYSTEM\CurrentControlSet\Services\WaaSMedicSvc";
                Write(Uso, "Start", 2);
                Write(Medic, "Start", 3);
                view.TabForVerification("Policies");
                var facilitators = view.PolicyCardForVerification("facilitators");
                view.PolicyChooseForVerification("facilitators", "Disabled");
                await view.PolicyApplyForVerification("facilitators");
                bool denied = WindowsUpdatePolicies.SystemDenied("facilitators");
                var disabledCard = view.PolicyCardForVerification("facilitators");
                check(facilitators.Now == "Now: Windows default" && facilitators.NowTone == "NetworkAllowed" && Value(Uso, "Start") is 4 && Value(Medic, "Start") is 4 && denied
                        && disabledCard.Now == "Now: Disabled" && disabledCard.Saved == "Original saved",
                    $"WU-12 disabling the update facilitators sets both services to Disabled and denies SYSTEM their keys, with the original saved ({facilitators.Now} -> {disabledCard.Now}, denied {denied})");
                // WU-13: blocking the Windows Update servers.
                view.PolicyChooseForVerification("block", "Blocked");
                await view.PolicyApplyForVerification("block");
                check(Value(Update, "DoNotConnectToWindowsUpdateInternetLocations") is 1 && Value(Update, "WUServer") as string == "\" \"" && Value(Update, "WUStatusServer") as string == "\" \""
                        && Value(Update, "UpdateServiceUrlAlternate") as string == "\" \"" && Value(Au, "UseWUServer") is 1 && view.PolicyCardForVerification("block").Now == "Now: Blocked",
                    "WU-13 blocking the servers points Windows Update at an empty server and stops it reaching Microsoft");
                // WU-14: outside Policies the mode pill shows the three; clicking it opens Policies.
                view.TabForVerification("Available");
                UpdateLayout();
                var mode = view.ModeForVerification;
                view.ModeClickForVerification();
                check(mode.SequenceEqual([("Updates: Install on a schedule", "Muted"), ("Facilitators disabled", "TransferWarn"), ("Servers blocked", "TransferError")])
                        && view.ActiveTabForVerification == "Policies" && view.ModeForVerification.Length == 0,
                    "WU-14 the mode pill shows how updates are managed and opens Policies: " + string.Join(", ", mode.Select(m => m.Text + "=" + m.Tone)));
                await S1Verification.Snapshot(this, root, "windows-update-schedule");
                await view.PolicyRestoreForVerification("block");
                await view.PolicyRestoreForVerification("facilitators");
                await view.PolicyRestoreForVerification("au");
                check(Value(Update, "WUServer") == null && Value(Au, "UseWUServer") == null && Value(Update, "DoNotConnectToWindowsUpdateInternetLocations") == null
                        && Value(Uso, "Start") is 2 && Value(Medic, "Start") is 3 && !WindowsUpdatePolicies.SystemDenied("facilitators")
                        && Value(Au, "AUOptions") == null && Value(Au, "ScheduledInstallDay") == null && !Maintenance.Undo(journal).ContainsKey(auId),
                    "WU-11..WU-13 Restore puts back the original values and the services' original permissions");
                view.TabForVerification("Available");
                UpdateLayout();
                check(view.ModeForVerification.SequenceEqual([("Updates: Windows default", "Muted")]), "WU-14 with nothing set the mode pill shows Windows default alone: " + string.Join(", ", view.ModeForVerification.Select(m => m.Text)));
                view.EditionForVerification = ("Core", 26300, true);
                view.TabForVerification("Policies");
                check(view.PolicyNotesForVerification.Any(n => n.StartsWith("Windows 11 Home ignores these policies")), "WU-07 on Windows 11 Home the tab says these policies are ignored");
                view.EditionForVerification = null;
            }

            // WU-08: the offline scan file downloads with a determinate bar, then the administrator session scans with it.
            view.TabForVerification("Available");
            var cabHold = fake.CabHold = new TaskCompletionSource();
            int searches = fake.Searches;
            view.SourceForVerification("offline");
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            UpdateLayout();
            var cabBar = view.SearchBarForVerification;
            check(cabBar.Shown && !cabBar.Indeterminate && cabBar.Value == 50 && cabBar.Text.StartsWith("Downloading the offline scan file… ") && cabBar.Text.Contains(" of ") && view.SourceTagForVerification == "offline",
                $"WU-08 the offline scan file downloads with a determinate bar ({cabBar.Indeterminate}, {cabBar.Value}, {cabBar.Text})");
            await S1Verification.Snapshot(this, root, "windows-update-offline");
            cabHold.SetResult();
            await view.SearchTaskForVerification;
            UpdateLayout();
            var offlineActions = view.ManualActionsForVerification;
            check(fake.CabUpdates == 1 && fake.Operations.Last().Op == "offline-search" && fake.Searches == searches && Settings.WindowsUpdateSource == "offline"
                    && view.SummaryForVerification.Pills.First().StartsWith("Offline scan file of ") && view.SummaryForVerification.Pills.Last().StartsWith("Searched ")
                    && view.SummaryForVerification.Note.Contains("Turn on Manual download") && !offlineActions.Install && !offlineActions.Hide && !offlineActions.DownloadFilesShown
                    && !view.SearchBarForVerification.Shown && view.SearchBarForVerification.Indeterminate,
                "WU-08/WU-15 the scan runs in the administrator session; what it finds is listed without Install or Hide, the footer naming the scan file: " + string.Join(", ", view.SummaryForVerification.Pills) + " | " + view.SummaryForVerification.Note);

            // WU-09: manual download into a folder, then install from that folder.
            view.ManualForVerification(true);
            // Ticks from the earlier install checks stay on updates the offline scan lists again; start with none ticked.
            view.ActionForVerification("Clear selection");
            var manualActions = view.ManualActionsForVerification;
            check(Settings.WindowsUpdateManual && manualActions.DownloadFilesShown && !manualActions.DownloadFiles && manualActions.InstallFolderShown && manualActions.InstallFolder,
                $"WU-09 Manual download shows Download files (waiting for a choice) and Install from folder {manualActions}");
            string incomplete = Path.Combine(root, "wu-manual-incomplete"), complete = Path.Combine(root, "wu-manual-complete");
            Directory.CreateDirectory(incomplete);
            Directory.CreateDirectory(complete);
            string folderAnswer = incomplete;
            view.FolderForVerification = _ => folderAnswer;
            fake.FailUrl = "kb890830";
            view.ChooseForVerification(FakeWindowsUpdateAgent.Driver, FakeWindowsUpdateAgent.Preview, FakeWindowsUpdateAgent.Tool);
            view.ActionForVerification("Download files…");
            await view.OperationTaskForVerification;
            UpdateLayout();
            var manifest = WindowsUpdateFolder.Read(incomplete);
            var manualSummary = view.SummaryForVerification;
            check(view.PillsForVerification(FakeWindowsUpdateAgent.Preview).Contains(("Files downloaded", "Accent")) && view.PillsForVerification(FakeWindowsUpdateAgent.Driver).Contains(("Skipped", "TransferWarn"))
                    && view.PillsForVerification(FakeWindowsUpdateAgent.Tool).Contains(("Failed", "TransferError")) && File.Exists(Path.Combine(incomplete, "KB5070003", "windows11.0-kb5070003-x64.msu"))
                    && manualSummary.Pills.SequenceEqual(["1 downloaded", "1 skipped", "1 failed", "Install from folder refused for this folder"]) && manualSummary.Tones.SequenceEqual(["Accent", "TransferWarn", "TransferError", "TransferWarn"])
                    && manifest != null && manifest.Downloaded.Length == 1 && manifest.Skipped.Length == 1 && manifest.Failed.Length == 1
                    && Settings.WindowsUpdateFolder == incomplete && view.ErrorForVerification.Shown && view.ErrorForVerification.Title.Contains("KB890830")
                    && view.RowReasonForVerification(FakeWindowsUpdateAgent.Driver).StartsWith("Windows Update gives no download address"),
                "WU-09 Download files fetches each update's files into a KB folder and records what was skipped or failed, each row showing why: " + string.Join(", ", manualSummary.Pills) + " | " + manualSummary.Note + " | " + view.RowReasonForVerification(FakeWindowsUpdateAgent.Driver));
            await S1Verification.Snapshot(this, root, "windows-update-manual");
            int beforeFolder = fake.Operations.Count;
            view.ActionForVerification("Install from folder…");
            var refusedFolder = view.ErrorForVerification;
            check(refusedFolder.Shown && refusedFolder.Title == "Install from folder refused" && refusedFolder.Text.Contains("1 update was skipped") && refusedFolder.Text.Contains("1 failed")
                    && !view.ReviewCardForVerification.Shown && fake.Operations.Count == beforeFolder && view.SearchError == null,
                "WU-09 Install from folder is refused while the folder's download skipped or failed an update: " + refusedFolder.Text);
            folderAnswer = complete;
            fake.FailUrl = null;
            view.ChooseForVerification(FakeWindowsUpdateAgent.Preview, FakeWindowsUpdateAgent.Tool);
            view.ActionForVerification("Download files…");
            await view.OperationTaskForVerification;
            view.ActionForVerification("Install from folder…");
            UpdateLayout();
            var folderReview = view.ReviewCardForVerification;
            check(folderReview.Shown && folderReview.Title == "Install 2 update files" && view.FolderFieldForVerification == complete && folderReview.Lines.Length == 2
                    && folderReview.Lines.Any(l => l.StartsWith(Path.Combine("KB5070003", "windows11.0-kb5070003-x64.msu")) && l.Contains("[Update package · wusa]"))
                    && folderReview.Lines.Any(l => l.Contains("[Program]")) && folderReview.Go == "Install 2 files" && folderReview.Total.EndsWith(" in 2 files · Silent, in this order · Restart may be needed") && fake.Operations.Count == beforeFolder && !view.ErrorForVerification.Shown,
                $"WU-09 a complete folder is reviewed first: each file, its kind and size ({folderReview.Title} | {string.Join(" / ", folderReview.Lines)} | {folderReview.Total})");
            await S1Verification.Snapshot(this, root, "windows-update-folder-review");
            view.ConfirmReviewForVerification();
            await view.OperationTaskForVerification;
            await view.SearchTaskForVerification;
            UpdateLayout();
            var folderRun = fake.Operations.LastOrDefault(o => o.Op == "install-folder");
            var folderResults = view.ReviewCardForVerification;
            var folderButtons = view.ReviewButtonsForVerification;
            var folderSummary = view.SummaryForVerification;
            check(folderRun != null && folderRun.Ids.SequenceEqual([complete]) && folderResults.Shown && folderResults.Title == "Installed from folder" && folderResults.Total == "1 installed · 1 failed · Restart needed" 
                    && folderResults.Lines.Any(l => l.Contains("[Installed, restart needed]")) && folderResults.Lines.Any(l => l.Contains("[Failed]") && l.Contains("does not apply"))
                    && !folderButtons.Go && folderButtons.Cancel == "Close" && view.RestartBannerForVerification.Shown && folderSummary.Pills.SequenceEqual(["1 need a restart", "1 failed"]),
                $"WU-09 Install from folder runs elevated and lists each file's result in the card, with the restart banner: {string.Join(" / ", folderResults.Lines)} | {string.Join(", ", folderSummary.Pills)}");
            await S1Verification.Snapshot(this, root, "windows-update-folder-results");
            view.ManualForVerification(false);
            view.DownloadsSizeForVerification = 0;
            view.SourceForVerification("wu");
            await view.SearchTaskForVerification;
            check(!view.FreeDownloadsForVerification.Shown, "MAINT-96 with no update downloads the free button is hidden");
            check(!view.ManualActionsForVerification.DownloadFilesShown && view.ManualActionsForVerification.Install && view.SourceTagForVerification == "wu" && !Settings.WindowsUpdateManual,
                "WU-09 turning Manual download off and choosing Windows Update again restores the usual actions");
            check(ReferenceEquals(WindowsUpdate.Current, fake) && fake.Searches == 7 && fake.Downloads.All(d => d.StartsWith(root, StringComparison.OrdinalIgnoreCase)),
                $"WU-10 every search, download and change went to the fake agent inside the scenario's folder ({fake.Searches} searches, {fake.Operations.Count} operations, {fake.Downloads.Count} downloads)");
        }
        finally
        {
            view.ConfirmForVerification = null;
            view.FolderForVerification = null;
            view.EditionForVerification = null;
            view.DownloadsSizeForVerification = null;
            WindowsUpdate.Current = saved;
            Settings.WindowsUpdateSource = savedSource;
            Settings.WindowsUpdateSuperseded = savedSuperseded;
            Settings.WindowsUpdateManual = savedManual;
            Settings.WindowsUpdateFolder = savedFolder;
            Registry.CurrentUser.DeleteSubKeyTree(fixtureKey, false);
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
    internal TaskCompletionSource SearchHold, RunHold, CabHold;
    internal readonly List<WuOperation> Operations = [];
    internal readonly List<string> Downloads = [];
    internal string Root, FailUrl;
    internal int CabUpdates;
    readonly List<WuUpdate> available, installed, hidden;

    internal FakeWindowsUpdateAgent()
    {
        static WuUpdate U(string id, string title, string group, string classification, long size, int day, bool downloaded = false, bool mandatory = false, bool reboot = false,
            bool beta = false, bool installed = false, bool hidden = false, bool uninstallable = false, bool eula = false, string[] files = null) =>
            new(id, title, WindowsUpdate.Kb(title), group, classification, "Windows 11", size, new DateTime(2026, 12, day), downloaded, mandatory, reboot, beta, installed, hidden, uninstallable, eula,
                "Fixture update for the scenario.", "", files ?? []);
        available =
        [
            U(Security, "2026-12 Security Update for Windows 11 (KB5070001)", "Security", "Security Updates", 48L << 20, 9, reboot: true),
            U(Cumulative, "2026-12 Cumulative Update for Windows 11 for x64-based Systems (KB5070002)", "Cumulative", "Security Updates", 812L << 20, 9, downloaded: true, mandatory: true, reboot: true, eula: true),
            U(Driver, "Fixture Display Adapter - 31.0.101.5", "Drivers", "Drivers", 410L << 20, 2),
            U(Definitions, "Security Intelligence Update for Microsoft Defender Antivirus - KB2267602 (Version 1.441.12.0)", "Definitions", "Definition Updates", 92L << 20, 10),
            U(Preview, "2026-11 Cumulative Update Preview for .NET Framework for Windows 11 (KB5070003)", "Optional and preview", "Updates", 71L << 20, 25,
                files: ["https://fixture.invalid/d/windows11.0-kb5070003-x64.msu"]),
            U(Tool, "Windows Malicious Software Removal Tool x64 - v5.137 (KB890830)", "Other", "Update Rollups", 76L << 20, 9, files: ["https://fixture.invalid/d/windows-kb890830-x64-v5.137.exe"]),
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

    // The offline scan file: reports half of 700 MB, waits when held, and never touches the real cache.
    public async Task<WuCab> UpdateOfflineCab(Action<long, long> progress, CancellationToken cancel)
    {
        CabUpdates++;
        progress(350L << 20, 700L << 20);
        if (CabHold != null) { var hold = CabHold; CabHold = null; await hold.Task.WaitAsync(cancel); }
        await Task.Yield();
        return new(Path.Combine(Root, "fixture-wsusscn2.cab"), 700L << 20, new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc), CabUpdates == 1);
    }

    // A manual download writes a few fixture bytes, only inside the scenario's folder; FailUrl fails matching addresses.
    public async Task DownloadFile(string url, string path, Action<long, long> progress, CancellationToken cancel)
    {
        if (Root == null || !Path.GetFullPath(path).StartsWith(Path.GetFullPath(Root), StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException("The fake agent writes only inside the scenario's folder");
        Downloads.Add(path);
        progress(512, 1024);
        await Task.Yield();
        if (FailUrl != null && url.Contains(FailUrl, StringComparison.OrdinalIgnoreCase)) throw new IOException("Fixture download failed (HTTP 404)");
        await File.WriteAllTextAsync(path, "Pathweft fixture update file", cancel);
        progress(1024, 1024);
    }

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
            case "offline-search":
                await Task.Yield();
                return new([], false, false, new([.. available], [.. installed], [.. hidden]));
            case "install-folder":
                {
                    // .msu installs and needs a restart; anything else does not apply.
                    string folder = ids[0];
                    var files = WindowsUpdate.FolderFiles(folder);
                    for (int i = 0; i < files.Length; i++)
                    {
                        string id = Path.GetRelativePath(folder, files[i]);
                        progress(new(i, files.Length, id, "Installing", 0, i * 100 / files.Length));
                        items.Add(files[i].EndsWith(".msu", StringComparison.OrdinalIgnoreCase)
                            ? new WuItemResult(id, Path.GetFileName(files[i]), "InstalledRestart", 0, "Installed; Windows needs a restart to finish.")
                            : new WuItemResult(id, Path.GetFileName(files[i]), "Failed", unchecked((int)0x80240017), "The update does not apply to this PC."));
                    }
                    await Task.Yield();
                    return new([.. items], items.Any(i => i.Result == "InstalledRestart"), false);
                }
            default:
                throw new InvalidOperationException("Unknown Windows Update operation " + operation.Op);
        }
    }
}
#endif
