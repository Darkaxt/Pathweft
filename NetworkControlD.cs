using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer;

// CTRLD-04, CTRLD-05: one Control D decision in the tab's list.
public sealed class ControlDRow
{
    public long At{get;init;}
    public string Time{get;init;}
    public string Domain{get;init;}
    public string Type{get;init;}
    public string Decision{get;init;}
    public string DecisionTone{get;init;}
    public Brush DecisionBrush{get;init;}
    public int Class{get;init;}
    public string Reason{get;init;}
    public string App{get;init;}
    public string Country{get;init;}
    public string Answers{get;init;}
    public string Endpoint{get;init;}
    public Visibility TypeShown=>string.IsNullOrEmpty(Type)?Visibility.Collapsed:Visibility.Visible;
}

// CTRLD-04: Control D's decisions over the range, stacked per slot in the decision colors.
internal sealed class ControlDChart : FrameworkElement
{
    internal static readonly string[] Tones={"RiskHigh","NetworkAllowed","Accent","Muted"};
    int[,] slots=new int[0,4];
    internal int[,] Slots{get=>slots;set{slots=value;InvalidateVisual();}}
    protected override void OnRender(DrawingContext context)
    {
        double width=ActualWidth,height=ActualHeight;int count=slots.GetLength(0);
        var axis=TryFindResource("Palette.14FFFFFF") as Brush??Brushes.Gray;
        context.DrawRectangle(axis,null,new Rect(0,height-1,width,1));
        if(count==0||width<=0||height<=2)return;
        int max=1;
        for(int i=0;i<count;i++){int sum=0;for(int c=0;c<4;c++)sum+=slots[i,c];max=Math.Max(max,sum);}
        double step=width/count,bar=Math.Max(1,step-2);
        var brushes=Tones.Select(t=>TryFindResource(t) as Brush??Brushes.Gray).ToArray();
        for(int i=0;i<count;i++)
        {
            double y=height-1;
            foreach(int c in new[]{1,2,3,0})
            {
                if(slots[i,c]==0)continue;
                double h=(height-2)*slots[i,c]/max;y-=h;
                context.DrawRectangle(brushes[c],null,new Rect(i*step+1,y,bar,h));
            }
        }
    }
}

internal sealed partial class PerformancePanel
{
    Button controldCard;
    readonly TextBlock controldCardValue=new(),controldCardText=new();
    readonly Grid controldCardBar=new(){Height=6,VerticalAlignment=VerticalAlignment.Center};
    readonly Grid controldPage=new(){Margin=new(0,10,0,0)};
    readonly ComboBox controldRange=new(){MinWidth=120,MinHeight=32},controldEndpoint=new(){MinWidth=180,MinHeight=32,DisplayMemberPath="Name"};
    readonly TextBox controldSearch=new(){MinWidth=220,MinHeight=32};
    readonly Button controldFollow=new();
    readonly Button[] controldPills=[new(),new(),new(),new()];
    readonly TextBlock controldStatus=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,0)};
    MaintenanceStatusBar controldBar;
    readonly ControlDChart controldChart=new(){Height=90,Margin=new(0,8,0,8)};
    readonly ListView controldList=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    int controldDecision;bool controldFollowOn=true,controldShowing;
    ControlDRow[] controldRows=[];bool controldCapped;(long Start,long End)[] controldGaps=[];
    CancellationTokenSource controldCancel;Task controldLoad=Task.CompletedTask,controldCardLoad=Task.CompletedTask;
    const int ControlDListLimit=5000;
    static readonly string[] ControlDDecisions={"All","Blocked","Allowed","Redirected"};
