using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FileExplorer;

// #48 (WU-01..WU-06): Windows Update through the Windows Update Agent (WUA), rebuilt from the owner's maintained WuMgr
// fork (DavidXanatos, Darkaxt fork; GPLv3): its explicit search criteria, re-finding updates by UpdateID before acting,
// wusa uninstall only for uninstallable updates, and its HRESULT table. Searching and the history are read as the
// signed-in user; every change runs in the administrator session's maintenance worker ("windows-update").
internal enum WuSource{WindowsUpdate,MicrosoftUpdate}

internal sealed record WuUpdate(string Id,string Title,string Kb,string Group,string Classification,string Product,long MaxSize,DateTime? Date,
    bool Downloaded,bool Mandatory,bool Reboot,bool Beta,bool Installed,bool Hidden,bool Uninstallable,bool EulaRequired,string Description="",string SupportUrl="");

internal sealed record WuHistoryEntry(DateTime Date,string Title,string Kb,string Operation,string Result,int HResult);

internal sealed record WuSearchResult(WuUpdate[] Available,WuUpdate[] Installed,WuUpdate[] Hidden);

// One progress report of the elevated worker: the update at Index of Count, its phase and percentage, and the overall percentage.
internal sealed record WuProgress(int Index,int Count,string Id,string Phase,int Percent,int Overall);

// Result: Installed, InstalledRestart, Downloaded, Hidden, Shown, Removed, RemovedRestart, Failed, NotStarted, Registered, Unregistered.
internal sealed record WuItemResult(string Id,string Title,string Result,int HResult,string Message);

internal sealed record WuOperationResult(WuItemResult[] Items,bool RestartNeeded,bool Cancelled);

// Op: install, download, hide, unhide, uninstall, register, unregister. Ids are WUA UpdateIDs (GUIDs).
internal sealed record WuOperation(string Op,string[] Ids);

internal interface IWindowsUpdateAgent
{
    Task<WuSearchResult> Search(WuSource source,bool includeSuperseded,CancellationToken cancel);
    Task<WuHistoryEntry[]> History(CancellationToken cancel);
    Task<bool> MicrosoftUpdateRegistered(CancellationToken cancel);
    // Changes run in the administrator session; progress arrives on a worker thread.
    Task<WuOperationResult> Run(WuOperation operation,Action<WuProgress> progress,CancellationToken cancel);
}

internal sealed class WindowsUpdateException(int hresult,string message,Exception inner=null):IOException(message,inner)
{
    internal int Code{get;}=hresult;
}

internal static class WindowsUpdate
{
    internal const string MicrosoftUpdateService="7971f918-a847-4430-9279-4a52d1efe18d";
    // The fork's criteria: not installed and not hidden, installed, hidden, and the same three for optional
    // installations. Never DeploymentAction=*, which returns every revision.
    internal const string Criteria=
        "(IsInstalled = 0 and IsHidden = 0) or (IsInstalled = 1 and IsHidden = 0) or (IsHidden = 1) or "+
        "(IsInstalled = 0 and IsHidden = 0 and DeploymentAction='OptionalInstallation') or "+
        "(IsInstalled = 1 and IsHidden = 0 and DeploymentAction='OptionalInstallation') or "+
        "(IsHidden = 1 and DeploymentAction='OptionalInstallation')";
    internal static readonly string[] Groups=["Security","Cumulative","Drivers","Definitions","Optional and preview","Other"];
    // DEBUG scenarios replace the agent with a fake one; nothing else changes it.
    internal static IWindowsUpdateAgent Current{get;set;}=new WindowsUpdateAgent();

    internal static string Group(string title,string classification,bool optional,int type)
    {
        if(classification=="Definition Updates")return "Definitions";
        if(classification=="Drivers"||type==2)return "Drivers";
        if(title.Contains("Preview",StringComparison.OrdinalIgnoreCase)||optional)return "Optional and preview";
        if(title.Contains("Cumulative Update",StringComparison.OrdinalIgnoreCase))return "Cumulative";
        if(classification is "Security Updates" or "Critical Updates")return "Security";
        return "Other";
    }
    internal static string Kb(string title)=>Regex.Match(title??"",@"\b(KB\d{5,8})\b",RegexOptions.IgnoreCase) is {Success:true} m?m.Groups[1].Value.ToUpperInvariant():"";
    internal static bool IsId(string id)=>Guid.TryParse(id,out _);
}

