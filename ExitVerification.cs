#if DEBUG
using System.ComponentModel;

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
            tray = trayBefore; quitting = false;
        }
    }
}
#endif
