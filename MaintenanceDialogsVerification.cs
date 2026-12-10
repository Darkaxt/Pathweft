#if DEBUG
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FileExplorer;

// MAINT-94: the uninstall confirmation, uninstall results, package confirmation and leftovers windows built from fixture
// apps, packages and findings. Nothing is uninstalled or removed: the windows are shown off screen without ShowDialog,
// inspected, captured and closed.
public partial class MainWindow
{
    async Task VerifyMaintenanceDialogs94(string root, Action<bool, string> check)
    {
        InstalledApp App(string id, string name, string source, string quiet = "") => new("app:fixture:" + id, name, "Fixture Labs", "2.1.0", source, "Current user", null, "", "u.exe", quiet, "", "Fixture\\" + id, "Other installer");
        var desktop = App("desk", "Fixture Desktop Tool", MaintenanceApps.Desktop, "u.exe /S");
        var store = App("store", "Fixture Store App", MaintenanceApps.Store);
        var scoop = App("scoop", "fixture-cli", MaintenanceApps.Scoop);
        var waited = App("wait", "Fixture Slow Installer", MaintenanceApps.Desktop);

        async Task<T> Open<T>(T window, string label) where T : Window
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -4000; window.Top = -4000; window.ShowActivated = false;
            window.Show(); window.UpdateLayout();
            await S1Verification.Snapshot(window, root, label);
            return window;
        }

        // Uninstall confirmation: a row per app with its source badge and the quiet chip where declared.
        var confirm = await Open(UninstallConfirmWindow.BuildForVerification(this, [desktop, store, scoop]), "maintenance-uninstall-confirm");
        var confirmRows = confirm.RowsForVerification;
        check(confirmRows.Length == 3 && confirmRows[0].Contains("Desktop program=Muted") && confirmRows[0].Contains("Quiet available=Accent")
            && confirmRows[1].Contains("Store app=Muted") && !confirmRows[1].Contains("Quiet available") && confirmRows[2].Contains("Scoop=Muted"),
            "MAINT-94 the uninstall confirmation lists each app as a row with its source badge and the quiet chip: " + string.Join(" | ", confirmRows));
        confirm.Close();

        // Uninstall results: summary pills and a pill per outcome in its tone.
        (InstalledApp, MaintenanceApps.Outcome)[] outcomes =
        [
            (desktop, new("Removed", "Removed.")),
            (store, new("Still installed", "The uninstaller finished but the app is still registered.")),
            (scoop, new("Not started", "Cancelled before it started.")),
            (waited, new("Not waited", "Pathweft stopped waiting; the uninstaller may still be open.")),
        ];
        var results = await Open(UninstallResultsWindow.BuildForVerification(this, outcomes), "maintenance-uninstall-results");
        var summary = results.SummaryForVerification; var resultRows = results.RowsForVerification;
        check(summary.SequenceEqual(["1 removed=NetworkAllowed", "1 failed=TransferError", "2 not finished=Muted"])
            && resultRows.Length == 4 && resultRows[0].Contains("Removed=NetworkAllowed") && resultRows[1].Contains("Still installed=TransferError")
            && resultRows[2].Contains("Not started=Muted") && resultRows[3].Contains("Not waited=TransferWarn") && resultRows[1].Contains("still registered"),
            "MAINT-94 the uninstall results window shows summary pills and each app's outcome as a coloured pill with its message: " + string.Join(", ", summary) + " / " + string.Join(" | ", resultRows));
        results.Close();

        // Package confirmation: manager badge, version chip, fork pill and the fork callout.
        var tool = new PackageEntry(PackageManagerId.WinGet, "Contoso.Tool", "Contoso Tool", "1.2.0", NewVersion: "2.0.0", Source: "winget");
        var forked = new PackageEntry(PackageManagerId.Scoop, "fixture-fork", "Fixture Fork", "0.9.0", NewVersion: "1.0.0", Source: "main");
        var packages = await Open(PackageConfirmWindow.BuildForVerification(this, PackageOperationKind.Update, [(tool, "2.0.0", false), (forked, "1.0.0", true)]), "maintenance-package-confirm");
        var packageRows = packages.RowsForVerification;
        check(packageRows.Length == 2 && packageRows[0].Contains(tool.ManagerName + "=Muted") && packageRows[0].Contains("1.2.0 → 2.0.0=Accent") && !packageRows[0].Contains("Your fork")
            && packageRows[1].Contains("Your fork=RiskCaution") && packageRows[0].Contains("[Contoso.Tool]")
            && packages.CalloutForVerification == "1 selected package is marked as your fork. Pathweft does not run it; the queue shows it as not run.",
            "MAINT-94 the package confirmation shows manager, version and fork as chips and the fork warning as a callout: " + string.Join(" | ", packageRows) + " / " + packages.CalloutForVerification);
        packages.Close();

        // Leftovers: confidence pills, then the outcome as pills, the backup line and the skipped items.
        Leftover[] found =
        [
            new("Folder", @"C:\Fixture\Leftover", "", MaintenanceLeftovers.Likely, "Named after the app", false),
            new("Registry key", @"HKCU\Software\Fixture", "", MaintenanceLeftovers.Possible, "Publisher key", false),
            new("Shortcut", @"C:\Fixture\Old.lnk", "", MaintenanceLeftovers.Unlikely, "Points to the removed folder", false),
        ];
        var leftovers = await Open(LeftoversWindow.BuildForVerification(this, desktop, found), "maintenance-leftovers");
        var pills = Descendants(leftovers.ListForVerification).OfType<Border>().Where(b => b.Tag as string == "confidence").ToArray();
        check(pills.Length == 3 && ReferenceEquals(pills[0].BorderBrush, leftovers.TryFindResource("Accent")) && pills.Skip(1).All(p => ReferenceEquals(p.BorderBrush, leftovers.TryFindResource("Muted"))),
            $"MAINT-94 the leftovers' confidence is a pill, accent for Likely and muted otherwise: {pills.Length} pills");
        leftovers.OutcomeForVerification(4, 2, ["C:\\Fixture\\Locked.dll: in use", "HKCU\\Software\\Fixture\\Busy: access denied"], true);
        leftovers.UpdateLayout();
        await S1Verification.Snapshot(leftovers, root, "maintenance-leftovers-removed");
        var parts = leftovers.OutcomePartsForVerification;
        check(parts.Contains("pill:4 removed=NetworkAllowed") && parts.Contains("pill:2 skipped=TransferWarn") && parts.Any(p => p.StartsWith("line:Registry backup saved in "))
            && parts.Contains("expander:Skipped items (2) (open)") && parts.Contains("row:C:\\Fixture\\Locked.dll: in use")
            && leftovers.StatusForVerification.StartsWith("4 leftovers removed · 2 skipped · registry backup saved in "),
            "MAINT-94 the leftovers outcome shows removed and skipped pills, the backup folder and the skipped items in an expander: " + string.Join(" | ", parts));
        leftovers.Close();
    }
}
#endif
