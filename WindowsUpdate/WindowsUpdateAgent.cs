using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FileExplorer;

// #48 (WU-01..WU-06): Windows Update through the Windows Update Agent (WUA), rebuilt from the owner's maintained WuMgr
// fork (DavidXanatos, Darkaxt fork; GPLv3): its explicit search criteria, re-finding updates by UpdateID before acting,
// wusa uninstall only for uninstallable updates, and its HRESULT table. Searching and the history are read as the
// signed-in user; every change runs in the administrator session's maintenance worker ("windows-update").
internal enum WuSource{WindowsUpdate,MicrosoftUpdate,Offline}

internal sealed record WuUpdate(string Id,string Title,string Kb,string Group,string Classification,string Product,long MaxSize,DateTime? Date,
    bool Downloaded,bool Mandatory,bool Reboot,bool Beta,bool Installed,bool Hidden,bool Uninstallable,bool EulaRequired,string Description="",string SupportUrl="",string[] Files=null);

internal sealed record WuHistoryEntry(DateTime Date,string Title,string Kb,string Operation,string Result,int HResult);

internal sealed record WuSearchResult(WuUpdate[] Available,WuUpdate[] Installed,WuUpdate[] Hidden);

// One progress report of the elevated worker: the update at Index of Count, its phase and percentage, and the overall percentage.
internal sealed record WuProgress(int Index,int Count,string Id,string Phase,int Percent,int Overall);

// Result: Installed, InstalledRestart, Downloaded, Hidden, Shown, Removed, RemovedRestart, Failed, NotStarted, Registered, Unregistered.
internal sealed record WuItemResult(string Id,string Title,string Result,int HResult,string Message);

// Search: the offline scan's result (op offline-search).
internal sealed record WuOperationResult(WuItemResult[] Items,bool RestartNeeded,bool Cancelled,WuSearchResult Search=null);

// Op: install, download, hide, unhide, uninstall, register, unregister (Ids are WUA UpdateIDs, GUIDs); offline-search (no Ids;
// the worker finds the cab in this profile's cache itself); install-folder (Ids holds the one folder).
internal sealed record WuOperation(string Op,string[] Ids,bool Superseded=false);

// The offline scan file in the cache: Downloaded is false when the copy there was already the newest.
internal sealed record WuCab(string Path,long Size,DateTime Published,bool Downloaded);

