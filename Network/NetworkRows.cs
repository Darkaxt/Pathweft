using System.Text.Json;
using System.Windows.Media;

namespace FileExplorer;

// The rows the Traffic Monitor shows, read from the service's answers.
public sealed class NetworkAppRow
{
    public long App{get;init;}
    public string Name{get;init;}
    public string Kind{get;init;}
    public long In{get;init;}
    public long Out{get;init;}
    public double InRate{get;init;}
    public double OutRate{get;init;}
    public long Tailscale{get;init;}
    public long Local{get;init;}
    public bool Live{get;init;}
    // NET-36: the "All apps" row at the top of the apps panel.
    public bool All{get;init;}
    public ImageSource Icon{get;set;}
    public string DownText=>Live?MainWindow.Fmt((long)InRate)+"/s":MainWindow.Fmt(In);
    public string UpText=>Live?MainWindow.Fmt((long)OutRate)+"/s":MainWindow.Fmt(Out);
    public string TotalText=>MainWindow.Fmt(In+Out);
    public string InTotalText=>MainWindow.Fmt(In);
    public string OutTotalText=>MainWindow.Fmt(Out);
    public string TailscaleText=>Tailscale==0?"":MainWindow.Fmt(Tailscale);
    public string LocalText=>Local==0?"":MainWindow.Fmt(Local);
    // NET-94: download (1) or upload (2) only.
    internal NetworkAppRow Only(int direction)=>direction==0?this:new(){App=App,Name=Name,Kind=Kind,In=direction==2?0:In,Out=direction==1?0:Out,InRate=direction==2?0:InRate,OutRate=direction==1?0:OutRate,Tailscale=Tailscale,Local=Local,Live=Live,All=All,Icon=Icon};
    static string Name_(JsonElement e)=>e.TryGetProperty("name",out var n)?n.GetString():"?";
    static string Kind_(JsonElement e)=>e.TryGetProperty("kind",out var k)?k.GetString():"";
    internal static NetworkAppRow[] ParseLive(JsonElement root)
    {
        if(!root.TryGetProperty("apps",out var apps)||apps.ValueKind!=JsonValueKind.Array)return [];
        return apps.EnumerateArray().Select(a=>new NetworkAppRow{App=NetworkTraffic.Long(a,"app"),Name=Name_(a),Kind=Kind_(a),In=NetworkTraffic.Long(a,"in"),Out=NetworkTraffic.Long(a,"out"),
            InRate=a.TryGetProperty("in_per_s",out var i)?i.GetDouble():0,OutRate=a.TryGetProperty("out_per_s",out var o)?o.GetDouble():0,Live=true}).ToArray();
    }
    internal static NetworkAppRow[] ParseUsage(JsonElement root)
    {
        if(!root.TryGetProperty("apps",out var apps)||apps.ValueKind!=JsonValueKind.Array)return [];
        return apps.EnumerateArray().Select(a=>
        {
            var by=a.TryGetProperty("by_iface",out var b)?b:default;
            long Of(string name)=>by.ValueKind==JsonValueKind.Object&&by.TryGetProperty(name,out var v)?NetworkTraffic.Of(v).Total:0;
            return new NetworkAppRow{App=NetworkTraffic.Long(a,"app"),Name=Name_(a),Kind=Kind_(a),In=NetworkTraffic.Long(a,"in"),Out=NetworkTraffic.Long(a,"out"),Tailscale=Of("tailscale"),Local=Of("loopback")};
        }).Where(r=>r.In+r.Out+r.Local>0).ToArray();
    }
}

