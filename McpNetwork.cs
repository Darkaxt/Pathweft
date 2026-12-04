using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FileExplorer;

// NET-12: read-only network monitor tools on the MCP-01 server, read through the
// network service's pipe (NET-07). Same validation, bounds and no-write rules.
internal static partial class McpTools
{
    internal const int NetworkMaxMinutes=366*24*60;
    static readonly string[] Interfaces=["physical","tailscale","vethernet","loopback","other"];

    // A range from last_minutes (default 60) or from/to ISO times with Z or an offset.
    static (long Start,long End) NetworkRange(Arguments arguments)
    {
        DateTimeOffset? Date(string key)
        {
            string value=arguments.Text(key,max:40);if(value==null)return null;
            if(!Regex.IsMatch(value,@"(Z|[+-]\d\d:\d\d)$")||!DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))throw new ArgumentException("Use ISO timestamps with UTC Z or an explicit offset");
            return date;
        }
        var to=Date("to")??DateTimeOffset.UtcNow;
        var from=Date("from")??to.AddMinutes(-arguments.Integer("last_minutes",60,1,NetworkMaxMinutes));
        if(from>=to)throw new ArgumentException("from must be before to");
        if(to-from>TimeSpan.FromMinutes(NetworkMaxMinutes))throw new ArgumentException("The range is at most 366 days");
        return(from.ToUnixTimeSeconds(),to.ToUnixTimeSeconds());
    }

    static async Task<JsonElement> Network(string op,object request,CancellationToken cancel)=>
        await NetworkClient.Shared.RequestAsync(op,request,cancel)??throw new InvalidOperationException((NetworkClient.Shared.LastError??"The Pathweft network monitor service is not running.")+" Network data comes from that service, installed with Pathweft.");

    static long? NetworkApp(Arguments arguments)=>arguments.Has("app")?arguments.Integer("app",0,1,int.MaxValue):null;

    static async Task<object> NetworkUsage(Arguments arguments,int offset,int limit,CancellationToken cancel)
    {
        var (start,end)=NetworkRange(arguments);
        var answer=await Network("usage",new{start,end,app=NetworkApp(arguments)},cancel);
        var rows=answer.GetProperty("apps").EnumerateArray().Select(x=>(object)x).ToArray();
        var page=new Page("Per-app bytes received (in) and sent (out) over the range, largest first, split by interface class in by_iface. network_total excludes loopback and Tailscale tunnel overhead. WSL and Hyper-V guests are one row, kind guests, from vEthernet adapter counters (no connection rows). gaps are periods without recording (service stopped, events lost, sleep, clock change); bytes in gaps are unknown, not zero.",
            rows.Skip(offset).Take(limit).ToArray(),rows.Length,offset,limit);
        string Text(string name)=>answer.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
        return new
        {
            status=page.Status,tier=Text("tier"),from=Text("from"),to=Text("to"),coverage_from=Text("coverage_from"),
            network_total=answer.TryGetProperty("network_total",out var n)?n:default(JsonElement?),totals=answer.TryGetProperty("totals",out var t)?t:default(JsonElement?),
            gaps=answer.TryGetProperty("gaps",out var g)?g:default(JsonElement?),
            rows=page.Rows,total=page.Total,offset=page.Offset,limit=page.Limit,returned=page.Returned,has_more=page.HasMore,next_offset=page.NextOffset
        };
    }

    static async Task<object> NetworkConnections(Arguments arguments,int limit,CancellationToken cancel)
    {
        var (start,end)=NetworkRange(arguments);
        string ip=arguments.Text("ip",max:64);
        if(ip!=null&&!IPAddress.TryParse(ip,out _))throw new ArgumentException("ip must be an IPv4 or IPv6 address");
        string iface=arguments.Text("iface",max:20);
        if(iface!=null&&!Interfaces.Contains(iface))throw new ArgumentException("iface must be one of "+string.Join(", ",Interfaces));
        long after=arguments.Has("after")?arguments.Integer("after",0,0,int.MaxValue):0;
        var answer=await Network("rows_range",new{start,end,limit,after,app=NetworkApp(arguments),ip,port=arguments.Has("port")?arguments.Integer("port",0,0,65535):(int?)null,iface},cancel);
        var rows=answer.GetProperty("rows").EnumerateArray().Select(x=>x.Clone()).ToArray();
        // App names beside the identity ids.
        var ids=rows.Select(r=>NetworkTraffic.Long(r,"app")).Distinct().ToArray();
        var names=new Dictionary<long,string>();
        if(ids.Length>0)
        {
            var apps=await Network("apps",new{ids},cancel);
            foreach(var a in apps.GetProperty("apps").EnumerateArray())names[NetworkTraffic.Long(a,"id")]=a.TryGetProperty("name",out var name)?name.GetString():null;
        }
        bool more=answer.TryGetProperty("truncated",out var tr)&&tr.ValueKind==JsonValueKind.True;
        long? next=answer.TryGetProperty("next_after",out var na)&&na.ValueKind==JsonValueKind.Number?na.GetInt64():null;
        bool complete=answer.TryGetProperty("complete_coverage",out var cc)&&cc.ValueKind==JsonValueKind.True;
        string status=$"Fine-tier connection rows (one row per app, remote address, port and interface per recorded interval), oldest first; in and out are bytes. Loopback traffic is not in the fine tier. {rows.Length} row{(rows.Length==1?"":"s")} returned."
            +(more&&next!=null?$" More rows: call again with after {next}.":" This is the last page.")
            +(complete?"":" The range starts before the oldest kept fine-tier row; earlier connections are only in the per-minute and longer tiers (get_network_usage).");
        return new
        {
            status,
            rows=rows.Select(r=>{var row=JsonNode.Parse(r.GetRawText())!.AsObject();row["app_name"]=names.GetValueOrDefault(NetworkTraffic.Long(r,"app"));return row;}).ToArray(),
            returned=rows.Length,limit,has_more=more,next_after=more?next:null,
            retention_from=answer.TryGetProperty("retention_from",out var rf)&&rf.ValueKind==JsonValueKind.String?rf.GetString():null,
            complete_coverage=complete,gaps=answer.TryGetProperty("gaps",out var g)?g:default(JsonElement?)
        };
    }
}
