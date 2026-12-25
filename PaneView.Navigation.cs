using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace FileExplorer;

public partial class PaneView : UserControl
{
    public void Navigate(string dir, string select = null, bool record = true)
        => Navigate(dir,select,record,refresh:false);

    // Only a confirmed missing local descendant can be repaired. Exists hides
    // access errors as false; a failed drive/provider must keep its destination.
    internal static string RecoverMissingFolder(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||path==ThisPC)return path;
        try
        {
            if(IsRemote(path)||ArchiveOf(path)!=null)return path;
            var original=new DirectoryInfo(path);
            _=File.GetAttributes(original.Root.FullName);
            for(var current=original;current!=null;current=current.Parent)
            {
                try
                {
                    return (File.GetAttributes(current.FullName)&FileAttributes.Directory)!=0
                        ? current.FullName : path;
                }
                catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    // The next iteration tests the parent, not a guessed root.
                }
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { }
        return path;
    }

    void Navigate(string dir,string select,bool record,bool refresh)
    {
        if(SpaceAnalyzing){AfterSpace(()=>Navigate(dir,select,record));return;}
        HangLog.Doing(refresh?"folder: read again":"folder: opened");
        if (dir.Equals(ThisPC, StringComparison.OrdinalIgnoreCase)) { NavigateThisPC(select ?? Dir, record); return; }
        if (RemoteAddress.IsRemote(dir)) { NavigateRemote(dir, select, record); return; } // BROWSE-09
        if (ArchiveOf(dir) is { } inArchive) { NavigateArchive(dir.TrimEnd('\\'), inArchive, select ?? ChildToward(dir, Dir), record); return; }
        select ??= ChildToward(dir, Dir);
        if (IsServer(dir)) { NavigateServer(dir.TrimEnd('\\'), select, record); return; }
        DirectoryInfo di;
        try
        {
            di = new DirectoryInfo(BrowsedPath.Ask(() => RecoverMissingFolder(dir), dir)); // CORE-50: a drive that does not answer now is repaired after the read
            // Availability/access failures are reported by the background read.
            // Commit tab/header identity first, even for an unavailable drive.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            Error?.Invoke(ex.Message);
            return;
        }

        bool foregroundLoading=loadingListing>=0;
        int v = GoTo(di.FullName, record,preserveAddress:refresh&&di.FullName.Equals(Dir,StringComparison.OrdinalIgnoreCase)&&!InSearch);
        ListingLoading(v,!refresh||foregroundLoading);
        accessReading?.Cancel();accessReading?.Dispose();var access=accessReading=new();var accessToken=access.Token;bool administrator=AdministratorSession.BrowsingFor(di.FullName);
        // Observe before reading or sizing: an installation can finish during either operation.
        if(watched!=di.FullName)Watch();

        // Show the folder as we last saw it, immediately; the read below replaces it a moment later.
        // Without this, every tab switch waits on the disk — measured at 1.2 s for a cold folder.
        bool hidden = ShowsHidden;
        var cached = Cached(di.FullName);
        // A refresh of the folder on screen: its rows are the cached ones, and showing them again would
        // rebuild the list, drop the selection and jump the scroll — every 400 ms in a busy folder.
        bool onScreen = cached != null && cached.Items == items;
        if (cached != null && !onScreen) { ShowItems(cached.Items, select, animate: false, concealed: cached.Concealed); StartPasses(); }

        // Reading the folder can block — on a network share for
        // the best part of a second — so they happen off the UI thread and the list is handed over
        // when it's ready. The window never freezes on a folder change.
        Task.Run(async () =>
        {
#if DEBUG
            BeforeListingForVerification?.Invoke(di.FullName);
#endif
            // Always read: a folder's timestamp moves when a child is added, removed or renamed, but not
            // when a file inside is rewritten — a growing download or log kept its old size forever.
            Interlocked.Increment(ref listingReads);
            long stamp;List<Entry> list;Exception error;int concealed;
            try{stamp = Stamp(di.FullName);(list,error,concealed)=await ReadFolderAsync(di,hidden,administrator,accessToken);}
            // Shown like any other failure: without an answer the pane would load for ever.
            catch(Exception ex)when(ex is not OperationCanceledException){stamp=0;list=new();error=ex;concealed=0;}
            finally{Interlocked.Decrement(ref listingReads);}
            string repaired = error is DirectoryNotFoundException ? RecoverMissingFolder(di.FullName) : di.FullName;

            Dispatcher.BeginInvoke(() =>
            {
                if (v != navVersion||access.IsCancellationRequested) return; // the user has already moved on
                ListingLoaded(v);
                if (repaired != di.FullName) { Navigate(repaired, null, record: false); return; }
                if (error != null)
                {
                    Listed=false;
                    ShowItems(new List<Entry>(), null); // denied is not an empty folder or a cached privileged listing
                    ShowFolderFailure(error);
                    Error?.Invoke(error.Message);
                    StatsChanged?.Invoke();
                    return;
                }
                ClearFolderFailure();
                // Same files as the rows on screen: only sizes and dates are brought up to date, so the
                // scroll position, the selection and the icons stay. Otherwise the list is replaced.
                bool shown = cached != null && cached.Items == items||refresh&&itemsFolder==di.FullName;
                if (shown && Patch(list))
                {
                    concealedCount = concealed;
                    Remember(di.FullName, items as List<Entry>??items.ToList(), stamp, hidden, concealed);
                    if (select != null && items.FirstOrDefault(e => e.Name.Equals(select, StringComparison.OrdinalIgnoreCase)) is { } row)
                    {
                        List.SelectedItem = row;
                        List.ScrollIntoView(row);
                        // a file shown from outside, in the folder already on screen: the keyboard goes to it too
                        if (List.IsKeyboardFocusWithin && renamingEntry == null) Dispatcher.BeginInvoke(FocusSelectedRow, DispatcherPriority.Loaded);
                    }
                }
                else
                {
                    Remember(di.FullName, list, stamp, hidden, concealed);
                    ShowItems(list, select, animate: cached == null, keep: shown, concealed: concealed);
                    StartPasses();
                }
                if (pendingSelect != null) ApplyPendingSelect();
                if (watched != di.FullName) Watch();
                Listed = true;
                UpdateFooter();
                StatsChanged?.Invoke();
                RefreshContentStates();
                StartPrefetch();
                // at startup: after the window's first frame
            }, WindowShown ? DispatcherPriority.Normal : DispatcherPriority.Background);
        });
    }

