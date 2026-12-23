using System.IO;
using System.Windows.Threading;

namespace FileExplorer;

/// The watch on the shown folder. Its handles are opened and closed on a worker (CORE-50): on a slow drive that waits.
public partial class PaneView
{
    FileSystemWatcher watcher, folderWatcher; // folderWatcher: the shown folder's own entry in its parent (CORE-44)
    string watched; // the folder watched, or about to be; null when nothing is
    int watchTicket; // the newest request: a slow drive answers an older one after the pane has moved on

    void StopFolderWatch()
    {
        folderRefresh?.Abort();folderRefresh=null;settleTimer?.Stop();
        watched=null;Interlocked.Increment(ref watchTicket);
        var (previous,entry)=(watcher,folderWatcher);
        watcher=folderWatcher=null;
        if(previous!=null||entry!=null)BrowsedPath.Ask(()=>{previous?.Dispose();entry?.Dispose();return true;},false);
    }

    void Watch()
    {
        StopFolderWatch();
        string folder=watched=Dir;int ticket=watchTicket;
        var work=BrowsedPath.Soon(()=>Open(folder,ticket));
        if(work.IsCompleted)Adopt(work.Result);else Later();

        async void Later(){if(Adopt(await work))Refresh();} // changes made while the drive was still answering
        bool Adopt((FileSystemWatcher Owner,FileSystemWatcher Entry) pair)
        {
            if(ticket!=watchTicket){if(pair.Owner!=null)Task.Run(()=>{pair.Owner.Dispose();pair.Entry?.Dispose();});return false;}
            if(pair.Owner==null){watched=null;return false;} // some drives can't be watched; manual refresh still works
            watcher=pair.Owner;folderWatcher=pair.Entry;return true;
        }
    }

    (FileSystemWatcher Owner,FileSystemWatcher Entry) Open(string folder,int ticket)
    {
        FileSystemWatcher owner=null;
        try
        {
            owner = new FileSystemWatcher(folder) { IncludeSubdirectories=true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes };
            bool Mine()=>ticket==Volatile.Read(ref watchTicket); // from the first event on, before the pane has it
            void Changed(object sender, FileSystemEventArgs args)
            {
                if(!Mine())return;
                // A view containing Pathweft's cache must not start another
                // sizing pass because that pass committed its own measurements.
                if(SizeCache.OwnPersistence(args.FullPath))return;
                // CORE-46 (#40): these run on a thread-pool thread, where an exception ends Pathweft.
                try
                {
                    SizeCache.Invalidate(args.FullPath,args.ChangeType==WatcherChangeTypes.Deleted||args is RenamedEventArgs);
                    if(args is RenamedEventArgs renamed)SizeCache.Invalidate(renamed.OldFullPath,true);
                }
                catch(Exception ex){StartupClock.Note("folder watcher: "+ex.GetType().Name+": "+ex.Message);}
            }
            owner.Created += Changed; owner.Deleted += Changed; owner.Changed += Changed;owner.Renamed+=Changed;
            // Overflow loses the identity of changed descendants. Invalidate this observed
            // subtree, then re-read it; keeping previous totals would assert false precision.
            // A watch on a folder that is deleted ends with an error; re-read so a missing folder shows its parent.
            owner.Error+=(_,_)=>
            {
                if(!Mine())return;
                try{SizeCache.Invalidate(owner.Path,true);}catch(Exception ex){StartupClock.Note("folder watcher: "+ex.GetType().Name+": "+ex.Message);}
                if(!Directory.Exists(folder))Dispatcher.BeginInvoke(()=>FolderGone(owner,null));
            };
            owner.EnableRaisingEvents = true;
            return (owner,WatchFolderEntry(owner));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ObjectDisposedException) { owner?.Dispose(); return default; }
    }

    // CORE-44 (owner on 1.1.152: "the items were moved/deleted and the app didn't realize it"): a watch inside a
    // folder follows the folder when it is moved (to the Recycle Bin, too) and reports nothing, so the shown
    // folder's own name is watched in its parent. Moved away or deleted, the pane shows the nearest folder that
    // still exists (Navigate repairs a missing path); renamed in place, the pane follows the new name.
    FileSystemWatcher WatchFolderEntry(FileSystemWatcher owner)
    {
        string shown=owner.Path.TrimEnd('\\'),parent=Path.GetDirectoryName(shown);
        if(string.IsNullOrEmpty(parent))return null; // a drive root has no entry to lose
        FileSystemWatcher entry=null;
        try
        {
            entry=new FileSystemWatcher(parent){IncludeSubdirectories=false,NotifyFilter=NotifyFilters.DirectoryName};
            bool Shown(string path)=>string.Equals(path?.TrimEnd('\\'),shown,StringComparison.OrdinalIgnoreCase);
            entry.Deleted+=(_,args)=>{if(Shown(args.FullPath))Dispatcher.BeginInvoke(()=>FolderGone(owner,null));};
            entry.Renamed+=(_,args)=>{if(Shown(args.OldFullPath)){string to=Directory.Exists(args.FullPath)?args.FullPath:null;Dispatcher.BeginInvoke(()=>FolderGone(owner,to));}};
            entry.EnableRaisingEvents=true;
            return entry;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { entry?.Dispose(); return null; }
    }

    void FolderGone(FileSystemWatcher owner,string renamedTo)
    {
        if(watcher!=owner||searchQuery!=null||SpaceAnalyzing)return;
        if(renamedTo!=null)Navigate(renamedTo,null,record:false);
        else Refresh();
    }
}
