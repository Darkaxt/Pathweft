namespace FileExplorer.Preview;

/// PREVIEW-54 (#49): off-UI preview work on a thread of its own instead of the shared .NET worker pool. When other work
/// fills the pool, it adds threads only about one or two a second, and a preview queued behind it waited seconds.
/// Same overloads as Task.Run, so call sites read the same.
internal static class PreviewThread
{
    const TaskCreationOptions Own = TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach;
    public static Task Run(Action work) => Run(work, CancellationToken.None);
    public static Task Run(Action work, CancellationToken token) => Task.Factory.StartNew(work, token, Own, TaskScheduler.Default);
    public static Task<T> Run<T>(Func<T> work) => Run(work, CancellationToken.None);
    public static Task<T> Run<T>(Func<T> work, CancellationToken token) => Task.Factory.StartNew(work, token, Own, TaskScheduler.Default);
    public static Task Run(Func<Task> work) => Run(work, CancellationToken.None);
    public static Task Run(Func<Task> work, CancellationToken token) => Task.Factory.StartNew(work, token, Own, TaskScheduler.Default).Unwrap();
    public static Task<T> Run<T>(Func<Task<T>> work) => Run(work, CancellationToken.None);
    public static Task<T> Run<T>(Func<Task<T>> work, CancellationToken token) => Task.Factory.StartNew(work, token, Own, TaskScheduler.Default).Unwrap();
}