    void StartPasses()
    {
        StartSizing();
        StartVersions();
        StartThumbs();
        StartIcons();
        QueueHashes();
    }


    // ---- \\server: its shares, as folders (DirectoryInfo can't open a bare server name) ----
    static bool IsServer(string p) => p.StartsWith(@"\\") && p.Trim('\\').Length > 0 && !p.Trim('\\').Contains('\\');

    /// A share or a mapped network drive: anything asked of it may wait for the network. Telling which
    /// it is doesn't (the drive type comes from the mapping, not from the server).
    public static bool IsRemote(string p)
    {
        if (p.StartsWith(@"\\")) return true;
        try { return new DriveInfo(System.IO.Path.GetPathRoot(p)).DriveType == DriveType.Network; }
        catch (ArgumentException) { return false; }
    }
    static string ServerOf(string unc) => @"\\" + unc.TrimStart('\\').Split('\\')[0];

    void NavigateServer(string server, string select, bool record)
    {
        int v = GoTo(server, record);
        ListingLoading(v,true);
        StopFolderWatch();
        sizing?.Cancel();
        Task.Run(() =>
        {
            var shares = NetShares(server);
            Dispatcher.BeginInvoke(() =>
            {
                if (v != navVersion) return;
                ListingLoaded(v);
                if (shares == null) { Error?.Invoke($"Can't list the shares on {server}"); return; }
                ShowItems(shares.Select(s => new Entry { Name = s, Path = $@"{server}\{s}", IsDir = true, Size = -2 }).ToList(), select);
                StartIcons();
            });
        });
    }

