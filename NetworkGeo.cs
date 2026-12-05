using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileExplorer;

// NET-40: country lookups from data shipped inside Pathweft (vendor/NetworkData, built by
// scripts/build-network-data.py): DB-IP IP to Country Lite (CC BY 4.0, "IP Geolocation by DB-IP"),
// Natural Earth outlines (public domain) and flag icons. Nothing is asked online; private,
// documentation, LAN and Tailscale addresses have no country.
internal static class NetworkGeo
{
    sealed class Table
    {
        internal string[] Codes=[];
        internal uint[] Starts4=[];internal ushort[] Codes4=[];
        internal ulong[] Starts6=[];internal ushort[] Codes6=[];
    }
    static readonly Lazy<Table> table=new(LoadTable);
    static readonly Lazy<Dictionary<string,(Geometry Shape,System.Windows.Point Label)>> shapes=new(LoadShapes);
    static readonly Dictionary<string,ImageSource> flags=new(StringComparer.OrdinalIgnoreCase);

    static Stream Resource(string name)=>typeof(NetworkGeo).Assembly.GetManifestResourceStream("FileExplorer.NetworkData."+name)
        ??throw new InvalidOperationException("Pathweft's network data is missing: "+name);

    static Table LoadTable()
    {
        using var gz=new GZipStream(Resource("ip-country.bin.gz"),CompressionMode.Decompress);
        using var reader=new BinaryReader(new BufferedStream(gz,1<<16));
        if(Encoding.ASCII.GetString(reader.ReadBytes(8))!="PWGEO1\0\0")throw new InvalidDataException("Unknown country table.");
        uint n4=reader.ReadUInt32(),n6=reader.ReadUInt32();int ncc=reader.ReadUInt16();
        var t=new Table{Codes=new string[ncc],Starts4=new uint[n4],Codes4=new ushort[n4],Starts6=new ulong[n6],Codes6=new ushort[n6]};
        for(int i=0;i<ncc;i++)t.Codes[i]=Encoding.ASCII.GetString(reader.ReadBytes(2));
        for(int i=0;i<n4;i++){t.Starts4[i]=reader.ReadUInt32();t.Codes4[i]=reader.ReadUInt16();}
        for(int i=0;i<n6;i++){t.Starts6[i]=reader.ReadUInt64();t.Codes6[i]=reader.ReadUInt16();}
        return t;
    }

    // The ISO 3166 alpha-2 code of a public address, or null.
    internal static string Country(string address)=>IPAddress.TryParse(address,out var ip)?Country(ip):null;
    internal static string Country(IPAddress ip)
    {
        if(ip.IsIPv4MappedToIPv6)ip=ip.MapToIPv4();
        if(!Public(ip))return null;
        var t=table.Value;
        ushort code;
        if(ip.AddressFamily==AddressFamily.InterNetwork)
        {
            var b=ip.GetAddressBytes();uint v=(uint)b[0]<<24|(uint)b[1]<<16|(uint)b[2]<<8|b[3];
            int i=Array.BinarySearch(t.Starts4,v);if(i<0)i=~i-1;if(i<0)return null;code=t.Codes4[i];
        }
        else
        {
            var b=ip.GetAddressBytes();ulong v=0;for(int k=0;k<8;k++)v=v<<8|b[k];
            int i=Array.BinarySearch(t.Starts6,v);if(i<0)i=~i-1;if(i<0)return null;code=t.Codes6[i];
        }
        return code<t.Codes.Length?t.Codes[code]:null;
    }

    // Private, loopback, link-local, CGNAT and Tailscale, multicast and documentation ranges have no country.
    internal static bool Public(IPAddress ip)
    {
        if(IPAddress.IsLoopback(ip))return false;
        var b=ip.GetAddressBytes();
        if(ip.AddressFamily==AddressFamily.InterNetwork)
            return !(b[0]==10||b[0]==0||b[0]>=224||b[0]==172&&b[1]>=16&&b[1]<32||b[0]==192&&b[1]==168||b[0]==169&&b[1]==254||b[0]==100&&b[1]>=64&&b[1]<128
                ||b[0]==192&&b[1]==0&&b[2]==2||b[0]==198&&b[1]==51&&b[2]==100||b[0]==203&&b[1]==0&&b[2]==113||b[0]==198&&(b[1]==18||b[1]==19));
        if(ip.AddressFamily!=AddressFamily.InterNetworkV6)return false;
        return (b[0]&0xE0)==0x20&&!(b[0]==0x20&&b[1]==0x01&&b[2]==0x0D&&b[3]==0xB8);
    }

