using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace FileExplorer;

// CTRLD-06 (S186): the profile's Filters, Services and Options as Control D's API lists them.
// A filter: On when it or one of its levels is on; Level is the level that is on (native filters such as Ads have levels).
internal sealed record ControlDFilter(string Id,string Name,string Description,bool External,bool On,string Level,(string Id,string Title)[] Levels);
// A service: Do 0 block, 1 bypass, 2 spoof, 3 redirect through Via; null when the profile has no rule for it.
internal sealed record ControlDService(string Id,string Name,string Category,int? Do,int Status,string Via,string Warning);
// An option: a toggle or a field; On when the profile lists it, with its value.
internal sealed record ControlDOption(string Id,string Title,string Description,string Type,bool On,string Value,string Default);
internal sealed record ControlDPolicy(string Endpoint,string Profile,string ProfileName,string[] Endpoints,int? DefaultDo,
    ControlDFilter[] Filters,ControlDService[] Services,ControlDOption[] Options,ControlDRule[] Rules,ControlDFolder[] Folders,ControlDProfileChoice[] Profiles);

internal static class ControlDPolicyApi
{
    static readonly Regex IdPattern=new("^[A-Za-z0-9_.-]{1,64}$",RegexOptions.CultureInvariant);
    static void Check(params string[] ids){foreach(var id in ids)if(!IdPattern.IsMatch(id??""))throw new ControlDException("invalid","Unknown Control D profile, filter, service or option");}
    static string Text(JsonElement e,string name)=>e.TryGetProperty(name,out var v)?v.ValueKind switch{JsonValueKind.String=>v.GetString(),JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False=>v.GetRawText(),_=>null}:null;
    static int? Number(JsonElement e,string name){var t=Text(e,name);return t is null?null:int.TryParse(t,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int n)?n:t=="true"?1:t=="false"?0:null;}
    static IEnumerable<JsonElement> List(JsonElement body,string name)=>body.TryGetProperty(name,out var list)&&list.ValueKind==JsonValueKind.Array?list.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.Object):[];

    // The profile's native and external filters.
    internal static async Task<ControlDFilter[]> Filters(string token,string profile,CancellationToken cancel)
    {
        Check(profile);
        var filters=new List<ControlDFilter>();
        foreach(var (path,external) in new[]{($"profiles/{profile}/filters",false),($"profiles/{profile}/filters/external",true)})
        {
            JsonElement body;
            try{body=await ControlDApi.Body(path,token,cancel);}
            // Accounts without third-party filters may not offer the external list.
            catch(ControlDException error)when(external&&error.State=="unavailable"){continue;}
            foreach(var f in List(body,"filters"))
            {
                if(Text(f,"PK") is not {Length:>0} id)continue;
                var levels=List(f,"options").Select(o=>(Id:Text(o,"name")??"",Title:Text(o,"title")??Text(o,"name")??"",On:Number(o,"status")==1)).Where(o=>o.Id.Length>0).ToArray();
                var level=levels.FirstOrDefault(o=>o.On);
                filters.Add(new(id,Text(f,"name")??id,Text(f,"description")??"",external,Number(f,"status")==1||level.On,level.On?level.Title:null,levels.Select(o=>(o.Id,o.Title)).ToArray()));
            }
        }
        return filters.DistinctBy(f=>f.Id).ToArray();
    }

    // The profile's service rules joined to Control D's whole service catalog (its categories, then each one's services).
    internal static async Task<ControlDService[]> Services(string token,string profile,CancellationToken cancel)
    {
        Check(profile);
        var rules=new Dictionary<string,ControlDService>(StringComparer.Ordinal);
        foreach(var s in List(await ControlDApi.Body($"profiles/{profile}/services",token,cancel),"services"))
        {
            if(Text(s,"PK") is not {Length:>0} id)continue;
            var action=s.TryGetProperty("action",out var a)&&a.ValueKind==JsonValueKind.Object?a:default;
            rules[id]=new(id,Text(s,"name")??id,Text(s,"category")??"",action.ValueKind==JsonValueKind.Object?Number(action,"do"):null,
                action.ValueKind==JsonValueKind.Object?Number(action,"status")??1:0,action.ValueKind==JsonValueKind.Object?Text(action,"via"):null,Text(s,"warning")??"");
        }
        var services=new List<ControlDService>();
        foreach(var category in List(await ControlDApi.Body("services/categories",token,cancel),"categories"))
        {
            if(Text(category,"PK") is not {Length:>0} key||!IdPattern.IsMatch(key))continue;
            string categoryName=Text(category,"name")??key;
            foreach(var s in List(await ControlDApi.Body($"services/categories/{key}",token,cancel),"services"))
                if(Text(s,"PK") is {Length:>0} id)
                    services.Add(rules.Remove(id,out var rule)?rule with{Name=Text(s,"name")??rule.Name,Category=categoryName,Warning=Text(s,"warning")??rule.Warning}:new(id,Text(s,"name")??id,categoryName,null,0,null,Text(s,"warning")??""));
        }
        // A rule for a service no category lists still shows.
        services.AddRange(rules.Values);
        return services.DistinctBy(s=>s.Id).OrderBy(s=>s.Category,StringComparer.CurrentCultureIgnoreCase).ThenBy(s=>s.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    // Control D's options and which of them the profile has on, with their values; and the profile's default action.
    internal static async Task<(ControlDOption[] Options,int? DefaultDo)> Options(string token,string profile,CancellationToken cancel)
    {
        Check(profile);
        var catalog=List(await ControlDApi.Body("profiles/options",token,cancel),"options").ToArray();
        var on=new Dictionary<string,string>(StringComparer.Ordinal);int? defaultDo=null;
        foreach(var p in List(await ControlDApi.Body("profiles",token,cancel),"profiles"))
        {
            if(Text(p,"PK")!=profile||!p.TryGetProperty("profile",out var inner)||inner.ValueKind!=JsonValueKind.Object)continue;
            if(inner.TryGetProperty("opt",out var opt)&&opt.ValueKind==JsonValueKind.Object)
                foreach(var d in List(opt,"data"))if(Text(d,"PK") is {Length:>0} id)on[id]=Text(d,"value")??"";
            if(inner.TryGetProperty("da",out var da)&&da.ValueKind==JsonValueKind.Object&&Number(da,"status")!=0)defaultDo=Number(da,"do");
        }
        var options=catalog.Where(o=>Text(o,"PK") is {Length:>0}).Select(o=>
        {
            string id=Text(o,"PK");bool enabled=on.TryGetValue(id,out var value);
            return new ControlDOption(id,Text(o,"title")??id,Text(o,"description")??"",Text(o,"type")??"toggle",enabled,enabled?value:null,Text(o,"default_value")??"");
        }).ToList();
        foreach(var (id,value) in on)if(options.All(o=>o.Id!=id))options.Add(new(id,id,"","field",true,value,""));
        return(options.ToArray(),defaultDo);
    }

    internal static async Task<ControlDPolicy> Read(string token,string endpoint,string main,CancellationToken cancel)
    {
        var uses=await ControlDApi.ProfileUses(token,cancel);
        var own=uses.FirstOrDefault(u=>u.Device==endpoint);
        if(own.Profile==null)throw new ControlDException("invalid","Control D did not name the profile this endpoint uses");
        string profile=own.Profile,name=own.ProfileName is {Length:>0} n?n:own.Profile;
        var endpoints=uses.Where(u=>u.Profile==profile).Select(u=>u.Name).Distinct().ToArray();
        var filters=await Filters(token,profile,cancel);
        var services=await Services(token,profile,cancel);
        var (options,defaultDo)=await Options(token,profile,cancel);
        var rules=await ControlDApi.Rules(token,profile,cancel);
        var folders=await ControlDApi.Folders(token,profile,cancel);
        return new(endpoint,profile,name,endpoints,defaultDo,filters,services,options,rules,folders,ControlDApi.ProfileChoices(uses,main));
    }

    static Task Put(string token,string path,params (string Key,string Value)[] form)=>
        ControlDApi.Send(HttpMethod.Put,new Uri(ControlDApi.ApiBase,path),new FormUrlEncodedContent(form.Select(f=>new KeyValuePair<string,string>(f.Key,f.Value))),token,4<<20,CancellationToken.None);

    internal static Task SetFilter(string token,string profile,string filter,bool on){Check(profile,filter);return Put(token,$"profiles/{profile}/filters/filter/{filter}",("status",on?"1":"0"));}
    internal static Task SetService(string token,string profile,string service,int does,int status,string via)
    {
        Check(profile,service);
        var form=new List<(string,string)>{("do",does.ToString(CultureInfo.InvariantCulture)),("status",status.ToString(CultureInfo.InvariantCulture))};
        if(via is {Length:>0})form.Add(("via",via));
        return Put(token,$"profiles/{profile}/services/{service}",[..form]);
    }
    internal static Task SetOption(string token,string profile,string option,bool on,string value)
    {
        Check(profile,option);
        var form=new List<(string,string)>{("status",on?"1":"0")};
        if(on&&value is {Length:>0})form.Add(("value",value));
        return Put(token,$"profiles/{profile}/options/{option}",[..form]);
    }
}

// CTRLD-06: a switch in the Policy view, applied at once as Protect's pill and the log's Allow and Block (CTRLD-09):
// Pathweft reads the item again, refuses when it changed at Control D since it was shown, writes once, reads it back
// and shows the outcome. Nothing is retried.
internal static class ControlDPolicyChanges
{
    internal static string FilterState(ControlDFilter f)=>f==null?"Missing":!f.On?"Off":f.Level is {Length:>0} level?level:"On";
    internal static string ServiceState(ControlDService s)=>s==null?"Missing":s.Do is not {} does||s.Status==0?"Off":does switch
    {
        0=>"Blocked",1=>"Bypassed",2=>"Spoofed",3=>s.Via is {Length:>0} via?"Redirected via "+via.ToUpperInvariant():"Redirected",_=>"Rule "+does,
    };
    internal static string OptionState(ControlDOption o)=>o==null?"Missing":!o.On?"Off":o.Type=="toggle"||o.Value is not {Length:>0}?"On":"On: "+o.Value;

    // what: the item's name in the outcome; read: its state now at Control D; write: the change.
    internal static async Task<ControlDChanges.Outcome> Apply(string what,string shown,string wanted,Func<string,Task<string>> read,Func<string,Task> write)
    {
        var token=ControlDApi.Token();
        if(token==null)return new("Not applied","No Control D token is saved",null);
        string now;
        try{now=await read(token);}
        catch(ControlDException error){return new("Not applied","Control D could not be read before the change: "+error.Message,null);}
        if(now!=shown)return new("Not applied",$"{what} changed at Control D since it was shown ({shown} → {now}). Look at it again.",null);
        if(now==wanted)return new("Nothing to change",$"{what} is already {wanted.ToLowerInvariant()}.",null);
        string failure=null;
        try{await write(token);}
        catch(ControlDException error)
        {
            if(error.State=="write-denied")
            {
                try{using var store=ControlDStore.Open();store.SetStatus(ControlDChanges.WriteDenied,"1");}
                catch(Exception again)when(again is SqliteException or IOException or UnauthorizedAccessException){}
                return new("Write token needed",error.Message+". Save a Write token in Settings › Services › Control D.",null);
            }
            failure=error.Message;
        }
        // Read back whatever happened: a request that failed on the way may still have been applied.
        string after;
        try{after=await read(token);}
        catch(ControlDException error){return new("Not confirmed",(failure!=null?failure+". ":"")+"Control D could not be read back: "+error.Message+". Pathweft does not try again.",null);}
        if(after==wanted)return new("Confirmed",$"Read back from Control D: {what} {after.ToLowerInvariant()}.",null);
        return new("Not confirmed",(failure??"Control D accepted the change, but what was read back differs")+$". Read back: {after}. Pathweft does not try again.",null);
    }

    internal static Task<ControlDChanges.Outcome> Filter(string profile,ControlDFilter shown,string level,bool on)
    {
        // A level is a filter of its own at Control D: switching it on picks that level.
        string target=level??shown.Id;
        string wanted=!on?"Off":level!=null?shown.Levels.First(l=>l.Id==level).Title:"On";
        return Apply(shown.Name,FilterState(shown),wanted,
            async token=>FilterState((await ControlDPolicyApi.Filters(token,profile,CancellationToken.None)).FirstOrDefault(f=>f.Id==shown.Id)),
            token=>ControlDPolicyApi.SetFilter(token,profile,!on&&shown.Level!=null?shown.Levels.FirstOrDefault(l=>l.Title==shown.Level).Id??shown.Id:target,on));
    }

    internal static Task<ControlDChanges.Outcome> Service(string profile,ControlDService shown,int does,int status)
    {
        var wantedService=shown with{Do=status==0?shown.Do??does:does,Status=status,Via=does==3?shown.Via:null};
        return Apply(shown.Name,ServiceState(shown),ServiceState(wantedService),
            async token=>ServiceState((await ControlDPolicyApi.Services(token,profile,CancellationToken.None)).FirstOrDefault(s=>s.Id==shown.Id)),
            token=>ControlDPolicyApi.SetService(token,profile,shown.Id,wantedService.Do??does,status,wantedService.Via));
    }

    internal static Task<ControlDChanges.Outcome> Option(string profile,ControlDOption shown,bool on,string value)
    {
        value=on?(value is {Length:>0}?value:shown.Value is {Length:>0}?shown.Value:shown.Default):null;
        var wantedOption=shown with{On=on,Value=value};
        return Apply(shown.Title,OptionState(shown),OptionState(wantedOption),
            async token=>OptionState((await ControlDPolicyApi.Options(token,profile,CancellationToken.None)).Options.FirstOrDefault(o=>o.Id==shown.Id)),
            token=>ControlDPolicyApi.SetOption(token,profile,shown.Id,on,value));
    }
}