    /// This PC (Favorites, and Up from a drive): the drives, as rows. Its path is the shell's parsing name, which every
    /// file call refuses, so nothing can be pasted, dropped or created "in" it.
    public const string ThisPC = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
    public static string NameOf(string path) => path.Equals(ThisPC, StringComparison.OrdinalIgnoreCase) ? "This PC"
        : RemoteAddress.TryParse(path, out var remote) ? (remote.Path == "/" ? remote.Host : RemotePath.Name(remote.Path))
        : System.IO.Path.GetFileName(path.TrimEnd('\\'));

    // ---- inside a ZIP or TAR (1.0.60): its folders as rows; the path goes on past the archive, "C:\a\b.zip\docs" ----
    /// The archive this pane shows, and the folder inside it ('/'-separated, "" = its top); null on a real folder.
    public (string Archive, string Inner)? ArchiveRoot { get; private set; }
    /// The archive as this pane shows it ("C:\a\outer.zip\inner.7z" for a nested one, whose ArchiveRoot is its working copy).
    public string ArchivePath => ArchiveRoot is { } at ? (at.Inner.Length == 0 ? Dir.TrimEnd('\\') : Dir.TrimEnd('\\')[..^(at.Inner.Length + 1)]) : null;

    /// The archive a path runs through, if any. Only paths that name one are looked at on disk.
    public static (string Archive, string Inner)? ArchiveOf(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        path = path.TrimEnd('\\');
        (string, string)? assumed = null;
        for (var at = path; at != null && at.Length > 3; at = System.IO.Path.GetDirectoryName(at))
        {
            string inner = at.Length == path.Length ? "" : path[(at.Length + 1)..].Replace('\\', '/');
            if (Archive.NestedCopy(at) is { } copy) return (copy, inner); // an archive inside an archive, once opened
            if (!Archive.IsArchiveName(at) && !ComicAsFolder(at, inner)) continue; // ARCS-06: a comic only when entered
            switch (ArchiveThere(at))
            {
                case true: return (at, inner);
                case null: assumed = (at, inner); break; // nothing lies below a file: an archive further up is the one on disk
            }
        }
        return assumed;
    }

    // CORE-50: asked at every change of the view shown; a drive that does not answer leaves it an archive.
    sealed record Confirmed(string Path, long At);
    static volatile Confirmed confirmed = new("", 0);
    // CORE-54: until when a drive is not asked again: while a question is unanswered, and for a second after a slow answer. A selection
    // of a hundred archives on a cloud drive would otherwise hold the window a hundred times.
    static readonly ConcurrentDictionary<string, long> notAsked = new(StringComparer.OrdinalIgnoreCase);
    // Folders with an archive's name, as last answered: they stay folders while their drive is not asked.
    static readonly ConcurrentDictionary<string, bool> namedLikeOne = new(StringComparer.OrdinalIgnoreCase);
    /// Whether it is a file; null when the drive was not asked or did not answer in time, and it is taken for one.
    static bool? ArchiveThere(string path)
    {
        if (confirmed is var last && last.Path == path && Environment.TickCount64 - last.At < 1000) return true;
        if (Dispatcher.FromThread(Thread.CurrentThread) == null) return File.Exists(path); // a worker waits for the real answer
        string drive = System.IO.Path.GetPathRoot(path) ?? "";
        if (notAsked.TryGetValue(drive, out long until) && Environment.TickCount64 < until) return namedLikeOne.ContainsKey(path) ? false : null;
        notAsked[drive] = long.MaxValue;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool? there = BrowsedPath.Ask<bool?>(() =>
        {
            try
            {
                bool file = File.Exists(path);
                if (file) namedLikeOne.TryRemove(path, out _); else namedLikeOne[path] = true;
                return file;
            }
            finally { notAsked[drive] = clock.ElapsedMilliseconds > 5 ? Environment.TickCount64 + 1000 : 0; }
        }, namedLikeOne.ContainsKey(path) ? false : null);
        if (there == true) confirmed = new(path, Environment.TickCount64);
        return there;
    }

    /// This PC and the inside of an archive: shown like folders, but nothing can be copied, moved or created "in" them.
    public static bool IsVirtual(string dir) => dir == ThisPC || RemoteAddress.IsRemote(dir) || ArchiveOf(dir) != null;

