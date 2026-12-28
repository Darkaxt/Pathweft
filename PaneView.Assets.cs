// The icons, sync badges, thumbnails and game pictures of the rows: a folder's first ones when it is shown, then those scrolled to.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FileExplorer.Games;

namespace FileExplorer;

public partial class PaneView
{
    // Real Windows icons for Details/List rows (instead of outline glyphs). Plain files share one icon
    // per extension, so those are looked up once; exe/lnk/ico and folders carry their own.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ImageSource> IconByExt = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> OwnIcon = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".lnk", ".ico", ".url", ".cur", ".ani", ".msc", ".appref-ms" };
    CancellationTokenSource icons;
#if DEBUG
    internal Task IconsCompletionForVerification = Task.CompletedTask;
    internal readonly List<Task> IconTasksForVerification = new();
#endif
    const int FirstIcons = 5000, FirstThumbs = 3000;
    /// What was asked for already. Beyond a folder's first rows only those in view are asked about, once each (GAME-12e).
    HashSet<Entry> iconsServed = [], thumbsServed = [];

    /// stale: rows whose file was rewritten, asked again although they have an icon
    void StartIcons(ICollection<Entry> stale = null)
    {
        icons?.Cancel(); inView?.Cancel();
        var cts = icons = new CancellationTokenSource();
        var todo = AssetEntries().Where(e => !e.IsUp).Take(FirstIcons).ToList();
        iconsServed = [.. todo];
        var done = OnShellThread(64, ui => FetchIcons(todo, stale, cts.Token, ui));
#if DEBUG
        IconsCompletionForVerification = done;
        IconTasksForVerification.Add(done);
#endif
        ServeViewSoon();
    }

