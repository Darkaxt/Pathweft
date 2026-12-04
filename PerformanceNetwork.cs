using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer;

// NET-10: the Network card and its analysis view, fed by the network monitor
// service (NET-07 pipe). Live per-app rates, per-app history with drill-down to
// hosts, the Internet/LAN/Tailscale/Local split, and recorded gaps drawn as gaps.
internal sealed partial class PerformancePanel
{
    internal const int Network=5;
    NetworkClient networkClient=NetworkClient.Shared;
    readonly DispatcherTimer networkTimer=new(){Interval=TimeSpan.FromSeconds(2)};
    readonly Queue<(DateTimeOffset Time,double? Value)> networkHistory=new();
    (double In,double Out)? networkRate;string networkIssue="Connecting to the network service";
    Task networkPoll=Task.CompletedTask;bool networkPolling;
    readonly Grid networkView=new();
    readonly TextBlock networkTitle=new(){FontSize=18,FontWeight=FontWeights.SemiBold,Text="Network"};
    readonly ComboBox networkRange=new(){MinWidth=150};
    readonly NetworkChart networkChart=new(){MinHeight=170,Margin=new(0,10,0,6)};
    readonly TextBlock networkSplit=new(){FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new(0,2,0,6)};
    readonly ListView networkApps=new(){MinHeight=90,BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    readonly ListView networkHosts=new(){MinHeight=70,BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    readonly TextBlock networkHostsTitle=new(){FontSize=12,FontWeight=FontWeights.SemiBold,Margin=new(0,8,0,2)};
    readonly TextBlock networkStatus=new(){FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new(0,6,0,0)};
    CancellationTokenSource networkCancel;Task networkLoad=Task.CompletedTask;
    long? networkApp;string networkAppName,networkAppKind;bool networkChoosing;
    internal static readonly string[] NetworkRanges={"Live (last 10 seconds)","Last hour","Last 24 hours","Last 7 days","Last 30 days","Last 12 months"};
#if DEBUG
    internal Task NetworkLoadForVerification=>networkLoad;
    internal Task NetworkPollForVerification=>networkPoll;
    internal string NetworkStatusForVerification=>networkStatus.Text;
    internal string NetworkSplitForVerification=>networkSplit.Text;
    internal string NetworkCardForVerification=>values[Network].Text+" | "+subtitles[Network].Text;
    internal NetworkAppRow[] NetworkAppsForVerification=>networkApps.ItemsSource as NetworkAppRow[]??[];
    internal NetworkHostRow[] NetworkHostsForVerification=>networkHosts.ItemsSource as NetworkHostRow[]??[];
    internal NetworkChart NetworkChartForVerification=>networkChart;
    internal void NetworkRangeForVerification(int index)=>networkRange.SelectedIndex=index;
    internal void NetworkAppForVerification(int index)=>networkApps.SelectedIndex=index;
    internal Task NetworkPollNowForVerification(){PollNetwork();return networkPoll;}
#endif

    void BuildNetwork()
    {
        foreach(var height in new[]{GridLength.Auto,GridLength.Auto,new GridLength(3,GridUnitType.Star),GridLength.Auto,new GridLength(2,GridUnitType.Star),GridLength.Auto,new GridLength(2,GridUnitType.Star),GridLength.Auto})networkView.RowDefinitions.Add(new(){Height=height});
        var heading=new DockPanel();
        var back=Action("Back to files",()=>Select(-1));DockPanel.SetDock(back,Dock.Right);heading.Children.Add(back);
        var title=new StackPanel();var category=new TextBlock{Text="System analysis",FontSize=11};category.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        title.Children.Add(category);title.Children.Add(networkTitle);heading.Children.Add(title);
        networkView.Children.Add(heading);
        var controls=new WrapPanel{Margin=new(0,10,0,0)};Grid.SetRow(controls,1);networkView.Children.Add(controls);
        networkRange.ItemsSource=NetworkRanges;networkRange.SelectedIndex=0;networkRange.MinHeight=32;networkRange.Margin=new Thickness(0,0,10,6);
        networkRange.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(networkRange,"Network time range");networkRange.ToolTip="Network time range";
        controls.Children.Add(networkRange);
        var refresh=Action("",()=>{networkClient.ForgetAbsence();LoadNetwork();});refresh.FontFamily=new("Segoe Fluent Icons");refresh.FontSize=13;refresh.Width=refresh.MinWidth=32;refresh.Padding=new Thickness(0);refresh.Margin=new Thickness(0,0,10,6);
        AutomationProperties.SetName(refresh,"Refresh network analysis");refresh.ToolTip="Refresh network analysis";controls.Children.Add(refresh);
        var all=Action("All apps",()=>{networkApps.SelectedIndex=-1;});all.Margin=new Thickness(0,0,10,6);AutomationProperties.SetName(all,"Show all apps");controls.Children.Add(all);
        networkRange.SelectionChanged+=(_,_)=>{networkApp=null;networkAppName=null;networkAppKind=null;LoadNetwork();};
        Grid.SetRow(networkChart,2);networkView.Children.Add(networkChart);
        networkSplit.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=networkSplit});
        Grid.SetRow(networkSplit,3);networkView.Children.Add(networkSplit);
        void Table(ListView list,string name,int row)
        {
            list.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(list,name);
            VirtualizingPanel.SetIsVirtualizing(list,true);VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);ScrollViewer.SetCanContentScroll(list,true);
            Grid.SetRow(list,row);networkView.Children.Add(list);
        }
        Table(networkApps,"Network apps",4);
        networkHostsTitle.Text="Hosts";Grid.SetRow(networkHostsTitle,5);networkView.Children.Add(networkHostsTitle);
        Table(networkHosts,"Network hosts",6);
        networkStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");networkStatus.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=networkStatus});
        Grid.SetRow(networkStatus,7);networkView.Children.Add(networkStatus);
        BuildNetworkDigest(8);
        networkApps.SelectionChanged+=(_,_)=>
        {
            if(networkChoosing)return;
            var row=networkApps.SelectedItem as NetworkAppRow;
            if(row?.App==networkApp)return;
            networkApp=row?.App;networkAppName=row?.Name;networkAppKind=row?.Kind;LoadNetwork(appsToo:false);
        };
        networkTimer.Tick+=(_,_)=>PollNetwork();
        IsVisibleChanged+=(_,_)=>{if(Showing){networkTimer.Start();PollNetwork();}else networkTimer.Stop();};
    }

    bool NetworkLive=>networkRange.SelectedIndex<=0;

    void ConfigureNetworkTables()
    {
        var apps=new GridView{AllowsColumnReorder=false};
        void Column(GridView view,string title,string property,double width)=>view.Columns.Add(new GridViewColumn{Header=title,DisplayMemberBinding=new Binding(property),Width=width});
        Column(apps,"App","Name",260);
        if(NetworkLive){Column(apps,"Down/s","DownText",110);Column(apps,"Up/s","UpText",110);}
        else{Column(apps,"Down","DownText",110);Column(apps,"Up","UpText",110);Column(apps,"Total","TotalText",110);Column(apps,"Tailscale","TailscaleText",110);Column(apps,"Local","LocalText",100);}
        networkApps.View=apps;
        var hosts=new GridView{AllowsColumnReorder=false};
        Column(hosts,"Host","Host",240);Column(hosts,"Address","Address",190);Column(hosts,"Scope","Scope",90);Column(hosts,"Ports","Ports",120);Column(hosts,"Down","DownText",100);Column(hosts,"Up","UpText",100);
        networkHosts.View=hosts;
    }

    // The card polls live(10) every 2 s while the panel shows; the open view's live
    // table follows the same answer.
    void PollNetwork()
    {
        if(disposed||networkPolling||!Showing)return;
        networkPolling=true;networkPoll=PollNetworkAsync();
    }
    async Task PollNetworkAsync()
    {
        try
        {
            JsonElement? live=null;string issue=null;
            try{live=await networkClient.RequestAsync("live",new{seconds=10},CancellationToken.None);}
            catch(InvalidOperationException error){issue=error.Message;}
            if(disposed)return;
            var now=DateTimeOffset.UtcNow;
            if(live is {} answer)
            {
                var rows=NetworkAppRow.ParseLive(answer);
                double rx=rows.Where(r=>r.Kind!="tunnel").Sum(r=>r.InRate),tx=rows.Where(r=>r.Kind!="tunnel").Sum(r=>r.OutRate);
                networkRate=(rx,tx);
                long lag=answer.TryGetProperty("lag_s",out var l)&&l.ValueKind==JsonValueKind.Number?l.GetInt64():0;
                networkIssue=answer.TryGetProperty("latest",out var latest)&&latest.ValueKind==JsonValueKind.Null?"No traffic recorded yet":lag>30?$"Last record {lag:N0} s ago":null;
                if(selected==Network&&NetworkLive)ShowNetworkApps(rows);
            }
            else{networkRate=null;networkIssue=issue??networkClient.LastError??"The network monitor service is not running.";if(selected==Network&&NetworkLive)networkStatus.Text=networkIssue;}
            while(networkHistory.Count>0&&(networkHistory.Count>=1800||now-networkHistory.Peek().Time>=TimeSpan.FromHours(1)))networkHistory.Dequeue();
            networkHistory.Enqueue((now,networkRate is {} rate?rate.In+rate.Out:null));
            Refresh();
        }
        finally{networkPolling=false;}
    }

    void RefreshNetworkCard()
    {
        values[Network].Text=networkRate is {} rate?CardRate(rate.In+rate.Out):"—";
        subtitles[Network].Text=networkRate is {} r?$"↓ {CardRate(r.In)} · ↑ {CardRate(r.Out)}":networkIssue??"";
        if(networkRate!=null&&networkIssue!=null)subtitles[Network].Text+=" · "+networkIssue;
        buttons[Network].ToolTip="Network · "+values[Network].Text+" · "+subtitles[Network].Text+" · Internet, LAN and Tailscale traffic of all apps; loopback and Tailscale tunnel overhead excluded";
        graphs[Network].Set(networkHistory.ToArray());
    }

    void ShowNetwork()
    {
        details.Child=networkView;
        ConfigureNetworkTables();LoadNetwork();
        if(networkDigestState==null)CheckNetworkDigest();else ShowNetworkDigest();
    }

    void LoadNetwork(bool appsToo=true)
    {
        if(disposed||selected!=Network)return;
        networkCancel?.Cancel();var cancel=networkCancel=new CancellationTokenSource();
        if(appsToo)ConfigureNetworkTables();
        networkLoad=LoadNetworkAsync(appsToo,cancel.Token);
    }

    (DateTimeOffset Start,DateTimeOffset End) NetworkWindow()
    {
        var end=DateTimeOffset.UtcNow;
        return(end-(networkRange.SelectedIndex switch{0=>TimeSpan.FromMinutes(15),1=>TimeSpan.FromHours(1),2=>TimeSpan.FromHours(24),3=>TimeSpan.FromDays(7),4=>TimeSpan.FromDays(30),_=>TimeSpan.FromDays(365)}),end);
    }

    async Task LoadNetworkAsync(bool appsToo,CancellationToken token)
    {
        var (start,end)=NetworkWindow();
        long from=start.ToUnixTimeSeconds(),to=end.ToUnixTimeSeconds();
        networkTitle.Text=networkAppName==null?"Network":"Network · "+networkAppName;
        networkHostsTitle.Text=networkAppName==null?(NetworkLive?"Hosts · last minute":"Hosts"):networkAppKind=="guests"?"Hosts of "+networkAppName+": not recorded. Windows forwards guest traffic without a connection of its own; the totals come from the vEthernet adapter counters, once a minute":"Hosts of "+networkAppName+(NetworkLive?" · last minute":"");
        try
        {
            JsonElement? usage=null;
            if(appsToo)
            {
                usage=NetworkLive?await networkClient.RequestAsync("live",new{seconds=10},token):await networkClient.RequestAsync("usage",new{start=from,end=to},token);
                if(token.IsCancellationRequested)return;
                if(usage==null){ShowNetworkAbsent();return;}
                ShowNetworkApps(NetworkLive?NetworkAppRow.ParseLive(usage.Value):NetworkAppRow.ParseUsage(usage.Value));
            }
            var series=await networkClient.RequestAsync("series",new{start=from,end=to,app=networkApp},token);
            long hostsFrom=NetworkLive?to-60:from;
            var hosts=await networkClient.RequestAsync("hosts",new{start=hostsFrom,end=to,app=networkApp,limit=200},token);
            if(token.IsCancellationRequested)return;
            if(series==null||hosts==null){ShowNetworkAbsent();return;}
            var gaps=NetworkGap.Parse(series.Value);
            string tier=series.Value.TryGetProperty("tier",out var t)?t.GetString():"minute";
            networkChart.Set(NetworkChart.Buckets(series.Value,tier,start,end,gaps),tier);
            networkHosts.ItemsSource=NetworkHostRow.Parse(hosts.Value);
            var scopes=hosts.Value.TryGetProperty("scopes",out var s)?s:default;
            NetworkTraffic Scope(string name)=>scopes.ValueKind==JsonValueKind.Object&&scopes.TryGetProperty(name,out var v)?NetworkTraffic.Of(v):new(0,0);
            string Pair(NetworkTraffic x)=>$"↓ {MainWindow.Fmt(x.In)} ↑ {MainWindow.Fmt(x.Out)}";
            var split=$"Internet {Pair(Scope("internet"))} · LAN {Pair(Scope("lan"))} · Tailscale {Pair(Scope("tailscale"))}";
            if(usage is {} u&&!NetworkLive&&u.TryGetProperty("totals",out var totals)&&totals.TryGetProperty("loopback",out var loop))split+=$" · Local {Pair(NetworkTraffic.Of(loop))}";
            networkSplit.Text=(NetworkLive?"Last minute: ":"")+split;
            string coverage=series.Value.TryGetProperty("coverage_from",out var c)&&c.ValueKind==JsonValueKind.String?$" · recorded since {Label(c.GetString(),tier)}":"";
            string gapText=gaps.Length==0?"no gaps":$"{gaps.Length} gap{(gaps.Length==1?"":"s")}: "+string.Join(", ",gaps.Take(4).Select(g=>$"{NetworkGap.Describe(g.Reason)} {g.Start.ToLocalTime():g}–{g.End.ToLocalTime():t}"))+(gaps.Length>4?", …":"");
            networkStatus.Text=$"Graph: bytes per {tier} · {gapText}{coverage} · loopback and Tailscale tunnel overhead are not in the graph";
        }
        catch(InvalidOperationException error)when(!token.IsCancellationRequested){networkStatus.Text=error.Message;}
        catch(OperationCanceledException){}
    }

    static string Label(string key,string tier)=>tier is "minute" or "hour"&&DateTimeOffset.TryParse(key,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var time)?time.ToLocalTime().ToString("g"):key;

    void ShowNetworkAbsent()
    {
        networkApps.ItemsSource=null;networkHosts.ItemsSource=null;networkChart.Set([],"minute");networkSplit.Text="";
        networkStatus.Text=(networkClient.LastError??"The network monitor service is not running.")+" The Network view reads the Pathweft network monitor service installed with Pathweft.";
    }

    void ShowNetworkApps(NetworkAppRow[] rows)
    {
        networkChoosing=true;
        try
        {
            networkApps.ItemsSource=rows;
            if(networkApp is {} app)networkApps.SelectedItem=rows.FirstOrDefault(r=>r.App==app);
        }
        finally{networkChoosing=false;}
    }
}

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
    public string DownText=>Live?MainWindow.Fmt((long)InRate)+"/s":MainWindow.Fmt(In);
    public string UpText=>Live?MainWindow.Fmt((long)OutRate)+"/s":MainWindow.Fmt(Out);
    public string TotalText=>MainWindow.Fmt(In+Out);
    public string TailscaleText=>Tailscale==0?"":MainWindow.Fmt(Tailscale);
    public string LocalText=>Local==0?"":MainWindow.Fmt(Local);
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
    public long In{get;init;}
    public long Out{get;init;}
    public string DownText=>MainWindow.Fmt(In);
    public string UpText=>MainWindow.Fmt(Out);
    internal static NetworkHostRow[] Parse(JsonElement root)
    {
        if(!root.TryGetProperty("hosts",out var hosts)||hosts.ValueKind!=JsonValueKind.Array)return [];
        return hosts.EnumerateArray().Select(h=>
        {
            string ip=h.TryGetProperty("ip",out var i)?i.GetString():"",name=h.TryGetProperty("name",out var n)&&n.ValueKind==JsonValueKind.String?n.GetString():null;
            string ports=h.TryGetProperty("ports",out var p)&&p.ValueKind==JsonValueKind.Array?string.Join(", ",p.EnumerateArray().Take(6).Select(x=>x.ToString()))+(p.GetArrayLength()>6?", …":""):"";
            return new NetworkHostRow{Host=name??ip,Address=ip,Scope=h.TryGetProperty("scope",out var s)?s.GetString():"",Ports=ports,In=NetworkTraffic.Long(h,"in"),Out=NetworkTraffic.Long(h,"out")};
        }).ToArray();
    }
}

