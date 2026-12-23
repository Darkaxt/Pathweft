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
    readonly Button networkScale=new(),networkGraphMode=new(),networkColumnsMode=new(),networkMapMode=new(),networkPause=new(),networkFilter=new(),networkExport=new(),networkLiveButton=new();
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
        networkTitle.FontSize=16;networkTitle.VerticalAlignment=VerticalAlignment.Center;networkTitle.TextTrimming=TextTrimming.CharacterEllipsis;heading.Children.Add(networkTitle);
        networkView.Children.Add(heading);
        Grid.SetRow(networkPage,1);networkView.Children.Add(networkPage);
        networkStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");networkStatus.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=networkStatus});
        Grid.SetRow(networkStatus,2);networkView.Children.Add(networkStatus);
        BuildTraffic();BuildProtect();BuildNetworkDigest();BuildScanner();BuildControlD();BuildNetworkWidgets();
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
            if(value){_=Task.Run(()=>{try{NetworkGeo.Country("8.8.8.8");}catch(InvalidOperationException){}});LoadNetwork();LoadProtect();if(networkDigestState==null)CheckNetworkDigest();ShowScannerCard();ShowControlDCard();ShowDownloadsCard();}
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
        HangLog.Doing("Network: "+tab switch{1=>"Protect",2=>"Scanner",3=>"Control D",4=>"Downloads",_=>"Traffic"});
        networkTab=tab;
        if(tab==3&&!ControlDShown)tab=networkTab=0;
        if(tab==4&&!DownloadsShown)tab=networkTab=0;
        if(tab==4)BuildDownloadsView();
        networkPage.Content=tab switch{1=>protectPage,2=>scannerPage,3=>controldPage,4=>downloadsPage,_=>trafficPage};
        ShowNetworkStatus();ShowNetworkTitle();MarkNetworkWidgets();UpdateDownloadsTimer();
        if(selected!=Network)return;
        // NET-57: the tab opens at once with what the widgets already loaded; a load still running
        // finishes into it instead of being cancelled and started again.
        if(tab==0){if(networkLoad.IsCompleted)LoadNetwork();}else if(tab==1){if(protectLoad.IsCompleted)LoadProtect();}else if(tab==3)LoadControlD();else if(tab==4){if(downloadsRefreshTask.IsCompleted)downloadsRefreshTask=RefreshDownloadsAsync();}else LoadScanner();
    }
    void ShowNetworkTitle()=>networkTitle.Text=networkTab switch{1=>"Protect",2=>"Network Scanner",3=>"Control D",4=>"Downloads",_=>networkAppName==null?"Traffic Monitor":"Traffic Monitor · "+networkAppName};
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
        var bar=new DockPanel();main.Children.Add(bar);
        NetworkToggle(networkFilter,"Filter","Show the apps panel","");networkFilter.Click+=(_,_)=>ShowAppsPanel(true,remember:true);
        DockPanel.SetDock(networkFilter,Dock.Left);bar.Children.Add(networkFilter);ShowAppsPanel(Settings.NetworkAppsPanel);
        TimeWindows.Fill(networkRange,TimeSpan.FromDays(365));networkRange.MinHeight=32;networkRange.Margin=new Thickness(6,0,0,6);
        networkRange.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(networkRange,"Network time range");networkRange.ToolTip="Network time range";
        networkRange.SelectionChanged+=(_,_)=>{networkApp=null;networkAppName=null;networkAppKind=null;networkZoom=null;LoadNetwork();};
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
        // NET-39, NET-49: the map in the graph's place and under the toolbar, as GlassWire's: Filter, the switch and the range
        // float on it, Live Connections at its bottom-left, zoom at its bottom-right, no caption (its text is the map's name).
        Grid.SetRow(networkMapHost,0);Grid.SetRowSpan(networkMapHost,2);main.Children.Insert(0,networkMapHost);
        networkMapHost.Children.Add(networkMap);
        BuildCountryPopup();networkMap.CountryClicked+=ShowCountryHosts;BuildPinPopup();networkChart.PinsClicked+=ShowPins;BuildNetworkHover();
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
        networkCountryPopup.IsOpen=false;networkPinPopup.IsOpen=false;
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
            var answer=await HoverReader.RequestAsync("usage",new{start=key.Item1,end=key.Item2},token);
            if(token.IsCancellationRequested||disposed||answer==null)return;
            var rows=NetworkAppRow.ParseUsage(answer.Value).Where(r=>r.Kind!="tunnel"&&r.In+r.Out>0).OrderByDescending(r=>r.In+r.Out).Take(5).ToArray();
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
            var dot=new Border{Width=24,Height=24,CornerRadius=new(12),Margin=new(2,0,2,0)};dot.SetResourceReference(Border.BackgroundProperty,"RiskCaution");
            var glyph=new TextBlock{Text="i",FontSize=13,FontWeight=FontWeights.Bold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            glyph.SetResourceReference(TextBlock.ForegroundProperty,"Palette.20242A");dot.Child=glyph;
            var line=new Border{Height=2,Margin=new(5,4,5,0),CornerRadius=new(1)};if(at==networkPinIndex)line.SetResourceReference(Border.BackgroundProperty,"Accent");
            var marker=new StackPanel{Cursor=Cursors.Hand,Background=Brushes.Transparent};marker.Children.Add(dot);marker.Children.Add(line);
            marker.MouseLeftButtonUp+=(_,e)=>{ShowPin(at);e.Handled=true;};
            AutomationProperties.SetName(marker,$"{networkPinItems[at].Name}, {networkPinItems[at].Time.ToLocalTime():g}");
            networkPinStrip.Children.Add(marker);
        }
        networkPinWhen.Text=pin.Time.ToLocalTime().ToString("g",CultureInfo.CurrentCulture)+(count>1?$" · {networkPinIndex+1} of {count}":"");
        networkPinTitle.Text="New app on the network";
        networkPinText.Text="First network activity of this app."+(!string.IsNullOrEmpty(pin.Publisher)?$" Publisher: {pin.Publisher}.":pin.Signed?"":" Unsigned.");
        var icon=Thumbnails.AppIcon(pin.Path);networkPinIcon.Source=icon;networkPinIcon.Visibility=icon==null?Visibility.Collapsed:Visibility.Visible;
        networkPinName.Text=pin.Name;networkPinName.ToolTip=pin.Path;
    }

    void ShowNetworkMap()
    {
        networkMap.Home??=NetworkGeo.Home();
        var countries=NetworkCountries(NetworkScoped(networkMapHosts));
        // NET-46: only a refresh of the same view pulses
        string view=$"{networkApp}|{networkWanLan}|{networkMapLive}";if(view!=networkMapView){networkMapView=view;networkMap.Rebase();}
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
        note.SetResourceReference(TextBlock.ForegroundProperty,"Muted");AutomationProperties.SetName(note,"Not in the graph");networkLegend.Children.Add(note);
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

    // MONITOR-46: 5 minutes is the live view; up to 15 minutes the graph reads 5-second buckets and reloads every 5 seconds.
    bool NetworkLive=>TimeWindows.Span(networkRange)<=TimeSpan.FromMinutes(5);
    bool NetworkFine=>TimeWindows.Span(networkRange)<=TimeSpan.FromMinutes(15);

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
            if(!networkPaused&&networkZoom==null&&now-networkLoadedAt>=TimeSpan.FromSeconds(NetworkFine||networkMapShown&&networkMapLive?5:60)&&networkLoad.IsCompleted)LoadNetwork();
            ShowNetworkSummary();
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

    (DateTimeOffset Start,DateTimeOffset End) NetworkWindow()
    {
        var end=DateTimeOffset.UtcNow;
        return(end-TimeWindows.Span(networkRange),end);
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
        ShowNetworkTitle();
        try
        {
            var identities=await NetworkIdentitiesAsync(token);
            if(token.IsCancellationRequested)return;
            var paths=identities.Where(i=>i.Path!=null).GroupBy(i=>i.Id).ToDictionary(g=>g.Key,g=>g.First().Path);
            // NET-65: Columns' traffic types are asked for at once on their own connection; the service answers them
            // while it reads the hosts, and the column shows as soon as they are in.
            var portsLoad=networkColumnsShown?LoadNetworkPortsAsync(f,t,networkApp,token):null;
            // NET-77: the lookups, on the same second connection.
            var lookupsLoad=networkLookupsShown&&portsLoad==null?LoadNetworkLookupsAsync(f,t,identities,token):null;
            if(appsToo||networkZoom!=null)
            {
                bool live=NetworkLive&&networkZoom==null;
                var usage=live?await networkClient.RequestAsync("live",new{seconds=300},token):await networkClient.RequestAsync("usage",new{start=f,end=t},token);
                if(token.IsCancellationRequested)return;
                if(usage==null){ShowNetworkAbsent();return;}
                var rows=live?NetworkAppRow.ParseLive(usage.Value):NetworkAppRow.ParseUsage(usage.Value);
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
                long s0=start.ToUnixTimeSeconds(),s1=end.ToUnixTimeSeconds();
                seriesAnswer=NetworkFine
                    ?await networkClient.RequestAsync("series",new{start=s0,end=s1,step=5,app=networkApp},token)
                    :await networkClient.RequestAsync("series",new{start=s0,end=s1,app=networkApp},token);
                if(token.IsCancellationRequested)return;
                if(seriesAnswer==null){ShowNetworkAbsent();return;}
                gaps=NetworkGap.Parse(seriesAnswer.Value);
                tier=seriesAnswer.Value.TryGetProperty("tier",out var tr)?tr.GetString():"minute";
                // NET-36: the graph and the navigator under it show the same buckets.
                var buckets=NetworkChart.Buckets(seriesAnswer.Value,tier,start,end,gaps,5);
                var pins=identities.Where(i=>i.FirstSeen>=start&&i.FirstSeen<=end&&(networkApp==null||i.Id==networkApp)).Select(i=>new NetworkChart.Pin(i.FirstSeen,i.Name,i.Path,i.Publisher,i.Signed)).ToArray();
                foreach(var chart in new[]{networkChart,networkNavigator}){chart.Set(buckets,tier,keepView:networkZoom!=null);chart.SetPins(pins);}
            }
            // NET-34: the hosts, scopes and columns cover the shown range on every range, the 5-minute one included.
            var hosts=await networkClient.RequestAsync("hosts",new{start=f,end=t,app=networkApp,limit=networkColumnsShown||networkMapShown?1000:200},token);
            if(token.IsCancellationRequested)return;
            if(hosts==null){ShowNetworkAbsent();return;}
            // NET-57: the country lookups wait for the country table, so the hosts are parsed off the UI thread.
            networkHostRows=await Task.Run(()=>NetworkHostRow.Parse(hosts.Value));
            if(token.IsCancellationRequested)return;
            var scopes=hosts.Value.TryGetProperty("scopes",out var sc)?sc:default;
            NetworkTraffic Scope(string name)=>scopes.ValueKind==JsonValueKind.Object&&scopes.TryGetProperty(name,out var v)?NetworkTraffic.Of(v):new(0,0);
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
                    var recent=await networkClient.RequestAsync("hosts",new{start=now-120,end=now,app=networkApp,limit=1000},token);
                    if(token.IsCancellationRequested)return;
                    if(recent==null){ShowNetworkAbsent();return;}
                    shown=await Task.Run(()=>NetworkHostRow.Parse(recent.Value));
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
        catch(InvalidOperationException error)when(!token.IsCancellationRequested){networkStatus.Text=error.Message;networkStatusError=true;ShowNetworkStatus();}
        catch(OperationCanceledException){}
    }

    async Task LoadNetworkPortsAsync(long f,long t,long? app,CancellationToken token)
    {
        try
        {
            var ports=await ColumnsReader.RequestAsync("ports",new{start=f,end=t,app,limit=200},token);
            if(token.IsCancellationRequested)return;
            if(ports is {} p)(networkPortRows,networkPortsCovered)=NetworkTrafficTypes.Parse(p);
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
        gaugeDownRate.Text=Rate(inRate);gaugeUpRate.Text=Rate(outRate);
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

// NET-15, NET-36: GlassWire's traffic graph in Pathweft's palette: download and upload per bucket as
// overlaid areas, download in the accent colour over upload in the second transfer colour, drawn as
// smooth curves through the bucket centres (NET-54, Curve). A bucket with no rows is zero
// traffic, except inside a recorded gap, where it is unknown and drawn blank. First-activity pins sit
// on the curve; a click opens the pin's card (NET-53). The navigator (OverviewOnly) shows the whole range with the shown window between two
// handles; dragging on either narrows the window, double-click or Escape returns to the whole range.
internal sealed class NetworkChart : FrameworkElement
{
    internal readonly record struct Bucket(DateTimeOffset Start,double? In,double? Out);
    internal readonly record struct Pin(DateTimeOffset Time,string Name,string Path=null,string Publisher=null,bool Signed=false);
    Bucket[] buckets=[];string tier="minute";Pin[] pins=[];
    double a,b,shownTop=-1;double? hover;Point? pressed;bool overviewDrag,moving,overviewOnly;double grab,dragFrom,dragTo;string coverage;
    readonly List<(Rect Bounds,Pin[] Items)> groups=[];
    internal double Ceiling;
    // The other chart of the pair (graph and navigator) follows this one's window.
    internal NetworkChart Linked;
    internal event Action<DateTimeOffset,DateTimeOffset> RangeSelected;
    internal event Action RangeCleared;
    // The graph's top in bytes per bucket, for the scale button.
    internal event Action<double> TopShown;
    // NET-53: a click on a pin (or a group of pins) opens its card.
    internal event Action<Pin[],Rect> PinsClicked;
    // NET-73: the hovered slice (index, start, end), or -1 when the pointer leaves; the panel answers with SetHoverApps.
    internal readonly record struct HoverApp(string Name,ImageSource Icon,long In,long Out);
    internal event Action<int,DateTimeOffset,DateTimeOffset> BucketHovered;
    int hoverIndex=-1;HoverApp[] hoverApps;
    internal void SetHoverApps(int index,HoverApp[] apps){if(index!=hoverIndex)return;hoverApps=apps;InvalidateVisual();}
    internal HoverApp[] HoverAppsForVerification=>hoverApps;
    internal void HoverForVerification(int index){hover=index+0.5;Hovered(index);InvalidateVisual();}
    internal void LeaveForVerification(){hover=null;Hovered(-1);InvalidateVisual();}
    void Hovered(int index)
    {
        if(index==hoverIndex)return;
        hoverIndex=index;hoverApps=null;
        if(index<0||index>=buckets.Length)BucketHovered?.Invoke(-1,default,default);
        else BucketHovered?.Invoke(index,buckets[index].Start,buckets[index].Start+Width(index));
    }
    internal Bucket[] Points=>buckets;
    internal bool Zoomed=>buckets.Length>0&&(a>0.001||b<buckets.Length-0.001);
    internal Pin[] Pins=>pins;
    internal int PinGroupsForVerification=>groups.Count;
    internal void ClickPinForVerification(int index){var g=groups[index];pinPress=true;PinRelease(new Point(g.Bounds.X+g.Bounds.Width/2,g.Bounds.Y+g.Bounds.Height/2));}
    internal void PressPinForVerification()=>pinPress=true;
    // A pin's card opens when the button is released over the pin, as the analysis graph's markers (NET-53, S206).
    bool pinPress;
    bool PinRelease(Point p)
    {
        if(!pinPress)return false;
        pinPress=false;var hit=groups.FirstOrDefault(g=>g.Bounds.Contains(p));
        if(hit.Items!=null)PinsClicked?.Invoke(hit.Items,hit.Bounds);
        return true;
    }
    internal bool OverviewOnly
    {
        get=>overviewOnly;
        init
        {
            overviewOnly=value;if(!value)return;
            Cursor=Cursors.SizeWE;
            AutomationProperties.SetName(this,"Network traffic navigator: the whole range with the shown window between two handles. Drag to choose a window; double-click for the whole range.");
        }
    }
    internal string CoverageText{get=>coverage;set{coverage=value;ToolTip=value;}}
    internal NetworkChart()
    {
        Focusable=true;ClipToBounds=true;Cursor=Cursors.Cross;
        AutomationProperties.SetName(this,"Network traffic graph: download and upload per time bucket, overlaid. Drag to zoom; double-click for the whole range.");
    }
    internal void Set(Bucket[] values,string unit,bool keepView=false)
    {
        bool keep=keepView&&Zoomed&&values.Length==buckets.Length;
        buckets=values;tier=unit;hover=null;hoverIndex=-1;hoverApps=null;
        if(!keep){a=0;b=values.Length;}
        InvalidateVisual();
    }
    internal void SetPins(Pin[] values){pins=values;InvalidateVisual();}
    // Shows a window chosen on the linked chart, without raising events.
    internal void View(double from,double to){a=Math.Clamp(from,0,buckets.Length);b=Math.Clamp(to,a,buckets.Length);InvalidateVisual();}
    const double Head=26,Axis=18,Labels=16;
    Rect Plot=>overviewOnly?Rect.Empty:new(0,Head,Math.Max(0,ActualWidth),Math.Max(0,ActualHeight-Head-Axis));
    Rect Overview=>overviewOnly?new(0,0,Math.Max(0,ActualWidth),Math.Max(0,ActualHeight-Labels)):Rect.Empty;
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
    internal static Brush Tint(Brush brush,byte alpha){var c=(brush as SolidColorBrush)?.Color??Colors.Gray;var b=new SolidColorBrush(Color.FromArgb(alpha,c.R,c.G,c.B));b.Freeze();return b;}
    void Text(DrawingContext dc,string text,Point where,Brush brush,double size=11,double? width=null)=>DrawText(this,dc,text,where,brush,size,width);
    double TextWidth(string text,double size)=>MeasureText(this,text,size);
    // Shared with the Control D graph (CTRLD-04), which draws in this graph's style.
    internal static void DrawText(FrameworkElement owner,DrawingContext dc,string text,Point where,Brush brush,double size=11,double? width=null)
    {
        var formatted=new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),size,brush,VisualTreeHelper.GetDpi(owner).PixelsPerDip){MaxTextWidth=Math.Max(1,Math.Min(width??double.MaxValue,owner.ActualWidth-where.X)),MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis};
        dc.DrawText(formatted,where);
    }
    internal static double MeasureText(FrameworkElement owner,string text,double size)=>new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),size,Brushes.Black,VisualTreeHelper.GetDpi(owner).PixelsPerDip).Width;
    string Format=>tier is "fine"?"T":tier is "minute" or "hour"?"g":tier=="day"?"d":"Y";
    (float[] Downs,float[] Ups) Series()
    {
        var downs=new float[buckets.Length];var ups=new float[buckets.Length];
        for(int i=0;i<buckets.Length;i++){downs[i]=buckets[i].In is {} d?(float)d:float.NaN;ups[i]=buckets[i].Out is {} u?(float)u:float.NaN;}
        return(downs,ups);
    }

    // NET-54: GlassWire's soft curves. A monotone cubic (Fritsch-Carlson) through the bucket centres: peaks are
    // round, the curve never overshoots a bucket's value or dips below zero, and a gap (NaN) breaks it; each run
    // runs flat for half a bucket at both ends.
    internal static StreamGeometry Curve(float[] values,Func<int,double> x,double step,Func<double,double> y,double baseline)
    {
        var geometry=new StreamGeometry();int n=values.Length;
        using(var c=geometry.Open())
        {
            int i=0;
            while(i<n)
            {
                if(float.IsNaN(values[i])){i++;continue;}
                int j=i;while(j<n&&!float.IsNaN(values[j]))j++;
                int m=j-i;var px=new double[m];var py=new double[m];
                for(int k=0;k<m;k++){px[k]=x(i+k);py[k]=y(values[i+k]);}
                var t=Tangents(py,step);
                c.BeginFigure(new Point(px[0]-step/2,baseline),true,true);
                c.LineTo(new Point(px[0]-step/2,py[0]),false,true);
                c.LineTo(new Point(px[0],py[0]),true,true);
                for(int k=0;k<m-1;k++)c.BezierTo(new Point(px[k]+step/3,py[k]+t[k]*step/3),new Point(px[k+1]-step/3,py[k+1]-t[k+1]*step/3),new Point(px[k+1],py[k+1]),true,true);
                c.LineTo(new Point(px[m-1]+step/2,py[m-1]),true,true);
                c.LineTo(new Point(px[m-1]+step/2,baseline),false,true);
                i=j;
            }
        }
        geometry.Freeze();return geometry;
    }
    static double[] Tangents(double[] y,double h)
    {
        int n=y.Length;var m=new double[n];if(n<2||h<=0)return m;
        var d=new double[n-1];for(int k=0;k<n-1;k++)d[k]=(y[k+1]-y[k])/h;
        for(int k=1;k<n-1;k++)m[k]=d[k-1]*d[k]<=0?0:(d[k-1]+d[k])/2;
        for(int k=0;k<n-1;k++)
        {
            if(d[k]==0){m[k]=m[k+1]=0;continue;}
            double a=m[k]/d[k],b=m[k+1]/d[k],r=a*a+b*b;
            if(r>9){double tau=3/Math.Sqrt(r);m[k]=tau*a*d[k];m[k+1]=tau*b*d[k];}
        }
        return m;
    }

    // The time axis: ticks at a round interval with at most one label per 90 px.
    static readonly TimeSpan[] Steps=[TimeSpan.FromSeconds(5),TimeSpan.FromSeconds(10),TimeSpan.FromSeconds(15),TimeSpan.FromSeconds(30),TimeSpan.FromMinutes(1),TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),TimeSpan.FromMinutes(10),TimeSpan.FromMinutes(15),TimeSpan.FromMinutes(30),TimeSpan.FromHours(1),TimeSpan.FromHours(2),TimeSpan.FromHours(3),
        TimeSpan.FromHours(6),TimeSpan.FromHours(12),TimeSpan.FromDays(1),TimeSpan.FromDays(2),TimeSpan.FromDays(7),TimeSpan.FromDays(14)];
    internal static void Ticks(FrameworkElement owner,DrawingContext dc,DateTimeOffset from,DateTimeOffset to,Func<DateTimeOffset,double> x,double width,double y,Brush muted)
    {
        if(to<=from||width<60)return;
        int most=Math.Max(2,(int)(width/90));var span=to-from;
        var step=Steps.FirstOrDefault(s=>span.Ticks/s.Ticks<=most);int months=0;
        if(step==default)months=new[]{1,2,3,6,12,24,60}.FirstOrDefault(m=>span.TotalDays/(30.44*m)<=most,60);
        var local=from.ToLocalTime().DateTime;DateTime t;
        if(months>0){t=new DateTime(local.Year,local.Month,1);t=t.AddMonths(-((t.Year*12+t.Month-1)%months));}
        else if(step>=TimeSpan.FromDays(1))t=local.Date;
        else t=local.Date+TimeSpan.FromTicks((local-local.Date).Ticks/step.Ticks*step.Ticks);
        string format=months>0?"MMM yyyy":step>=TimeSpan.FromDays(1)?"MMM d":step<TimeSpan.FromMinutes(1)?"T":"t";
        var pen=new Pen(Tint(muted,0x60),1);double lastRight=double.NegativeInfinity;
        for(int guard=0;guard<400;guard++)
        {
            var at=new DateTimeOffset(DateTime.SpecifyKind(t,DateTimeKind.Local));
            if(at>to)break;
            if(at>=from)
            {
                double px=x(at);string label=t.ToString(format,CultureInfo.CurrentCulture);double w=MeasureText(owner,label,10);
                double lx=Math.Clamp(px-w/2,0,Math.Max(0,width-w));
                dc.DrawLine(pen,new(px,y),new(px,y+4));
                if(lx>lastRight+6){DrawText(owner,dc,label,new(lx,y+3),muted,10);lastRight=lx+w;}
            }
            t=months>0?t.AddMonths(months):step>=TimeSpan.FromDays(1)?t.AddDays(step.TotalDays):t+step;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));groups.Clear();
        if(overviewOnly){RenderOverview(dc);return;}
        if(ActualWidth<120||ActualHeight<80)return;
        var plot=Plot;
        var muted=Find("Muted",Brushes.Gray);var down=Find("Accent",Brushes.DodgerBlue);var up=Find("TransferWarn",Brushes.DarkOrange);var ink=Find("Palette.E8EEF6",Brushes.White);
        int first=Math.Max(0,(int)Math.Floor(a)),last=Math.Min(buckets.Length,(int)Math.Ceiling(b));
        double visibleMax=1;for(int i=first;i<last;i++)visibleMax=Math.Max(visibleMax,Math.Max(buckets[i].In??0,buckets[i].Out??0));
        double max=Ceiling>0?Ceiling:visibleMax*1.08;
        if(max!=shownTop){shownTop=max;Dispatcher.BeginInvoke(new Action(()=>TopShown?.Invoke(max)));}
        var grid=new Pen(Tint(muted,0x2A),1);dc.DrawLine(grid,new(0,plot.Top),new(plot.Right,plot.Top));dc.DrawLine(grid,new(0,plot.Bottom),new(plot.Right,plot.Bottom));
        if(buckets.Length==0)
        {
            const string empty="No network records in this range";
            Text(dc,empty,new(Math.Max(0,plot.Width/2-TextWidth(empty,11)/2),plot.Top+plot.Height/2-8),muted);return;
        }
        var (downs,ups)=Series();
        double Y(double v)=>plot.Bottom-Math.Clamp(v/max,0,1)*plot.Height;
        double step=plot.Width/Span;
        dc.PushClip(new RectangleGeometry(plot));
        for(int i=first;i<last;i++)
            if(buckets[i].In==null){dc.PushOpacity(.10);dc.DrawRectangle(muted,null,new Rect(X(i),plot.Top,Math.Max(1,X(i+1)-X(i)),plot.Height));dc.Pop();}
        dc.DrawGeometry(Tint(up,0x78),null,Curve(ups,k=>X(k+0.5),step,Y,plot.Bottom));
        dc.DrawGeometry(Tint(down,0x8C),null,Curve(downs,k=>X(k+0.5),step,Y,plot.Bottom));
        if(pressed!=null&&!overviewDrag&&Math.Abs(dragTo-dragFrom)>0)
        {
            double l=X(Math.Min(dragFrom,dragTo)),r=X(Math.Max(dragFrom,dragTo));
            dc.DrawRectangle(Tint(ink,0x18),new Pen(Tint(ink,0x60),1),new Rect(l,plot.Top,Math.Max(1,r-l),plot.Height));
        }
        dc.Pop();
        // First-network-activity pins on the curve, grouped when closer than 30 px.
        var caution=Find("RiskCaution",Brushes.Orange);var back=Find("Palette.20242A",Brushes.Black);
        var visible=pins.Where(p=>p.Time>=TimeOf(a)&&p.Time<=TimeOf(b)).OrderBy(p=>p.Time).ToArray();
        var pinGroups=new List<List<Pin>>();
        foreach(var pin in visible){double px=X(IndexOf(pin.Time));if(pinGroups.Count==0||px-X(IndexOf(pinGroups[^1][0].Time))>30)pinGroups.Add(new());pinGroups[^1].Add(pin);}
        foreach(var group in pinGroups)
        {
            double f=IndexOf(group[0].Time);int i=Math.Clamp((int)Math.Floor(f),0,buckets.Length-1);
            double px=Math.Clamp(X(f),10,Math.Max(10,plot.Right-10));
            double py=Y(Math.Max(buckets[i].In??0,buckets[i].Out??0));
            double cy=Math.Max(plot.Top+9,py-15);
            var bounds=new Rect(px-9,cy-9,18,18);groups.Add((bounds,group.ToArray()));
            var tip=new StreamGeometry();
            using(var context=tip.Open()){context.BeginFigure(new(px-5,cy+5.5),true,true);context.LineTo(new(px,Math.Max(cy+10,py)),true,false);context.LineTo(new(px+5,cy+5.5),true,false);}
            tip.Freeze();dc.DrawGeometry(caution,null,tip);dc.DrawEllipse(caution,null,new(px,cy),9,9);
            string count=group.Count==1?"i":group.Count.ToString(CultureInfo.CurrentCulture);Text(dc,count,new(px-TextWidth(count,10)/2,cy-7),back,10);
        }
        // The hovered bucket's time and figures at the top centre.
        if(hover is {} h)
        {
            var bucket=buckets[Math.Clamp((int)Math.Floor(h),0,buckets.Length-1)];string V(double? v)=>v is {} x?MainWindow.Fmt((long)x):"not recorded";
            string when=bucket.Start.ToLocalTime().ToString(Format),downText="↓ "+V(bucket.In),upText="↑ "+V(bucket.Out);
            double ww=TextWidth(when,11)+14,dw=TextWidth(downText,12)+12,uw=TextWidth(upText,12);
            double x0=Math.Max(0,plot.Width/2-(ww+dw+uw)/2);
            Text(dc,when,new(x0,5),ink,11);Text(dc,downText,new(x0+ww,4),down,12);Text(dc,upText,new(x0+ww+dw,4),up,12);
            double hx=X(h);dc.DrawLine(new Pen(Tint(ink,0x90),1){DashStyle=DashStyles.Dash},new(hx,plot.Top),new(hx,plot.Bottom));
            if(hoverApps is {Length:>0} apps&&pressed==null)HoverCard(dc,apps,hx,plot,ink,muted,down,up);
        }
        Ticks(this,dc,TimeOf(a),TimeOf(b),t=>X(IndexOf(t)),plot.Width,plot.Bottom,muted);
        if(IsKeyboardFocused)dc.DrawRectangle(null,new Pen(down,1){DashStyle=DashStyles.Dot},new Rect(1,0,Math.Max(0,ActualWidth-2),Math.Max(0,ActualHeight-1)));
    }

    // NET-73: the hovered slice's top apps beside the cursor line: icon, name, download and upload, share bar.
    void HoverCard(DrawingContext dc,HoverApp[] apps,double hx,Rect plot,Brush ink,Brush muted,Brush down,Brush up)
    {
        const double W=250,Row=22;double h=24+apps.Length*Row;
        double x=hx+12+W<=plot.Right?hx+12:Math.Max(plot.Left,hx-12-W),y=plot.Top+4;
        if(plot.Width<W+24||plot.Height<h)return;
        dc.DrawRoundedRectangle(Find("Palette.1C2029",Brushes.Black),new Pen(Find("Palette.2EFFFFFF",Brushes.Gray),1),new Rect(x,y,W,h),8,8);
        Text(dc,"Top apps in this slice",new(x+10,y+5),muted,11,W-20);
        long most=Math.Max(1,apps.Max(a=>a.In+a.Out));
        for(int n=0;n<apps.Length;n++)
        {
            var app=apps[n];double ry=y+22+n*Row;
            if(app.Icon!=null)dc.DrawImage(app.Icon,new Rect(x+10,ry+1,14,14));
            string d="↓ "+MainWindow.Fmt(app.In),u="↑ "+MainWindow.Fmt(app.Out);
            double uw=TextWidth(u,11),dw=TextWidth(d,11);
            Text(dc,u,new(x+W-10-uw,ry),up,11);Text(dc,d,new(x+W-16-uw-dw,ry),down,11);
            Text(dc,app.Name??"Unknown app",new(x+30,ry),ink,11.5,Math.Max(20,W-56-uw-dw));
            double bar=(W-40)*(app.In+app.Out)/(double)most;
            dc.DrawRectangle(Tint(down,0x30),null,new Rect(x+30,ry+16,W-40,2));dc.DrawRectangle(down,null,new Rect(x+30,ry+16,Math.Max(2,bar),2));
        }
    }

    // The navigator: the whole range, the shown window between two round handles.
    void RenderOverview(DrawingContext dc)
    {
        if(ActualWidth<60||ActualHeight<24)return;
        var nav=Overview;
        var muted=Find("Muted",Brushes.Gray);var down=Find("Accent",Brushes.DodgerBlue);var up=Find("TransferWarn",Brushes.DarkOrange);var ink=Find("Palette.E8EEF6",Brushes.White);
        dc.DrawRectangle(Tint(muted,0x12),null,nav);
        if(buckets.Length==0)return;
        var (downs,ups)=Series();
        double top=Math.Max(1,buckets.Max(x=>Math.Max(x.In??0,x.Out??0)));
        double NY(double v)=>nav.Bottom-Math.Clamp(v/top,0,1)*(nav.Height-2);
        double navStep=nav.Width/buckets.Length;
        dc.PushClip(new RectangleGeometry(nav));
        dc.DrawGeometry(Tint(up,0x60),null,Curve(ups,k=>NavX(k+0.5),navStep,NY,nav.Bottom));
        dc.DrawGeometry(Tint(down,0x80),null,Curve(downs,k=>NavX(k+0.5),navStep,NY,nav.Bottom));
        var caution=Find("RiskCaution",Brushes.Orange);
        foreach(var pin in pins)dc.DrawEllipse(caution,null,new(NavX(IndexOf(pin.Time)),nav.Top+4),2.5,2.5);
        double l=NavX(a),r=NavX(b);var outside=Tint(muted,0x40);
        dc.DrawRectangle(outside,null,new Rect(0,nav.Top,Math.Max(0,l),nav.Height));
        dc.DrawRectangle(outside,null,new Rect(r,nav.Top,Math.Max(0,nav.Width-r),nav.Height));
        dc.Pop();
        var edge=new Pen(ink,1.5);
        foreach(var x in new[]{Math.Clamp(l,1,nav.Width-1),Math.Clamp(r,1,nav.Width-1)})
        {
            dc.DrawLine(edge,new(x,nav.Top),new(x,nav.Bottom));
            dc.DrawEllipse(down,edge,new(Math.Clamp(x,6,Math.Max(6,nav.Width-6)),nav.Top+nav.Height/2),5,5);
        }
        Ticks(this,dc,TimeOf(0),TimeOf(buckets.Length),t=>NavX(IndexOf(t)),nav.Width,nav.Bottom,muted);
        if(IsKeyboardFocused)dc.DrawRectangle(null,new Pen(down,1){DashStyle=DashStyles.Dot},new Rect(1,0,Math.Max(0,ActualWidth-2),Math.Max(0,ActualHeight-1)));
    }

    void Choose(double from,double to)
    {
        from=Math.Clamp(from,0,buckets.Length);to=Math.Clamp(to,0,buckets.Length);
        if(to-from<2){double mid=(from+to)/2;from=Math.Max(0,mid-1);to=Math.Min(buckets.Length,from+2);}
        a=from;b=to;InvalidateVisual();Linked?.View(a,b);
        if(Zoomed)RangeSelected?.Invoke(TimeOf(a),TimeOf(b));else RangeCleared?.Invoke();
    }
    internal void Reset(){if(!Zoomed)return;a=0;b=buckets.Length;InvalidateVisual();Linked?.View(a,b);RangeCleared?.Invoke();}
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);if(buckets.Length==0)return;var p=e.GetPosition(this);
        if(pressed is {} start&&e.LeftButton==MouseButtonState.Pressed)
        {
            if(overviewDrag)
            {
                if(moving){double width=b-a;a=Math.Clamp(NavF(p.X)-grab,0,buckets.Length-width);b=a+width;}
                else{a=Math.Min(NavF(start.X),NavF(p.X));b=Math.Max(NavF(start.X),NavF(p.X));if(b-a<1)b=Math.Min(buckets.Length,a+1);}
                Linked?.View(a,b);
            }
            else dragTo=F(p.X);
            InvalidateVisual();return;
        }
        if(overviewOnly)return;
        hover=Plot.Contains(p)?F(p.X):null;
        Hovered(hover is {} at?Math.Clamp((int)Math.Floor(at),0,buckets.Length-1):-1);
        var group=groups.FirstOrDefault(g=>g.Bounds.Contains(p));
        ToolTip=group.Items==null?coverage:null;Cursor=group.Items==null?Cursors.Cross:Cursors.Hand;
        InvalidateVisual();
    }
    protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);hover=null;Hovered(-1);InvalidateVisual();}
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);Focus();pinPress=false;if(buckets.Length==0)return;var p=e.GetPosition(this);
        var hit=groups.FirstOrDefault(g=>g.Bounds.Contains(p));
        if(!overviewOnly&&hit.Items!=null){pinPress=true;e.Handled=true;return;}
        if(e.ClickCount>=2){Reset();e.Handled=true;return;}
        if(overviewOnly){overviewDrag=true;moving=Zoomed&&NavF(p.X)>=a&&NavF(p.X)<=b;grab=NavF(p.X)-a;}
        else if(Plot.Contains(p)){overviewDrag=false;dragFrom=dragTo=F(p.X);}
        else return;
        pressed=p;CaptureMouse();e.Handled=true;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);if(PinRelease(e.GetPosition(this))){e.Handled=true;return;}if(pressed is not {} start)return;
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
