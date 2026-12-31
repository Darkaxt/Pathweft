#if DEBUG
using System.ComponentModel;
using System.IO;
using FileExplorer.Ambient;

namespace FileExplorer;

public partial class MainWindow
{
    /// #891 (end of the "performance-timeline" scenario, with only Performance opened): an exit waits for a read that has not come back without
    /// holding the window's thread, ends the panel once, and a window that only hides keeps it. The last Close is refused, as the checks need the window.
    async Task VerifyExitWithOpenRead891(Action<bool, string> check)
    {
        async Task<bool> Until(Func<bool> done)
        {
            for (int i = 0; i < 400 && !done(); i++) await Task.Delay(50);
            return done();
        }
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int last = 0;
        void Stay(object s, CancelEventArgs e) { if (!e.Cancel) last++; e.Cancel = true; }
        var trayBefore = tray;
        using var icon = new System.Windows.Forms.NotifyIcon(); // never shown
        Closing += Stay;
        try
        {
            tray = icon;
            performance.HoldReadForVerification(read.Task);
            check(maintenance == null, "#891 only Performance was opened");

            Close();
            await Task.Delay(300);
            check(!IsVisible && closingPanels == null && performance.DisposalsForVerification == 0, "#891 a window that only hides to the notification area keeps its panels");
            Show();

            Quit();
            bool ending = await Until(() => performance.DisposalsForVerification > 0);
            await Task.Delay(300); // runs on the window's thread: it is not held
            check(ending && closingPanels is { IsCompleted: false } && last == 0 && IsVisible, "#891 the exit waits for the read, and the window's thread goes on meanwhile");
            Close();
            await Task.Delay(300);
            check(last == 0 && performance.DisposalsForVerification == 1, "#891 closing again meanwhile ends nothing twice");
            if (!IsVisible) Show(); // the second press hid it, as the icon is on; the exit goes on all the same

            read.SetResult();
            check(await Until(() => last > 0) && closingPanels.IsCompletedSuccessfully && performance.DisposalsForVerification == 1,
                $"#891 once the read is back the window closes for good, with the notification-area icon too, and does not only hide (closed {last}, ended {performance.DisposalsForVerification} times)");
        }
        finally
        {
            read.TrySetResult();
            Closing -= Stay;
            tray = trayBefore; ResumeForVerification();
        }
    }

    /// In place of the end of the process.
    internal static Action ShutdownForVerification;

    /// After a last Close that was refused: as before the exit. The panels stay ended.
    void ResumeForVerification()
    {
        System.Windows.Input.InputManager.Current.PreProcessInput -= DropInput;
        previewCloseAccepted = quitting = false;
        StayOpen();
    }