// Download and upload per bucket of the service's tier. A bucket with no rows is
// zero traffic, except inside a recorded gap, where it is unknown and drawn blank.
internal sealed class NetworkChart : FrameworkElement
{
    internal readonly record struct Bucket(DateTimeOffset Start,double? In,double? Out);
    Bucket[] buckets=[];string tier="minute";int? hover;
    internal Bucket[] Points=>buckets;
    internal NetworkChart()
    {
        Focusable=true;ClipToBounds=true;
        AutomationProperties.SetName(this,"Network traffic graph: download and upload per time bucket");
        MouseMove+=(_,e)=>{hover=Index(e.GetPosition(this).X);InvalidateVisual();};
        MouseLeave+=(_,_)=>{hover=null;InvalidateVisual();};
    }
    internal void Set(Bucket[] values,string unit){buckets=values;tier=unit;hover=null;InvalidateVisual();}
    Rect Plot=>new(0,24,Math.Max(0,ActualWidth-70),Math.Max(0,ActualHeight-44));
    int? Index(double x)=>buckets.Length==0||Plot.Width<=0?null:Math.Clamp((int)(x/Plot.Width*buckets.Length),0,buckets.Length-1);

    internal static Bucket[] Buckets(JsonElement series,string tier,DateTimeOffset start,DateTimeOffset end,NetworkGap[] gaps)
    {
        var known=new Dictionary<DateTimeOffset,(long In,long Out)>();
        if(series.TryGetProperty("points",out var points)&&points.ValueKind==JsonValueKind.Array)
            foreach(var p in points.EnumerateArray())
                if(p.GetArrayLength()>=3&&Key(p[0].GetString(),tier) is {} at)known[at]=(p[1].GetInt64(),p[2].GetInt64());
        var list=new List<Bucket>();
        for(var at=Floor(start,tier);at<end&&list.Count<2000;at=Next(at,tier))
        {
            var next=Next(at,tier);
            if(known.TryGetValue(at,out var v))list.Add(new(at,v.In,v.Out));
            else if(gaps.Any(g=>g.Start<next&&g.End>at))list.Add(new(at,null,null));
            else list.Add(new(at,0,0));
        }
        return list.ToArray();
    }
    static DateTimeOffset? Key(string text,string tier)
    {
        if(text==null)return null;
        if(tier is "minute" or "hour")return DateTimeOffset.TryParse(text,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var t)?t.ToUniversalTime():null;
        // Day and month keys are local calendar days (the service's local-day tiers).
        var format=tier=="day"?"yyyy-MM-dd":"yyyy-MM";
        return DateTime.TryParseExact(text,format,CultureInfo.InvariantCulture,DateTimeStyles.None,out var d)?new DateTimeOffset(DateTime.SpecifyKind(d,DateTimeKind.Local)).ToUniversalTime():null;
    }
    static DateTimeOffset Floor(DateTimeOffset t,string tier)
    {
        var u=t.ToUniversalTime();
        switch(tier)
        {
            case "minute":return new DateTimeOffset(u.Ticks-u.Ticks%TimeSpan.TicksPerMinute,TimeSpan.Zero);
            case "hour":return new DateTimeOffset(u.Ticks-u.Ticks%TimeSpan.TicksPerHour,TimeSpan.Zero);
            case "day":return new DateTimeOffset(DateTime.SpecifyKind(t.LocalDateTime.Date,DateTimeKind.Local)).ToUniversalTime();
            default:var l=t.LocalDateTime;return new DateTimeOffset(DateTime.SpecifyKind(new DateTime(l.Year,l.Month,1),DateTimeKind.Local)).ToUniversalTime();
        }
    }
    static DateTimeOffset Next(DateTimeOffset t,string tier)=>tier switch
    {
        "minute"=>t.AddMinutes(1),
        "hour"=>t.AddHours(1),
        "day"=>new DateTimeOffset(DateTime.SpecifyKind(t.LocalDateTime.Date.AddDays(1),DateTimeKind.Local)).ToUniversalTime(),
        _=>new DateTimeOffset(DateTime.SpecifyKind(new DateTime(t.LocalDateTime.Year,t.LocalDateTime.Month,1).AddMonths(1),DateTimeKind.Local)).ToUniversalTime()
    };

