using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using FileExplorer.Preview;

namespace FileExplorer;

/// How Pathweft ends, for each way to it: the window's X, Quit, and a helper that waits for the end. The first Close is always put off:
/// what would be lost is asked about, the work under way is waited for, and only then the window closes for good.
public partial class MainWindow
{
    Task leaving; // an accepted Close on its way; the ones that come meanwhile change nothing
    bool quitAll; // Quit: the editor and every other window end with this one

    void SetUpExit()
    {
        Closing += (_, change) =>
        {
            if (previewCloseAccepted) return;
            if (leaving != null) { change.Cancel = true; return; }
            if (change.Cancel) { ClearPreviews(); ResetPreviewHosts(); closingPreviews = false; return; } // normal notification-area hide
            change.Cancel = true;
            leaving = LeaveAsync();
        };
        Closed += (_, _) =>
        {
            InputManager.Current.PreProcessInput -= DropInput;
            // CORE-43: a window without an owner (an editor) would keep the process running with no window and no icon.
            if (quitAll) foreach (var other in Application.Current.Windows.OfType<Window>().Where(w => w != this).ToList()) other.Close();
        };
    }

    public void Quit()
    {
        quitAll = quitting = true;
        Close();
        quitting = previewCloseAccepted || lightsSignOut; // LeaveAsync gives the mark back once nothing can call the exit off
    }

    async Task LeaveAsync()
    {
        bool ends = false;
        try
        {
            await Dispatcher.Yield(); // a question needs a window that is done with not closing
            do
            {
                if (!await AskBeforeLeavingAsync()) return;
                await FinishWorkAsync();
            }
            while (AsksBeforeLeaving || jobs.Any(job => !job.Completion.IsCompleted)); // the window was usable during the wait (#910)
            ends = true;
            await EndOwnPartsAsync();
            _ = Dispatcher.BeginInvoke(Close);
        }
        finally { if (!ends) StayOpen(); }
    }

    bool AsksBeforeLeaving => AsksAboutLights || quitAll && EditorWindow.HasOpenWindow;
    async Task<bool> AskBeforeLeavingAsync() => await LeaveLightsAsync() && (!quitAll || await EditorWindow.EndAsync());

    /// The exit was called off. Everything until then can be taken up again.
    void StayOpen()
    {
        leaving = null; quitAll = false; lightsLetGo = -1; closingPreviews = false;
        ResetPreviewHosts();
        if (Settings.Preview) PreviewFollow();
        UpdateCommandStates();
    }

    void ClearPreviews()
    {
        closingPreviews = true;
        foreach (var card in Cards) { card.Pinned = false; card.Shown = null; }
        PreviewSession.ClearAll();
        quickShown = null;
    }

    async Task FinishWorkAsync()
    {
        ClearPreviews();
        await Task.WhenAll(Left.DrainSpaceAndSizesAsync(), Right.DrainSpaceAndSizesAsync());
        await PreviewSession.DrainAsync();
        await driveRefreshWork;
        await Task.WhenAll(Left.driveListingWork, Right.driveListingWork);
        await Task.WhenAll(jobs.Select(job => job.Completion));
        // Finished dispatches precede this turn's barrier; drain durable undo
        // saves before the dispatcher and its completion handlers disappear.
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        await FinishUndoWork();
    }

    /// What cannot be started again. Nothing calls the exit off from here on, so nothing may be edited either: it could not be asked about.
    async Task EndOwnPartsAsync()
    {
        InputManager.Current.PreProcessInput -= DropInput;
        InputManager.Current.PreProcessInput += DropInput;
        await StopUpdateChecks();
        await ClosePanelsAsync();
        ResetPreviewHosts();
        previewCloseAccepted = quitting = true; // the notification area would keep the window without the second
    }

    static void DropInput(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is KeyEventArgs or MouseEventArgs or TextCompositionEventArgs or StylusEventArgs) e.Cancel();
    }

    /// The longest a helper that was started already waits for what is under way here.
    static TimeSpan endPatience = TimeSpan.FromSeconds(15);

    /// #912: a helper that waits for this process to end was started, after UpdateInstallationBlocker and LightsBlocker had nothing against it.
    /// So no question comes up any more, and the end is certain: what does not finish in time is left.
    internal async Task EndForHelperAsync()
    {
        leaving ??= Task.CompletedTask; // a Close meanwhile changes nothing
        InputManager.Current.PreProcessInput += DropInput;
        async Task End()
        {
            try { await FinishWorkAsync(); await EndOwnPartsAsync(); }
            catch (Exception error) { HangLog.Doing("exit: work under way ended with " + error.GetType().Name); }
        }
        await Task.WhenAny(End(), Task.Delay(endPatience));
        previewCloseAccepted = quitting = true;
#if DEBUG
        if (ShutdownForVerification != null) { ShutdownForVerification(); return; }
#endif
        Application.Current.Shutdown();
    }
}