#if DEBUG
    internal Button ControlDCardForVerification=>controldCard;
    internal string ControlDCardTextForVerification=>controldCardValue.Text+" | "+controldCardText.Text;
    internal (string Brush,double Share)[] ControlDBarForVerification=>WidgetBarParts(controldCardBar);
    internal Task ControlDLoadForVerification=>controldLoad;
    internal Task ControlDCardLoadForVerification=>controldCardLoad;
    internal ControlDRow[] ControlDRowsForVerification=>controldList.ItemsSource as ControlDRow[]??[];
    internal int[,] ControlDSlotsForVerification=>controldChart.Slots;
    internal MaintenanceStatusBar.Shown ControlDStatusForVerification=>controldBar.ForVerification();
    internal string ControlDStatusTextForVerification=>controldStatus.Text;
    internal void ControlDDecisionForVerification(int index)=>controldPills[index].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal void ControlDSearchForVerification(string text)=>controldSearch.Text=text;
    internal void ControlDRangeForVerification(int index)=>controldRange.SelectedIndex=index;
    internal bool ControlDEndpointShownForVerification=>((FrameworkElement)controldEndpoint.Parent).Visibility==Visibility.Visible;
    // what the closed picker draws: the text inside the SelectionText presenter, which sits in the toggle button's own template
    internal string ControlDEndpointTextForVerification=>Named(controldEndpoint,"SelectionText") is DependencyObject shown?ShownText(shown):"(no SelectionText presenter)";
    static DependencyObject Named(DependencyObject node,string name){if(node is FrameworkElement element&&element.Name==name)return node;for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)if(Named(System.Windows.Media.VisualTreeHelper.GetChild(node,i),name) is {} found)return found;return null;}
    static string ShownText(DependencyObject node){if(node is TextBlock text)return text.Text;for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)if(ShownText(System.Windows.Media.VisualTreeHelper.GetChild(node,i)) is {} found)return found;return null;}
    internal void ShowControlDCardForVerification()=>ShowControlDCard();
