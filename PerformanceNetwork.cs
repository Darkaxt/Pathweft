using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer;

// NET-10, NET-14..18, NET-26..29: the Network view, a mode of its own beside Performance,
// with its three widgets (the Network card, the usage gauge and the scope bars), fed by the
// network monitor service (NET-07 pipe). The view has GlassWire's tabs in Pathweft's style:
// Traffic Monitor (stacked download/upload chart with overview, first-activity pins,
// an apps filter panel, a summary and a columns mode), Protect (NetworkProtect.cs)
// and Log (NetworkDigest.cs).
internal sealed partial class PerformancePanel
{
    internal const int Network=5;
    NetworkClient networkClient=NetworkClient.Shared;
    readonly DispatcherTimer networkTimer=new(){Interval=TimeSpan.FromSeconds(2)};
    readonly Queue<(DateTimeOffset Time,double? Value)> networkHistory=new();
    (double In,double Out)? networkRate;string networkIssue="Connecting to the network service";
    NetworkAppRow[] networkLive=[];
    Task networkPoll=Task.CompletedTask;bool networkPolling;
    readonly Grid networkView=new();
    readonly TextBlock networkTitle=new(){FontSize=18,FontWeight=FontWeights.SemiBold,Text="Network"};
    readonly Button[] networkTabs=new Button[3];
    readonly ContentControl networkPage=new(){Focusable=false};
    int networkTab;
    readonly Grid trafficPage=new();
    readonly ComboBox networkRange=new(){MinWidth=150};
    readonly ComboBox networkScale=new(){MinWidth=96};
    readonly Button networkGraphMode=new(),networkColumnsMode=new(),networkPause=new(),networkFilter=new();
    readonly NetworkChart networkChart=new(){MinHeight=200,Margin=new(0,8,0,4)};
    readonly Grid networkColumns=new(){Margin=new(0,8,0,4),Visibility=Visibility.Collapsed};
    // NET-26: the Network view's own bottom strip: the Network card, the usage gauge and the scope bars.
    readonly UniformGrid networkCards=new(){Columns=3,Visibility=Visibility.Collapsed};
    readonly NetworkGauge networkGauge=new(){Height=44,MinWidth=70,Margin=new(10,0,10,0)};
    readonly TextBlock gaugeCaption=new(){FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis},gaugeDown=new(){FontSize=20,FontWeight=FontWeights.SemiBold},gaugeDownRate=new(){FontSize=11},
        gaugeUp=new(){FontSize=20,FontWeight=FontWeights.SemiBold,TextAlignment=TextAlignment.Right},gaugeUpRate=new(){FontSize=11,TextAlignment=TextAlignment.Right},
        gaugeTotal=new(){FontSize=13,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom};
    readonly StackPanel networkScopeRows=new();
    readonly TextBlock scopeCaption=new(){FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis};
    Button gaugeCard,scopeCard;
    readonly Grid networkHeading=new(){Margin=new(0,0,0,8)};
    // NET-27: the window's caption buttons overlay the card's top-right corner; the one-row header keeps clear of them.
    internal double CaptionInset{set=>networkHeading.Margin=new Thickness(0,0,Math.Max(0,value),8);}
    bool networkOnly;
    readonly Border networkAppsPanel=new(){Width=300,Margin=new(0,8,12,0),Padding=new(10),CornerRadius=new(8),BorderThickness=new(1),Visibility=Visibility.Collapsed};
    readonly TextBox networkAppSearch=new(){Margin=new(0,6,0,6)};
    readonly ComboBox networkAppSort=new(){MinWidth=100};
    readonly ListView networkApps=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    readonly TextBlock networkStatus=new(){FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new(0,6,0,0)};
    string networkSplit="";
    NetworkAppRow[] networkAppRows=[];
    NetworkHostRow[] networkHostRows=[];
    (string Name,long In,long Out)[] networkPortRows=[];bool networkPortsCovered=true;
    NetworkTraffic networkTotals=new(0,0);
    readonly Dictionary<string,NetworkTraffic> networkScopes=new();
    readonly HashSet<string> networkExpanded=new();
    NetworkIdentity[] networkIdentities=[];DateTimeOffset networkIdentitiesAt;
    CancellationTokenSource networkCancel;Task networkLoad=Task.CompletedTask;
    long? networkApp;string networkAppName,networkAppKind;bool networkChoosing,networkPaused,networkColumnsShown;
    (DateTimeOffset From,DateTimeOffset To)? networkZoom;DateTimeOffset networkLoadedAt;
    internal static readonly string[] NetworkRanges={"Last 5 minutes","Last hour","Last 24 hours","Last 7 days","Last 30 days","Last 12 months"};
    static readonly (string Label,double Bytes)[] NetworkScales={("Scale: auto",0),("1 MB",1e6),("10 MB",1e7),("100 MB",1e8),("1 GB",1e9),("10 GB",1e10)};
#if DEBUG
    internal Task NetworkLoadForVerification=>networkLoad;
    internal Task NetworkPollForVerification=>networkPoll;
    internal string NetworkStatusForVerification=>networkStatus.Text;
    internal bool NetworkStatusShownForVerification=>networkStatus.Visibility==Visibility.Visible;
    internal string NetworkTitleForVerification=>networkTitle.Text;
    internal string NetworkSplitForVerification=>networkSplit;
    internal string NetworkCardForVerification=>values[Network].Text+" | "+subtitles[Network].Text;
    internal NetworkAppRow[] NetworkAppsForVerification=>networkApps.ItemsSource as NetworkAppRow[]??[];
    internal NetworkHostRow[] NetworkHostsForVerification=>networkHostRows;
    internal (string Name,long In,long Out)[] NetworkPortsForVerification=>networkPortRows;
    internal NetworkChart NetworkChartForVerification=>networkChart;
    internal Grid NetworkColumnsForVerification=>networkColumns;
    internal UniformGrid NetworkCardsForVerification=>networkCards;
    internal double PerformanceCardHeightForVerification=>buttons[Cpu].ActualHeight;
    // NET-31: every scope row has its bar on the same line, starting right of the figure.
    internal bool ScopeBarsBesideFiguresForVerification=>networkScopeRows.Children.Count==3&&networkScopeRows.Children.OfType<Grid>().All(row=>
    {
        var value=row.Children.OfType<TextBlock>().Last();var bar=row.Children.OfType<Grid>().Single();
        double valueRight=value.TranslatePoint(new Point(value.ActualWidth,0),row).X,barLeft=bar.TranslatePoint(new Point(0,0),row).X;
        double barMid=bar.TranslatePoint(new Point(0,bar.ActualHeight/2),row).Y;
        return barLeft>valueRight&&barMid>0&&barMid<row.ActualHeight;
    });
    internal bool PerformanceCardsShownForVerification=>cards.Visibility==Visibility.Visible&&cards.Children.Count==5&&!cards.Children.Contains(buttons[Network]);
    internal string NetworkGaugeForVerification=>$"{gaugeDown.Text}|{gaugeDownRate.Text}|{gaugeTotal.Text}|{gaugeUp.Text}|{gaugeUpRate.Text}|{networkGauge.Down}/{networkGauge.Up}";
    internal string NetworkScopesForVerification=>string.Join(" · ",networkScopeRows.Children.OfType<FrameworkElement>().Select(AutomationProperties.GetName));
    internal FrameworkElement NetworkHeaderForVerification=>(FrameworkElement)networkView.Children[0];
    internal int NetworkTabForVerification=>networkTab;
    internal void NetworkTabSelectForVerification(int tab)=>SelectNetworkTab(tab);
    internal void NetworkShowColumnsForVerification(bool on)=>ShowNetworkColumns(on);
    internal void NetworkZoomForVerification(DateTimeOffset? from,DateTimeOffset? to)=>ZoomNetwork(from,to);
    internal void NetworkFilterPanelForVerification(bool on)=>networkAppsPanel.Visibility=on?Visibility.Visible:Visibility.Collapsed;
    internal bool NetworkFilterPanelShownForVerification=>networkAppsPanel.Visibility==Visibility.Visible;
    internal void NetworkRangeForVerification(int index)=>networkRange.SelectedIndex=index;
    internal void NetworkAppForVerification(int index)=>networkApps.SelectedIndex=index;
    internal Task NetworkPollNowForVerification(){PollNetwork();return networkPoll;}
#endif

