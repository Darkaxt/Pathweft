using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace FileExplorer;

// MCP-10: Control D read tools (the decisions Pathweft collected, CTRLD-02/03, and a domain's rule read from Control D);
// MCP-11: the write tools for a Control D rule and Pathweft's own firewall block of an app. A write never happens
// without the owner's Apply in Pathweft's review window (McpReview); the saved Control D token stays inside Pathweft.
internal static partial class McpTools
{
    static readonly string[] Decisions=["blocked","allowed","redirected","failed"];

    static ControlDStore ControlDData()=>ControlDStore.OpenExisting()??throw new InvalidOperationException("Pathweft has no Control D data yet: turn Control D on in Settings › Services › Control D and save a token.");

    static string Iso(long unixMs)=>DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToString("O",CultureInfo.InvariantCulture);
    static string IsoSeconds(long unix)=>DateTimeOffset.FromUnixTimeSeconds(unix).ToString("O",CultureInfo.InvariantCulture);

    // An endpoint given by id or name, as Control D lists it; null keeps all endpoints (reads) or the main one (rules).
    static string Endpoint(Arguments arguments,bool main)
    {
        var account=ControlDCollector.CachedAccount();
        string given=arguments.Text("endpoint",max:200);
        if(given==null)
        {
            if(!main)return null;
            return ControlDCollector.MainEndpoint(account)??throw new InvalidOperationException("Pathweft has not read the Control D account yet: press Check in Settings › Services › Control D.");
        }
        if(account==null)return given;
        return account.Endpoints.FirstOrDefault(e=>e.Id==given)?.Id??account.Endpoints.FirstOrDefault(e=>string.Equals(e.Name,given,StringComparison.OrdinalIgnoreCase))?.Id
            ??throw new ArgumentException("Unknown endpoint; the account has "+string.Join(", ",account.Endpoints.Select(e=>e.Name)));
    }

    static string Domain(Arguments arguments,bool required)
    {
        string domain=arguments.Text("domain",required,253)?.Trim().TrimEnd('.').ToLowerInvariant();
        if(domain!=null&&!ControlDApi.ValidHost(domain))throw new ArgumentException("domain must be a domain name such as example.com");
        return domain;
    }

    static object ControlDStatus()
    {
        var account=ControlDCollector.CachedAccount();var (collected,error,retry,pending)=ControlDCollector.State();
        (long From,long To)? span=null;
        try{using var store=ControlDStore.OpenExisting();span=store?.Span();}
        catch(Exception failure)when(failure is SqliteException or IOException){error??=failure.Message;}
        return new
        {
            status="Pathweft's Control D integration: whether it is on, whether a token is saved (never the token), whether Control D refused a change because the token can only read, the account's endpoints, and the activity log Pathweft keeps.",
            on=Settings.ControlD,token_saved=ControlDApi.HasToken,write_token_needed=ControlDChanges.WriteNeeded(),
            endpoints=account?.Endpoints.Select(e=>new{id=e.Id,name=e.Name}).ToArray()??[],main_endpoint=ControlDCollector.MainEndpoint(account),
            kept_days=Settings.ControlDDays,collected=collected?.ToString("O",CultureInfo.InvariantCulture),error,retry=retry?.ToString("O",CultureInfo.InvariantCulture),windows_pending=pending,
            log_from=span is {} s?Iso(s.From):null,log_to=span is {} t?Iso(t.To):null
        };
    }

    static object[] ControlDGaps(ControlDStore store,string endpoint,long from,long to)=>
        store.Gaps(endpoint,from,to).Select(g=>(object)new{from=IsoSeconds(g.Start),to=IsoSeconds(g.End)}).ToArray();

