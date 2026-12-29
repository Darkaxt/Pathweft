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
    bool actionButtonsBuilt;
    Button btnPrimary, btnSelected, btnAdmin, btnInteractive, btnSkipHash, btnOptions;
    Button btnIgnore, btnSkipVersion, btnPause, btnManageIgnored, btnFork, btnMyForks, btnOpenLocation;

    void EnsureActionButtons()
    {
        if (actionButtonsBuilt) return;
        actionButtonsBuilt = true;
        Button Make(Action click)
        {
            var b = new Button { MinHeight = 32, Margin = new(0, 0, 8, 6), Visibility = Visibility.Collapsed };
            b.SetResourceReference(FrameworkElement.StyleProperty, "AuxiliaryAction");
            b.Click += (_, _) => click();
            ActionBar.Children.Add(b);
            return b;
        }
        MaintenanceRow CurrentFocused() { var c = CheckedRows(); return FocusedRow() ?? (c.Length == 1 ? c[0] : null); }

        btnPrimary = Make(() =>
        {
            var f = CurrentFocused();
            if (ActiveTab == WindowsAppsTab.Discover) RunOperation([f], PackageOperationKind.Install, new());
            else if (ActiveTab == WindowsAppsTab.Updates) RunOperation([f], PackageOperationKind.Update, new());
            else if (f?.Entry != null && UpdateEntries.FirstOrDefault(u => u.Key == f.Entry.Key) is { } upd)
                RunOperation([f with { NewVersion = upd.NewVersion, Entry = upd }], PackageOperationKind.Update, new());
        });
        btnSelected = Make(() => RunOperation(CheckedRows(), ActiveTab == WindowsAppsTab.Discover ? PackageOperationKind.Install : PackageOperationKind.Update, new()));
        btnAdmin = Make(() => RunOperation([CurrentFocused()], ActiveTab == WindowsAppsTab.Discover ? PackageOperationKind.Install : PackageOperationKind.Update, new(RunAsAdministrator: true)));
        btnInteractive = Make(() => RunOperation([CurrentFocused()], ActiveTab == WindowsAppsTab.Discover ? PackageOperationKind.Install : PackageOperationKind.Update, new(Interactive: true)));
        btnSkipHash = Make(() => RunOperation([CurrentFocused()], ActiveTab == WindowsAppsTab.Discover ? PackageOperationKind.Install : PackageOperationKind.Update, new(SkipHashCheck: true)));
        btnOptions = Make(() => _ = OpenOptionsAsync(CurrentFocused(), ActiveTab == WindowsAppsTab.Discover ? PackageOperationKind.Install : PackageOperationKind.Update));
        btnIgnore = Make(() => AddIgnore(CurrentFocused(), IgnoreKind.Permanent));
        btnSkipVersion = Make(() => AddIgnore(CurrentFocused(), IgnoreKind.SkipVersion));
        btnPause = Make(() => ShowPauseMenu(CurrentFocused()));
        btnManageIgnored = Make(OpenIgnoredDialog);
        btnFork = Make(() => ToggleFork(CurrentFocused()));
        btnMyForks = Make(() => OpenForksDialog(null));
        btnOpenLocation = Make(() =>
        {
            var loc = CurrentFocused()?.Entry?.InstallLocation;
            if (!string.IsNullOrWhiteSpace(loc) && Directory.Exists(loc))
                Process.Start(new ProcessStartInfo("explorer.exe", loc) { UseShellExecute = true });
        });
    }

    internal void RebuildActionBar()
    {
        host.RefreshActions();
        EnsureActionButtons();
        static void Set(Button b, bool visible, string label = null, bool enabled = true)
        {
            b.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) return;
            if (label != null && !Equals(b.Content, label)) { b.Content = label; AutomationProperties.SetName(b, label); }
            b.IsEnabled = enabled;
        }
        if (host.Category != "Windows apps")
        {
            foreach (Button b in ActionBar.Children) b.Visibility = Visibility.Collapsed;
            return;
        }
        var checkedRows = CheckedRows();
        var focused = FocusedRow() ?? (checkedRows.Length == 1 ? checkedRows[0] : null);
        bool hasEntry = focused?.Entry != null;
        var caps = hasEntry ? PackageEngine.GetAdapter(focused.Entry.Manager).Capabilities : new PackageCapabilities();

        if (ActiveTab == WindowsAppsTab.Discover)
        {
            Set(btnPrimary, true, "Install", hasEntry);
            Set(btnSelected, true, $"Install selected ({checkedRows.Length})", checkedRows.Length > 0);
            Set(btnAdmin, caps.SupportsAdmin, "Install as administrator", hasEntry);
            Set(btnInteractive, caps.SupportsInteractive, "Install interactive", hasEntry);
            Set(btnSkipHash, caps.SupportsSkipHash, "Install skipping hash", hasEntry);
            Set(btnOptions, true, "Install options…", hasEntry);
            Set(btnIgnore, false); Set(btnSkipVersion, false); Set(btnPause, false);
            Set(btnManageIgnored, false); Set(btnFork, false); Set(btnMyForks, false); Set(btnOpenLocation, false);
        }
        else if (ActiveTab == WindowsAppsTab.Updates)
        {
            Set(btnPrimary, true, "Update", hasEntry);
            Set(btnSelected, true, $"Update selected ({checkedRows.Length})", checkedRows.Length > 0);
            Set(btnAdmin, caps.SupportsAdmin, "Update as administrator", hasEntry);
            Set(btnInteractive, caps.SupportsInteractive, "Update interactive", hasEntry);
            Set(btnSkipHash, caps.SupportsSkipHash, "Update skipping hash", hasEntry);
            Set(btnOptions, true, "Update options…", hasEntry);
            Set(btnIgnore, true, "Ignore updates", hasEntry);
            Set(btnSkipVersion, true, "Skip this version", hasEntry && !string.IsNullOrWhiteSpace(focused.NewVersion));
            Set(btnPause, true, "Pause updates…", hasEntry);
            Set(btnManageIgnored, true, "Manage ignored updates…");
            Set(btnFork, true, "Mark as my fork", hasEntry);
            Set(btnMyForks, true, "My forks…");
            Set(btnOpenLocation, false);
        }
        else // Installed — S47b Uninstall… / Find leftovers… stay in host's action row to avoid duplicating Uninstall….
        {
            var updateMatch = hasEntry ? UpdateEntries.FirstOrDefault(u => u.Key == focused.Entry.Key) : null;
            Set(btnPrimary, updateMatch != null, "Update");
            Set(btnSelected, false); Set(btnAdmin, false); Set(btnInteractive, false); Set(btnSkipHash, false); Set(btnOptions, false);
            Set(btnIgnore, true, "Ignore updates", hasEntry);
            Set(btnSkipVersion, false); Set(btnPause, false); Set(btnManageIgnored, false);
            Set(btnFork, true, focused?.IsFork == true ? "Unmark fork" : "Mark as my fork", hasEntry);
            Set(btnMyForks, true, "My forks…");
            // Audit M10: no disk check on every selection; the folder is checked when the button is used.
            bool hasLoc = !string.IsNullOrWhiteSpace(focused?.Entry?.InstallLocation) && Path.IsPathFullyQualified(focused.Entry.InstallLocation);
            Set(btnOpenLocation, hasLoc, "Open install location");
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
            else PromptDialog.Choose(Window.GetWindow(host), "Ignore updates", text, "OK");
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
