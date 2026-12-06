using System.IO;

namespace FileExplorer;

// NET-25: the GlassWire migration plan under the owner's rule: "The golden rule is
// to not loose any service availability [...] everything else should remain with
// the same behavior as now". For every program, direction and network profile that
// GlassWire's rules touch, the effective outcome with and without GlassWire's rules
// is compared; where removing them would change it, a Pathweft rule with the same
// program, direction, action and profiles keeps it. Everything else is dropped
// (no effect) or left in place (rules limited to ports, addresses or services).
// After the move the same outcomes are recomputed from the live rules.
internal sealed record MigrationCreate(string Path,string Dir,string Action,int Profiles,string Reason);

internal sealed class MigrationPlan
{
    public string[] Removes=[];
    public MigrationCreate[] Creates=[];
    public FirewallRule[] Left=[];
    public int GlassWire,Missing,Disabled,Redundant;
    public Dictionary<(string Key,string Dir,int Bit),string> Before=new();
    public int KeptBlocks=>Creates.Count(c=>c.Action=="block");
    public int KeptAllows=>Creates.Count(c=>c.Action=="allow");

    public string Summary()
    {
        string N(int n,string one,string many)=>$"{n:N0} {(n==1?one:many)}";
        if(GlassWire==0)return "No GlassWire rules in Windows Firewall.";
        return $"GlassWire has {N(GlassWire,"rule","rules")}. Moving them removes {N(Removes.Length,"rule","rules")} and keeps their effect with {N(KeptBlocks,"Pathweft block rule","Pathweft block rules")} and {N(KeptAllows,"Pathweft allow rule","Pathweft allow rules")}."
            +$" Dropped because they change nothing: {N(Missing,"rule","rules")} for programs no longer on disk, {N(Disabled,"disabled rule","disabled rules")}, {N(Redundant,"rule","rules")} the Windows defaults or other rules already decide."
            +(Left.Length>0?$" Left in place: {N(Left.Length,"rule","rules")} limited to ports, addresses, services or interfaces, or set by Group Policy.":"");
    }

    public string Details()
    {
        var lines=new List<string>();
        foreach(var c in Creates.OrderBy(c=>c.Action).ThenBy(c=>Path.GetFileName(c.Path),StringComparer.OrdinalIgnoreCase))
            lines.Add($"Kept as Pathweft {c.Action}: {Path.GetFileName(c.Path)} {(c.Dir=="in"?"incoming":"outgoing")} ({FirewallState.ProfileText(c.Profiles)}) - {c.Reason}. {c.Path}");
        foreach(var r in Left)lines.Add($"Left in place: \"{r.Name}\" {(r.Dir=="in"?"incoming":"outgoing")} {(r.Block?"block":"allow")}{(r.Locked?" (Group Policy)":"")}");
        return string.Join("\n",lines);
    }
}

internal static class FirewallMigration
{
    static readonly int[] Bits=[FirewallRule.Domain,FirewallRule.Private,FirewallRule.Public];

    public static bool IsGlassWire(FirewallRule rule)=>rule.Group.Equals("GlassWire",StringComparison.OrdinalIgnoreCase);

    // The rules that apply to one program and direction: its own and program-less ones, except those limited to an
    // app container (NET-55: a Store app's rule is not a rule for every program).
    sealed class Index
    {
        readonly Dictionary<(string,string),List<FirewallRule>> byKey=new();
        readonly Dictionary<string,List<FirewallRule>> anyProgram=new(){["in"]=[],["out"]=[]};
        public Index(IEnumerable<FirewallRule> rules)
        {
            foreach(var r in rules.Where(r=>r.Enabled))
            {
                if(r.Key.Length==0){if(!r.AppScoped)anyProgram[r.Dir].Add(r);continue;}
                if(!byKey.TryGetValue((r.Key,r.Dir),out var list))byKey[(r.Key,r.Dir)]=list=[];
                list.Add(r);
            }
        }
        public IEnumerable<FirewallRule> For(string key,string dir)=>(byKey.TryGetValue((key,dir),out var list)?list:[]).Concat(anyProgram[dir]);
    }

