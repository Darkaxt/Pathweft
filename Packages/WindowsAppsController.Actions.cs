using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// The action bar and package operations, options, ignores, forks and their dialogs (split from
// WindowsAppsController.cs, audit issue 143).
internal sealed partial class WindowsAppsController
{
    internal void RebuildActionBar()
    {
        host.RefreshActions();
        ActionBar.Children.Clear();
        if (host.Category != "Windows apps") return;
        var checkedRows = CheckedRows();
        var focused = FocusedRow() ?? (checkedRows.Length == 1 ? checkedRows[0] : null);
        var caps = focused?.Entry != null ? PackageEngine.GetAdapter(focused.Entry.Manager).Capabilities : new PackageCapabilities();

        Button Btn(string label, Action click, bool enabled = true)
        {
            var b = new Button { Content = label, MinHeight = 32, Margin = new(0, 0, 8, 6), IsEnabled = enabled };
            b.SetResourceReference(FrameworkElement.StyleProperty, "AuxiliaryAction");
            AutomationProperties.SetName(b, label);
            b.Click += (_, _) => click();
            ActionBar.Children.Add(b);
            return b;
        }

        if (ActiveTab == WindowsAppsTab.Discover)
        {
            Btn("Install", () => RunOperation([focused], PackageOperationKind.Install, new()), focused?.Entry != null);
            Btn($"Install selected ({checkedRows.Length})", () => RunOperation(checkedRows, PackageOperationKind.Install, new()), checkedRows.Length > 0);
            if (caps.SupportsAdmin) Btn("Install as administrator", () => RunOperation([focused], PackageOperationKind.Install, new(RunAsAdministrator: true)), focused?.Entry != null);
            if (caps.SupportsInteractive) Btn("Install interactive", () => RunOperation([focused], PackageOperationKind.Install, new(Interactive: true)), focused?.Entry != null);
            if (caps.SupportsSkipHash) Btn("Install skipping hash", () => RunOperation([focused], PackageOperationKind.Install, new(SkipHashCheck: true)), focused?.Entry != null);
            Btn("Install options…", () => _ = OpenOptionsAsync(focused, PackageOperationKind.Install), focused?.Entry != null);
        }
        else if (ActiveTab == WindowsAppsTab.Updates)
        {
            Btn("Update", () => RunOperation([focused], PackageOperationKind.Update, new()), focused?.Entry != null);
            Btn($"Update selected ({checkedRows.Length})", () => RunOperation(checkedRows, PackageOperationKind.Update, new()), checkedRows.Length > 0);
            if (caps.SupportsAdmin) Btn("Update as administrator", () => RunOperation([focused], PackageOperationKind.Update, new(RunAsAdministrator: true)), focused?.Entry != null);
            if (caps.SupportsInteractive) Btn("Update interactive", () => RunOperation([focused], PackageOperationKind.Update, new(Interactive: true)), focused?.Entry != null);
            if (caps.SupportsSkipHash) Btn("Update skipping hash", () => RunOperation([focused], PackageOperationKind.Update, new(SkipHashCheck: true)), focused?.Entry != null);
            Btn("Update options…", () => _ = OpenOptionsAsync(focused, PackageOperationKind.Update), focused?.Entry != null);
            Btn("Ignore updates", () => AddIgnore(focused, IgnoreKind.Permanent), focused?.Entry != null);
            Btn("Skip this version", () => AddIgnore(focused, IgnoreKind.SkipVersion), focused?.Entry != null && !string.IsNullOrWhiteSpace(focused.NewVersion));
            Btn("Pause updates…", () => ShowPauseMenu(focused), focused?.Entry != null);
            Btn("Manage ignored updates…", () => OpenIgnoredDialog());
            Btn("Mark as my fork", () => ToggleFork(focused), focused?.Entry != null);
            Btn("My forks…", () => OpenForksDialog(null));
        }
        else // Installed — S47b Uninstall… / Find leftovers… stay in host's action row to avoid duplicating Uninstall….
        {
            var updateMatch = focused?.Entry != null ? UpdateEntries.FirstOrDefault(u => u.Key == focused.Entry.Key) : null;
            if (updateMatch != null) Btn("Update", () => RunOperation([focused with { NewVersion = updateMatch.NewVersion, Entry = updateMatch }], PackageOperationKind.Update, new()));
            Btn("Ignore updates", () => AddIgnore(focused, IgnoreKind.Permanent), focused?.Entry != null);
            Btn(focused?.IsFork == true ? "Unmark fork" : "Mark as my fork", () => ToggleFork(focused), focused?.Entry != null);
            Btn("My forks…", () => OpenForksDialog(null));
            // Audit M10: no disk check on every selection; the folder is checked when the button is used.
            if (!string.IsNullOrWhiteSpace(focused?.Entry?.InstallLocation) && Path.IsPathFullyQualified(focused.Entry.InstallLocation))
                Btn("Open install location", () => { if (Directory.Exists(focused.Entry.InstallLocation)) Process.Start(new ProcessStartInfo("explorer.exe", focused.Entry.InstallLocation) { UseShellExecute = true }); });
        }
    }