    static object ControlDDecisions(Arguments arguments,int offset,int limit)
    {
        var (from,to)=NetworkRange(arguments);string endpoint=Endpoint(arguments,false),domain=Domain(arguments,false);
        string decision=arguments.Text("decision",max:20);
        if(decision!=null&&!Decisions.Contains(decision))throw new ArgumentException("decision must be one of "+string.Join(", ",Decisions));
        using var store=ControlDData();
        var (rows,total)=store.Page(endpoint,from*1000,to*1000,domain,decision==null?null:Array.IndexOf(Decisions,decision),offset,limit);
        var names=ControlDCollector.CachedAccount()?.Endpoints.ToDictionary(e=>e.Id,e=>e.Name)??new();
        var page=new Page("Control D's decisions for DNS queries, as Pathweft collected them from Control D's activity log, newest first. decision is blocked, allowed, redirected (spoofed or redirected) or failed; trigger says what decided it (a custom rule, a filter, a service, the default). gaps are periods whose log Pathweft could not read; decisions in them are unknown, not absent.",
            rows.Select(r=>(object)new{time=Iso(r.At),endpoint=r.Endpoint,endpoint_name=names.GetValueOrDefault(r.Endpoint),domain=r.Domain,type=r.Type,decision=Decisions[ControlDStore.Class(r.Action)],
                trigger=r.Trigger,value=r.Value,country=r.Country,answers=r.Answers,profile=r.Profile}).ToArray(),total,offset,limit);
        return new{status=page.Status,from=IsoSeconds(from),to=IsoSeconds(to),gaps=ControlDGaps(store,endpoint,from,to),rows=page.Rows,total=page.Total,offset=page.Offset,limit=page.Limit,returned=page.Returned,has_more=page.HasMore,next_offset=page.NextOffset};
    }

    static object ControlDSummary(Arguments arguments)
    {
        var (from,to)=NetworkRange(arguments);string endpoint=Endpoint(arguments,false);
        using var store=ControlDData();
        var counts=store.Counts(endpoint,from*1000,to*1000);
        return new
        {
            status="Control D's decisions over the range: counts per decision and the 20 domains asked most often in each. gaps are periods whose log Pathweft could not read.",
            from=IsoSeconds(from),to=IsoSeconds(to),endpoint,
            counts=Decisions.Select((d,i)=>new{decision=d,count=counts[i]}).ToArray(),
            top=Decisions.Select((d,i)=>new{decision=d,domains=store.TopDomains(endpoint,from*1000,to*1000,i,20).Select(x=>new{domain=x.Domain,count=x.Count}).ToArray()}).ToArray(),
            gaps=ControlDGaps(store,endpoint,from,to)
        };
    }

    static object Rule(ControlDRule rule,ControlDFolder[] folders)=>rule==null?null:new
    {
        state=ControlDChanges.State(rule).Text,action=rule.Do switch{0=>"block",1=>"allow",2=>"spoof",3=>"redirect",_=>"other"},enabled=rule.Status!=0,
        folder=rule.Group is {} g?folders.FirstOrDefault(f=>f.Id==g)?.Name??$"Folder {g}":null,comment=string.IsNullOrEmpty(rule.Comment)?null:rule.Comment
    };

    static async Task<ControlDReview> ControlDReviewOf(string endpoint,string domain,CancellationToken cancel)
    {
        try{return await ControlDChanges.Review(endpoint,domain,cancel);}
        catch(ControlDException error){throw new InvalidOperationException("Control D could not be read: "+error.Message);}
    }

    static async Task<object> ControlDRuleOf(Arguments arguments,CancellationToken cancel)
    {
        var review=await ControlDReviewOf(Endpoint(arguments,true),Domain(arguments,true),cancel);
        return new
        {
            status="The domain's custom rule in the Control D profile the endpoint uses, read from Control D now with the token saved in Pathweft. rule is null when the profile has none.",
            domain=review.Host,endpoint=review.Endpoint,profile=review.ProfileName,profile_endpoints=review.Endpoints,
            rule=Rule(review.Current,review.Folders),folders=review.Folders.Select(f=>f.Name).ToArray()
        };
    }

    // The review window answered nothing: closed by the owner, after McpReview.Wait, or the request was cancelled.
    static string Unanswered(bool timedOut,CancellationToken cancel)=>timedOut?$"No answer within {McpReview.Wait.TotalMinutes:0} minutes; the review closed and nothing changed."
        :cancel.IsCancellationRequested?"The request was cancelled; the review closed and nothing changed.":"The owner closed the review without applying; nothing changed.";