    /// The three ways to end (end of the "performance-timeline" scenario, around #891): what is edited while the exit waits is asked about,
    /// Quit ends an editor with its question, and a helper that waits for the end gets it without one.
    async Task VerifyExits(string root, Action<bool, string> check)
    {
        async Task<bool> Until(Func<bool> done)
        {
            for (int i = 0; i < 400 && !done(); i++) await Task.Delay(50);
            return done();
        }
        var drafts = AmbientDrafts.Shared;
        int asked = 0, answer = 2, last = 0;
        void Stay(object s, CancelEventArgs e) { if (!e.Cancel) last++; e.Cancel = true; }
        void Edit() => drafts.ChangeScreen(all => all["verification"] = drafts.Edits);
        TaskCompletionSource Hold() { var work = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); driveRefreshWork = work.Task; return work; }
        var (trayBefore, driveBefore, patience) = (tray, driveRefreshWork, endPatience);
        await driveBefore;
        using var icon = new System.Windows.Forms.NotifyIcon(); // never shown
        TaskCompletionSource work = null;
        Closing += Stay;
        try
        {
            tray = icon;
            LeaveForVerification = () => { asked++; return answer; };

            // #910, called off: nothing has ended yet
            work = Hold();
            Quit();
            await Task.Delay(300);
            check(asked == 0 && leaving != null && last == 0, "#910 Quit without changes to the lights asks nothing and waits for the work under way");
            Edit();
            work.SetResult();
            check(await Until(() => leaving == null) && asked == 1 && last == 0, $"#910 lights edited while Quit waits are asked about before the end (asked {asked}, closed {last})");
            check(drafts.Changed && IsVisible && !quitting && !quitAll && !closingPreviews && !previewCloseAccepted && !updateChecksStopped && closingPanels == null && performance.DisposalsForVerification == 0,
                "#910 Cancel there keeps the window, the draft, the previews, the update checks and the panels");

            // #910, discarded, and edited again after that
            answer = 1; asked = 0;
            work = Hold();
            Quit();
            check(await Until(() => asked == 1), "#910 a draft is asked about at once");
            await Task.Delay(300);
            Edit(); answer = 2;
            work.SetResult();
            check(await Until(() => leaving == null) && asked == 2 && last == 0 && drafts.Changed, $"#910 a draft edited after Discard is asked about again (asked {asked})");
            answer = 1; asked = 0;
            Closing -= Stay;
            await VerifyExitWithOpenRead891(check); // quits too: the draft is still there
            Closing += Stay; tray = icon;
            check(asked == 1, $"#910 a draft that did not change after Discard is asked about once (asked {asked})");
            drafts.DiscardScreen();

            await VerifyExitWithEditor911(root, check, Until, () => last);
            await VerifyEditorEdits921(root, check, Until, () => last);
            await VerifyExitForHelper912(check, Hold, Until, () => last);
        }
        finally
        {
            work?.TrySetResult();
            Closing -= Stay;
            drafts.DiscardScreen();
            LeaveForVerification = null; EditorWindow.LeaveForVerification = null; EditorWindow.WriteForVerification = null; EditorWindow.SignOutForVerification = false; ShutdownForVerification = null;
            (tray, driveRefreshWork, endPatience) = (trayBefore, driveBefore, patience);
            ResumeForVerification();
        }
        // The run ends with Quit: AppearanceVerification looks whether this editor is gone then.
        EditorWindow.Open(Path.Combine(root, "exit-911.txt"));
    }

    async Task VerifyExitWithEditor911(string root, Action<bool, string> check, Func<Func<bool>, Task<bool>> until, Func<int> closed)
    {
        string file = Path.Combine(root, "exit-911.txt");
        File.WriteAllText(file, "before");
        int asked = 0, answer = 2, before = closed();
        EditorWindow.LeaveForVerification = () => { asked++; return answer; };
        EditorWindow.Open(file);
        await EditorWindow.TypeForVerification("typed ");

        Quit();
        check(await until(() => leaving == null) && asked == 1 && EditorWindow.HasOpenWindow && closed() == before && !quitting && !quitAll && File.ReadAllText(file) == "before",
            $"#911 Quit asks an editor with unsaved work, and Cancel there keeps the editor and Pathweft (asked {asked})");

        answer = 0;
        Quit();
        check(await until(() => closed() > before) && asked == 2 && !EditorWindow.HasOpenWindow && File.ReadAllText(file) == "typed before",
            $"#911 Save there saves, ends the editor and then Pathweft (asked {asked}, closed {closed() - before})");
        ResumeForVerification();
    }

    /// #921: what is typed while a file is being written is on the disk afterwards, or the editor is still open with it; or the page did not take it.
    async Task VerifyEditorEdits921(string root, Action<bool, string> check, Func<Func<bool>, Task<bool>> until, Func<int> closed)
    {
        string one = Path.Combine(root, "exit-921-one.txt"), two = Path.Combine(root, "exit-921-two.txt");
        int asked = 0, answer = 0;
        EditorWindow.LeaveForVerification = () => { asked++; return answer; };
        async Task Shown(string file)
        {
            EditorWindow.Open(file);
            await until(() => EditorWindow.TitleForVerification?.StartsWith(Path.GetFileName(file) + " ") == true);
        }
        async Task Fresh(string file) { File.WriteAllText(file, "start"); await Shown(file); await EditorWindow.TypeForVerification("first "); asked = 0; }
        // the write of this file waits until it is let go
        (Func<bool> Reached, TaskCompletionSource<bool> Go) Hold(string file)
        {
            bool reached = false;
            var go = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            EditorWindow.WriteForVerification = path => { if (path != file) return Task.FromResult(true); reached = true; return go.Task; };
            return (() => reached, go);
        }
        bool Kept(string file, string text) => EditorWindow.HasOpenWindow || File.ReadAllText(file) == text;
        async Task<bool> Ended(int before) { bool ended = await until(() => closed() > before); ResumeForVerification(); return ended; }

        await Fresh(one);
        var write = Hold(one);
        int before = closed();
        Quit();
        await until(write.Reached);
        string text = await EditorWindow.TypeForVerification("late ");
        write.Go.SetResult(true);
        check(await Ended(before) && Kept(one, text) && File.ReadAllText(one).Contains("first "), $"#921 an edit typed while Quit saves does not disappear (the page has \"{text}\", the disk \"{File.ReadAllText(one)}\")");

        await Fresh(one);
        write = Hold(one);
        var saving = await EditorWindow.SaveForVerification();
        await until(write.Reached);
        text = await EditorWindow.TypeForVerification("late ");
        before = closed();
        Quit();
        await Task.Delay(300);
        write.Go.SetResult(true);
        check(await Ended(before) && text.Contains("late ") && Kept(one, text), $"#921 an edit typed during a save that was under way before Quit is saved too (the page has \"{text}\", the disk \"{File.ReadAllText(one)}\")");

        await Fresh(one);
        write = Hold(one);
        saving = await EditorWindow.SaveForVerification();
        await until(write.Reached);
        await EditorWindow.TypeForVerification("late ");
        write.Go.SetResult(true);
        await saving;
        bool dirty = EditorWindow.DirtyForVerification;
        await Task.Delay(300);
        check(dirty && EditorWindow.DirtyForVerification, "#921 after Ctrl+S the window still knows of an edit typed during the write");

        answer = 2; asked = 0;
        Quit();
        await until(() => asked == 1 && leaving == null);
        text = await EditorWindow.TypeForVerification("canceled ");
        check(EditorWindow.HasOpenWindow && text.Contains("canceled "), "#921 after Cancel the editor takes edits again");
        answer = 0; asked = 0;
        EditorWindow.WriteForVerification = _ => Task.FromResult(false);
        Quit();
        await until(() => asked == 1 && leaving == null);
        text = await EditorWindow.TypeForVerification("failed ");
        check(EditorWindow.HasOpenWindow && text.Contains("failed "), "#921 after a save that failed or was refused the editor takes edits again");

        // two tabs: the first is on the disk already when it is edited
        await Fresh(two);
        write = Hold(two);
        before = closed();
        Quit();
        await until(write.Reached);
        await Shown(one);
        text = await EditorWindow.TypeForVerification("between ");
        write.Go.SetResult(true);
        check(await Ended(before) && Kept(one, text) && File.ReadAllText(two) == "first start", $"#921 an edit in a tab that was saved first, while the next one is written, does not disappear (the page has \"{text}\", the disk \"{File.ReadAllText(one)}\")");

        await Fresh(one);
        write = Hold(one);
        var tab = EditorWindow.CloseTabForVerification();
        await until(write.Reached);
        text = await EditorWindow.TypeForVerification("late ");
        write.Go.SetResult(true);
        await tab;
        await Task.Delay(300);
        check(File.ReadAllText(one) == text, $"#921 an edit typed while a tab that is being closed is saved does not disappear (the page had \"{text}\", the disk \"{File.ReadAllText(one)}\")");
        EditorWindow.WriteForVerification = null;

        // A is on the disk, B is being written, Undo leads back to A. Every case runs before the first is judged.
        List<string> wrong = [];
        foreach (string way in new[] { "Quit", "x" })
            foreach (int choice in new[] { 0, 1, 2 })
            {
                string file = Path.Combine(root, $"exit-921-undo-{way}-{choice}.txt");
                await Shown(two); // the window outlives the other tab
                await Fresh(file);
                write = Hold(file);
                await EditorWindow.SaveForVerification();
                await until(write.Reached);
                text = await EditorWindow.PressForVerification("undo");
                (answer, before) = (choice, closed());
                if (way == "Quit") Quit(); else await EditorWindow.PressForVerification("x");
                await Task.Delay(300);
                int early = asked;
                write.Go.SetResult(true);
                await until(() => File.ReadAllText(file) != "start" || asked > 0);
                await until(() => way == "Quit" ? closed() > before || leaving == null : asked > 0 || !EditorWindow.OwnsArchiveCopy(file));
                await Task.Delay(500);
                bool open = EditorWindow.OwnsArchiveCopy(file);
                string disk = File.ReadAllText(file), left = open ? await EditorWindow.TypeForVerification("+") : "";
                if (text != "start" || early != 0 || asked != 1 || open != (choice == 2) || disk != (choice == 0 ? "start" : "first start") || open && left != "+start"
                    || way == "Quit" && closed() > before == (choice == 2) || way == "x" && !EditorWindow.HasOpenWindow)
                    wrong.Add($"{way} and {new[] { "Save", "Don't save", "Cancel" }[choice]}: asked {asked} (before the write ended {early}), tab open {open} with \"{left}\", disk \"{disk}\"");
                if (way == "Quit") ResumeForVerification();
                EditorWindow.WriteForVerification = null;
                if (open) { answer = 1; await EditorWindow.PressForVerification("x"); await until(() => !EditorWindow.OwnsArchiveCopy(file)); }
            }
        check(wrong.Count == 0, "#921 Undo during a save, then Quit or the x of the tab: the older text is asked about once the write has ended | " + string.Join(" | ", wrong));

        answer = 0;
        await Shown(two);
        await Fresh(one);
        await await EditorWindow.SaveForVerification();
        File.WriteAllText(one, "elsewhere");
        await EditorWindow.PressForVerification("reload");
        await Task.Delay(500);
        await EditorWindow.PressForVerification("x");
        await until(() => !EditorWindow.OwnsArchiveCopy(one));
        check(asked == 0 && !EditorWindow.OwnsArchiveCopy(one) && File.ReadAllText(one) == "elsewhere", $"#921 a tab that was read again after a save, and one without changes, close without a question (asked {asked})");

        await Fresh(one);
        EditorWindow.SignOutForVerification = true;
        EditorWindow.CloseWindowForVerification();
        check(asked == 1 && !EditorWindow.HasOpenWindow && File.ReadAllText(one) == "first start", "#921 at sign-out the window waits for its question and the save");
        EditorWindow.SignOutForVerification = false;
    }

    async Task VerifyExitForHelper912(Action<bool, string> check, Func<TaskCompletionSource> hold, Func<Func<bool>, Task<bool>> until, Func<int> closed)
    {
        int ended = 0, before = closed();
        bool panelsFirst = false;
        ShutdownForVerification = () => { ended++; panelsFirst = closingPanels.IsCompleted; };
        LeaveForVerification = () => throw new InvalidOperationException("A question came up.");
        var dialog = new UpdateDialog(this); HiddenTrialPresentation.Prepare(dialog); dialog.Show();
        var panels = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            closingPanels = panels.Task;
            var work = hold();
            var handed = dialog.HandOffAsync();
            Close();
            await Task.Delay(300);
            check(ended == 0 && !handed.IsCompleted && closed() == before, "#912 with the installer started, the update waits for the work under way, also when the window is closed meanwhile");
            work.SetResult();
            await Task.Delay(300);
            check(ended == 0, "#912 it waits for the panels too");
            panels.SetResult();
            check(await until(() => ended == 1) && panelsFirst && quitting && previewCloseAccepted, "#912 then Pathweft ends, with the notification-area icon too");
            ResumeForVerification();

            endPatience = TimeSpan.FromMilliseconds(500);
            work = hold();
            AmbientDrafts.Shared.ChangeScreen(all => all["verification"] = 1);
            await dialog.HandOffAsync();
            check(ended == 2 && !work.Task.IsCompleted, "#912 work that does not come back cannot keep the installer waiting, and nothing is asked");
            work.SetResult();
            await Task.Delay(300); // what was left behind ends before the window is used again
        }
        finally { panels.TrySetResult(); dialog.Close(); }
    }
}
#endif
