using System.IO;
using System.Text.Json;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace FileExplorer;

// #48 WU-07: the Windows Update policies Windows 11 still honours, as the owner's WuMgr fork offers them (GPO.cs,
// SettingsPageVisibilityPolicy.cs), each with its states, a recommendation and its reason. Changes are journaled like a
// Windows tweak and run in the administrator session ("wu-policy"); Restore is the journal's own "restore".
// S175 (WU-11..WU-13): Install on a schedule, the update facilitator services and blocking the Windows Update servers.
internal sealed record WuPolicyChoice(string Key,string Label,string Tip);
internal sealed record WuPolicy(string Key,string Title,string Description,WuPolicyChoice[] Choices,string Recommended,string Reason);
// State is a choice key, or "custom" when the values match none of them (Detail says what is set).
internal sealed record WuPolicyState(string Key,string State,string Detail,bool Saved){internal int Day{get;init;}internal int Hour{get;init;}=3;}

internal static class WindowsUpdatePolicies
{
    const string Update=@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    const string Explorer=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    const string Services=@"SYSTEM\CurrentControlSet\Services\";
    // WU-12: the services Windows uses to start updates by itself and to repair Windows Update when it is turned off.
    internal static readonly string[] Facilitators=["UsoSvc","WaaSMedicSvc"];
    internal static readonly string[] Days=["Every day","Sunday","Monday","Tuesday","Wednesday","Thursday","Friday","Saturday"];
    internal const string Page="windowsupdate";
    // The drivers row was the Windows tweak "Drivers in Windows Update": it keeps that journal identity, so a change saved
    // there is restored here.
    internal static readonly string DriversId="tweak:"+Maintenance.Id("tweak","Drivers in Windows Update");
    static string hive="HKEY_LOCAL_MACHINE",prefix="";
    static string journal;
    // The journal the page reads; DEBUG verification points it at its fixture journal.
    internal static string Journal=>journal??Maintenance.Journal;

    internal static readonly WuPolicy[] All=
    [
        new("au","Automatic updates","How Windows downloads and installs updates on its own.",
        [
            new("default","Windows default","No policy: Windows downloads and installs updates by itself and restarts outside your active hours"),
            new("notify","Notify before download","Windows tells you about new updates; nothing downloads until you start it (AUOptions 2)"),
            new("download","Download, notify before install","Updates download by themselves; nothing installs or restarts until you choose (AUOptions 3)"),
            new("scheduled","Install on a schedule","Updates download by themselves and install on the day and at the hour you choose (AUOptions 4)"),
            new("off","Off","Windows never checks by itself; only a search you start finds updates (NoAutoUpdate 1)")
        ],"download","Updates arrive ready to install, but nothing installs or restarts until you choose. Off leaves security fixes waiting until you remember to search."),
        new("drivers","Drivers from Windows Update","Whether quality updates also bring driver updates.",
        [
            new("default","Windows default","No policy: Windows Update offers driver updates together with quality updates"),
            new("exclude","Exclude","Quality updates bring no drivers; install drivers from the device vendor or the Drivers group yourself"),
            new("include","Include","Quality updates always may bring driver updates")
        ],"exclude","Windows Update driver packages can replace the newer drivers your device vendors ship. Drivers stay listed here, so you still choose them yourself."),
        new("settings","Windows Update in Settings","Whether the Windows Update page appears in the Settings app.",
        [
            new("shown","Shown","Settings shows its Windows Update page"),
            new("hidden","Hidden","Settings hides its Windows Update page; other hidden pages stay hidden")
        ],"shown","Settings stays the place Windows itself points to for updates and restarts. Hide it only when you manage updates here alone."),
        new("facilitators","Update facilitators","The Update Orchestrator and Windows Update Medic services, which start updates by themselves and turn Windows Update back on when it is off.",
        [
            new("default","Windows default","Both services start as Windows sets them (Update Orchestrator automatic, Medic manual)"),
            new("disabled","Disabled","Both services are disabled and Windows can no longer turn them back on; updates run only when you start them here")
        ],"default","With them disabled Windows stops installing and restarting by itself, but Windows Update in Settings and its scheduled scans stop working too. Prefer Automatic updates first; disable them only when Windows keeps overriding that policy."),
        new("block","Windows Update servers","Whether this PC may contact Microsoft's Windows Update servers at all.",
        [
            new("default","Allowed","No policy: Windows Update, Microsoft Store and Defender reach Microsoft's servers"),
            new("blocked","Blocked","Windows Update is pointed at an empty server: no search, download or Defender definition update from Microsoft works, here or in Settings, until you allow it again; the offline scan still works")
        ],"default","Blocking stops security fixes and Defender definitions as well. Use it for a PC that must not change, and allow the servers again before searching for updates.")
    ];