    void RunOperation(MaintenanceRow[] rows, PackageOperationKind op, PackageOperationOptions baseOptions)
    {
        var entries = rows.Where(r => r?.Entry != null).Select(r => r.Entry).ToArray();
        if (entries.Length == 0) return;
        var forks = PackagePolicyStore.TryLoadForks(out forkProblem);
        var savedOpts = PackagePolicyStore.LoadOptions();

        var confirmList = entries.Select(e =>
        {
            string key = PackagePolicyStore.OptionKey(e.Manager, e.Id);
            var opts = savedOpts.TryGetValue(key, out var s) ? MergeOptions(s, baseOptions) : baseOptions;
            string ver = !string.IsNullOrWhiteSpace(opts.Version) ? opts.Version : e.NewVersion;
            bool isFork = PackageGate.MatchesFork(e.Manager, e.Id, e.InstallLocation, forks);
            return (e, ver, isFork);
        }).ToArray();

        if (!PackageConfirmWindow.Ask(Window.GetWindow(host), op, confirmList)) return;

        foreach (var (entry, _, _) in confirmList)
        {
            string key = PackagePolicyStore.OptionKey(entry.Manager, entry.Id);
            var opts = savedOpts.TryGetValue(key, out var s) ? MergeOptions(s, baseOptions) : baseOptions;
            if (string.IsNullOrWhiteSpace(opts.Source) && !string.IsNullOrWhiteSpace(entry.Source))
                opts = opts with { Source = entry.Source };
            Queue.Enqueue(entry, op, opts);
        }
    }

    internal void RunUninstall(MaintenanceRow[] rows)
    {
        var valid = rows.Where(r => r != null && r.CanChange).ToArray();
        if (valid.Length == 0) return;
        // S47b flow for desktop programs, Store and Chocolatey stays as is; other managers use their adapter in the queue.
        var s47bRows = valid.Where(r => r.Entry?.DesktopApp != null && r.Entry.DesktopApp.Source is MaintenanceApps.Desktop or MaintenanceApps.Store or MaintenanceApps.Chocolatey).ToArray();
        var pkgRows = valid.Except(s47bRows).ToArray();
        if (s47bRows.Length > 0) host.TriggerS47bUninstall(s47bRows);
        if (pkgRows.Length > 0) RunOperation(pkgRows, PackageOperationKind.Uninstall, new());
    }

    static PackageOperationOptions MergeOptions(PackageOperationOptions saved, PackageOperationOptions overrideOpts) =>
        saved with
        {
            RunAsAdministrator = saved.RunAsAdministrator || overrideOpts.RunAsAdministrator,
            Interactive = saved.Interactive || overrideOpts.Interactive,
            SkipHashCheck = saved.SkipHashCheck || overrideOpts.SkipHashCheck,
        };

