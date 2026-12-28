// QuickLook's prepare/view/cleanup ownership adapted to independent WPF surfaces.
// Copyright (c) 2017-2026 QL-Win Contributors. GPL-3.0-or-later.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FileExplorer.Preview;

internal sealed class PreviewSession : IDisposable
{
    static readonly HashSet<PreviewSession> sessions = new();
    static readonly HashSet<Task> pending = new();
    readonly MainWindow owner;
    readonly ContentControl target;
    readonly Action<string> title;
    readonly bool autoplay;
    CancellationTokenSource cancellation;
    IViewer viewer;
    ArchiveContent.Lease archiveContent;
    string administratorCopy; // ACCESS-10
    internal string AdministratorCopyForVerification => administratorCopy;
    List<Task> requestWork = new();
    bool disposed;
    long generation;
    internal Entry Entry { get; private set; }
    internal string ModuleId { get; private set; }
    internal string RendererId {get;private set;}
    internal string RendererDescription {get;private set;}
    string preferredModule;
    string gamePath; // the last file whose content was a game: the menu offers the card for a shared type (.md, .iso) only then
    internal ContextMenu Menu {get;}=new();

    // PREVIEW-53 (owner on 1.1.182: "normally it is instantaneous, but some times it just gets stuck... maybe system
    // overload"): each load notes its steps and when they began. After SlowAfterMs the loading text says which step it
    // waits on, with Try again, and the load is logged (steps, worker threads busy and queued) to preview-timing.log
    // in the settings folder; a load over a second is logged when it ends.
    internal const int SlowAfterMs = 3000;
    internal static string TimingLog => Path.Combine(Settings.Dir, "preview-timing.log");
    readonly Stopwatch clock = new();
    readonly ConcurrentQueue<(string Step, long At)> steps = new();
    volatile string step;
    FrameworkElement loadingMessage;
    StackPanel slowPanel;
    Button tryAgain;
    readonly DispatcherTimer slowTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    bool slowLogged;
    TextBlock slowStep;
    System.Windows.Controls.Border slowChip;
#if DEBUG
    internal static Func<Task> StepDelayForVerification;
    internal string SlowTextForVerification => ReferenceEquals(target.Content, slowPanel) ? ((TextBlock)slowChip.Child).Text + "\nWaiting for: " + slowStep.Text : null;
    internal bool SlowChipShownForVerification => ReferenceEquals(target.Content, slowPanel) && slowChip.IsVisible && (string)slowChip.Tag == "Accent";
    internal Button TryAgainForVerification => ReferenceEquals(target.Content, slowPanel) ? tryAgain : null;
#endif
    void Step(string name) { HangLog.Doing("preview: " + name); step = name; steps.Enqueue((name, clock.ElapsedMilliseconds)); }
    /// Work on a worker thread; the time it waited for one shows as its own step.
    /// PREVIEW-55 (#49): a thread of its own (PreviewThread), not the shared worker pool.
    Task<T> Run<T>(string name, Func<T> work, CancellationToken token)
    {
        Step(name + " (waiting for a worker thread)");
        return PreviewThread.Run(() => { Step(name); return work(); }, token);
    }
    void SlowTick()
    {
        if (disposed || State != "loading") { slowTimer.Stop(); return; }
        if (clock.ElapsedMilliseconds < SlowAfterMs) return;
        if (!slowLogged) { slowLogged = true; LogTiming("still loading"); }
        if (!ReferenceEquals(target.Content, loadingMessage) && !ReferenceEquals(target.Content, slowPanel)) return;
        if (slowPanel == null)
        {
            slowChip = PerformanceDetailBar.Chip("", "Accent"); slowChip.HorizontalAlignment = HorizontalAlignment.Center; slowChip.Margin = new(0, 0, 0, 10);
            System.Windows.Documents.Typography.SetNumeralAlignment(slowChip.Child, System.Windows.FontNumeralAlignment.Tabular);
            var waitingLabel = new TextBlock { Text = "Waiting for", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
            waitingLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            slowStep = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new(20, 2, 20, 0) };
            slowStep.SetResourceReference(TextBlock.ForegroundProperty, "Palette.E8EEF6");
            tryAgain = new Button { Content = "Try again", HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 12, 0, 0), Padding = new(14, 4, 14, 4) };
            tryAgain.Click += (_, _) => Refresh();
            slowPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            slowPanel.Children.Add(slowChip); slowPanel.Children.Add(waitingLabel); slowPanel.Children.Add(slowStep); slowPanel.Children.Add(tryAgain);
        }
        ((TextBlock)slowChip.Child).Text = $"Still loading… {clock.ElapsedMilliseconds / 1000} s";
        slowStep.Text = step;
        target.Content = slowPanel;
    }
    void LogTiming(string outcome)
    {
        ThreadPool.GetAvailableThreads(out int free, out _);
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {outcome} after {clock.ElapsedMilliseconds} ms: {Entry?.Name} [{ModuleId ?? "-"}]; steps: "
            + string.Join(", ", steps.Select(s => $"{s.Step} at {s.At} ms"))
            + $"; worker threads: {ThreadPool.ThreadCount}, {ThreadPool.PendingWorkItemCount} queued, {free} free\r\n";
        try
        {
            var log = TimingLog;
            if (new FileInfo(log) is { Exists: true, Length: > 256 * 1024 }) File.WriteAllLines(log, File.ReadAllLines(log).TakeLast(500));
            File.AppendAllText(log, line);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    internal string State { get; private set; } = "empty";
    internal Task Completion { get; private set; } = Task.CompletedTask;
    internal long Generation => generation;
#if DEBUG
    internal IViewer ViewerForVerification => viewer;
    internal string ArchiveDirectoryForVerification=>archiveContent?.Directory;
#endif
    internal Dictionary<string, int> Initializations { get; } = new();

    internal PreviewSession(MainWindow owner, ContentControl target, Action<string> title, bool autoplay = false)
    { this.owner = owner; this.target = target; this.title = title; this.autoplay = autoplay; sessions.Add(this); target.ContextMenu=Menu;Menu.Opened+=(_,_)=>FillMenu(); slowTimer.Tick+=(_,_)=>SlowTick(); }

    internal void Show(Entry entry,string moduleId=null)
    {
        if (disposed) return;
        Clear();
        Entry = entry;
        preferredModule=moduleId;
        if (entry == null || entry.IsUp) return;
        var revision = generation;
        cancellation = new();
        var token = cancellation.Token;
        var work = requestWork = new();
        title(entry.Name);
        State = "loading";
        clock.Restart(); steps.Clear(); slowLogged = false; Step("starting");
        target.Content = loadingMessage = BuiltinViewer.Message("Loading preview…");
        slowTimer.Stop(); slowTimer.Start();
        Completion = Load(entry, revision, token, work);
        Track(Completion);
    }

    async Task Load(Entry entry, long revision, CancellationToken token, List<Task> work)
    {
        IViewer selected = null;
        bool Current() => !disposed && generation == revision;
        try
        {
#if DEBUG
            if (StepDelayForVerification is { } delay) await delay();
#endif
            string path = entry.Path;
            // BROWSE-09: a remote file is previewed from a copy downloaded into this run's temp folder
            if (RemoteAddress.IsRemote(path))
            {
                if (entry.IsDir) { State = "unsupported"; target.Content = BuiltinViewer.Message("A folder on the server.\nOpen it to see what it holds."); return; }
                if (entry.Size > MainWindow.RemotePreviewLimit) { State = "unsupported"; target.Content = BuiltinViewer.Message("Too large to preview from the server.\nOpen downloads a copy and opens it."); return; }
                Step("downloading from the server");
                path = await owner.RemotePreviewCopy(entry, token);
                if (!Current() || token.IsCancellationRequested) return;
            }
            // ACCESS-10: administrator browsing previews a file the user may not read from the approved session's copy
            if (!entry.IsDir && !RemoteAddress.IsRemote(entry.Path) && await Run("checking access", () => AdministratorCopies.Needed(path), token))
            {
                Step("copying through the administrator session");
                string copy = await AdministratorCopies.Copy(path, MainWindow.RemotePreviewLimit, token);
                if (!Current() || token.IsCancellationRequested) { Track(PreviewThread.Run(() => AdministratorCopies.Release(copy))); return; }
                administratorCopy = copy; path = copy;
            }
            var preferred=preferredModule;
            var candidates=await Run("choosing a viewer",()=>PreviewModules.Candidates(entry).Where(m=>preferred==null||m.Id==preferred).ToArray(),token);
            if (!Current() || token.IsCancellationRequested) return;
            bool scopedHtml=candidates.FirstOrDefault()?.Id=="html";
            if (!scopedHtml && !entry.IsDir && PaneView.ArchiveOf(path) is { Inner.Length: > 0 })
            {
                var extracted = await Run("extracting from the archive", () => ArchiveContent.Preview(path, token), token);
                if (!Current() || token.IsCancellationRequested) { Track(PreviewThread.Run(extracted.Dispose)); return; }
                archiveContent = extracted; path = extracted.File;
            }
            foreach (var module in candidates)
            {
                token.ThrowIfCancellationRequested();
                IViewer candidate = module.Id switch
                {
                    "f3d"=>new F3dViewer(owner),"html"=>new HtmlViewer(entry),"csv"=>new CsvViewer(owner),
                    "database"=>new DatabaseViewer(owner),"mail"=>new MailViewer(entry),"certificate"=>new CertificateViewer(owner),"ebook"=>new Ebook.EbookViewer(owner,entry),
                    "design"=>new DesignThumbnailViewer(),"binary"=>new BinaryViewer(owner),"office"=>new OfficeViewer(owner,entry),"photocraft"=>new OfficeViewer(owner,entry,"photocraft"),"vectorcraft"=>new OfficeViewer(owner,entry,"vectorcraft"),"figcraft"=>new OfficeViewer(owner,entry,"figcraft"),"pdfcraft"=>new OfficeViewer(owner,entry,"pdfcraft"),"chm"=>new CompiledHelpViewer(owner,entry),"shortcut"=>new ShortcutViewer(owner),"registry"=>new RegistryViewer(owner),
                    "game"=>new GameViewer(entry),
                    "app" or "elf" or "dump" or "prefetch" or "clsid" or "mediainfo"=>new InspectionViewer(module.Id),
                    _=>new BuiltinViewer(module, owner, entry)
                };
                if (!await Run("checking " + module.Name, () => candidate.CanHandle(path), token)) { candidate.Cleanup(); continue; }
                if (!Current() || token.IsCancellationRequested) { candidate.Cleanup(); return; }
                selected = viewer = candidate;
                ModuleId = module.Id;
                if (module.Id == "game") gamePath = entry.Path;
                RendererId=module.Id;RendererDescription=module.Name;
                Initializations[module.Id] = Initializations.GetValueOrDefault(module.Id) + 1;
                candidate.Init();
                var context = new ContextObject(token, Current, content => target.Content = content, task => { work.Add(task); Track(task); }, autoplay,
                    (name,details)=>{RendererId=name;RendererDescription=string.IsNullOrWhiteSpace(details)?name:name+"\n"+details;title(entry.Name);});
                Step("rendering (" + module.Name + ")");
                candidate.Prepare(path, context);
                await candidate.View(path, context);
                if (Current() && !token.IsCancellationRequested)
                { State = "ready"; title(entry.Name); context.IsBusy = false; }
                return;
            }
            if (Current() && !token.IsCancellationRequested)
            {
                State = "unsupported";
                target.Content = BuiltinViewer.Message("No enabled preview module can display this file.\nChoose preview modules in Settings.");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (Current() && !token.IsCancellationRequested)
            { State = "error"; target.Content = BuiltinViewer.Message("Preview unavailable\n" + ex.Message); }
            selected?.Cleanup();
        }
        finally
        {
            if (!Current() || token.IsCancellationRequested) selected?.Cleanup();
            else
            {
                slowTimer.Stop();
                if (slowLogged || clock.ElapsedMilliseconds >= 1000) LogTiming(State);
            }
        }
    }

    internal void Clear()
    {
        ++generation;
        slowTimer.Stop();
        cancellation?.Cancel(); cancellation?.Dispose(); cancellation = null;
        viewer?.Cleanup(); viewer = null;
        if (archiveContent is { } extracted)
        {
            archiveContent = null;
            Track(ReleaseContent(extracted.Dispose, Completion, requestWork));
        }
        if (administratorCopy is { } copy)
        {
            administratorCopy = null;
            Track(ReleaseContent(() => AdministratorCopies.Release(copy), Completion, requestWork));
        }
        RendererId=RendererDescription=null;target.Content = null; title("");
        Entry = null; ModuleId = null; State = "empty";
    }
    internal void Refresh() { if (Entry is { } entry) Show(entry,PreviewModules.All.Any(m=>m.Id==preferredModule&&m.Enabled)?preferredModule:null); }
    void FillMenu()
    {
        Menu.Items.Clear();var entry=Entry;if(entry==null)return;
        long current=generation;
        foreach(var module in PreviewModules.Candidates(entry))
        {
            if(module.Id=="game"&&gamePath!=entry.Path&&Games.GameFiles.SharedType(entry.Path))continue;
            var item=new MenuItem{Header=module.Name,IsCheckable=true,IsChecked=ModuleId==module.Id};
            item.Click+=(_,_)=>{if(!disposed&&current==generation)Show(entry,module.Id);};Menu.Items.Add(item);
        }
    }
    static async Task ReleaseContent(Action release, Task load, List<Task> work)
    {
        try
        {
            await load;
            int observed = 0;
            while (observed < work.Count)
            { var pendingWork = work.Skip(observed).ToArray(); observed = work.Count; await Task.WhenAll(pendingWork); }
        }
        // PREVIEW-56: the copy's files are deleted off the UI thread.
        finally { await PreviewThread.Run(release); }
    }
    internal bool HandleKey(System.Windows.Input.Key key) => viewer is F3dViewer model ? model.HandleKey(key) : viewer is BuiltinViewer builtin && builtin.HandleKey(key);
    /// GAME-09: the card of a Switch file says what the key file lets it say.
    internal static void RefreshSwitch() { foreach (var session in sessions.ToArray()) if (session.Entry is { } entry && Games.GameFiles.IsSwitch(entry.Path)) session.Refresh(); }
    internal static void RefreshAll() { foreach (var session in sessions.ToArray()) session.Refresh(); }
    internal static void ClearAll() { foreach (var session in sessions.ToArray()) session.Clear(); }
    internal static async Task DrainAsync()
    {
        while (pending.Count > 0)
        { await Task.WhenAll(pending.ToArray()); pending.RemoveWhere(task => task.IsCompleted); }
    }
    static void Track(Task work)
    {
        pending.Add(work);
        _ = Observe(work);
    }
    static async Task Observe(Task work)
    {
        try { await work; }
        finally { pending.Remove(work); }
    }
    public void Dispose() { if (disposed) return; Clear(); disposed = true; sessions.Remove(this); }
}
