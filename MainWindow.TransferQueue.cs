using System.IO;
using System.Windows;

namespace FileExplorer;

// TRANSFER-22..24 (docs/TRANSFERS.md): transfers that an earlier Pathweft left unfinished come back as cards, and an
// interrupted or failed one goes on from where it stopped.
public partial class MainWindow
{
    bool interruptedOffered;

    /// Once, when the window is first on screen (after a sign-in start: when it is first opened).
    void OfferInterruptedTransfers()
    {
        if (interruptedOffered) return;
        if (IsVisible && !startHidden) { interruptedOffered = true; _ = OfferInterrupted(); return; }
        void Shown(object s, DependencyPropertyChangedEventArgs e)
        {
            if (!IsVisible || startHidden) return;
            IsVisibleChanged -= Shown;
            Dispatcher.BeginInvoke(OfferInterruptedTransfers, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        IsVisibleChanged += Shown;
    }

    async Task OfferInterrupted()
    {
        var left = await Task.Run(TransferRecord.Left);
        foreach (var record in left)
        {
            var job = new Job
            {
                Sources = record.Asked.Sources, Destination = record.Asked.Destination, IsMove = record.Asked.Move, Names = record.Asked.Names,
                Record = record, Phase = Phase.Interrupted, DoneFiles = record.ArrivedFiles,
            };
            job.Complete(); // nothing runs until Continue
            ShowJob(job);
        }
    }

    void JobContinue_Click(object s, RoutedEventArgs e) => ContinueJob(JobOf(s));

    Job ContinueJob(Job stopped)
    {
        if (closingPreviews || !stopped.CanContinue || stopped.Record is not { } record) return null;
        stopped.Record = null; // the job that goes on has it now
        var released = stopped.IsMove ? ReleasePreviews(stopped.Sources) : null; // PREVIEW-42
        var job = Ferry.Continue(record, Path.Combine(JournalDir, $"{Guid.NewGuid():N}.txt"), released);
        if (released != null) _ = job.Completion.ContinueWith(_ => Dispatcher.BeginInvoke(() => EndPreviewHold(stopped.Sources)), TaskScheduler.Default);
        TrackSubmittedJob(job);
        DismissJob(stopped);
        return job;
    }

    /// A dismissed card's transfer is not offered again. Its files may be on a drive that is away: not on this thread.
    static void ForgetRecord(Job job)
    {
        if (job.Record is not { } record) return;
        job.Record = null;
        _ = Task.Run(job.Phase == Phase.Interrupted ? record.Dismiss : record.End);
    }
}