    async Task OpenOptionsAsync(MaintenanceRow row, PackageOperationKind op)
    {
        if (row?.Entry == null) return;
        var entry = row.Entry;
        var adapter = PackageEngine.GetAdapter(entry.Manager);
        var status = Statuses.FirstOrDefault(s => s.Id == entry.Manager);
        string[] versions = [];
        if (adapter.Capabilities.SupportsVersions && status?.State == PackageManagerState.Ready)
        {
            try { versions = await adapter.GetVersionsAsync(PackageRunner.Current, status, entry, loadCts.Token); }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        var saved = PackagePolicyStore.LoadOptions();
        string key = PackagePolicyStore.OptionKey(entry.Manager, entry.Id);
        var current = saved.GetValueOrDefault(key, new PackageOperationOptions(Source: entry.Source));
        var dlg = new PackageOptionsWindow(Window.GetWindow(host), entry, adapter.Capabilities, current, versions, op == PackageOperationKind.Install ? "Install options" : "Update options");
        if (dlg.ShowDialog() == true && dlg.Result != null)
        {
            if (dlg.WasReset) saved.Remove(key);
            else saved[key] = dlg.Result;
            PackagePolicyStore.SaveOptions(saved);
            RunOperation([row], op, dlg.Result);
        }
    }

    /// Verification: receives the refusal instead of a message box.
    internal Action<string> IgnoreRefusedForVerification;

    internal void ApplyPolicyFiltersNow()
    {
        var forks = PackagePolicyStore.TryLoadForks(out forkProblem);
        var ignores = PackagePolicyStore.LoadIgnores();
        UpdateEntries = UpdateEntries.Where(u => !PackageGate.IsUpdateHidden(u, forks, ignores)).ToArray();
        UpdateBadge();
        RenderCurrentTab();
    }

    internal void MarkForkNow(MaintenanceRow row, string note = "")
    {
        if (row?.Entry == null) return;
        var e = row.Entry;
        if (!TryLoadForksForEdit(out _)) return;
        try
        {
            PackagePolicyStore.UpdateForks(forks =>
            {
                forks.RemoveAll(f => f.Manager.Equals(e.Manager.ToString(), StringComparison.OrdinalIgnoreCase)
                    && f.PackageId.Equals(e.Id, StringComparison.OrdinalIgnoreCase));
                forks.Add(new ForkEntry(e.Manager.ToString(), e.Id, e.InstallLocation, note));
                return true;
            });
        }
        catch (ForkPolicyUnreadableException) { TryLoadForksForEdit(out _); return; }
        ApplyPolicyFiltersNow();
    }

    internal void AddIgnore(MaintenanceRow row, IgnoreKind kind, TimeSpan? pauseDuration = null)
    {
        if (row?.Entry == null) return;
        var e = row.Entry;
        // Audit issue 152: an ignore list that can't be read is never overwritten with this one entry.
        if (PackagePolicyStore.UpdateIgnores(ignores =>
        {
            ignores.RemoveAll(i => i.Manager == e.Manager && i.PackageId.Equals(e.Id, StringComparison.OrdinalIgnoreCase));
            ignores.Add(new(e.Manager, e.Id, kind, kind == IgnoreKind.SkipVersion ? e.NewVersion : "", pauseDuration.HasValue ? DateTime.UtcNow + pauseDuration.Value : null));
            return true;
        }, out string problem) == null)
        {
            string text = char.ToUpperInvariant(problem[0]) + problem[1..] + ". Nothing was changed; updates wait until it can be read.";
            if (IgnoreRefusedForVerification != null) IgnoreRefusedForVerification(text);
            else MessageBox.Show(Window.GetWindow(host), text, "Ignore updates", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ApplyPolicyFiltersNow();
    }

    void ShowPauseMenu(MaintenanceRow row)
    {
        if (row?.Entry == null) return;
        var menu = new ContextMenu();
        (string Label, TimeSpan Span)[] durations =
        [
            ("1 day", TimeSpan.FromDays(1)),
            ("3 days", TimeSpan.FromDays(3)),
            ("1 week", TimeSpan.FromDays(7)),
            ("2 weeks", TimeSpan.FromDays(14)),
            ("1 month", TimeSpan.FromDays(30)),
            ("3 months", TimeSpan.FromDays(90)),
            ("6 months", TimeSpan.FromDays(180)),
            ("12 months", TimeSpan.FromDays(365)),
        ];
        foreach (var (label, span) in durations)
        {
            var mi = new MenuItem { Header = "Pause updates for " + label };
            mi.Click += (_, _) => AddIgnore(row, IgnoreKind.PauseUntil, span);
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    void OpenIgnoredDialog()
    {
        new IgnoredUpdatesWindow(Window.GetWindow(host)).ShowDialog();
        _ = ReloadAfterEnableToggleAsync();
    }

    void ToggleFork(MaintenanceRow row)
    {
        if (row?.Entry == null) return;
        var e = row.Entry;
        if (!TryLoadForksForEdit(out _)) return;
        if (row.IsFork)
        {
            try
            {
                PackagePolicyStore.UpdateForks(forks => forks.RemoveAll(f => (f.Manager.Equals("Any", StringComparison.OrdinalIgnoreCase) || f.Manager.Equals(e.Manager.ToString(), StringComparison.OrdinalIgnoreCase))
                    && (f.PackageId.Equals(e.Id, StringComparison.OrdinalIgnoreCase) || (!string.IsNullOrWhiteSpace(f.InstallFolder) && !string.IsNullOrWhiteSpace(e.InstallLocation) && MaintenanceApps.Inside(e.InstallLocation, f.InstallFolder)))) > 0);
            }
            catch (ForkPolicyUnreadableException) { TryLoadForksForEdit(out _); return; }
            ApplyPolicyFiltersNow();
        }
        else
        {
            OpenForksDialog(new ForkEntry(e.Manager.ToString(), e.Id, e.InstallLocation, ""));
        }
    }

    static string ForkProblemWarning(string problem) =>
        char.ToUpperInvariant(problem[0]) + problem[1..] + ". Installs and updates wait until it can be read; nothing was changed.";

    // Issue 126: writers never save after a failed load, so an unreadable list is never replaced.
    bool TryLoadForksForEdit(out List<ForkEntry> forks)
    {
        try { forks = PackagePolicyStore.LoadForks().ToList(); forkProblem = ""; return true; }
        catch (ForkPolicyUnreadableException ex)
        {
            forks = null;
            forkProblem = ex.Message;
            RenderCurrentTab();
            return false;
        }
    }

    void OpenForksDialog(ForkEntry prefill)
    {
        new MyForksWindow(Window.GetWindow(host), prefill).ShowDialog();
        ApplyPolicyFiltersNow();
    }
}
