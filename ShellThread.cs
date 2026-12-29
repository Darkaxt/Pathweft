using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace FileExplorer;

/// #329: where Windows' own menu and Properties are asked for, as a slow drive or shell extension holds the thread that asks.
/// One job at a time per thread: while one hangs or shows a modal window, the next job gets another thread. A thread is used
/// again and never ended, since the shell keeps things of it for as long as it likes and does not say when it is done: a
/// Properties window its data object, the clipboard the files of a Copy command.
static class ShellThread
{
    static readonly ConcurrentBag<Dispatcher> idle = new();

    internal static Task<T> Run<T>(Func<T> work)
    {
        if (!idle.TryTake(out var thread)) thread = Start();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        thread.BeginInvoke(new Action(() =>
        {
            T result = default;
            Exception error = null;
            try { result = work(); } catch (Exception ex) { error = ex; } // goes to whoever awaits it
            idle.Add(thread);
            if (error != null) done.SetException(error); else done.SetResult(result);
        }));
        return done.Task;
    }

    static Dispatcher Start()
    {
        Dispatcher made = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            OleInitialize(IntPtr.Zero); // Copy and Paste in the shell's menu need OLE's clipboard, not only COM
            made = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Pathweft Windows menu" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return made;
    }

    [DllImport("ole32.dll")] static extern int OleInitialize(IntPtr reserved);
}