    void Text(DrawingContext dc,string text,Point where,Brush brush,double size=11)
    {
        var formatted=new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),size,brush,VisualTreeHelper.GetDpi(this).PixelsPerDip){MaxTextWidth=Math.Max(1,ActualWidth-where.X),MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis};
        dc.DrawText(formatted,where);
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);if(ActualWidth<80||ActualHeight<60)return;
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        var plot=Plot;
        var muted=TryFindResource("Muted") as Brush??Brushes.Gray;
        var down=TryFindResource("Accent") as Brush??Brushes.DodgerBlue;
        var up=TryFindResource("TransferWarn") as Brush??Brushes.DarkOrange;
        var ink=TryFindResource("Palette.E8EEF6") as Brush??Brushes.White;
        double max=Math.Max(1,buckets.Select(b=>Math.Max(b.In??0,b.Out??0)).DefaultIfEmpty().Max());
        for(int i=0;i<3;i++)
        {
            double y=plot.Top+plot.Height*i/2;dc.PushOpacity(.18);dc.DrawLine(new Pen(muted,1),new(0,y),new(plot.Right,y));dc.Pop();
            Text(dc,MainWindow.Fmt((long)(max*(1-i/2d))),new(plot.Right+6,y-8),muted,10);
        }
        if(buckets.Length==0){Text(dc,"No network records in this range",new(8,plot.Top+12),muted);return;}
        double step=plot.Width/buckets.Length;
        void Series(Func<Bucket,double?> value,Brush brush)
        {
            var geometry=new StreamGeometry();
            using(var ctx=geometry.Open())
            {
                bool open=false;
                for(int i=0;i<buckets.Length;i++)
                {
                    if(value(buckets[i]) is not {} v){open=false;continue;}
                    var point=new Point(step*(i+.5),plot.Bottom-Math.Clamp(v/max,0,1)*plot.Height);
                    if(!open){ctx.BeginFigure(point,false,false);open=true;}else ctx.LineTo(point,true,true);
                }
            }
            geometry.Freeze();dc.DrawGeometry(null,new Pen(brush,1.5),geometry);
        }
        // Gaps: a muted band where the service recorded nothing.
        for(int i=0;i<buckets.Length;i++)
            if(buckets[i].In==null){dc.PushOpacity(.10);dc.DrawRectangle(muted,null,new Rect(step*i,plot.Top,Math.Max(1,step),plot.Height));dc.Pop();}
        Series(b=>b.In,down);Series(b=>b.Out,up);
        var at=hover??buckets.Length-1;var shown=buckets[at];
        string Value(double? v)=>v is {} x?MainWindow.Fmt((long)x):"not recorded";
        Text(dc,"Down "+Value(shown.In),new(4,2),down);
        Text(dc,"Up "+Value(shown.Out),new(Math.Min(180,plot.Width*.5),2),up);
        string format=tier is "minute" or "hour"?"g":tier=="day"?"d":"Y";
        if(hover!=null)
        {
            double x=step*(at+.5);dc.DrawLine(new Pen(down,1),new(x,plot.Top),new(x,plot.Bottom));
            Text(dc,$"{shown.Start.ToLocalTime().ToString(format)} · per {tier}",new(Math.Min(Math.Max(0,x-80),Math.Max(0,plot.Width-200)),plot.Bottom+3),ink,10);
        }
        else
        {
            Text(dc,buckets[0].Start.ToLocalTime().ToString(format),new(0,plot.Bottom+3),muted,10);
            var end=buckets[^1].Start.ToLocalTime().ToString(format);
            var label=new FormattedText(end,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),10,muted,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            Text(dc,end,new(Math.Max(0,plot.Right-label.Width),plot.Bottom+3),muted,10);
        }
    }
}