    static Button NetworkToggle(Button button,string label,string name,string glyph=null)
    {
        if(glyph==null)button.Content=label;
        else
        {
            var content=new StackPanel{Orientation=Orientation.Horizontal};
            content.Children.Add(new TextBlock{Text=glyph,FontFamily=new("Segoe Fluent Icons"),FontSize=13,Margin=new(0,0,6,0),VerticalAlignment=VerticalAlignment.Center});
            content.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});
            button.Content=content;button.Padding=new Thickness(10,4,12,4);
        }button.MinHeight=32;button.Margin=new Thickness(0,0,6,6);
        button.SetResourceReference(StyleProperty,"AuxiliaryAction");AutomationProperties.SetName(button,name);button.ToolTip=name;
        return button;
    }

    // NET-27: GlassWire's segmented pill (its graph/columns/map switch): NetworkSegment buttons
    // inside one NetworkPill border; the selected segment has Tag "on".
    static Border NetworkPill(params Button[] segments)
    {
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(var segment in segments){segment.SetResourceReference(StyleProperty,"NetworkSegment");row.Children.Add(segment);}
        var pill=new Border{Child=row,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};pill.SetResourceReference(StyleProperty,"NetworkPill");
        return pill;
    }
    static Button NetworkSegment(Button button,string glyph,string label,string name)
    {
        var content=new StackPanel{Orientation=Orientation.Horizontal};
        content.Children.Add(new TextBlock{Text=glyph,FontFamily=new("Segoe Fluent Icons"),FontSize=14,VerticalAlignment=VerticalAlignment.Center});
        if(label!=null)content.Children.Add(new TextBlock{Text=label,Margin=new(8,0,0,0),VerticalAlignment=VerticalAlignment.Center});
        else{button.Padding=new Thickness(14,4,14,4);button.ToolTip=name;}
        button.Content=content;AutomationProperties.SetName(button,name);
        return button;
    }

    void BuildNetwork()
    {
        foreach(var height in new[]{GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto})networkView.RowDefinitions.Add(new(){Height=height});
        // NET-27: one header row: the title at the left, the tabs as a pill in the centre and
        // Back to files at the right; no caption line and no separate tab row.
        var heading=networkHeading;
        foreach(var width in new[]{new GridLength(1,GridUnitType.Star),GridLength.Auto,new GridLength(1,GridUnitType.Star)})heading.ColumnDefinitions.Add(new(){Width=width});
        networkTitle.FontSize=16;networkTitle.VerticalAlignment=VerticalAlignment.Center;networkTitle.TextTrimming=TextTrimming.CharacterEllipsis;heading.Children.Add(networkTitle);
        var back=Action("Back to files",()=>Select(-1));back.HorizontalAlignment=HorizontalAlignment.Right;back.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(back,2);heading.Children.Add(back);
        string[] names={"Traffic Monitor","Protect","Log"},glyphs={"\uE9D9","\uE72E","\uE8A5"};
        for(int i=0;i<3;i++){int tab=i;networkTabs[i]=NetworkSegment(new Button(),glyphs[i],names[i],names[i]);networkTabs[i].Click+=(_,_)=>SelectNetworkTab(tab);}
        var tabs=NetworkPill(networkTabs);tabs.Margin=new Thickness(12,0,12,0);Grid.SetColumn(tabs,1);heading.Children.Add(tabs);
        networkView.Children.Add(heading);
        Grid.SetRow(networkPage,1);networkView.Children.Add(networkPage);
        networkStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");networkStatus.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=networkStatus});
        Grid.SetRow(networkStatus,2);networkView.Children.Add(networkStatus);
        BuildTraffic();BuildProtect();BuildNetworkLog();BuildNetworkWidgets();
        networkTimer.Tick+=(_,_)=>PollNetwork();
        IsVisibleChanged+=(_,_)=>{if(Showing&&networkOnly){networkTimer.Start();PollNetwork();}else networkTimer.Stop();};
        SelectNetworkTab(0);
    }

    // NET-26: the Network view is a mode of its own. Its three widgets replace the performance
    // cards, and the network service is polled only while it shows.
    internal bool NetworkOnly
    {
        get=>networkOnly;
        set
        {
            if(networkOnly==value)return;
            networkOnly=value;ShowCards();
            // NET-30: the widgets show without the Network view, so they load the range's totals themselves.
            if(value)LoadNetwork();
            if(value&&Showing){networkTimer.Start();PollNetwork();}else if(!value)networkTimer.Stop();
        }
    }
    void ShowCards()
    {
        cards.Visibility=networkOnly?Visibility.Collapsed:Visibility.Visible;
        networkCards.Visibility=networkOnly?Visibility.Visible:Visibility.Collapsed;
    }

    // NET-26: the Network card (built with the performance cards), then GlassWire's usage gauge
    // (NET-28) and its scope bars (NET-29), in the performance cards' style.
    void BuildNetworkWidgets()
    {
        Button Widget(UIElement body,string name,Action open)
        {
            var button=new Button{Content=body,Padding=new Thickness(12,9,14,9),Focusable=true,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
            button.SetResourceReference(StyleProperty,"PerformanceCard");AutomationProperties.SetName(button,name);
            button.Click+=(_,_)=>{if(selected!=Network)Select(Network);open();};
            networkCards.Children.Add(button);return button;
        }
        FrameworkElement Side(TextBlock value,TextBlock rate,string arrow,string brush,bool right)
        {
            var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var line=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=right?HorizontalAlignment.Right:HorizontalAlignment.Left};
            var mark=new TextBlock{Text=arrow,FontSize=20,FontWeight=FontWeights.SemiBold,Margin=right?new Thickness(4,0,0,0):new Thickness(0,0,4,0),VerticalAlignment=VerticalAlignment.Center};mark.SetResourceReference(TextBlock.ForegroundProperty,brush);
            value.VerticalAlignment=VerticalAlignment.Center;
            if(right){line.Children.Add(value);line.Children.Add(mark);}else{line.Children.Add(mark);line.Children.Add(value);}
            rate.SetResourceReference(TextBlock.ForegroundProperty,"Muted");rate.HorizontalAlignment=line.HorizontalAlignment;
            stack.Children.Add(line);stack.Children.Add(rate);return stack;
        }
        var gauge=new Grid();
        gauge.RowDefinitions.Add(new(){Height=GridLength.Auto});gauge.RowDefinitions.Add(new());
        foreach(var width in new[]{GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto})gauge.ColumnDefinitions.Add(new(){Width=width});
        gaugeCaption.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Grid.SetColumnSpan(gaugeCaption,3);gauge.Children.Add(gaugeCaption);
        var down=Side(gaugeDown,gaugeDownRate,"\u2193","Accent",false);Grid.SetRow(down,1);gauge.Children.Add(down);
        var arc=new Grid{Margin=new(0,4,0,0)};arc.Children.Add(networkGauge);arc.Children.Add(gaugeTotal);Grid.SetRow(arc,1);Grid.SetColumn(arc,1);gauge.Children.Add(arc);
        var up=Side(gaugeUp,gaugeUpRate,"\u2191","TransferWarn",true);Grid.SetRow(up,1);Grid.SetColumn(up,2);gauge.Children.Add(up);
        gaugeCard=Widget(gauge,"Download and upload",()=>{SelectNetworkTab(0);if(networkColumnsShown)ShowNetworkColumns(false);});
        gaugeCard.Margin=new Thickness(0,0,10,0);
        var scopes=new StackPanel();
        // NET-31: the label and figure columns line up across the rows; each bar starts right of its figure.
        Grid.SetIsSharedSizeScope(networkScopeRows,true);
        scopeCaption.SetResourceReference(TextBlock.ForegroundProperty,"Muted");scopes.Children.Add(scopeCaption);scopes.Children.Add(networkScopeRows);
        scopeCard=Widget(scopes,"Internet (WAN), LAN and Tailscale",()=>{SelectNetworkTab(0);if(!networkColumnsShown)ShowNetworkColumns(true);});
        ShowNetworkSummary();
    }
    void DensifyNetworkWidgets(bool compact,bool tight)
    {
        foreach(var card in new[]{gaugeCard,scopeCard})card.Padding=tight?new Thickness(6,9,6,9):new Thickness(12,9,14,9);
        gaugeCard.Margin=new Thickness(0,0,tight?4:10,0);
        // NET-31: the same number scale as the performance cards' values.
        gaugeDown.FontSize=gaugeUp.FontSize=tight?11:compact?16:20;
        gaugeDownRate.Visibility=gaugeUpRate.Visibility=tight?Visibility.Collapsed:Visibility.Visible;
    }

    void SelectNetworkTab(int tab)
    {
        networkTab=tab;
        for(int i=0;i<3;i++){networkTabs[i].Tag=i==tab?"on":null;AutomationProperties.SetItemStatus(networkTabs[i],i==tab?"Selected":"");}
        networkPage.Content=tab switch{1=>protectPage,2=>logPage,_=>trafficPage};
        // The graph note and the selected app belong to the Traffic Monitor only.
        networkStatus.Visibility=tab==0?Visibility.Visible:Visibility.Collapsed;
        networkTitle.Text=tab==0&&networkAppName!=null?"Network · "+networkAppName:"Network";
        if(selected!=Network)return;
        if(tab==0)LoadNetwork();else if(tab==1)LoadProtect();else ShowNetworkLog();
    }

    void BuildTraffic()
    {
        trafficPage.ColumnDefinitions.Add(new(){Width=GridLength.Auto});trafficPage.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        // NET-16: the apps filter panel.
        networkAppsPanel.SetResourceReference(Border.BackgroundProperty,"CardBackground");networkAppsPanel.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
        var panel=new DockPanel();networkAppsPanel.Child=panel;
        var top=new DockPanel();DockPanel.SetDock(top,Dock.Top);
        var close=Action("",()=>networkAppsPanel.Visibility=Visibility.Collapsed);close.FontFamily=new("Segoe Fluent Icons");close.Width=close.MinWidth=30;close.Padding=new Thickness(0);
        AutomationProperties.SetName(close,"Close the apps panel");DockPanel.SetDock(close,Dock.Right);top.Children.Add(close);
        networkAppSort.ItemsSource=new[]{"By total","By download","By upload","By name"};networkAppSort.SelectedIndex=0;networkAppSort.MinHeight=30;
        networkAppSort.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(networkAppSort,"Sort apps");
        networkAppSort.SelectionChanged+=(_,_)=>ShowNetworkApps(networkAppRows);
        top.Children.Add(new TextBlock{Text="Apps",FontSize=14,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
        panel.Children.Add(top);
        var tools=new DockPanel();DockPanel.SetDock(tools,Dock.Top);DockPanel.SetDock(networkAppSort,Dock.Right);tools.Children.Add(networkAppSort);
        networkAppSearch.SetResourceReference(StyleProperty,"PerformanceFilter");networkAppSearch.Tag="Search apps";networkAppSearch.Margin=new Thickness(0,6,6,6);
        AutomationProperties.SetName(networkAppSearch,"Search apps");networkAppSearch.TextChanged+=(_,_)=>ShowNetworkApps(networkAppRows);
        tools.Children.Add(networkAppSearch);panel.Children.Add(tools);
        var all=Action("All apps",()=>networkApps.SelectedIndex=-1);all.HorizontalContentAlignment=HorizontalAlignment.Left;all.Margin=new Thickness(0,0,0,4);
        AutomationProperties.SetName(all,"Show all apps");DockPanel.SetDock(all,Dock.Top);panel.Children.Add(all);
        networkApps.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(networkApps,"Network apps");
        VirtualizingPanel.SetIsVirtualizing(networkApps,true);VirtualizingPanel.SetVirtualizationMode(networkApps,VirtualizationMode.Recycling);ScrollViewer.SetCanContentScroll(networkApps,true);
        var view=new GridView{AllowsColumnReorder=false};
        view.Columns.Add(new GridViewColumn{Header="App",CellTemplate=NetworkAppCell(),Width=150});
        view.Columns.Add(new GridViewColumn{Header="↓",DisplayMemberBinding=new Binding("InTotalText"),Width=60});
        view.Columns.Add(new GridViewColumn{Header="↑",DisplayMemberBinding=new Binding("OutTotalText"),Width=60});
        networkApps.View=view;panel.Children.Add(networkApps);
        networkApps.SelectionChanged+=(_,_)=>
        {
            if(networkChoosing)return;
            var row=networkApps.SelectedItem as NetworkAppRow;
            if(row?.App==networkApp)return;
            networkApp=row?.App;networkAppName=row?.Name;networkAppKind=row?.Kind;LoadNetwork(appsToo:false);
        };
        trafficPage.Children.Add(networkAppsPanel);
        var main=new Grid();Grid.SetColumn(main,1);trafficPage.Children.Add(main);
        foreach(var height in new[]{GridLength.Auto,new GridLength(1,GridUnitType.Star)})main.RowDefinitions.Add(new(){Height=height});
        // The toolbar: Filter at the left, graph/columns in the middle, scale, pause, range and refresh at the right.
        var bar=new DockPanel();main.Children.Add(bar);
        NetworkToggle(networkFilter,"Filter","Show the apps panel","");networkFilter.Click+=(_,_)=>networkAppsPanel.Visibility=networkAppsPanel.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
        DockPanel.SetDock(networkFilter,Dock.Left);bar.Children.Add(networkFilter);
        var right=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(right,Dock.Right);bar.Children.Add(right);
        networkScale.ItemsSource=NetworkScales.Select(s=>s.Label).ToArray();networkScale.SelectedIndex=0;networkScale.MinHeight=32;networkScale.Margin=new Thickness(0,0,6,6);
        networkScale.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(networkScale,"Graph scale per time bucket");networkScale.ToolTip="Graph scale per time bucket";
        networkScale.SelectionChanged+=(_,_)=>{networkChart.Ceiling=NetworkScales[Math.Max(0,networkScale.SelectedIndex)].Bytes;networkChart.InvalidateVisual();};
        right.Children.Add(networkScale);
        NetworkToggle(networkPause,"","Pause the 5-minute view");networkPause.FontFamily=new("Segoe Fluent Icons");networkPause.Width=networkPause.MinWidth=32;networkPause.Padding=new Thickness(0);
        networkPause.Click+=(_,_)=>{networkPaused=!networkPaused;networkPause.Tag=networkPaused?"on":null;networkPause.Content=networkPaused?"":"";
            string name=networkPaused?"Resume the 5-minute view":"Pause the 5-minute view";AutomationProperties.SetName(networkPause,name);networkPause.ToolTip=name;if(!networkPaused)LoadNetwork();};
        right.Children.Add(networkPause);
        networkRange.ItemsSource=NetworkRanges;networkRange.SelectedIndex=0;networkRange.MinHeight=32;networkRange.Margin=new Thickness(0,0,6,6);
        networkRange.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(networkRange,"Network time range");networkRange.ToolTip="Network time range";
        networkRange.SelectionChanged+=(_,_)=>{networkApp=null;networkAppName=null;networkAppKind=null;networkZoom=null;networkPause.IsEnabled=NetworkLive;LoadNetwork();};
        right.Children.Add(networkRange);
        var refresh=Action("",()=>{networkClient.ForgetAbsence();LoadNetwork();});refresh.FontFamily=new("Segoe Fluent Icons");refresh.FontSize=13;refresh.Width=refresh.MinWidth=32;refresh.Padding=new Thickness(0);refresh.Margin=new Thickness(0,0,0,6);
        AutomationProperties.SetName(refresh,"Refresh network analysis");refresh.ToolTip="Refresh network analysis";right.Children.Add(refresh);
        // NET-27: Graph and Columns as GlassWire's icon pill.
        NetworkSegment(networkGraphMode,"\uE9D9",null,"Show the traffic graph");networkGraphMode.Click+=(_,_)=>ShowNetworkColumns(false);
        NetworkSegment(networkColumnsMode,"\uE80A",null,"Show apps, hosts, traffic types and scopes in columns");networkColumnsMode.Click+=(_,_)=>ShowNetworkColumns(true);
        var modes=NetworkPill(networkGraphMode,networkColumnsMode);modes.Margin=new Thickness(0,0,0,6);bar.Children.Add(modes);
        networkGraphMode.Tag="on";
        Grid.SetRow(networkChart,1);main.Children.Add(networkChart);
        var columnsScroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=networkColumns,Visibility=Visibility.Collapsed};
        Grid.SetRow(columnsScroll,1);main.Children.Add(columnsScroll);
        networkColumns.Tag=columnsScroll;networkColumns.Visibility=Visibility.Visible;
        for(int i=0;i<4;i++)networkColumns.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        networkChart.RangeSelected+=(from,to)=>ZoomNetwork(from,to);
        networkChart.RangeCleared+=()=>ZoomNetwork(null,null);
    }

    static DataTemplate NetworkAppCell()
    {
        var body=new FrameworkElementFactory(typeof(DockPanel));
        var icon=new FrameworkElementFactory(typeof(Image));icon.SetValue(FrameworkElement.WidthProperty,16d);icon.SetValue(FrameworkElement.HeightProperty,16d);icon.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,6,0));
        icon.SetBinding(Image.SourceProperty,new Binding("Icon"));icon.SetValue(DockPanel.DockProperty,Dock.Left);body.AppendChild(icon);
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("Name"));text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        text.SetBinding(FrameworkElement.ToolTipProperty,new Binding("Name"));body.AppendChild(text);
        return new DataTemplate{VisualTree=body};
    }

    void ShowNetworkColumns(bool on)
    {
        networkColumnsShown=on;networkGraphMode.Tag=on?null:"on";networkColumnsMode.Tag=on?"on":null;
        networkChart.Visibility=on?Visibility.Collapsed:Visibility.Visible;
        ((ScrollViewer)networkColumns.Tag).Visibility=on?Visibility.Visible:Visibility.Collapsed;
        LoadNetwork();
    }

    void ZoomNetwork(DateTimeOffset? from,DateTimeOffset? to)
    {
        networkZoom=from is {} f&&to is {} t&&t>f?(f,t):null;
        LoadNetwork(series:false);
    }

    bool NetworkLive=>networkRange.SelectedIndex<=0;

    // The card polls live(10) every 2 s while the panel shows; the 5-minute view
    // reloads from it at most every 5 s (NET-15).
    void PollNetwork()
    {
        if(disposed||networkPolling||!Showing||!networkOnly)return;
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
                var rows=networkLive=NetworkAppRow.ParseLive(answer);
                double rx=rows.Where(r=>r.Kind!="tunnel").Sum(r=>r.InRate),tx=rows.Where(r=>r.Kind!="tunnel").Sum(r=>r.OutRate);
                networkRate=(rx,tx);
                long lag=answer.TryGetProperty("lag_s",out var l)&&l.ValueKind==JsonValueKind.Number?l.GetInt64():0;
                networkIssue=answer.TryGetProperty("latest",out var latest)&&latest.ValueKind==JsonValueKind.Null?"No traffic recorded yet":lag>30?$"Last record {lag:N0} s ago":null;
            }
            else{networkRate=null;networkLive=[];networkIssue=issue??networkClient.LastError??"The network monitor service is not running.";}
            while(networkHistory.Count>0&&(networkHistory.Count>=1800||now-networkHistory.Peek().Time>=TimeSpan.FromHours(1)))networkHistory.Dequeue();
            networkHistory.Enqueue((now,networkRate is {} rate?rate.In+rate.Out:null));
            Refresh();
            if(NetworkLive&&!networkPaused&&networkZoom==null&&now-networkLoadedAt>=TimeSpan.FromSeconds(5)&&networkLoad.IsCompleted)LoadNetwork();
            ShowNetworkSummary();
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
        SelectNetworkTab(networkTab);
        if(networkDigestState==null)CheckNetworkDigest();else ShowNetworkDigest();
    }

    void LoadNetwork(bool appsToo=true,bool series=true)
    {
        // NET-30: loads whenever the network widgets show (Network mode), with or without the view open.
        if(disposed||!networkOnly)return;
        networkCancel?.Cancel();var cancel=networkCancel=new CancellationTokenSource();
        networkLoadedAt=DateTimeOffset.UtcNow;
        networkLoad=LoadNetworkAsync(appsToo,series,cancel.Token);
    }

    (DateTimeOffset Start,DateTimeOffset End) NetworkWindow()
    {
        var end=DateTimeOffset.UtcNow;
        return(end-(networkRange.SelectedIndex switch{0=>TimeSpan.FromMinutes(5),1=>TimeSpan.FromHours(1),2=>TimeSpan.FromHours(24),3=>TimeSpan.FromDays(7),4=>TimeSpan.FromDays(30),_=>TimeSpan.FromDays(365)}),end);
    }

    async Task<NetworkIdentity[]> NetworkIdentitiesAsync(CancellationToken token)
    {
        if(DateTimeOffset.UtcNow-networkIdentitiesAt<TimeSpan.FromMinutes(1)&&networkIdentities.Length>0)return networkIdentities;
        var answer=await networkClient.RequestAsync("apps",null,token);
        if(answer is {} a){networkIdentities=NetworkIdentity.Parse(a).Apps;networkIdentitiesAt=DateTimeOffset.UtcNow;}
        return networkIdentities;
    }

    async Task LoadNetworkAsync(bool appsToo,bool withSeries,CancellationToken token)
    {
        var (start,end)=NetworkWindow();
        var (from,to)=networkZoom??(start,end);
        long f=from.ToUnixTimeSeconds(),t=to.ToUnixTimeSeconds();
        networkTitle.Text=networkAppName==null?"Network":"Network · "+networkAppName;
        try
        {
            var identities=await NetworkIdentitiesAsync(token);
            if(token.IsCancellationRequested)return;
            var paths=identities.Where(i=>i.Path!=null).GroupBy(i=>i.Id).ToDictionary(g=>g.Key,g=>g.First().Path);
            if(appsToo||networkZoom!=null)
            {
                bool live=NetworkLive&&networkZoom==null;
                var usage=live?await networkClient.RequestAsync("live",new{seconds=300},token):await networkClient.RequestAsync("usage",new{start=f,end=t},token);
                if(token.IsCancellationRequested)return;
                if(usage==null){ShowNetworkAbsent();return;}
                var rows=live?NetworkAppRow.ParseLive(usage.Value):NetworkAppRow.ParseUsage(usage.Value);
                foreach(var row in rows)row.Icon=paths.TryGetValue(row.App,out var p)?Thumbnails.AppIcon(p):null;
                networkAppRows=rows;ShowNetworkApps(rows);
                var loop=!live&&usage.Value.TryGetProperty("totals",out var totals)&&totals.TryGetProperty("loopback",out var l)?NetworkTraffic.Of(l):new(0,0);
                networkScopes["local"]=loop;
            }
            var selectedRow=networkAppRows.FirstOrDefault(r=>r.App==networkApp);
            var counted=networkAppRows.Where(r=>r.Kind!="tunnel"&&(networkApp==null||r.App==networkApp)).ToArray();
            networkTotals=new(counted.Sum(r=>r.In),counted.Sum(r=>r.Out));
            JsonElement? seriesAnswer=null;NetworkGap[] gaps=[];string tier="minute";
            if(withSeries)
            {
                long s0=start.ToUnixTimeSeconds(),s1=end.ToUnixTimeSeconds();
                seriesAnswer=NetworkLive
                    ?await networkClient.RequestAsync("series",new{start=s0,end=s1,step=5,app=networkApp},token)
                    :await networkClient.RequestAsync("series",new{start=s0,end=s1,app=networkApp},token);
                if(token.IsCancellationRequested)return;
                if(seriesAnswer==null){ShowNetworkAbsent();return;}
                gaps=NetworkGap.Parse(seriesAnswer.Value);
                tier=seriesAnswer.Value.TryGetProperty("tier",out var tr)?tr.GetString():"minute";
                networkChart.Set(NetworkChart.Buckets(seriesAnswer.Value,tier,start,end,gaps,5),tier,keepView:networkZoom!=null);
                networkChart.SetPins(identities.Where(i=>i.FirstSeen>=start&&i.FirstSeen<=end&&(networkApp==null||i.Id==networkApp)).Select(i=>new NetworkChart.Pin(i.FirstSeen,i.Name)).ToArray());
            }
            long hostsFrom=NetworkLive&&networkZoom==null?t-60:f;
            var hosts=await networkClient.RequestAsync("hosts",new{start=hostsFrom,end=t,app=networkApp,limit=200},token);
            if(token.IsCancellationRequested)return;
            if(hosts==null){ShowNetworkAbsent();return;}
            networkHostRows=NetworkHostRow.Parse(hosts.Value);
            var scopes=hosts.Value.TryGetProperty("scopes",out var sc)?sc:default;
            NetworkTraffic Scope(string name)=>scopes.ValueKind==JsonValueKind.Object&&scopes.TryGetProperty(name,out var v)?NetworkTraffic.Of(v):new(0,0);
            foreach(var name in new[]{"internet","lan","tailscale"})networkScopes[name]=Scope(name);
            string Pair(NetworkTraffic x)=>$"↓ {MainWindow.Fmt(x.In)} ↑ {MainWindow.Fmt(x.Out)}";
            var split=$"Internet {Pair(Scope("internet"))} · LAN {Pair(Scope("lan"))} · Tailscale {Pair(Scope("tailscale"))}";
            if(networkScopes.TryGetValue("local",out var local)&&local.Total>0&&!NetworkLive)split+=$" · Local {Pair(local)}";
            networkSplit=(NetworkLive&&networkZoom==null?"Last minute: ":"")+split;
            if(networkColumnsShown)
            {
                try
                {
                    var ports=await networkClient.RequestAsync("ports",new{start=f,end=t,app=networkApp,limit=200},token);
                    if(token.IsCancellationRequested)return;
                    if(ports is {} p)(networkPortRows,networkPortsCovered)=NetworkTrafficTypes.Parse(p);
                }
                catch(InvalidOperationException){networkPortRows=[];networkPortsCovered=false;}
                ShowNetworkColumnsData();
            }
            ShowNetworkSummary();
            if(seriesAnswer is {} sa)
            {
                string coverage=sa.TryGetProperty("coverage_from",out var c)&&c.ValueKind==JsonValueKind.String?$" · recorded since {Label(c.GetString(),tier)}":"";
                string gapText=gaps.Length==0?"no gaps":$"{gaps.Length} gap{(gaps.Length==1?"":"s")}: "+string.Join(", ",gaps.Take(4).Select(g=>$"{NetworkGap.Describe(g.Reason)} {g.Start.ToLocalTime():g}–{g.End.ToLocalTime():t}"))+(gaps.Length>4?", …":"");
                string unit=tier=="fine"?"5 seconds":tier;
                networkStatus.Text=$"Graph: bytes per {unit} · {gapText}{coverage} · loopback and Tailscale tunnel overhead are not in the graph"+(networkZoom is {} z?$" · totals for {z.From.ToLocalTime():g}–{z.To.ToLocalTime():t}":"");
            }
            else if(networkZoom is {} z)networkStatus.Text=$"Totals, apps and columns for {z.From.ToLocalTime():g}–{z.To.ToLocalTime():t} · double-click the graph for the whole range";
        }
        catch(InvalidOperationException error)when(!token.IsCancellationRequested){networkStatus.Text=error.Message;}
        catch(OperationCanceledException){}
    }

    static string Label(string key,string tier)=>tier is "minute" or "hour" or "fine"&&DateTimeOffset.TryParse(key,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var time)?time.ToLocalTime().ToString("g"):key;

    void ShowNetworkAbsent()
    {
        networkApps.ItemsSource=null;networkAppRows=[];networkHostRows=[];networkPortRows=[];networkChart.Set([],"minute");networkSplit="";networkTotals=new(0,0);networkScopes.Clear();
        ShowNetworkSummary();if(networkColumnsShown)ShowNetworkColumnsData();
        networkStatus.Text=(networkClient.LastError??"The network monitor service is not running.")+" The Network view reads the Pathweft network monitor service installed with Pathweft.";
    }

    void ShowNetworkApps(NetworkAppRow[] rows)
    {
        networkChoosing=true;
        try
        {
            string search=networkAppSearch.Text.Trim();
            IEnumerable<NetworkAppRow> shown=search.Length==0?rows:rows.Where(r=>r.Name?.Contains(search,StringComparison.CurrentCultureIgnoreCase)==true);
            shown=networkAppSort.SelectedIndex switch
            {
                1=>shown.OrderByDescending(r=>r.In),
                2=>shown.OrderByDescending(r=>r.Out),
                3=>shown.OrderBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase),
                _=>shown.OrderByDescending(r=>r.In+r.Out+r.Local)
            };
            var list=shown.ToArray();
            networkApps.ItemsSource=list;
            if(networkApp is {} app)networkApps.SelectedItem=list.FirstOrDefault(r=>r.App==app);
        }
        finally{networkChoosing=false;}
    }

    // NET-17, NET-28, NET-29: the gauge (download and upload totals of the range with current rates,
    // the total in the arc) and the WAN, LAN and Tailscale bars, of the selected app if there is one.
    void ShowNetworkSummary()
    {
        if(gaugeCard==null)return;
        double inRate,outRate;
        if(networkApp is {} app){var live=networkLive.FirstOrDefault(r=>r.App==app);inRate=live?.InRate??0;outRate=live?.OutRate??0;}
        else{inRate=networkRate?.In??0;outRate=networkRate?.Out??0;}
        string range=networkZoom is {} z?$"{z.From.ToLocalTime():g}\u2013{z.To.ToLocalTime():t}":NetworkRanges[Math.Max(0,networkRange.SelectedIndex)];
        gaugeCaption.Text=(networkApp==null?"All apps":networkAppName)+" \u00b7 "+range;
        gaugeDown.Text=MainWindow.Fmt(networkTotals.In);gaugeUp.Text=MainWindow.Fmt(networkTotals.Out);
        gaugeDownRate.Text=Rate(inRate);gaugeUpRate.Text=Rate(outRate);
        gaugeTotal.Text=MainWindow.Fmt(networkTotals.Total);networkGauge.Set(networkTotals.In,networkTotals.Out);
        string gauge=$"{gaugeCaption.Text}: download {gaugeDown.Text}, {gaugeDownRate.Text} now; upload {gaugeUp.Text}, {gaugeUpRate.Text} now; total {gaugeTotal.Text}";
        AutomationProperties.SetName(gaugeCard,gauge);gaugeCard.ToolTip=gauge+"\nLoopback and Tailscale tunnel overhead are not counted.";
        bool lastMinute=NetworkLive&&networkZoom==null;
        scopeCaption.Text=lastMinute?"Last minute":range;
        networkScopeRows.Children.Clear();
        long largest=Math.Max(1,new[]{"internet","lan","tailscale"}.Select(n=>networkScopes.TryGetValue(n,out var s)?s.Total:0).Max());
        foreach(var (key,label) in new[]{("internet","WAN"),("lan","LAN"),("tailscale","Tailscale")})
        {
            var s=networkScopes.TryGetValue(key,out var x)?x:new(0,0);
            // NET-31: one line per scope, as in the reference: label, figure, then the bar to their right.
            var row=new Grid();
            row.ColumnDefinitions.Add(new(){Width=GridLength.Auto,SharedSizeGroup="ScopeLabel"});
            row.ColumnDefinitions.Add(new(){Width=GridLength.Auto,SharedSizeGroup="ScopeValue"});
            row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            row.Children.Add(new TextBlock{Text=label,FontSize=12,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
            var value=new TextBlock{Text=MainWindow.Fmt(s.Total),FontSize=12,Margin=new(8,0,0,0),VerticalAlignment=VerticalAlignment.Center};value.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Grid.SetColumn(value,1);row.Children.Add(value);
            var bar=NetworkBar(s.In,s.Out,(double)s.Total/largest,6);bar.Margin=new Thickness(10,0,0,0);bar.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(bar,2);row.Children.Add(bar);
            AutomationProperties.SetName(row,$"{label} {MainWindow.Fmt(s.Total)}: download {MainWindow.Fmt(s.In)}, upload {MainWindow.Fmt(s.Out)}");
            row.ToolTip=$"{(key=="internet"?"Internet (WAN)":label)} \u00b7 {scopeCaption.Text}\n\u2193 {MainWindow.Fmt(s.In)} \u2191 {MainWindow.Fmt(s.Out)}";
            networkScopeRows.Children.Add(row);
        }
        scopeCard.ToolTip=networkSplit+"\nLoopback and Tailscale tunnel overhead are not counted.";
    }

    // A down/up proportion bar: download in the accent colour, upload in the second transfer colour.
    internal static FrameworkElement NetworkBar(long down,long up,double fraction,double height=5)
    {
        var grid=new Grid{Height=height,MinWidth=20};
        fraction=Math.Clamp(double.IsFinite(fraction)?fraction:0,0,1);double total=Math.Max(1,down+up);
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(fraction*down/total,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(fraction*up/total,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(Math.Max(0.0001,1-fraction*(down+up)/total),GridUnitType.Star)});
        var track=new Border{CornerRadius=new(height/2)};track.SetResourceReference(Border.BackgroundProperty,"Palette.12FFFFFF");Grid.SetColumnSpan(track,3);grid.Children.Add(track);
        var d=new Border{CornerRadius=new(height/2,0,0,height/2)};d.SetResourceReference(Border.BackgroundProperty,"Accent");grid.Children.Add(d);
        var u=new Border{CornerRadius=new(0,height/2,height/2,0)};u.SetResourceReference(Border.BackgroundProperty,"TransferWarn");Grid.SetColumn(u,1);grid.Children.Add(u);
        return grid;
    }

    // NET-18: Apps, Hosts, Traffic type and Scope, ranked, top 8 with "+N more".
    void ShowNetworkColumnsData()
    {
        networkColumns.Children.Clear();
        var apps=networkAppRows.Where(r=>r.Kind!="tunnel"&&(networkApp==null||r.App==networkApp)).Select(r=>(r.Name,r.In,r.Out)).Where(r=>r.In+r.Out>0);
        var hosts=networkHostRows.Select(h=>(h.Host+(h.Host==h.Address?"":"  ·  "+h.Address),h.In,h.Out));
        var scopes=new[]{("Internet","internet"),("LAN","lan"),("Tailscale","tailscale"),("Local (loopback)","local")}.Select(s=>(s.Item1,networkScopes.TryGetValue(s.Item2,out var v)?v.In:0,networkScopes.TryGetValue(s.Item2,out var w)?w.Out:0)).Where(s=>s.Item2+s.Item3>0);
        Column(0,"Apps",apps,null);
        Column(1,"Hosts",hosts,null);
        Column(2,"Traffic type",networkPortRows.Select(p=>(p.Name,p.In,p.Out)),networkPortsCovered?null:"Ports are kept with the connection rows (14 days); this range is older.");
        Column(3,"Scope",scopes,null);
        void Column(int index,string title,IEnumerable<(string Name,long In,long Out)> items,string note)
        {
            var all=items.OrderByDescending(i=>i.In+i.Out).ToArray();
            var card=new Border{Margin=new(index==0?0:4,0,index==3?0:4,0),Padding=new(10),CornerRadius=new(8),BorderThickness=new(1)};
            card.SetResourceReference(Border.BackgroundProperty,"CardBackground");card.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
            var stack=new StackPanel();card.Child=stack;
            var head=new TextBlock{Text=$"{title} · {all.Length}",FontSize=13,FontWeight=FontWeights.SemiBold,Margin=new(0,0,0,6)};stack.Children.Add(head);
            if(note!=null){var n=new TextBlock{Text=note,FontSize=11,TextWrapping=TextWrapping.Wrap};n.SetResourceReference(TextBlock.ForegroundProperty,"Muted");stack.Children.Add(n);}
            if(all.Length==0&&note==null){var n=new TextBlock{Text="Nothing recorded",FontSize=11};n.SetResourceReference(TextBlock.ForegroundProperty,"Muted");stack.Children.Add(n);}
            long top=all.Length==0?1:Math.Max(1,all[0].In+all[0].Out);
            bool open=networkExpanded.Contains(title);
            foreach(var item in open?all.Take(200):all.Take(8))
            {
                var row=new StackPanel{Margin=new(0,3,0,3)};
                var line=new DockPanel();
                var size=new TextBlock{Text=MainWindow.Fmt(item.In+item.Out),FontSize=12,Margin=new(8,0,0,0)};DockPanel.SetDock(size,Dock.Right);line.Children.Add(size);
                line.Children.Add(new TextBlock{Text=item.Name,FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=$"{item.Name}\n↓ {MainWindow.Fmt(item.In)} ↑ {MainWindow.Fmt(item.Out)}"});
                row.Children.Add(line);
                var bar=NetworkBar(item.In,item.Out,(double)(item.In+item.Out)/top,4);bar.Margin=new Thickness(0,3,0,0);row.Children.Add(bar);
                AutomationProperties.SetName(row,$"{item.Name}: download {MainWindow.Fmt(item.In)}, upload {MainWindow.Fmt(item.Out)}");
                stack.Children.Add(row);
            }
            if(all.Length>8)
            {
                var more=Action(open?"Show fewer":$"+{all.Length-8} more",()=>{if(!networkExpanded.Remove(title))networkExpanded.Add(title);ShowNetworkColumnsData();});
                more.HorizontalAlignment=HorizontalAlignment.Left;more.Margin=new Thickness(0,4,0,0);AutomationProperties.SetName(more,(open?"Show fewer ":"Show all ")+title);stack.Children.Add(more);
            }
            Grid.SetColumn(card,index);networkColumns.Children.Add(card);
        }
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
    public ImageSource Icon{get;set;}
    public string DownText=>Live?MainWindow.Fmt((long)InRate)+"/s":MainWindow.Fmt(In);
    public string UpText=>Live?MainWindow.Fmt((long)OutRate)+"/s":MainWindow.Fmt(Out);
    public string TotalText=>MainWindow.Fmt(In+Out);
    public string InTotalText=>MainWindow.Fmt(In);
    public string OutTotalText=>MainWindow.Fmt(Out);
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

// NET-18: protocol and remote port named by a fixed table; unknown ports as "TCP 1234".
internal static class NetworkTrafficTypes
{
    internal static string Name(string proto,long port)=>(proto,port) switch
    {
        ("tcp",443)=>"HTTPS",("udp",443)=>"QUIC (HTTPS)",(_,80)=>"HTTP",(_,8080)=>"HTTP (8080)",(_,53)=>"DNS",("tcp",853)=>"DNS over TLS",
        ("udp",5353)=>"mDNS",("udp",5355)=>"LLMNR",("udp",123)=>"NTP",("tcp",22)=>"SSH",("tcp",993)=>"IMAPS",("tcp",143)=>"IMAP",
        ("tcp",465) or ("tcp",587) or ("tcp",25)=>"SMTP",("tcp",995)=>"POP3S",("tcp",445)=>"SMB",("tcp",139) or ("udp",137) or ("udp",138)=>"NetBIOS",
        (_,3389)=>"RDP",("udp",41641)=>"Tailscale (WireGuard)",("udp",3478)=>"STUN",("udp",1900)=>"SSDP",("udp",67) or ("udp",68)=>"DHCP",
        ("udp",500) or ("udp",4500)=>"IPsec",("tcp",1883)=>"MQTT",("tcp",8883)=>"MQTT (TLS)",("tcp",5228)=>"Google services",("tcp",21)=>"FTP",
        _=>(proto??"other").ToUpperInvariant()+" "+port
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

// NET-28: GlassWire's half-ring gauge: the download share from the left in the accent colour,
// the upload share after it in the second transfer colour, on a muted track.
internal sealed class NetworkGauge : FrameworkElement
{
    internal long Down{get;private set;}
    internal long Up{get;private set;}
    internal void Set(long down,long up){if(Down==down&&Up==up)return;Down=down;Up=up;InvalidateVisual();}
    protected override void OnRender(DrawingContext drawing)
    {
        double width=ActualWidth,height=ActualHeight;if(width<=0||height<=0)return;
        double thickness=Math.Clamp(height*0.14,3,6);
        double radius=Math.Min(width/2-thickness/2-1,height-thickness-2);if(radius<=2)return;
        var centre=new Point(width/2,height-thickness/2-1);
        Point At(double fraction)=>new(centre.X-radius*Math.Cos(Math.PI*fraction),centre.Y-radius*Math.Sin(Math.PI*fraction));
        void Arc(double from,double to,Brush brush)
        {
            if(to-from<0.0005)return;
            var geometry=new StreamGeometry();
            using(var context=geometry.Open()){context.BeginFigure(At(from),false,false);context.ArcTo(At(to),new Size(radius,radius),0,false,SweepDirection.Clockwise,true,false);}
            geometry.Freeze();drawing.DrawGeometry(null,new Pen(brush,thickness),geometry);
        }
        Arc(0,1,TryFindResource("Palette.12FFFFFF") as Brush??Brushes.Gray);
        double total=(double)Down+Up;if(total<=0)return;
        double split=Down/total;
        Arc(0,split,TryFindResource("Accent") as Brush??Brushes.DodgerBlue);
        Arc(split,1,TryFindResource("TransferWarn") as Brush??Brushes.HotPink);
    }
}

// NET-15: download and upload per bucket, upload stacked above download, drawn with
// Pathweft's history chart geometry (PerformanceHistoryChart.SmoothRuns). A bucket with
// no rows is zero traffic, except inside a recorded gap, where it is unknown and
// drawn blank. The overview strip shows the whole range; dragging on it or on the
// chart narrows the shown window, double-click or Escape returns to the whole range.
internal sealed class NetworkChart : FrameworkElement
{
    internal readonly record struct Bucket(DateTimeOffset Start,double? In,double? Out);
    internal readonly record struct Pin(DateTimeOffset Time,string Name);
    Bucket[] buckets=[];string tier="minute";Pin[] pins=[];
    double a,b;double? hover;Point? pressed;bool overviewDrag,moving;double grab,dragFrom,dragTo;
    readonly List<(Rect Bounds,Pin[] Items)> groups=[];
    internal double Ceiling;
    internal event Action<DateTimeOffset,DateTimeOffset> RangeSelected;
    internal event Action RangeCleared;
    internal Bucket[] Points=>buckets;
    internal bool Zoomed=>buckets.Length>0&&(a>0.001||b<buckets.Length-0.001);
    internal Pin[] Pins=>pins;
    internal NetworkChart()
    {
        Focusable=true;ClipToBounds=true;Cursor=Cursors.Cross;
        AutomationProperties.SetName(this,"Network traffic graph: download and upload per time bucket, upload stacked above download. Drag to zoom; double-click for the whole range.");
    }
    internal void Set(Bucket[] values,string unit,bool keepView=false)
    {
        bool keep=keepView&&Zoomed&&values.Length==buckets.Length;
        buckets=values;tier=unit;hover=null;
        if(!keep){a=0;b=values.Length;}
        InvalidateVisual();
    }
    internal void SetPins(Pin[] values){pins=values;InvalidateVisual();}
    const double Head=24,Axis=18,Nav=30;
    Rect Plot=>new(0,Head,Math.Max(0,ActualWidth-66),Math.Max(0,ActualHeight-Head-Axis-Nav-4));
    Rect Overview=>new(0,Math.Max(0,ActualHeight-Nav+2),Math.Max(0,ActualWidth-66),Nav-6);
    double Span=>Math.Max(1e-6,b-a);
    double X(double f)=>(f-a)/Span*Plot.Width;
    double F(double x)=>a+Math.Clamp(x/Math.Max(1,Plot.Width),0,1)*Span;
    double NavX(double f)=>buckets.Length==0?0:f/buckets.Length*Overview.Width;
    double NavF(double x)=>Math.Clamp(x/Math.Max(1,Overview.Width),0,1)*buckets.Length;
    TimeSpan Width(int i)=>i+1<buckets.Length?buckets[i+1].Start-buckets[i].Start:i>0?buckets[i].Start-buckets[i-1].Start:TimeSpan.FromMinutes(1);
    internal DateTimeOffset TimeOf(double f)
    {
        if(buckets.Length==0)return default;
        int i=Math.Clamp((int)Math.Floor(f),0,buckets.Length-1);
        return buckets[i].Start+TimeSpan.FromTicks((long)(Width(i).Ticks*Math.Clamp(f-i,0,1)));
    }
    double IndexOf(DateTimeOffset t)
    {
        int lo=0,hi=buckets.Length-1;
        while(lo<hi){int mid=(lo+hi+1)/2;if(buckets[mid].Start<=t)lo=mid;else hi=mid-1;}
        return lo+Math.Clamp((t-buckets[lo].Start).TotalSeconds/Math.Max(1,Width(lo).TotalSeconds),0,1);
    }

    internal static Bucket[] Buckets(JsonElement series,string tier,DateTimeOffset start,DateTimeOffset end,NetworkGap[] gaps,int step=5)
    {
        var known=new Dictionary<DateTimeOffset,(long In,long Out)>();
        if(series.TryGetProperty("points",out var points)&&points.ValueKind==JsonValueKind.Array)
            foreach(var p in points.EnumerateArray())
                if(p.GetArrayLength()>=3&&Key(p[0].GetString(),tier) is {} at)known[Floor(at,tier,step)]=(p[1].GetInt64(),p[2].GetInt64());
        var list=new List<Bucket>();
        for(var at=Floor(start,tier,step);at<end&&list.Count<2000;at=Next(at,tier,step))
        {
            var next=Next(at,tier,step);
            if(known.TryGetValue(at,out var v))list.Add(new(at,v.In,v.Out));
            else if(gaps.Any(g=>g.Start<next&&g.End>at))list.Add(new(at,null,null));
            else list.Add(new(at,0,0));
        }
        return list.ToArray();
    }
    static DateTimeOffset? Key(string text,string tier)
    {
        if(text==null)return null;
        if(tier is "minute" or "hour" or "fine")return DateTimeOffset.TryParse(text,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var t)?t.ToUniversalTime():null;
        // Day and month keys are local calendar days (the service's local-day tiers).
        var format=tier=="day"?"yyyy-MM-dd":"yyyy-MM";
        return DateTime.TryParseExact(text,format,CultureInfo.InvariantCulture,DateTimeStyles.None,out var d)?new DateTimeOffset(DateTime.SpecifyKind(d,DateTimeKind.Local)).ToUniversalTime():null;
    }
    static DateTimeOffset Floor(DateTimeOffset t,string tier,int step)
    {
        var u=t.ToUniversalTime();
        switch(tier)
        {
            case "fine":long ticks=TimeSpan.TicksPerSecond*step;return new DateTimeOffset(u.Ticks-u.Ticks%ticks,TimeSpan.Zero);
            case "minute":return new DateTimeOffset(u.Ticks-u.Ticks%TimeSpan.TicksPerMinute,TimeSpan.Zero);
            case "hour":return new DateTimeOffset(u.Ticks-u.Ticks%TimeSpan.TicksPerHour,TimeSpan.Zero);
            case "day":return new DateTimeOffset(DateTime.SpecifyKind(t.LocalDateTime.Date,DateTimeKind.Local)).ToUniversalTime();
            default:var l=t.LocalDateTime;return new DateTimeOffset(DateTime.SpecifyKind(new DateTime(l.Year,l.Month,1),DateTimeKind.Local)).ToUniversalTime();
        }
    }
    static DateTimeOffset Next(DateTimeOffset t,string tier,int step)=>tier switch
    {
        "fine"=>t.AddSeconds(step),
        "minute"=>t.AddMinutes(1),
        "hour"=>t.AddHours(1),
        "day"=>new DateTimeOffset(DateTime.SpecifyKind(t.LocalDateTime.Date.AddDays(1),DateTimeKind.Local)).ToUniversalTime(),
        _=>new DateTimeOffset(DateTime.SpecifyKind(new DateTime(t.LocalDateTime.Year,t.LocalDateTime.Month,1).AddMonths(1),DateTimeKind.Local)).ToUniversalTime()
    };

    Brush Find(string key,Brush fallback)=>TryFindResource(key) as Brush??fallback;
    static Brush Tint(Brush brush,byte alpha){var c=(brush as SolidColorBrush)?.Color??Colors.Gray;var b=new SolidColorBrush(Color.FromArgb(alpha,c.R,c.G,c.B));b.Freeze();return b;}
    void Text(DrawingContext dc,string text,Point where,Brush brush,double size=11,double? width=null)
    {
        var formatted=new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),size,brush,VisualTreeHelper.GetDpi(this).PixelsPerDip){MaxTextWidth=Math.Max(1,Math.Min(width??double.MaxValue,ActualWidth-where.X)),MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis};
        dc.DrawText(formatted,where);
    }
    double TextWidth(string text,double size)=>new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),size,Brushes.Black,VisualTreeHelper.GetDpi(this).PixelsPerDip).Width;
    string Unit=>tier=="fine"?"5 s":tier;
    string Format=>tier is "fine"?"T":tier is "minute" or "hour"?"g":tier=="day"?"d":"Y";

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);if(ActualWidth<120||ActualHeight<110)return;
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));groups.Clear();
        var plot=Plot;var nav=Overview;
        var muted=Find("Muted",Brushes.Gray);var down=Find("Accent",Brushes.DodgerBlue);var up=Find("TransferWarn",Brushes.DarkOrange);var ink=Find("Palette.E8EEF6",Brushes.White);
        int first=Math.Max(0,(int)Math.Floor(a)),last=Math.Min(buckets.Length,(int)Math.Ceiling(b));
        double visibleMax=1;for(int i=first;i<last;i++)visibleMax=Math.Max(visibleMax,(buckets[i].In??0)+(buckets[i].Out??0));
        double max=Ceiling>0?Ceiling:visibleMax*1.08;
        for(int i=0;i<4;i++)
        {
            double y=plot.Top+plot.Height*i/3;dc.PushOpacity(.16);dc.DrawLine(new Pen(muted,1),new(0,y),new(plot.Right,y));dc.Pop();
            Text(dc,MainWindow.Fmt((long)(max*(1-i/3d))),new(plot.Right+6,y-8),muted,10);
        }
        Text(dc,"per "+Unit,new(plot.Right+6,plot.Bottom+3),muted,10);
        if(buckets.Length==0){Text(dc,"No network records in this range",new(8,plot.Top+12),muted);return;}
        var downs=new float[buckets.Length];var totals=new float[buckets.Length];
        for(int i=0;i<buckets.Length;i++){var x=buckets[i];downs[i]=x.In is {} d?(float)d:float.NaN;totals[i]=x.In is {} d2&&x.Out is {} u?(float)(d2+u):float.NaN;}
        double Y(double v)=>plot.Bottom-Math.Clamp(v/max,0,1)*plot.Height;
        var cols=new PerformanceHistoryChart.Columns(default,0,plot.Width/Span,-a*plot.Width/Span,buckets.Length);
        dc.PushClip(new RectangleGeometry(plot));
        for(int i=first;i<last;i++)
            if(buckets[i].In==null){dc.PushOpacity(.10);dc.DrawRectangle(muted,null,new Rect(X(i),plot.Top,Math.Max(1,X(i+1)-X(i)),plot.Height));dc.Pop();}
        dc.DrawGeometry(Tint(up,0x5A),null,PerformanceHistoryChart.SmoothRuns(totals,cols,Y,plot.Bottom));
        dc.DrawGeometry(Tint(down,0x6E),null,PerformanceHistoryChart.SmoothRuns(downs,cols,Y,plot.Bottom));
        dc.DrawGeometry(null,new Pen(up,1.4),PerformanceHistoryChart.SmoothRuns(totals,cols,Y,null));
        dc.DrawGeometry(null,new Pen(down,1.4),PerformanceHistoryChart.SmoothRuns(downs,cols,Y,null));
        if(pressed!=null&&!overviewDrag&&Math.Abs(dragTo-dragFrom)>0)
        {
            double l=X(Math.Min(dragFrom,dragTo)),r=X(Math.Max(dragFrom,dragTo));
            dc.DrawRectangle(Tint(down,0x22),new Pen(down,1),new Rect(l,plot.Top,Math.Max(1,r-l),plot.Height));
        }
        dc.Pop();
        // First-network-activity pins, grouped when closer than 30 px.
        var caution=Find("RiskCaution",Brushes.Orange);var back=Find("Palette.20242A",Brushes.Black);
        var visible=pins.Where(p=>p.Time>=TimeOf(a)&&p.Time<=TimeOf(b)).OrderBy(p=>p.Time).ToArray();
        var pinGroups=new List<List<Pin>>();
        foreach(var pin in visible){double px=X(IndexOf(pin.Time));if(pinGroups.Count==0||px-X(IndexOf(pinGroups[^1][0].Time))>30)pinGroups.Add(new());pinGroups[^1].Add(pin);}
        foreach(var group in pinGroups)
        {
            double px=Math.Clamp(X(IndexOf(group[0].Time)),11,Math.Max(11,plot.Right-11));
            var bounds=new Rect(px-11,plot.Top+2,22,20);groups.Add((bounds,group.ToArray()));
            dc.PushOpacity(.35);dc.DrawLine(new Pen(caution,1){DashStyle=DashStyles.Dot},new(px,bounds.Bottom),new(px,plot.Bottom));dc.Pop();
            dc.DrawRoundedRectangle(caution,null,bounds,10,10);
            string count=group.Count.ToString();Text(dc,count,new(px-TextWidth(count,11)/2,bounds.Top+2.5),back,11);
        }
        // Readout: the hovered bucket, or the latest one.
        int shown=hover is {} h?Math.Clamp((int)Math.Floor(h),0,buckets.Length-1):Array.FindLastIndex(buckets,x=>x.In!=null);
        if(shown>=0)
        {
            var bucket=buckets[shown];string V(double? v)=>v is {} x?MainWindow.Fmt((long)x):"not recorded";
            string when=(hover==null?"Latest · ":"")+bucket.Start.ToLocalTime().ToString(Format);
            Text(dc,when,new(0,3),hover==null?muted:ink,11,Math.Max(1,plot.Width*.45));
            double right=plot.Right;string upText="↑ "+V(bucket.Out),downText="↓ "+V(bucket.In);
            double uw=TextWidth(upText,12),dw=TextWidth(downText,12);
            Text(dc,upText,new(right-uw,2),up,12);Text(dc,downText,new(right-uw-14-dw,2),down,12);
        }
        if(hover is {} hv){double x=X(hv);dc.DrawLine(new Pen(ink,1){DashStyle=DashStyles.Dash},new(x,plot.Top),new(x,plot.Bottom));}
        // Time axis of the shown window.
        string startLabel=TimeOf(a).ToLocalTime().ToString(Format),endLabel=TimeOf(b).ToLocalTime().ToString(Format),midLabel=TimeOf((a+b)/2).ToLocalTime().ToString(Format);
        Text(dc,startLabel,new(0,plot.Bottom+3),muted,10);
        Text(dc,midLabel,new(Math.Max(0,plot.Width/2-TextWidth(midLabel,10)/2),plot.Bottom+3),muted,10);
        Text(dc,endLabel,new(Math.Max(0,plot.Right-TextWidth(endLabel,10)),plot.Bottom+3),muted,10);
        // Overview of the whole range with the shown window.
        var whole=new PerformanceHistoryChart.Columns(default,0,nav.Width/buckets.Length,0,buckets.Length);
        double NY(double v)=>nav.Bottom-Math.Clamp(v/Math.Max(1,buckets.Max(x=>(x.In??0)+(x.Out??0))),0,1)*nav.Height;
        dc.PushClip(new RectangleGeometry(nav));
        dc.DrawRectangle(Tint(muted,0x14),null,nav);
        dc.DrawGeometry(Tint(up,0x50),null,PerformanceHistoryChart.SmoothRuns(totals,whole,NY,nav.Bottom));
        dc.DrawGeometry(Tint(down,0x70),null,PerformanceHistoryChart.SmoothRuns(downs,whole,NY,nav.Bottom));
        dc.Pop();
        if(Zoomed)
        {
            double l=NavX(a),r=NavX(b);var region=new Rect(l,nav.Top,Math.Max(2,r-l),nav.Height);
            dc.DrawRectangle(Tint(down,0x26),new Pen(down,1),region);
            dc.DrawRectangle(down,null,new Rect(l,nav.Top,3,nav.Height));dc.DrawRectangle(down,null,new Rect(Math.Max(l,r-3),nav.Top,3,nav.Height));
        }
        if(IsKeyboardFocused)dc.DrawRectangle(null,new Pen(down,1){DashStyle=DashStyles.Dot},new Rect(1,0,Math.Max(0,ActualWidth-2),Math.Max(0,ActualHeight-1)));
    }

    void Choose(double from,double to)
    {
        from=Math.Clamp(from,0,buckets.Length);to=Math.Clamp(to,0,buckets.Length);
        if(to-from<2){double mid=(from+to)/2;from=Math.Max(0,mid-1);to=Math.Min(buckets.Length,from+2);}
        a=from;b=to;InvalidateVisual();
        if(Zoomed)RangeSelected?.Invoke(TimeOf(a),TimeOf(b));else RangeCleared?.Invoke();
    }
    internal void Reset(){if(!Zoomed)return;a=0;b=buckets.Length;InvalidateVisual();RangeCleared?.Invoke();}
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);if(buckets.Length==0)return;var p=e.GetPosition(this);
        if(pressed is {} start&&e.LeftButton==MouseButtonState.Pressed)
        {
            if(overviewDrag)
            {
                if(moving){double width=b-a;a=Math.Clamp(NavF(p.X)-grab,0,buckets.Length-width);b=a+width;}
                else{a=Math.Min(NavF(start.X),NavF(p.X));b=Math.Max(NavF(start.X),NavF(p.X));if(b-a<1)b=Math.Min(buckets.Length,a+1);}
            }
            else dragTo=F(p.X);
            InvalidateVisual();return;
        }
        hover=Plot.Contains(p)?F(p.X):null;
        var group=groups.FirstOrDefault(g=>g.Bounds.Contains(p));
        ToolTip=group.Items==null?null:"First network activity\n"+string.Join("\n",group.Items.Take(10).Select(x=>$"{x.Time.ToLocalTime():g} · {x.Name}"))+(group.Items.Length>10?$"\n{group.Items.Length:N0} apps in this group":"");
        InvalidateVisual();
    }
    protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);hover=null;InvalidateVisual();}
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);Focus();if(buckets.Length==0)return;var p=e.GetPosition(this);
        if(e.ClickCount>=2){Reset();e.Handled=true;return;}
        if(Overview.Contains(p)){overviewDrag=true;moving=Zoomed&&NavF(p.X)>=a&&NavF(p.X)<=b;grab=NavF(p.X)-a;}
        else if(Plot.Contains(p)){overviewDrag=false;dragFrom=dragTo=F(p.X);}
        else return;
        pressed=p;CaptureMouse();e.Handled=true;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);if(pressed is not {} start)return;
        var end=e.GetPosition(this);pressed=null;ReleaseMouseCapture();
        if(overviewDrag){if(Math.Abs(end.X-start.X)>3||moving)Choose(a,b);}
        else if(Math.Abs(end.X-start.X)>5)Choose(Math.Min(dragFrom,dragTo),Math.Max(dragFrom,dragTo));
        InvalidateVisual();e.Handled=true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);pressed=null;InvalidateVisual();}
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e){base.OnMouseRightButtonUp(e);if(Zoomed){Reset();e.Handled=true;}}
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);if(buckets.Length<3||!Plot.Contains(e.GetPosition(this)))return;
        double at=F(e.GetPosition(this).X),ratio=(at-a)/Span,span=Math.Clamp(Span*Math.Pow(.8,e.Delta/120d),2,buckets.Length);
        double from=Math.Clamp(at-span*ratio,0,buckets.Length-span);Choose(from,from+span);e.Handled=true;
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if(e.Key==System.Windows.Input.Key.Escape&&Zoomed){Reset();e.Handled=true;}
    }
}
