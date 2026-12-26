#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FileExplorer;

/// A transfer in a process of its own that is ended without warning at one moment: phase, nth time.
static class TransferCrashChild
{
    internal const string Verb = "--transfer-crash-child";
    internal static int Run(string[] args)
    {
        string phase = args[4]; int left = int.Parse(args[5]);
        Settings.ParallelCopy = false; Settings.SafeOverwrite = args[6] == "1";
        Ferry.VerificationBoundary = (now, _, _, _) => { if (now == phase && --left == 0) Process.GetCurrentProcess().Kill(); };
        var job = Ferry.Submit(new[] { args[1] }, args[2], args[3] == "1", journal: Path.Combine(Settings.Dir, "crash-child-undo.txt"));
        job.Resolve(Choice.Overwrite);
        job.Completion.Wait();
        return 3; // it was not ended
    }
}

public partial class MainWindow
{
    /// TRANSFER-20..24, with real files, a real second volume for moves where there is one, and really ended processes.
    internal async Task VerifyTransferQueue248(string root, Action<bool, string> check)
    {
        string at = Directory.CreateDirectory(Path.Combine(root, "transfer queue é")).FullName;
        async Task Settle() => await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        string Make(string path, int size, byte seed) { Directory.CreateDirectory(Path.GetDirectoryName(path)); var data = new byte[size]; new Random(seed).NextBytes(data); File.WriteAllBytes(path, data); File.SetLastWriteTimeUtc(path, new DateTime(2024, 3, seed, 8, 0, 0, DateTimeKind.Utc)); return path; }
        bool Same(string a, string b) => File.Exists(a) && File.Exists(b) && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
        string[] Temporary(string dir) => Directory.GetFiles(dir, "*.pathweft-part", SearchOption.AllDirectories);
        void Click(Job job, string name) => PreviewChildren<Button>(transfersWindow).Single(b => ReferenceEquals(b.DataContext, job) && b.Name == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Crash(string source, string target, bool move, string phase, int nth, bool safe = false)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { TransferCrashChild.Verb, source, target, move ? "1" : "0", phase, $"{nth}", safe ? "1" : "0" }) start.ArgumentList.Add(a);
            using var child = Process.Start(start);
            using var limit = new CancellationTokenSource(30000);
            try { await child.WaitForExitAsync(limit.Token); } catch (OperationCanceledException) { child.Kill(); throw new TimeoutException("the crash child did not end"); }
            check(child.ExitCode != 3, $"The child transfer ended in the middle ({phase} {nth}), exit {child.ExitCode}");
        }
        async Task<Job> Offered()
        {
            await OfferInterrupted(); await Settle();
            var cards = jobs.Where(j => j.Phase == Phase.Interrupted).ToList();
            check(cards.Count == 1 && transfersWindow.IsVisible, $"TRANSFER-22: the interrupted transfer is offered once ({cards.Count})");
            await OfferInterrupted(); await Settle();
            check(jobs.Count(j => j.Phase == Phase.Interrupted) == 1, "TRANSFER-22: a transfer that is already offered is not offered again");
            return cards[0];
        }
        async Task<Job> GoOn(Job card, Choice? answer = null)
        {
            Click(card, "TransferContinue");
            var job = jobs.Single(j => j.Phase != Phase.Interrupted && j.Seq > card.Seq);
            if (answer is { } choice) job.Resolve(choice);
            await job.Completion.WaitAsync(TimeSpan.FromSeconds(30)); await Settle();
            check(!jobs.Contains(card), "The offer's card goes when the transfer continues");
            return job;
        }
        bool Clean() => TransferRecord.FilesForVerification.Length == 0;