// The real agent (WUA's late-bound COM, like FirewallRules). Its async jobs report through COM callbacks, so Stop can abort them.
internal sealed class WindowsUpdateAgent:IWindowsUpdateAgent
{
    static dynamic Create(string progId)=>Activator.CreateInstance(Type.GetTypeFromProgID(progId,true));
    static dynamic Session(){dynamic session=Create("Microsoft.Update.Session");session.ClientApplicationID="Pathweft";return session;}

    public Task<WuSearchResult> Search(WuSource source,bool includeSuperseded,CancellationToken cancel)=>Task.Run(()=>Wrap(()=>
    {
        dynamic searcher=Session().CreateUpdateSearcher();
        searcher.Online=true;searcher.IncludePotentiallySupersededUpdates=includeSuperseded;
        if(source==WuSource.MicrosoftUpdate){searcher.ServerSelection=3;searcher.ServiceID=WindowsUpdate.MicrosoftUpdateService;}
        else searcher.ServerSelection=0;
        var callback=new WuCallback();
        dynamic job=searcher.BeginSearch(WindowsUpdate.Criteria,callback,null);
        Await(job,callback,cancel);
        if(cancel.IsCancellationRequested){try{searcher.EndSearch(job);}catch(COMException){}try{job.CleanUp();}catch(COMException){}throw new OperationCanceledException(cancel);}
        dynamic result=searcher.EndSearch(job);
        try{job.CleanUp();}catch(COMException){}
        // orcSucceeded 2, orcSucceededWithErrors 3; anything else is the search's own failure.
        int code=(int)result.ResultCode;
        if(code is not (2 or 3))throw new WindowsUpdateException(unchecked((int)0x80240022),"Windows Update search did not complete (result "+code+").");
        var available=new List<WuUpdate>();var installed=new List<WuUpdate>();var hidden=new List<WuUpdate>();var seen=new HashSet<string>();
        foreach(dynamic update in result.Updates)
        {
            WuUpdate item=Read(update);if(!seen.Add(item.Id))continue;
            (item.Hidden?hidden:item.Installed?installed:available).Add(item);
        }
        return new WuSearchResult([..available],[..installed],[..hidden]);
    }),cancel);

    public Task<WuHistoryEntry[]> History(CancellationToken cancel)=>Task.Run(()=>Wrap(()=>
    {
        dynamic searcher=Session().CreateUpdateSearcher();
        int count=(int)searcher.GetTotalHistoryCount();var rows=new List<WuHistoryEntry>();
        if(count==0)return Array.Empty<WuHistoryEntry>();
        foreach(dynamic entry in searcher.QueryHistory(0,count))
        {
            cancel.ThrowIfCancellationRequested();
            string title=(string)entry.Title;if(string.IsNullOrWhiteSpace(title))continue;
            int operation=(int)entry.Operation,result=(int)entry.ResultCode;
            rows.Add(new(((DateTime)entry.Date).ToLocalTime(),title,WindowsUpdate.Kb(title),operation==2?"Uninstall":"Install",ResultName(result),(int)entry.HResult));
        }
        return rows.OrderByDescending(r=>r.Date).ToArray();
    }),cancel);