    internal static WuPolicy Find(string key)=>All.SingleOrDefault(p=>p.Key==key)??throw new ArgumentException("Unknown Windows Update policy");
    internal static string IdOf(string key)=>key=="drivers"?DriversId:"wupolicy:"+Find(key).Key;
    internal static string KeyOf(string id)=>id==DriversId?"drivers":id is {Length:>9}&&id.StartsWith("wupolicy:",StringComparison.Ordinal)&&All.Any(p=>p.Key==id[9..])?id[9..]:null;

    static RegistryEdit Value(string path,string name,RegistryValueKind kind=RegistryValueKind.DWord)=>new(hive,prefix.Length==0?path:prefix+"\\"+path,name,kind,default,false);
    // The values a row manages, in a fixed order; Restore accepts exactly these.
    internal static RegistryEdit[] Targets(string key)=>key switch
    {
        "au"=>[Value(Update+@"\AU","NoAutoUpdate"),Value(Update+@"\AU","AUOptions"),Value(Update+@"\AU","ScheduledInstallDay"),Value(Update+@"\AU","ScheduledInstallTime")],
        "facilitators"=>Facilitators.Select(name=>Value(Services+name,"Start")).ToArray(),
        "block"=>[Value(Update,"DoNotConnectToWindowsUpdateInternetLocations"),Value(Update,"WUServer",RegistryValueKind.String),Value(Update,"WUStatusServer",RegistryValueKind.String),
            Value(Update,"UpdateServiceUrlAlternate",RegistryValueKind.String),Value(Update+@"\AU","UseWUServer")],
        "drivers"=>[Value(Update,"ExcludeWUDriversInQualityUpdate")],
        "settings"=>[Value(Explorer,"SettingsPageVisibility",RegistryValueKind.String)],
        _=>throw new ArgumentException("Unknown Windows Update policy")
    };
    static RegistryEdit Set(RegistryEdit edit,int? value)=>value is int v?edit with{Exists=true,Kind=RegistryValueKind.DWord,Value=JsonSerializer.SerializeToElement(v)}:edit with{Exists=false,Value=default};
    static RegistryEdit SetText(RegistryEdit edit,string value)=>value!=null?edit with{Exists=true,Kind=RegistryValueKind.String,Value=JsonSerializer.SerializeToElement(value)}:edit with{Exists=false,Value=default};
    // WU-11: "scheduled:<day>:<hour>", day 0 every day or 1..7 Sunday..Saturday, hour 0..23.
    internal static (int Day,int Hour) Schedule(string choice)
    {
        var parts=choice.Split(':');
        if(parts[0]!="scheduled")throw new ArgumentException("Not a schedule");
        int day=0,hour=3;
        if(parts.Length!=1&&(parts.Length!=3||!int.TryParse(parts[1],out day)||!int.TryParse(parts[2],out hour)||day is <0 or >7||hour is <0 or >23))throw new ArgumentException("A schedule needs a day from 0 to 7 and an hour from 0 to 23");
        return (day,hour);
    }
    internal static string ScheduleText(int day,int hour)=>(day==0?"Every day":"Every "+Days[day])+$" at {hour:00}:00";

