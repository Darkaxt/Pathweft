#if DEBUG
using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FileExplorer;

public partial class MainWindow
{
    internal async Task VerifySizes18(string root, Action<bool,string> check)
    {
        string parent=Directory.CreateDirectory(Path.Combine(root,"size-view")).FullName;
        string package=Directory.CreateDirectory(Path.Combine(parent,"DeckCraft")).FullName;
        string sibling=Directory.CreateDirectory(Path.Combine(parent,"unchanged")).FullName;
        File.WriteAllBytes(Path.Combine(sibling,"keep.bin"),new byte[37]);
        // Do not reactivate the pane after listing: that used to hide the stale
        // toolbar state seen on a normal asynchronous folder navigation.
        SetActive(Left);
        await S1Verification.Navigate(Left,parent);
        check(Left.CanAnalyzeSpace&&AnalyzeSpaceCommand.IsEnabled,"Analyze space becomes enabled when the active asynchronous folder listing is ready");
        await Sizes(Left,()=>Left.Items.All(e=>e.Size>=0));
        var row=Left.Items.Single(e=>e.Name=="DeckCraft");
        Left.ListForVerification.SelectedItem=row;
        check(row.Size==0,"Empty folder initially has a measured zero");
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var watcher=(FileSystemWatcher)typeof(PaneView).GetField("watcher",flags).GetValue(Left);
        check(watcher.IncludeSubdirectories,"The actual visible-folder observer covers nested descendants");
        string release=Path.Combine(package,"releases","1.0","portable");
        string file=Path.Combine(release,"renderer.bin");
        var created=Sizes(Left,()=>row.Size==213_000_000);
        await Task.Run(()=>{Directory.CreateDirectory(release);using var stream=File.Create(file);stream.SetLength(213_000_000);});
        await created;
        check(ReferenceEquals(Left.Selected.Single(),row)&&Left.FolderTotal==213_000_037,"Nested external installation updates the same selected ancestor row and folder total without refresh");
        await S1Verification.Navigate(Right,package);
        await Sizes(Right,()=>Right.Items.Single().Size==213_000_000);
        bool blinked=false,totalDropped=false;
        long retainedTotal=Left.FolderTotal;
        void ObserveRefresh()
        {
            var current=Left.Items.SingleOrDefault(e=>e.Name=="DeckCraft");
            if(current!=null)blinked|=current.SizeText=="…";
            totalDropped|=Left.FolderTotal<retainedTotal;
        }
        System.ComponentModel.PropertyChangedEventHandler observeRow=(_,_)=>ObserveRefresh();
        row.PropertyChanged+=observeRow;Left.StatsChanged+=ObserveRefresh;
        var grown=Sizes(Left,()=>row.Size==214_000_000);
        var rightGrown=Sizes(Right,()=>Right.Items.Single().Size==214_000_000);
        try
        {
            await Task.Run(()=>{using var stream=File.OpenWrite(file);stream.SetLength(214_000_000);});
            await Task.WhenAll(grown,rightGrown);
            check(!blinked&&!totalDropped,"A real nested rewrite keeps the last displayed folder size and summary total until the valid replacement arrives");
        }
        finally{row.PropertyChanged-=observeRow;Left.StatsChanged-=ObserveRefresh;}
        check(Left.FolderTotal==214_000_037&&Right.FolderTotal==214_000_000,"A rewrite with unchanged ancestor timestamps updates both open views and totals");
        Left.EditPath();
        var address=(TextBox)Left.FindName("FilterBox");
        string draft=Path.Combine(parent,"not yet submitted é 子");
        address.Text=draft;address.Select(9,4);
        var focused=System.Windows.Input.FocusManager.GetFocusedElement(this);
        bool noisy=false,editLost=false;
        void ObserveEditing()
        {
            noisy|=Left.Footer.Text.Contains("measuring")||StatFolder.Text.EndsWith('+')||StatFolderSub.Text.Contains("measuring");
            editLost|=address.Text!=draft||address.Visibility!=System.Windows.Visibility.Visible||address.SelectionStart!=9||address.SelectionLength!=4||System.Windows.Input.FocusManager.GetFocusedElement(this)!=focused;
        }
        Left.ListForVerification.SelectedItems.Clear();
        Left.StatsChanged+=ObserveEditing;
        try
        {
            for(int rewrite=0;rewrite<3;rewrite++)
            {
                var pending=Sizes(Left,()=>row.Size==-1);
                await Task.Run(()=>{using var stream=File.OpenWrite(file);stream.WriteByte((byte)rewrite);});
                await pending;await Sizes(Left,()=>row.Size==214_000_000);
            }
            var replaced=Sizes(Left,()=>Left.Items.Any(e=>e.Name=="row replacement.txt"));
            await Task.Run(()=>File.WriteAllText(Path.Combine(parent,"row replacement.txt"),""));await replaced;
            check(!noisy,"Repeated same-length nested writes silently refresh known totals without measuring labels or plus suffixes");
            check(!editLost,"Actual watcher refresh preserves draft address text, selection, visibility and logical focus");
        }
        finally{Left.StatsChanged-=ObserveEditing;}
        address.Text=sibling;
        var submitted=Left.SubmitAddressAsync();
        Left.Refresh();
        await submitted;
        check(Left.Dir==sibling,"Enter submission survives a concurrent same-folder metadata refresh");
        await S1Verification.Navigate(Left,parent);
        await Sizes(Left,()=>Left.Items.All(e=>e.Size>=0));
        row=Left.Items.Single(e=>e.Name=="DeckCraft");
        Left.EditPath();address.Text=draft;
        typeof(PaneView).GetMethod("PathBox_PreviewKeyDown",flags).Invoke(Left,new object[]{address,new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,System.Windows.PresentationSource.FromVisual(address),Environment.TickCount,System.Windows.Input.Key.Escape){RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent}});
        check(address.Visibility==System.Windows.Visibility.Collapsed&&Left.Dir==parent,"Escape cancels the draft without navigating");
        string renamed=Path.Combine(release,"renamed.bin");
        await Task.Run(()=>File.Move(file,renamed));
        var shrunk=Sizes(Left,()=>row.Size==19);
        await Task.Run(()=>{using var stream=File.OpenWrite(renamed);stream.SetLength(19);});
        await shrunk;
        check(Left.Items.Single(e=>e.Name=="unchanged").Size==37,"Unchanged sibling sizes survive targeted invalidation");
        var removed=Sizes(Left,()=>row.Size==0);
        await Task.Run(()=>File.Move(renamed,Path.Combine(root,"removed.bin")));
        await removed;
        await S1Verification.Navigate(Left,package);
        await S1Verification.Navigate(Left,parent);
        await Sizes(Left,()=>Left.Items.Single(e=>e.Name=="DeckCraft").Size==0);
        check(Left.FolderTotal==37,"Returning to an ancestor uses corrected totals after nested removal");
        string unchangedStamp=Path.Combine(package,"releases");
        using(var obsolete=new SizeCache.Measurement(package))
        {
            SizeCache.Invalidate(unchangedStamp);
            check(!obsolete.Complete(Directory.GetLastWriteTimeUtc(package),999_999),"A scan invalidated while enumerating cannot publish its obsolete total");
        }
        await Sizes(Left,()=>Left.Items.Single(e=>e.Name=="DeckCraft").Size==0);
        // Overflow reports an unknown change: exercise the real Error event path, without
        // flooding the OS buffer or touching another application's watcher.
        watcher=(FileSystemWatcher)typeof(PaneView).GetField("watcher",flags).GetValue(Left);
        var overflow=typeof(FileSystemWatcher).GetMethod("OnError",flags);
        check(overflow!=null,"The native observer exposes its overflow recovery event");
        SizeCache.Set(package,Directory.GetLastWriteTimeUtc(package),17);
        // The displayed zero intentionally survives refresh. It cannot signal
        // completion of the replacement total; observe the row's size being
        // dropped as unknown and replaced. CORE-28 (revised criterion): the
        // replacement may come from the index service, which leaves no Pathweft
        // record, so the stale 17 must be gone rather than republished as 0.
        var overflowRow=Left.Items.Single(e=>e.Name=="DeckCraft");bool dropped=false;
        System.ComponentModel.PropertyChangedEventHandler observeDrop=(_,_)=>dropped|=overflowRow.Size==-1;
        overflowRow.PropertyChanged+=observeDrop;
        try
        {
            overflow.Invoke(watcher,new object[]{new ErrorEventArgs(new InternalBufferOverflowException("Owned diagnostic notification loss"))});
            bool rebuilt=await CompletesWithin(Sizes(Left,()=>dropped&&overflowRow.Size==0),TimeSpan.FromSeconds(30));
            check(rebuilt&&SizeCache.Get(package,Directory.GetLastWriteTimeUtc(package)) is 0 or -1,"Notification overflow discards unknown stale descendants and rebuilds actual totals");
        }
        finally{overflowRow.PropertyChanged-=observeDrop;}
        Left.ListForVerification.SelectedItem=Left.Items.Single(e=>e.Name=="DeckCraft");
        bool selectionLost=false;
        void ObserveSelection(){selectionLost|=Left.Selected.Count==0;}
        Left.StatsChanged+=ObserveSelection;
        try
        {
            var added=Sizes(Left,()=>Left.Items.Any(e=>e.Name=="unrelated.txt"));
            await Task.Run(()=>File.WriteAllText(Path.Combine(parent,"unrelated.txt"),"other"));await added;
            check(!selectionLost&&Left.Selected.Single().Name=="DeckCraft","Replacing rows after an external create publishes the restored selection atomically to preview/stat consumers");
        }
        finally{Left.StatsChanged-=ObserveSelection;}
        await VerifyBusySizes28(root,check);
        // CORE-46 (#40): in the S138 guest the cache on a mapped profile folder failed right after CREATE TABLE
        // ("no such table: metadata") and the watcher thread that first reached it ended Pathweft.
        string log=Path.Combine(Settings.Dir,"startup.log");
        string kept=Directory.CreateDirectory(Path.Combine(root,"cache-degrade")).FullName;DateTime keptStamp=Directory.GetLastWriteTimeUtc(kept);
        try
        {
            SizeCache.ResetForVerification();
            SizeCache.OpenFailure=wal=>wal?new Microsoft.Data.Sqlite.SqliteException("no such table: metadata",1):null;
            SizeCache.Set(kept,keptStamp,41);
            SizeCache.ResetForVerification();
            SizeCache.OpenFailure=wal=>wal?new Microsoft.Data.Sqlite.SqliteException("no such table: metadata",1):null;
            check(SizeCache.Unavailable==null&&SizeCache.Get(kept,keptStamp)==41,"A cache whose WAL fails opens with a rollback journal and keeps its records across a reopen");
            SizeCache.ResetForVerification();
            SizeCache.OpenFailure=_=>new Microsoft.Data.Sqlite.SqliteException("no such table: metadata",1);
            Exception escaped=null;
            try{await Task.Run(()=>SizeCache.Invalidate(Path.Combine(package,"releases"),true));}catch(Exception ex){escaped=ex;}
            check(escaped==null&&SizeCache.Unavailable?.Contains("no such table: metadata")==true,"A cache that cannot be opened at all does not throw on a thread-pool invalidation and records why");
            SizeCache.Set(kept,keptStamp,43);
            check(SizeCache.Get(kept,keptStamp)==43,"Without the database, measured sizes are still kept in memory");
            var grew=Sizes(Left,()=>Left.Items.Single(e=>e.Name=="DeckCraft").Size==11);
            await Task.Run(()=>File.WriteAllBytes(Path.Combine(package,"after-degrade.bin"),new byte[11]));
            check(await CompletesWithin(grew,TimeSpan.FromSeconds(30)),"Folder sizes keep updating from the watcher while the cache is in memory only");
            bool noted=false;
            for(int i=0;i<50&&!noted;i++){await Task.Delay(100);try{noted=File.Exists(log)&&File.ReadAllText(log).Contains(StartupClock.NoteMark+"folder size cache kept in memory only");}catch(IOException){}}
            check(noted&&!StartupClock.Last.Contains(StartupClock.NoteMark),"startup.log records why the cache is in memory only, and Last start still shows a start");
        }
        finally
        {
            SizeCache.OpenFailure=null;SizeCache.ResetForVerification();SizeCache.StartLoading();
        }
        check(SizeCache.Get(kept,keptStamp)==41&&SizeCache.Unavailable==null,"The cache opens normally again once the failure is gone");
        SizeCache.Set(kept,keptStamp,42);
        SizeCache.Save();
        SizeCache.ResetForVerification();
        check(SizeCache.Get(kept,keptStamp)==42,"A record set just before a normal Save/close is kept after reopen");
        await VerifyLinkFolderSizes(root,check);
        check(HiddenTrialPresentation.ForegroundViolations==0,"Live folder-size qualification caused no foreground activation");
    }

    static async Task<bool> CompletesWithin(Task task,TimeSpan limit)=>await Task.WhenAny(task,Task.Delay(limit))==task;

    // A directory junction's row shows the size of the folder it points to (owner 2026-12-14: it showed 0 bytes and
    // "0 | 0"), marked as a link, and adds nothing to the folder holding it.
    async Task VerifyLinkFolderSizes(string root,Action<bool,string> check)
    {
        string target=Directory.CreateDirectory(Path.Combine(root,"link-target","inner")).Parent.FullName;
        File.WriteAllBytes(Path.Combine(target,"a.bin"),new byte[300]);
        File.WriteAllBytes(Path.Combine(target,"inner","b.bin"),new byte[200]);
        string holder=Directory.CreateDirectory(Path.Combine(root,"link-holder")).FullName;
        File.WriteAllBytes(Path.Combine(holder,"own.bin"),new byte[10]);
        string link=Path.Combine(holder,"linked");
        using(var mklink=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe"){ArgumentList={"/d","/c","mklink","/J",link,target},CreateNoWindow=true,UseShellExecute=false}))
            mklink.WaitForExit();
        check(Directory.Exists(link),"The link-folder fixture junction was created");
        await S1Verification.Navigate(Left,holder);
        await Sizes(Left,()=>Left.Items.Where(e=>e.IsDir&&!e.IsUp).All(e=>e.Size>=0));
        var row=Left.Items.Single(e=>e.Name=="linked");
        check(row.IsLinkFolder&&string.Equals(Path.TrimEndingDirectorySeparator(row.SourcePath),Path.TrimEndingDirectorySeparator(target),StringComparison.OrdinalIgnoreCase),"A junction row resolves the folder it points to");
        check(row.Size==500&&row.SizeText.StartsWith("→ "),"A junction row shows the size of the folder it points to, marked as a link (got "+row.Size+", "+row.SizeText+")");
        check(Left.FolderTotal==10,"The folder holding a junction does not count the folder it points to (total "+Left.FolderTotal+")");
        check(row.Tip.Contains("Link to "+row.SourcePath),"The junction row's tooltip names the folder it points to");
        Left.ListForVerification.SelectedItem=row;
        for(int i=0;i<30&&SelValue.Text!=Fmt(500);i++)await Task.Delay(100);
        check(SelValue.Text==Fmt(500),"Selecting the junction alone shows the size of the folder it points to (got "+SelValue.Text+")");
        Left.ListForVerification.SelectedItem=null;
    }

    // CORE-28: a folder whose contents change all the time (C:\Users, ProgramData) must still get a
    // total, without walking it again for every change.
    async Task VerifyBusySizes28(string root,Action<bool,string> check)
    {
        check(SizeCache.Within(@"C:\Users\x",@"C:\")&&SizeCache.Within(@"C:\",@"C:\")&&!SizeCache.Within(@"D:\Users",@"C:\")&&!SizeCache.Within(@"C:\Users2",@"C:\Users"),"A drive root contains every path on its drive, and only those");
        string view=Directory.CreateDirectory(Path.Combine(root,"busy-view")).FullName;
        string deep=Directory.CreateDirectory(Path.Combine(view,"busy","cache","deep")).FullName;
        File.WriteAllBytes(Path.Combine(view,"busy","base.bin"),new byte[50_000]);
        string log=Path.Combine(deep,"log.txt");
        using var writing=new CancellationTokenSource();
        var writer=Task.Run(async()=>{while(!writing.IsCancellationRequested){File.AppendAllText(log,"entry\n");await Task.Delay(15);}});
        try
        {
            await Task.Delay(500);
            var walk=Task.Run(()=>PaneView.Measure(new DirectoryInfo(Path.Combine(view,"busy")),CancellationToken.None));
            bool ended=await CompletesWithin(walk,TimeSpan.FromSeconds(20));
            check(ended&&walk.Result>=50_000,"A walk of a folder changed during the walk ends instead of starting over ("+(ended?walk.Result.ToString():"still walking after 20 s")+")");
            await S1Verification.Navigate(Left,view);
            var row=Left.Items.Single(e=>e.Name=="busy");
            string indexed=FileExplorer.Search.IndexedSearch.SizeSource;
            bool listed=await CompletesWithin(Sizes(Left,()=>row.Size>=50_000&&row.SizeSource==indexed),TimeSpan.FromSeconds(20));
            long first=row.Size;
            // A later total, after changes the watcher reported: the changed row is not walked again.
            bool updated=listed&&await CompletesWithin(Sizes(Left,()=>row.Size>first&&row.SizeSource==indexed),TimeSpan.FromSeconds(20));
            File.WriteAllText(Path.Combine(root,"busy-row.json"),System.Text.Json.JsonSerializer.Serialize(new{first,row.Size,row.SizeSource}));
            check(updated,"A row whose contents change continuously takes the index's newer totals while the changes go on ("+first+" then "+row.Size+", "+row.SizeSource+")");
        }
        finally{writing.Cancel();try{await writer;}catch(IOException){}}
        await Left.StopSizingAsync();
    }

    // CORE-48: sorted by Size, the folders come in the order of the sizes that arrive after the listing.
    async Task VerifySizeOrder48(string root, Action<bool,string> check)
    {
        string parent=Directory.CreateDirectory(Path.Combine(root,"size-order")).FullName;
        void Fill(string name,int bytes){string folder=Directory.CreateDirectory(Path.Combine(parent,name)).FullName;File.WriteAllBytes(Path.Combine(folder,"data.bin"),new byte[bytes]);}
        Fill("a-small",100);Fill("b-large",90_000);Fill("c-middle",5_000);Fill("d-largest",200_000);
        File.WriteAllBytes(Path.Combine(parent,"small.txt"),new byte[10]);File.WriteAllBytes(Path.Combine(parent,"big.txt"),new byte[1_000]);
        SetActive(Left);Settings.FolderSorts[parent]=("Size",true);
        await S1Verification.Navigate(Left,parent);
        async Task<bool> Order(params string[] names)
        {
            var clock=System.Diagnostics.Stopwatch.StartNew();
            while(!Left.OrderForVerification.SequenceEqual(names)){if(clock.ElapsedMilliseconds>10_000)return false;await Task.Delay(100);}
            return true;
        }
        await Sizes(Left,()=>Left.Items.All(e=>e.Size>=0));
        bool sorted=await Order("d-largest","b-large","c-middle","a-small","big.txt","small.txt");
        check(sorted&&Left.SortKey=="Size"&&Left.SortDescending,"CORE-48 sorted by Size, folders are in size order once their sizes are read: "+string.Join(", ",Left.OrderForVerification));
        var chosen=Left.Items.Single(e=>e.Name=="a-small");
        Left.ListForVerification.SelectedItem=chosen;
        await Task.Run(()=>File.WriteAllBytes(Path.Combine(parent,"a-small","more.bin"),new byte[400_000]));
        bool grown=await Order("a-small","d-largest","b-large","c-middle","big.txt","small.txt");
        check(grown&&ReferenceEquals(Left.Selected.Single(),chosen),"CORE-48 a folder that grows moves to its place and stays selected: "+string.Join(", ",Left.OrderForVerification));
        Left.SetSort("Name",false);
        check(Left.OrderForVerification.SequenceEqual(new[]{"a-small","b-large","c-middle","d-largest","big.txt","small.txt"}),"CORE-48 sorting by Name is not touched by sizes");
        Settings.FolderSorts.Remove(parent);
        await Left.StopSizingAsync();
        // More rows than the sort keeps stable by itself, most of them of equal size (audit issue 255).
        parent=Directory.CreateDirectory(Path.Combine(root,"size-ties")).FullName;
        for(int i=0;i<30;i++)Fill($"folder {i:00}",i==17?50_000:300);
        for(int i=0;i<40;i++)File.WriteAllBytes(Path.Combine(parent,$"file {i:00}.txt"),new byte[i%4*100]);
        string[] files=Enumerable.Range(0,40).OrderByDescending(i=>i%4).ThenBy(i=>i).Select(i=>$"file {i:00}.txt").ToArray();
        string[] Expected(params int[] first)=>first.Concat(Enumerable.Range(0,30).Except(first)).Select(i=>$"folder {i:00}").Concat(files).ToArray();
        Settings.FolderSorts[parent]=("Size",true);
        await S1Verification.Navigate(Left,parent);
        await Sizes(Left,()=>Left.Items.All(e=>e.Size>=0));
        bool ties=await Order(Expected(17));
        var list=Left.ListForVerification;
        var row=Left.Items.Single(e=>e.Name=="folder 05");
        list.SelectedItem=row;list.UpdateLayout();
        (list.ItemContainerGenerator.ContainerFromItem(row) as System.Windows.UIElement)?.Focus();
        bool keyboard=list.IsKeyboardFocusWithin;double at=Left.ScrollOffsetForVerification;
        await Task.Run(()=>File.WriteAllBytes(Path.Combine(parent,"folder 23","more.bin"),new byte[90_000]));
        bool still=await Order(Expected(23,17));
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        bool same=!keyboard||ReferenceEquals((System.Windows.Input.Keyboard.FocusedElement as System.Windows.FrameworkElement)?.DataContext,row);
        check(ties&&still,"CORE-48 rows of equal size stay in name order through a re-order: "+string.Join(", ",Left.OrderForVerification.Take(6)));
        check(ReferenceEquals(Left.Selected.Single(),row)&&same&&Left.ScrollOffsetForVerification==at,$"CORE-48 the selection, the keyboard ({(keyboard?"on the row":"not in this window")}) and the scroll position stay through a re-order");
        Settings.FolderSorts.Remove(parent);
        await Left.StopSizingAsync();
    }

    static async Task Sizes(PaneView pane, Func<bool> predicate)
    {
        if(predicate())return;
        var completed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(){if(predicate())completed.TrySetResult();}
        pane.StatsChanged+=Changed;
        try{Changed();await completed.Task;await pane.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);}
        finally{pane.StatsChanged-=Changed;}
    }
}
#endif