    /// Whether a row stands inside an archive; asked on a worker, once for each folder the rows come from.
    static Func<string, bool> InsideArchives()
    {
        var folders = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        return path =>
        {
            string folder = System.IO.Path.GetDirectoryName(path.TrimEnd('\\')) ?? "";
            if (!folders.TryGetValue(folder, out bool inside)) folders[folder] = inside = ArchiveOf(folder) != null;
            return inside;
        };
    }

    void NavigateArchive(string dir, (string Archive, string Inner) at, string select, bool record)
    {
        int v = GoTo(dir, record);
        ListingLoading(v,true);
        ArchiveRoot = at;
        StopFolderWatch();
        sizing?.Cancel();
        string shown = dir.TrimEnd('\\'), virtualArchive = at.Inner.Length == 0 ? shown : shown[..^(at.Inner.Length + 1)];
        EnterComic(virtualArchive);
        var reading = at;
        Task.Run(() =>
        {
            try { reading = Archive.Resolve(at, virtualArchive); return (Archive.List(reading.Archive, reading.Inner), (Exception)null); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) { return (null, ex); }
        }).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (v != navVersion) return;
            ListingLoaded(v);
            var (items, error) = t.IsFaulted ? (null, t.Exception.GetBaseException()) : t.Result; // an unexpected archive failure must not escape on the dispatcher
            // ARCHIVE-15: as 7-Zip and Explorer, the archive whose password failed asks for it on opening (a nested
            // archive's encrypted entry asks for the archive holding it), again after a wrong one
            string locked = error is ArchivePasswordException failed ? failed.Archive
                : error != null && !Archive.HasPassword(reading.Archive) && (Archive.HidesNames(reading.Archive) || Archive.NeedsPassword(reading.Archive, new[] { "" })) ? reading.Archive : null;
            if (locked != null && ArchivePasswordNeeded?.Invoke(locked, error is ArchivePasswordException { Wrong: true }) == true)
            { Navigate(dir, select, record: false); return; }
            if (error != null)
            {
                // not an empty folder: the pane says what stopped the listing and offers to try again
                ShowItems(new List<Entry>(), null);
                ShowArchiveFailure(error, locked != null);
                Listed = true; Error?.Invoke("Archive unavailable · " + error.Message); StatsChanged?.Invoke(); return;
            }
            at = reading; ArchiveRoot = at; // the archive really read (a nested one's working copy)
            string changeReason = Archive.ChangeReason(at.Archive);
            var shownMembers = items.Where(i => FileVisibility.Visible(i.Name, i.Attributes, ShowsHidden)).ToList();
            ShowItems(shownMembers.Select(i => new Entry { Name = i.Name, Path = dir + "\\" + i.Name, IsDir = i.IsDir, Size = i.Size, Modified = i.Modified, Crc = i.Crc,
                ReadOnlyReason = changeReason.Length > 0 ? "Archive contents are read-only: " + changeReason : ReadOnlyIcons.AttributeReason(i.IsDir, i.Attributes), RestrictionChecked = true }).ToList(), select, concealed: items.Count - shownMembers.Count);
            if (pendingSelect != null) ApplyPendingSelect();
            ReadOnlyWatermark.Visibility = changeReason.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            StartIcons();
            Listed = true; StatsChanged?.Invoke();
        }));
    }

    void NavigateThisPC(string from, bool record)
    {
        int v = GoTo(ThisPC, record);
        ListingLoading(v,true);
        StopFolderWatch();
        sizing?.Cancel();
        driveListingWork=Task.Run(() => MainWindow.ReadDrives()).ContinueWith(t => Dispatcher.InvokeAsync(() =>
        {
            if (v != navVersion) return;
            ListingLoaded(v);
            var drives = DriveEntries(t.Result);
            ShowItems(drives, drives.FirstOrDefault(e => e.Path.Equals(from, StringComparison.OrdinalIgnoreCase))?.Name);
            StartIcons();
            Listed = true; StatsChanged?.Invoke();
        }).Task).Unwrap();
    }
    internal Task driveListingWork=Task.CompletedTask;
    internal static List<Entry> DriveEntries(IEnumerable<MainWindow.DriveRow> rows)=>rows.Where(d=>d.Available).Select(d=>new Entry{Name=$"{d.Name.TrimEnd('\\')}  {d.Label}",Path=d.Name,IsDir=true,Size=-2,IsDrive=true,DriveTotal=d.Total,DriveFree=d.Free,DriveFormat=d.Format,DriveRawFormat=d.RawFormat,DriveConnection=d.Connection,DriveLocation=d.RemotePath,DriveCloudQuota=d.CloudQuota,DriveMountTotal=d.MountTotal,DriveMountFree=d.MountFree}).ToList();
    internal void RefreshThisPC(IEnumerable<MainWindow.DriveRow> rows)
    {
        if(Dir!=ThisPC||InSearch||!Listed)return;
        var updated=DriveEntries(rows).OrderBy(e=>e.Path,ExplorerOrder.Instance).ToList();
        ShowItems(updated,List.SelectedItem is Entry selected?selected.Name:null,animate:false,keep:true);StartIcons();
    }

    [System.Runtime.InteropServices.DllImport("netapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int NetShareEnum(string server, int level, out IntPtr buf, int prefMax, out int read, out int total, IntPtr resume);
    [System.Runtime.InteropServices.DllImport("netapi32.dll")] static extern int NetApiBufferFree(IntPtr buf);

    /// Disk shares on a server (no admin shares like C$), or null if it can't be reached.
    static List<string> NetShares(string server)
    {
        if (NetShareEnum(server, 1, out var buf, -1, out int read, out _, IntPtr.Zero) != 0) return null;
        try
        {
            var list = new List<string>();
            int size = IntPtr.Size * 3; // SHARE_INFO_1: name, type, remark
            for (int i = 0; i < read; i++)
            {
                var row = buf + i * size;
                var name = System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(row));
                int type = System.Runtime.InteropServices.Marshal.ReadInt32(row + IntPtr.Size);
                if (type == 0 && name != null) list.Add(name); // STYPE_DISKTREE; special shares carry a high bit
            }
            return list;
        }
        finally { NetApiBufferFree(buf); }
    }


    void BuildCrumbs()
    {
        Crumbs.Children.Clear();
        var parts = new List<(string Name, string Path)>();
        bool remote = RemoteAddress.TryParse(Dir, out var remoteAt);
        if (Dir == ThisPC) parts.Add(("This PC", ThisPC));
        else if (remote) parts.AddRange(RemoteCrumbs(remoteAt));
        else if (!IsServer(Dir))
            for (var d = new DirectoryInfo(Dir); d != null; d = d.Parent)
                parts.Insert(0, (d.Parent != null ? d.Name : d.Name.TrimEnd('\\').Split('\\')[^1], d.FullName)); // "C:", or the share's name
        if (Dir.StartsWith(@"\\")) parts.Insert(0, (ServerOf(Dir), ServerOf(Dir)));
        for (int i = 0; i < parts.Count; i++)
        {
            var path = parts[i].Path;
            var b = new Button { Content = new TextBlock { Text = parts[i].Name }, Style = (Style)FindResource("Ghost") };
            b.Click += (_, _) => { Navigate(path); List.Focus(); };
            b.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { OpenInBackgroundTab(path); e.Handled = true; } };
            Crumbs.Children.Add(b);
            if (remote) continue; // a server's folders are listed by opening them
            // Explorer's chevron: the folders inside this one, to jump sideways without going up first
            var next = i + 1 < parts.Count ? parts[i + 1].Path : null;
            var chevron = new Button
            {
                Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 8, Foreground = MainWindow.Hex("#80FFFFFF") },
                Style = (Style)FindResource("Chevron"), ToolTip = "Folders in " + parts[i].Name,
            };
            System.Windows.Automation.AutomationProperties.SetName(chevron, "Folders in " + parts[i].Name);
            chevron.Click += (_, _) => ShowSubfolders(chevron, path, next);
            Crumbs.Children.Add(chevron);
        }
    }

    async void ShowSubfolders(Button anchor, string folder, string current)
    {
        bool hidden = ShowsHidden;
        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = hidden ? 0 : FileAttributes.Hidden };
        var dirs = await Task.Run(() =>
        {
            try
            {
                if (folder == ThisPC) return DriveInfo.GetDrives().Select(d => d.Name).ToList();
                if (IsServer(folder)) return NetShares(folder)?.Select(s => $@"{folder}\{s}").ToList() ?? new();
                return Directory.EnumerateDirectories(folder, "*", opts).Where(d => FileVisibility.Visible(System.IO.Path.GetFileName(d), 0, hidden)).Take(500).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new List<string>(); }
        });
        if (hidden != ShowsHidden || dirs.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, MaxHeight = 480 };
        foreach (var d in dirs.OrderBy(d => d, ExplorerOrder.Instance))
        {
            var path = d;
            var mi = new MenuItem
            {
                Header = new TextBlock { Text = System.IO.Path.GetFileName(d) is { Length: > 0 } n ? n : d }, // a drive (This PC's) by its root // a string header would eat underscores as access keys
                FontWeight = d.Equals(current, StringComparison.OrdinalIgnoreCase) ? FontWeights.SemiBold : FontWeights.Normal,
            };
            mi.Click += (_, _) => { Navigate(path); List.Focus(); };
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }


    /// <summary>Going up to a folder that holds the one on screen, by any road (Up, Back, a breadcrumb, a typed
    /// path): the name of the folder just left, so it is selected and a long listing does not start over
    /// from the top. Null when <paramref name="to"/> is not above <paramref name="from"/>.</summary>
    static string ChildToward(string to, string from)
    {
        var above = to.TrimEnd('\\') + "\\";
        if (from == null || !from.StartsWith(above, StringComparison.OrdinalIgnoreCase)) return null;
        var next = from.Substring(above.Length).Split('\\')[0];
        return next.Length > 0 ? next : null;
    }

    public void Back(int steps = 1) => Step(back, fwd, steps);
    public void Forward(int steps = 1) => Step(fwd, back, steps);
    /// Goes steps folders along from, each folder passed over (and this one) moving onto to, as single steps would.
    void Step(Stack<string> from, Stack<string> to, int steps)
    {
        if (steps < 1 || from.Count < steps) return;
        to.Push(Dir);
        for (int i = 1; i < steps; i++) to.Push(from.Pop());
        Navigate(from.Pop(), record: false);
    }
    public void Up()
    {
        if (RemoteAddress.TryParse(Dir, out var remote)) { if (RemoteParent(remote) is { } parent) Navigate(parent, RemotePath.Name(remote.Path)); return; }
        if (IsServer(Dir) || Dir == ThisPC) return;
        var name = System.IO.Path.GetFileName(Dir.TrimEnd('\\'));
        if (Directory.GetParent(Dir) is { } p) Navigate(p.FullName, name);
        else if (Dir.StartsWith(@"\\")) Navigate(ServerOf(Dir), name); // share root → the server's shares
        else Navigate(ThisPC, Dir); // a drive → This PC, with the drive selected
    }


    /// Back, Forward and Up open where they would go in a new tab on a middle click, as in a browser.
    void Nav_MiddleClick(object s, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        var target = (string)((FrameworkElement)s).Tag switch
        {
            "back" => back.Count > 0 ? back.Peek() : null,
            "fwd" => fwd.Count > 0 ? fwd.Peek() : null,
            _ => UpTarget(),
        };
        if (target != null) OpenInBackgroundTab(target);
        e.Handled = true;
    }

    /// Right-click on Back or Forward: this tab's earlier (or later) folders, nearest first, as Explorer's. A click
    /// goes there in one step, the folders passed over moving to the other side; a middle click opens it in a new tab.
    void Nav_History(object s, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var button = (FrameworkElement)s;
        bool backward = (string)button.Tag == "back";
        var steps = (backward ? back : fwd).ToList(); // a Stack lists its top, the nearest folder, first
        if (steps.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, MaxHeight = 480 };
        for (int i = 0; i < steps.Count; i++)
        {
            int count = i + 1; string path = steps[i];
            var item = new MenuItem
            {
                Header = new TextBlock { Text = NameOf(path) }, // a TextBlock: a string header would eat underscores as access keys
                InputGestureText = MainWindow.ParentForMenu(path),
                ToolTip = path,
                Icon = MainWindow.ShellIcon(path, "", 16, new Thickness(0)),
            };
            item.Click += (_, _) => { if (backward) Back(count); else Forward(count); FocusKeepingRow(); };
            item.PreviewMouseUp += (_, up) => { if (up.ChangedButton == MouseButton.Middle) { menu.IsOpen = false; OpenInBackgroundTab(path); up.Handled = true; } };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    string UpTarget() =>
        RemoteAddress.TryParse(Dir, out var remote) ? RemoteParent(remote) :
        IsServer(Dir) || Dir == ThisPC ? null : Directory.GetParent(Dir)?.FullName ?? (Dir.StartsWith(@"\\") ? ServerOf(Dir) : ThisPC);


    public void EditPath()
    {
        StopLiveFilter();
        PathBox.Text = Dir==ThisPC ? "This PC" : Dir;
        PathBox.Visibility = Visibility.Visible;
        Crumbs.Visibility = Visibility.Hidden;
        FilterHint.Visibility=Visibility.Collapsed;
        PathBox.Focus(); PathBox.SelectAll();
    }
    TextBox PathBox=>FilterBox;
    void EndEditPath()
    {
        if(liveFiltering){Suggest.IsOpen=false;FilterBox.Visibility=Visibility.Visible;Crumbs.Visibility=Visibility.Hidden;FilterHint.Visibility=FilterBox.Text.Length==0?Visibility.Visible:Visibility.Collapsed;return;}
        Suggest.IsOpen=false;FilterHint.Visibility=Visibility.Collapsed;
        PathBox.Visibility=InSearch?Visibility.Visible:Visibility.Collapsed;
        Crumbs.Visibility=InSearch?Visibility.Hidden:Visibility.Visible;
    }
    void Crumbs_Click(object s, MouseButtonEventArgs e) { if (e.OriginalSource is Border) EditPath(); }
    // middle-click on the empty part of the path: the folder above, in a new tab (a segment opens itself)
    void Crumbs_MiddleClick(object s, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || e.OriginalSource is not Border || UpTarget() is not { } up) return;
        OpenInBackgroundTab(up);
        e.Handled = true;
    }


    string TypedPath => Environment.ExpandEnvironmentVariables(PathBox.Text.Trim().Trim('"'));

    // Preview, not KeyDown: the text box itself handles Up/Down (caret) before KeyDown would see them.
    async void PathBox_PreviewKeyDown(object s, KeyEventArgs e)
    {
        if(liveFiltering)
        {
            switch(e.Key)
            {
                case Key.Escape: StopLiveFilter(); FocusList(); break;
                case Key.Enter or Key.Down: FocusList(); break;
                default: return;
            }
            e.Handled=true;return;
        }
        bool open = Suggest.IsOpen && SuggestList.Items.Count > 0;
        switch (e.Key)
        {
            case Key.Down when open: SuggestList.SelectedIndex = Math.Min(SuggestList.SelectedIndex + 1, SuggestList.Items.Count - 1); break;
            case Key.Up when open: SuggestList.SelectedIndex = Math.Max(SuggestList.SelectedIndex - 1, -1); break;
            case Key.Tab when open: CompleteSuggestion(); break;
            case Key.Enter:
                e.Handled=true;
                // BROWSE-01/02: a chosen suggestion switches to its tab, runs its saved search or goes to its folder
                if(open&&SuggestionOf(SuggestList.SelectedItem) is { } pick){ActivateSuggestion(pick);}
                else await SubmitAddressAsync();
                return;
            case Key.Escape when open: Suggest.IsOpen = false; break; // the draft stays
            case Key.Escape: ClearFilter();EndEditPath(); List.Focus(); break;
            default: return;
        }
        e.Handled = true;
    }
    void PathBox_Lost(object s, KeyboardFocusChangedEventArgs e)
    {
        if (TextMenu.Took(s, e, EndEditPath)) Suggest.IsOpen = false; // BROWSE-18: its own Cut, Copy, Paste menu
        else EndEditPath();
    }

    void Back_Click(object s, RoutedEventArgs e) { FocusKeepingRow(); Back(); }
    void Fwd_Click(object s, RoutedEventArgs e) { FocusKeepingRow(); Forward(); }
    void Up_Click(object s, RoutedEventArgs e) { FocusKeepingRow(); Up(); }
}
