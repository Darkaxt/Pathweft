using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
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
    public int Class{get;init;}
    public string Reason{get;init;}
    public string App{get;init;}
    public string Country{get;init;}
    public string Answers{get;init;}
    public string Endpoint{get;init;}
    // CTRLD-10: the endpoint's name, shown in the Device column of the All devices view.
    public string Device{get;init;}="";
    // Repeats of the same question with the same decision within a minute are one row (CTRLD-04).
    public int Count{get;init;}=1;
    public string Repeat=>Count>1?"×"+Count.ToString("N0",CultureInfo.CurrentCulture):"";
    public Visibility TypeShown=>string.IsNullOrEmpty(Type)?Visibility.Collapsed:Visibility.Visible;
    public Visibility RepeatShown=>Count>1?Visibility.Visible:Visibility.Collapsed;
    // CTRLD-09: the decision as Protect's pill: its tag picks the tint, a click opens Allow / Block / Edit rule….
    public string DecisionState=>Class switch{0=>"blocked",1=>"allowed",2=>"redirected",_=>"failed"};
    public string DecisionName=>$"{Domain}: {Decision}";
    public string DecisionTip=>$"{Decision}: {Reason}. Click for Allow, Block or Edit rule.";
}

// CTRLD-04: Control D's decisions over the range, stacked per slot in the decision colors.
internal sealed class ControlDChart : FrameworkElement
{
    internal static readonly string[] Tones={"RiskHigh","NetworkAllowed","Accent","Muted"};
    const double AxisHeight=20;
    int[,] slots=new int[0,4];
    internal int[,] Slots{get=>slots;set{slots=value;InvalidateVisual();}}
    // The range in Unix milliseconds, for the time axis under the bars, as in the Traffic Monitor's graph.
    internal (long From,long To) Range{get;set;}
    internal int TopShown{get;private set;}
    static readonly long[] Steps={60,300,600,900,1800,3600,7200,10800,21600,43200,86400};
    protected override void OnRender(DrawingContext context)
    {
        double width=ActualWidth,height=ActualHeight-AxisHeight;int count=slots.GetLength(0);
        var axis=TryFindResource("Palette.14FFFFFF") as Brush??Brushes.Gray;var muted=TryFindResource("Muted") as Brush??Brushes.Gray;
        context.DrawRectangle(axis,null,new Rect(0,height-1,width,1));
        if(width<=0||height<=12)return;
        var typeface=new Typeface(TextElement.GetFontFamily(this),FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);double dip=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string text)=>new(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,typeface,11,muted,dip);
        var (from,to)=Range;
        if(to>from)
        {
            long span=(to-from)/1000;long step=Steps.FirstOrDefault(s=>span/s<=10,Steps[^1]);
            long offset=(long)TimeZoneInfo.Local.GetUtcOffset(DateTimeOffset.FromUnixTimeMilliseconds(from)).TotalSeconds;
            long first=((from/1000+offset)/step+1)*step-offset;
            for(long t=first;t*1000<to;t+=step)
            {
                double x=(t*1000.0-from)*width/(to-from);
                var local=DateTimeOffset.FromUnixTimeSeconds(t).ToLocalTime();
                var label=Text(step>=86400?local.ToString("ddd d",CultureInfo.CurrentCulture):local.ToString("HH:mm",CultureInfo.CurrentCulture));
                double left=Math.Clamp(x-label.Width/2,0,Math.Max(0,width-label.Width));
                context.DrawRectangle(axis,null,new Rect(x,height-1,1,4));
                context.DrawText(label,new Point(left,height+4));
            }
        }
        int max=0;
        for(int i=0;i<count;i++){int sum=0;for(int c=0;c<4;c++)sum+=slots[i,c];max=Math.Max(max,sum);}
        TopShown=max;
        if(count==0||max==0)return;
        // The top of the scale at the top-left, as the Traffic Monitor shows its ceiling.
        var top=Text(max.ToString("N0",CultureInfo.CurrentCulture)+(max==1?" question":" questions"));
        double plot=height-top.Height-6;
        context.DrawRectangle(axis,null,new Rect(0,height-1-plot,width,1));
        context.DrawText(top,new Point(0,0));
        double step2=width/count,bar=Math.Max(1,step2-2);
        var brushes=Tones.Select(t=>TryFindResource(t) as Brush??Brushes.Gray).ToArray();
        for(int i=0;i<count;i++)
        {
            double y=height-1;
            foreach(int c in new[]{1,2,3,0})
            {
                if(slots[i,c]==0)continue;
                double h=plot*slots[i,c]/max;y-=h;
                context.DrawRectangle(brushes[c],null,new Rect(i*step2+1,y,bar,h));
            }
        }
    }
}

