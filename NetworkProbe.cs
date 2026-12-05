using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml;

namespace FileExplorer;

// NET-43: what a device tells about itself when asked on the LAN, after the ARP scan found it.
public sealed record ScannerInfo
{
    public string NetBios{get;init;}
    public string MdnsName{get;init;}
    public string[] Services{get;init;}=[];
    public string FriendlyName{get;init;}
    public string Manufacturer{get;init;}
    public string Model{get;init;}
    public string DeviceType{get;init;}
    public string Server{get;init;}
}

// NET-43: the device type and system from fixed rules on the answers, the gateway and the maker.
internal static class ScannerRules
{
    internal static readonly string[] Types={"Computer","Phone","Tablet","TV","Cast device","Printer","Router","E-reader","Speaker","Storage","Smart home","Game console"};

    internal static string Glyph(string type)=>type switch
    {
        "Phone"=>"\uE8EA","Computer"=>"\uE7F8","TV"=>"\uE7F4","Printer"=>"\uE749","Router"=>"\uE701","Cast device"=>"\uEC15","E-reader"=>"\uE8F1",
        "Speaker"=>"\uE7F5","Storage"=>"\uEDA2","Smart home"=>"\uEA80","Game console"=>"\uE7FC","Tablet"=>"\uE70A",_=>"\uE772"
    };

    internal static (string Type,string System) Classify(string name,ScannerInfo info,string vendor,bool privateMac,bool gateway)
    {
        info??=new();
        string all=" "+string.Join(" ",new[]{name,info.NetBios,info.MdnsName,info.FriendlyName,info.Manufacturer,info.Model,info.DeviceType,info.Server}.Where(x=>x!=null)).ToLowerInvariant()+" ";
        bool Has(params string[] words)=>words.Any(all.Contains);
        bool Service(params string[] names)=>info.Services.Any(s=>names.Contains(s,StringComparer.OrdinalIgnoreCase));
        string maker=(vendor??info.Manufacturer??"").ToLowerInvariant();
        bool Maker(params string[] names)=>names.Any(m=>maker==m||maker.StartsWith(m+" ",StringComparison.Ordinal));
        string system=Has("tizen")?"Tizen":Has("webos","web0s")?"webOS":Has("android")?"Android":Has("iphone","ipad"," ios")?"iOS"
            :Has("darwin","mac os","macos","macbook","imac")?"macOS":Has("windows")||info.NetBios!=null?"Windows":Has("linux")?"Linux":null;
        string type=
            gateway?"Router":
            Service("_ipp._tcp","_ipps._tcp","_printer._tcp","_pdl-datastream._tcp")||Has("printer")||Maker("epson","brother","canon","kyocera","lexmark","xerox")?"Printer":
            Has("tvdevice","[tv]"," tv ","smarttv","bravia")||system is "Tizen" or "webOS"||Has("mediarenderer")&&!Maker("sonos","bose")?"TV":
            Service("_googlecast._tcp")?"Cast device":
            Has("kindle","kobo","pocketbook","boox")||Maker("kobo","onyx","pocketbook","rakuten kobo")?"E-reader":
            Service("_raop._tcp","_spotify-connect._tcp","_sonos._tcp")||Maker("sonos","bose","harman")||Has("speaker","homepod","echo ")?"Speaker":
            Maker("synology","qnap","western digital","seagate","buffalo","asustor","terramaster")||Has("diskstation")?"Storage":
            Service("_hap._tcp","_hue._tcp","_matter._tcp")||Maker("espressif","tuya","shelly","signify","wyze","ring","ecobee","google nest")?"Smart home":
            Maker("nintendo","sony interactive")||Has("playstation","xbox","nintendo")?"Game console":
            Has("ipad","tablet","galaxy tab")?"Tablet":
            Has("iphone","pixel","galaxy","oneplus","redmi","phone")||system is "Android" or "iOS"||privateMac&&system==null?"Phone":
            info.NetBios!=null||Service("_smb._tcp","_workstation._tcp")||system is "Windows" or "macOS"
                ||Maker("intel","azurewave","lite-on","realtek","dell","lenovo","asus","microsoft","foxconn","gigabyte","msi","acer","liteon")?"Computer":null;
        if(type=="Storage"&&system=="Windows")system="Linux"; // Samba answers NetBIOS too
        return(type,system);
    }
}