#endif

    void BuildControlD()
    {
        foreach(var height in new[]{GridLength.Auto,GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star)})controldPage.RowDefinitions.Add(new(){Height=height});
        var bar=new DockPanel{LastChildFill=true};controldPage.Children.Add(bar);
        FrameworkElement Captioned(string caption,FrameworkElement control)
        {
            var group=new StackPanel{Margin=new(0,0,16,6),VerticalAlignment=VerticalAlignment.Bottom};
            var text=new TextBlock{Text=caption,FontSize=11,Margin=new(0,0,0,3)};text.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            group.Children.Add(text);control.Margin=new Thickness(0);group.Children.Add(control);
            DockPanel.SetDock(group,Dock.Left);bar.Children.Add(group);return group;
        }
        controldRange.ItemsSource=NetworkRanges.Take(4).ToArray();controldRange.SelectedIndex=1;
        controldRange.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(controldRange,"Control D range");
        controldRange.SelectionChanged+=(_,_)=>LoadControlD();
        Captioned("Range",controldRange);
        controldEndpoint.DisplayMemberPath=nameof(ControlDEndpoint.Name);
        controldEndpoint.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(controldEndpoint,"Control D endpoint");
        controldEndpoint.SelectionChanged+=(_,_)=>{if(!controldShowing)LoadControlD();};
        Captioned("Endpoint",controldEndpoint);
        controldSearch.SetResourceReference(StyleProperty,"PerformanceFilter");controldSearch.Tag="Search domain, reason or app";
        AutomationProperties.SetName(controldSearch,"Search Control D decisions");controldSearch.TextChanged+=(_,_)=>ShowControlD();
        Captioned("Search",controldSearch);
        for(int i=0;i<controldPills.Length;i++)
        {
            int index=i;NetworkSegment(controldPills[i],i switch{1=>"",2=>"",3=>"",_=>""},ControlDDecisions[i],ControlDDecisions[i]+" decisions");
            controldPills[i].Click+=(_,_)=>{controldDecision=index;MarkControlDPills();ShowControlD();};
        }
        var pill=NetworkPill(controldPills);pill.Margin=new Thickness(0,0,16,6);pill.VerticalAlignment=VerticalAlignment.Bottom;
        Captioned("Decision",pill);MarkControlDPills();
        NetworkToggle(controldFollow,"Follow","Follow: newest first, refreshed as Pathweft collects more","");controldFollow.VerticalAlignment=VerticalAlignment.Bottom;
        controldFollow.Click+=(_,_)=>{controldFollowOn=!controldFollowOn;MarkControlDFollow();if(controldFollowOn)LoadControlD();};
        DockPanel.SetDock(controldFollow,Dock.Right);bar.Children.Add(controldFollow);MarkControlDFollow();
        bar.Children.Add(new Border());
        var hideEmpty=new Style(typeof(TextBlock));var empty=new Trigger{Property=TextBlock.TextProperty,Value=""};empty.Setters.Add(new Setter(VisibilityProperty,Visibility.Collapsed));hideEmpty.Triggers.Add(empty);
        controldStatus.Style=hideEmpty;controldStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        controldBar=new(controldStatus,(text,tone)=>PerformanceDetailBar.Chip(text,tone));Grid.SetRow(controldBar.Root,1);controldPage.Children.Add(controldBar.Root);
        AutomationProperties.SetName(controldChart,"Control D decisions over the range");Grid.SetRow(controldChart,2);controldPage.Children.Add(controldChart);
        controldList.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(controldList,"Control D decisions");
        VirtualizingPanel.SetIsVirtualizing(controldList,true);VirtualizingPanel.SetVirtualizationMode(controldList,VirtualizationMode.Recycling);ScrollViewer.SetCanContentScroll(controldList,true);
        var item=new Style(typeof(ListViewItem)){BasedOn=Application.Current?.TryFindResource(typeof(ListViewItem)) as Style};
        item.Setters.Add(new Setter(AutomationProperties.NameProperty,new MultiBinding{StringFormat="{0}, {1}, {2}, {3}, {4}",Bindings={new Binding("Time"),new Binding("Domain"),new Binding("Decision"),new Binding("Reason"),new Binding("App")}}));
        controldList.ItemContainerStyle=item;
        var view=new GridView{AllowsColumnReorder=false};
        view.Columns.Add(new GridViewColumn{Header="Time",DisplayMemberBinding=new Binding("Time"),Width=140});
        view.Columns.Add(new GridViewColumn{Header="Domain",CellTemplate=ControlDDomainCell(),Width=280});
        view.Columns.Add(new GridViewColumn{Header="Decision",CellTemplate=ControlDDecisionCell(),Width=110});
        view.Columns.Add(new GridViewColumn{Header="Reason",CellTemplate=TextCell("Reason"),Width=200});
        view.Columns.Add(new GridViewColumn{Header="App",CellTemplate=TextCell("App"),Width=200});
        view.Columns.Add(new GridViewColumn{Header="Country",DisplayMemberBinding=new Binding("Country"),Width=70});
        view.Columns.Add(new GridViewColumn{Header="Answers",CellTemplate=TextCell("Answers"),Width=220});
        controldList.View=view;Grid.SetRow(controldList,3);controldPage.Children.Add(controldList);
        ControlDCollector.Changed+=ControlDChanged;
    }

    // The domain with its record type as a small muted tag.
    static DataTemplate ControlDDomainCell()
    {
        var row=new FrameworkElementFactory(typeof(StackPanel));row.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
        var domain=new FrameworkElementFactory(typeof(TextBlock));domain.SetBinding(TextBlock.TextProperty,new Binding("Domain"));domain.SetBinding(FrameworkElement.ToolTipProperty,new Binding("Domain"));
        domain.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);domain.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        var type=new FrameworkElementFactory(typeof(TextBlock));type.SetBinding(TextBlock.TextProperty,new Binding("Type"));type.SetBinding(UIElement.VisibilityProperty,new Binding("TypeShown"));
        type.SetValue(TextBlock.FontSizeProperty,10d);type.SetValue(FrameworkElement.MarginProperty,new Thickness(6,0,0,0));type.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        type.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        row.AppendChild(domain);row.AppendChild(type);
        return new DataTemplate{VisualTree=row};
    }

    // The decision as an outlined chip in its color, like the status bar's pills.
    static DataTemplate ControlDDecisionCell()
    {
        var chip=new FrameworkElementFactory(typeof(Border));chip.SetValue(Border.CornerRadiusProperty,new CornerRadius(9));chip.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        chip.SetValue(Border.PaddingProperty,new Thickness(8,0,8,1));chip.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);
        chip.SetBinding(Border.BorderBrushProperty,new Binding("DecisionBrush"));
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("Decision"));text.SetBinding(TextBlock.ForegroundProperty,new Binding("DecisionBrush"));
        text.SetValue(TextBlock.FontSizeProperty,11d);text.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);
        chip.AppendChild(text);
        return new DataTemplate{VisualTree=chip};
    }

    void MarkControlDPills()
    {
        for(int i=0;i<controldPills.Length;i++){controldPills[i].Tag=i==controldDecision?"on":null;AutomationProperties.SetItemStatus(controldPills[i],i==controldDecision?"Selected":"");}
    }
    void MarkControlDFollow(){controldFollow.Tag=controldFollowOn?"on":null;AutomationProperties.SetItemStatus(controldFollow,controldFollowOn?"On":"Off");}

    static bool ControlDShown=>Settings.ControlD&&ControlDApi.HasToken;

    // CTRLD-02: the widget shows while Control D is on and a Read token is saved; the strip then has
    // four columns, and Network Scanner keeps its gap to it.
    void ShowControlDCard()
    {
        if(controldCard==null)return;
        bool shown=ControlDShown;
        controldCard.Visibility=shown?Visibility.Visible:Visibility.Collapsed;
        networkCards.Columns=shown?4:3;
        scannerCard.Margin=new Thickness(0,0,shown?widgetGap:0,0);
        if(!shown&&networkTab==3)SelectNetworkTab(0);
        if(shown&&networkOnly)LoadControlDCard();
    }

    void ControlDChanged()
    {
        if(disposed)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,()=>
        {
            if(disposed)return;
            ShowControlDCard();
            if(selected==Network&&networkTab==3&&controldFollowOn)LoadControlD();
        });
    }

    // CTRLD-02: the share blocked over the last 24 hours, the number of questions and the decisions' bar.
    void LoadControlDCard()
    {
        if(controldCard==null||!controldCardLoad.IsCompleted)return;
        long to=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+1000,from=to-86_400_000L-1000;
        controldCardLoad=Task.Run(()=>
        {
            try{using var store=ControlDStore.OpenExisting();return store?.Counts(null,from,to);}
            catch(Exception error)when(error is Microsoft.Data.Sqlite.SqliteException or System.IO.IOException){return null;}
        }).ContinueWith(task=>
        {
            var counts=task.Result;int total=counts?.Sum()??0;
            controldCardValue.Text=counts==null?"—":total==0?"0%":$"{100.0*counts[0]/total:0.#}%";
            controldCardText.Text=counts==null?"Collecting…":$"{total:N0} questions in 24 hours · blocked";
            if(counts==null)ShowWidgetBar(controldCardBar);
            else ShowWidgetBar(controldCardBar,("allowed",counts[1],"NetworkAllowed"),("blocked",counts[0],"RiskHigh"),("redirected",counts[2],"Accent"));
            controldCard.ToolTip=counts==null?"Control D: nothing collected yet":$"Control D, last 24 hours: {counts[1]:N0} allowed, {counts[0]:N0} blocked, {counts[2]:N0} redirected"+(counts[3]>0?$", {counts[3]:N0} failed":"");
        },TaskScheduler.FromCurrentSynchronizationContext());
    }

    static (string Text,string Tone) ControlDDecisionName(int action)=>ControlDStore.Class(action) switch
    {
        0=>("Blocked","RiskHigh"),1=>("Allowed","NetworkAllowed"),2=>("Redirected","Accent"),_=>("Failed","Muted"),
    };

    // CTRLD-04: the reason, from the log's trigger and its value.
    internal static string ControlDReason(string trigger,string value,int action)
    {
        string Named(string text)=>string.IsNullOrEmpty(text)?"":char.ToUpperInvariant(text[0])+text[1..].Replace('_',' ');
        string t=(trigger??"").Trim().ToLowerInvariant();
        return t switch
        {
            "filter" or "filters"=>value is {Length:>0}?"Filter: "+Named(value):"Filter",
            "service" or "services"=>value is {Length:>0}?"Service: "+Named(value):"Service",
            "custom" or "rule" or "custom_rule" or "customrule"=>value is {Length:>0}?"Custom rule: "+value:"Custom rule",
            "rebind" or "rebind_protection" or "rebindprotection"=>"Rebind protection",
            "default" or "" =>action==-1?"Request failed":"Profile default",
            _=>Named(t)+(value is {Length:>0}?": "+value:""),
        };
    }

    // CTRLD-04, CTRLD-05: the stored decisions over the range, with the apps the network monitor saw
    // using each name.
    void LoadControlD()
    {
        if(disposed||selected!=Network||networkTab!=3)return;
        controldCancel?.Cancel();var cancel=controldCancel=new CancellationTokenSource();
        controldLoad=LoadControlDAsync(cancel.Token);
    }

    async Task LoadControlDAsync(CancellationToken cancel)
    {
        var account=ControlDCollector.CachedAccount();
        controldShowing=true;
        try
        {
            ControlDEndpoint[] endpoints=account?.Endpoints??[];var previous=(controldEndpoint.SelectedItem as ControlDEndpoint)?.Id;
            if(!(controldEndpoint.ItemsSource is ControlDEndpoint[] shown&&shown.SequenceEqual(endpoints)))controldEndpoint.ItemsSource=endpoints;
            controldEndpoint.SelectedItem=endpoints.FirstOrDefault(e=>e.Id==previous)??endpoints.FirstOrDefault(e=>e.Id==ControlDCollector.MainEndpoint(account))??endpoints.FirstOrDefault();
            // A picker with one entry says nothing; it hides.
            ((FrameworkElement)controldEndpoint.Parent).Visibility=endpoints.Length>1?Visibility.Visible:Visibility.Collapsed;
        }
        finally{controldShowing=false;}
        string endpoint=(controldEndpoint.SelectedItem as ControlDEndpoint)?.Id;
        var span=controldRange.SelectedIndex switch{0=>TimeSpan.FromMinutes(5),2=>TimeSpan.FromHours(24),3=>TimeSpan.FromDays(7),_=>TimeSpan.FromHours(1)};
        var now=DateTimeOffset.UtcNow;long to=now.ToUnixTimeMilliseconds()+1000,from=(now-span).ToUnixTimeMilliseconds();
        var (decisions,gaps)=await Task.Run(()=>
        {
            try
            {
                using var store=ControlDStore.OpenExisting();
                if(store==null)return(Array.Empty<ControlDDecision>(),Array.Empty<(long,long)>());
                return(store.Decisions(endpoint,from,to,ControlDListLimit+1),store.Gaps(endpoint,from/1000,to/1000));
            }
            catch(Exception error)when(error is Microsoft.Data.Sqlite.SqliteException or System.IO.IOException){return(Array.Empty<ControlDDecision>(),Array.Empty<(long,long)>());}
        },cancel);
        if(cancel.IsCancellationRequested||disposed)return;
        // CTRLD-05: the network monitor's hosts over the same range name the apps per DNS name.
        var apps=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);bool monitor=true;
        if(decisions.Length>0)
        {
            try
            {
                NetworkHostRow[] hosts=await networkClient.RequestAsync("hosts",new{start=from/1000,end=to/1000,limit=1000},cancel) is {} answer?NetworkHostRow.Parse(answer):[];
                var ids=hosts.SelectMany(h=>h.Apps).Distinct().ToArray();var names=new Dictionary<long,string>();
                if(ids.Length>0&&await networkClient.RequestAsync("apps",new{ids},cancel) is {} found&&found.TryGetProperty("apps",out var list)&&list.ValueKind==JsonValueKind.Array)
                    foreach(var a in list.EnumerateArray())names[NetworkTraffic.Long(a,"id")]=a.TryGetProperty("name",out var name)&&name.ValueKind==JsonValueKind.String?name.GetString():null;
                foreach(var group in hosts.Where(h=>!string.IsNullOrEmpty(h.Host)&&h.Apps.Length>0).GroupBy(h=>h.Host.TrimEnd('.'),StringComparer.OrdinalIgnoreCase))
                    apps[group.Key]=string.Join(", ",group.SelectMany(h=>h.Apps).Distinct().Select(id=>names.GetValueOrDefault(id)??$"App {id}").Distinct());
            }
            catch(OperationCanceledException){return;}
            catch(Exception error)when(error is InvalidOperationException or System.IO.IOException){monitor=false;}
        }
        if(cancel.IsCancellationRequested||disposed)return;
        controldCapped=decisions.Length>ControlDListLimit;
        controldRows=decisions.Take(ControlDListLimit).Select(d=>
        {
            var (text,tone)=ControlDDecisionName(d.Action);
            return new ControlDRow{At=d.At,Time=DateTimeOffset.FromUnixTimeMilliseconds(d.At).ToLocalTime().ToString(span.TotalHours>24?"ddd HH:mm:ss":"HH:mm:ss",CultureInfo.CurrentCulture),
                Domain=d.Domain,Type=d.Type,Decision=text,DecisionTone=tone,DecisionBrush=TryFindResource(tone) as Brush,Class=ControlDStore.Class(d.Action),
                Reason=ControlDReason(d.Trigger,d.Value,d.Action),App=apps.GetValueOrDefault(d.Domain)??(monitor?"Not seen by the network monitor":"Network monitor not answering"),
                Country=d.Country,Answers=(d.Answers??"").Replace(";",", "),Endpoint=d.Endpoint};
        }).ToArray();
        controldGaps=gaps;
        controldChartRange=(from,to);
        ShowControlD();
    }
    (long From,long To) controldChartRange;

    // Filters the loaded decisions by the pill and the search, fills the list and the graph (whose slots
    // add up to the list) and the status line.
    void ShowControlD()
    {
        string search=controldSearch.Text.Trim();
        var shown=controldRows.Where(r=>controldDecision==0||r.Class==(controldDecision switch{1=>0,2=>1,_=>2}))
            .Where(r=>search.Length==0||r.Domain.Contains(search,StringComparison.OrdinalIgnoreCase)||r.Reason.Contains(search,StringComparison.OrdinalIgnoreCase)||r.App.Contains(search,StringComparison.OrdinalIgnoreCase)).ToArray();
        controldList.ItemsSource=shown;
        const int count=60;var slots=new int[count,4];var (from,to)=controldChartRange;
        if(to>from)foreach(var row in shown)
        {
            int slot=(int)Math.Clamp((row.At-from)*count/(to-from),0,count-1);
            int c=row.Class;slots[slot,c]++;
        }
        controldChart.Slots=slots;
        var state=ControlDCollector.State();var pills=new List<MaintenanceStatusBar.Pill>();
        pills.Add(new($"{shown.Length:N0} decision{(shown.Length==1?"":"s")}"+(controldCapped?$" (newest {ControlDListLimit:N0})":""),"Accent"));
        if(state.Collected is {} collected)pills.Add(new("Collected "+collected.ToLocalTime().ToString("HH:mm",CultureInfo.CurrentCulture),"Muted"));
        else pills.Add(new("Not collected yet","Muted"));
        if(state.Error!=null)pills.Add(new(state.Error+(state.Retry is {} retry&&retry>DateTimeOffset.UtcNow?" · retries at "+retry.ToLocalTime().ToString("HH:mm",CultureInfo.CurrentCulture):""),"RiskHigh"));
        if(state.Pending>0)pills.Add(new($"{state.Pending:N0} windows still to read","Muted"));
        string note="";
        if(controldGaps.Length>0)
        {
            pills.Add(new(controldGaps.Length==1?"1 gap":$"{controldGaps.Length:N0} gaps","TransferWarn"));
            note="Over 1,000 decisions in one second, not all kept: "+string.Join(", ",controldGaps.Take(5).Select(g=>DateTimeOffset.FromUnixTimeSeconds(g.Start).ToLocalTime().ToString("HH:mm:ss",CultureInfo.CurrentCulture)))+(controldGaps.Length>5?", …":"");
        }
        controldBar.Show(new($"Control D: {shown.Length:N0} decisions"+(state.Error!=null?" · "+state.Error:""),pills.ToArray(),note));
    }
}