public sealed class NetworkHostRow
{
    public string Host{get;init;}
    public string Address{get;init;}
    public string Scope{get;init;}
    public string Ports{get;init;}
    // NET-40: the address's country from the shipped table, or null.
    public string Country{get;init;}
    // NET-48: the apps that used the host in the range (the service gives them from 1.1.156).
    public long[] Apps{get;init;}=[];
    public long In{get;init;}
    public long Out{get;init;}
    public string DownText=>MainWindow.Fmt(In);
    public string UpText=>MainWindow.Fmt(Out);
    internal NetworkHostRow Only(int direction)=>direction==0?this:new(){Host=Host,Address=Address,Scope=Scope,Ports=Ports,Country=Country,Apps=Apps,In=direction==2?0:In,Out=direction==1?0:Out};
    internal static NetworkHostRow[] Parse(JsonElement root)
    {
        if(!root.TryGetProperty("hosts",out var hosts)||hosts.ValueKind!=JsonValueKind.Array)return [];
        return hosts.EnumerateArray().Select(h=>
        {
            string ip=h.TryGetProperty("ip",out var i)?i.GetString():"",name=h.TryGetProperty("name",out var n)&&n.ValueKind==JsonValueKind.String?n.GetString():null;
            string ports=h.TryGetProperty("ports",out var p)&&p.ValueKind==JsonValueKind.Array?string.Join(", ",p.EnumerateArray().Take(6).Select(x=>x.ToString()))+(p.GetArrayLength()>6?", …":""):"";
            return new NetworkHostRow{Host=name??ip,Address=ip,Country=NetworkGeo.Country(ip),Scope=h.TryGetProperty("scope",out var s)?s.GetString():"",Ports=ports,In=NetworkTraffic.Long(h,"in"),Out=NetworkTraffic.Long(h,"out"),
                Apps=h.TryGetProperty("apps",out var a)&&a.ValueKind==JsonValueKind.Array?a.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.Number).Select(x=>x.GetInt64()).ToArray():[]};
        }).ToArray();
    }
}

// NET-18, NET-36: protocol and remote port named by a fixed table with GlassWire's long names;
// every other port is "Other".
internal static class NetworkTrafficTypes
{
    // NET-94: the ports of every named kind, as the service's filter takes them.
    internal static readonly Dictionary<string,string[]> Ports=new[]{"tcp","udp"}.SelectMany(p=>Enumerable.Range(0,65536).Select(n=>(Name:Name(p,n),Port:$"{p}/{n}"))).Where(x=>x.Name!="Other").GroupBy(x=>x.Name).ToDictionary(g=>g.Key,g=>g.Select(x=>x.Port).ToArray());
    internal static string Name(string proto,long port)=>(proto,port) switch
    {
        ("tcp",443)=>"Hypertext Transfer Protocol over SSL/TLS (HTTPS)",("udp",443)=>"QUIC (HTTP/3)",(_,80)=>"Hypertext Transfer Protocol (HTTP)",(_,8080)=>"HTTP Alternate (8080)",
        (_,53)=>"Domain Name System (DNS)",("tcp",853)=>"DNS over TLS",("udp",5353)=>"Multicast DNS (mDNS)",("udp",5355)=>"Link-Local Multicast Name Resolution (LLMNR)",
        ("udp",123)=>"Network Time Protocol (NTP)",("tcp",22)=>"Secure Shell (SSH)",("tcp",993)=>"IMAP over TLS (IMAPS)",("tcp",143)=>"Internet Message Access Protocol (IMAP)",
        ("tcp",465) or ("tcp",587) or ("tcp",25)=>"Simple Mail Transfer Protocol (SMTP)",("tcp",995)=>"POP3 over TLS (POP3S)",("tcp",445)=>"Server Message Block (SMB)",
        ("tcp",139) or ("udp",137) or ("udp",138)=>"NetBIOS",(_,3389)=>"Remote Desktop Protocol (RDP)",("udp",41641)=>"Tailscale (WireGuard)",
        ("udp",3478)=>"Session Traversal Utilities for NAT (STUN)",("udp",1900)=>"Simple Service Discovery Protocol (SSDP)",("udp",67) or ("udp",68)=>"Dynamic Host Configuration Protocol (DHCP)",
        ("udp",500) or ("udp",4500)=>"IPsec (IKE)",("tcp",1883)=>"Message Queuing Telemetry Transport (MQTT)",("tcp",8883)=>"Message Queuing Telemetry Transport (MQTT over TLS)",
        ("tcp",5228)=>"Google Play services",("tcp",21)=>"File Transfer Protocol (FTP)",
        _=>"Other"
    };
    internal static ((string Name,long In,long Out)[] Rows,bool Covered) Parse(JsonElement root)
    {
        bool covered=!root.TryGetProperty("covered",out var c)||c.ValueKind!=JsonValueKind.False;
        if(!root.TryGetProperty("ports",out var ports)||ports.ValueKind!=JsonValueKind.Array)return([],covered);
        var rows=ports.EnumerateArray().Select(p=>(Name:Name(p.TryGetProperty("proto",out var pr)?pr.GetString():"other",NetworkTraffic.Long(p,"port")),In:NetworkTraffic.Long(p,"in"),Out:NetworkTraffic.Long(p,"out")))
            .GroupBy(p=>p.Name).Select(g=>(g.Key,g.Sum(x=>x.In),g.Sum(x=>x.Out))).OrderByDescending(p=>p.Item2+p.Item3).ToArray();
        return(rows,covered);
    }
}