// NET-43: the real probes, on the selected adapter only and only to the devices that answered ARP:
// NetBIOS node status (UDP 137), mDNS (service and reverse-name questions, answered by unicast),
// SSDP M-SEARCH, and each SSDP description read only from the device's own LAN address.
internal static class ScannerProbes
{
    static readonly HttpClient http=new(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,ConnectTimeout=TimeSpan.FromSeconds(2)}){Timeout=TimeSpan.FromSeconds(3)};
    static readonly string[] MdnsServices={"_googlecast._tcp","_ipp._tcp","_ipps._tcp","_printer._tcp","_pdl-datastream._tcp","_airplay._tcp","_raop._tcp","_device-info._tcp",
        "_companion-link._tcp","_hap._tcp","_smb._tcp","_spotify-connect._tcp","_sonos._tcp","_workstation._tcp","_hue._tcp","_matter._tcp"};

    internal static string Gateway(string adapter)=>NetworkInterface.GetAllNetworkInterfaces()
        .Where(n=>n.GetIPProperties().UnicastAddresses.Any(u=>u.Address.ToString()==adapter))
        .SelectMany(n=>n.GetIPProperties().GatewayAddresses).Select(g=>g.Address).FirstOrDefault(a=>a.AddressFamily==AddressFamily.InterNetwork)?.ToString();

    sealed class Found
    {
        internal string NetBios,MdnsName,FriendlyName,MdnsFriendly,Manufacturer,MdnsMaker,Model,MdnsModel,DeviceType,Server;
        internal readonly HashSet<string> Services=new(StringComparer.OrdinalIgnoreCase);internal readonly List<string> Locations=new();
    }

    internal static async Task<IReadOnlyDictionary<string,ScannerInfo>> Probe(string adapter,(string Ip,string Mac)[] devices,CancellationToken token)
    {
        var local=IPAddress.Parse(adapter);
        var found=devices.Select(d=>d.Ip).Distinct().ToDictionary(ip=>ip,_=>new Found());
        Found Of(IPEndPoint from)=>found.TryGetValue(from.Address.ToString(),out var f)?f:null;
        await Task.WhenAll(Guard(NetBios(local,found.Keys,Of,token)),Guard(Mdns(local,found.Keys,Of,token)),Guard(Ssdp(local,Of,token)));
        await Task.WhenAll(found.Select(pair=>Guard(Describe(pair.Key,pair.Value,token))));
        token.ThrowIfCancellationRequested();
        return found.ToDictionary(pair=>pair.Key,pair=>new ScannerInfo
        {
            NetBios=pair.Value.NetBios,MdnsName=pair.Value.MdnsName,Services=pair.Value.Services.ToArray(),
            FriendlyName=pair.Value.FriendlyName??pair.Value.MdnsFriendly,Manufacturer=pair.Value.Manufacturer??pair.Value.MdnsMaker,
            Model=pair.Value.Model??pair.Value.MdnsModel,DeviceType=pair.Value.DeviceType,Server=pair.Value.Server
        });
    }

    // One probe failing leaves the others' answers.
    static async Task Guard(Task probe)
    {
        try{await probe;}
        catch(Exception error)when(error is SocketException or IOException or HttpRequestException or XmlException or InvalidDataException or TimeoutException or TaskCanceledException){}
    }

    static UdpClient Socket(IPAddress local)
    {
        var udp=new UdpClient(new IPEndPoint(local,0));
        // An ICMP "port unreachable" must not end the receive loop.
        try{udp.Client.IOControl(unchecked((int)0x9800000C),new byte[4],null);}catch(SocketException){}
        return udp;
    }

    static async Task Collect(UdpClient udp,TimeSpan time,Action<IPEndPoint,byte[]> take,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);stop.CancelAfter(time);
        while(!stop.IsCancellationRequested)
        {
            try{var r=await udp.ReceiveAsync(stop.Token);try{take(r.RemoteEndPoint,r.Buffer);}catch(Exception error)when(error is InvalidDataException or IndexOutOfRangeException or ArgumentException){}}
            catch(OperationCanceledException){break;}
            catch(SocketException error)when(error.SocketErrorCode==SocketError.ConnectionReset){}
        }
        token.ThrowIfCancellationRequested();
    }

    static async Task NetBios(IPAddress local,IEnumerable<string> ips,Func<IPEndPoint,Found> of,CancellationToken token)
    {
        using var udp=Socket(local);
        var query=new List<byte>{0x50,0x57,0,0,0,1,0,0,0,0,0,0,0x20};
        var name=new byte[16];name[0]=(byte)'*';
        foreach(var b in name){query.Add((byte)('A'+(b>>4)));query.Add((byte)('A'+(b&15)));}
        query.AddRange(new byte[]{0,0,0x21,0,1});
        var packet=query.ToArray();
        foreach(var ip in ips)await udp.SendAsync(packet,new IPEndPoint(IPAddress.Parse(ip),137),token);
        await Collect(udp,TimeSpan.FromSeconds(1.5),(from,r)=>{if(of(from) is {} f&&NodeName(r) is {} n)f.NetBios=n;},token);
    }

    internal static string NodeName(byte[] r)
    {
        int i=12;ReadName(r,ref i);i+=10;if(i>=r.Length)return null;
        int count=r[i++];
        for(int k=0;k<count&&i+18<=r.Length;k++,i+=18)
            if(r[i+15]==0&&(r[i+16]&0x80)==0){var text=Encoding.ASCII.GetString(r,i,15).Trim();if(text.Length>0)return text;}
        return null;
    }

    static byte[] DnsQuery(IEnumerable<(string Name,ushort Type)> questions)
    {
        var q=questions.ToArray();var m=new List<byte>{0,0,0,0,(byte)(q.Length>>8),(byte)q.Length,0,0,0,0,0,0};
        foreach(var (name,type) in q)
        {
            foreach(var label in name.Split('.')){var b=Encoding.UTF8.GetBytes(label);m.Add((byte)b.Length);m.AddRange(b);}
            // Class IN with the unicast-response bit.
            m.AddRange(new byte[]{0,(byte)(type>>8),(byte)type,0x80,1});
        }
        return m.ToArray();
    }

    static async Task Mdns(IPAddress local,IEnumerable<string> ips,Func<IPEndPoint,Found> of,CancellationToken token)
    {
        using var udp=Socket(local);
        udp.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,BitConverter.ToInt32(local.GetAddressBytes(),0));
        var services=DnsQuery(MdnsServices.Select(s=>(s+".local",(ushort)12)));
        await udp.SendAsync(services,new IPEndPoint(IPAddress.Parse("224.0.0.251"),5353),token);
        foreach(var ip in ips)
        {
            var reverse=string.Join(".",Enumerable.Reverse(ip.Split('.')))+".in-addr.arpa";
            await udp.SendAsync(DnsQuery(new[]{(reverse,(ushort)12)}),new IPEndPoint(IPAddress.Parse(ip),5353),token);
            await udp.SendAsync(services,new IPEndPoint(IPAddress.Parse(ip),5353),token);
        }
        await Collect(udp,TimeSpan.FromSeconds(2),(from,r)=>{if(of(from) is {} f)ReadMdns(r,f);},token);
    }

    static void ReadMdns(byte[] m,Found f)
    {
        int qd=m[4]<<8|m[5],records=(m[6]<<8|m[7])+(m[8]<<8|m[9])+(m[10]<<8|m[11]);
        int i=12;for(int k=0;k<qd;k++){ReadName(m,ref i);i+=4;}
        for(int k=0;k<records&&i<m.Length;k++)
        {
            string owner=ReadName(m,ref i);int type=m[i]<<8|m[i+1];int length=m[i+8]<<8|m[i+9];i+=10;int data=i;i+=length;
            if(i>m.Length)throw new InvalidDataException();
            string service=MdnsServices.FirstOrDefault(s=>owner.EndsWith(s+".local",StringComparison.OrdinalIgnoreCase));
            if(type==12)
            {
                int at=data;string target=ReadName(m,ref at);
                if(owner.EndsWith(".in-addr.arpa",StringComparison.OrdinalIgnoreCase))f.MdnsName??=Local(target);
                else if(service!=null&&owner.Equals(service+".local",StringComparison.OrdinalIgnoreCase))
                {
                    f.Services.Add(service);
                    int cut=target.IndexOf("._",StringComparison.Ordinal);
                    // A printer's or AirPlay device's instance name is its friendly name; a cast device's is an ID.
                    if(cut>0&&service!="_googlecast._tcp"&&service!="_hap._tcp")f.MdnsFriendly??=target[..cut];
                }
            }
            else if(type==33&&length>6){int at=data+6;f.MdnsName??=Local(ReadName(m,ref at));if(service!=null)f.Services.Add(service);}
            else if(type==16)
            {
                if(service!=null)f.Services.Add(service);
                for(int at=data;at<data+length;)
                {
                    int n=m[at++];if(at+n>data+length)break;var pair=Encoding.UTF8.GetString(m,at,n);at+=n;
                    int eq=pair.IndexOf('=');if(eq<=0)continue;
                    string key=pair[..eq].ToLowerInvariant(),value=pair[(eq+1)..].Trim();if(value.Length==0)continue;
                    switch(key)
                    {
                        case "fn":f.MdnsFriendly=value;break;
                        case "md":case "ty":case "model":case "usb_mdl":case "am":f.MdnsModel??=value;break;
                        case "usb_mfg":case "manufacturer":f.MdnsMaker??=value;break;
                    }
                }
            }
        }
    }
    static string Local(string name)=>name.EndsWith(".local",StringComparison.OrdinalIgnoreCase)?name[..^6]:name;

    internal static string ReadName(byte[] m,ref int i)
    {
        var labels=new List<string>();int at=i,jumps=0;bool jumped=false;
        while(true)
        {
            if(at>=m.Length)throw new InvalidDataException();
            int length=m[at];
            if(length==0){at++;break;}
            if((length&0xC0)==0xC0)
            {
                if(at+1>=m.Length||++jumps>16)throw new InvalidDataException();
                if(!jumped){i=at+2;jumped=true;}
                at=(length&0x3F)<<8|m[at+1];continue;
            }
            at++;if(at+length>m.Length)throw new InvalidDataException();
            labels.Add(Encoding.UTF8.GetString(m,at,length));at+=length;
        }
        if(!jumped)i=at;
        return string.Join(".",labels);
    }

    static async Task Ssdp(IPAddress local,Func<IPEndPoint,Found> of,CancellationToken token)
    {
        using var udp=Socket(local);
        udp.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,BitConverter.ToInt32(local.GetAddressBytes(),0));
        var search=Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: ssdp:all\r\n\r\n");
        await udp.SendAsync(search,new IPEndPoint(IPAddress.Parse("239.255.255.250"),1900),token);
        await Collect(udp,TimeSpan.FromSeconds(2.5),(from,r)=>
        {
            if(of(from) is not {} f)return;
            foreach(var line in Encoding.ASCII.GetString(r).Split("\r\n"))
            {
                int colon=line.IndexOf(':');if(colon<=0)continue;
                string key=line[..colon].Trim().ToUpperInvariant(),value=line[(colon+1)..].Trim();
                if(key=="SERVER")f.Server??=value;
                else if(key=="LOCATION"&&f.Locations.Count<4&&!f.Locations.Contains(value))f.Locations.Add(value);
            }
        },token);
    }

    // The UPnP description, only from the device's own address, at most 64 KB.
    static async Task Describe(string ip,Found f,CancellationToken token)
    {
        foreach(var location in f.Locations)
        {
            if(!Uri.TryCreate(location,UriKind.Absolute,out var uri)||uri.Scheme!=Uri.UriSchemeHttp||uri.Host!=ip)continue;
            using var time=CancellationTokenSource.CreateLinkedTokenSource(token);time.CancelAfter(TimeSpan.FromSeconds(2));
            using var response=await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,time.Token);
            if(!response.IsSuccessStatusCode)continue;
            await using var stream=await response.Content.ReadAsStreamAsync(time.Token);
            var buffer=new byte[64*1024];int read=0,n;
            while(read<buffer.Length&&(n=await stream.ReadAsync(buffer.AsMemory(read),time.Token))>0)read+=n;
            var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            using var reader=XmlReader.Create(new MemoryStream(buffer,0,read),new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null});
            try
            {
                reader.Read();
                while(!reader.EOF)
                {
                    if(reader.NodeType==XmlNodeType.Element&&reader.LocalName is "friendlyName" or "manufacturer" or "modelName" or "modelNumber" or "deviceType"&&!values.ContainsKey(reader.LocalName))
                    {var name=reader.LocalName;var text=reader.ReadElementContentAsString().Trim();if(text.Length>0)values[name]=text;}
                    else reader.Read();
                }
            }
            catch(XmlException)when(values.Count>0){} // a description cut at 64 KB keeps what was read
            f.FriendlyName??=values.GetValueOrDefault("friendlyName");f.Manufacturer??=values.GetValueOrDefault("manufacturer");
            f.Model??=values.GetValueOrDefault("modelName")??values.GetValueOrDefault("modelNumber");f.DeviceType??=values.GetValueOrDefault("deviceType");
            if(values.Count>0)return;
        }
    }
}