internal interface IWindowsUpdateAgent
{
    Task<WuSearchResult> Search(WuSource source,bool includeSuperseded,CancellationToken cancel);
    Task<WuHistoryEntry[]> History(CancellationToken cancel);
    Task<bool> MicrosoftUpdateRegistered(CancellationToken cancel);
    // Changes run in the administrator session; progress arrives on a worker thread.
    Task<WuOperationResult> Run(WuOperation operation,Action<WuProgress> progress,CancellationToken cancel);
    // WU-08: fetches wsusscn2.cab into the cache when the server copy is newer; progress is (received, total or -1).
    Task<WuCab> UpdateOfflineCab(Action<long,long> progress,CancellationToken cancel);
    // WU-09: one update file into the chosen folder, as the signed-in user.
    Task DownloadFile(string url,string path,Action<long,long> progress,CancellationToken cancel);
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
    internal const string OfflineCabUrl="https://catalog.s.download.windowsupdate.com/microsoftupdate/v6/wsusscan/wsusscn2.cab";
    internal static string OfflineCab=>Path.Combine(DataFolder.Cache,"WindowsUpdate","wsusscn2.cab");
    internal static readonly string[] InstallableTypes=[".msu",".cab",".msi",".exe"];
    // WU-09: the update files Install from folder installs, in a stable order (KB folders, then KBUnknown).
    internal static string[] FolderFiles(string folder)=>Directory.EnumerateFiles(folder,"*",new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=3,IgnoreInaccessible=true})
        .Where(f=>InstallableTypes.Contains(Path.GetExtension(f),StringComparer.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    // The folder an update's files go to: its KB, or KBUnknown\<title> with characters Windows refuses replaced.
    internal static string FolderFor(WuUpdate update)
    {
        if(update.Kb.StartsWith("KB",StringComparison.OrdinalIgnoreCase)&&update.Kb.Length>2)return update.Kb;
        var name=new string(update.Title.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c).ToArray()).Trim().TrimEnd('.');
        return Path.Combine("KBUnknown",name.Length==0?update.Id:name.Length>80?name[..80].TrimEnd():name);
    }
    // The file name from an update's download address; only http and https addresses are fetched.
    internal static string FileFor(string url)=>Uri.TryCreate(url,UriKind.Absolute,out var uri)&&uri.Scheme is "http" or "https"&&Path.GetFileName(uri.AbsolutePath) is {Length:>0} name
        &&name.IndexOfAny(Path.GetInvalidFileNameChars())<0?name:null;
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

    public async Task<WuCab> UpdateOfflineCab(Action<long,long> progress,CancellationToken cancel)
    {
        string path=WindowsUpdate.OfflineCab;var local=new FileInfo(path);
        var (downloaded,published)=await Fetch(WindowsUpdate.OfflineCabUrl,path,local.Exists?local.LastWriteTimeUtc:null,progress,cancel).ConfigureAwait(false);
        local.Refresh();
        return new(path,local.Length,downloaded?published:local.LastWriteTimeUtc,downloaded);
    }
    public Task DownloadFile(string url,string path,Action<long,long> progress,CancellationToken cancel)=>Fetch(url,path,null,progress,cancel);

    static readonly HttpClient http=CreateHttp();
    static HttpClient CreateHttp(){var client=new HttpClient{Timeout=Timeout.InfiniteTimeSpan};client.DefaultRequestHeaders.UserAgent.ParseAdd("Pathweft");return client;}
    // Into a .part file, then moved into place; with ifNewer a 304 keeps the local copy. The file takes the server's Last-Modified.
    static async Task<(bool Downloaded,DateTime Published)> Fetch(string url,string path,DateTime? ifNewer,Action<long,long> progress,CancellationToken cancel)
    {
        if(WindowsUpdate.FileFor(url)==null)throw new IOException("The update has no usable download address.");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        if(ifNewer is DateTime since)request.Headers.IfModifiedSince=new DateTimeOffset(DateTime.SpecifyKind(since,DateTimeKind.Utc));
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel).ConfigureAwait(false);
        if(response.StatusCode==HttpStatusCode.NotModified)return (false,ifNewer??DateTime.UtcNow);
        if(!response.IsSuccessStatusCode)throw new IOException($"The server answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        long total=response.Content.Headers.ContentLength??-1,received=0,shown=0;string part=path+".part";
        try
        {
            await using(var source=await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
            await using(var target=new FileStream(part,FileMode.Create,FileAccess.Write,FileShare.None,1<<20,true))
            {
                var buffer=new byte[1<<20];int read;progress?.Invoke(0,total);
                while((read=await source.ReadAsync(buffer,cancel).ConfigureAwait(false))>0)
                {
                    await target.WriteAsync(buffer.AsMemory(0,read),cancel).ConfigureAwait(false);received+=read;
                    long now=Environment.TickCount64;if(now-shown>=100){shown=now;progress?.Invoke(received,total);}
                }
            }
            if(total>=0&&received!=total)throw new IOException($"The download ended after {MainWindow.Fmt(received)} of {MainWindow.Fmt(total)}.");
            File.Move(part,path,true);
        }
        catch{try{File.Delete(part);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}throw;}
        progress?.Invoke(received,total);
        var published=response.Content.Headers.LastModified?.UtcDateTime??DateTime.UtcNow;
        File.SetLastWriteTimeUtc(path,published);
        return (true,published);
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
            (bool)update.IsUninstallable,!(bool)update.EulaAccepted,(string)update.Description??"",(string)update.SupportUrl??"",(bool)update.IsInstalled?Array.Empty<string>():(string[])Files(update));
    }
    // WU-09: the update's own download files, or its bundled updates' when it has none; delta content is skipped (the fork's MsUpdate).
    static string[] Files(dynamic update)
    {
        var files=new List<string>();
        void Add(dynamic contents)
        {
            foreach(dynamic content in contents)
            {
                try{if((bool)content.IsDeltaCompressedContent)continue;}catch(Exception error)when(error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){}
                string url=(string)content.DownloadUrl;if(!string.IsNullOrEmpty(url)&&!files.Contains(url))files.Add(url);
            }
        }
        try
        {
            Add(update.DownloadContents);
            if(files.Count==0)foreach(dynamic bundle in update.BundledUpdates)Add(bundle.DownloadContents);
        }
        catch(Exception error)when(error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){}
        return [..files];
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
        if(operation?.Ids==null||operation.Op is not ("install" or "download" or "hide" or "unhide" or "uninstall" or "register" or "unregister" or "offline-search" or "install-folder"))throw new ArgumentException("Unknown Windows Update action");
        if(operation.Op=="offline-search"){try{return new([],false,false,OfflineSearch(operation.Superseded,cancel));}catch(OperationCanceledException){return new([],false,true);}}
        if(operation.Op=="install-folder")return InstallFolder(operation.Ids.Length==1?operation.Ids[0]:null,report,cancel);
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

    // WU-08: registers the cab for this search only (AddScanPackageService), releases every update object read from it and
    // removes the service again, even after a failure or Stop.
    static WuSearchResult OfflineSearch(bool superseded,CancellationToken cancel)
    {
        string cab=WindowsUpdate.OfflineCab;
        if(!File.Exists(cab))throw new FileNotFoundException("The offline scan file is not downloaded yet.",cab);
        dynamic manager=Create("Microsoft.Update.ServiceManager");manager.ClientApplicationID="Pathweft";
        dynamic service=manager.AddScanPackageService("Pathweft offline scan",cab,0);string serviceId=(string)service.ServiceID;
        var held=new List<object>();
        try
        {
            dynamic searcher=Session().CreateUpdateSearcher();held.Add(searcher);
            searcher.ServerSelection=3;searcher.ServiceID=serviceId;searcher.IncludePotentiallySupersededUpdates=superseded;
            var callback=new WuCallback();
            dynamic job=searcher.BeginSearch(WindowsUpdate.Criteria,callback,null);
            Await(job,callback,cancel);
            if(cancel.IsCancellationRequested){try{searcher.EndSearch(job);}catch(COMException){}try{job.CleanUp();}catch(COMException){}throw new OperationCanceledException(cancel);}
            dynamic result=searcher.EndSearch(job);held.Add(result);
            try{job.CleanUp();}catch(COMException){}
            int code=(int)result.ResultCode;
            if(code is not (2 or 3))throw new WindowsUpdateException(unchecked((int)0x80240022),"The offline scan did not complete (result "+code+").");
            var available=new List<WuUpdate>();var installed=new List<WuUpdate>();var hidden=new List<WuUpdate>();var seen=new HashSet<string>();
            foreach(dynamic update in result.Updates)
            {
                held.Add(update);WuUpdate item=Read(update);if(!seen.Add(item.Id))continue;
                (item.Hidden?hidden:item.Installed?installed:available).Add(item);
            }
            return new([..available],[..installed],[..hidden]);
        }
        finally
        {
            // The fork's note: a removed service with live update objects crashes WUA.
            foreach(object item in held)try{if(Marshal.IsComObject(item))Marshal.FinalReleaseComObject(item);}catch(ArgumentException){}
            GC.Collect();GC.WaitForPendingFinalizers();
            try{manager.RemoveService(serviceId);}catch(COMException){}
        }
    }

    // WU-09: installs every update file in the chosen folder with Windows' own installers; refused while the folder's
    // download left anything skipped or failed. A started installer finishes; Stop takes effect before the next file.
    static WuOperationResult InstallFolder(string folder,Action<WuProgress> report,CancellationToken cancel)
    {
        if(folder==null||!Path.IsPathFullyQualified(folder)||!Directory.Exists(folder))throw new ArgumentException("The update folder does not exist");
        folder=Path.GetFullPath(folder);
        if(WindowsUpdateFolder.Incomplete(folder) is {} reason)throw new IOException(reason);
        var files=WindowsUpdate.FolderFiles(folder);if(files.Length==0)throw new IOException("The folder holds no update files (.msu, .cab, .msi or .exe).");
        var results=new List<WuItemResult>();bool restart=false;
        for(int i=0;i<files.Length;i++)
        {
            string file=files[i],id=Path.GetRelativePath(folder,file),name=Path.GetFileName(file);
            if(cancel.IsCancellationRequested){results.Add(new(id,name,"NotStarted",0,"Stopped before it started."));continue;}
            report(new(i,files.Length,id,"Installing",0,i*100/files.Length));
            var (state,message)=InstallFile(file);restart|=state=="InstalledRestart";
            results.Add(new(id,name,state,0,message));
        }
        return new([..results],restart,cancel.IsCancellationRequested);
    }
    // The fork's ManualInstallArguments: wusa for .msu, DISM for .cab, msiexec for .msi, the update's own silent switches for .exe.
    internal static (string Program,string[] Arguments) InstallCommand(string file)
    {
        string system=Environment.GetFolderPath(Environment.SpecialFolder.System),name=Path.GetFileName(file).ToLowerInvariant();
        string[] exe=name.StartsWith("scepinstall",StringComparison.Ordinal)?["/s","/q"]
            :name.StartsWith("ndp",StringComparison.Ordinal)||name.StartsWith("ofv",StringComparison.Ordinal)||name.StartsWith("2553065",StringComparison.Ordinal)?["/q","/norestart"]:["/q","/z"];
        return Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".msu"=>(Path.Combine(system,"wusa.exe"),[file,"/quiet","/norestart"]),
            ".cab"=>(Path.Combine(system,"dism.exe"),["/Online","/Quiet","/NoRestart","/Add-Package","/PackagePath:"+file]),
            ".msi"=>(Path.Combine(system,"msiexec.exe"),["/i",file,"/qn","/norestart"]),
            ".exe"=>(file,exe),
            _=>throw new ArgumentException("Not an update file")
        };
    }
    static (string State,string Message) InstallFile(string file)
    {
        var (program,arguments)=InstallCommand(file);
        var launch=new ProcessStartInfo(program){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true};
        foreach(string arg in arguments)launch.ArgumentList.Add(arg);
        int code;
        try{code=MaintenanceProcess.Run(launch,CancellationToken.None).GetAwaiter().GetResult().ExitCode;}
        catch(System.ComponentModel.Win32Exception error){return ("Failed",error.Message);}
        return Outcome(Path.GetFileName(program),code);
    }
    internal static (string State,string Message) Outcome(string program,int code)=>code switch
    {
        0=>("Installed",""),
        3010 or 1641=>("InstalledRestart",""),
        0x00240006=>("Installed","Already installed."),
        unchecked((int)0x80240017)=>("Failed","This update does not apply to this PC."),
        _=>("Failed",$"{program} exited with {code} (0x{unchecked((uint)code):X8}): {WindowsUpdateErrors.Message(code)}")
    };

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