    // The values a choice writes. The Settings row keeps every other page of the visibility list.
    internal static RegistryEdit[] Edits(string key,string choice)
    {
        var targets=Targets(key);
        string state=choice.Split(':')[0];
        if(!Find(key).Choices.Any(c=>c.Key==state)||state!=choice&&!(key=="au"&&state=="scheduled"))throw new ArgumentException("Unknown Windows Update policy state");
        switch(key)
        {
            case "au":
                int? never=state is "notify" or "download" or "scheduled"?0:state=="off"?1:null,options=state switch{"notify"=>2,"download"=>3,"scheduled"=>4,_=>null};
                (int Day,int Hour)? schedule=state=="scheduled"?Schedule(choice):null;
                return [Set(targets[0],never),Set(targets[1],options),Set(targets[2],schedule?.Day),Set(targets[3],schedule?.Hour)];
            case "facilitators":
                return state=="disabled"?targets.Select(t=>Set(t,4)).ToArray():[Set(targets[0],2),Set(targets[1],3)];
            case "block":
                bool blocked=state=="blocked";
                return [Set(targets[0],blocked?1:null),SetText(targets[1],blocked?"\" \"":null),SetText(targets[2],blocked?"\" \"":null),SetText(targets[3],blocked?"\" \"":null),Set(targets[4],blocked?1:null)];
            case "drivers":
                return [Set(targets[0],choice switch{"exclude"=>1,"include"=>0,_=>null})];
            default:
                var current=targets[0].Read();
                string list=SetHidden(current.Exists&&current.Value.ValueKind==JsonValueKind.String?current.Value.GetString():"",Page,choice=="hidden");
                return [list.Length==0?targets[0] with{Exists=false,Value=default}:targets[0] with{Exists=true,Kind=RegistryValueKind.String,Value=JsonSerializer.SerializeToElement(list)}];
        }
    }

    internal static WuPolicyState Read(string key,Dictionary<string,MaintenanceUndo> journal)
    {
        var current=Targets(key).Select(t=>t.Read()).ToArray();bool saved=journal?.ContainsKey(IdOf(key))==true;
        if(key=="settings")
        {
            string list=current[0].Exists&&current[0].Value.ValueKind==JsonValueKind.String?current[0].Value.GetString():"";
            return new(key,IsHidden(list,Page)?"hidden":"shown",list.Length>0?"SettingsPageVisibility = "+list:"",saved);
        }
        if(key=="au"&&current[0].Exists&&current[0].Value.ValueKind==JsonValueKind.Number&&current[0].Value.GetInt32()==0&&current[1].Exists&&current[1].Value.ValueKind==JsonValueKind.Number&&current[1].Value.GetInt32()==4)
        {
            // WU-11: Windows takes a missing day as every day and a missing hour as 03:00.
            int day=current[2].Exists&&current[2].Value.ValueKind==JsonValueKind.Number?current[2].Value.GetInt32():0,hour=current[3].Exists&&current[3].Value.ValueKind==JsonValueKind.Number?current[3].Value.GetInt32():3;
            if(day is >=0 and <=7&&hour is >=0 and <=23)return new(key,"scheduled",ScheduleText(day,hour),saved){Day=day,Hour=hour};
        }
        foreach(var choice in Find(key).Choices.Where(c=>c.Key!="scheduled"))
            if(Edits(key,choice.Key).Select((e,i)=>e.Same(current[i])).All(x=>x))return new(key,choice.Key,"",saved);
        return new(key,"custom",string.Join(", ",current.Where(c=>c.Exists).Select(c=>c.Name+" = "+c.Value.GetRawText())),saved);
    }

