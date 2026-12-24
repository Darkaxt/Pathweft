using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace FileExplorer;

internal sealed record StartupFileState(string Path,string Hash,uint Volume,ulong Identity,long Length,long Modified);
internal sealed record StartupTaskState(string Path,string Definition,bool Enabled);

// Common Windows startup sources. Reading never resolves/executes a shortcut or
// runs/registers a task. Each mutation reopens its actual source in the worker.
internal static class MaintenanceStartup
{
#if DEBUG
    internal static int ReadCountForVerification;
#endif
    internal static readonly string[] RegistryPaths=[Maintenance.RunPath,Maintenance.RunPath+"Once",@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run"];
    const string DisabledFolder="Pathweft-disabled";
    internal static string RegistryId(string hive,RegistryView view,string path,string name)=>path==Maintenance.RunPath?Maintenance.StartupId(hive,view,name):"startup:"+Maintenance.Id(hive+"/"+view+"/"+path,name);
    internal static string FileId(string path)=>"startup-file:"+Maintenance.Id("file",Path.GetFullPath(path).ToUpperInvariant());
    internal static string TaskId(string path)=>"startup-task:"+Maintenance.Id("task",path.ToUpperInvariant());
    internal static IEnumerable<(string Path,string Scope)> Folders()
    {
        yield return (Environment.GetFolderPath(Environment.SpecialFolder.Startup),"Current user");
        yield return (Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),"All users");
    }
    internal static bool ReadError(Exception error)=>error is IOException or UnauthorizedAccessException or System.Security.SecurityException or Win32Exception or COMException;
    internal static MaintenanceRow[] Read(Dictionary<string,MaintenanceUndo> undo,CancellationToken cancel)
    {
#if DEBUG
        Interlocked.Increment(ref ReadCountForVerification);
#endif
        var rows=new List<MaintenanceRow>();
        foreach(var source in Maintenance.StartupRoots)
        foreach(string path in RegistryPaths)
        {
            cancel.ThrowIfCancellationRequested();string scope=source.Hive==RegistryHive.CurrentUser?"Current user":"All users";
            try
            {
                using var root=RegistryKey.OpenBaseKey(source.Hive,source.View);using var key=root.OpenSubKey(path);if(key==null)continue;
                foreach(string name in key.GetValueNames())
                {
                    cancel.ThrowIfCancellationRequested();string state=path==Maintenance.RunPath?Approval(root,source.View==RegistryView.Registry32?"Run32":"Run",name):"Enabled";
                    rows.Add(Broken(new(RegistryId(root.Name,source.View,path,name),name,scope,state,root.Name+"\\"+path+" · "+source.View+" · "+key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames),Type:path.EndsWith("RunOnce")?"Registry RunOnce":path.Contains("Policies")?"Registry policy Run":"Registry Run",CanChange:state=="Enabled",
                        Location:RegistryLocation(root.Name,source.View,path,name),LocationKind:"registry"),MissingTarget(key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString())));
                }
            }
            catch(Exception error)when(ReadError(error)){rows.Add(new("source:"+source.Hive+source.View+path,path,scope,"Unavailable",error.Message,Type:"Registry",CanChange:false));}
        }
        foreach(var folder in Folders())
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                if(!Directory.Exists(folder.Path))continue;
                using var root=RegistryKey.OpenBaseKey(folder.Scope=="Current user"?RegistryHive.CurrentUser:RegistryHive.LocalMachine,RegistryView.Registry64);
                foreach(string file in Directory.EnumerateFiles(folder.Path).Where(StartsWithWindows))
                {
                    cancel.ThrowIfCancellationRequested();string state=Approval(root,"StartupFolder",Path.GetFileName(file));
                    rows.Add(Broken(new(FileId(file),Path.GetFileName(file),folder.Scope,state,file,Type:Path.GetExtension(file).Equals(".lnk",StringComparison.OrdinalIgnoreCase)?"Startup shortcut":"Startup file",CanChange:state=="Enabled",Location:file,LocationKind:"file"),ShortcutMissing(file)));
                }
            }
            catch(Exception error)when(ReadError(error)){rows.Add(new("source:"+folder.Path,"Startup folder",folder.Scope,"Unavailable",error.Message,Type:"Startup folder",CanChange:false));}
        }
        try
        {
            using var tasks=new TaskSession();tasks.Each((task,com)=>
            {
                if(!Relevant(task,com,out string triggers))return;
                string path=task.Path;bool enabled=task.Enabled;
                rows.Add(Broken(new MaintenanceRow(TaskId(path),(string)task.Name,"All users",enabled?"Enabled":"Disabled",path+" · "+triggers+" · "+Actions(task,com),Type:"Scheduled task",CanChange:enabled,Location:path,LocationKind:"task"),(string)TaskMissing(task,com)));
            },cancel,(path,error)=>rows.Add(new("source:task:"+path,path,"This computer","Unavailable",error.Message,Type:"Scheduled tasks",CanChange:false)));
        }
        catch(Exception error)when(ReadError(error)){rows.Add(new("source:tasks","Scheduled tasks","This computer","Unavailable",error.Message,Type:"Scheduled tasks",CanChange:false));}
        PackagedTasks(rows,cancel);
        LeftoverRecords(rows,undo,cancel);
        AutomaticServices(rows,undo,cancel);
        foreach(var saved in undo.Values.Where(s=>s.Id.StartsWith("startup")))
        {
            if(rows.Any(r=>r.Id==saved.Id))continue;
            if(saved.StartupFile is {} file)rows.Add(new(saved.Id,Path.GetFileName(file.Path),FolderScope(file.Path),saved.Phase=="applied"?"Disabled":"Needs review",file.Path,Type:"Startup file",CanChange:false,Location:file.Path,LocationKind:"file"));
            else if(saved.StartupTask is {} task)rows.Add(new(saved.Id,task.Path,"All users","Needs review","Saved task is no longer present",Type:"Scheduled task",CanChange:false,Location:task.Path,LocationKind:"task"));
            else if(saved.Before.Length==1&&IsLeftoverTarget(saved.Before[0]))
            {var item=saved.Before[0];rows.Add(new(saved.Id,item.Name,item.Hive=="HKEY_CURRENT_USER"?"Current user":"All users",saved.Phase=="applied"?"Cleaned":"Needs review",
                "Leftover startup record removed by Pathweft from "+item.Hive+"\\"+item.Path+". Restore puts it back.",Type:LeftoverType,CanChange:false,Location:item.Hive+"\\"+item.Path+"\\"+item.Name,LocationKind:"registry"));}
            else if(saved.Before.Length==1)
            {var item=saved.Before[0];rows.Add(new(saved.Id,item.Name,item.Hive=="HKEY_CURRENT_USER"?"Current user":"All users",saved.Phase=="applied"?"Disabled":"Needs review",item.Hive+"\\"+item.Path+" · "+item.View+" · "+item.Value.ToString(),Type:item.Path.EndsWith("RunOnce")?"Registry RunOnce":item.Path.Contains("Policies")?"Registry policy Run":"Registry Run",CanChange:false,
                Location:RegistryLocation(item.Hive,item.View,item.Path,item.Name),LocationKind:"registry"));}
        }
        return rows.OrderBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(r=>r.Type).ToArray();
    }
    internal const string AppTasksPath=@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
    const string PackagesPath=@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
    const string ApprovedPath=@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    /// The installed packaged apps' startup tasks (Microsoft Store and MSIX apps such as WhatsApp, Teams or Terminal):
    /// Windows starts an enabled one at sign-in. Each task keeps its state in the user's SystemAppData key, the value
    /// Task Manager's Startup apps changes (2 enabled, 1 disabled by the user, 0 off, 3/4 set by policy).
    static IEnumerable<(string Path,string Package,string Task,string Name,int State)> PackagedTaskList()
    {
        using var user=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,RegistryView.Registry64);
        using var apps=user.OpenSubKey(AppTasksPath);using var packages=user.OpenSubKey(PackagesPath);
        if(apps==null||packages==null)yield break;
        var installed=packages.GetSubKeyNames();
        foreach(string family in apps.GetSubKeyNames())
        {
            int cut=family.LastIndexOf('_');if(cut<1)continue;
            string package=family[..cut],publisher=family[(cut+1)..];
            // a removed package leaves its SystemAppData behind; only installed packages start
            string full=installed.FirstOrDefault(p=>p.StartsWith(package+"_",StringComparison.OrdinalIgnoreCase)&&p.EndsWith("_"+publisher,StringComparison.OrdinalIgnoreCase));
            if(full==null)continue;
            using var familyKey=apps.OpenSubKey(family);if(familyKey==null)continue;
            string name=null;
            foreach(string task in familyKey.GetSubKeyNames())
            {
                using var taskKey=familyKey.OpenSubKey(task);if(taskKey?.GetValue("State") is not int state)continue;
                if(name==null)
                {
                    using var packageKey=packages.OpenSubKey(full);
                    name=PackageString(full,packageKey?.GetValue("DisplayName") as string);
                    if(string.IsNullOrWhiteSpace(name)||name.StartsWith('@')||name.StartsWith("ms-resource:",StringComparison.OrdinalIgnoreCase))name=package[(package.IndexOf('.')+1)..];
                }
                yield return (AppTasksPath+"\\"+family+"\\"+task,package,task,name,state);
            }
        }
    }
    /// A package's DisplayName is often a resource reference ("ms-resource:AppName"); Windows resolves it inside the
    /// package's resources.pri as @{PackageFullName?ms-resource://PackageName/Resources/AppName}.
    static string PackageString(string full,string value)
    {
        if(value==null||!value.StartsWith("ms-resource:",StringComparison.OrdinalIgnoreCase))return StartMenu.StartMenuShell.IndirectString(value);
        string package=full[..full.IndexOf('_')],key=value["ms-resource:".Length..];
        string[] references=key.StartsWith("//")?[value]
            :key.StartsWith('/')?["ms-resource://"+package+key]
            :key.Contains('/')?["ms-resource://"+package+"/"+key,"ms-resource://"+package+"/resources/"+key]
            :["ms-resource://"+package+"/resources/"+key,"ms-resource://"+package+"/"+key];
        foreach(string reference in references)
        {
            string text=StartMenu.StartMenuShell.IndirectString("@{"+full+"?"+reference+"}");
            if(!string.IsNullOrWhiteSpace(text)&&!text.StartsWith('@'))return text;
        }
        return value;
    }
    internal static string PackagedTaskPath(string id)=>PackagedTaskList().FirstOrDefault(t=>RegistryId("HKEY_CURRENT_USER",RegistryView.Registry64,t.Path,"State")==id).Path;
    internal static bool IsPackagedTaskPath(string path)=>path.StartsWith(AppTasksPath+"\\",StringComparison.OrdinalIgnoreCase)&&path[(AppTasksPath.Length+1)..].Split('\\').Length==2;
    static void PackagedTasks(List<MaintenanceRow> rows,CancellationToken cancel)
    {
        try
        {
            foreach(var t in PackagedTaskList())
            {
                cancel.ThrowIfCancellationRequested();
                string state=t.State switch{2=>"Enabled",1=>"Disabled",0=>"Off",3=>"Disabled by policy",4=>"Enabled by policy",_=>"State unknown"};
                string note=t.State switch
                {
                    2=>"Windows starts this app at sign-in. Disable turns its startup task off, as Task Manager does; Restore turns it back on.",
                    1=>"Turned off in Windows' startup settings.",
                    0=>"Off: the app's own start-at-sign-in option is off, so Windows does not start it.",
                    _=>"Set by a policy; Pathweft does not change it."
                };
                rows.Add(new(RegistryId("HKEY_CURRENT_USER",RegistryView.Registry64,t.Path,"State"),t.Name,"Current user",state,
                    t.Package+" · startup task "+t.Task+"\n"+note,Type:"Packaged app startup task",CanChange:t.State==2,Location:t.Package+" · "+t.Task,LocationKind:"packaged"));
            }
        }
        catch(Exception error)when(ReadError(error)){rows.Add(new("source:packaged","Packaged app startup tasks","Current user","Unavailable",error.Message,Type:"Packaged app startup task",CanChange:false));}
    }
    internal const string LeftoverType="Leftover startup record";
    // MAINT-99: an enabled entry whose program is gone starts nothing; it is marked so Clean all can disable it (Restore puts it back).
    internal const string MissingState="Target missing";
    static MaintenanceRow Broken(MaintenanceRow row,string missing)=>missing==null||row.State!="Enabled"?row:row with{State=MissingState,Missing=missing};
    /// The program a command line starts, when it is a local file that is gone. Null when it is there or cannot be told:
    /// a bare name found on PATH, a network path or mapped drive, a drive that is not ready, or no file at all.
    internal static string MissingTarget(string command)
    {
        if(string.IsNullOrWhiteSpace(command))return null;
        string text=Environment.ExpandEnvironmentVariables(command.Trim()),file;
        if(text.StartsWith('"')){int end=text.IndexOf('"',1);if(end<0)return null;file=text[1..end];}
        else
        {
            var match=System.Text.RegularExpressions.Regex.Match(text,@"^.*?\.(exe|com|bat|cmd|lnk|vbs|js|ps1|msc|cpl|scr)(?=\s|,|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            file=match.Success?match.Value:text.Split(' ')[0];
        }
        return Missing(file);
    }
    internal static string Missing(string file)
    {
        file=Environment.ExpandEnvironmentVariables(file?.Trim().Trim('"')??"");
        if(file.Length<4||file.Contains('%')||file.StartsWith(@"\\")||!Path.IsPathFullyQualified(file))return null;
        if(Environment.Is64BitProcess)file=System.Text.RegularExpressions.Regex.Replace(file,@"\\Sysnative\\",@"\System32\",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        try{var drive=new DriveInfo(Path.GetPathRoot(file));if(drive.DriveType is DriveType.Network or DriveType.NoRootDirectory||!drive.IsReady)return null;}
        catch(ArgumentException){return null;}
        return File.Exists(file)||Directory.Exists(file)?null:file;
    }
    /// A startup shortcut's target as the shortcut stores it, checked like a command; a shortcut to something that is not
    /// a file (an app in the Apps folder, a Control Panel item) has no path and is not marked.
    internal static string ShortcutMissing(string lnk)
    {
        if(!lnk.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))return null;
        var link=(MainWindow.IShellLinkW)new MainWindow.ShellLink();var buffer=Marshal.AllocHGlobal(2*1024);
        try
        {
            Marshal.WriteInt16(buffer,0);((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(lnk,0);
            link.GetPath(buffer,1024,IntPtr.Zero,4);// SLGP_RAWPATH: the stored path, environment variables unexpanded
            string path=Marshal.PtrToStringUni(buffer);
            // MAINT-100: a shortcut to a Store app holds the app's ID instead of a path; the app may be gone.
            return string.IsNullOrWhiteSpace(path)?MissingApp(LinkAppId(link)):Missing(path);
        }
        catch(Exception error)when(error is COMException or UnauthorizedAccessException or IOException){return null;}
        finally{Marshal.FreeHGlobal(buffer);Marshal.ReleaseComObject(link);}
    }
    // The app ID of a shortcut to a packaged app: from the item's parsing name, or, when the shell can no longer name it
    // (the app is not installed), from the app ID the item ID list stores.
    static string LinkAppId(MainWindow.IShellLinkW link)
    {
        link.GetIDList(out IntPtr item);if(item==IntPtr.Zero)return "";
        try
        {
            if(SHGetNameFromIDList(item,unchecked((int)0x80028000),out IntPtr name)==0)// SIGDN_DESKTOPABSOLUTEPARSING
            {
                string parsing;try{parsing=Marshal.PtrToStringUni(name)??"";}finally{Marshal.FreeCoTaskMem(name);}
                if(AppId(parsing) is {Length:>0} named)return named;
            }
            var bytes=new byte[Math.Min(ILGetSize(item),65536)];Marshal.Copy(item,bytes,0,bytes.Length);
            return AppIdIn(bytes);
        }
        finally{Marshal.FreeCoTaskMem(item);}
    }
    [DllImport("shell32.dll")]static extern int SHGetNameFromIDList(IntPtr item,int form,out IntPtr name);
    [DllImport("shell32.dll")]static extern int ILGetSize(IntPtr item);
    static readonly System.Text.RegularExpressions.Regex StoredAppId=new(@"[A-Za-z0-9][A-Za-z0-9.\-]*_[a-z0-9]{13}![A-Za-z][A-Za-z0-9.\-_]*",System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    // An app ID (Name_publisherhash!App) stored as UTF-16 in an item ID list; "" when there is none.
    internal static string AppIdIn(byte[] bytes)
    {
        foreach(int offset in new[]{0,1})
        {
            if(bytes.Length<=offset+1)continue;
            var match=StoredAppId.Match(System.Text.Encoding.Unicode.GetString(bytes,offset,(bytes.Length-offset)&~1));
            // The ID follows its 16-bit size (its UTF-16 bytes with the terminator, plus 2), which can read as a letter.
            if(match.Success)return match.Value[0]==2*match.Value.Length+2?match.Value[1..]:match.Value;
        }
        return "";
    }
    // The app ID (PackageFamily!App) at the end of an Apps folder item's parsing name; "" for anything else.
    internal static string AppId(string parsingName)
    {
        string last=parsingName[(parsingName.LastIndexOf('\\')+1)..];int bang=last.IndexOf('!');
        return bang>0&&last[..bang].Contains('_')&&bang<last.Length-1?last:"";
    }
    // The app ID when its package is not installed for this user; null when it is, or when that cannot be read.
    internal static string MissingApp(string appId,Func<string,bool> installed=null)
    {
        if(string.IsNullOrEmpty(appId))return null;
        return (installed??FamilyInstalled)(appId[..appId.IndexOf('!')])?null:appId;
    }
    static bool FamilyInstalled(string family)
    {
        try{return new Windows.Management.Deployment.PackageManager().FindPackagesForUser("",family).Any();}
        catch(Exception error)when(error is COMException or UnauthorizedAccessException or ArgumentException){return true;}
    }
    // MAINT-98: where an entry lives, as Registry Editor shows it (the 32-bit view of HKLM under WOW6432Node).
    internal static string RegistryLocation(string hive,RegistryView view,string path,string name)=>
        hive+"\\"+(view==RegistryView.Registry32&&hive=="HKEY_LOCAL_MACHINE"&&path.StartsWith("Software\\",StringComparison.OrdinalIgnoreCase)?"SOFTWARE\\WOW6432Node\\"+path[9..]:path)+"\\"+name;
    static readonly string[] ApprovalGroups=["Run","Run32","StartupFolder"];
    static bool IsApprovalPath(string path)=>ApprovalGroups.Any(g=>path.Equals(ApprovedPath+g,StringComparison.OrdinalIgnoreCase));
    /// Windows keeps each startup app's on/off switch (Task Manager's Enabled/Disabled) in StartupApproved, apart from the
    /// Run value or startup-folder file it switches. When an app removes its own entry or is uninstalled, the switch stays
    /// behind and starts nothing. Entries Pathweft disabled keep theirs: Restore puts the entry back under the same switch.
    internal static List<(string Hive,string Group,string Name,byte[] Value)> Leftovers(Dictionary<string,MaintenanceUndo> undo)
    {
        var present=new HashSet<(string Hive,string Kind,string Name)>();
        foreach(var source in Maintenance.StartupRoots)
        {
            using var root=RegistryKey.OpenBaseKey(source.Hive,source.View);using var run=root.OpenSubKey(Maintenance.RunPath);
            foreach(string name in run?.GetValueNames()??[])present.Add((root.Name,"Run",name));
        }
        foreach(var folder in Folders())
        {
            string hive=folder.Scope=="Current user"?"HKEY_CURRENT_USER":"HKEY_LOCAL_MACHINE";
            if(Directory.Exists(folder.Path))foreach(string file in Directory.EnumerateFiles(folder.Path))present.Add((hive,"StartupFolder",Path.GetFileName(file)));
        }
        foreach(var saved in undo?.Values??Enumerable.Empty<MaintenanceUndo>())
        {
            if(saved.StartupFile is {} file)present.Add((FolderScope(file.Path)=="Current user"?"HKEY_CURRENT_USER":"HKEY_LOCAL_MACHINE","StartupFolder",Path.GetFileName(file.Path)));
            else if(saved.Before.Length==1&&saved.Before[0].Path.Equals(Maintenance.RunPath,StringComparison.OrdinalIgnoreCase))present.Add((saved.Before[0].Hive,"Run",saved.Before[0].Name));
        }
        var found=new List<(string,string,string,byte[])>();
        foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
        foreach(string group in ApprovalGroups)
        {
            using var root=RegistryKey.OpenBaseKey(hive,RegistryView.Registry64);using var approved=root.OpenSubKey(ApprovedPath+group);if(approved==null)continue;
            string kind=group=="StartupFolder"?"StartupFolder":"Run";
            foreach(string name in approved.GetValueNames())
                if(name.Length>0&&!present.Contains((root.Name,kind,name))&&approved.GetValue(name) is byte[] value)found.Add((root.Name,group,name,value));
        }
        return found;
    }
    internal static string LeftoverId(string hive,string group,string name)=>RegistryId(hive,RegistryView.Registry64,ApprovedPath+group,name);
    internal static RegistryEdit LeftoverEdit(string id,Dictionary<string,MaintenanceUndo> undo)
    {
        foreach(var (hive,group,name,_) in Leftovers(undo))
            if(LeftoverId(hive,group,name)==id)return new RegistryEdit(hive,ApprovedPath+group,name,RegistryValueKind.Binary,default,false);
        return null;
    }
    internal static bool IsLeftoverTarget(RegistryEdit item)=>IsApprovalPath(item.Path)&&item.View==RegistryView.Registry64&&item.Hive is "HKEY_CURRENT_USER" or "HKEY_LOCAL_MACHINE";
    static void LeftoverRecords(List<MaintenanceRow> rows,Dictionary<string,MaintenanceUndo> undo,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        List<(string Hive,string Group,string Name,byte[] Value)> found;
        try{found=Leftovers(undo);}
        catch(Exception error)when(ReadError(error)||error is InvalidDataException){rows.Add(new("source:leftovers","Leftover startup records","Current user","Unavailable",error.Message,Type:LeftoverType,CanChange:false));return;}
        foreach(var (hive,group,name,value) in found)
        {
            string id=LeftoverId(hive,group,name);
            if(undo.ContainsKey(id))continue;
            rows.Add(new(id,name,hive=="HKEY_CURRENT_USER"?"Current user":"All users","Leftover",
                $"Windows keeps this app's startup switch ({State(value).ToLowerInvariant()}) in {hive}\\{ApprovedPath}{group}, but the "+
                (group=="StartupFolder"?"startup folder file":"Run entry")+" it switches is gone: the app removed it or was uninstalled. The record starts nothing. "+
                "Clean removes it; Restore puts it back. If the app still starts at sign-in, its automatic service, scheduled task or packaged startup task in this list starts it.",
                Type:LeftoverType,CanChange:true,Location:$"{hive}\\{ApprovedPath}{group}\\{name}",LocationKind:"registry"));
        }
    }
    /// Automatic services installed by other software (not Windows' own). A service starts with Windows and can start
    /// its app's programs in the signed-in session with no Run entry, as Logitech G HUB's updater service does. Disable
    /// and Restore are the Services category's: stop and disable, then return the saved startup configuration.
    static void AutomaticServices(List<MaintenanceRow> rows,Dictionary<string,MaintenanceUndo> undo,CancellationToken cancel)
    {
        MaintenanceRow[] services;
        try{services=MaintenanceServices.List(undo,cancel);}
        catch(Exception error)when(ReadError(error)){rows.Add(new("source:services","Automatic services","This computer","Unavailable",error.Message,Type:"Automatic service",CanChange:false));return;}
        string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\')+"\\";
        foreach(var row in services)
        {
            cancel.ThrowIfCancellationRequested();
            bool saved=undo.ContainsKey(row.Id);
            if(!row.StartupMode.StartsWith("Automatic")&&!saved)continue;
            string binary;
            try{binary=ServiceExecutable(MaintenanceServices.Read(row.Type).Binary);}
            catch(Win32Exception){continue;}
            if(binary.Length==0||binary.StartsWith(windows,StringComparison.OrdinalIgnoreCase))continue;
            try{if(File.Exists(binary)&&System.Diagnostics.FileVersionInfo.GetVersionInfo(binary).CompanyName?.Contains("Microsoft",StringComparison.OrdinalIgnoreCase)==true)continue;}
            catch(IOException){}
            bool automatic=row.StartupMode.StartsWith("Automatic");
            rows.Add(Broken(row with{Scope="This computer",State=automatic?"Enabled":"Disabled",Type="Automatic service",
                Details="Starts with Windows as a service ("+row.StartupMode.ToLowerInvariant()+", now "+row.State.ToLowerInvariant()+"): "+binary+
                    "\nA service can start its app's programs at sign-in without any Run entry. Disable stops the service and sets it to Disabled; Restore returns its saved startup configuration."+
                    (saved?"\nOriginal startup configuration saved.":""),
                CanChange=automatic,Location=binary,LocationKind="file"},Missing(binary)));
        }
    }
    internal static string ServiceExecutable(string image)
    {
        image=Environment.ExpandEnvironmentVariables(image?.Trim()??"");
        if(image.StartsWith('"')){int end=image.IndexOf('"',1);return end>1?image[1..end]:"";}
        int exe=image.IndexOf(".exe",StringComparison.OrdinalIgnoreCase);
        string path=exe>0?image[..(exe+4)]:image;
        if(path.StartsWith(@"\SystemRoot\",StringComparison.OrdinalIgnoreCase))path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),path[12..]);
        else if(path.StartsWith(@"\??\",StringComparison.Ordinal))path=path[4..];
        return path;
    }
    internal static string Approval(RegistryKey root,string group,string name)
    {
        using var approved=root.OpenSubKey(ApprovedPath+group);
        return approved?.GetValue(name) is byte[] bytes?State(bytes):"Enabled";
    }
    static string State(byte[] bytes)
    {
        // StartupApproved is Windows-owned. Read its known states, never invent
        // an approval blob or overwrite one to enable an item.
        if(bytes.Length<12)return "Approval unknown";
        return BitConverter.ToUInt32(bytes) switch{2 or 6=>"Enabled",3 or 7=>"Disabled",_=>"Approval unknown"};
    }
    // MAINT-100: desktop.ini holds the folder's Explorer settings; Windows does not start it, so it is not a Startup entry.
    internal static bool StartsWithWindows(string file)=>!Path.GetFileName(file).Equals("desktop.ini",StringComparison.OrdinalIgnoreCase);
    static string FolderScope(string path)=>Folders().FirstOrDefault(f=>string.Equals(Path.GetDirectoryName(path),f.Path,StringComparison.OrdinalIgnoreCase)).Scope??throw new InvalidDataException("Startup file is outside the Windows startup folders");
    static string DisabledPath(string path)
    {
        FolderScope(path);if(Path.GetFileName(path) is "" or "." or "..")throw new InvalidDataException("Invalid startup file");
        return Path.Combine(Path.GetDirectoryName(path),DisabledFolder,Path.GetFileName(path));
    }
    internal static string ChangeFile(string id,bool restore,string journal)
    {
        using var lease=new Maintenance.JournalLease(journal);var records=Maintenance.Undo(journal);
        StartupFileState saved;string source,destination;
        if(restore)
        {
            saved=records.GetValueOrDefault(id)?.StartupFile??throw new IOException("No startup file is saved for Restore");
            if(FileId(saved.Path)!=id)throw new InvalidDataException("Saved startup file identity differs");
            source=DisabledPath(saved.Path);destination=saved.Path;
            if(!File.Exists(source)&&File.Exists(destination))
            {
                using var original=OpenFile(destination);if(Snapshot(destination,original)!=saved)throw new IOException("The startup file changed outside Pathweft");
                records.Remove(id);Maintenance.Save(records,journal);return "Original startup file is already present.";
            }
        }
        else
        {
            if(records.ContainsKey(id))throw new IOException("Original startup file is already saved");
            source=Folders().Where(f=>Directory.Exists(f.Path)).SelectMany(f=>Directory.EnumerateFiles(f.Path)).SingleOrDefault(f=>FileId(f)==id)??throw new IOException("The startup file changed or was removed; refresh first");
            destination=DisabledPath(source);saved=null;
        }
        // Pin the source and both parents against replacement while journaling
        // and renaming. No copies, shortcut execution, overwrite or cross-volume move.
        using var sourceParent=OpenDirectory(Path.GetDirectoryName(source));
        Directory.CreateDirectory(Path.GetDirectoryName(destination));using var destinationParent=OpenDirectory(Path.GetDirectoryName(destination));
        using var handle=OpenFile(source);var actual=Snapshot(restore?saved.Path:source,handle);
        if(restore&&actual!=saved)throw new IOException("The disabled startup file changed outside Pathweft. Restore stopped.");
        if(!restore){records[id]=new(id,[],[],StartupFile:actual);Maintenance.Save(records,journal);}
        Rename(handle,destination);
        if(restore)records.Remove(id);else records[id]=records[id] with{Phase="applied"};Maintenance.Save(records,journal);
        return restore?"Original startup file restored.":"Startup file disabled. Its original file is retained for Restore.";
    }
    static SafeFileHandle OpenDirectory(string path)
    {
        // Check the entire parent chain; a junction must not redirect privileged writes.
        for(var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent)if((dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Startup path contains a link; no changes made");
        var handle=CreateFile(path,0x80,1|2,IntPtr.Zero,3,0x02000000|0x00200000,IntPtr.Zero);
        if(handle.IsInvalid){handle.Dispose();throw new Win32Exception();}return handle;
    }
    static SafeFileHandle OpenFile(string path)
    {
        var handle=CreateFile(path,0x80000000|0x10000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        if(handle.IsInvalid){handle.Dispose();throw new Win32Exception();}return handle;
    }
    static StartupFileState Snapshot(string original,SafeFileHandle handle)
    {
        if(!GetFileInformationByHandle(handle,out var info))throw new Win32Exception();
        if((info.Attributes&(0x400u|0x10u))!=0||info.Links!=1)throw new IOException("Linked startup files cannot be changed");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);byte[] buffer=new byte[65536];long offset=0;int count;
        while((count=RandomAccess.Read(handle,buffer,offset))>0){hash.AppendData(buffer,0,count);offset+=count;}
        return new(original,Convert.ToHexString(hash.GetHashAndReset()),info.Volume,((ulong)info.IndexHigh<<32)|info.IndexLow,((long)info.SizeHigh<<32)|info.SizeLow,((long)info.WriteHigh<<32)|info.WriteLow);
    }
    static void Rename(SafeFileHandle handle,string destination)
    {
        byte[] name=Encoding.Unicode.GetBytes(Path.GetFullPath(destination));int lengthOffset=IntPtr.Size==8?16:8,nameOffset=lengthOffset+4;
        // Kernel32 resolves an absolute DOS path before the native rename. Its
        // FileName string must be terminated, even though FileNameLength does
        // not include that terminator. An unterminated allocation can append
        // unrelated heap characters to the actual destination name.
        IntPtr data=Marshal.AllocHGlobal(nameOffset+name.Length+2);
        try
        {
            for(int i=0;i<nameOffset;i++)Marshal.WriteByte(data,i,0);
            Marshal.WriteInt32(data,lengthOffset,name.Length);Marshal.Copy(name,0,data+nameOffset,name.Length);
            Marshal.WriteInt16(data,nameOffset+name.Length,0);
            if(!SetFileInformationByHandle(handle,3,data,(uint)(nameOffset+name.Length+2)))throw new Win32Exception();
        }
        finally{Marshal.FreeHGlobal(data);}
    }
    internal static string ChangeTask(string id,bool restore,string journal)
    {
        using var lease=new Maintenance.JournalLease(journal);var records=Maintenance.Undo(journal);
        using var session=new TaskSession();object found=null;
        session.Each((task,com)=>{if(TaskId((string)task.Path)==id&&Relevant(task,com,out string triggers))found=task;},CancellationToken.None);
        if(found==null)throw new IOException("The startup task changed or was removed; refresh first");
        dynamic target=found;string path=target.Path,definition=TaskDefinition(target);bool enabled=target.Enabled;
        StartupTaskState before;
        if(restore)
        {
            before=records.GetValueOrDefault(id)?.StartupTask??throw new IOException("No original task state is saved");
            if(TaskId(before.Path)!=id||before.Path!=path||before.Definition!=definition)throw new IOException("The task definition changed outside Pathweft. Restore stopped.");
        }
        else
        {
            if(records.ContainsKey(id))throw new IOException("Original task state is already saved");
            before=new(path,definition,enabled);records[id]=new(id,[],[],StartupTask:before);Maintenance.Save(records,journal);
        }
        target.Enabled=restore?before.Enabled:false;
        if((bool)target.Enabled!=(restore?before.Enabled:false)||TaskDefinition(target)!=before.Definition)throw new IOException("Windows did not retain the requested task state; its original state remains saved");
        if(restore)records.Remove(id);else records[id]=records[id] with{Phase="applied"};Maintenance.Save(records,journal);
        return restore?"Original task state restored.":"Startup task disabled. Its definition and triggers are unchanged.";
    }
    internal static string TaskDefinition(dynamic task)
    {
        var xml=XDocument.Parse((string)task.Xml);XNamespace ns=xml.Root.Name.Namespace;
        xml.Root.Element(ns+"Settings")?.Element(ns+"Enabled")?.Remove();
        return Maintenance.Id("task-definition",xml.ToString(SaveOptions.DisableFormatting));
    }
    internal static bool Relevant(dynamic task,TaskSession com,out string label)
    {
        dynamic definition=com.Own(task.Definition),triggers=com.Own(definition.Triggers);var kinds=new HashSet<string>();
        for(int i=1;i<=(int)triggers.Count;i++){dynamic trigger=com.Own(triggers[i]);int type=trigger.Type;if(type==8)kinds.Add("At startup");if(type==9)kinds.Add("At logon");}
        label=string.Join(", ",kinds);return kinds.Count>0;
    }
    static string TaskMissing(dynamic task,TaskSession com)
    {
        dynamic definition=com.Own(task.Definition),actions=com.Own(definition.Actions);
        for(int i=1;i<=(int)actions.Count;i++){dynamic action=com.Own(actions[i]);if((int)action.Type==0&&Missing((string)action.Path) is {} gone)return gone;}
        return null;
    }
    static string Actions(dynamic task,TaskSession com)
    {
        dynamic definition=com.Own(task.Definition),actions=com.Own(definition.Actions);var values=new List<string>();
        for(int i=1;i<=(int)actions.Count;i++){dynamic action=com.Own(actions[i]);values.Add((int)action.Type==0?(string)action.Path+" "+(string)action.Arguments:"Windows task action "+action.Type);}
        return string.Join("; ",values);
    }
    internal sealed class TaskSession : IDisposable
    {
        readonly List<object> owned=new();readonly dynamic scheduler;
        internal dynamic Root=>Own(scheduler.GetFolder("\\"));
        internal dynamic Folder(string path)=>Own(scheduler.GetFolder(path));
        internal TaskSession(){scheduler=Own(Activator.CreateInstance(System.Type.GetTypeFromProgID("Schedule.Service",true)));try{scheduler.Connect();}catch{Dispose();throw;}}
        internal dynamic Own(object value){if(value!=null)owned.Add(value);return value;}
        internal void Each(Action<dynamic,TaskSession> visit,CancellationToken cancel,Action<string,Exception> unavailable=null)
        {
            var pending=new Stack<object>();pending.Push(Own(scheduler.GetFolder("\\")));
            while(pending.TryPop(out var item))
            {
                cancel.ThrowIfCancellationRequested();dynamic folder=item;string path=folder.Path;
                try
                {
                    dynamic tasks=Own(folder.GetTasks(1));
                    for(int i=1;i<=(int)tasks.Count;i++)
                    {
                        cancel.ThrowIfCancellationRequested();string taskPath=path+" / entry "+i;
                        try{dynamic task=Own(tasks[i]);taskPath=task.Path;visit(task,this);}
                        catch(Exception error)when(unavailable!=null&&ReadError(error)){unavailable(taskPath,error);}
                    }
                }
                catch(Exception error)when(unavailable!=null&&ReadError(error)){unavailable(path,error);}
                try{dynamic children=Own(folder.GetFolders(0));for(int i=1;i<=(int)children.Count;i++)pending.Push(Own(children[i]));}
                catch(Exception error)when(unavailable!=null&&ReadError(error)){unavailable(path+" / subfolders",error);}
            }
        }
        public void Dispose(){for(int i=owned.Count-1;i>=0;i--)if(Marshal.IsComObject(owned[i]))Marshal.ReleaseComObject(owned[i]);owned.Clear();}
    }
    [StructLayout(LayoutKind.Sequential)]struct Information{public uint Attributes,CreateLow,CreateHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;}
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetFileInformationByHandle(SafeFileHandle file,out Information info);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,IntPtr data,uint size);
}
