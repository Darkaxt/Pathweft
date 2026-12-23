using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FileExplorer;

// NET-22: Protect's optimizer reads every Windows Firewall rule, read-only, so the
// table shows each app's effective state (any enabled block rule, not only
// Pathweft's) and the Rules report names duplicates, rules for missing programs,
// allow rules a block overrides, Group Policy rules and stale Pathweft rules.
// Pathweft changes only its own rules; other rules change only through the
// owner-started GlassWire migration (NET-23, NET-25, FirewallMigration.cs).
// AnyScope: any protocol, port, address, interface and no service (NET-25), and no list of authorized users (NET-55).
// AppScoped: limited to an app container (a package or its owner, NET-55): a program-less rule then applies to that
// app only, not to every program.
public sealed record FirewallRule(string Name,string Group,string Program,string Dir,bool Block,bool Enabled,int Profiles,bool Locked,bool AnyScope=true,bool AppScoped=false)
{
    public const int Domain=1,Private=2,Public=4,All=7;
    public bool Pathweft=>Name.StartsWith("Pathweft Protect ",StringComparison.Ordinal);
    public string Key=>FirewallState.ProgramKey(Program);
    public int ProfileMask=>Profiles==0||(Profiles&All)==All?All:Profiles&All;
}

internal sealed class FirewallState
{
    public FirewallRule[] Rules{get;init;}=[];
    public int CurrentProfiles{get;init;}=FirewallRule.All;
    /// <summary>PC-25: profiles where Windows Firewall is enabled; null when unknown.</summary>
    public int? EnabledProfiles{get;init;}=FirewallRule.All;
    /// <summary>PC-25: name of another program or policy managing the firewall, when detected.</summary>
    public string ManagedBy{get;init;}
    /// <summary>Profiles whose default action blocks incoming or outgoing traffic.</summary>
    public int DefaultBlockIn{get;init;}=FirewallRule.All;
    public int DefaultBlockOut{get;init;}
    /// <summary>PC-25: profiles whose default action could be read (unknown defaults never count as blocking).</summary>
    public int DefaultInKnown{get;init;}=FirewallRule.All;
    public int DefaultOutKnown{get;init;}=FirewallRule.All;
    public string Error{get;init;}
    public string EnforcementNotice=>FirewallEnforcement.Notice(CurrentProfiles,EnabledProfiles,ManagedBy);
    public bool EnforcementActive=>EnforcementNotice==null;
    /// <summary>Reads the rules; the network scenario substitutes fixed rules.</summary>
    internal static Func<FirewallState> Source=Read;
    /// <summary>Whether a program file is there (NET-60, Present); the network scenario substitutes it.</summary>
    internal static Func<string,bool> Exists=Present;
    /// <summary>The file probe and the drive or share probe behind Present; the network scenario substitutes them.</summary>
    internal static Func<string,FileAttributes> Attributes=File.GetAttributes;
    internal static Func<string,bool> RootAvailable=Directory.Exists;

    /// <summary>NET-60 (found by the Network Index service thread): a program counts as gone only when Windows reports it
    /// not found on a drive or share that is there. A file Windows refuses to show (another account's profile), a drive
    /// or share that is unplugged or offline, or any other read error counts as present, so its rules are kept.</summary>
    public static bool Present(string path)
    {
        try{Attributes(path);return true;}
        catch(Exception e)when(e is FileNotFoundException or DirectoryNotFoundException)
        {
            string root;
            try{root=Path.GetPathRoot(path);}catch(ArgumentException){return false;}
            return !string.IsNullOrEmpty(root)&&!RootAvailable(root);
        }
        catch(ArgumentException){return false;}
        catch(Exception e)when(e is UnauthorizedAccessException or IOException or NotSupportedException or System.Security.SecurityException){return true;}
    }

    public static string ProgramKey(string program)
    {
        if(string.IsNullOrWhiteSpace(program))return "";
        string p=Environment.ExpandEnvironmentVariables(program.Trim().Trim('"'));
        return p.Replace('/','\\').ToLowerInvariant();
    }

    public static string ProfileText(int mask)
    {
        mask=mask==0?FirewallRule.All:mask&FirewallRule.All;
        if(mask==FirewallRule.All)return "all networks";
        var names=new List<string>();
        if((mask&FirewallRule.Domain)!=0)names.Add("Domain");
        if((mask&FirewallRule.Private)!=0)names.Add("Private");
        if((mask&FirewallRule.Public)!=0)names.Add("Public");
        return string.Join(", ",names);
    }

