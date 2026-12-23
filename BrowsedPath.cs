using FileExplorer.Preview;

namespace FileExplorer;

/// CORE-50: questions about a path being browsed. A drive may answer after seconds (a cloud drive asks its own program, a disk wakes,
/// a share is far away), and the window's thread must not wait for it. The question is asked on a worker. An answer within BriefMs is
/// used at once, so an ordinary folder opens in one step as before; a later one is handed over when it comes.
static class BrowsedPath
{
    internal const int BriefMs = 150;
#if DEBUG
    /// Runs on the worker before every question: a check makes the drive slow here.
    internal static Action SlowForVerification;
#endif

    /// The question's task, finished already when the answer came at once: awaiting it then goes on without a break.
    internal static Task<T> Soon<T>(Func<T> ask)
    {
        var work = PreviewThread.Run(() =>
        {
#if DEBUG
            SlowForVerification?.Invoke();
#endif
            return ask();
        });
        Task.WaitAny([work], BriefMs);
        return work;
    }

    /// The answer, or `unanswered` when it takes longer; `late` then gets the answer on the window's thread.
    internal static T Ask<T>(Func<T> ask, T unanswered, Action<T> late = null)
    {
        var work = Soon(ask);
        if (work.IsCompleted) return work.GetAwaiter().GetResult();
        Later();
        return unanswered;
        async void Later()
        {
            T answer;
            try { answer = await work; } catch (Exception) { return; } // nobody waits for it any more
            late?.Invoke(answer);
        }
    }
}