    public Task<bool> MicrosoftUpdateRegistered(CancellationToken cancel)=>Task.Run(()=>Wrap(()=>
    {
        dynamic manager=Create("Microsoft.Update.ServiceManager");
        foreach(dynamic service in manager.Services)if(string.Equals((string)service.ServiceID,WindowsUpdate.MicrosoftUpdateService,StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }),cancel);

    // The administrator session's maintenance worker runs Execute; this side only streams its progress and result.
    public async Task<WuOperationResult> Run(WuOperation operation,Action<WuProgress> progress,CancellationToken cancel)
    {
        WuOperationResult result=null;
        await using var client=new MaintenanceClient();
        // Once the worker runs, Stop asks it to abort the WUA job and still waits for its result, so what finished stays
        // reported; before then (the administrator session starting) Stop simply ends the wait.
        using var hard=new CancellationTokenSource();
        using var stop=cancel.Register(()=>{if(client.Connected)_=client.Signal();else hard.Cancel();});
        await client.Stream(new("windows-update",JsonSerializer.Serialize(operation),null,null),reply=>
        {
            if(reply.More)progress?.Invoke(JsonSerializer.Deserialize<WuProgress>(reply.Message));
            else result=JsonSerializer.Deserialize<WuOperationResult>(reply.Message);
        },hard.Token).ConfigureAwait(false);
        return result??throw new InvalidDataException("The administrator session returned no Windows Update result");
    }

    internal static string ResultName(int code)=>code switch{2=>"Succeeded",3=>"Succeeded with errors",4=>"Failed",5=>"Aborted",1=>"In progress",_=>"Not started"};

    static WuUpdate Read(dynamic update)
    {
        string title=(string)update.Title??"",classification="",product="";
        foreach(dynamic category in update.Categories)
        {
            string type=(string)category.Type;
            if(type=="UpdateClassification")classification=(string)category.Name;else if(type=="Product"&&product.Length==0)product=(string)category.Name;
        }
        string kb=(int)update.KBArticleIDs.Count>0?"KB"+(string)update.KBArticleIDs[0]:WindowsUpdate.Kb(title);
        DateTime? date=null;try{date=(DateTime)update.LastDeploymentChangeTime;}catch(Exception error)when(error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException){}
        bool optional=false;int type2=1;
        try{optional=(bool)update.BrowseOnly;type2=(int)update.Type;}catch(Exception error)when(error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){}
        int reboot=0;try{reboot=(int)update.InstallationBehavior.RebootBehavior;}catch(Exception error)when(error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){}
        return new WuUpdate((string)update.Identity.UpdateID,title,kb,WindowsUpdate.Group(title,classification,optional,type2),classification,product,
            Convert.ToInt64(update.MaxDownloadSize),date,(bool)update.IsDownloaded,(bool)update.IsMandatory,reboot==1,(bool)update.IsBeta,(bool)update.IsInstalled,(bool)update.IsHidden,
            (bool)update.IsUninstallable,!(bool)update.EulaAccepted,(string)update.Description??"",(string)update.SupportUrl??"");
    }

    static T Wrap<T>(Func<T> read)
    {
        try{return read();}
        catch(COMException error){throw new WindowsUpdateException(error.HResult,WindowsUpdateErrors.Describe(error.HResult),error);}
    }

    // Waits for a WUA job's completion callback; Stop asks WUA to abort the job and still waits for WUA to end it.
    static void Await(dynamic job,WuCallback callback,CancellationToken cancel)
    {
        object target=job;
        using(cancel.Register(()=>{try{((dynamic)target).RequestAbort();}catch(Exception error)when(error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){}}))callback.Completed.Wait(CancellationToken.None);
    }

    // ---- Elevated worker side (MaintenanceWorker "windows-update") ----

    internal static WuOperationResult Execute(WuOperation operation,Action<WuProgress> report,CancellationToken cancel)
    {
        try{return ExecuteCore(operation,report,cancel);}
        catch(COMException error){throw new WindowsUpdateException(error.HResult,WindowsUpdateErrors.Describe(error.HResult),error);}
        catch(Microsoft.CSharp.RuntimeBinder.RuntimeBinderException error){throw new IOException("Windows Update Agent: "+error.Message,error);}
    }
    static WuOperationResult ExecuteCore(WuOperation operation,Action<WuProgress> report,CancellationToken cancel)
    {
        if(operation?.Ids==null||operation.Op is not ("install" or "download" or "hide" or "unhide" or "uninstall" or "register" or "unregister"))throw new ArgumentException("Unknown Windows Update action");
        if(operation.Op is "register" or "unregister")
        {
            try
            {
                dynamic manager=Create("Microsoft.Update.ServiceManager");manager.ClientApplicationID="Pathweft";
                // 7: allow pending registration, allow online registration, register with Automatic Updates.
                if(operation.Op=="register")manager.AddService2(WindowsUpdate.MicrosoftUpdateService,7,"");else manager.RemoveService(WindowsUpdate.MicrosoftUpdateService);
                return new([new(WindowsUpdate.MicrosoftUpdateService,"Microsoft Update",operation.Op=="register"?"Registered":"Unregistered",0,"")],false,false);
            }
            catch(COMException error){return new([new(WindowsUpdate.MicrosoftUpdateService,"Microsoft Update","Failed",error.HResult,WindowsUpdateErrors.Describe(error.HResult))],false,false);}
        }
        if(operation.Ids.Length==0||operation.Ids.Length>200||!operation.Ids.All(WindowsUpdate.IsId))throw new ArgumentException("Windows Update identities are required");
        dynamic session=Session();dynamic searcher=session.CreateUpdateSearcher();searcher.Online=false;
        var results=new List<WuItemResult>();var found=new List<(string Id,dynamic Update,string Title)>();
        // Re-find each update by its identity; a request never carries a title, URL or command.
        for(int i=0;i<operation.Ids.Length;i++)
        {
            string id=operation.Ids[i];
            if(cancel.IsCancellationRequested){results.Add(new(id,"","NotStarted",0,"Stopped before it started."));continue;}
            report(new(i,operation.Ids.Length,id,"Finding",0,0));
            dynamic update=Find(searcher,id);
            if(update==null){results.Add(new(id,"","Failed",unchecked((int)0x80240003),"Windows Update no longer offers this update."));continue;}
            found.Add((id,update,(string)update.Title));
        }
        if(operation.Op is "hide" or "unhide")
        {
            foreach(var (id,update,title) in found)
            {
                if(cancel.IsCancellationRequested){results.Add(new(id,title,"NotStarted",0,"Stopped before it started."));continue;}
                try{update.IsHidden=operation.Op=="hide";results.Add(new(id,title,operation.Op=="hide"?"Hidden":"Shown",0,""));}
                catch(COMException error){results.Add(new(id,title,"Failed",error.HResult,WindowsUpdateErrors.Describe(error.HResult)));}
            }
            return new([..Order(operation.Ids,results)],false,cancel.IsCancellationRequested);
        }
        if(operation.Op=="uninstall")
        {
            bool restart=false;
            for(int i=0;i<found.Count;i++)
            {
                var (id,update,title)=found[i];
                if(cancel.IsCancellationRequested){results.Add(new(id,title,"NotStarted",0,"Stopped before it started."));continue;}
                string kb=(int)update.KBArticleIDs.Count>0?(string)update.KBArticleIDs[0]:"";
                if(!(bool)update.IsUninstallable||!int.TryParse(kb,out int number)){results.Add(new(id,title,"Failed",0,"Windows marks this update as one that cannot be uninstalled."));continue;}
                report(new(i,found.Count,id,"Removing",0,i*100/found.Count));
                var (state,message)=Wusa(number,cancel);restart|=state=="RemovedRestart";
                results.Add(new(id,title,state,0,message));
            }
            return new([..Order(operation.Ids,results)],restart,cancel.IsCancellationRequested);
        }
        if(found.Count==0)return new([..Order(operation.Ids,results)],false,cancel.IsCancellationRequested);
        dynamic collection=Create("Microsoft.Update.UpdateColl");
        foreach(var (_,update,_) in found){if(!(bool)update.EulaAccepted)update.AcceptEula();collection.Add(update);}
        // Download: overall percentage over both phases when installing.
        bool install=operation.Op=="install";
        dynamic downloader=session.CreateUpdateDownloader();downloader.Updates=collection;
        var downloadCallback=new WuCallback((index,percent,overall)=>report(new(index,found.Count,found[Math.Clamp(index,0,found.Count-1)].Id,"Downloading",percent,install?overall/2:overall)));
        dynamic downloadJob;
        try{downloadJob=downloader.BeginDownload(downloadCallback,downloadCallback,null);}
        catch(COMException error){return Failed(error.HResult);}
        Await(downloadJob,downloadCallback,cancel);
        dynamic downloaded;
        try{downloaded=downloader.EndDownload(downloadJob);}catch(COMException error){return Failed(error.HResult);}
        try{downloadJob.CleanUp();}catch(COMException){}
        var installable=new List<int>();
        for(int i=0;i<found.Count;i++)
        {
            dynamic one=downloaded.GetUpdateResult(i);int code=(int)one.ResultCode,hr=(int)one.HResult;
            if(code is 2 or 3){if(install)installable.Add(i);else results.Add(new(found[i].Id,found[i].Title,"Downloaded",hr,code==3?WindowsUpdateErrors.Describe(hr):""));}
            else results.Add(new(found[i].Id,found[i].Title,code==5||cancel.IsCancellationRequested?"NotStarted":"Failed",hr,code==5||cancel.IsCancellationRequested?"Stopped before it finished downloading.":WindowsUpdateErrors.Describe(hr)));
        }
        if(!install||installable.Count==0||cancel.IsCancellationRequested)
        {
            foreach(int i in installable)results.Add(new(found[i].Id,found[i].Title,"NotStarted",0,"Downloaded; stopped before installing."));
            return new([..Order(operation.Ids,results)],false,cancel.IsCancellationRequested);
        }
        dynamic toInstall=Create("Microsoft.Update.UpdateColl");foreach(int i in installable)toInstall.Add(found[i].Update);
        dynamic installer=session.CreateUpdateInstaller();installer.Updates=toInstall;
        var installCallback=new WuCallback((index,percent,overall)=>report(new(installable[Math.Clamp(index,0,installable.Count-1)],found.Count,found[installable[Math.Clamp(index,0,installable.Count-1)]].Id,"Installing",percent,50+overall/2)));
        dynamic installJob;
        try{installJob=installer.BeginInstall(installCallback,installCallback,null);}
        catch(COMException error){foreach(int i in installable)results.Add(new(found[i].Id,found[i].Title,"Failed",error.HResult,WindowsUpdateErrors.Describe(error.HResult)));return new([..Order(operation.Ids,results)],false,false);}
        Await(installJob,installCallback,cancel);
        dynamic installed;
        try{installed=installer.EndInstall(installJob);}
        catch(COMException error){foreach(int i in installable)results.Add(new(found[i].Id,found[i].Title,"Failed",error.HResult,WindowsUpdateErrors.Describe(error.HResult)));return new([..Order(operation.Ids,results)],false,cancel.IsCancellationRequested);}
        try{installJob.CleanUp();}catch(COMException){}
        bool reboot=(bool)installed.RebootRequired;
        for(int k=0;k<installable.Count;k++)
        {
            int i=installable[k];dynamic one=installed.GetUpdateResult(k);int code=(int)one.ResultCode,hr=(int)one.HResult;bool needs=(bool)one.RebootRequired;
            results.Add(code is 2 or 3?new(found[i].Id,found[i].Title,needs?"InstalledRestart":"Installed",hr,code==3?WindowsUpdateErrors.Describe(hr):"")
                :new(found[i].Id,found[i].Title,code==5?"NotStarted":"Failed",hr,code==5?"Stopped before it finished installing.":WindowsUpdateErrors.Describe(hr)));
        }
        return new([..Order(operation.Ids,results)],reboot||results.Any(r=>r.Result=="InstalledRestart"),cancel.IsCancellationRequested);

        WuOperationResult Failed(int hr)=>new([..Order(operation.Ids,results.Concat(found.Select(f=>new WuItemResult(f.Id,f.Title,"Failed",hr,WindowsUpdateErrors.Describe(hr)))).ToList())],false,false);
    }

    static IEnumerable<WuItemResult> Order(string[] ids,List<WuItemResult> results)=>ids.Select(id=>results.FirstOrDefault(r=>r.Id==id)).Where(r=>r!=null);

    static dynamic Find(dynamic searcher,string id)
    {
        try
        {
            // The identity is a validated GUID, so the criteria cannot be anything else.
            dynamic result=searcher.Search("UpdateID = '"+Guid.Parse(id).ToString("D")+"'");
            return (int)result.Updates.Count>0?result.Updates[0]:null;
        }
        catch(COMException){return null;}
    }

    // wusa exits 0 when removed, 3010 or 1641 when a restart completes it; 1 and anything else is a failure. Its output is drained.
    static (string State,string Message) Wusa(int kb,CancellationToken cancel)
    {
        var launch=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"wusa.exe"))
        {UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true};
        foreach(string arg in new[]{"/uninstall","/kb:"+kb,"/quiet","/norestart"})launch.ArgumentList.Add(arg);
        // A removal that started finishes; Stop takes effect before the next one.
        var result=MaintenanceProcess.Run(launch,CancellationToken.None).GetAwaiter().GetResult();
        return result.ExitCode switch
        {
            0=>("Removed",""),
            3010 or 1641=>("RemovedRestart",""),
            unchecked((int)0x80240017)=>("Failed","Windows Update has no installation of this update to remove."),
            0x00240006 or 0x00240007=>("Failed",WindowsUpdateErrors.Describe(result.ExitCode)),
            _=>("Failed",$"wusa exited with {result.ExitCode} (0x{unchecked((uint)result.ExitCode):X8}): {WindowsUpdateErrors.Message(result.ExitCode)}")
        };
    }
}