    static FirewallState Read()
    {
        var rules=new List<FirewallRule>();int current=FirewallRule.All;
        int? enabledProfiles=null;string managedBy=null;
        object policy=null;
        try
        {
            policy=Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2",true));
            dynamic p=policy;
            current=(int)p.CurrentProfileTypes;
            int enabled=0;
            foreach(int bit in new[]{FirewallRule.Domain,FirewallRule.Private,FirewallRule.Public})
                if((bool)p.FirewallEnabled[bit])enabled|=bit;
            enabledProfiles=enabled;
            try
            {
                // NET_FW_MODIFY_STATE_GP_OVERRIDE (1): Group Policy controls the firewall.
                if((int)p.LocalPolicyModifyState==1)managedBy="Group Policy";
            }
            catch(Exception error)when(error is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){}
            foreach(dynamic r in p.Rules)
            {
                bool any=(int)r.Protocol==256&&AnyText((string)r.LocalPorts)&&AnyText((string)r.RemotePorts)&&AnyText((string)r.LocalAddresses)&&AnyText((string)r.RemoteAddresses)
                    &&string.IsNullOrEmpty((string)r.serviceName)&&((string)r.InterfaceTypes is null or "" or "All")&&!(bool)r.EdgeTraversal;
                // NET-55: the app-container and user conditions (INetFwRule3)
                string package=null,owner=null,users=null;
                try{package=(string)r.LocalAppPackageId;owner=(string)r.LocalUserOwner;users=(string)r.LocalUserAuthorizedList;}
                catch(Exception error)when(error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){}
                any&=string.IsNullOrEmpty(users);
                rules.Add(new FirewallRule((string)r.Name??"",(string)r.Grouping??"",(string)r.ApplicationName??"",(int)r.Direction==1?"in":"out",(int)r.Action==0,(bool)r.Enabled,(int)r.Profiles,false,any,
                    !string.IsNullOrEmpty(package)||!string.IsNullOrEmpty(owner)));
                object item=r;if(Marshal.IsComObject(item))Marshal.ReleaseComObject(item);
            }
        }
        catch(Exception error)when(error is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or TypeLoadException or UnauthorizedAccessException)
        {
            return new FirewallState{Rules=[..rules],CurrentProfiles=current,EnabledProfiles=null,Error="Windows Firewall rules could not be read: "+error.Message};
        }
        finally{if(policy!=null&&Marshal.IsComObject(policy))Marshal.FinalReleaseComObject(policy);}
        // PC-25: if Windows Firewall is not enabled on all current profiles, check Security Center for a third-party firewall.
        if(managedBy==null&&(enabledProfiles is not {} ep||(ep&current)!=current))
            managedBy=FirewallEnforcement.ReadThirdPartyFirewall();
        // Group Policy rules: locked, Pathweft cannot change them.
        try
        {
            using var key=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\WindowsFirewall\FirewallRules");
            foreach(string name in key?.GetValueNames()??[])
                if(key.GetValue(name) is string text&&ParsePolicy(text) is {} gpo)
                {
                    int same=rules.FindIndex(r=>r.Name==gpo.Name&&r.Dir==gpo.Dir&&r.Key==gpo.Key&&r.Block==gpo.Block);
                    if(same>=0)rules[same]=rules[same] with{Locked=true};else rules.Add(gpo);
                }
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        var (blockIn,blockOut,inKnown,outKnown)=Defaults();
        return new FirewallState{Rules=[..rules],CurrentProfiles=current,EnabledProfiles=enabledProfiles,ManagedBy=managedBy,DefaultBlockIn=blockIn,DefaultBlockOut=blockOut,DefaultInKnown=inKnown,DefaultOutKnown=outKnown};
    }

    static bool AnyText(string text)=>string.IsNullOrEmpty(text)||text=="*";

    static int? PolicyValue(string path,string name)
    {
        try{using var key=Registry.LocalMachine.OpenSubKey(path);return key?.GetValue(name) is int v?v:null;}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException){return null;}
    }

    // Default actions per profile (1 = block), local policy overridden by Group Policy.
    // PC-25: record which profiles had readable defaults; unreadable defaults stay unknown.
    static (int In,int Out,int InKnown,int OutKnown) Defaults()
    {
        int blockIn=0,blockOut=0,inKnown=0,outKnown=0;
        (string Local,string Policy,int Bit)[] profiles=[("DomainProfile","DomainProfile",FirewallRule.Domain),("StandardProfile","PrivateProfile",FirewallRule.Private),("PublicProfile","PublicProfile",FirewallRule.Public)];
        foreach(var (local,policy,bit) in profiles)
        {
            string l=@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\"+local,g=@"SOFTWARE\Policies\Microsoft\WindowsFirewall\"+policy;
            int? inVal=PolicyValue(g,"DefaultInboundAction")??PolicyValue(l,"DefaultInboundAction");
            int? outVal=PolicyValue(g,"DefaultOutboundAction")??PolicyValue(l,"DefaultOutboundAction");
            if(inVal is {} iv){inKnown|=bit;if(iv==1)blockIn|=bit;}
            if(outVal is {} ov){outKnown|=bit;if(ov==1)blockOut|=bit;}
        }
        return(blockIn,blockOut,inKnown,outKnown);
    }