internal sealed partial class PerformancePanel
{
    Button controldCard;
    readonly TextBlock controldCardValue=new(),controldCardText=new();
    readonly Grid controldCardBar=new(){Height=6,VerticalAlignment=VerticalAlignment.Center};
    readonly Grid controldPage=new(){Margin=new(0,6,0,0)};
    readonly ComboBox controldRange=new(){MinWidth=120,MinHeight=32},controldEndpoint=new(){MinWidth=180,MinHeight=32,DisplayMemberPath="Name"};
    readonly TextBox controldSearch=new(){Width=220,MinHeight=32};
    readonly Button controldFollow=new();
    readonly Button[] controldPills=[new(),new(),new(),new()];
    readonly TextBlock controldStatus=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,0)};
    MaintenanceStatusBar controldBar;
    readonly ControlDChart controldChart=new(){Height=150,Margin=new(0,0,0,6)};
    readonly ListView controldList=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    // CTRLD-10: the picker's first entry with more than one endpoint, and the column it adds.
    static readonly ControlDEndpoint ControlDAllDevices=new(null,"All devices");
    GridViewColumn controldDeviceColumn;
    int controldDecision;bool controldFollowOn=true,controldShowing;
    Task controldChange=Task.CompletedTask;(string Text,string Tone,string Note) controldChangeResult;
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
    internal bool ControlDEndpointShownForVerification=>controldEndpoint.Visibility==Visibility.Visible;
    internal string[] ControlDEndpointsForVerification=>(controldEndpoint.ItemsSource as ControlDEndpoint[]??[]).Select(e=>e.Name).ToArray();
    internal void ControlDEndpointForVerification(int index)=>controldEndpoint.SelectedIndex=index;
    internal bool ControlDFollowForVerification=>controldFollowOn;
    internal void ControlDPauseForVerification()=>controldFollow.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal int ControlDChartTopForVerification=>controldChart.TopShown;
    internal (long,long) ControlDChartRangeForVerification=>controldChart.Range;
    internal int[] ControlDRowsOrderForVerification=>[Grid.GetRow((UIElement)controldChart.Parent),Grid.GetRow(controldBar.Root),Grid.GetRow(controldList)];
    // what the closed picker draws: the text inside the SelectionText presenter, which sits in the toggle button's own template
    internal string ControlDEndpointTextForVerification=>Named(controldEndpoint,"SelectionText") is DependencyObject shown?ShownText(shown):"(no SelectionText presenter)";
    static DependencyObject Named(DependencyObject node,string name){if(node is FrameworkElement element&&element.Name==name)return node;for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)if(Named(System.Windows.Media.VisualTreeHelper.GetChild(node,i),name) is {} found)return found;return null;}
    static string ShownText(DependencyObject node){if(node is TextBlock text)return text.Text;for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)if(ShownText(System.Windows.Media.VisualTreeHelper.GetChild(node,i)) is {} found)return found;return null;}
    internal void ShowControlDCardForVerification()=>ShowControlDCard();
    internal (string Header,bool Enabled,bool Checked)[] ControlDMenuForVerification(ControlDRow row)=>ControlDMenu(row).Select(i=>(i.Header as string,i.IsEnabled,i.IsChecked)).ToArray();
    internal string[] ControlDColumnsForVerification=>((GridView)controldList.View).Columns.Select(c=>c.Header as string??"").ToArray();
    internal Task ControlDChangeForVerification(ControlDRow row,string kind)=>controldChange=ChangeControlDAsync(row,kind);
    internal (string Text,string Tone,string Note) ControlDChangeResultForVerification=>controldChangeResult;
