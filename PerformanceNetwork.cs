using System.Globalization;
using System.IO;
using System.Text;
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

// NET-10, NET-14..18, NET-26..29, NET-32..38: the Network view, a mode of its own beside
// Performance, fed by the network monitor service (NET-07 pipe). GlassWire's layout, controls
// and features in Pathweft's palette and fonts: three widgets, Traffic Monitor, Protect and
// Network Scanner, which are also the view's tab selectors (NET-35). Traffic Monitor: overlaid
// download/upload areas with the scale and pause on the plot, first-activity pins on the curve,
// the gauge and WAN/LAN/Tailscale bars under the graph and the navigator below them, an apps
// panel, a columns mode and the world map (NET-39..41). Protect: NetworkProtect.cs with the new-app digest (NetworkDigest.cs);
// Network Scanner: NetworkScanner.cs.
internal sealed partial class PerformancePanel
{
    internal const int Network=5;
    NetworkClient networkClient=NetworkClient.Shared,protectReader,columnsReader,hoverReader;
    // NET-73: the hovered slice's top apps are asked for on a connection of their own, so a slow hosts query
    // never holds them up; answers are kept per slice while the range shows.
    NetworkClient HoverReader
    {
        get
        {
            if(hoverReader?.PipeName==networkClient.PipeName)return hoverReader;
            hoverReader?.Dispose();return hoverReader=new(networkClient.PipeName);
        }
    }
    readonly DispatcherTimer networkHoverDelay=new(){Interval=TimeSpan.FromMilliseconds(150)};
    readonly Dictionary<(long,long),NetworkChart.HoverApp[]> networkHoverCache=new();
    (int Index,DateTimeOffset Start,DateTimeOffset End) networkHoverAt=(-1,default,default);
    CancellationTokenSource networkHoverCancel;Task networkHoverLoad=Task.CompletedTask;
    // NET-57: Protect's loads read on a connection of their own (the service serves each connection on
    // its own thread), so its slow 24-hour queries do not hold up the Traffic Monitor's requests.
    NetworkClient ProtectReader
    {
        get
        {
            if(protectReader?.PipeName==networkClient.PipeName)return protectReader;
            protectReader?.Dispose();return protectReader=new(networkClient.PipeName);
        }
    }
    // NET-65: Columns asks for the traffic types on a connection of its own, at the same time as the hosts.
    NetworkClient ColumnsReader
    {
        get
        {
            if(columnsReader?.PipeName==networkClient.PipeName)return columnsReader;
            columnsReader?.Dispose();return columnsReader=new(networkClient.PipeName);
        }
    }
    readonly DispatcherTimer networkTimer=new(){Interval=TimeSpan.FromSeconds(2)};
    readonly Queue<(DateTimeOffset Time,double? Value)> networkHistory=new();
    (double In,double Out)? networkRate;string networkIssue="Connecting to the network service";
    NetworkAppRow[] networkLive=[];
    Task networkPoll=Task.CompletedTask;bool networkPolling;
    readonly Grid networkView=new();
    readonly TextBlock networkTitle=new(){FontSize=18,FontWeight=FontWeights.SemiBold,Text="Network"};
    readonly ContentControl networkPage=new(){Focusable=false};
    int networkTab;
    readonly Grid trafficPage=new();
    readonly ComboBox networkRange=new(){MinWidth=120};
    readonly Button networkScale=new(),networkGraphMode=new(),networkColumnsMode=new(),networkMapMode=new(),networkPause=new(),networkMini=new(),networkFilter=new(),networkExport=new(),networkLiveButton=new();
    // NET-39: the map in the graph's place, with Live Connections and the zoom buttons on it.
    readonly NetworkMap networkMap=new(){Margin=new(0,8,0,0),ClipToBounds=true};
    readonly Grid networkMapHost=new(){Visibility=Visibility.Collapsed};
    Border networkZoomPill;
    // NET-48: a clicked country's hosts, as GlassWire lists them.
    readonly Popup networkCountryPopup=new(){StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Relative,PopupAnimation=PopupAnimation.Fade};
    readonly StackPanel networkCountryRows=new();readonly TextBlock networkCountryTitle=new(){FontSize=12,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
    readonly Image networkCountryFlag=new(){Width=16,Height=11,Margin=new(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
    // NET-53: the card a graph pin opens, after GlassWire's event card; grouped pins page through a strip of markers.
    readonly Popup networkPinPopup=new(){StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Relative,PopupAnimation=PopupAnimation.Fade};
    readonly StackPanel networkPinStrip=new(){Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
    readonly Grid networkPinPager=new(){Margin=new(0,0,0,8)};
    readonly TextBlock networkPinWhen=new(){FontSize=12},networkPinTitle=new(){FontSize=14,FontWeight=FontWeights.SemiBold,Margin=new(0,1,0,8),TextWrapping=TextWrapping.Wrap},
        networkPinText=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,10)},networkPinName=new(){FontSize=12,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
    readonly Image networkPinIcon=new(){Width=16,Height=16,Margin=new(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
    Button networkPinPrevious,networkPinNext;NetworkChart.Pin[] networkPinItems=[];int networkPinIndex;
    readonly TextBlock networkMapCaption=new(){FontSize=11,Margin=new(0,10,0,0),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false};
    bool networkMapShown,networkMapLive=Settings.NetworkMapLive;string networkMapView;
    NetworkHostRow[] networkMapHosts=[];
    // NET-41: WAN & LAN (0), WAN (1) or LAN (2), for the hosts, the countries and the map.
    int networkWanLan;
    Button networkAppsClose;readonly TextBlock networkWanLanText=new(){Text="WAN & LAN",VerticalAlignment=VerticalAlignment.Center};readonly ContextMenu networkWanLanMenu=new();
    readonly NetworkChart networkChart=new(){MinHeight=160,Margin=new(0,8,0,0)};
    // NET-36: the navigator under the gauge row, also shown under Columns.
    readonly NetworkChart networkNavigator=new(){OverviewOnly=true,Height=46,Margin=new(0,6,0,0)};
    readonly Grid networkColumns=new(){Margin=new(0,8,0,4),Visibility=Visibility.Collapsed};
    readonly Grid networkSummary=new(){Margin=new(0,10,0,0)};
    // NET-35: the Network view's own bottom strip: the Traffic Monitor card, Protect and Network Scanner.
    readonly UniformGrid networkCards=new(){Columns=3,Visibility=Visibility.Collapsed};
    readonly NetworkGauge networkGauge=new(){Height=44,MinWidth=70,Margin=new(10,0,10,0)};
    readonly TextBlock gaugeCaption=new(){FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis},gaugeDown=new(){FontSize=20,FontWeight=FontWeights.SemiBold},gaugeDownRate=new(){FontSize=11},
        gaugeUp=new(){FontSize=20,FontWeight=FontWeights.SemiBold,TextAlignment=TextAlignment.Right},gaugeUpRate=new(){FontSize=11,TextAlignment=TextAlignment.Right},
        gaugeTotal=new(){FontSize=13,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom};
    readonly StackPanel networkScopeRows=new();
    Button protectCard,scannerCard;
    readonly TextBlock protectCardValue=new(),protectCardText=new(),scannerCardValue=new(),scannerCardText=new();
    readonly Grid networkHeading=new(){Margin=new(0,0,0,8)};
    // NET-27: the window's caption buttons overlay the card's top-right corner; the one-row header keeps clear of them.
    // The window's caption buttons sit over the top right of the Network and Thermals pages; their headers keep clear of them.
    double captionInset;
    internal double CaptionInset{set{captionInset=Math.Max(0,value);networkHeading.Margin=new Thickness(0,0,captionInset,8);}}
    bool networkOnly;
    readonly Border networkAppsPanel=new(){Width=300,Margin=new(0,0,12,0),Padding=new(0,0,10,0),BorderThickness=new(0,0,1,0),Visibility=Visibility.Collapsed};
    readonly TextBox networkAppSearch=new(){Margin=new(0,0,0,6),Visibility=Visibility.Collapsed};
    int networkAppSort;
    readonly ListView networkApps=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    readonly TextBlock networkStatus=new(){FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new(0,6,0,0)};
    // NET-36: the status line shows only errors and an absent service; the graph's coverage is its tooltip.
    bool networkStatusError;
    string networkSplit="";
    NetworkAppRow[] networkAppRows=[];
    NetworkHostRow[] networkHostRows=[];
    (string Name,long In,long Out)[] networkPortRows=[];bool networkPortsCovered=true;
    NetworkTraffic networkTotals=new(0,0);
    readonly Dictionary<string,NetworkTraffic> networkScopes=new();string shownScopes;
    readonly HashSet<string> networkExpanded=new();
    NetworkIdentity[] networkIdentities=[];DateTimeOffset networkIdentitiesAt;
    CancellationTokenSource networkCancel;Task networkLoad=Task.CompletedTask;
    long? networkApp;string networkAppName,networkAppKind;bool networkChoosing,networkPaused,networkColumnsShown;
    (DateTimeOffset From,DateTimeOffset To)? networkZoom;DateTimeOffset networkLoadedAt;
    static readonly (string Label,double Bytes)[] NetworkScales={("Auto",0),("1 MB",1e6),("10 MB",1e7),("100 MB",1e8),("1 GB",1e9),("10 GB",1e10)};
    // #50 item 8 (NET-71): the graph's legend row: resolution, gaps (a list on click), Recorded since and the zoom with its clear.
    readonly WrapPanel networkLegend=new(){Margin=new(0,6,0,0)};
    NetworkGap[] networkLegendGaps=[];
#if DEBUG
    internal Task NetworkLoadForVerification=>networkLoad;
    internal Task NetworkHoverReadyForVerification=>networkHoverLoad;
    internal Task NetworkPollForVerification=>networkPoll;
    internal string NetworkStatusForVerification=>networkStatus.Text;
    internal string[] NetworkLegendForVerification=>networkLegend.Children.OfType<FrameworkElement>().Select(e=>e switch{Border{Child:TextBlock t}=>t.Text,TextBlock t=>t.Text,_=>""}).ToArray();
    internal string[] NetworkGapListForVerification=>networkLegendGaps.Select(GapLine).ToArray();
    internal void ClearNetworkZoomFromLegendForVerification()=>networkLegend.Children.OfType<Border>().First(b=>b.Tag as string=="zoom").RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonUpEvent});
    internal bool NetworkStatusShownForVerification=>networkStatus.Visibility==Visibility.Visible;
    internal string NetworkTitleForVerification=>networkTitle.Text;
    internal string NetworkSplitForVerification=>networkSplit;
    internal string NetworkCardForVerification=>values[Network].Text+" | "+subtitles[Network].Text;
    internal (DateTimeOffset Time,double? Value)[] NetworkHistoryForVerification=>networkHistory.ToArray();
    internal int NetworkRangeIndexForVerification=>networkRange.SelectedIndex;
    internal string NetworkRangeTextForVerification=>networkRange.SelectedItem as string;
    internal string[] NetworkRangesForVerification=>(string[])networkRange.ItemsSource;
    internal string ProtectCardForVerification=>protectCardValue.Text+" | "+protectCardText.Text;
    internal string ScannerCardForVerification=>scannerCardValue.Text+" | "+scannerCardText.Text;
    internal DockPanel NetworkToolbarForVerification=>(DockPanel)networkFilter.Parent;
    internal NetworkChart NetworkNavigatorForVerification=>networkNavigator;
    internal bool NetworkPausedForVerification=>networkPaused;
    internal bool NetworkMiniBesidePauseForVerification=>networkMini.Parent==networkPause.Parent&&networkTools.Children.OfType<Button>().All(b=>b.ToolTip as string!="Small graph window on top");
    internal bool NetworkSummaryShownForVerification=>networkSummary.IsVisible;
    internal NetworkAppRow[] NetworkAppsForVerification=>(networkApps.ItemsSource as NetworkAppRow[]??[]).Where(r=>!r.All).ToArray();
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
    internal bool PerformanceCardsShownForVerification=>cards.Visibility==Visibility.Visible&&cards.Children.Count-(cards.Children.Contains(thermalsCard)?1:0)-(cards.Children.Contains(batteryCard)?1:0)==5&&!cards.Children.Contains(buttons[Network]);
    internal string NetworkGaugeForVerification=>$"{gaugeDown.Text}|{gaugeDownRate.Text}|{gaugeTotal.Text}|{gaugeUp.Text}|{gaugeUpRate.Text}|{networkGauge.Down}/{networkGauge.Up}";
    internal string NetworkScopesForVerification=>string.Join(" · ",networkScopeRows.Children.OfType<FrameworkElement>().Select(AutomationProperties.GetName));
    internal FrameworkElement NetworkHeaderForVerification=>(FrameworkElement)networkView.Children[0];
    internal int NetworkTabForVerification=>networkTab;
    internal void NetworkTabSelectForVerification(int tab)=>SelectNetworkTab(tab);
    internal void NetworkShowColumnsForVerification(bool on)=>ShowNetworkColumns(on);
    internal void NetworkZoomForVerification(DateTimeOffset? from,DateTimeOffset? to)=>ZoomNetwork(from,to);
    internal void NetworkFilterPanelForVerification(bool on)=>ShowAppsPanel(on,remember:true);
    internal bool NetworkMapLiveOnForVerification=>networkMapLive&&networkMap.Live;
    internal bool NetworkFilterButtonShownForVerification=>networkFilter.Visibility==Visibility.Visible;
    internal bool NetworkFilterPanelShownForVerification=>networkAppsPanel.Visibility==Visibility.Visible;
    internal void NetworkRangeForVerification(string label)=>TimeWindows.Select(networkRange,label);
    internal void NetworkAppForVerification(int index)=>networkApps.SelectedIndex=index+1;
    internal Task NetworkPollNowForVerification(){PollNetwork();return networkPoll;}
    internal void NetworkPauseForVerification(bool on)=>PauseNetwork(on);
    internal NetworkMap NetworkMapForVerification=>networkMap;
    internal Popup NetworkCountryPopupForVerification=>networkCountryPopup;
    internal Popup NetworkPinPopupForVerification=>networkPinPopup;
    internal string NetworkPinCardForVerification=>$"{networkPinWhen.Text}|{networkPinTitle.Text}|{networkPinText.Text}|{networkPinName.Text}|{networkPinStrip.Children.Count}|{networkPinPager.Visibility==Visibility.Visible}";
    internal int NetworkPinIndexForVerification=>networkPinIndex;
    internal void NetworkPinStepForVerification(int delta)=>ShowPin(networkPinIndex+delta);
    internal string[] NetworkCountryRowsForVerification=>networkCountryRows.Children.OfType<FrameworkElement>().Select(AutomationProperties.GetName).ToArray();
    internal string NetworkCountryTitleForVerification=>networkCountryTitle.Text;
    internal void NetworkReloadForVerification()=>LoadNetwork(appsToo:false,series:false);
    internal bool NetworkMapShownForVerification=>networkMapHost.Visibility==Visibility.Visible;
    internal string NetworkMapCaptionForVerification=>networkMapCaption.Text;
    internal bool NetworkMapCaptionShownForVerification=>networkMapCaption.Parent!=null;
    internal bool NetworkMapUnderToolbarForVerification=>Grid.GetRow(networkMapHost)==0&&Grid.GetRowSpan(networkMapHost)==2;
    internal bool NetworkLiveSwitchForVerification=>networkLiveButton.Content is StackPanel row&&row.Children.OfType<Border>().Any(b=>b.Child is System.Windows.Shapes.Ellipse);
    internal string[] NetworkZoomOrderForVerification=>((StackPanel)networkZoomPill.Child).Children.OfType<Button>().Select(b=>AutomationProperties.GetName(b)).ToArray();
    internal void NetworkModeForVerification(int mode)=>ShowNetworkMode(mode);
    internal void NetworkMapLiveForVerification(bool on)=>SetNetworkMapLive(on);
    internal void NetworkWanLanForVerification(int index)=>SetNetworkWanLan(index);
    internal string NetworkCsvForVerification=>NetworkCsv();
    internal bool NetworkAppsCloseShownForVerification=>networkAppsClose.Visibility==Visibility.Visible;
    internal void NetworkClickForVerification(bool close)=>(close?networkAppsClose:networkFilter).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal double NetworkColumnsWidthForVerification=>((ScrollViewer)networkColumns.Tag).ActualWidth;
    internal bool NetworkExportShownForVerification=>networkExport.Visibility==Visibility.Visible;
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
    internal static Border NetworkPill(params Button[] segments)
    {
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(var segment in segments){segment.SetResourceReference(StyleProperty,"NetworkSegment");row.Children.Add(segment);}
        var pill=new Border{Child=row,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};pill.SetResourceReference(StyleProperty,"NetworkPill");
        return pill;
    }
    internal static Button NetworkSegment(Button button,string glyph,string label,string name)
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
        // NET-35: one header row with the title, beside the caption buttons, where Back to files is (issue 112).
        // The three widgets in the bottom strip are the tab selectors, so the header has no tabs.
        var heading=networkHeading;
        networkTitle.FontSize=16;networkTitle.VerticalAlignment=VerticalAlignment.Center;networkTitle.TextTrimming=TextTrimming.CharacterEllipsis;heading.Children.Add(networkTitle);BuildNetworkHeading(heading);
        networkView.Children.Add(heading);
        Grid.SetRow(networkPage,1);networkView.Children.Add(networkPage);
        networkStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");networkStatus.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=networkStatus});
        Grid.SetRow(networkStatus,2);networkView.Children.Add(networkStatus);
        BuildTraffic();BuildProtect();BuildNetworkDigest();BuildNetworkAlerts();BuildNetworkMini();BuildScanner();BuildControlD();BuildNetworkWidgets();
        networkTimer.Tick+=(_,_)=>{PollNetwork();ShowDownloadsCard();PollDownloadsWidget();};// #233: the Downloads card follows its setting and stats on every visible tick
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
            // NET-30, NET-35: the widgets show without the Network view, so they load their own data.
            if(value){_=Task.Run(()=>{try{NetworkGeo.Country("8.8.8.8");}catch(InvalidOperationException){}});LoadNetwork();LoadProtect();if(networkDigestState==null)CheckNetworkDigest();if(AutomaticNetworkDigest)CheckNetworkAlerts();ShowScannerCard();ShowControlDCard();ShowDownloadsCard();}
            if(value&&Showing){networkTimer.Start();PollNetwork();PollDownloadsWidget();}else if(!value)networkTimer.Stop();
            UpdateDownloadsTimer();
        }
    }
    void ShowCards()
    {
        cards.Visibility=networkOnly?Visibility.Collapsed:Visibility.Visible;
        networkCards.Visibility=networkOnly?Visibility.Visible:Visibility.Collapsed;
    }

    // NET-35: GlassWire's three widgets in the performance cards' style, which are also the view's
    // tab selectors: Traffic Monitor (the Network card, built with the performance cards), Protect
    // and Network Scanner. The open tab's widget is marked like a selected performance card.
    void BuildNetworkWidgets()
    {
        headings[Network].Text="Traffic Monitor";AutomationProperties.SetName(buttons[Network],"Traffic Monitor");
        Button Widget(string title,TextBlock value,TextBlock text,FrameworkElement foot,int tab)
        {
            var heading=new TextBlock{Text=title,FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};heading.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            value.Text="—";value.FontSize=20;value.FontWeight=FontWeights.SemiBold;value.TextTrimming=TextTrimming.CharacterEllipsis;value.Margin=new Thickness(5,0,0,0);
            var header=new Grid{MinHeight=27};header.RowDefinitions.Add(new(){Height=GridLength.Auto});header.RowDefinitions.Add(new(){Height=GridLength.Auto});header.ColumnDefinitions.Add(new());header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            header.Children.Add(heading);header.Children.Add(value);Grid.SetColumn(value,1);
            text.FontSize=11;text.TextTrimming=TextTrimming.CharacterEllipsis;text.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            // The foot row (NET-68: a bar) takes the place of the performance cards' graph, so the widgets keep their height (NET-31).
            var body=new StackPanel();body.Children.Add(header);body.Children.Add(text);body.Children.Add(foot);
            var button=new Button{Content=body,Padding=new Thickness(12,9,14,9),Margin=new Thickness(0,0,tab>=2?0:10,0),Focusable=true,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
            button.SetResourceReference(StyleProperty,"PerformanceCard");AutomationProperties.SetName(button,title);
            button.Click+=(_,_)=>OpenNetworkTab(tab);
            networkCards.Children.Add(button);return button;
        }
        protectCard=Widget("Protect",protectCardValue,protectCardText,WidgetFoot(protectCardBar,protectCardBadge),1);
        // CTRLD-02 (owner: "move the ControlD widget to the left of Network Scanner"): Control D between Protect and
        // Network Scanner, while it is on in Settings and a token is saved; Network Scanner stays last.
        controldCard=Widget("Control D",controldCardValue,controldCardText,WidgetFoot(controldCardBar,null),3);
        scannerCard=Widget("Network Scanner",scannerCardValue,scannerCardText,WidgetFoot(scannerCardBar,null),2);
        downloadsCard=Widget("Downloads",downloadsCardValue,downloadsCardText,WidgetFoot(downloadsCardBar,null),4);downloadsCard.Margin=new Thickness(0);
        ShowControlDCard();ShowDownloadsCard();
        RefreshProtectCard();ShowScannerCard();ShowScannerAuto(); // NET-38: a saved Auto-scan resumes when Pathweft starts.
        ShowNetworkSummary();
    }
    void DensifyNetworkWidgets(bool compact,bool tight)
    {
        foreach(var (card,value,text) in new[]{(protectCard,protectCardValue,protectCardText),(scannerCard,scannerCardValue,scannerCardText),(controldCard,controldCardValue,controldCardText),(downloadsCard,downloadsCardValue,downloadsCardText)})
        {
            var header=(Grid)value.Parent;header.MinHeight=compact?42:27;
            Grid.SetRow(value,compact?1:0);Grid.SetColumn(value,compact?0:1);Grid.SetColumnSpan(value,compact?2:1);
            // NET-31: the same number scale as the performance cards' values.
            value.FontSize=tight?11:compact?16:20;value.Margin=new Thickness(compact?0:5,0,0,0);
            text.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            card.Padding=tight?new Thickness(6,9,6,9):new Thickness(12,9,14,9);
        }
        widgetGap=tight?4:10;
        protectCard.Margin=new Thickness(0,0,widgetGap,0);
        controldCard.Margin=new Thickness(0,0,controldCard.Visibility==Visibility.Visible?widgetGap:0,0);scannerCard.Margin=new Thickness(0);
    }
    double widgetGap=10;

    // NET-35: a widget opens the Network view on its tab.
    void OpenNetworkTab(int tab)
    {
        networkTab=tab;
        if(selected!=Network)Select(Network);else SelectNetworkTab(tab);
    }

    void SelectNetworkTab(int tab)
    {
        HangLog.Doing("Network: "+tab switch{1=>"Protect",2=>"Scanner",3=>"Control D",4=>"Downloads",5=>"Events",_=>"Traffic"});
        networkTab=tab;
        if(tab==3&&!ControlDShown)tab=networkTab=0;
        if(tab==4&&!DownloadsShown)tab=networkTab=0;
        if(tab==4)BuildDownloadsView();
        networkPage.Content=tab switch{1=>protectPage,2=>scannerPage,3=>controldPage,4=>downloadsPage,5=>EventsPage(),_=>trafficPage};
        ShowNetworkStatus();ShowNetworkTitle();MarkNetworkWidgets();UpdateDownloadsTimer();
        if(selected!=Network)return;
        // NET-57: the tab opens at once with what the widgets already loaded; a load still running
        // finishes into it instead of being cancelled and started again.
        if(tab==0){if(networkLoad.IsCompleted)LoadNetwork();}else if(tab==1){if(protectLoad.IsCompleted)LoadProtect();}else if(tab==3)LoadControlD();else if(tab==4){if(downloadsRefreshTask.IsCompleted)downloadsRefreshTask=RefreshDownloadsAsync();}else if(tab==5)_=networkInbox.RefreshAsync();else LoadScanner();
    }
    void ShowNetworkTitle()=>networkTitle.Text=networkTab switch{1=>"Protect",2=>"Network Scanner",3=>"Control D",4=>"Downloads",5=>"Events",_=>networkAppName==null?"Traffic Monitor":"Traffic Monitor · "+networkAppName};
    // The status line belongs to the Traffic Monitor and shows only an error or an absent service.
    void ShowNetworkStatus()=>networkStatus.Visibility=networkTab==0&&networkStatusError?Visibility.Visible:Visibility.Collapsed;
    void MarkNetworkWidgets()
    {
        if(protectCard==null)return;
        foreach(var (card,tab) in new[]{(buttons[Network],0),(protectCard,1),(scannerCard,2),(controldCard,3),(downloadsCard,4)})
        {
            bool on=selected==Network&&networkTab==tab;
            card.Tag=on?"on":null;AutomationProperties.SetItemStatus(card,on?"Selected":"");
        }
    }

    // NET-35, NET-68: the Protect widget, from the last Protect load and the new-app digest.
    void RefreshProtectCard()
    {
        if(protectCard==null)return;
        int blocked=protectRows.Count(x=>x.InBlocked||x.OutBlocked),fresh=networkDigest.Length;
        var digestState=networkDigestState;var now=DateTimeOffset.UtcNow;
        int review=networkDigest.Count(i=>i.Reason!=null&&digestState?.Quiet(i.App.Target,now)!=true);
        protectCardValue.Text=protectLoaded?(protectOn?"On":"Off"):"—";
        if(protectLoaded)protectCardValue.SetResourceReference(TextBlock.ForegroundProperty,protectOn?"NetworkAllowed":"RiskHigh");else protectCardValue.ClearValue(TextBlock.ForegroundProperty);
        protectCardText.Text=protectLoaded?$"{blocked:N0} of {protectRows.Length:N0} app{(protectRows.Length==1?"":"s")} {(protectRows.Any(x=>x.FirewallInactive||x.PolicyOnly)?"with block rules":"blocked")}":"Waiting for the network service";
        ShowProtectWidgetBar(protectRows.Length-blocked,blocked,fresh,review);
        string text=$"Protect {protectCardValue.Text} · {protectCardText.Text} · {fresh:N0} new this week";
        AutomationProperties.SetName(protectCard,text);protectCard.ToolTip=text+(review>0?$", {review:N0} to review":"")+"\nPathweft's firewall table: block or allow each app's incoming and outgoing traffic.";
    }

    void BuildTraffic()
    {
        trafficPage.ColumnDefinitions.Add(new(){Width=GridLength.Auto});trafficPage.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        // NET-16, NET-36: the apps panel, flush at the left over the full height: "Apps" with sort,
        // search and close, then the apps, "All apps" first.
        networkAppsPanel.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
        var panel=new DockPanel();networkAppsPanel.Child=panel;
        var top=new DockPanel{Margin=new(0,0,0,6)};DockPanel.SetDock(top,Dock.Top);
        Button IconButton(string glyph,string name,Action click)
        {
            var button=Action(glyph,click);button.FontFamily=new("Segoe Fluent Icons");button.FontSize=13;button.Width=button.MinWidth=30;button.MinHeight=30;button.Padding=new Thickness(0);
            AutomationProperties.SetName(button,name);button.ToolTip=name;DockPanel.SetDock(button,Dock.Right);top.Children.Add(button);return button;
        }
        networkAppsClose=IconButton("","Close the apps panel",()=>ShowAppsPanel(false,remember:true));
        IconButton("","Search apps",()=>
        {
            bool on=networkAppSearch.Visibility!=Visibility.Visible;
            networkAppSearch.Visibility=on?Visibility.Visible:Visibility.Collapsed;
            if(on)networkAppSearch.Focus();else networkAppSearch.Text="";
        });
        var sortMenu=new ContextMenu();
        foreach(var (label,index) in new[]{("By total",0),("By download",1),("By upload",2),("By name",3)})
        {
            var item=new MenuItem{Header=label,IsCheckable=true,IsChecked=index==0};
            item.Click+=(_,_)=>{networkAppSort=index;foreach(MenuItem other in sortMenu.Items)other.IsChecked=other==item;ShowNetworkApps(networkAppRows);};
            sortMenu.Items.Add(item);
        }
        Button sort=null;
        sort=IconButton("","Sort apps",()=>{sortMenu.PlacementTarget=sort;sortMenu.Placement=PlacementMode.Bottom;sortMenu.IsOpen=true;});
        var appsTitle=new TextBlock{Text="Apps",FontSize=14,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};DockPanel.SetDock(appsTitle,Dock.Left);top.Children.Add(appsTitle);
        // NET-41: GlassWire's WAN & LAN choice beside "Apps".
        foreach(var (label,index) in new[]{("WAN & LAN",0),("WAN",1),("LAN",2)})
        {
            var item=new MenuItem{Header=label,IsCheckable=true,IsChecked=index==0};item.Click+=(_,_)=>SetNetworkWanLan(index);networkWanLanMenu.Items.Add(item);
        }
        var wanContent=new StackPanel{Orientation=Orientation.Horizontal};wanContent.Children.Add(networkWanLanText);
        wanContent.Children.Add(new TextBlock{Text="\uE70D",FontFamily=new("Segoe Fluent Icons"),FontSize=9,Margin=new(5,1,0,0),VerticalAlignment=VerticalAlignment.Center});
        var wan=new Button{Content=wanContent,FontSize=11,MinHeight=26,Padding=new Thickness(6,1,6,1),Margin=new Thickness(8,0,0,0),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center};
        wan.SetResourceReference(StyleProperty,"AuxiliaryAction");AutomationProperties.SetName(wan,"WAN and LAN filter");
        wan.ToolTip="Hosts, countries and the map: internet (WAN), local network and Tailscale (LAN), or both. App totals are not split.";
        wan.Click+=(_,_)=>{networkWanLanMenu.PlacementTarget=wan;networkWanLanMenu.Placement=PlacementMode.Bottom;networkWanLanMenu.IsOpen=true;};
        top.Children.Add(wan);
        panel.Children.Add(top);
        networkAppSearch.SetResourceReference(StyleProperty,"PerformanceFilter");networkAppSearch.Tag="Search apps";DockPanel.SetDock(networkAppSearch,Dock.Top);
        AutomationProperties.SetName(networkAppSearch,"Search apps");networkAppSearch.TextChanged+=(_,_)=>ShowNetworkApps(networkAppRows);
        panel.Children.Add(networkAppSearch);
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
            long? app=row==null||row.All?null:row.App;
            if(app==networkApp)return;
            networkApp=app;networkAppName=app==null?null:row.Name;networkAppKind=app==null?null:row.Kind;LoadNetwork(appsToo:false);
        };
        trafficPage.Children.Add(networkAppsPanel);
        var main=new Grid();Grid.SetColumn(main,1);trafficPage.Children.Add(main);
        foreach(var height in new[]{GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto,GridLength.Auto,GridLength.Auto})main.RowDefinitions.Add(new(){Height=height});
        // The toolbar: Filter at the left, graph/columns in the middle, the range at the right (NET-34).
        var bar=new DockPanel();
        NetworkToggle(networkFilter,"Filter","Show the apps panel","");networkFilter.Click+=(_,_)=>ShowAppsPanel(true,remember:true);
        DockPanel.SetDock(networkFilter,Dock.Left);bar.Children.Add(networkFilter);ShowAppsPanel(Settings.NetworkAppsPanel);main.Children.Add(BuildNetworkFilters(bar));
        FillNetworkRanges(null);networkRange.MinHeight=32;networkRange.Margin=new Thickness(6,0,0,6);
        networkRange.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(networkRange,"Network time range");networkRange.ToolTip="Network time range";
        networkRange.SelectionChanged+=(_,_)=>NetworkRangeChosen();
        DockPanel.SetDock(networkRange,Dock.Right);bar.Children.Add(networkRange);
        // NET-41: Export beside the range, in Columns.
        NetworkToggle(networkExport,"\uEDE1","Export the columns as a CSV file");networkExport.FontFamily=new("Segoe Fluent Icons");networkExport.Width=networkExport.MinWidth=32;networkExport.Padding=new Thickness(0);
        networkExport.Visibility=Visibility.Collapsed;networkExport.Click+=(_,_)=>ExportNetwork();DockPanel.SetDock(networkExport,Dock.Right);bar.Children.Add(networkExport);
        // NET-27: Graph and Columns as GlassWire's icon pill.
        NetworkSegment(networkGraphMode,"",null,"Show the traffic graph");networkGraphMode.Click+=(_,_)=>ShowNetworkMode(0);
        NetworkSegment(networkColumnsMode,"",null,"Show hosts, traffic types and countries in columns");networkColumnsMode.Click+=(_,_)=>ShowNetworkMode(1);
        NetworkSegment(networkMapMode,"\uE774",null,"Show the world map");networkMapMode.Click+=(_,_)=>ShowNetworkMode(2);
        // NET-77: the DNS lookups per app, failed ones included.
        NetworkSegment(networkLookupsMode,"\uE721",null,"Show the DNS lookups per app");networkLookupsMode.Click+=(_,_)=>ShowNetworkMode(3);
        var modes=NetworkPill(networkGraphMode,networkColumnsMode,networkMapMode,networkLookupsMode);modes.Margin=new Thickness(0,0,0,6);bar.Children.Add(modes);
        networkGraphMode.Tag="on";
        // NET-36: the scale as "<top> ⌄" at the plot's top-left and Pause at its top-right.
        var chartHost=new Grid();Grid.SetRow(chartHost,1);main.Children.Add(chartHost);
        chartHost.Children.Add(networkChart);
        var scaleText=new TextBlock{Text="Auto",VerticalAlignment=VerticalAlignment.Center};
        var scaleContent=new StackPanel{Orientation=Orientation.Horizontal};scaleContent.Children.Add(scaleText);
        scaleContent.Children.Add(new TextBlock{Text="",FontFamily=new("Segoe Fluent Icons"),FontSize=9,Margin=new(5,1,0,0),VerticalAlignment=VerticalAlignment.Center});
        networkScale.Content=scaleContent;networkScale.SetResourceReference(StyleProperty,"AuxiliaryAction");networkScale.FontSize=11;networkScale.MinHeight=22;networkScale.Padding=new Thickness(6,1,6,1);
        networkScale.HorizontalAlignment=HorizontalAlignment.Left;networkScale.VerticalAlignment=VerticalAlignment.Top;networkScale.Margin=new Thickness(0,8,0,0);
        AutomationProperties.SetName(networkScale,"Graph scale");networkScale.ToolTip="Graph scale: the top of the graph per time bucket, Auto or a fixed ceiling";
        var scaleMenu=new ContextMenu();
        for(int i=0;i<NetworkScales.Length;i++)
        {
            int index=i;var item=new MenuItem{Header=NetworkScales[i].Label,IsCheckable=true,IsChecked=i==0};
            item.Click+=(_,_)=>{networkChart.Ceiling=NetworkScales[index].Bytes;foreach(MenuItem other in scaleMenu.Items)other.IsChecked=other==item;networkChart.InvalidateVisual();};
            scaleMenu.Items.Add(item);
        }
        networkScale.Click+=(_,_)=>{scaleMenu.PlacementTarget=networkScale;scaleMenu.Placement=PlacementMode.Bottom;scaleMenu.IsOpen=true;};
        networkChart.TopShown+=max=>scaleText.Text=MainWindow.Fmt((long)max);
        chartHost.Children.Add(networkScale);
        NetworkToggle(networkPause,"","Pause the graph");networkPause.FontFamily=new("Segoe Fluent Icons");networkPause.Width=networkPause.MinWidth=28;networkPause.MinHeight=24;networkPause.Padding=new Thickness(0);
        networkPause.HorizontalAlignment=HorizontalAlignment.Right;networkPause.VerticalAlignment=VerticalAlignment.Top;networkPause.Margin=new Thickness(0,8,0,0);
        networkPause.Click+=(_,_)=>PauseNetwork(!networkPaused);
        chartHost.Children.Add(networkPause);
        // NET-96: a graph's own command, so it is on the graph beside Pause, not in the title row every network page shares.
        NetworkToggle(networkMini,"\uEE49","Small graph window on top");networkMini.FontFamily=new("Segoe Fluent Icons");networkMini.Width=networkMini.MinWidth=28;networkMini.MinHeight=24;networkMini.Padding=new Thickness(0);
        networkMini.HorizontalAlignment=HorizontalAlignment.Right;networkMini.VerticalAlignment=VerticalAlignment.Top;networkMini.Margin=new Thickness(0,8,32,0);
        networkMini.Click+=(_,_)=>ToggleNetworkMini();chartHost.Children.Add(networkMini);
        // NET-39, NET-49: the map in the graph's place and under the toolbar, as GlassWire's: Filter, the switch and the range
        // float on it, Live Connections at its bottom-left, zoom at its bottom-right, no caption (its text is the map's name).
        Grid.SetRow(networkMapHost,0);Grid.SetRowSpan(networkMapHost,2);main.Children.Insert(0,networkMapHost);
        networkMapHost.Children.Add(networkMap);
        BuildCountryPopup();networkMap.CountryClicked+=ShowCountryHosts;BuildPinPopup();networkChart.PinsClicked+=ShowPins;BuildNetworkHover();BuildNetworkMoment();
        NetworkToggle(networkLiveButton,"Live Connections","Show only the connections of the last 2 minutes");ApplyNetworkMapLive();
        networkLiveButton.HorizontalAlignment=HorizontalAlignment.Left;networkLiveButton.VerticalAlignment=VerticalAlignment.Bottom;networkLiveButton.Margin=new Thickness(0,0,0,4);
        networkLiveButton.Click+=(_,_)=>SetNetworkMapLive(!networkMapLive);networkMapHost.Children.Add(networkLiveButton);
        // NET-49: zoom as GlassWire's + and - in one pill.
        var zoomIn=NetworkSegment(new Button(),"\uE710",null,"Zoom in");zoomIn.Click+=(_,_)=>networkMap.ZoomBy(1.25);
        var zoomOut=NetworkSegment(new Button(),"\uE738",null,"Zoom out");zoomOut.Click+=(_,_)=>networkMap.ZoomBy(0.8);
        var zoom=NetworkPill(zoomIn,zoomOut);zoom.HorizontalAlignment=HorizontalAlignment.Right;zoom.VerticalAlignment=VerticalAlignment.Bottom;zoom.Margin=new Thickness(0,0,0,10);
        networkMapHost.Children.Add(zoom);networkZoomPill=zoom;
        var columnsScroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=networkColumns,Visibility=Visibility.Collapsed};
        Grid.SetRow(columnsScroll,1);main.Children.Add(columnsScroll);
        networkColumns.Tag=columnsScroll;networkColumns.Visibility=Visibility.Visible;
        for(int i=0;i<3;i++)networkColumns.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        BuildNetworkLookups(main);
        // NET-35: the gauge and the WAN, LAN and Tailscale bars under the graph, then the navigator.
        BuildNetworkSummary();Grid.SetRow(networkSummary,2);main.Children.Add(networkSummary);
        Grid.SetRow(networkNavigator,3);main.Children.Add(networkNavigator);
        Grid.SetRow(networkLegend,4);main.Children.Add(networkLegend);
        networkChart.Linked=networkNavigator;networkNavigator.Linked=networkChart;
        foreach(var chart in new[]{networkChart,networkNavigator}){chart.RangeSelected+=(from,to)=>ZoomNetwork(from,to);chart.RangeCleared+=()=>ZoomNetwork(null,null);}
    }

