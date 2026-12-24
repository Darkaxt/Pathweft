using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer;

// NET-38: Network Scanner, GlassWire's device list in Pathweft's palette and fonts. A scan asks
// every address of the adapter's /24 for its MAC address (ARP, the same request Windows makes
// before talking to a LAN device) and looks up a name; then the devices that answered are asked
// for their names and descriptions (NET-43, NetworkProbe.cs), and the maker comes from the IEEE
// registry shipped with Pathweft. Nothing is installed or sent beyond that. Devices are kept by MAC in the profile folder with first and last seen; a device not seen in the
// last scan shows dimmed as offline. Scans run only from the Scan button or the Auto-scan toggle
// (off by default, interval from NetworkPrefs).
public sealed class ScannerDevice
{
    public string Mac{get;set;}
    public string Ip{get;set;}
    public string Name{get;set;}
    // NET-43: what the device once told, kept with it.
    public string Vendor{get;set;}
    public string Model{get;set;}
    public string Type{get;set;}
    public string System{get;set;}
    public DateTimeOffset FirstSeen{get;set;}
    public DateTimeOffset LastSeen{get;set;}
    public bool Away{get;set;}
    public int Missed{get;set;}
}

internal sealed class ScannerState
{
    public List<ScannerDevice> Devices{get;set;}=new();
    public bool AutoScan{get;set;}
    public DateTimeOffset? LastScan{get;set;}
    static string File=>Path.Combine(Settings.Dir,"network-devices.json");
    internal static ScannerState Load()
    {
        try
        {
            var state=JsonSerializer.Deserialize<ScannerState>(System.IO.File.ReadAllText(File))??new();
            state.Devices??=new();
            return state;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException){return new();}
    }
    internal void Save()
    {
        try{Directory.CreateDirectory(Settings.Dir);System.IO.File.WriteAllText(File,JsonSerializer.Serialize(this));}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
    }
}

public sealed class ScannerRow
{
    public string Name{get;init;}
    public string Description{get;init;}
    public string System{get;init;}
    public string Type{get;init;}
    public string Glyph{get;init;}
    public string TypeTip=>(Type??"Device")+" · "+StateText;
    public string Ip{get;init;}
    public string Mac{get;init;}
    public bool Online{get;init;}
    // NET-58: GlassWire's status column, a filled dot when online and a ring when offline.
    public Brush Dot{get;init;}
    public Brush Ring{get;init;}
    public FontWeight NameWeight=>Online?FontWeights.SemiBold:FontWeights.Normal;
    public string LastSeenText{get;init;}
    public string FirstSeenText{get;init;}
    public string StateText=>Online?"Online":"Offline";
}

internal sealed partial class PerformancePanel
{
    // The adapters to scan and the scan itself; verification replaces both with fakes.
    internal static Func<IReadOnlyList<(string Name,string Address,int Prefix)>> ScannerAdapters=LocalAdapters;
    internal static Func<string,CancellationToken,Task<(string Ip,string Mac,string Name)[]>> ScanSource=ScanSubnet;
    // NET-43: the name and description probes and the adapter's gateway; verification replaces them with fakes.
    static readonly Func<string,(string Ip,string Mac)[],CancellationToken,Task<IReadOnlyDictionary<string,ScannerInfo>>> RealProbe=ScannerProbes.Probe;
    static readonly Func<string,CancellationToken,Task<(string Ip,string Mac,string Name)[]>> RealScan=ScanSubnet;
    internal static Func<string,(string Ip,string Mac)[],CancellationToken,Task<IReadOnlyDictionary<string,ScannerInfo>>> ScannerProbe=RealProbe;
    internal static Func<string,string> ScannerGateway=ScannerProbes.Gateway;
    readonly Grid scannerPage=new(){Margin=new(0,10,0,0)};
    readonly ComboBox scannerAdapter=new(){MinWidth=200,MinHeight=32};
    readonly Button scannerScan=new(),scannerAuto=new();
    readonly TextBox scannerSearch=new(){MinWidth=200,MinHeight=32};
    readonly TextBlock scannerAgo=new(){FontSize=12,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,12,6)};
    readonly TextBlock scannerStatus=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,0)};
    readonly ListView scannerList=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    readonly DispatcherTimer scannerTimer=new(){Interval=TimeSpan.FromMinutes(10)};
    (string Name,string Address,int Prefix)[] scannerAdapters=[];
    ScannerState scannerState;
    CancellationTokenSource scannerCancel;Task scannerWork=Task.CompletedTask;bool scanning;
