using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FileExplorer;

// NET-22: Protect's optimizer reads every Windows Firewall rule, read-only, so the
// table shows each app's effective state (any enabled block rule, not only
// Pathweft's) and the Rules report names duplicates, rules for missing programs,
// allow rules a block overrides, Group Policy rules and stale Pathweft rules.
// Pathweft changes only its own rules; it never edits or removes other rules.
internal sealed record FirewallRule(string Name,string Group,string Program,string Dir,bool Block,bool Enabled,int Profiles,bool Locked)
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
    public string Error{get;init;}
    /// <summary>Reads the rules; the network scenario substitutes fixed rules.</summary>
    internal static Func<FirewallState> Source=Read;
    /// <summary>Whether a program file exists; files other users' profiles hide count as missing.</summary>
    internal static Func<string,bool> Exists=File.Exists;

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
        object policy=null;
        try
        {
            policy=Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2",true));
            dynamic p=policy;
            current=(int)p.CurrentProfileTypes;
            foreach(dynamic r in p.Rules)
            {
                rules.Add(new FirewallRule((string)r.Name??"",(string)r.Grouping??"",(string)r.ApplicationName??"",(int)r.Direction==1?"in":"out",(int)r.Action==0,(bool)r.Enabled,(int)r.Profiles,false));
                object item=r;if(Marshal.IsComObject(item))Marshal.ReleaseComObject(item);
            }
        }
        catch(Exception error)when(error is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or TypeLoadException or UnauthorizedAccessException)
        {
            return new FirewallState{Rules=[..rules],CurrentProfiles=current,Error="Windows Firewall rules could not be read: "+error.Message};
        }
        finally{if(policy!=null&&Marshal.IsComObject(policy))Marshal.FinalReleaseComObject(policy);}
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
        return new FirewallState{Rules=[..rules],CurrentProfiles=current};
    }

    // "v2.30|Action=Block|Active=TRUE|Dir=Out|Profile=Public|App=C:\x.exe|Name=...|"
    internal static FirewallRule ParsePolicy(string text)
    {
        string action=null,dir=null,app="",name="",group="";bool active=true;int profiles=0;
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
            }
        }
        if(action==null||dir==null)return null;
        return new FirewallRule(name,group,app,dir.Equals("In",StringComparison.OrdinalIgnoreCase)?"in":"out",action.Equals("Block",StringComparison.OrdinalIgnoreCase),active,profiles==0?FirewallRule.All:profiles,true);
    }

    /// <summary>Enabled block rules for a program and direction, other than Pathweft's own.</summary>
    public FirewallRule[] ForeignBlocks(string program,string dir)
    {
        string key=ProgramKey(program);
        return key.Length==0?[]:Rules.Where(r=>r.Enabled&&r.Block&&!r.Pathweft&&r.Dir==dir&&r.Key==key).ToArray();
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
    public string Text(int stale)
    {
        string N(int n,string one,string many)=>$"{n:N0} {(n==1?one:many)}";
        var lines=new List<string>
        {
            $"Windows Firewall: {N(Total,"rule","rules")}, {Enabled:N0} enabled ({Blocks:N0} block, {Allows:N0} allow).",
            "By owner: "+string.Join(" · ",Groups.Take(6).Select(g=>$"{g.Group} {g.Rules:N0} ({g.Blocks:N0} blocking)"))+(Groups.Length>6?$" · {Groups.Length-6} more groups":"")+".",
            $"Duplicates: {N(DuplicateSets,"set","sets")} of enabled rules for the same program, direction and action ({N(DuplicateRules,"rule","rules")}).",
            $"Programs missing or unreadable: {N(MissingPrograms,"enabled rule names","enabled rules name")} a program file that is not there for you.",
            $"Allow rules overridden: {N(Shadowed,"program and direction has","programs and directions have")} both an allow and a block rule; the block wins.",
            $"Group Policy: {N(Locked,"rule is","rules are")} set by policy and locked.",
            stale>0?$"Stale Pathweft rules: {N(stale,"rule names","rules name")} a program that is no longer there; Remove stale rules deletes them.":"Stale Pathweft rules: none.",
            "Pathweft changes only its own rules. Rules of Windows, GlassWire or other programs are reported here and changed in Windows Defender Firewall."
        };
        return string.Join("\n",lines);
    }
}