    static async Task<object> SetControlDRule(Arguments arguments,CancellationToken cancel)
    {
        string domain=Domain(arguments,true),action=arguments.Text("action",true,10);
        if(action is not ("block" or "allow" or "remove"))throw new ArgumentException("action must be block, allow or remove");
        bool details=arguments.Has("enabled")||arguments.Has("folder")||arguments.Has("comment");
        if(action=="remove"&&details)throw new ArgumentException("enabled, folder and comment apply to block and allow only");
        string comment=arguments.Text("comment",max:64)?.Trim(),folderName=arguments.Text("folder",max:200)?.Trim();
        string endpoint=Endpoint(arguments,true);
        if(!ControlDApi.HasToken)return McpReview.Answer("Write token needed","No Control D token is saved in Pathweft. The owner saves a Write token in Settings › Services › Control D.",null,null);
        if(ControlDChanges.WriteNeeded())return McpReview.Answer("Write token needed","Control D refused an earlier change because the saved token can only read. The owner saves a Write token in Settings › Services › Control D.",null,null);
        var review=await ControlDReviewOf(endpoint,domain,cancel);
        var current=review.Current;
        int? group=current?.Group;
        if(folderName!=null)
            group=folderName.Length==0?null:review.Folders.FirstOrDefault(f=>string.Equals(f.Name,folderName,StringComparison.OrdinalIgnoreCase))?.Id
                ??throw new ArgumentException("Unknown folder; the profile has "+(review.Folders.Length==0?"no folders":string.Join(", ",review.Folders.Select(f=>f.Name))));
        int does=action=="allow"?1:0;
        var proposed=action=="remove"?null:new ControlDRule(review.Host,does,arguments.Has("enabled")?(arguments.Flag("enabled")?1:0):1,group,comment??current?.Comment??"");
        string kind=action=="remove"?"remove":details?"edit":action;
        var before=Rule(current,review.Folders);
        var shown=new{domain=review.Host,endpoint=review.Endpoint,profile=review.ProfileName,profile_endpoints=review.Endpoints,before,proposed=Rule(proposed,review.Folders)};
        if(current is {Do:2 or 3})return McpReview.Answer("Not applied","This rule spoofs or redirects; Pathweft changes only Block and Allow rules.",shown,before);
        if(action=="remove"&&current==null)return McpReview.Answer("Nothing to change","The profile has no rule for "+review.Host+".",shown,before);
        var wanted=kind=="remove"?null:ControlDChanges.Wanted(review,kind,proposed);
        if(wanted!=null&&wanted==current)return McpReview.Answer("Nothing to change","The rule is already like this.",shown,before);
        var (outcome,timedOut)=await McpReview.Show(c=>ControlDChangeWindow.Ask(null,review,kind,kind=="edit"?proposed:null,McpReview.Asked,c),cancel);
        if(outcome==null)return McpReview.Answer("Declined",Unanswered(timedOut,cancel),shown,before);
        return McpReview.Answer(outcome.State,outcome.Detail,shown,Rule(outcome.After,review.Folders));
    }

    static async Task<object> FirewallBlocks(CancellationToken cancel)
    {
        var list=await Network("protect_list",null,cancel);
        var rules=list.TryGetProperty("rules",out var r)&&r.ValueKind==JsonValueKind.Array?r.EnumerateArray().Select(x=>x.Clone()).ToArray():[];
        var ids=rules.Select(x=>NetworkTraffic.Long(x,"app")).Distinct().ToArray();
        var names=new Dictionary<long,string>();
        if(ids.Length>0)
            foreach(var a in (await Network("apps",new{ids},cancel)).GetProperty("apps").EnumerateArray())names[NetworkTraffic.Long(a,"id")]=a.TryGetProperty("name",out var name)?name.GetString():null;
        return new
        {
            status="Pathweft's own firewall blocks (Windows Defender Firewall rules the network service made for one app's program and direction). present is whether the rule is still in Windows Firewall. on false means Protect is off: the rules are kept but not enforced. folders are folder blocks; extra counts rules from a GlassWire migration or folder blocks. Other Windows Firewall rules are not listed.",
            on=list.TryGetProperty("on",out var on)&&on.ValueKind!=JsonValueKind.False,
            rules=rules.Select(x=>new{app=NetworkTraffic.Long(x,"app"),app_name=names.GetValueOrDefault(NetworkTraffic.Long(x,"app")),direction=x.GetProperty("dir").GetString(),
                path=x.TryGetProperty("path",out var p)?p.GetString():null,present=!x.TryGetProperty("present",out var pr)||pr.ValueKind!=JsonValueKind.False}).ToArray(),
            folders=list.TryGetProperty("folders",out var f)?f:default(JsonElement?),
            extra=list.TryGetProperty("extra",out var e)&&e.ValueKind==JsonValueKind.Array?e.GetArrayLength():0
        };
    }