        bool safeBefore = Settings.SafeOverwrite, parallelBefore = Settings.ParallelCopy;
        string other = null;
        try
        {
            Settings.ParallelCopy = false;
            check(!safeBefore && Clean(), "TRANSFER-20: keeping the old file is off at first, and no record is left from earlier checks");

            // ---- TRANSFER-20: the old file until the new one is complete ----
            Settings.SafeOverwrite = true;
            string source = Make(Path.Combine(at, "in", "report.bin"), 3 << 20, 1), target = Directory.CreateDirectory(Path.Combine(at, "out")).FullName;
            string old = Make(Path.Combine(target, "report.bin"), 100_000, 2);
            var own = new FileSecurity(); own.SetAccessRuleProtection(true, false);
            own.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(old).SetAccessControl(own);
            string rules = new FileInfo(old).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            byte[] before = File.ReadAllBytes(old); long stamp = Ferry.Stamp(old);
            bool Kept() => Ferry.Stamp(old) == stamp && File.ReadAllBytes(old).AsSpan().SequenceEqual(before) && Temporary(target).Length == 0
                && new FileInfo(old).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access) == rules;
            async Task<Job> Over(Action<string, Job, string, string> when)
            {
                Ferry.VerificationBoundary = when;
                try { var job = Submit(new() { source }, target, false); job.Resolve(Choice.Overwrite); await job.Completion; await Settle(); return job; }
                finally { Ferry.VerificationBoundary = null; }
            }
            int beside = 0;
            var cancelled = await Over((phase, job, _, _) => { if (phase == "copy-chunk") { beside = Temporary(target).Length; job.Cancel(); } });
            check(cancelled.Phase == Phase.Cancelled && beside == 1 && Kept() && Clean(), "TRANSFER-20: a cancelled overwrite leaves the old file with its dates and permissions, and no temporary file");
            DismissJob(cancelled);
            cancelled = await Over((phase, job, _, _) => { if (phase == "before-replace") job.Cancel(); });
            check(cancelled.Phase == Phase.Cancelled && Kept(), "TRANSFER-20: also when it is cancelled just before the old file is replaced");
            DismissJob(cancelled);
            var failed = await Over((phase, _, from, _) => { if (phase == "copy-written") File.SetLastWriteTimeUtc(from, new DateTime(2024, 4, 1)); });
            check(failed.Phase == Phase.Failed && Kept() && failed.Errors.All(e => !e.Contains(".pathweft-part")), "TRANSFER-20: a source that changed meanwhile leaves the old file: " + failed.ErrorSummary);
            check(failed.CanContinue && failed.ContinueText == "Try again" && !Clean(), "TRANSFER-24: a failed transfer has Try again and keeps its record");
            Click(failed, "TransferContinue");
            var again = jobs.Single(j => j != failed); again.Resolve(Choice.Overwrite); await again.Completion; await Settle();
            check(again.Successful && Same(source, old) && Temporary(target).Length == 0 && File.GetCreationTimeUtc(old) == File.GetCreationTimeUtc(source) && File.GetLastWriteTimeUtc(old) == File.GetLastWriteTimeUtc(source)
                && new FileInfo(old).GetAccessControl(AccessControlSections.Access).AreAccessRulesProtected && Clean(), "TRANSFER-20: a finished overwrite has the new contents and dates and the old file's own permissions: " + again.ErrorDetail);
            Make(source, 3 << 20, 3); before = File.ReadAllBytes(old); stamp = Ferry.Stamp(old);
            await Crash(source, target, false, "copy-chunk", 2, safe: true);
            check(Ferry.Stamp(old) == stamp && File.ReadAllBytes(old).AsSpan().SequenceEqual(before) && Temporary(target).Length == 1, "TRANSFER-20: a crash in the middle leaves the old file");
            var done = await GoOn(await Offered(), Choice.Overwrite);
            check(done.Successful && Same(source, old) && Temporary(target).Length == 0 && Clean(), "TRANSFER-23: Continue removes the half-written file and replaces the old one: " + done.ErrorDetail);
            byte[] incoming = File.ReadAllBytes(source);
            var moved = Submit(new() { source }, target, true);
            moved.Resolve(Choice.Overwrite);
            await moved.Completion.WaitAsync(TimeSpan.FromSeconds(30)); await Settle();
            check(moved.Successful && !File.Exists(source) && File.ReadAllBytes(old).SequenceEqual(incoming)
                && new FileInfo(old).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access) == rules
                && Temporary(target).Length == 0 && Clean(), "TRANSFER-20: a same-volume safe move preserves the replaced file's permissions");
            Settings.SafeOverwrite = false;

            // ---- TRANSFER-21: the record lives as long as the transfer ----
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string one = Make(Path.Combine(at, "in", "one.bin"), 5000, 4), two = Make(Path.Combine(at, "in", "two.bin"), 5000, 5);
            Ferry.VerificationBoundary = (phase, _, from, _) => { if (phase == "before-copy" && from == one) { reached.TrySetResult(); release.Task.Wait(); } };
            try
            {
                var runs = Submit(new() { one }, target, false); await reached.Task;
                var waits = Submit(new() { two }, target, false);
                for (int i = 0; i < 100 && TransferRecord.FilesForVerification.Length < 2; i++) await Task.Delay(20);
                check(TransferRecord.FilesForVerification.Length == 2 && waits.Phase == Phase.Queued, "TRANSFER-21: a running and a waiting transfer are both written down");
                check(TransferRecord.Left().Count == 0, "TRANSFER-22: a transfer that runs is not offered by a second Pathweft");
                waits.Cancel(); release.TrySetResult(); await runs.Completion; await waits.Completion; await Settle();
                check(runs.Successful && waits.Phase == Phase.Cancelled && Clean(), "TRANSFER-21: finished and cancelled transfers leave no record");
                DismissJob(waits);
            }
            finally { release.TrySetResult(); Ferry.VerificationBoundary = null; }

            // ---- TRANSFER-23: a copy that ended in the middle of its third file ----
            string album = Path.Combine(at, "in", "album");
            for (byte i = 1; i <= 4; i++) Make(Path.Combine(album, i == 4 ? "sub" : "", $"{i}.bin"), 3 << 20, i);
            await Crash(album, target, false, "copy-chunk", 8);
            var card = await Offered();
            check(card.DoneFiles == 2 && card.Title.StartsWith("Interrupted: copy of album") && card.CompletedFilesText == "2 file(s) had arrived" && card.ContinueText == "Continue", "TRANSFER-22: the card says what it was and how far it came: " + card.Title + ", " + card.CompletedFilesText);
            check(PreviewChildren<ProgressBar>(transfersWindow).Where(b => ReferenceEquals(b.DataContext, card)).All(b => !b.IsVisible) && !card.HasStats, "An interrupted card has no progress bar and no figures of a run");
            await S1Verification.Snapshot(transfersWindow, Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") ?? root, "transfers-interrupted");
            done = await GoOn(card);
            check(done.Successful && done.EarlierFiles == 2 && done.CopiedFiles == 2 && done.TotalFiles == 4 && done.Conflicts.Count == 0
                && Directory.GetFiles(album, "*", SearchOption.AllDirectories).All(f => Same(f, Path.Combine(target, Path.GetRelativePath(Path.GetDirectoryName(album), f)))) && Clean(),
                $"TRANSFER-23: two files were counted, two copied, none asked about: {done.EarlierFiles}, {done.CopiedFiles}, {done.ErrorDetail}");

            // ---- a folder copied beside itself: one duplicate, not two ----
            await Crash(album, Path.GetDirectoryName(album), false, "copy-chunk", 5);
            done = await GoOn(await Offered());
            check(done.Successful && Directory.GetDirectories(Path.GetDirectoryName(album), "album - Copy*").Length == 1 && Directory.GetFiles(album + " - Copy", "*", SearchOption.AllDirectories).Length == 4, "TRANSFER-23: a duplicate goes on in the same folder: " + done.ErrorDetail);

            // ---- Dismiss: the half-written file goes, a file put in its place stays ----
            string lone = Make(Path.Combine(at, "in", "lone.bin"), 3 << 20, 6), half = Path.Combine(target, "lone.bin");
            await Crash(lone, target, false, "copy-chunk", 2);
            card = await Offered(); check(File.Exists(half), "The crash left a half-written file");
            async Task Dismissed(Job job) { var record = job.Record; Click(job, "TransferDismiss"); for (int i = 0; i < 200 && !Clean(); i++) await Task.Delay(20); await Settle(); check(Clean() && !jobs.Contains(job), "Dismiss forgets the transfer"); }
            await Dismissed(card);
            check(!File.Exists(half) && File.Exists(lone), "TRANSFER-23: Dismiss removes the half-written file and nothing else");
            await Crash(lone, target, false, "copy-chunk", 2);
            File.Delete(half); File.WriteAllText(half, "somebody else's");
            await Dismissed(await Offered());
            check(File.ReadAllText(half) == "somebody else's", "TRANSFER-23: a file put in the place of a half-written one stays");
            File.Delete(half);

            // ---- moves to another volume: what arrived is never copied twice or lost ----
            if (new DriveInfo("E:\\") is { IsReady: true } && Path.GetPathRoot(root)?.StartsWith("E", StringComparison.OrdinalIgnoreCase) == false)
            {
                other = Path.Combine(@"E:\Temp", "pathweft-transfer-queue-" + Guid.NewGuid().ToString("N")[..8]);
                string set = Path.Combine(other, "set"); var bytes = new Dictionary<string, byte[]>();
                for (byte i = 1; i <= 3; i++) bytes[$"{i}.bin"] = File.ReadAllBytes(Make(Path.Combine(set, $"{i}.bin"), 1 << 20, i));
                await Crash(set, target, true, "before-source-removal", 2);
                check(!File.Exists(Path.Combine(set, "1.bin")) && File.Exists(Path.Combine(set, "2.bin")) && File.Exists(Path.Combine(target, "set", "2.bin")), "The move ended between the arrival of the second file and the removal of its source");
                done = await GoOn(await Offered());
                check(done.Successful && done.CopiedFiles == 1 && done.EarlierFiles == 1 && !Directory.Exists(set) && bytes.All(b => File.ReadAllBytes(Path.Combine(target, "set", b.Key)).AsSpan().SequenceEqual(b.Value)) && Clean(),
                    $"TRANSFER-23: the move ends with every file once: {done.EarlierFiles}, {done.CopiedFiles}, {done.ErrorDetail}");
            }
            else check(true, "A move between volumes was NOT checked: this PC has no second volume for it");

            // An earlier arrival can disappear while Continue asks about a different file.
            string retained = Make(Path.Combine(at, "in", "retained.bin"), 5000, 7);
            string arrival = Path.Combine(target, "retained.bin"); File.Copy(retained, arrival);
            byte[] retainedBytes = File.ReadAllBytes(retained);
            string conflict = Make(Path.Combine(at, "in", "conflict.bin"), 6000, 8);
            Make(Path.Combine(target, "conflict.bin"), 7000, 9);
            var interrupted = TransferRecord.For(new Job { Sources = new() { retained, conflict }, Destination = target, IsMove = true });
            interrupted.Open(); interrupted.Arrived(retained, Ferry.Stamp(retained), arrival, Ferry.Stamp(arrival));
            interrupted.AbandonForVerification();
            var journalPath = TransferRecord.FilesForVerification.Single();
            var journalBytes = File.ReadAllBytes(journalPath);
            TransferRecord.BeforeRecoveryAppendForVerification = () => throw new IOException("Simulated journal write failure");
            try
            {
                check(TransferRecord.Left().Count == 0 && File.Exists(journalPath) && File.ReadAllBytes(journalPath).SequenceEqual(journalBytes),
                    "TRANSFER-22: a failed append leaves the recovery record intact");
            }
            finally { TransferRecord.BeforeRecoveryAppendForVerification = null; }
            var offer = TransferRecord.Left().Single();
            check(offer.ArrivedFiles == 1 && TransferRecord.Left().Count == 0,
                "TRANSFER-22: after the write recovers, the arrival is offered once");
            Ferry.VerificationBoundary = (phase, job, _, _) =>
            {
                if (phase != "conflicts") return;
                File.Delete(arrival);
                job.Resolve(Choice.Overwrite);
            };
            try
            {
                var continued = Ferry.Continue(offer, null);
                await continued.Completion.WaitAsync(TimeSpan.FromSeconds(30));
                check(continued.Phase == Phase.Failed && File.Exists(retained) && File.ReadAllBytes(retained).SequenceEqual(retainedBytes),
                    "TRANSFER-23: losing an earlier destination during a conflict keeps the whole source");
            }
            finally { Ferry.VerificationBoundary = null; offer.End(); }

            // ---- TRANSFER-24: only what is missing ----
            string busy = Path.Combine(at, "in", "busy"), free = Make(Path.Combine(busy, "a.bin"), 5000, 7), locked = Make(Path.Combine(busy, "b.bin"), 5000, 8);
            Job stopped;
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None)) { stopped = Submit(new() { busy }, target, false); await stopped.Completion; await Settle(); }
            check(stopped.Phase == Phase.Failed && stopped.CopiedFiles == 1 && stopped.CanContinue, "One file in use fails the transfer, the other arrives: " + stopped.ErrorSummary);
            await S1Verification.Snapshot(transfersWindow, Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE") ?? root, "transfers-try-again");
            Click(stopped, "TransferContinue");
            again = jobs.Single(j => j != stopped); await again.Completion; await Settle();
            check(again.Successful && again.CopiedFiles == 1 && again.EarlierFiles == 1 && Same(locked, Path.Combine(target, "busy", "b.bin")) && Clean(), "TRANSFER-24: Try again copies only the missing file: " + again.ErrorDetail);

            // ---- Undo of an interrupted move whose source went later puts the only copy back ----
            string home = Path.Combine(at, "in", "home.txt"), away = Path.Combine(target, "home.txt"); File.WriteAllText(away, "the only copy");
            var entry = new UndoEntry("move of 1 items (interrupted)", DateTime.Now, new() { new("recycle", away, home, Ferry.Stamp(away)) });
            undo.Add(entry); Undo(entry); await undoCompletion.WaitAsync(TimeSpan.FromSeconds(30)); await Settle();
            check(File.Exists(home) && !File.Exists(away), "Undo takes the only copy of a moved file back to its place, not to the Recycle Bin: " + Status.Text);
            check(jobs.Count == 0, "No card is left: " + string.Join(" | ", jobs.Select(j => j.Title + " " + j.ErrorDetail)));
        }
        finally
        {
            Settings.SafeOverwrite = safeBefore; Settings.ParallelCopy = parallelBefore; Ferry.VerificationBoundary = null;
            if (other != null && Directory.Exists(other)) Directory.Delete(other, recursive: true);
        }
    }
}
#endif