    // "v2.30|Action=Block|Active=TRUE|Dir=Out|Profile=Public|App=C:\x.exe|Name=...|"
    internal static FirewallRule ParsePolicy(string text)
    {
        string action=null,dir=null,app="",name="",group="";bool active=true,any=true,appScoped=false;int profiles=0;
        foreach(var part in text.Split('|'))
        {
            int eq=part.IndexOf('=');if(eq<=0)continue;
            string k=part[..eq],v=part[(eq+1)..];
            switch(k)
            {
                case "Action":action=v;break;
                case "Active":active=!v.Equals("FALSE",StringComparison.OrdinalIgnoreCase);break;
                case "Dir":dir=v;break;
                case "App":app=v;break;
                case "Name":name=v;break;
                case "EmbedCtxt":group=v;break;
                case "Profile":profiles|=v switch{"Domain"=>FirewallRule.Domain,"Private"=>FirewallRule.Private,"Public"=>FirewallRule.Public,_=>0};break;
                case "Protocol" or "LA4" or "LA6" or "RA4" or "RA6" or "Svc" or "IF" or "IFType" or "Edge" or "LUAuth":any=false;break;
                case "AppPkgId" or "LUOwn":appScoped=true;break;
                default:if(k.StartsWith("LPort",StringComparison.Ordinal)||k.StartsWith("RPort",StringComparison.Ordinal))any=false;break;
            }
        }
        if(action==null||dir==null)return null;
        return new FirewallRule(name,group,app,dir.Equals("In",StringComparison.OrdinalIgnoreCase)?"in":"out",action.Equals("Block",StringComparison.OrdinalIgnoreCase),active,profiles==0?FirewallRule.All:profiles,true,any,appScoped);
    }

    /// <summary>Enabled block rules for a program and direction, other than Pathweft's own.</summary>
    public FirewallRule[] ForeignBlocks(string program,string dir)
    {
        string key=ProgramKey(program);
        return key.Length==0?[]:Rules.Where(r=>r.Enabled&&r.Block&&!r.Pathweft&&r.Dir==dir&&r.Key==key).ToArray();
    }

    /// <summary>NET-37 / PC-25: whether Windows Firewall's default action blocks the program on the current network:
    /// Windows Firewall must be active, the default must be known to block that direction there, and no enabled allow rule names the program.</summary>
    public bool DefaultBlocks(string program,string dir)
    {
        if(!EnforcementActive)return false;
        string key=ProgramKey(program);
        int known=dir=="in"?DefaultInKnown:DefaultOutKnown;
        int mask=(dir=="in"?DefaultBlockIn:DefaultBlockOut)&CurrentProfiles&known;
        return key.Length>0&&mask!=0&&!Rules.Any(r=>r.Enabled&&!r.Block&&r.Dir==dir&&(r.Key==key||r.Key.Length==0&&r.AnyScope&&!r.AppScoped)&&(r.ProfileMask&mask)!=0);
    }

    public static string GroupOf(FirewallRule rule)
    {
        if(rule.Pathweft)return "Pathweft";
        if(rule.Name.Contains("GlassWire",StringComparison.OrdinalIgnoreCase)||rule.Group.Contains("GlassWire",StringComparison.OrdinalIgnoreCase))return "GlassWire";
        if(rule.Group.StartsWith('@'))return "Windows";
        return rule.Group.Length>0?rule.Group:"Other (no group)";
    }

    /// <summary>The Rules report: counts only, computed from the rules read.</summary>
    public FirewallReport Report()
    {
        var enabled=Rules.Where(r=>r.Enabled).ToArray();
        var programs=enabled.Where(r=>r.Key.Length>0&&r.Key!="system"&&Path.IsPathRooted(r.Key)).ToArray();
        var duplicates=programs.GroupBy(r=>(r.Key,r.Dir,r.Block)).Where(g=>g.Count()>1).ToArray();
        var shadowed=programs.GroupBy(r=>(r.Key,r.Dir)).Count(g=>g.Any(r=>r.Block)&&g.Any(r=>!r.Block));
        var existing=new Dictionary<string,bool>();
        bool Present(string key)=>existing.TryGetValue(key,out var e)?e:existing[key]=Exists(key);
        return new FirewallReport
        {
            Total=Rules.Length,Enabled=enabled.Length,Blocks=enabled.Count(r=>r.Block),Allows=enabled.Count(r=>!r.Block),Locked=Rules.Count(r=>r.Locked),
            Groups=Rules.GroupBy(GroupOf).Select(g=>(g.Key,g.Count(),g.Count(r=>r.Enabled&&r.Block))).OrderByDescending(g=>g.Item2).ToArray(),
            DuplicateSets=duplicates.Length,DuplicateRules=duplicates.Sum(g=>g.Count()),
            MissingPrograms=programs.Count(r=>!Present(r.Key)),Shadowed=shadowed,
        };
    }
}

internal sealed class FirewallReport
{
    public int Total,Enabled,Blocks,Allows,Locked,DuplicateSets,DuplicateRules,MissingPrograms,Shadowed;
    public (string Group,int Rules,int Blocks)[] Groups=[];
}
