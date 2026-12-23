using System.IO;
using System.Windows;
using System.Windows.Controls;
using VbFs = Microsoft.VisualBasic.FileIO.FileSystem;

namespace FileExplorer;

/// BROWSE-09: copy and move with a remote side, as a card in the Transfers window (progress, pause, cancel).
/// Existing names are asked about once (replace or skip). A move deletes each source only after it fully
/// arrived; a local source goes to the Recycle Bin. Nothing is journaled: remote work has no Undo.
public partial class MainWindow
{
    void RemoteTransfer(List<string> sources, string dest, bool move)
    {
        if (sources.Count == 0) return;
        bool toRemote = RemoteAddress.IsRemote(dest);
        string verb = move ? "Move" : "Copy";
        string description = toRemote ? $"{verb} to {PaneView.NameOf(dest)} on the server" : $"{verb} from the server";
        var job = Ferry.SubmitRemote(sources, dest, move, description, j => RunRemoteTransfer(j));
        TrackSubmittedJob(job);
    }

    sealed class Bytes(Action<long> report) : IProgress<long> { public void Report(long value) => report(value); }
    sealed record Planned(string Source, string Relative, bool IsDir, long Size, string Top);

    void RunRemoteTransfer(Job job)
    {
        using var cancel = new CancellationTokenSource();
        using var watch = new Timer(_ => { if (job.IsCancelled) try { cancel.Cancel(); } catch (ObjectDisposedException) { } }, null, 200, 200);
        var token = cancel.Token;
        var clients = new Dictionary<string, IRemoteFileSystem>();
        try
        {
            IRemoteFileSystem Client(RemoteAddress at)
            {
                var c = RemoteConnections.Resolve(at);
                if (!clients.TryGetValue(c.Id, out var fs)) clients[c.Id] = fs = RemoteSessions.Open(this, c, token).GetAwaiter().GetResult();
                return fs;
            }
            bool destRemote = RemoteAddress.TryParse(job.Destination, out var destAt);
            var destFs = destRemote ? Client(destAt) : null;

            // Same server, move: renamed in place, nothing travels.
            if (job.IsMove && destRemote && job.Sources.All(s => RemoteAddress.TryParse(s, out var a) && RemoteConnections.Resolve(a).Id == destFs.Connection.Id))
            {
                job.Phase = Phase.Copying; job.TotalFiles = job.Sources.Count;
                foreach (var source in job.Sources)
                {
                    token.ThrowIfCancellationRequested(); job.WaitUntilResumed();
                    RemoteAddress.TryParse(source, out var from);
                    job.Current = RemotePath.Name(from.Path);
                    try { destFs.Move(from.Path, RemotePath.Combine(destAt.Path, RemotePath.Name(from.Path)), token).GetAwaiter().GetResult(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { job.Errors.Enqueue($"{job.Current}: {ex.Message}"); }
                    job.DoneFiles++; job.Refresh();
                }
                job.Arrivals = job.Sources.Select(s => PaneView.NameOf(s)).ToList();
                return;
            }

            // PC-01: member-by-member copy/verify/delete (no recursive source deletion).
            long fileStartBytes = 0;
            var outcome = RemoteMoveEngine.Execute(
                job.Sources,
                job.Destination,
                job.IsMove,
                Client,
                (clashes, isRemoteDest) =>
                {
                    job.Phase = Phase.Conflicts;
                    int answer = Dispatcher.Invoke(() => PromptDialog.Choose(
                        this,
                        clashes.Count == 1 ? $"“{clashes[0]}” is already there" : $"{clashes.Count:N0} of these are already there",
                        "Replace the files with the same names, or skip them? Folders are merged either way."
                            + (isRemoteDest ? " Replaced files on the server cannot be brought back." : ""),
                        "Replace", "Skip them", "Cancel"));
                    if (answer is < 0 or 2) { job.Cancel(); return null; }
                    return answer == 0;
                },
                token,
                onPlanReady: (totalFiles, totalBytes) =>
                {
                    job.TotalFiles = totalFiles;
                    job.TotalBytes = totalBytes;
                    job.Phase = Phase.Copying;
                    job.Refresh();
                },
                onFileProgress: (item, done) =>
                {
                    job.WaitUntilResumed();
                    job.Current = item.Relative.Split('/')[^1];
                    job.CurrentSize = item.Size;
                    job.CurrentDone = done;
                    Interlocked.Exchange(ref job.DoneBytes, fileStartBytes + done);
                    job.Refresh();
                },
                onFileDone: item =>
                {
                    if (!item.IsDir)
                    {
                        fileStartBytes += item.Size;
                        Interlocked.Exchange(ref job.DoneBytes, fileStartBytes);
                        job.DoneFiles++;
                    }
                    job.Refresh();
                });

            job.CopiedFiles = outcome.CopiedFiles;
            job.SkippedFiles = outcome.SkippedFiles;
            foreach (var err in outcome.Errors) job.Errors.Enqueue(err);
            var failedTops = outcome.Members.Where(m => m.State != RemoteMoveEngine.MemberState.Moved).Select(m => m.Top).ToHashSet(StringComparer.Ordinal);
            job.Arrivals = outcome.Members.Select(m => m.Top).Distinct(StringComparer.Ordinal).Where(t => !failedTops.Contains(t)).ToList();
        }
        catch (OperationCanceledException) when (job.IsCancelled || token.IsCancellationRequested) { job.Cancel(); }
        catch (Exception ex) when (RemoteSessions.IsConnectionFailure(ex)) { job.Errors.Enqueue(ex.Message); }
        finally { foreach (var fs in clients.Values) fs.Dispose(); }
    }

    internal const long RemotePreviewLimit = 64L << 20;
    /// A preview's copy of a remote file, fetched through the pane that has its connection open.
    internal async Task<string> RemotePreviewCopy(Entry entry, CancellationToken token)
    {
        if (!RemoteAddress.TryParse(entry.Path, out var at)) throw new IOException("Not a remote address.");
        string id = RemoteConnections.Resolve(at).Id;
        var pane = new[] { active, Other }.FirstOrDefault(p => RemoteAddress.TryParse(p.Dir, out var d) && RemoteConnections.Resolve(d).Id == id)
            ?? throw new IOException("Open its folder on the server to preview it.");
        var fs = await pane.RemoteClient(at);
        return await RemoteTempCopies.Fetch(fs, new RemoteItem(entry.Name, at.Path, false, entry.Size, entry.Modified), null, token);
    }

    /// The reduced menu of remote rows: what a server can do, nothing that needs a local path.
    ContextMenu RemoteItemMenu(PaneView p, List<Entry> sel)
    {
        var m = new ContextMenu();
        bool one = sel.Count == 1;
        m.Items.Add(Item("Open", "", "Enter", () => p.OpenSelected(), one));
        if (one && sel[0].IsDir)
        {
            m.Items.Add(Item("Open in new tab", "", "Middle click", () => { p.NewTab(); p.Navigate(sel[0].Path); }));
            m.Items.Add(Item("Open in other pane", "", "", () => Other.Navigate(sel[0].Path), !Settings.SinglePane));
        }
        m.Items.Add(new Separator());
        m.Items.Add(Item("Copy to other pane", "", "F5", () => Transfer(false), !Settings.SinglePane && (!PaneView.IsVirtual(Other.Dir) || RemoteAddress.IsRemote(Other.Dir))));
        m.Items.Add(Item("Move to other pane", "", "F6", () => Transfer(true), !Settings.SinglePane && (!PaneView.IsVirtual(Other.Dir) || RemoteAddress.IsRemote(Other.Dir))));
        m.Items.Add(Item("Copy address", "", "", () => PutText(string.Join(Environment.NewLine, sel.Select(e => e.Path)), "Address copied")));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Rename", "", "F2", () => p.BeginRename(), one));
        m.Items.Add(Item("Delete permanently…", "", "Del", () => p.RemoteDelete()));
        return m;
    }
    ContextMenu RemoteFolderMenu(PaneView p)
    {
        var m = new ContextMenu();
        m.Items.Add(Item("Paste", "", "Ctrl+V", () => ClipboardPaste(), HasTransferClipboard()));
        m.Items.Add(Item("New folder", "", "Ctrl+Shift+N", p.RemoteNewFolder));
        m.Items.Add(Item("Refresh", "", "F5", () => p.Refresh(force: true)));
        m.Items.Add(new Separator());
        var view = Item("View", "", "", () => { });
        foreach (var item in p.ViewMenuItems()) view.Items.Add(item);
        m.Items.Add(view);
        m.Items.Add(Item("Copy address", "", "", () => PutText(p.Dir, "Address copied")));
        return m;
    }
}