    // Whether Windows Firewall's default blocks the program; the MCP checks name the blocked direction instead.
    static bool DefaultBlocks(string path,string dir)
    {
#if DEBUG
        if(Environment.GetEnvironmentVariable("PATHWEFT_VERIFY_FIREWALL_DEFAULT") is {} verify)return verify==dir;
#endif
        return FirewallState.Source().DefaultBlocks(path,dir);
    }

    static async Task<object> SetFirewallBlock(Arguments arguments,CancellationToken cancel)
    {
        long app=arguments.Integer("app",0,1,int.MaxValue);if(!arguments.Has("app"))throw new ArgumentException("app is required");
        string dir=arguments.Text("direction",true,3);
        if(dir is not ("in" or "out"))throw new ArgumentException("direction must be in or out");
        if(!arguments.Has("block"))throw new ArgumentException("block is required");
        bool block=arguments.Flag("block");
        var found=(await Network("apps",new{ids=new[]{app}},cancel)).GetProperty("apps").EnumerateArray().FirstOrDefault(a=>NetworkTraffic.Long(a,"id")==app);
        if(found.ValueKind!=JsonValueKind.Object)throw new ArgumentException($"Unknown app {app}; use the app ids of get_network_usage");
        string Text(string name)=>found.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
        string name=Text("name")??$"App {app}",path=Text("path"),kind=Text("kind");
        if(block)
        {
            if(kind!="app")throw new ArgumentException($"Only programs can be blocked; {name} is of kind {kind}");
            if(path==null)throw new ArgumentException($"{name} has no program path to block");
            if(PerformancePanel.ProtectNeverBlock.Contains(Path.GetFileName(path).ToLowerInvariant()))throw new ArgumentException($"{Path.GetFileName(path)} is never blocked: Windows, Tailscale or Pathweft depend on it");
        }
        var list=await Network("protect_list",null,cancel);
        bool now=FirewallChangeWindow.Blocked(list,app,dir),on=!list.TryGetProperty("on",out var o)||o.ValueKind!=JsonValueKind.False;
        // NET-76: allowing a program that Windows Firewall's default blocks adds Pathweft's allow rule.
        bool byDefault=!block&&kind=="app"&&path!=null&&!FirewallChangeWindow.Allowed(list,app,dir)&&await Task.Run(()=>DefaultBlocks(path,dir),cancel);
        var target=new FirewallChangeWindow.Target(app,name,path,Text("publisher"),found.TryGetProperty("signed",out var s)&&s.ValueKind==JsonValueKind.True,dir,block,now,on,byDefault);
        var shown=new{app,app_name=name,path,direction=dir,before=now||byDefault?"blocked":"allowed",proposed=block?"blocked":"allowed",protect_on=on,adds_allow_rule=byDefault};
        if(now==block&&!byDefault)return McpReview.Answer("Nothing to change",$"{FirewallChangeWindow.Traffic(dir)} traffic for {name} is already {(block?"blocked":"not blocked")} by Pathweft.",shown,shown.before);
        var (outcome,timedOut)=await McpReview.Show(c=>FirewallChangeWindow.Ask(target,NetworkClient.Shared,c),cancel);
        if(outcome==null)return McpReview.Answer("Declined",Unanswered(timedOut,cancel),shown,shown.before);
        return McpReview.Answer(outcome.State,outcome.Detail,shown,outcome.BlockedAfter is {} after?(after?"blocked":"allowed"):null);
    }
}
