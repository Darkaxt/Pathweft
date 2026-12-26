using System.IO;

namespace FileExplorer.Search;

// ARCS-03/04/08, Pathweft's side: which drives and folders have their archives listed (the service decides: every one of the name index on a local drive or Google Drive), and when the worker is started
// for them. ContentIndexing owns the worker and asks here once a minute.
internal static class ArchiveIndexing
{
    static volatile string[] scopes = [];
    static volatile bool available;
    static long lastWaiting = -1, lastKick;
    static readonly TimeSpan Again = TimeSpan.FromMinutes(10); // while the number waiting does not change (busy archives)

    /// The running service lists archives (protocol 3).
    internal static bool Available => available;
    internal static IReadOnlyList<string> Scopes => scopes;
    internal static bool HasScopes => scopes.Length > 0;
    /// ARCS-05/08: whether a choice about archives is shown: never with a service that cannot search them. `chosen`: it is
    /// on now, and stays within reach also after the last drive was switched off.
    internal static bool Offered(bool chosen) => available && (HasScopes || chosen);

    static IndexServiceClient Service => IndexedSearch.Service;

    /// A scope as shown and compared: "C:\", "D:\Downloads".
    internal static string Root(string path) => path is { Length: 2 } && path[1] == ':' ? path + "\\" : Path.TrimEndingDirectorySeparator(path);

    /// Null status: the service is absent.
    internal static async Task Check(IndexServiceStatus status)
    {
        bool before = available;
        available = status?.HasArchiveIndex == true;
        if (available != before) ContentIndexing.RaiseChanged();
        if (!available) { Learn([]); return; }
        ArchiveStatus archives;
        try { archives = await Service.ArchiveStatusAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (IndexServiceRefusedException error) { System.Diagnostics.Trace.WriteLine("Archive index: " + error.Message); return; } // its store could not be opened
        if (archives == null) return;
        Learn(archives);
        long now = Environment.TickCount64, last = Interlocked.Exchange(ref lastWaiting, archives.Waiting);
        if (archives.Waiting == 0 || archives.Waiting == last && now - Interlocked.Read(ref lastKick) < (long)Again.TotalMilliseconds) return;
        Interlocked.Exchange(ref lastKick, now);
        ContentIndexing.Kick();
    }

    internal static void Learn(ArchiveStatus status) => Learn(status.Scopes.Select(s => s.Path).ToArray());
    static void Learn(string[] paths)
    {
        bool same = paths.Length == scopes.Length && paths.All(p => scopes.Contains(p, StringComparer.OrdinalIgnoreCase));
        scopes = paths;
        if (!same) ContentIndexing.RaiseChanged();
    }

    internal static async Task Pause(string root, bool paused)
    {
        await Service.ArchiveScopePauseAsync(root, paused, CancellationToken.None).ConfigureAwait(false);
        await Refresh(!paused).ConfigureAwait(false);
    }
    static async Task Refresh(bool start)
    {
        if (await Service.ArchiveStatusAsync(CancellationToken.None).ConfigureAwait(false) is { } status) Learn(status);
        if (!start) return;
        Interlocked.Exchange(ref lastWaiting, -1); // the next check starts the worker for what the service has queued by then
        ContentIndexing.Kick();
    }

#if DEBUG
    internal static void ResetForVerification() { scopes = []; available = false; lastWaiting = -1; lastKick = 0; }
#endif
}