    // A block with any scope wins; else an allow with any scope; else the default.
    // A default block with a narrower allow is "partly allowed".
    static string Outcome(IEnumerable<FirewallRule> rules,int bit,bool defaultBlock)
    {
        bool block=false,allow=false,part=false;
        foreach(var r in rules)
        {
            if((r.ProfileMask&bit)==0)continue;
            if(r.Block){if(r.AnyScope)block=true;}
            else if(r.AnyScope)allow=true;else part=true;
        }
        return block?"blocked":allow?"allowed":!defaultBlock?"allowed":part?"partly allowed":"blocked";
    }

    static bool DefaultBlock(FirewallState state,string dir,int bit)=>((dir=="in"?state.DefaultBlockIn:state.DefaultBlockOut)&bit)!=0;

    public static MigrationPlan Plan(FirewallState state)
    {
        var glassWire=state.Rules.Where(IsGlassWire).ToArray();
        var removable=glassWire.Where(r=>r.AnyScope&&!r.Locked&&r.Key.Length>0).ToArray();
        var removing=new HashSet<FirewallRule>(removable,ReferenceEqualityComparer.Instance);
        var existing=new Dictionary<string,bool>();
        bool Present(string key)=>existing.TryGetValue(key,out var e)?e:existing[key]=FirewallState.Exists(key);
        var all=new Index(state.Rules);var rest=new Index(state.Rules.Where(r=>!removing.Contains(r)));
        var plan=new MigrationPlan{GlassWire=glassWire.Length,Left=glassWire.Where(r=>!removing.Contains(r)).ToArray(),Removes=removable.Select(r=>r.Name).Distinct(StringComparer.Ordinal).ToArray()};
        var effective=new HashSet<FirewallRule>(ReferenceEqualityComparer.Instance);
        var keep=new Dictionary<(string Program,string Dir,string Action),(int Mask,string Reason)>();
        foreach(var group in removable.Where(r=>r.Enabled&&Present(r.Key)).GroupBy(r=>(r.Key,r.Dir)))
        {
            var (key,dir)=group.Key;
            foreach(int bit in Bits)
            {
                string before=Outcome(all.For(key,dir),bit,DefaultBlock(state,dir,bit)),after=Outcome(rest.For(key,dir),bit,DefaultBlock(state,dir,bit));
                plan.Before[(key,dir,bit)]=before;
                if(before==after)continue;
                bool block=before=="blocked";
                var source=group.FirstOrDefault(r=>r.Block==block&&(r.ProfileMask&bit)!=0);
                if(source==null)continue;
                effective.Add(source);
                string reason=!block?"no other rule allows it and Windows blocks incoming traffic by default"
                    :rest.For(key,dir).Any(r=>!r.Block&&(r.ProfileMask&bit)!=0)?"GlassWire's block overrides another rule that allows it"
                    :"the Windows default would allow it";
                var k=(source.Program,dir,block?"block":"allow");
                keep[k]=keep.TryGetValue(k,out var v)?(v.Mask|bit,v.Reason):(bit,reason);
            }
        }
        plan.Creates=keep.Select(x=>new MigrationCreate(x.Key.Program,x.Key.Dir,x.Key.Action,x.Value.Mask,x.Value.Reason)).ToArray();
        plan.Disabled=removable.Count(r=>!r.Enabled);
        plan.Missing=removable.Count(r=>r.Enabled&&!Present(r.Key));
        plan.Redundant=removable.Count(r=>r.Enabled&&Present(r.Key)&&!effective.Contains(r));
        return plan;
    }

    /// <summary>Recomputes every outcome the plan recorded from the rules now; lists the ones that changed.</summary>
    public static (string[] Differences,int Remaining) Verify(MigrationPlan plan,FirewallState now)
    {
        var index=new Index(now.Rules);
        var differences=new List<string>();
        foreach(var ((key,dir,bit),before) in plan.Before)
        {
            string after=Outcome(index.For(key,dir),bit,DefaultBlock(now,dir,bit));
            if(after!=before)differences.Add($"{Path.GetFileName(key)} {(dir=="in"?"incoming":"outgoing")} on {FirewallState.ProfileText(bit)}: {before} before, {after} now");
        }
        var removes=new HashSet<string>(plan.Removes,StringComparer.Ordinal);
        int remaining=now.Rules.Count(r=>IsGlassWire(r)&&removes.Contains(r.Name));
        return([..differences],remaining);
    }
}