    // The administrator session's "wu-policy": Id is "<row>=<choice>". The first change saves the original values; choosing
    // another state later keeps that original, so Restore always returns what was there before Pathweft.
    internal static string Apply(string request,string journal=null)
    {
        int split=request?.IndexOf('=')??-1;if(split<1)throw new ArgumentException("A Windows Update policy and state are required");
        string key=request[..split],choice=request[(split+1)..];string id=IdOf(key);
        using var lease=new Maintenance.JournalLease(journal);
        var records=Maintenance.Undo(journal);
        var after=Edits(key,choice);RegistryEdit[] before;string[] security=null;
        if(records.TryGetValue(id,out var saved))
        {
            // A record saved before this row managed more values (Automatic updates before the schedule) keeps its
            // values; the added ones save what they hold now.
            if(saved.After.Length>after.Length||saved.Before.Length!=saved.After.Length||saved.After.Where((x,i)=>x.Identity!=after[i].Identity||!x.Same(x.Read())).Any())
                throw new IOException("This policy changed outside Pathweft since Pathweft last set it. Restore it before choosing another state.");
            before=[..saved.Before,..after.Skip(saved.Before.Length).Select(x=>x.Read())];security=saved.Security;
        }
        else before=after.Select(x=>x.Read()).ToArray();
        // WU-12: the services' keys keep their original permissions in the journal; Restore puts them back exactly.
        if(key=="facilitators")security??=Targets(key).Select(ReadSecurity).ToArray();
        var record=new MaintenanceUndo(id,before,after,Security:security);
        records[id]=record;Maintenance.Save(records,journal);
        foreach(var edit in after)edit.Write();
        if(key=="facilitators")
        {
            bool disabled=choice=="disabled";var targets=Targets(key);
            for(int i=0;i<targets.Length;i++)WriteSecurity(targets[i],security[i],disabled);
            if(disabled&&prefix.Length==0)foreach(string name in Facilitators)StopService(name);
        }
        if(after.Any(x=>!x.Same(x.Read())))throw new IOException("Windows did not retain the policy; the original values remain saved");
        records[id]=record with{Phase="applied"};Maintenance.Save(records,journal);
        return "Policy set. The original values are saved for Restore.";
    }