// WUA calls these through their interfaces (wuapi.h); one object serves search, download and install jobs.
[ComImport,Guid("88aee058-d4b0-4725-a2f1-814a67ae964c"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISearchCompletedCallback{void Invoke([MarshalAs(UnmanagedType.IUnknown)]object job,[MarshalAs(UnmanagedType.IUnknown)]object args);}
[ComImport,Guid("8c3f1cdd-6173-4591-aebd-a56a53ca77c1"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDownloadProgressChangedCallback{void Invoke([MarshalAs(UnmanagedType.IUnknown)]object job,[MarshalAs(UnmanagedType.IUnknown)]object args);}
[ComImport,Guid("77254866-9f5b-4c8e-b9e2-c77a8530d64b"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDownloadCompletedCallback{void Invoke([MarshalAs(UnmanagedType.IUnknown)]object job,[MarshalAs(UnmanagedType.IUnknown)]object args);}
[ComImport,Guid("e01402d5-f8da-43ba-a012-38894bd048f1"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IInstallationProgressChangedCallback{void Invoke([MarshalAs(UnmanagedType.IUnknown)]object job,[MarshalAs(UnmanagedType.IUnknown)]object args);}
[ComImport,Guid("45f4f6f3-d602-4f98-9a8a-3efa152ad2d3"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IInstallationCompletedCallback{void Invoke([MarshalAs(UnmanagedType.IUnknown)]object job,[MarshalAs(UnmanagedType.IUnknown)]object args);}

[ComVisible(true)]
sealed class WuCallback(Action<int,int,int> progress=null):ISearchCompletedCallback,IDownloadProgressChangedCallback,IDownloadCompletedCallback,IInstallationProgressChangedCallback,IInstallationCompletedCallback
{
    internal readonly ManualResetEventSlim Completed=new();
    void Done(){Completed.Set();}
    void Progress(object args)
    {
        if(progress==null)return;
        try{dynamic p=((dynamic)args).Progress;progress((int)p.CurrentUpdateIndex,(int)p.CurrentUpdatePercentComplete,(int)p.PercentComplete);}
        catch(Exception error)when(error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException){}
    }
    void ISearchCompletedCallback.Invoke(object job,object args)=>Done();
    void IDownloadCompletedCallback.Invoke(object job,object args)=>Done();
    void IInstallationCompletedCallback.Invoke(object job,object args)=>Done();
    void IDownloadProgressChangedCallback.Invoke(object job,object args)=>Progress(args);
    void IInstallationProgressChangedCallback.Invoke(object job,object args)=>Progress(args);
}
