#if DEBUG
using System.IO;

namespace FileExplorer;

// MAINT-109 (GitHub issue 125): the automatic updates on the package fixture. Never a real package manager, a real
// administrator session or a real app: the fake runner, a stand-in session answer and stand-in running apps.
public partial class MainWindow
{
    internal static async Task VerifyPackageAutoUpdate(Action<bool, string> check)
    {
        var runner = PackageRunner.Current;
        var detected = await PackageEngine.DetectAllAsync(runner, default);
        var noApps = (Func<CancellationToken, Task<InstalledApp[]>>)(_ => Task.FromResult(Array.Empty<InstalledApp>()));
        PackageQueue Queue(IRunningApps apps = null) => new(id => detected.FirstOrDefault(s => s.Id == id), probeInstallerBusy: () => false, runningApps: apps ?? new FakeRunningApps(), appPollInterval: TimeSpan.FromMilliseconds(50));
        static async Task Settle(PackageQueue q) { foreach (var i in q.Items.ToArray()) await i.Completion.Task.WaitAsync(TimeSpan.FromSeconds(20)); await Task.Delay(300); }
        var savedForks = PackagePolicyStore.LoadForks();
        var savedIgnores = PackagePolicyStore.LoadIgnores();
        var savedOptions = PackagePolicyStore.LoadOptions();
        bool savedAuto = Settings.PackagesAutoUpdate;
        try
        {
            File.Delete(PackageAutoUpdate.StatusPath());
            File.Delete(PackageForkDetector.DetectedPath());
            PackagePolicyStore.SaveForks([new("WinGet", "Fabrikam.Editor", "", "My build")]);
            PackagePolicyStore.SaveIgnores([]);
            PackagePolicyStore.SaveOptions(new Dictionary<string, PackageOperationOptions>());
            Settings.PackagesAutoUpdate = true;

            // 1. Mixed sources, the Windows apps panel never opened, no administrator session: the programs are queued without
            // a click, the libraries (npm, pip, PowerShell modules) are not, nor the fork or a natively pinned package. Their
            // updates need administrator rights (machine-wide WinGet, Chocolatey): they wait for the session, never asking.
            PackageQueue.SilentAdminForVerification = _ => Task.FromResult(false);
            int elevatedBefore = PackageQueue.ElevatedRunsForVerification;
            var first = Queue();
            bool ran = await PackageAutoUpdate.RunPassAsync(first, runner, noApps, null, default);
            await Settle(first);
            var keys = first.Items.Select(i => i.Entry.Key).ToArray();
            var status = PackageAutoUpdate.Read();
            PackageAutoUpdate.Result Of(string key) => status.Results.FirstOrDefault(r => r.Key == key);
            check(ran && keys.Contains("WinGet:contoso.tool") && keys.Contains("Chocolatey:fabrikam-cli") && !keys.Contains("WinGet:fabrikam.editor") && !keys.Contains("Chocolatey:pinned-tool")
                && keys.All(k => !k.StartsWith("Npm:") && !k.StartsWith("Pip:") && !k.StartsWith("PowerShell")) && first.Items.All(i => i.Unattended && i.Operation == PackageOperationKind.Update),
                "MAINT-109 one check queues the programs' updates without a click (WinGet, Chocolatey), never npm, pip or PowerShell modules, the fork or a natively pinned package: " + string.Join(", ", keys));
            var contosoFirst = first.Items.Single(i => i.Entry.Key == "WinGet:contoso.tool");
            check(contosoFirst.State == PackageQueueState.Deferred && first.Items.Single(i => i.Entry.Key == "Chocolatey:fabrikam-cli").State == PackageQueueState.Deferred
                && PackageQueue.ElevatedRunsForVerification == elevatedBefore && Of("Chocolatey:fabrikam-cli")?.State == PackageAutoUpdate.Waiting
                && PackageAutoUpdate.Exceptions().Any(e => e.Contains("waits for administrator access")) && PackageAutoUpdate.Summary().Contains("waiting for administrator access"),
                "MAINT-109 without an administrator session the updates wait (no prompt, nothing run elevated) and the wait is listed as an exception: "
                + string.Join(", ", status.Results.Select(r => r.Key + " " + r.State)));

            // 2. Restart (the state comes from the file), administrator access back: each waiting update runs once in the
            // session; a third check queues nothing although the fixture still offers them.
            PackageQueue.SilentAdminForVerification = _ => Task.FromResult(true);
            var second = Queue();
            await PackageAutoUpdate.RunPassAsync(second, runner, noApps, null, default);
            await Settle(second);
            status = PackageAutoUpdate.Read();
            var third = Queue();
            await PackageAutoUpdate.RunPassAsync(third, runner, noApps, null, default);
            await Settle(third);
            check(second.Items.Any(i => i.Entry.Key == "WinGet:contoso.tool" && i.State == PackageQueueState.Succeeded) && second.Items.Any(i => i.Entry.Key == "Chocolatey:fabrikam-cli" && i.State == PackageQueueState.Succeeded)
                && PackageQueue.ElevatedRunsForVerification >= elevatedBefore + 2 && Of("WinGet:contoso.tool")?.State == PackageAutoUpdate.Installed
                && third.Items.All(i => i.Entry.Key is not ("WinGet:contoso.tool" or "Chocolatey:fabrikam-cli")),
                "MAINT-109 after a restart with administrator access each waiting update runs once in the session, and the next check doesn't repeat it: "
                + string.Join(", ", second.Items.Select(i => i.Entry.Key + " " + i.State)) + " / then " + third.Items.Count);

            // 3. Protected after it was queued: the update waits for its app; the owner marks it a fork meanwhile; when the app
            // closes the queue's start check holds it, and nothing runs for it.
            File.Delete(PackageAutoUpdate.StatusPath());
            var app = new FakeRunningApps { Open = [new RunningApp(4250, "Contoso Tool", @"C:\Fixture\Contoso\contoso.exe", "", true)] };
            var fourth = Queue(app);
            PackageRunner.RecordedMutationsForVerification.Clear();
            await PackageAutoUpdate.RunPassAsync(fourth, runner, noApps, null, default);
            var contoso = fourth.Items.Single(i => i.Entry.Key == "WinGet:contoso.tool");
            bool waited = contoso.State == PackageQueueState.WaitingForApp;
            PackagePolicyStore.SaveForks([new("WinGet", "Fabrikam.Editor", "", "My build"), new("WinGet", "Contoso.Tool", "", "Marked after it was queued")]);
            app.Open = [];
            await Settle(fourth);
            status = PackageAutoUpdate.Read();
            List<PackageRunner.RecordedPackageMutation> runs;
            lock (PackageRunner.RecordedMutationsForVerification) runs = [.. PackageRunner.RecordedMutationsForVerification];
            check(waited && contoso.State == PackageQueueState.BlockedFork && runs.All(m => !m.PackageId.Equals("Contoso.Tool", StringComparison.OrdinalIgnoreCase))
                && Of("WinGet:contoso.tool")?.State == PackageAutoUpdate.Held,
                "MAINT-109 an update protected after it was queued waits for its app, then is held by the start check and never run: " + contoso.State);

            // 4. Audit issues 140 and 148: an unreadable ignore list holds the whole check; saved options that need the owner
            // (an interactive installer, a skipped hash check) hold that package; neither runs anything.
            File.Delete(PackageAutoUpdate.StatusPath());
            PackagePolicyStore.SaveForks([new("WinGet", "Fabrikam.Editor", "", "My build")]);
            File.WriteAllText(PackagePolicyStore.IgnoresPath(), "{ not json");
            PackageRunner.RecordedMutationsForVerification.Clear();
            var fifth = Queue();
            await PackageAutoUpdate.RunPassAsync(fifth, runner, noApps, null, default);
            await Settle(fifth);
            status = PackageAutoUpdate.Read();
            int ranUnreadable;
            lock (PackageRunner.RecordedMutationsForVerification) ranUnreadable = PackageRunner.RecordedMutationsForVerification.Count;
            check(fifth.Items.Count == 0 && ranUnreadable == 0 && status.Problem.Contains("ignored updates list can't be read"),
                "Audit issue 140: an ignore list that can't be read holds every automatic update and says why: " + fifth.Items.Count + " " + status.Problem);
            // A folder where the options file belongs, or a null entry in the ignore list, is unreadable too, never "none".
            PackagePolicyStore.SaveIgnores([]);
            File.Delete(PackagePolicyStore.OptionsPath());
            Directory.CreateDirectory(PackagePolicyStore.OptionsPath());
            var folderPass = Queue();
            await PackageAutoUpdate.RunPassAsync(folderPass, runner, noApps, null, default);
            string folderProblem = PackageAutoUpdate.Read().Problem;
            Directory.Delete(PackagePolicyStore.OptionsPath());
            File.WriteAllText(PackagePolicyStore.IgnoresPath(), "[null]");
            var nullPass = Queue();
            await PackageAutoUpdate.RunPassAsync(nullPass, runner, noApps, null, default);
            string nullProblem = PackageAutoUpdate.Read().Problem;
            check(folderPass.Items.Count == 0 && folderProblem.Contains("saved package options can't be read") && nullPass.Items.Count == 0 && nullProblem.Contains("ignored updates list can't be read"),
                "Audit issue 140: a folder in place of the options file and a null ignore entry hold automatic updates too: " + folderProblem + " / " + nullProblem);
            PackagePolicyStore.SaveIgnores([]);
            PackagePolicyStore.SaveOptions(new Dictionary<string, PackageOperationOptions> { [PackagePolicyStore.OptionKey(PackageManagerId.WinGet, "Contoso.Tool")] = new(Interactive: true, SkipHashCheck: true) });
            var sixth = Queue();
            await PackageAutoUpdate.RunPassAsync(sixth, runner, noApps, null, default);
            await Settle(sixth);
            status = PackageAutoUpdate.Read();
            check(sixth.Items.All(i => i.Entry.Key != "WinGet:contoso.tool") && Of("WinGet:contoso.tool")?.State == PackageAutoUpdate.Held
                && sixth.Items.Where(i => i.Entry.Key == "Chocolatey:fabrikam-cli").All(i => !i.Options.Interactive && !i.Options.SkipHashCheck),
                "Audit issue 148: saved options that need the owner (interactive installer, skipped hash check) hold that automatic update: "
                + string.Join(", ", sixth.Items.Select(i => i.Entry.Key)) + " / " + Of("WinGet:contoso.tool")?.State);

            // 5. Audit issue 131: turned off while an update waits for its app: when the app closes, it doesn't start.
            File.Delete(PackageAutoUpdate.StatusPath());
            PackagePolicyStore.SaveOptions(new Dictionary<string, PackageOperationOptions>());
            var waiting = new FakeRunningApps { Open = [new RunningApp(4251, "Contoso Tool", @"C:\Fixture\Contoso\contoso.exe", "", true)] };
            var seventh = Queue(waiting);
            PackageRunner.RecordedMutationsForVerification.Clear();
            await PackageAutoUpdate.RunPassAsync(seventh, runner, noApps, null, default);
            var held = seventh.Items.Single(i => i.Entry.Key == "WinGet:contoso.tool");
            bool wasWaiting = held.State == PackageQueueState.WaitingForApp;
            Settings.PackagesAutoUpdate = false;
            waiting.Open = [];
            await Settle(seventh);
            List<PackageRunner.RecordedPackageMutation> after;
            lock (PackageRunner.RecordedMutationsForVerification) after = [.. PackageRunner.RecordedMutationsForVerification];
            check(wasWaiting && held.State == PackageQueueState.Cancelled && after.All(m => !m.PackageId.Equals("Contoso.Tool", StringComparison.OrdinalIgnoreCase)),
                "Audit issue 131: an automatic update waiting for its app doesn't start once automatic updates are turned off: " + held.State + " " + held.Message);

            // Audit issue 131: WinGet turned off in the filter pane while the update waits (its detected status still Ready).
            File.Delete(PackageAutoUpdate.StatusPath());
            Settings.PackagesAutoUpdate = true;
            var waitingAgain = new FakeRunningApps { Open = [new RunningApp(4252, "Contoso Tool", @"C:\Fixture\Contoso\contoso.exe", "", true)] };
            var eighth = Queue(waitingAgain);
            PackageRunner.RecordedMutationsForVerification.Clear();
            await PackageAutoUpdate.RunPassAsync(eighth, runner, noApps, null, default);
            var heldAgain = eighth.Items.Single(i => i.Entry.Key == "WinGet:contoso.tool");
            bool waitedAgain = heldAgain.State == PackageQueueState.WaitingForApp;
            PackageEngine.SetManagerEnabled(PackageManagerId.WinGet, false);
            waitingAgain.Open = [];
            try { await Settle(eighth); }
            finally { PackageEngine.SetManagerEnabled(PackageManagerId.WinGet, true); }
            List<PackageRunner.RecordedPackageMutation> afterDisabled;
            lock (PackageRunner.RecordedMutationsForVerification) afterDisabled = [.. PackageRunner.RecordedMutationsForVerification];
            check(waitedAgain && heldAgain.State == PackageQueueState.Cancelled && afterDisabled.All(m => !m.PackageId.Equals("Contoso.Tool", StringComparison.OrdinalIgnoreCase)),
                "Audit issue 131: an automatic update waiting for its app doesn't start once its package manager is turned off: " + heldAgain.State + " " + heldAgain.Message);

            // Audit issue 140: the ignore list is fine when the update is queued and damaged while it waits for its app: the
            // queue's start check holds it with the reason and nothing runs; once repaired, the next check queues it again.
            File.Delete(PackageAutoUpdate.StatusPath());
            PackagePolicyStore.SaveIgnores([]);
            var waitingThird = new FakeRunningApps { Open = [new RunningApp(4253, "Contoso Tool", @"C:\Fixture\Contoso\contoso.exe", "", true)] };
            var ninth = Queue(waitingThird);
            PackageRunner.RecordedMutationsForVerification.Clear();
            await PackageAutoUpdate.RunPassAsync(ninth, runner, noApps, null, default);
            var damaged = ninth.Items.Single(i => i.Entry.Key == "WinGet:contoso.tool");
            bool waitedThird = damaged.State == PackageQueueState.WaitingForApp;
            File.WriteAllText(PackagePolicyStore.IgnoresPath(), "[null]");
            waitingThird.Open = [];
            await Settle(ninth);
            List<PackageRunner.RecordedPackageMutation> afterDamage;
            lock (PackageRunner.RecordedMutationsForVerification) afterDamage = [.. PackageRunner.RecordedMutationsForVerification];
            PackagePolicyStore.SaveIgnores([]);
            File.Delete(PackageAutoUpdate.StatusPath());
            var tenth = Queue();
            await PackageAutoUpdate.RunPassAsync(tenth, runner, noApps, null, default);
            await Settle(tenth);
            check(waitedThird && damaged.State == PackageQueueState.BlockedIgnored && damaged.Message.Contains("ignored updates list can't be read")
                && afterDamage.All(m => !m.PackageId.Equals("Contoso.Tool", StringComparison.OrdinalIgnoreCase)) && tenth.Items.Any(i => i.Entry.Key == "WinGet:contoso.tool"),
                "Audit issue 140: an ignore list damaged while an update waits holds it with the reason and runs nothing; once repaired the next check queues it: "
                + damaged.State + " " + damaged.Message + " / then " + string.Join(", ", tenth.Items.Select(i => i.Entry.Key)));

            // Audit issue 152: adding an ignore to a list that can't be read (a pause without a date beside a valid ignore)
            // leaves the file byte for byte as it was; after repair the new entry joins the old one.
            string mixed = "[{\"Manager\":\"WinGet\",\"PackageId\":\"Fabrikam.Keep\",\"Kind\":\"Permanent\"},{\"Manager\":\"WinGet\",\"PackageId\":\"Fabrikam.Pause\",\"Kind\":\"PauseUntil\"}]";
            File.WriteAllText(PackagePolicyStore.IgnoresPath(), mixed);
            byte[] before = File.ReadAllBytes(PackagePolicyStore.IgnoresPath());
            var refused = PackagePolicyStore.UpdateIgnores(l => { l.Add(new(PackageManagerId.WinGet, "Contoso.Tool", IgnoreKind.Permanent)); return true; }, out string refusal);
            bool untouched = refused == null && refusal.Length > 0 && File.ReadAllBytes(PackagePolicyStore.IgnoresPath()).AsSpan().SequenceEqual(before);
            PackagePolicyStore.SaveIgnores([new(PackageManagerId.WinGet, "Fabrikam.Keep", IgnoreKind.Permanent)]);
            var added = PackagePolicyStore.UpdateIgnores(l => { l.Add(new(PackageManagerId.WinGet, "Contoso.Tool", IgnoreKind.Permanent)); return true; }, out string addProblem);
            check(untouched && addProblem.Length == 0 && added?.Select(i => i.PackageId).SequenceEqual(["Fabrikam.Keep", "Contoso.Tool"]) == true,
                "Audit issue 152: an ignore added to a list that can't be read changes nothing in the file; after repair it joins the existing entries: " + untouched + " " + refusal);
            PackagePolicyStore.SaveIgnores([]);

            // 6. Turned off, the line says so.
            Settings.PackagesAutoUpdate = false;
            check(PackageAutoUpdate.Summary().StartsWith("Off"), "MAINT-109 turned off, Windows apps says updates wait in Updates: " + PackageAutoUpdate.Summary());
        }
        finally
        {
            PackageQueue.SilentAdminForVerification = null;
            Settings.PackagesAutoUpdate = savedAuto;
            PackagePolicyStore.SaveForks(savedForks);
            PackagePolicyStore.SaveIgnores(savedIgnores);
            PackagePolicyStore.SaveOptions(savedOptions);
            File.Delete(PackageAutoUpdate.StatusPath());
        }
    }
}
#endif