#endif

    void BuildControlD()
    {
        foreach(var height in new[]{GridLength.Auto,GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star)})controldPage.RowDefinitions.Add(new(){Height=height});
        // CTRLD-04: the Traffic Monitor's and the CPU page's bar, without captions: the search at the left,
        // the decision pill in the middle, the endpoint and the range at the right.
        var bar=new Grid();controldPage.Children.Add(bar);
        bar.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});bar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});bar.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        controldSearch.SetResourceReference(StyleProperty,"PerformanceFilter");controldSearch.Tag="Search domain, reason, app or device";controldSearch.Margin=new Thickness(0,0,8,6);
        controldSearch.HorizontalAlignment=HorizontalAlignment.Left;controldSearch.VerticalAlignment=VerticalAlignment.Top;
        AutomationProperties.SetName(controldSearch,"Search Control D decisions");controldSearch.ToolTip="Search domain, reason, app or device";controldSearch.TextChanged+=(_,_)=>ShowControlD();
        bar.Children.Add(controldSearch);
        for(int i=0;i<controldPills.Length;i++)
        {
            int index=i;NetworkSegment(controldPills[i],i switch{1=>"\uE8F8",2=>"\uE73E",3=>"\uE8AB",_=>"\uE71D"},ControlDDecisions[i],ControlDDecisions[i]+" decisions");
            controldPills[i].Click+=(_,_)=>{controldDecision=index;MarkControlDPills();ShowControlD();};
        }
        var pill=NetworkPill(controldPills);pill.Margin=new Thickness(8,0,8,6);pill.VerticalAlignment=VerticalAlignment.Top;Grid.SetColumn(pill,1);bar.Children.Add(pill);MarkControlDPills();
        var right=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top};Grid.SetColumn(right,2);bar.Children.Add(right);
        controldEndpoint.DisplayMemberPath=nameof(ControlDEndpoint.Name);controldEndpoint.Margin=new Thickness(6,0,0,6);
        controldEndpoint.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(controldEndpoint,"Control D endpoint");controldEndpoint.ToolTip="Control D endpoint: one device, or All devices";
        controldEndpoint.SelectionChanged+=(_,_)=>{if(!controldShowing)LoadControlD();};
        right.Children.Add(controldEndpoint);
        controldRange.ItemsSource=NetworkRanges.Take(4).ToArray();controldRange.SelectedIndex=1;controldRange.Margin=new Thickness(6,0,0,6);
        controldRange.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(controldRange,"Control D range");controldRange.ToolTip="Control D time range";
        controldRange.SelectionChanged+=(_,_)=>LoadControlD();
        right.Children.Add(controldRange);
        // The graph, with Pause at its top-right as on the Traffic Monitor's graph.
        var chartHost=new Grid{Margin=new(0,4,0,0)};Grid.SetRow(chartHost,1);controldPage.Children.Add(chartHost);
        AutomationProperties.SetName(controldChart,"Control D decisions over the range");chartHost.Children.Add(controldChart);
        NetworkToggle(controldFollow,"\uE769","Pause: keep the list as it is while Pathweft collects more");controldFollow.FontFamily=new("Segoe Fluent Icons");
        controldFollow.Width=controldFollow.MinWidth=28;controldFollow.MinHeight=24;controldFollow.Padding=new Thickness(0);
        controldFollow.HorizontalAlignment=HorizontalAlignment.Right;controldFollow.VerticalAlignment=VerticalAlignment.Top;
        controldFollow.Click+=(_,_)=>{controldFollowOn=!controldFollowOn;MarkControlDFollow();if(controldFollowOn)LoadControlD();};
        chartHost.Children.Add(controldFollow);MarkControlDFollow();
        // The chips between the graph and the list, as on the CPU page.
        var hideEmpty=new Style(typeof(TextBlock));var empty=new Trigger{Property=TextBlock.TextProperty,Value=""};empty.Setters.Add(new Setter(VisibilityProperty,Visibility.Collapsed));hideEmpty.Triggers.Add(empty);
        controldStatus.Style=hideEmpty;controldStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        controldBar=new(controldStatus,(text,tone)=>PerformanceDetailBar.Chip(text,tone));controldBar.Root.Margin=new Thickness(0,0,0,6);Grid.SetRow(controldBar.Root,2);controldPage.Children.Add(controldBar.Root);
        controldList.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(controldList,"Control D decisions");
        VirtualizingPanel.SetIsVirtualizing(controldList,true);VirtualizingPanel.SetVirtualizationMode(controldList,VirtualizationMode.Recycling);ScrollViewer.SetCanContentScroll(controldList,true);
        var item=new Style(typeof(ListViewItem)){BasedOn=Application.Current?.TryFindResource(typeof(ListViewItem)) as Style};
        item.Setters.Add(new Setter(AutomationProperties.NameProperty,new MultiBinding{StringFormat="{0}, {1}, {2}, {3}, {4}",Bindings={new Binding("Time"),new Binding("Domain"),new Binding("Decision"),new Binding("Reason"),new Binding("App")}}));
        controldList.ItemContainerStyle=item;
        var view=new GridView{AllowsColumnReorder=false};
        view.Columns.Add(new GridViewColumn{Header="Time",DisplayMemberBinding=new Binding("Time"),Width=140});
        controldDeviceColumn=new GridViewColumn{Header="Device",CellTemplate=TextCell("Device"),Width=140};
        view.Columns.Add(new GridViewColumn{Header="Domain",CellTemplate=ControlDDomainCell(),Width=280});
        view.Columns.Add(new GridViewColumn{Header="Decision",CellTemplate=ControlDDecisionCell(),Width=124});
        view.Columns.Add(new GridViewColumn{Header="Reason",CellTemplate=TextCell("Reason"),Width=200});
        view.Columns.Add(new GridViewColumn{Header="App",CellTemplate=TextCell("App"),Width=200});
        view.Columns.Add(new GridViewColumn{Header="Country",DisplayMemberBinding=new Binding("Country"),Width=70});
        view.Columns.Add(new GridViewColumn{Header="Answers",CellTemplate=TextCell("Answers"),Width=220});
        controldList.View=view;Grid.SetRow(controldList,3);controldPage.Children.Add(controldList);
        // CTRLD-07, CTRLD-09: Allow, Block, Edit rule and Remove rule from a row: the decision's pill, or a right-click.
        controldList.ContextMenu=new ContextMenu();
        controldList.ContextMenuOpening+=(_,e)=>
        {
            var item=ItemsControl.ContainerFromElement(controldList,e.OriginalSource as DependencyObject) as ListViewItem;
            if(item?.DataContext is not ControlDRow row){e.Handled=true;return;}
            controldList.ContextMenu.Items.Clear();
            foreach(var menuItem in ControlDMenu(row))controldList.ContextMenu.Items.Add(menuItem);
        };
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
        var repeat=new FrameworkElementFactory(typeof(TextBlock));repeat.SetBinding(TextBlock.TextProperty,new Binding("Repeat"));repeat.SetBinding(UIElement.VisibilityProperty,new Binding("RepeatShown"));
        repeat.SetValue(TextBlock.FontSizeProperty,10d);repeat.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);repeat.SetValue(FrameworkElement.MarginProperty,new Thickness(6,0,0,0));
        repeat.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);repeat.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
        repeat.SetValue(FrameworkElement.ToolTipProperty,"Asked this many times within the minute, with the same decision");
        row.AppendChild(domain);row.AppendChild(type);row.AppendChild(repeat);
        return new DataTemplate{VisualTree=row};
    }

    // CTRLD-09 (owner: "why don't you use a logic like" Protect's pill): the decision as Protect's In/Out pill,
    // tinted Blocked red, Allowed green, Redirected accent; a click opens the row's change menu.
    DataTemplate ControlDDecisionCell()
    {
        var button=new FrameworkElementFactory(typeof(Button));
        button.SetValue(StyleProperty,PillStyle(false));button.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);
        button.SetBinding(ContentControl.ContentProperty,new Binding("Decision"));button.SetBinding(FrameworkElement.TagProperty,new Binding("DecisionState"));
        button.SetBinding(FrameworkElement.ToolTipProperty,new Binding("DecisionTip"));button.SetBinding(AutomationProperties.NameProperty,new Binding("DecisionName"));
        button.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,new RoutedEventHandler((sender,_)=>
        {
            if(sender is not FrameworkElement pill||pill.DataContext is not ControlDRow row)return;
            var menu=new ContextMenu{PlacementTarget=pill,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            foreach(var menuItem in ControlDMenu(row))menu.Items.Add(menuItem);
            menu.IsOpen=true;
        }));
        return new DataTemplate{VisualTree=button};
    }

    // CTRLD-07, CTRLD-09: the change menu for a row, as Protect's pill menu: Allow and Block with the decision checked,
    // applied at once; Edit rule… opens the review; Remove rule when a custom or folder rule decided. After Control D
    // refused a change with the saved token, every item says a Write token is needed until another token is saved.
    MenuItem[] ControlDMenu(ControlDRow row)
    {
        bool writeNeeded=ControlDChanges.WriteNeeded(),valid=ControlDApi.ValidHost(row.Domain);
        var items=new List<MenuItem>();
        if(writeNeeded)items.Add(new MenuItem{Header="Write token needed: save one in Settings › Services › Control D",IsEnabled=false});
        void Add(string header,string kind,string tip,bool isChecked=false)
        {
            var item=new MenuItem{Header=header,IsChecked=isChecked,IsEnabled=!writeNeeded&&valid&&controldChange.IsCompleted,ToolTip=writeNeeded?"Write token needed: "+tip:tip};
            AutomationProperties.SetName(item,header);item.Click+=(_,_)=>controldChange=ChangeControlDAsync(row,kind);items.Add(item);
        }
        Add("Allow","allow",$"Allow (bypass) {row.Domain} for the endpoint's profile with a custom rule",row.Class==1);
        Add("Block","block",$"Block {row.Domain} for the endpoint's profile with a custom rule",row.Class==0);
        Add("Edit rule…","edit","Review the domain's rule: block or allow, on or off, folder and comment");
        if(row.Reason.StartsWith("Custom rule",StringComparison.Ordinal)||row.Reason.StartsWith("Folder rule",StringComparison.Ordinal))
            Add("Remove rule","remove",$"Remove the custom rule for {row.Domain} from the profile");
        return items.ToArray();
    }

    // CTRLD-07, CTRLD-09: read the profile again; Allow, Block and Remove apply at once, as Protect's pill does (the
    // menu click is the choice), Edit rule… opens the review. The outcome read back is a pill in the status line.
    async Task ChangeControlDAsync(ControlDRow row,string kind)
    {
        ControlDReview review;
        controldChangeResult=(kind=="edit"?"Reading the profile for the review…":"Changing the rule…","Muted",$"{row.Domain}: reading Control D's profile");ShowControlD();
        try{review=await ControlDChanges.Review(row.Endpoint,row.Domain,CancellationToken.None);}
        catch(ControlDException error){controldChangeResult=(kind=="edit"?"Review not possible":"Not applied","RiskHigh",$"{row.Domain}: {error.Message}");ShowControlD();return;}
        ControlDChanges.Outcome outcome;
        if(kind=="edit")outcome=await ControlDChangeWindow.Ask(Window.GetWindow(this),review,kind);
        else
        {
            var current=review.Current;var wanted=ControlDChanges.Wanted(review,kind);
            if(current is {Do:2 or 3})outcome=new("Not applied","This rule spoofs or redirects; Pathweft changes only Block and Allow rules. Change it in Control D.",current);
            else if(kind=="remove"?current==null:wanted==current)outcome=new("Nothing to change",kind=="remove"?"The profile has no rule for this domain.":$"The rule is already {ControlDChanges.State(current).Text.ToLowerInvariant()}.",current);
            else outcome=await ControlDChanges.Apply(review,wanted,kind=="remove",CancellationToken.None);
        }
        controldChangeResult=outcome==null?default:(outcome.State,outcome.Tone,$"{review.Host}: {outcome.Detail}");
        ShowControlD();
    }

    void MarkControlDPills()
    {
        for(int i=0;i<controldPills.Length;i++){controldPills[i].Tag=i==controldDecision?"on":null;AutomationProperties.SetItemStatus(controldPills[i],i==controldDecision?"Selected":"");}
    }
    void MarkControlDFollow()
    {
        controldFollow.Tag=controldFollowOn?null:"on";controldFollow.Content=controldFollowOn?"\uE769":"\uE768";
        string name=controldFollowOn?"Pause: keep the list as it is while Pathweft collects more":"Resume: newest first, refreshed as Pathweft collects more";
        AutomationProperties.SetName(controldFollow,name);controldFollow.ToolTip=name;AutomationProperties.SetItemStatus(controldFollow,controldFollowOn?"Following":"Paused");
    }

    static bool ControlDShown=>Settings.ControlD&&ControlDApi.HasToken;

    // CTRLD-02: the widget shows while Control D is on and a token is saved, left of Network Scanner; the strip then
    // has four columns, and the Control D widget keeps its gap to Network Scanner.
    void ShowControlDCard()
    {
        if(controldCard==null)return;
        bool shown=ControlDShown;
        controldCard.Visibility=shown?Visibility.Visible:Visibility.Collapsed;
        networkCards.Columns=shown?4:3;
        controldCard.Margin=new Thickness(0,0,shown?widgetGap:0,0);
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
        controldCardLoad=Task.Run<(int[] Counts,int Catching)>(()=>
        {
            try{using var store=ControlDStore.OpenExisting();return store==null?((int[])null,0):(store.Counts(null,from,to),store.PendingSince(from/1000));}
            catch(Exception error)when(error is Microsoft.Data.Sqlite.SqliteException or System.IO.IOException){return((int[])null,0);}
        }).ContinueWith(task=>
        {
            var (counts,catching)=task.Result;int total=counts?.Sum()??0;
            controldCardValue.Text=counts==null?"—":total==0?"0%":$"{100.0*counts[0]/total:0.#}%";
            // While older windows of the last 24 hours are still to read, the figures cover only what is in.
            controldCardText.Text=counts==null?"Collecting…":catching>0?$"{counts[0]:N0} of {total:N0} blocked so far · still reading the last 24 hours"
                :$"{counts[0]:N0} of {total:N0} questions blocked in 24 hours";
            if(counts==null)ShowWidgetBar(controldCardBar);
            else ShowWidgetBar(controldCardBar,("allowed",counts[1],"NetworkAllowed"),("blocked",counts[0],"RiskHigh"),("redirected",counts[2],"Accent"));
            controldCard.ToolTip=counts==null?"Control D: nothing collected yet":$"Control D, all devices, last 24 hours: {counts[1]:N0} allowed, {counts[0]:N0} blocked, {counts[2]:N0} redirected"+(counts[3]>0?$", {counts[3]:N0} failed":"");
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
            // A rule inside one of the profile's rule folders ("group rule" in Control D's log).
            "grule" or "group_rule" or "grouprule"=>value is {Length:>0}?"Folder rule: "+value:"Folder rule",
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
            ControlDEndpoint[] endpoints=account?.Endpoints??[];var previous=controldEndpoint.SelectedItem as ControlDEndpoint;
            // CTRLD-10: with more than one endpoint, All devices comes first and is the default.
            ControlDEndpoint[] choices=endpoints.Length>1?[ControlDAllDevices,..endpoints]:endpoints;
            if(!(controldEndpoint.ItemsSource is ControlDEndpoint[] shown&&shown.SequenceEqual(choices)))controldEndpoint.ItemsSource=choices;
            controldEndpoint.SelectedItem=choices.FirstOrDefault(e=>previous!=null&&e.Id==previous.Id)??choices.FirstOrDefault();
            // A picker with one entry says nothing; it hides.
            controldEndpoint.Visibility=endpoints.Length>1?Visibility.Visible:Visibility.Collapsed;
        }
        finally{controldShowing=false;}
        string endpoint=(controldEndpoint.SelectedItem as ControlDEndpoint)?.Id;
        var devices=(account?.Endpoints??[]).ToDictionary(e=>e.Id,e=>e.Name);string main=ControlDCollector.MainEndpoint(account);
        bool allDevices=endpoint==null&&devices.Count>1;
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
        // The same question with the same decision and reason within a minute is one row with its count and
        // record types (A and AAAA are usually asked together); the newest time shows.
        controldRows=ControlDGroups(decisions.Take(ControlDListLimit)).Select(g=>
        {
            var d=g.Items[0];var (text,_)=ControlDDecisionName(d.Action);
            static IEnumerable<string> Parts(string text)=>(text??"").Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            return new ControlDRow{At=d.At,Time=DateTimeOffset.FromUnixTimeMilliseconds(d.At).ToLocalTime().ToString(span.TotalHours>24?"ddd HH:mm:ss":"HH:mm:ss",CultureInfo.CurrentCulture),
                Domain=d.Domain,Type=string.Join(" ",g.Items.Select(x=>x.Type).Where(t=>!string.IsNullOrEmpty(t)).Distinct().OrderBy(t=>t.Length).ThenBy(t=>t,StringComparer.Ordinal)),
                Decision=text,Class=g.Class,Reason=g.Reason,
                // CTRLD-10: the network monitor sees only this PC, the main endpoint; another device's questions name no app.
                App=main!=null&&d.Endpoint!=main?"Another device":apps.GetValueOrDefault(d.Domain)??(monitor?"Not seen by the network monitor":"Network monitor not answering"),
                Device=d.Endpoint==null?"":devices.GetValueOrDefault(d.Endpoint)??d.Endpoint,
                Country=g.Items.Select(x=>x.Country).FirstOrDefault(c=>!string.IsNullOrEmpty(c))??"",Answers=string.Join(", ",g.Items.SelectMany(x=>Parts(x.Answers)).Select(a=>a.TrimEnd('.')).Distinct()),
                Endpoint=d.Endpoint,Count=g.Items.Count};
        }).ToArray();
        controldGaps=gaps;
        controldChartRange=(from,to);
        // CTRLD-10: the Device column only while All devices is picked.
        var columns=((GridView)controldList.View).Columns;
        if(allDevices&&!columns.Contains(controldDeviceColumn))columns.Insert(1,controldDeviceColumn);
        else if(!allDevices)columns.Remove(controldDeviceColumn);
        ShowControlD();
    }
    (long From,long To) controldChartRange;

    // CTRLD-04: decisions (newest first) for the same domain, endpoint, decision and reason join one row
    // while they are within 60 seconds of that row's newest question.
    sealed record ControlDGroup(int Class,string Reason,List<ControlDDecision> Items);
    static List<ControlDGroup> ControlDGroups(IEnumerable<ControlDDecision> decisions)
    {
        var groups=new List<ControlDGroup>();var open=new Dictionary<(string,string,int,string),ControlDGroup>();
        foreach(var d in decisions)
        {
            int c=ControlDStore.Class(d.Action);string reason=ControlDReason(d.Trigger,d.Value,d.Action);var key=(d.Endpoint,d.Domain,c,reason);
            if(open.TryGetValue(key,out var group)&&group.Items[0].At-d.At<60_000){group.Items.Add(d);continue;}
            open[key]=group=new(c,reason,[d]);groups.Add(group);
        }
        return groups;
    }

    // Filters the loaded decisions by the pill and the search, fills the list and the graph (whose slots
    // add up to the list) and the status line.
    void ShowControlD()
    {
        string search=controldSearch.Text.Trim();
        var shown=controldRows.Where(r=>controldDecision==0||r.Class==(controldDecision switch{1=>0,2=>1,_=>2}))
            .Where(r=>search.Length==0||r.Domain.Contains(search,StringComparison.OrdinalIgnoreCase)||r.Reason.Contains(search,StringComparison.OrdinalIgnoreCase)||r.App.Contains(search,StringComparison.OrdinalIgnoreCase)||r.Device.Contains(search,StringComparison.OrdinalIgnoreCase)).ToArray();
        controldList.ItemsSource=shown;
        const int count=60;var slots=new int[count,4];var (from,to)=controldChartRange;
        if(to>from)foreach(var row in shown)
        {
            int slot=(int)Math.Clamp((row.At-from)*count/(to-from),0,count-1);
            int c=row.Class;slots[slot,c]+=row.Count;
        }
        controldChart.Range=(from,to);controldChart.Slots=slots;
        int questions=shown.Sum(r=>r.Count);
        var state=ControlDCollector.State();var pills=new List<MaintenanceStatusBar.Pill>();
        pills.Add(new($"{questions:N0} decision{(questions==1?"":"s")}"+(controldCapped?$" (newest {ControlDListLimit:N0})":""),"Accent"));
        if(state.Collected is {} collected)pills.Add(new("Collected "+collected.ToLocalTime().ToString("HH:mm",CultureInfo.CurrentCulture),"Muted"));
        else pills.Add(new("Not collected yet","Muted"));
        if(state.Error!=null)pills.Add(new(state.Error+(state.Retry is {} retry&&retry>DateTimeOffset.UtcNow?" · retries at "+retry.ToLocalTime().ToString("HH:mm",CultureInfo.CurrentCulture):""),"RiskHigh"));
        if(state.Pending>0)pills.Add(new($"{state.Pending:N0} windows still to read","Muted"));
        string note="";
        if(controldChangeResult.Text!=null){pills.Add(new(controldChangeResult.Text,controldChangeResult.Tone));note=controldChangeResult.Note;}
        if(controldGaps.Length>0)
        {
            pills.Add(new(controldGaps.Length==1?"1 gap":$"{controldGaps.Length:N0} gaps","TransferWarn"));
            note=(note.Length>0?note+" · ":"")+"Over 1,000 decisions in one second, not all kept: "+string.Join(", ",controldGaps.Take(5).Select(g=>DateTimeOffset.FromUnixTimeSeconds(g.Start).ToLocalTime().ToString("HH:mm:ss",CultureInfo.CurrentCulture)))+(controldGaps.Length>5?", …":"");
        }
        controldBar.Show(new($"Control D: {questions:N0} decisions"+(state.Error!=null?" · "+state.Error:""),pills.ToArray(),note));
    }
}