    /// One STA thread (the shell's icon, thumbnail and badge handlers expect that); its results reach the rows in batches.
    Task OnShellThread(int batch, Action<UiBatch> work)
    {
        var ended = new TaskCompletionSource();
        var t = new Thread(() =>
        {
            var ui = new UiBatch(Dispatcher, batch);
            try { work(ui); } finally { ui.Flush(); ended.SetResult(); }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return ended.Task;
    }

    static void FetchIcons(List<Entry> todo, ICollection<Entry> stale, CancellationToken token, UiBatch ui)
    {
        foreach (var e in todo)
        {
            if (token.IsCancellationRequested) return;
            if (!e.RestrictionChecked)
            {
                string reason = ReadOnlyIcons.Reason(e);
                ui.Add(() => { if (!token.IsCancellationRequested) { e.ReadOnlyReason = reason; e.RestrictionChecked = true; } });
            }
            if (e.SmallIcon != null && !GamePictures.Forgotten(e.SmallIcon) && stale?.Contains(e) != true) continue; // kept from the last time this folder was shown
            var ext = System.IO.Path.GetExtension(e.Name);
            bool shared = !e.IsDir && !OwnIcon.Contains(ext);
            // a file's own icon is cached by its timestamp, so a rewritten one isn't served the old answer
            ImageSource img = shared && IconByExt.TryGetValue(ext, out var cached) ? cached : Thumbnails.Get(e.Path, 32, iconOnly: true, stamp: shared ? 0 : e.Modified.Ticks);
            if (img == null)
            {
                if (GamePictures.Forgotten(e.SmallIcon)) ui.Add(() => e.SmallIcon = null);
                continue;
            }
            if (shared) IconByExt.TryAdd(ext, img);
            ui.Add(() => e.SmallIcon = img);
        }
        ui.Flush();
        // GAME-08: then the games' own icons, over the icon of their type
        foreach (var e in todo)
        {
            if (token.IsCancellationRequested) return;
            if (GamePictures.For(e, 32, token) is { } own && !ReferenceEquals(own, e.SmallIcon)) ui.Add(() => { if (!GamePictures.Forgotten(own)) e.SmallIcon = own; });
        }
        ui.Flush();
        FetchOverlays(todo, token, ui); // after all the icons: badges are per file, so slower
    }

    // Sync badges. The shell asks every overlay handler about every file (~4 ms each), so this runs
    // last, on the icon thread, and sets only what changed.
    static void FetchOverlays(IEnumerable<Entry> todo, CancellationToken token, UiBatch ui)
    {
        foreach (var e in todo)
        {
            if (token.IsCancellationRequested) return;
            var badge = Thumbnails.Overlay(e.Path);
            if (badge != e.Overlay) ui.Add(() => e.Overlay = badge);
        }
    }

    // Results from a pane's icon/thumbnail/overlay thread reach the UI in small batches below input
    // priority, not one dispatcher operation per row at Normal priority (which outranks input).
    internal sealed class UiBatch(Dispatcher dispatcher, int size = 64)
    {
        readonly List<Action> pending = new();
        long last = Environment.TickCount64;
        public void Add(Action a)
        {
            pending.Add(a);
            if (pending.Count >= size || Environment.TickCount64 - last >= 40) Flush();
        }
        public void Flush()
        {
            last = Environment.TickCount64;
            if (pending.Count == 0) return;
            var batch = pending.ToArray(); pending.Clear();
            dispatcher.BeginInvoke(() => { foreach (var a in batch) a(); }, DispatcherPriority.Background);
        }
    }

    // The sync apps tell the shell when a file's status changes (SHChangeNotify); MainWindow passes
    // the path on. A burst during a sync is gathered and re-asked once.
    readonly HashSet<string> overlayQueue = new(StringComparer.OrdinalIgnoreCase);
    DispatcherTimer overlayTimer;

    public void OverlayChanged(string path)
    {
        bool whole = path.Equals(Dir, StringComparison.OrdinalIgnoreCase);
        if (!whole && !items.Any(e => e.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) return;
        overlayQueue.Add(whole ? "*" : path);
        if (overlayTimer == null)
        {
            overlayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            overlayTimer.Tick += (_, _) =>
            {
                overlayTimer.Stop();
                var todo = items.Where(e => overlayQueue.Contains("*") || overlayQueue.Contains(e.Path)).ToList();
                overlayQueue.Clear();
                foreach (var e in todo) Thumbnails.ForgetOverlay(e.Path); // the point of the notice is that it changed
                var token = (icons ??= new()).Token;
                OnShellThread(64, ui => FetchOverlays(todo, token, ui));
            };
        }
        overlayTimer.Stop();
        overlayTimer.Start();
    }

    // Thumbnails load on a thread of their own, top of the list first.
    CancellationTokenSource thumbs;
    // Two sizes only, not one per mode: zooming between L and XL then costs no new thumbnails, and
    // an image already fetched at a larger size is kept instead of being asked for again.
    int ThumbSize => iconSize <= 96 ? 128 : 256;
    bool HasThumbs => Mode is not (ViewMode.Details or ViewMode.List);
    void StartThumbs()
    {
        thumbs?.Cancel(); inView?.Cancel();
        if (!HasThumbs) return;
        var cts = thumbs = new CancellationTokenSource();
        int size = ThumbSize;
        var todo = AssetEntries().Where(e => !e.IsUp).Take(FirstThumbs).ToList();
        thumbsServed = [.. todo];
        var done = OnShellThread(8, ui => FetchThumbs(todo, size, cts.Token, ui)); // a thumbnail costs more to show than an icon
#if DEBUG
        ThumbsCompletionForVerification = done;
#endif
        ServeViewSoon();
    }

    static void FetchThumbs(List<Entry> todo, int size, CancellationToken token, UiBatch ui)
    {
        foreach (var e in todo)
        {
            if (token.IsCancellationRequested) return;
            // the one we have is big enough; a game's picture may have come since
            bool enough = e.Thumb != null && e.ThumbSize >= size && !GamePictures.Forgotten(e.Thumb);
            if (enough && GamePictures.Own(e.Thumb)) continue;
            var img = GamePictures.For(e, size, token) ?? (enough ? null : Thumbnails.Get(e.Path, size, stamp: e.Modified.Ticks)); // GAME-08
            if (img != null) ui.Add(() => { if (!GamePictures.Forgotten(img)) { e.ThumbSize = size; e.Thumb = img; } });
            else if (GamePictures.Forgotten(e.Thumb)) ui.Add(() => { e.Thumb = null; e.ThumbSize = 0; });
        }
    }

    // GAME-12e: a second worker for the rows scrolled to beyond the first ones; it does not stop the first.
    CancellationTokenSource inView;
    DispatcherTimer inViewTimer;
#if DEBUG
    internal Task ThumbsCompletionForVerification = Task.CompletedTask, InViewForVerification = Task.CompletedTask;
#endif
    void ServeViewSoon()
    {
        if (indexedSearch || List.Items.Count <= (HasThumbs ? FirstThumbs : FirstIcons)) return; // an index search asks for the rows in view alone
        if (inViewTimer == null)
        {
            inViewTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(200) };
            inViewTimer.Tick += (_, _) => { inViewTimer.Stop(); ServeView(); };
        }
        inViewTimer.Stop(); inViewTimer.Start();
    }
    void ServeView()
    {
        inView?.Cancel(); // what it did not reach is not marked as served
        if (indexedSearch) return;
        var shown = RealizedRows(AssetEntries()).Where(e => !e.IsUp && InSight(e)).ToList();
        var iconless = shown.Where(e => !iconsServed.Contains(e)).ToList();
        var thumbless = HasThumbs ? shown.Where(e => !thumbsServed.Contains(e)).ToList() : [];
        if (iconless.Count + thumbless.Count == 0) return;
        var token = (inView = new()).Token;
        int size = ThumbSize;
        var (iconsNow, thumbsNow) = (iconsServed, thumbsServed); // of this list: another one starts its own
        var done = OnShellThread(16, ui =>
        {
            FetchThumbs(thumbless, size, token, ui);
            if (!token.IsCancellationRequested) ui.Add(() => thumbsNow.UnionWith(thumbless));
            FetchIcons(iconless, null, token, ui);
            if (!token.IsCancellationRequested) ui.Add(() => iconsNow.UnionWith(iconless));
        });
#if DEBUG
        InViewForVerification = done;
#endif
    }
    /// Really on screen: the list also keeps a page of rows ready above and below.
    bool InSight(Entry e)
    {
        if (List.ItemContainerGenerator.ContainerFromItem(e) is not FrameworkElement row) return false;
        var at = row.TranslatePoint(default, List);
        return at.Y < List.ActualHeight && at.Y + row.ActualHeight > 0 && at.X < List.ActualWidth && at.X + row.ActualWidth > 0;
    }

    /// A game's picture was read (the folder command, a preview): this list's row and tile get it, over a thumbnail of the same size too.
    internal void GamePictureArrived(string path)
    {
        var rows = items.Where(e => e.Path.Equals(path, StringComparison.OrdinalIgnoreCase)).ToList();
        if (rows.Count == 0) return;
        int size = HasThumbs ? ThumbSize : 0;
        Task.Run(() =>
        {
            foreach (var e in rows)
            {
                var small = GamePictures.For(e, 32, CancellationToken.None);
                var large = size == 0 || small == null ? null : GamePictures.For(e, size, CancellationToken.None);
                if (small == null) continue;
                Dispatcher.BeginInvoke(() =>
                {
                    if (!GamePictures.Forgotten(small)) e.SmallIcon = small;
                    if (large != null && !GamePictures.Forgotten(large)) { e.ThumbSize = size; e.Thumb = large; }
                }, DispatcherPriority.Background);
            }
        });
    }
    /// All of a kind were forgotten. Lists that are not on screen need no telling: a picture knows that it is forgotten, and is
    /// replaced when its row is shown again.
    internal void GamePicturesCleared() { StartIcons(); StartThumbs(); }
}