#if DEBUG
    internal Task ScanForVerification(){Scan();return scannerWork;}
    internal ScannerRow[] ScannerRowsForVerification=>scannerList.ItemsSource as ScannerRow[]??[];
    internal string ScannerStatusForVerification=>scannerStatus.Text;
    internal Grid ScannerPageForVerification=>scannerPage;
    internal void ResetScannerForVerification(){scannerState=null;}
    internal void ReloadScannerForVerification(){scannerState=ScannerState.Load();ShowScanner();}
    internal Brush ScannerForegroundForVerification(ScannerRow row)=>(scannerList.ItemContainerGenerator.ContainerFromItem(row) as Control)?.Foreground;
#endif

    void BuildScanner()
    {
        foreach(var height in new[]{GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star)})scannerPage.RowDefinitions.Add(new(){Height=height});
        var bar=new DockPanel{LastChildFill=true};scannerPage.Children.Add(bar);
        FrameworkElement Captioned(string caption,FrameworkElement control)
        {
            var group=new StackPanel{Margin=new(0,0,16,6),VerticalAlignment=VerticalAlignment.Bottom};
            var text=new TextBlock{Text=caption,FontSize=11,Margin=new(0,0,0,3)};text.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            group.Children.Add(text);control.Margin=new Thickness(0);group.Children.Add(control);
            DockPanel.SetDock(group,Dock.Left);bar.Children.Add(group);return group;
        }
        scannerAdapter.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(scannerAdapter,"Network adapter");
        scannerAdapter.SelectionChanged+=(_,_)=>ShowScanner();
        Captioned("Adapter",scannerAdapter);
        scannerSearch.SetResourceReference(StyleProperty,"PerformanceFilter");scannerSearch.Tag="Search devices";
        AutomationProperties.SetName(scannerSearch,"Search devices");scannerSearch.TextChanged+=(_,_)=>ShowScanner();
        Captioned("Search",scannerSearch);
        NetworkToggle(scannerScan,"Scan","Scan the network for devices","");scannerScan.VerticalAlignment=VerticalAlignment.Bottom;scannerScan.Click+=(_,_)=>Scan();
        DockPanel.SetDock(scannerScan,Dock.Right);bar.Children.Add(scannerScan);
        NetworkToggle(scannerAuto,"Auto-scan","Scan every 10 minutes while Pathweft runs");scannerAuto.VerticalAlignment=VerticalAlignment.Bottom;
        scannerAuto.Click+=(_,_)=>{var state=scannerState??=ScannerState.Load();state.AutoScan=!state.AutoScan;state.Save();ShowScannerAuto();};
        DockPanel.SetDock(scannerAuto,Dock.Right);bar.Children.Add(scannerAuto);
        scannerAgo.SetResourceReference(TextBlock.ForegroundProperty,"Muted");scannerAgo.VerticalAlignment=VerticalAlignment.Bottom;scannerAgo.Margin=new Thickness(0,0,12,14);
        DockPanel.SetDock(scannerAgo,Dock.Right);bar.Children.Add(scannerAgo);
        bar.Children.Add(new Border());
        scannerStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Grid.SetRow(scannerStatus,1);scannerPage.Children.Add(scannerStatus);
        scannerList.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(scannerList,"Network devices");
        var item=new Style(typeof(ListViewItem)){BasedOn=Application.Current?.TryFindResource(typeof(ListViewItem)) as Style};
        // NET-58: online devices in the list's bright text, offline ones in the muted text (GlassWire's palette).
        var offline=new DataTrigger{Binding=new Binding("Online"),Value=false};offline.Setters.Add(new Setter(Control.ForegroundProperty,new DynamicResourceExtension("Muted")));item.Triggers.Add(offline);
        item.Setters.Add(new Setter(AutomationProperties.NameProperty,new MultiBinding{StringFormat="{0}, {1}, {2}, {3}, {4}",Bindings={new Binding("Name"),new Binding("Description"),new Binding("Ip"),new Binding("Mac"),new Binding("StateText")}}));
        scannerList.ItemContainerStyle=item;
        var view=new GridView{AllowsColumnReorder=false};
        // NET-43, NET-58: GlassWire's columns: status, type icon, Name, Description, System, IP, MAC, Last Seen, First Seen.
        view.Columns.Add(new GridViewColumn{Header="",CellTemplate=StatusCell(),Width=26});
        view.Columns.Add(new GridViewColumn{Header="Type",CellTemplate=DeviceCell(),Width=48});
        view.Columns.Add(new GridViewColumn{Header="Name",CellTemplate=NameCell(),Width=200});
        view.Columns.Add(new GridViewColumn{Header="Description",CellTemplate=TextCell("Description"),Width=200});
        view.Columns.Add(new GridViewColumn{Header="System",DisplayMemberBinding=new Binding("System"),Width=90});
        view.Columns.Add(new GridViewColumn{Header="IP",DisplayMemberBinding=new Binding("Ip"),Width=120});
        view.Columns.Add(new GridViewColumn{Header="MAC",DisplayMemberBinding=new Binding("Mac"),Width=150});
        view.Columns.Add(new GridViewColumn{Header="Last Seen",DisplayMemberBinding=new Binding("LastSeenText"),Width=150});
        view.Columns.Add(new GridViewColumn{Header="First Seen",DisplayMemberBinding=new Binding("FirstSeenText"),Width=150});
        scannerList.View=view;Grid.SetRow(scannerList,2);scannerPage.Children.Add(scannerList);
        scannerTimer.Tick+=(_,_)=>{if(ScannerScheduled&&!scanning){LoadScanner();Scan();}};
    }

    // NET-58: the status dot, filled when the device answered the last scan, a ring when it did not.
    static DataTemplate StatusCell()
    {
        var dot=new FrameworkElementFactory(typeof(System.Windows.Shapes.Ellipse));dot.SetValue(FrameworkElement.WidthProperty,7d);dot.SetValue(FrameworkElement.HeightProperty,7d);
        dot.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);dot.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        dot.SetBinding(System.Windows.Shapes.Shape.FillProperty,new Binding("Dot"));dot.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new Binding("Ring"));dot.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty,1.2d);
        dot.SetBinding(FrameworkElement.ToolTipProperty,new Binding("StateText"));
        return new DataTemplate{VisualTree=dot};
    }

    // The device type's icon.
    static DataTemplate DeviceCell()
    {
        var glyph=new FrameworkElementFactory(typeof(TextBlock));glyph.SetBinding(TextBlock.TextProperty,new Binding("Glyph"));glyph.SetValue(TextBlock.FontFamilyProperty,new FontFamily("Segoe Fluent Icons"));
        glyph.SetValue(TextBlock.FontSizeProperty,18d);glyph.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);glyph.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        glyph.SetBinding(FrameworkElement.ToolTipProperty,new Binding("TypeTip"));
        return new DataTemplate{VisualTree=glyph};
    }

    // NET-58: the name, semibold while the device is online.
    static DataTemplate NameCell()
    {
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("Name"));text.SetBinding(FrameworkElement.ToolTipProperty,new Binding("Name"));
        text.SetBinding(TextBlock.FontWeightProperty,new Binding("NameWeight"));
        text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        return new DataTemplate{VisualTree=text};
    }

    // NET-58: a device is online when it answered the last scan (a scan sets its LastSeen to the scan's
    // time), so the state survives a restart of Pathweft.
    static bool Online(ScannerState state,ScannerDevice d)=>state?.LastScan is {} last&&d.LastSeen>=last;

    // The adapters and the stored devices; a scan never starts here.
    void LoadScanner()
    {
        if(disposed)return;
        scannerState??=ScannerState.Load();
        var previous=scannerAdapter.SelectedItem as string;
        try{scannerAdapters=ScannerAdapters().ToArray();}
        catch(NetworkInformationException error){scannerAdapters=[];scannerStatus.Text=error.Message;}
        scannerAdapter.ItemsSource=scannerAdapters.Select(a=>$"{a.Name} · {a.Address}/{a.Prefix}").ToArray();
        int index=Array.FindIndex(scannerAdapters,a=>$"{a.Name} · {a.Address}/{a.Prefix}"==previous);
        scannerAdapter.SelectedIndex=scannerAdapters.Length==0?-1:Math.Max(0,index);
        scannerScan.IsEnabled=scannerAdapters.Length>0&&!scanning;
        const string noAdapter="No connected IPv4 network adapter to scan.";
        if(scannerAdapters.Length==0)scannerStatus.Text=noAdapter;else if(scannerStatus.Text==noAdapter)scannerStatus.Text="";
        ShowScannerAuto();ShowScanner();
    }

    void ShowScannerAuto()
    {
        bool on=scannerState?.AutoScan==true;
        scannerAuto.Tag=on?"on":null;AutomationProperties.SetItemStatus(scannerAuto,on?"On":"Off");
        ApplyScannerSchedule();
    }

    void Scan()
    {
        if(disposed||scanning)return;
        if(scannerAdapters.Length==0)LoadScanner();
        int index=scannerAdapter.SelectedIndex;
        if(index<0||index>=scannerAdapters.Length)return;
        scannerCancel?.Cancel();var cancel=scannerCancel=new CancellationTokenSource();
        scannerWork=ScanAsync(scannerAdapters[index],cancel.Token);
    }

    async Task ScanAsync((string Name,string Address,int Prefix) adapter,CancellationToken token)
    {
        scanning=true;scannerScan.IsEnabled=false;scannerStatus.Text=$"Scanning {adapter.Name}…";
        try
        {
            var found=await ScanSource(adapter.Address,token);
            if(token.IsCancellationRequested||disposed)return;
            // NET-43: ask the devices that answered for their names. A fake scan is never followed by real probes.
            IReadOnlyDictionary<string,ScannerInfo> answers=new Dictionary<string,ScannerInfo>();
            bool realProbe=ScannerProbe==RealProbe;
            if(found.Length>0&&(!realProbe||ScanSource==RealScan))
            {
                scannerStatus.Text=$"Asking {found.Length} device{(found.Length==1?"":"s")} for their names…";
                answers=await ScannerProbe(adapter.Address,found.Select(f=>(f.Ip,f.Mac)).ToArray(),token);
                if(token.IsCancellationRequested||disposed)return;
            }
            string gateway=null;
            try{gateway=ScannerGateway(adapter.Address);}catch(NetworkInformationException){}
            var state=scannerState??=ScannerState.Load();
            var knownBefore=state.Devices.Select(d=>d.Mac).Where(m=>!string.IsNullOrEmpty(m)).ToArray();
            var previousScan=state.LastScan;
            var now=DateTimeOffset.UtcNow;
            foreach(var (ip,mac,dns) in found)
            {
                var device=state.Devices.FirstOrDefault(d=>string.Equals(d.Mac,mac,StringComparison.OrdinalIgnoreCase));
                if(device==null)state.Devices.Add(device=new ScannerDevice{Mac=mac,FirstSeen=now});
                device.Ip=ip;device.LastSeen=now;
                var info=answers.TryGetValue(ip,out var a)?a:new ScannerInfo();
                string name=info.FriendlyName??info.MdnsName??info.NetBios??(string.IsNullOrEmpty(dns)||dns=="Generic"?null:dns);
                if(name!=null)device.Name=name;
                bool isPrivate=NetworkVendors.Private(mac);
                device.Vendor=NetworkVendors.Vendor(mac)??Clean(info.Manufacturer)??device.Vendor;
                if(info.Model!=null)device.Model=info.Model;
                var (type,system)=ScannerRules.Classify(device.Name,info,device.Vendor,isPrivate,ip==gateway);
                if(type!=null&&(device.Type==null||type!="Phone"||ip==gateway))device.Type=type;
                if(system!=null)device.System=system;
            }
            var changes=NetworkDevices.Compare(state,knownBefore,found.Select(f=>f.Mac).ToArray(),previousScan,NetworkPrefs.Shared.OnlyUnknownDevices);
            state.LastScan=now;state.Save();
            if(NetworkAlertOn("device")&&changes.Count>0)
                foreach(var c in changes.Take(50))
                {
                    if(disposed)break;
                    string what=c.Joined?"joined":"left";
                    await AddNetworkEventAsync("device",false,$"{what}|{c.Device.Mac}",new{what,name=DeviceName(c.Device),address=c.Device.Ip,mac=c.Device.Mac,maker=c.Device.Vendor});
                }
            scannerStatus.Text=$"{found.Length} device{(found.Length==1?"":"s")} answered on {adapter.Name}.";
        }
        catch(Exception error)when(error is SocketException or NetworkInformationException or InvalidOperationException){scannerStatus.Text=error.Message;}
        catch(OperationCanceledException){}
        finally{scanning=false;scannerScan.IsEnabled=scannerAdapters.Length>0;}
        ShowScanner();
    }

    // A maker's name from a device's own answer, without the legal form.
    static string Clean(string maker)
    {
        if(string.IsNullOrWhiteSpace(maker))return null;
        foreach(var tail in new[]{" Electronics"," Corporation"," Corp."," Co., Ltd."," Co.,Ltd."," Inc."," Inc"," Ltd."," Ltd"," GmbH"," Limited"})
            if(maker.EndsWith(tail,StringComparison.OrdinalIgnoreCase)){maker=maker[..^tail.Length];break;}
        maker=maker.Trim().TrimEnd(',');
        return maker.Length>2&&maker==maker.ToUpperInvariant()?char.ToUpperInvariant(maker[0])+maker[1..].ToLowerInvariant():maker;
    }

    // NET-43: the name falls back to the type and then the maker; the description is "maker, model".
    static string DeviceName(ScannerDevice d)=>!string.IsNullOrEmpty(d.Name)&&d.Name!="Generic"?d.Name:d.Type??d.Vendor??"Unknown device";
    static string DeviceDescription(ScannerDevice d)
    {
        string maker=d.Vendor??(NetworkVendors.Private(d.Mac)?"Private MAC address":null);
        string model=d.Model!=null&&maker!=null&&d.Model.StartsWith(maker,StringComparison.OrdinalIgnoreCase)?d.Model[maker.Length..].Trim():d.Model;
        return string.Join(", ",new[]{maker,model}.Where(x=>!string.IsNullOrEmpty(x)));
    }

    void ShowScanner()
    {
        var state=scannerState;
        string search=scannerSearch.Text.Trim();
        IEnumerable<ScannerDevice> devices=state?.Devices??new List<ScannerDevice>();
        if(search.Length>0)devices=devices.Where(d=>DeviceName(d).Contains(search,StringComparison.CurrentCultureIgnoreCase)||DeviceDescription(d).Contains(search,StringComparison.CurrentCultureIgnoreCase)||(d.Ip??"").Contains(search)||(d.Mac??"").Contains(search,StringComparison.OrdinalIgnoreCase));
        var online=TryFindResource("NetworkAllowed") as Brush??Brushes.LimeGreen;var offline=TryFindResource("Muted") as Brush??Brushes.Gray;
        scannerList.ItemsSource=devices.Select(d=>
        {
            bool on=Online(state,d);
            return new ScannerRow{Name=DeviceName(d),Description=DeviceDescription(d),System=d.System,Type=d.Type,Glyph=ScannerRules.Glyph(d.Type),Ip=d.Ip,Mac=d.Mac,Online=on,Dot=on?online:Brushes.Transparent,Ring=on?online:offline,LastSeenText=d.LastSeen.ToLocalTime().ToString("g"),FirstSeenText=d.FirstSeen.ToLocalTime().ToString("g")};
        }).OrderByDescending(r=>r.Online).ThenBy(r=>IpOrder(r.Ip)).ToArray();
        scannerAgo.Text=state?.LastScan is {} last?"Scanned "+Ago(DateTimeOffset.UtcNow-last):"Not scanned yet";
        ShowScannerCard();
    }

    static long IpOrder(string ip)=>IPAddress.TryParse(ip,out var address)&&address.AddressFamily==AddressFamily.InterNetwork?address.GetAddressBytes().Aggregate(0L,(n,b)=>n*256+b):long.MaxValue;
    static string Ago(TimeSpan span)=>span.TotalMinutes<1?"just now":span.TotalHours<1?$"{(int)span.TotalMinutes} min ago":span.TotalDays<1?$"{(int)span.TotalHours} h ago":$"{(int)span.TotalDays} days ago";

    // NET-35: the Network Scanner widget, from the stored devices and the last scan.
    void ShowScannerCard()
    {
        if(scannerCard==null)return;
        var state=scannerState??=ScannerState.Load();
        int known=state.Devices.Count,online=state.Devices.Count(d=>Online(state,d));
        scannerCardValue.Text=state.LastScan==null?"—":$"{online} device{(online==1?"":"s")}";
        scannerCardText.Text=state.LastScan is {} last?$"{known} known · scanned {Ago(DateTimeOffset.UtcNow-last)}":"Not scanned yet";
        int index=scannerAdapter.SelectedIndex;
        // NET-68: online against offline devices as a bar; the adapter moves to the tooltip.
        ShowScannerWidgetBar(online,known,state.LastScan!=null);
        string text=$"Network Scanner {scannerCardValue.Text} · {scannerCardText.Text}";
        string adapter=index>=0&&index<scannerAdapters.Length?scannerAdapters[index].Name:null;
        AutomationProperties.SetName(scannerCard,text);
        scannerCard.ToolTip=text+(state.LastScan!=null?$"\n{online:N0} online, {known-online:N0} offline":"")+(adapter!=null?"\nAdapter: "+adapter:"")+"\nThe devices on your local network, with first and last seen.";
    }

    // Connected adapters with an IPv4 unicast address, not loopback or tunnels.
    static IReadOnlyList<(string Name,string Address,int Prefix)> LocalAdapters()=>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n=>n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .SelectMany(n=>n.GetIPProperties().UnicastAddresses.Where(u=>u.Address.AddressFamily==AddressFamily.InterNetwork&&u.PrefixLength<=30).Select(u=>(n.Name,u.Address.ToString(),u.PrefixLength)))
            .ToArray();

    [DllImport("iphlpapi.dll",ExactSpelling=true)]
    static extern int SendARP(uint destination,uint source,byte[] mac,ref int length);

    // ARP for every address of the /24 holding address, in parallel per NetworkPrefs, then an optional reverse name lookup.
    static async Task<(string Ip,string Mac,string Name)[]> ScanSubnet(string address,CancellationToken token)
    {
        var prefs=NetworkPrefs.Shared;
        int parallel=Math.Max(1,prefs.ScanParallel);bool reverseDns=prefs.ReverseDns;
        var bytes=IPAddress.Parse(address).GetAddressBytes();
        var found=new System.Collections.Concurrent.ConcurrentBag<(string,string,string)>();
        using var gate=new SemaphoreSlim(parallel);
        var work=Enumerable.Range(1,254).Select(async host=>
        {
            await gate.WaitAsync(token);
            try
            {
                var target=new IPAddress(new[]{bytes[0],bytes[1],bytes[2],(byte)host});
                var mac=await Task.Run(()=>
                {
                    var buffer=new byte[6];int length=buffer.Length;
                    return SendARP(BitConverter.ToUInt32(target.GetAddressBytes(),0),0,buffer,ref length)==0&&length==6?string.Join(":",buffer.Select(b=>b.ToString("X2"))):null;
                },token);
                if(mac==null)return;
                string name=null;
                if(reverseDns)
                {
                    try
                    {
                        var entry=await Dns.GetHostEntryAsync(target).WaitAsync(TimeSpan.FromSeconds(1.5),token);
                        if(!string.IsNullOrEmpty(entry.HostName)&&entry.HostName!=target.ToString())name=entry.HostName;
                    }
                    catch(Exception error)when(error is SocketException or TimeoutException or ArgumentException){}
                }
                found.Add((target.ToString(),mac,name));
            }
            finally{gate.Release();}
        }).ToArray();
        await Task.WhenAll(work);
        return found.ToArray();
    }
}