    // WU-12, as the fork's ConfigSvc: Windows turns these services back on by itself, so a disabled one also denies
    // SYSTEM access to its key. Unlike the fork, the original permissions are saved and put back, never rebuilt.
    static string ReadSecurity(RegistryEdit target)
    {
        using var root=target.Root();
        using var key=root.OpenSubKey(target.Path,RegistryKeyPermissionCheck.ReadSubTree,RegistryRights.ReadPermissions)??throw new IOException("The service "+ServiceName(target)+" is not on this PC");
        return key.GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
    }
    static void WriteSecurity(RegistryEdit target,string original,bool denySystem)
    {
        using var root=target.Root();
        using var key=root.OpenSubKey(target.Path,RegistryKeyPermissionCheck.ReadWriteSubTree,RegistryRights.ReadPermissions|RegistryRights.ChangePermissions)??throw new IOException("The service "+ServiceName(target)+" is not on this PC");
        var acl=new RegistrySecurity();acl.SetSecurityDescriptorSddlForm(original,AccessControlSections.Access);
        if(denySystem)acl.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),RegistryRights.FullControl,AccessControlType.Deny));
        key.SetAccessControl(acl);
    }
    internal static bool SystemDenied(string key)=>Targets(key).Any(target=>
    {
        using var root=target.Root();using var reg=root.OpenSubKey(target.Path,RegistryKeyPermissionCheck.ReadSubTree,RegistryRights.ReadPermissions);
        return reg?.GetAccessControl(AccessControlSections.Access).GetAccessRules(true,false,typeof(SecurityIdentifier)).Cast<RegistryAccessRule>()
            .Any(r=>r.AccessControlType==AccessControlType.Deny&&((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.LocalSystemSid))==true;
    });
    static string ServiceName(RegistryEdit target)=>target.Path[(target.Path.LastIndexOf('\\')+1)..];
    // Restore: the Start values are back; the keys' permissions return to what Pathweft saved.
    internal static void RestoreSecurity(MaintenanceUndo saved)
    {
        if(saved.Security is not {Length:>0})return;
        var targets=Targets(KeyOf(saved.Id)??throw new InvalidDataException("Saved permissions belong to no Windows Update policy"));
        if(targets.Length!=saved.Security.Length)throw new InvalidDataException("Saved permissions differ from this Windows Update policy");
        for(int i=0;i<targets.Length;i++)WriteSecurity(targets[i],saved.Security[i],false);
    }
    static void StopService(string name)
    {
        try
        {
            using var stop=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"sc.exe"),["stop",name]){UseShellExecute=false,CreateNoWindow=true});
            stop?.WaitForExit(30000);
        }
        catch(System.ComponentModel.Win32Exception){/* Disabled takes effect at the next start anyway. */}
    }

    // Windows 11 Home ignores these policies (Core editions).
    internal static (string Edition,int Build,bool Home) Edition()
    {
        using var key=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        string edition=key?.GetValue("EditionID") as string??"";int.TryParse(key?.GetValue("CurrentBuild") as string,out int build);
        return (edition,build,edition.StartsWith("Core",StringComparison.OrdinalIgnoreCase));
    }

    // SettingsPageVisibility is "hide:a;b" or "showonly:a;b" (the fork's SettingsPageVisibilityPolicy).
    internal static bool IsHidden(string value,string page)
    {
        var (showOnly,pages)=Parse(value);bool listed=pages.Contains(page,StringComparer.OrdinalIgnoreCase);
        return showOnly?!listed:listed;
    }
    internal static string SetHidden(string value,string page,bool hidden)
    {
        var (showOnly,pages)=Parse(value);
        if(showOnly)
        {
            if(hidden)pages.RemoveAll(p=>p.Equals(page,StringComparison.OrdinalIgnoreCase));else if(!pages.Contains(page,StringComparer.OrdinalIgnoreCase))pages.Add(page);
            return "showonly:"+string.Join(";",pages);
        }
        if(hidden){if(!pages.Contains(page,StringComparer.OrdinalIgnoreCase))pages.Add(page);}
        else pages.RemoveAll(p=>p.Equals(page,StringComparison.OrdinalIgnoreCase));
        return pages.Count==0?"":"hide:"+string.Join(";",pages);
    }
    static (bool ShowOnly,List<string> Pages) Parse(string value)
    {
        value=value?.Trim()??"";bool showOnly;
        if(value.StartsWith("hide:",StringComparison.OrdinalIgnoreCase)){showOnly=false;value=value[5..];}
        else if(value.StartsWith("showonly:",StringComparison.OrdinalIgnoreCase)){showOnly=true;value=value[9..];}
        else return (false,[]);
        var pages=new List<string>();
        foreach(string entry in value.Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
            if(!pages.Contains(entry,StringComparer.OrdinalIgnoreCase))pages.Add(entry.ToLowerInvariant());
        return (showOnly,pages);
    }

    // The page applies and restores through the administrator session; DEBUG verification runs both in-process on a fixture.
    internal static Func<MaintenanceRequest,CancellationToken,Task<MaintenanceReply>> Elevated{get;private set;}=async(request,cancel)=>
    {
        await using var client=new MaintenanceClient();return await client.Start(request,true,cancel);
    };
#if DEBUG
    // Points every row at a test-owned HKEY_CURRENT_USER key and runs changes in-process; never HKLM.
    internal static IDisposable UseFixture(string keyPath,string journal)
    {
        var (oldHive,oldPrefix,oldElevated,oldJournal)=(hive,prefix,Elevated,WindowsUpdatePolicies.journal);
        hive="HKEY_CURRENT_USER";prefix=keyPath;WindowsUpdatePolicies.journal=journal;
        Elevated=(request,_)=>
        {
            if(request.Action=="wu-policy")return Task.FromResult(new MaintenanceReply(true,Apply(request.Id,journal)));
            Maintenance.RestoreRegistry(request.Id,journal);return Task.FromResult(new MaintenanceReply(true,"Original settings restored."));
        };
        return new Restore(()=>{hive=oldHive;prefix=oldPrefix;Elevated=oldElevated;WindowsUpdatePolicies.journal=oldJournal;});
    }
    sealed class Restore(Action undo):IDisposable{public void Dispose()=>undo();}
#endif
}