    // The country's name in the user's language where Windows knows it.
    internal static string Name(string code)
    {
        if(string.IsNullOrEmpty(code))return "Unknown";
        try{return new RegionInfo(code).DisplayName;}catch(ArgumentException){return code;}
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern int GetUserDefaultGeoName(StringBuilder name,int count);
    // Windows' location setting (Settings > Time & language > Region).
    internal static string Home()
    {
        try{var name=new StringBuilder(16);if(GetUserDefaultGeoName(name,name.Capacity)>0&&name.Length==2)return name.ToString().ToUpperInvariant();}
        catch(EntryPointNotFoundException){}
        try{return RegionInfo.CurrentRegion.TwoLetterISORegionName;}catch(ArgumentException){return null;}
    }

    // NET-39: the outlines in the map's projection (Miller, 1000 wide), with a label point.
    internal static IReadOnlyDictionary<string,(Geometry Shape,System.Windows.Point Label)> Shapes=>shapes.Value;
    static Dictionary<string,(Geometry,System.Windows.Point)> LoadShapes()
    {
        var result=new Dictionary<string,(Geometry,System.Windows.Point)>(StringComparer.OrdinalIgnoreCase);
        using var reader=new StreamReader(new GZipStream(Resource("countries.tsv.gz"),CompressionMode.Decompress),Encoding.UTF8);
        string line;
        while((line=reader.ReadLine())!=null)
        {
            var parts=line.Split('\t');if(parts.Length<4)continue;
            var geometry=Geometry.Parse("F0 "+parts[3]);geometry.Freeze();
            result[parts[0]]=(geometry,new(double.Parse(parts[1],CultureInfo.InvariantCulture),double.Parse(parts[2],CultureInfo.InvariantCulture)));
        }
        return result;
    }

    internal static ImageSource Flag(string code)
    {
        if(string.IsNullOrEmpty(code))return null;
        lock(flags)
        {
            if(flags.TryGetValue(code,out var known))return known;
            ImageSource image=null;
            using(var zip=new ZipArchive(Resource("flags.zip"),ZipArchiveMode.Read))
            {
                var entry=zip.GetEntry(code.ToLowerInvariant()+".png");
                if(entry!=null)
                {
                    using var stream=entry.Open();var copy=new MemoryStream();stream.CopyTo(copy);copy.Position=0;
                    var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=copy;bitmap.EndInit();bitmap.Freeze();image=bitmap;
                }
            }
            return flags[code]=image;
        }
    }
}

// NET-43: the maker of a MAC address from the IEEE registry shipped with Pathweft, already
// translated to everyday brand names by vendor/NetworkData/vendor-brands.tsv at build time.
internal static class NetworkVendors
{
    static readonly Lazy<Dictionary<string,string>> registry=new(()=>
    {
        var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        using var stream=typeof(NetworkVendors).Assembly.GetManifestResourceStream("FileExplorer.NetworkData.oui.tsv.gz")??throw new InvalidOperationException("Pathweft's MAC registry is missing.");
        using var reader=new StreamReader(new GZipStream(stream,CompressionMode.Decompress),Encoding.UTF8);
        string line;
        while((line=reader.ReadLine())!=null){int tab=line.IndexOf('\t');if(tab>0)map[line[..tab]]=line[(tab+1)..];}
        return map;
    });

    // The locally administered bit: phones and computers use random ("private") addresses.
    internal static bool Private(string mac)=>Hex(mac) is {Length:>=2} h&&(Convert.ToInt32(h[..2],16)&2)!=0;

    internal static string Vendor(string mac)
    {
        var h=Hex(mac);if(h==null||h.Length<6)return null;
        var map=registry.Value;
        // MA-S (36 bits), then MA-M (28 bits), then MA-L (24 bits).
        foreach(int n in new[]{9,7,6})if(h.Length>=n&&map.TryGetValue(h[..n],out var v))return v;
        return null;
    }

    static string Hex(string mac)
    {
        if(string.IsNullOrEmpty(mac))return null;
        var s=new StringBuilder(12);foreach(char c in mac)if(Uri.IsHexDigit(c))s.Append(char.ToUpperInvariant(c));
        return s.Length==12?s.ToString():null;
    }
}