    // NET-35: as in GlassWire, under the graph: the download figure and rate, the gauge with the
    // total inside, the upload figure and rate, a divider, then WAN, LAN and Tailscale.
    void BuildNetworkSummary()
    {
        FrameworkElement Side(TextBlock value,TextBlock rate,string arrow,string brush,bool before)
        {
            var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var line=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=before?HorizontalAlignment.Right:HorizontalAlignment.Left};
            var mark=new TextBlock{Text=arrow,FontSize=20,FontWeight=FontWeights.SemiBold,Margin=before?new Thickness(4,0,0,0):new Thickness(0,0,4,0),VerticalAlignment=VerticalAlignment.Center};mark.SetResourceReference(TextBlock.ForegroundProperty,brush);
            value.VerticalAlignment=VerticalAlignment.Center;
            if(before){line.Children.Add(value);line.Children.Add(mark);}else{line.Children.Add(mark);line.Children.Add(value);}
            rate.SetResourceReference(TextBlock.ForegroundProperty,"Muted");rate.HorizontalAlignment=line.HorizontalAlignment;
            stack.Children.Add(line);stack.Children.Add(rate);return stack;
        }
        var row=networkSummary;
        foreach(var width in new[]{GridLength.Auto,GridLength.Auto,GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star)})row.ColumnDefinitions.Add(new(){Width=width});
        gaugeDown.TextAlignment=TextAlignment.Right;gaugeUp.TextAlignment=TextAlignment.Left;gaugeDownRate.TextAlignment=TextAlignment.Right;gaugeUpRate.TextAlignment=TextAlignment.Left;
        row.Children.Add(Side(gaugeDown,gaugeDownRate,"↓","Accent",true));
        networkGauge.Width=116;networkGauge.Height=54;networkGauge.Margin=new Thickness(0);
        var arc=new Grid{Margin=new(14,0,14,0)};arc.Children.Add(networkGauge);arc.Children.Add(gaugeTotal);Grid.SetColumn(arc,1);row.Children.Add(arc);
        var up=Side(gaugeUp,gaugeUpRate,"↑","TransferWarn",false);Grid.SetColumn(up,2);row.Children.Add(up);
        var divider=new Border{Width=1,Margin=new(24,2,24,2)};divider.SetResourceReference(Border.BackgroundProperty,"CardBorder");Grid.SetColumn(divider,3);row.Children.Add(divider);
        // NET-31: the label and figure columns line up across the rows; each bar starts right of its figure.
        Grid.SetIsSharedSizeScope(networkScopeRows,true);networkScopeRows.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(networkScopeRows,4);row.Children.Add(networkScopeRows);
    }

    // NET-63 (owner on 1.1.165: "the filter should be disabled by default"): the apps panel starts closed in every
    // view, Columns included; Filter and its close button are remembered.
    void ShowAppsPanel(bool on,bool remember=false)
    {
        networkAppsPanel.Visibility=on?Visibility.Visible:Visibility.Collapsed;
        // NET-36: the Filter button shows only while the panel is closed.
        networkFilter.Visibility=on?Visibility.Collapsed:Visibility.Visible;
        if(remember&&Settings.NetworkAppsPanel!=on){Settings.NetworkAppsPanel=on;Settings.Save();}
    }

    // NET-34: Pause holds the graph on every range; Resume reloads it.
    void PauseNetwork(bool on)
    {
        networkPaused=on;networkPause.Tag=on?"on":null;networkPause.Content=on?"":"";
        string name=on?"Resume the graph":"Pause the graph";AutomationProperties.SetName(networkPause,name);networkPause.ToolTip=name;
        if(!on)LoadNetwork();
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

    void ShowNetworkColumns(bool on)=>ShowNetworkMode(on?1:0);
    // The pill: graph (0), columns (1), map (2) or lookups (3, NET-77).
    void ShowNetworkMode(int mode)
    {
        networkColumnsShown=mode==1;networkMapShown=mode==2;networkLookupsShown=mode==3;
        networkGraphMode.Tag=mode==0?"on":null;networkColumnsMode.Tag=mode==1?"on":null;networkMapMode.Tag=mode==2?"on":null;networkLookupsMode.Tag=mode==3?"on":null;
        // NET-36: Columns keeps the navigator; the graph with its scale and pause and the gauge row step aside.
        // NET-39: the gauge row and the navigator stay under the map.
        ((FrameworkElement)networkChart.Parent).Visibility=mode==0?Visibility.Visible:Visibility.Collapsed;
        networkSummary.Visibility=mode is 1 or 3?Visibility.Collapsed:Visibility.Visible;
        networkLookupsList.Visibility=mode==3?Visibility.Visible:Visibility.Collapsed;
        ((ScrollViewer)networkColumns.Tag).Visibility=mode==1?Visibility.Visible:Visibility.Collapsed;
        networkMapHost.Visibility=mode==2?Visibility.Visible:Visibility.Collapsed;
        networkExport.Visibility=mode==1?Visibility.Visible:Visibility.Collapsed;
        // NET-41, NET-45: in Columns the apps panel is the left column; its close button collapses it and the Filter
        // button opens it again, as on the graph and the map. NET-51, NET-63: it keeps the remembered state.
        ShowAppsPanel(Settings.NetworkAppsPanel);
        networkCountryPopup.IsOpen=false;networkPinPopup.IsOpen=false;networkMomentPopup.IsOpen=false;
        LoadNetwork();
    }

    // NET-49: Live Connections as GlassWire's: its name, then a small sliding switch (the Firewall switch's look).
    void ShowLiveSwitch()
    {
        bool on=networkMapLive;
        var track=new Border{Width=28,Height=14,CornerRadius=new CornerRadius(7),BorderThickness=new Thickness(1),Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        var knob=new System.Windows.Shapes.Ellipse{Width=8,Height=8,Margin=new Thickness(2,0,2,0),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=on?HorizontalAlignment.Right:HorizontalAlignment.Left};
        if(on){track.SetResourceReference(Border.BackgroundProperty,"Accent");track.SetResourceReference(Border.BorderBrushProperty,"Accent");knob.Fill=Brushes.White;}
        else{track.Background=Brushes.Transparent;track.SetResourceReference(Border.BorderBrushProperty,"Muted");knob.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Muted");}
        track.Child=knob;
        var row=new StackPanel{Orientation=Orientation.Horizontal};row.Children.Add(new TextBlock{Text="Live Connections",VerticalAlignment=VerticalAlignment.Center});row.Children.Add(track);
        networkLiveButton.Content=row;networkLiveButton.Padding=new Thickness(12,4,10,4);
    }

    // NET-64 (owner on 1.1.165: "It doesn't remember the Live Connections togle, by default it should be enabled"):
    // the switch starts on and is remembered.
    void SetNetworkMapLive(bool on)
    {
        networkMapLive=on;ApplyNetworkMapLive();
        if(Settings.NetworkMapLive!=on){Settings.NetworkMapLive=on;Settings.Save();}
        LoadNetwork(appsToo:false,series:false);
    }

    void ApplyNetworkMapLive()
    {
        bool on=networkMapLive;
        networkMap.Live=on;networkLiveButton.Tag=on?"on":null;AutomationProperties.SetItemStatus(networkLiveButton,on?"On":"Off");ShowLiveSwitch();
    }

    void SetNetworkWanLan(int index)
    {
        networkWanLan=index;networkWanLanText.Text=new[]{"WAN & LAN","WAN","LAN"}[index];
        for(int i=0;i<networkWanLanMenu.Items.Count;i++)((MenuItem)networkWanLanMenu.Items[i]).IsChecked=i==index;
        if(networkColumnsShown)ShowNetworkColumnsData();
        if(networkMapShown)ShowNetworkMap();
    }

    // NET-41: WAN is the internet; LAN is the local network, Tailscale and the rest.
    IEnumerable<NetworkHostRow> NetworkScoped(IEnumerable<NetworkHostRow> hosts)=>networkWanLan switch
    {
        1=>hosts.Where(h=>h.Scope=="internet"),
        2=>hosts.Where(h=>h.Scope!="internet"),
        _=>hosts
    };

    // NET-39, NET-41: hosts by country from the shipped table (NET-40); hosts without a country are left out.
    static NetworkMap.CountryTraffic[] NetworkCountries(IEnumerable<NetworkHostRow> hosts)=>hosts.Where(h=>h.Country!=null).GroupBy(h=>h.Country)
        .Select(g=>new NetworkMap.CountryTraffic(g.Key,g.Count(),g.Sum(h=>h.In),g.Sum(h=>h.Out),g.OrderByDescending(h=>h.In+h.Out).Take(5).Select(h=>$"{h.Host} · {MainWindow.Fmt(h.In+h.Out)}").ToArray()))
        .OrderByDescending(c=>c.In+c.Out).ToArray();

    // NET-48: GlassWire's country list: the flag and "Country (N hosts)", then Apps, download and upload
    // columns, an All row and each host with its flag, its first app's icon and "+N" for the others.
    void BuildCountryPopup()
    {
        var card=new Border{CornerRadius=new(8),BorderThickness=new(1),Padding=new(0,6,0,6),Width=460,Margin=new(0,0,8,8),Focusable=true};
        card.SetResourceReference(Border.BackgroundProperty,"Palette.1C2029");card.SetResourceReference(Border.BorderBrushProperty,"Palette.2EFFFFFF");
        card.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Palette.E8EEF6");
        card.Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=14,ShadowDepth=3,Opacity=0.45};
        var stack=new StackPanel();card.Child=stack;
        var head=CountryRow(networkCountryFlag,networkCountryTitle,Muted("Apps"),Muted("\u2193"),Muted("\u2191"));head.Margin=new(12,0,12,4);stack.Children.Add(head);
        stack.Children.Add(new ScrollViewer{Content=networkCountryRows,MaxHeight=260,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        card.KeyDown+=(_,e)=>{if(e.Key==Key.Escape){networkCountryPopup.IsOpen=false;e.Handled=true;}};
        networkCountryPopup.Child=card;networkCountryPopup.PlacementTarget=networkMap;
        static TextBlock Muted(string text){var t=new TextBlock{Text=text,FontSize=12,VerticalAlignment=VerticalAlignment.Center};t.SetResourceReference(TextBlock.ForegroundProperty,"Muted");return t;}
    }
    static Grid CountryRow(FrameworkElement icon,FrameworkElement name,FrameworkElement apps,FrameworkElement down,FrameworkElement up)
    {
        var row=new Grid{Margin=new(12,0,12,0),MinHeight=26};
        foreach(var w in new[]{new GridLength(24),new GridLength(1,GridUnitType.Star),new GridLength(64),new GridLength(76),new GridLength(76)})row.ColumnDefinitions.Add(new(){Width=w});
        int i=0;
        foreach(var cell in new[]{icon,name,apps,down,up})
        {
            if(cell!=null){Grid.SetColumn(cell,i);row.Children.Add(cell);if(i>=3)cell.HorizontalAlignment=HorizontalAlignment.Right;}
            i++;
        }
        return row;
    }
    void ShowCountryHosts(string code,Point at)
    {
        var hosts=NetworkScoped(networkMapHosts).Where(h=>string.Equals(h.Country,code,StringComparison.OrdinalIgnoreCase)).OrderByDescending(h=>h.In+h.Out).ToArray();
        if(hosts.Length==0)return;
        var apps=networkAppRows.GroupBy(a=>a.App).ToDictionary(g=>g.Key,g=>g.First());
        var flag=NetworkGeo.Flag(code);
        networkCountryFlag.Source=flag;
        networkCountryTitle.Text=$"{NetworkGeo.Name(code)} ({hosts.Length} host{(hosts.Length==1?"":"s")})";
        networkCountryRows.Children.Clear();
        static TextBlock Text(string t)=>new(){Text=t,FontSize=12,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
        long down=hosts.Sum(h=>h.In),up=hosts.Sum(h=>h.Out);
        var globe=new TextBlock{Text="\uE774",FontFamily=new("Segoe Fluent Icons"),FontSize=13,VerticalAlignment=VerticalAlignment.Center};
        var all=CountryRow(globe,Text("All"),null,Text(MainWindow.Fmt(down)),Text(MainWindow.Fmt(up)));
        AutomationProperties.SetName(all,$"All: download {MainWindow.Fmt(down)}, upload {MainWindow.Fmt(up)}");networkCountryRows.Children.Add(all);
        foreach(var h in hosts)
        {
            var known=h.Apps.Where(apps.ContainsKey).Select(a=>apps[a]).OrderByDescending(a=>a.In+a.Out).ToArray();
            FrameworkElement appCell=null;
            if(h.Apps.Length>0)
            {
                var cell=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
                if(known.Length>0&&known[0].Icon!=null)cell.Children.Add(new Image{Source=known[0].Icon,Width=16,Height=16,VerticalAlignment=VerticalAlignment.Center});
                else cell.Children.Add(new TextBlock{Text="\uE71D",FontFamily=new("Segoe Fluent Icons"),FontSize=13,VerticalAlignment=VerticalAlignment.Center});
                if(h.Apps.Length>1){var more=Text("+"+(h.Apps.Length-1).ToString(CultureInfo.CurrentCulture));more.Margin=new(6,0,0,0);cell.Children.Add(more);}
                int other=h.Apps.Length-known.Length;
                cell.ToolTip=string.Join("\n",known.Select(a=>a.Name))+(other>0?$"\n{other} other app{(other==1?"":"s")}":"");
                appCell=cell;
            }
            var name=Text(h.Host);name.ToolTip=(h.Host==h.Address?h.Address:$"{h.Host}\n{h.Address}")+(string.IsNullOrEmpty(h.Ports)?"":$"\nPorts {h.Ports}");
            var row=CountryRow(flag==null?null:new Image{Source=flag,Width=16,Height=11,VerticalAlignment=VerticalAlignment.Center},name,appCell,Text(MainWindow.Fmt(h.In)),Text(MainWindow.Fmt(h.Out)));
            AutomationProperties.SetName(row,$"{h.Host}: {h.Apps.Length} app{(h.Apps.Length==1?"":"s")}"+(h.Apps.Length>1?$" (+{h.Apps.Length-1})":"")+$", download {MainWindow.Fmt(h.In)}, upload {MainWindow.Fmt(h.Out)}");
            networkCountryRows.Children.Add(row);
        }
        networkCountryPopup.HorizontalOffset=Math.Max(0,Math.Min(at.X-40,networkMap.ActualWidth-470));networkCountryPopup.VerticalOffset=at.Y+14;
        networkCountryPopup.IsOpen=true;
        networkCountryPopup.Child?.Focus();
    }

    void BuildNetworkHover()
    {
        networkChart.BucketHovered+=(index,start,end)=>
        {
            networkHoverDelay.Stop();networkHoverCancel?.Cancel();networkHoverAt=(index,start,end);
            if(index<0)return;
            if(networkHoverCache.TryGetValue(NetworkHoverKey(start,end),out var known)){networkChart.SetHoverApps(index,known);return;}
            networkHoverDelay.Start();
        };
        networkHoverDelay.Tick+=(_,_)=>{networkHoverDelay.Stop();if(networkHoverAt.Index>=0)networkHoverLoad=LoadNetworkHover(networkHoverAt.Index,networkHoverAt.Start,networkHoverAt.End);};
    }
    // The service keeps whole minutes, so a finer live slice asks for its minute.
    static (long,long) NetworkHoverKey(DateTimeOffset start,DateTimeOffset end)
    {
        long f=start.ToUnixTimeSeconds(),t=end.ToUnixTimeSeconds();
        if(t-f<60){f-=f%60;t=f+60;}
        return(f,t);
    }
    async Task LoadNetworkHover(int index,DateTimeOffset start,DateTimeOffset end)
    {
        var cancel=networkHoverCancel=new CancellationTokenSource();var token=cancel.Token;var key=NetworkHoverKey(start,end);
        try
        {
            var identities=await NetworkIdentitiesAsync(token);
            var (from,to)=NetworkWindow();var filter=await NetworkFilterAsync(from,to,identities,token);
            var answer=await HoverReader.RequestAsync("usage",new{start=key.Item1,end=key.Item2,filter},token);
            if(token.IsCancellationRequested||disposed||answer==null)return;
            var rows=NetworkAppRow.ParseUsage(answer.Value).Select(r=>r.Only(networkFilters.Direction)).Where(r=>r.Kind!="tunnel"&&r.In+r.Out>0).OrderByDescending(r=>r.In+r.Out).Take(5).ToArray();
            var paths=identities.Where(i=>i.Path!=null).GroupBy(i=>i.Id).ToDictionary(g=>g.Key,g=>g.First().Path);
            System.Windows.Media.ImageSource[] icons=new System.Windows.Media.ImageSource[rows.Length];
            int Icons(){for(int n=0;n<rows.Length;n++)icons[n]=paths.TryGetValue(rows[n].App,out var p)?Thumbnails.AppIcon(p):null;return 0;}
            if(rows.All(r=>!paths.TryGetValue(r.App,out var p)||Thumbnails.AppIconRead(p)))Icons();else await PaneView.RunSta(Icons);
            if(token.IsCancellationRequested||disposed)return;
            var apps=rows.Select((r,n)=>new NetworkChart.HoverApp(r.Name,icons[n],r.In,r.Out)).ToArray();
            if(networkHoverCache.Count>=240)networkHoverCache.Clear();
            // A slice still filling (the last two minutes) is asked again next time.
            if(key.Item2<DateTimeOffset.UtcNow.ToUnixTimeSeconds()-120)networkHoverCache[key]=apps;
            networkChart.SetHoverApps(index,apps);
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception ex)when(ex is IOException or TimeoutException or System.Text.Json.JsonException or InvalidOperationException){}
    }
    void BuildPinPopup()
    {
        var card=new Border{CornerRadius=new(8),BorderThickness=new(1),Padding=new(14,8,8,12),Width=320,Margin=new(0,0,8,8),Focusable=true};
        card.SetResourceReference(Border.BackgroundProperty,"Palette.1C2029");card.SetResourceReference(Border.BorderBrushProperty,"Palette.2EFFFFFF");
        card.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Palette.E8EEF6");
        card.Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=14,ShadowDepth=3,Opacity=0.45};
        Button Small(string glyph,string name,Action click)
        {
            var button=Action(glyph,click);button.FontFamily=new("Segoe Fluent Icons");button.FontSize=11;button.Width=button.MinWidth=26;button.MinHeight=26;button.Padding=new Thickness(0);
            AutomationProperties.SetName(button,name);button.ToolTip=name;return button;
        }
        var top=new DockPanel();
        var close=Small("\uE711","Close",()=>networkPinPopup.IsOpen=false);close.VerticalAlignment=VerticalAlignment.Top;DockPanel.SetDock(close,Dock.Right);top.Children.Add(close);
        var head=new StackPanel{Margin=new(0,6,6,0)};top.Children.Add(head);
        foreach(var w in new[]{GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto})networkPinPager.ColumnDefinitions.Add(new(){Width=w});
        networkPinPrevious=Small("\uE76B","Previous event",()=>ShowPin(networkPinIndex-1));networkPinNext=Small("\uE76C","Next event",()=>ShowPin(networkPinIndex+1));
        Grid.SetColumn(networkPinStrip,1);Grid.SetColumn(networkPinNext,2);
        networkPinPager.Children.Add(networkPinPrevious);networkPinPager.Children.Add(networkPinStrip);networkPinPager.Children.Add(networkPinNext);
        head.Children.Add(networkPinPager);
        networkPinWhen.SetResourceReference(TextBlock.ForegroundProperty,"Muted");head.Children.Add(networkPinWhen);head.Children.Add(networkPinTitle);
        networkPinText.SetResourceReference(TextBlock.ForegroundProperty,"Muted");networkPinText.Margin=new(0,0,6,10);
        var app=new DockPanel();app.Children.Add(networkPinIcon);app.Children.Add(networkPinName);
        var stack=new StackPanel();stack.Children.Add(top);stack.Children.Add(networkPinText);stack.Children.Add(app);card.Child=stack;
        card.KeyDown+=(_,e)=>
        {
            if(e.Key==Key.Escape)networkPinPopup.IsOpen=false;
            else if(e.Key==Key.Left)ShowPin(networkPinIndex-1);
            else if(e.Key==Key.Right)ShowPin(networkPinIndex+1);
            else return;
            e.Handled=true;
        };
        networkPinPopup.Child=card;networkPinPopup.PlacementTarget=networkChart;
    }
    void ShowPins(NetworkChart.Pin[] items,Rect at)
    {
        if(items.Length==0)return;
        networkPinItems=items;ShowPin(0);
        var card=(FrameworkElement)networkPinPopup.Child;card.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        networkPinPopup.HorizontalOffset=Math.Max(0,Math.Min(at.X+at.Width/2-card.DesiredSize.Width/2,networkChart.ActualWidth-card.DesiredSize.Width));
        networkPinPopup.VerticalOffset=at.Top-card.DesiredSize.Height+6;
        networkPinPopup.IsOpen=true;card.Focus();
    }
    // One event of the open card: its time, what happened and the app; the strip shows up to 7 markers around it.
    void ShowPin(int index)
    {
        if(networkPinItems.Length==0)return;
        networkPinIndex=Math.Clamp(index,0,networkPinItems.Length-1);var pin=networkPinItems[networkPinIndex];int count=networkPinItems.Length;
        networkPinPager.Visibility=count>1?Visibility.Visible:Visibility.Collapsed;
        networkPinPrevious.IsEnabled=networkPinIndex>0;networkPinNext.IsEnabled=networkPinIndex<count-1;
        networkPinStrip.Children.Clear();
        int first=Math.Clamp(networkPinIndex-3,0,Math.Max(0,count-7));
        for(int k=first;k<Math.Min(count,first+7);k++)
        {
            int at=k;
            var dot=new Border{Width=24,Height=24,CornerRadius=new(12),Margin=new(2,0,2,0)};dot.SetResourceReference(Border.BackgroundProperty,networkPinItems[at].Download?"Accent":"RiskCaution");
            var glyph=new TextBlock{Text=networkPinItems[at].Download?"↓":"i",FontSize=13,FontWeight=FontWeights.Bold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            glyph.SetResourceReference(TextBlock.ForegroundProperty,"Palette.20242A");dot.Child=glyph;
            var line=new Border{Height=2,Margin=new(5,4,5,0),CornerRadius=new(1)};if(at==networkPinIndex)line.SetResourceReference(Border.BackgroundProperty,"Accent");
            var marker=new StackPanel{Cursor=Cursors.Hand,Background=Brushes.Transparent};marker.Children.Add(dot);marker.Children.Add(line);
            marker.MouseLeftButtonUp+=(_,e)=>{ShowPin(at);e.Handled=true;};
            AutomationProperties.SetName(marker,$"{networkPinItems[at].Name}, {networkPinItems[at].Time.ToLocalTime():g}");
            networkPinStrip.Children.Add(marker);
        }
        networkPinWhen.Text=pin.Time.ToLocalTime().ToString("g",CultureInfo.CurrentCulture)+(count>1?$" · {networkPinIndex+1} of {count}":"");
        networkPinTitle.Text=pin.Title??"New app on the network";
        networkPinText.Text=pin.Text??"First network activity of this app."+(!string.IsNullOrEmpty(pin.Publisher)?$" Publisher: {pin.Publisher}.":pin.Signed?"":" Unsigned.");
        var icon=Thumbnails.AppIcon(pin.Path);networkPinIcon.Source=icon;networkPinIcon.Visibility=icon==null?Visibility.Collapsed:Visibility.Visible;
        networkPinName.Text=pin.Name;networkPinName.ToolTip=pin.Path;
    }

    void ShowNetworkMap()
    {
        networkMap.Home??=NetworkGeo.Home();
        var countries=NetworkCountries(NetworkScoped(networkMapHosts));
        // NET-46: only a refresh of the same view pulses
        string view=$"{networkApp}|{networkWanLan}|{networkMapLive}|{networkFilters.Key}";if(view!=networkMapView){networkMapView=view;networkMap.Rebase();}
        networkMap.Set(countries);
        int hosts=countries.Sum(c=>c.Hosts);
        string caption=networkWanLan==2?"LAN and Tailscale hosts have no country":
            $"{countries.Length} countr{(countries.Length==1?"y":"ies")} · {hosts} host{(hosts==1?"":"s")}"+(networkMapLive?" · last 2 minutes":"");
        // The service gives up to 1000 hosts per load, the largest first.
        if(networkMapHosts.Length>=1000)caption+=" · the 1000 largest hosts";
        networkMapCaption.Text=caption;AutomationProperties.SetName(networkMap,"World map: "+caption);
    }

    // NET-41: the shown columns and the app totals, as a CSV file chosen by the owner.
    internal string NetworkCsv()
    {
        var csv=new StringBuilder();
        static string Cell(string v)=>v==null?"":v.IndexOfAny(new[]{',','"','\n','\r'})>=0?"\""+v.Replace("\"","\"\"")+"\"":v;
        void Line(params object[] cells)=>csv.Append(string.Join(",",cells.Select(c=>Cell(Convert.ToString(c,CultureInfo.InvariantCulture))))).Append("\r\n");
        Line("Section","Name","Country","Download bytes","Upload bytes");
        foreach(var a in networkAppRows.Where(r=>r.Kind!="tunnel"&&(networkApp==null||r.App==networkApp)).OrderByDescending(r=>r.In+r.Out))Line("App",a.Name,"",a.In,a.Out);
        var hosts=NetworkScoped(networkHostRows).ToArray();
        foreach(var h in hosts.OrderByDescending(h=>h.In+h.Out))Line("Host",h.Host,h.Country,h.In,h.Out);
        foreach(var port in networkPortRows)Line("Traffic type",port.Name,"",port.In,port.Out);
        foreach(var c in NetworkCountries(hosts))Line("Country",NetworkGeo.Name(c.Code),c.Code,c.In,c.Out);
        return csv.ToString();
    }
    void ExportNetwork()
    {
        var dialog=new Microsoft.Win32.SaveFileDialog{Title="Export the network columns",Filter="CSV file (*.csv)|*.csv",DefaultExt=".csv",
            FileName=$"Pathweft network {(networkAppName??"all apps")} {DateTime.Now:yyyy-MM-dd HHmm}.csv"};
        foreach(char c in Path.GetInvalidFileNameChars())dialog.FileName=dialog.FileName.Replace(c,'_');
        if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
        try{File.WriteAllText(dialog.FileName,NetworkCsv(),new UTF8Encoding(true));}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){networkStatus.Text="The export was not saved: "+error.Message;networkStatusError=true;ShowNetworkStatus();}
    }

    static string GapLine(NetworkGap gap)=>$"{NetworkGap.Describe(gap.Reason)} · {gap.Start.ToLocalTime():g}–{(gap.End.ToLocalTime().Date==gap.Start.ToLocalTime().Date?gap.End.ToLocalTime().ToString("t"):gap.End.ToLocalTime().ToString("g"))}";
    static Border LegendChip(string text,string tone,string tip){var chip=PerformanceDetailBar.Chip(text,tone);chip.ToolTip=tip;return chip;}
    void ShowNetworkLegend(string unit,NetworkGap[] gaps,string since)
    {
        networkLegend.Children.Clear();networkLegendGaps=gaps;
        networkLegend.Children.Add(LegendChip("Per "+unit,"Muted",$"Each point of the graph is the traffic of {unit}"));
        if(gaps.Length==0)networkLegend.Children.Add(LegendChip("No gaps","NetworkAllowed","The service recorded the whole range"));
        else
        {
            var gapChip=LegendChip($"{gaps.Length:N0} gap{(gaps.Length==1?"":"s")}","TransferWarn","Show when the service did not record");gapChip.Cursor=System.Windows.Input.Cursors.Hand;
            AutomationProperties.SetName(gapChip,"Recording gaps");
            gapChip.MouseLeftButtonUp+=(_,_)=>
            {
                var menu=new ContextMenu{PlacementTarget=gapChip,Placement=PlacementMode.Bottom};
                foreach(var gap in networkLegendGaps)menu.Items.Add(new MenuItem{Header=GapLine(gap),StaysOpenOnClick=true});
                menu.IsOpen=true;
            };
            networkLegend.Children.Add(gapChip);
        }
        if(since!=null)
        {
            var field=new TextBlock{Text="Recorded since "+since,FontSize=11,Margin=new(2,0,10,4),VerticalAlignment=VerticalAlignment.Center};field.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            networkLegend.Children.Add(field);
        }
        var note=new TextBlock{Text="\uE946",FontFamily=new("Segoe Fluent Icons"),FontSize=12,Margin=new(0,0,10,4),VerticalAlignment=VerticalAlignment.Center,ToolTip="Loopback and Tailscale tunnel overhead are not in the graph"};
        note.SetResourceReference(TextBlock.ForegroundProperty,"Muted");AutomationProperties.SetName(note,"Not in the graph");networkLegend.Children.Add(note);AddLeftOutChip();
        UpdateNetworkLegendZoom();
    }
    void UpdateNetworkLegendZoom()
    {
        foreach(var old in networkLegend.Children.OfType<Border>().Where(b=>b.Tag as string=="zoom").ToArray())networkLegend.Children.Remove(old);
        if(networkZoom is not {} z)return;
        var chip=PerformanceDetailBar.Chip($"Zoomed {z.From.ToLocalTime():g}–{z.To.ToLocalTime():t}  \u2715","Accent");chip.Tag="zoom";chip.Cursor=System.Windows.Input.Cursors.Hand;
        chip.ToolTip="Totals, apps and columns are for this period. Click, or double-click the graph, for the whole range.";AutomationProperties.SetName(chip,"Clear zoom");
        chip.MouseLeftButtonUp+=(_,_)=>{networkChart.Reset();if(networkZoom!=null)ZoomNetwork(null,null);};
        networkLegend.Children.Add(chip);
    }

    void ZoomNetwork(DateTimeOffset? from,DateTimeOffset? to)
    {
        networkZoom=from is {} f&&to is {} t&&t>f?(f,t):null;
        LoadNetwork(series:false);
    }

    // The card polls live(10) every 2 s while the panel shows (NET-15, NET-33).
    void PollNetwork()
    {
        if(disposed||networkPolling||!Showing||!networkOnly)return;
        networkPolling=true;networkPoll=PollNetworkAsync();
    }
    async Task PollNetworkAsync()
    {
        try
        {
            // NET-33: the card is continuous like the CPU card. The service records all the time, so on
            // entering Network mode, and after the panel was hidden or minimized, the last hour is seeded
            // from its 5-second fine tier; the live polls continue it every 2 s.
            // NET-57: the live rate first, so the Traffic Monitor widget shows a value before the hour is seeded.
            bool seed=networkHistory.Count==0||DateTimeOffset.UtcNow-networkHistory.Last().Time>TimeSpan.FromSeconds(10);
            JsonElement? live=null;string issue=null;
            try{live=await networkClient.RequestAsync("live",new{seconds=10},CancellationToken.None);}
            catch(InvalidOperationException error){issue=error.Message;}
            if(seed&&!disposed){ShowLiveRate(live,issue);RefreshNetworkCard();await SeedNetworkHistoryAsync();}
            if(disposed)return;
            var now=DateTimeOffset.UtcNow;
            ShowLiveRate(live,issue);
            while(networkHistory.Count>0&&(networkHistory.Count>=4000||now-networkHistory.Peek().Time>=TimeSpan.FromHours(1)))networkHistory.Dequeue();
            networkHistory.Enqueue((now,networkRate is {} rate?rate.In+rate.Out:null));
            if(networkOnly)RefreshNetworkCard();else Refresh();
            // NET-34: the graph follows the clock, every 5 seconds on the 5-minute range and every minute on
            // the others, unless it is paused or narrowed.
            if(!networkPaused&&networkZoom==null&&!NetworkFixed&&now-networkLoadedAt>=TimeSpan.FromSeconds(NetworkFine||networkMapShown&&networkMapLive?5:60)&&networkLoad.IsCompleted)LoadNetwork();
            ShowNetworkSummary();LookAtNetwork();
        }
        finally{networkPolling=false;}
    }

    void ShowLiveRate(JsonElement? live,string issue)
    {
        if(live is {} answer)
        {
            var rows=networkLive=NetworkAppRow.ParseLive(answer);
            double rx=rows.Where(r=>r.Kind!="tunnel").Sum(r=>r.InRate),tx=rows.Where(r=>r.Kind!="tunnel").Sum(r=>r.OutRate);
            networkRate=(rx,tx);
            long lag=answer.TryGetProperty("lag_s",out var l)&&l.ValueKind==JsonValueKind.Number?l.GetInt64():0;
            networkIssue=answer.TryGetProperty("latest",out var latest)&&latest.ValueKind==JsonValueKind.Null?"No traffic recorded yet":lag>30?$"Last record {lag:N0} s ago":null;
        }
        else{networkRate=null;networkLive=[];networkIssue=issue??networkClient.LastError??"The network monitor service is not running.";}
    }

    // NET-33: the last hour of the fine tier as rates (bucket bytes / 5 s); a recorded gap stays a gap.
    // The current, incomplete bucket is left to the live polls.
    async Task SeedNetworkHistoryAsync()
    {
        var end=DateTimeOffset.UtcNow;var start=end.AddHours(-1);
        JsonElement? answer;
        try{answer=await networkClient.RequestAsync("series",new{start=start.ToUnixTimeSeconds(),end=end.ToUnixTimeSeconds(),step=5},CancellationToken.None);}
        catch(InvalidOperationException){return;}
        if(disposed||answer is not {} series||!series.TryGetProperty("tier",out var tier)||tier.GetString()!="fine")return;
        var buckets=NetworkChart.Buckets(series,"fine",start,end,NetworkGap.Parse(series),5);
        var keep=networkHistory.Where(x=>buckets.Length==0||x.Time>buckets[^1].Start).ToArray();
        networkHistory.Clear();
        foreach(var bucket in buckets.Take(Math.Max(0,buckets.Length-1)))
            networkHistory.Enqueue((bucket.Start.AddSeconds(5),bucket.In is {} i&&bucket.Out is {} o?(i+o)/5d:null));
        foreach(var x in keep)networkHistory.Enqueue(x);
    }

    void RefreshNetworkCard()
    {
        values[Network].Text=networkRate is {} rate?CardRate(rate.In+rate.Out):"—";
        subtitles[Network].Text=networkRate is {} r?$"↓ {CardRate(r.In)} · ↑ {CardRate(r.Out)}":networkIssue??"";
        if(networkRate!=null&&networkIssue!=null)subtitles[Network].Text+=" · "+networkIssue;
        buttons[Network].ToolTip="Traffic Monitor · "+values[Network].Text+" · "+subtitles[Network].Text+" · Internet, LAN and Tailscale traffic of all apps; loopback and Tailscale tunnel overhead excluded";
        // NET-33: 5-second buckets and 2-second polls join into one line; only a recorded gap breaks it.
        graphs[Network].SetHistory(networkHistory.ToArray(),0,12);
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

    async Task<NetworkIdentity[]> NetworkIdentitiesAsync(CancellationToken token)
    {
        if(DateTimeOffset.UtcNow-networkIdentitiesAt<TimeSpan.FromMinutes(1)&&networkIdentities.Length>0)return networkIdentities;
        var answer=await networkClient.RequestAsync("apps",null,token);
        if(answer is {} a){networkIdentities=NetworkIdentity.Parse(a).Apps;networkIdentitiesAt=DateTimeOffset.UtcNow;}
        return networkIdentities;
    }

    async Task LoadNetworkAsync(bool appsToo,bool withSeries,CancellationToken token)
    {
        ShowNetworkTitle();
        try
        {
            await ReadNetworkEarliestAsync(token);if(token.IsCancellationRequested)return;
            var (start,end)=NetworkWindow();
            var (from,to)=networkZoom??(start,end);
            long f=from.ToUnixTimeSeconds(),t=to.ToUnixTimeSeconds();
            var identities=await NetworkIdentitiesAsync(token);
            var filter=await NetworkFilterAsync(start,end,identities,token);
            if(token.IsCancellationRequested)return;
            var paths=identities.Where(i=>i.Path!=null).GroupBy(i=>i.Id).ToDictionary(g=>g.Key,g=>g.First().Path);
            // NET-65: Columns' traffic types are asked for at once on their own connection; the service answers them
            // while it reads the hosts, and the column shows as soon as they are in.
            var portsLoad=networkColumnsShown?LoadNetworkPortsAsync(f,t,networkApp,filter,token):null;
            // NET-77: the lookups, on the same second connection.
            var lookupsLoad=networkLookupsShown&&portsLoad==null?LoadNetworkLookupsAsync(f,t,identities,token):null;
            if(appsToo||networkZoom!=null)
            {
                bool live=NetworkLive&&networkZoom==null&&filter==null;
                var usage=live?await networkClient.RequestAsync("live",new{seconds=300},token):await networkClient.RequestAsync("usage",new{start=f,end=t,filter},token);
                if(token.IsCancellationRequested)return;
                if(usage==null){ShowNetworkAbsent();return;}
                NeedsNetworkFilters(filter,usage.Value);ReadLeftOut(usage.Value);
                var rows=(live?NetworkAppRow.ParseLive(usage.Value):NetworkAppRow.ParseUsage(usage.Value)).Select(r=>r.Only(networkFilters.Direction)).ToArray();
                // NET-57: the shell icons are read off the UI thread (the first load reads one per app).
                int SetIcons(){foreach(var row in rows)row.Icon=paths.TryGetValue(row.App,out var p)?Thumbnails.AppIcon(p):null;return 0;}
                if(rows.All(r=>!paths.TryGetValue(r.App,out var p)||Thumbnails.AppIconRead(p)))SetIcons();else await PaneView.RunSta(SetIcons);
                if(token.IsCancellationRequested)return;
                networkAppRows=rows;ShowNetworkApps(rows);
                var loop=!live&&usage.Value.TryGetProperty("totals",out var totals)&&totals.TryGetProperty("loopback",out var l)?NetworkTraffic.Of(l):new(0,0);
                networkScopes["local"]=loop;
            }
            var counted=networkAppRows.Where(r=>r.Kind!="tunnel"&&(networkApp==null||r.App==networkApp)).ToArray();
            networkTotals=new(counted.Sum(r=>r.In),counted.Sum(r=>r.Out));
            JsonElement? seriesAnswer=null;NetworkGap[] gaps=[];string tier="minute";
            if(withSeries)
            {
                (seriesAnswer,tier)=await NetworkSeriesAsync(start,end,filter,token);
                if(token.IsCancellationRequested)return;
                if(seriesAnswer==null){ShowNetworkAbsent();return;}
                gaps=NetworkGap.Parse(seriesAnswer.Value);networkTier=tier;
                // NET-36: the graph and the navigator under it show the same buckets.
                var buckets=Directed(NetworkChart.Buckets(seriesAnswer.Value,tier,start,end,gaps,5));
                var pins=identities.Where(i=>i.FirstSeen>=start&&i.FirstSeen<=end&&(networkApp==null||i.Id==networkApp)).Select(i=>new NetworkChart.Pin(i.FirstSeen,i.Name,i.Path,i.Publisher,i.Signed))
                    .Concat(await ChangedPinsAsync(start,end,token)).Concat(await FinishedPinsAsync(start,end,token)).OrderBy(p=>p.Time).ToArray();
                if(token.IsCancellationRequested)return;
                foreach(var chart in new[]{networkChart,networkNavigator}){chart.Set(buckets,tier,keepView:networkZoom!=null);chart.SetPins(pins);}
            }
            // NET-34: the hosts, scopes and columns cover the shown range on every range, the 5-minute one included.
            var hosts=await networkClient.RequestAsync("hosts",new{start=f,end=t,app=networkApp,limit=networkColumnsShown||networkMapShown?1000:200,filter},token);
            if(token.IsCancellationRequested)return;
            if(hosts==null){ShowNetworkAbsent();return;}
            // NET-57: the country lookups wait for the country table, so the hosts are parsed off the UI thread.
            networkHostRows=OnlyHosts(await Task.Run(()=>NetworkHostRow.Parse(hosts.Value)));
            if(token.IsCancellationRequested)return;
            var scopes=hosts.Value.TryGetProperty("scopes",out var sc)?sc:default;
            NetworkTraffic Scope(string name)=>scopes.ValueKind==JsonValueKind.Object&&scopes.TryGetProperty(name,out var v)?Directed(NetworkTraffic.Of(v)):new(0,0);
            foreach(var name in new[]{"internet","lan","tailscale","shared"})networkScopes[name]=Scope(name);
            string Pair(NetworkTraffic x)=>$"↓ {MainWindow.Fmt(x.In)} ↑ {MainWindow.Fmt(x.Out)}";
            var split=$"Internet {Pair(Scope("internet"))} · LAN {Pair(Scope("lan"))} · Tailscale {Pair(Scope("tailscale"))}";
            if(networkScopes.TryGetValue("shared",out var shared)&&shared.Total>0)split+=$" · Shared or VPN address {Pair(shared)}";
            if(networkScopes.TryGetValue("local",out var local)&&local.Total>0&&!NetworkLive)split+=$" · Local {Pair(local)}";
            networkSplit=split;
            if(networkMapShown)
            {
                var shown=networkHostRows;
                // NET-39: Live Connections: the hosts of the last 2 minutes.
                if(networkMapLive)
                {
                    long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    var recent=await networkClient.RequestAsync("hosts",new{start=now-120,end=now,app=networkApp,limit=1000,filter},token);
                    if(token.IsCancellationRequested)return;
                    if(recent==null){ShowNetworkAbsent();return;}
                    shown=OnlyHosts(await Task.Run(()=>NetworkHostRow.Parse(recent.Value)));
                    if(token.IsCancellationRequested)return;
                }
                networkMapHosts=shown;ShowNetworkMap();
            }
            if(networkColumnsShown)
            {
                // A pending ports load draws the columns when it completes, so they are built once per load.
                if(portsLoad==null||portsLoad.IsCompleted)ShowNetworkColumnsData();
                if(portsLoad!=null)await portsLoad;
                if(token.IsCancellationRequested)return;
            }
            if(lookupsLoad!=null){await lookupsLoad;if(token.IsCancellationRequested)return;}
            ShowNetworkSummary();
            if(seriesAnswer is {} sa)
            {
                string since=sa.TryGetProperty("coverage_from",out var c)&&c.ValueKind==JsonValueKind.String?Label(c.GetString(),tier):null;
                string coverage=since!=null?$" · recorded since {since}":"";
                string gapText=gaps.Length==0?"no gaps":$"{gaps.Length} gap{(gaps.Length==1?"":"s")}: "+string.Join(", ",gaps.Take(4).Select(g=>$"{NetworkGap.Describe(g.Reason)} {g.Start.ToLocalTime():g}–{g.End.ToLocalTime():t}"))+(gaps.Length>4?", …":"");
                string unit=tier=="fine"?"5 seconds":tier;
                networkStatus.Text=$"Graph: bytes per {unit} · {gapText}{coverage} · loopback and Tailscale tunnel overhead are not in the graph"+(networkZoom is {} z?$" · totals for {z.From.ToLocalTime():g}–{z.To.ToLocalTime():t}":"");
            }
            else if(networkZoom is {} z)networkStatus.Text=$"Totals, apps and columns for {z.From.ToLocalTime():g}–{z.To.ToLocalTime():t} · double-click the graph for the whole range";
            // NET-71: the coverage is the legend row under the graph; the status line is kept for errors.
            networkChart.CoverageText=null;
            if(seriesAnswer is {} legendAnswer)ShowNetworkLegend(tier=="fine"?"5 seconds":tier,gaps,legendAnswer.TryGetProperty("coverage_from",out var lc)&&lc.ValueKind==JsonValueKind.String?Label(lc.GetString(),tier):null);
            else UpdateNetworkLegendZoom();
            networkStatusError=false;ShowNetworkStatus();
        }
        catch(InvalidOperationException error)when(!token.IsCancellationRequested){ClearRefusedFilter();networkStatus.Text=error.Message;networkStatusError=true;ShowNetworkStatus();}
        catch(OperationCanceledException){}
    }

    async Task LoadNetworkPortsAsync(long f,long t,long? app,object filter,CancellationToken token)
    {
        try
        {
            var ports=await ColumnsReader.RequestAsync("ports",new{start=f,end=t,app,limit=500,filter},token);
            if(token.IsCancellationRequested)return;
            if(ports is {} p){(networkPortRows,networkPortsCovered)=NetworkTrafficTypes.Parse(p);networkPortRows=networkPortRows.Select(r=>(r.Name,Sum:Directed(new NetworkTraffic(r.In,r.Out)))).Where(r=>r.Sum.Total>0).Select(r=>(r.Name,r.Sum.In,r.Sum.Out)).ToArray();}
        }
        catch(InvalidOperationException){networkPortRows=[];networkPortsCovered=false;}
        catch(OperationCanceledException){return;}
        if(!token.IsCancellationRequested&&networkColumnsShown)ShowNetworkColumnsData();
    }

    static string Label(string key,string tier)=>tier is "minute" or "hour" or "fine"&&DateTimeOffset.TryParse(key,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var time)?time.ToLocalTime().ToString("g"):key;

    void ShowNetworkAbsent()
    {
        networkApps.ItemsSource=null;networkAppRows=[];networkHostRows=[];networkPortRows=[];networkSplit="";networkTotals=new(0,0);networkScopes.Clear();
        foreach(var chart in new[]{networkChart,networkNavigator})chart.Set([],"minute");
        networkMapHosts=[];ShowNetworkSummary();if(networkColumnsShown)ShowNetworkColumnsData();if(networkMapShown)ShowNetworkMap();
        networkLookupRows=[];ShowNetworkLookups();
        networkStatus.Text=(networkClient.LastError??"The network monitor service is not running.")+" The Network view reads the Pathweft network monitor service installed with Pathweft.";
        networkChart.CoverageText=networkStatus.Text;networkStatusError=true;ShowNetworkStatus();
    }

    // NET-16, NET-36: "All apps" first, then the apps in the chosen order.
    void ShowNetworkApps(NetworkAppRow[] rows)
    {
        networkChoosing=true;
        try
        {
            string search=networkAppSearch.Text.Trim();
            IEnumerable<NetworkAppRow> shown=search.Length==0?rows:rows.Where(r=>r.Name?.Contains(search,StringComparison.CurrentCultureIgnoreCase)==true);
            shown=networkAppSort switch
            {
                1=>shown.OrderByDescending(r=>r.In),
                2=>shown.OrderByDescending(r=>r.Out),
                3=>shown.OrderBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase),
                _=>shown.OrderByDescending(r=>r.In+r.Out+r.Local)
            };
            var counted=rows.Where(r=>r.Kind!="tunnel").ToArray();
            var all=new NetworkAppRow{All=true,App=long.MinValue,Name="All apps",In=counted.Sum(r=>r.In),Out=counted.Sum(r=>r.Out)};
            var list=shown.Prepend(all).ToArray();
            networkApps.ItemsSource=list;
            networkApps.SelectedItem=networkApp is {} app?list.FirstOrDefault(r=>!r.All&&r.App==app):all;
        }
        finally{networkChoosing=false;}
    }

    // NET-17, NET-28, NET-29, NET-35: the gauge (download and upload totals of the range with current
    // rates, the total in the arc) and the WAN, LAN and Tailscale bars, of the selected app if there is one.
    void ShowNetworkSummary()
    {
        double inRate,outRate;
        if(networkApp is {} app){var live=networkLive.FirstOrDefault(r=>r.App==app);inRate=live?.InRate??0;outRate=live?.OutRate??0;}
        else{inRate=networkRate?.In??0;outRate=networkRate?.Out??0;}
        string range=networkZoom is {} z?$"{z.From.ToLocalTime():g}–{z.To.ToLocalTime():t}":networkRange.SelectedItem as string??"";
        gaugeCaption.Text=(networkApp==null?"All apps":networkAppName)+" · "+range;
        gaugeDown.Text=MainWindow.Fmt(networkTotals.In);gaugeUp.Text=MainWindow.Fmt(networkTotals.Out);
        gaugeDownRate.Text=NetworkRateText(inRate,true);gaugeUpRate.Text=NetworkRateText(outRate,false);
        gaugeTotal.Text=MainWindow.Fmt(networkTotals.Total);networkGauge.Set(networkTotals.In,networkTotals.Out);
        string gauge=$"{gaugeCaption.Text}: download {gaugeDown.Text}, {gaugeDownRate.Text} now; upload {gaugeUp.Text}, {gaugeUpRate.Text} now; total {gaugeTotal.Text}";
        AutomationProperties.SetName(networkSummary,gauge);networkSummary.ToolTip=gauge+"\n"+networkSplit+"\nLoopback and Tailscale tunnel overhead are not counted.";
        // The scope rows change only with a load or the range, not with the 2-second polls.
        // PC-27: show "Shared or VPN address" for 100.64.0.0/10 when not on a Tailscale adapter.
        bool hasShared=networkScopes.TryGetValue("shared",out var sharedScope)&&sharedScope.Total>0;
        bool hasTailscale=networkScopes.TryGetValue("tailscale",out var tailscaleScope)&&tailscaleScope.Total>0;
        var scopeDefs=new List<(string Key,string Label)>{("internet","WAN"),("lan","LAN")};
        if(hasTailscale||!hasShared)scopeDefs.Add(("tailscale","Tailscale"));
        if(hasShared)scopeDefs.Add(("shared","Shared or VPN address"));
        string scopes=range+"|"+string.Join("|",scopeDefs.Select(d=>networkScopes.TryGetValue(d.Key,out var s)?$"{d.Key}:{s.In},{s.Out}":$"{d.Key}:-"));
        if(scopes==shownScopes&&networkScopeRows.Children.Count>0)return;
        shownScopes=scopes;networkScopeRows.Children.Clear();
        long largest=Math.Max(1,scopeDefs.Select(d=>networkScopes.TryGetValue(d.Key,out var s)?s.Total:0).Max());
        foreach(var (key,label) in scopeDefs)
        {
            var s=networkScopes.TryGetValue(key,out var x)?x:new(0,0);
            // NET-31: one line per scope, as in the reference: label, figure, then the bar to their right.
            var row=new Grid{Margin=new(0,2,0,2)};
            row.ColumnDefinitions.Add(new(){Width=GridLength.Auto,SharedSizeGroup="ScopeLabel"});
            row.ColumnDefinitions.Add(new(){Width=GridLength.Auto,SharedSizeGroup="ScopeValue"});
            row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            var name=new TextBlock{Text=label,FontSize=12,VerticalAlignment=VerticalAlignment.Center};name.SetResourceReference(TextBlock.ForegroundProperty,"Muted");row.Children.Add(name);
            var value=new TextBlock{Text=MainWindow.Fmt(s.Total),FontSize=12,FontWeight=FontWeights.SemiBold,Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(value,1);row.Children.Add(value);
            var bar=NetworkBar(s.In,s.Out,(double)s.Total/largest,4,track:false);bar.Margin=new Thickness(12,0,0,0);bar.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(bar,2);row.Children.Add(bar);
            AutomationProperties.SetName(row,$"{label} {MainWindow.Fmt(s.Total)}: download {MainWindow.Fmt(s.In)}, upload {MainWindow.Fmt(s.Out)}");
            row.ToolTip=$"{(key=="internet"?"Internet (WAN)":label)} · {range}\n↓ {MainWindow.Fmt(s.In)} ↑ {MainWindow.Fmt(s.Out)}";
            networkScopeRows.Children.Add(row);
        }
    }

    // A down/up proportion bar: download in the accent colour, upload in the second transfer colour.
    internal static FrameworkElement NetworkBar(long down,long up,double fraction,double height=5,bool track=true)
    {
        var grid=new Grid{Height=height,MinWidth=20};
        fraction=Math.Clamp(double.IsFinite(fraction)?fraction:0,0,1);double total=Math.Max(1,down+up);
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(fraction*down/total,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(fraction*up/total,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(Math.Max(0.0001,1-fraction*(down+up)/total),GridUnitType.Star)});
        if(track){var back=new Border{CornerRadius=new(height/2)};back.SetResourceReference(Border.BackgroundProperty,"Palette.12FFFFFF");Grid.SetColumnSpan(back,3);grid.Children.Add(back);}
        var d=new Border{CornerRadius=new(height/2,0,0,height/2)};d.SetResourceReference(Border.BackgroundProperty,"Accent");grid.Children.Add(d);
        var u=new Border{CornerRadius=new(0,height/2,height/2,0)};u.SetResourceReference(Border.BackgroundProperty,"TransferWarn");Grid.SetColumn(u,1);grid.Children.Add(u);
        return grid;
    }

    // NET-18, NET-36, NET-41: GlassWire's columns, flat and separated by thin lines, beside the apps panel:
    // Hosts (with their country's flag), Traffic Type and Countries, each item on one line with its size and a thin download/upload bar under it; the first 34,
    // then "+N more" with the rest's total, which opens the whole list.
    void ShowNetworkColumnsData()
    {
        networkColumns.Children.Clear();
        var hosts=NetworkScoped(networkHostRows).ToArray();
        Column(0,"Hosts",hosts.Select(h=>(h.Host,h.In,h.Out,NetworkGeo.Flag(h.Country))),null);
        Column(1,"Traffic Type",networkPortRows.Select(p=>(p.Name,p.In,p.Out,(ImageSource)null)),networkPortsCovered?null:"Ports are kept with the connection rows (14 days); this range is older.");
        Column(2,"Countries",NetworkCountries(hosts).Select(c=>(NetworkGeo.Name(c.Code),c.In,c.Out,NetworkGeo.Flag(c.Code))),networkHostRows.Length>=1000?"From the 1000 largest hosts of the range.":null);
        FrameworkElement Row(string name,long down,long up,ImageSource icon,string glyph,long top)
        {
            var row=new StackPanel{Margin=new(0,0,0,7)};
            var line=new DockPanel();
            if(icon!=null){var image=new Image{Source=icon,Width=16,Height=16,Margin=new(0,0,6,0)};DockPanel.SetDock(image,Dock.Left);line.Children.Add(image);}
            else if(glyph!=null){var mark=new TextBlock{Text=glyph,FontFamily=new("Segoe Fluent Icons"),FontSize=12,Margin=new(0,0,6,0),VerticalAlignment=VerticalAlignment.Center};DockPanel.SetDock(mark,Dock.Left);line.Children.Add(mark);}
            if(down+up>0){var size=new TextBlock{Text=MainWindow.Fmt(down+up),FontSize=12,Margin=new(8,0,0,0)};size.SetResourceReference(TextBlock.ForegroundProperty,"Muted");DockPanel.SetDock(size,Dock.Right);line.Children.Add(size);}
            line.Children.Add(new TextBlock{Text=name,FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,ToolTip=$"{name}\n↓ {MainWindow.Fmt(down)} ↑ {MainWindow.Fmt(up)}"});
            row.Children.Add(line);
            if(down+up>0){var bar=NetworkBar(down,up,(double)(down+up)/top,2,track:false);bar.Margin=new Thickness(0,3,0,0);row.Children.Add(bar);}
            AutomationProperties.SetName(row,$"{name}: download {MainWindow.Fmt(down)}, upload {MainWindow.Fmt(up)}");
            return row;
        }
        void Column(int index,string title,IEnumerable<(string Name,long In,long Out,ImageSource Icon)> items,string note)
        {
            const int Shown=34;
            var all=items.OrderByDescending(i=>i.In+i.Out).ToArray();
            var column=new Border{Padding=new(index==0?0:12,0,10,0),BorderThickness=new(index==0?0:1,0,0,0)};column.SetResourceReference(Border.BorderBrushProperty,"CardBorder");
            var stack=new StackPanel();column.Child=stack;
            var head=new TextBlock{Text=title,FontSize=12,Margin=new(0,0,0,8)};head.SetResourceReference(TextBlock.ForegroundProperty,"Muted");stack.Children.Add(head);
            if(note!=null){var n=new TextBlock{Text=note,FontSize=11,TextWrapping=TextWrapping.Wrap};n.SetResourceReference(TextBlock.ForegroundProperty,"Muted");stack.Children.Add(n);}
            if(all.Length==0&&note==null){var n=new TextBlock{Text="Nothing recorded",FontSize=11};n.SetResourceReference(TextBlock.ForegroundProperty,"Muted");stack.Children.Add(n);}
            long top=all.Length==0?1:Math.Max(1,all[0].In+all[0].Out);
            bool open=networkExpanded.Contains(title);
            foreach(var item in open?all.Take(500):all.Take(Shown))stack.Children.Add(Row(item.Name,item.In,item.Out,item.Icon,null,top));
            if(all.Length>Shown)
            {
                var rest=all.Skip(Shown).ToArray();
                var more=new Button{Content=Row(open?"Show fewer":$"+{rest.Length} more",open?0:rest.Sum(x=>x.In),open?0:rest.Sum(x=>x.Out),null,"",top),HorizontalContentAlignment=HorizontalAlignment.Stretch};
                more.SetResourceReference(StyleProperty,"Ghost");more.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");
                more.Click+=(_,_)=>{if(!networkExpanded.Remove(title))networkExpanded.Add(title);ShowNetworkColumnsData();};
                AutomationProperties.SetName(more,(open?"Show fewer ":"Show all ")+title);stack.Children.Add(more);
            }
            Grid.SetColumn(column,index);networkColumns.Children.Add(column);
        }
    }
}
