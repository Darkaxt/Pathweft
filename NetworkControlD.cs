using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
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
    // CTRLD-13: the decision's details: the provider's trigger, the rule, filter or service and its category.
    public string Details{get;init;}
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
    public string DecisionTip=>Logged==null?$"{Decision}: {Reason}. Click for Allow, Block or Edit rule.":$"{Decision} now: {Reason}. {Logged}. Click for Allow, Block or Edit rule.";
    // CTRLD-09 (S207): the decision Control D logged when the question was asked, when the row shows a rule changed since.
    public string Logged{get;init;}
    public ControlDRow Original{get;init;}
    internal ControlDRow Now(int cls,string decision,string reason,string logged)=>new()
    {
        At=At,Time=Time,Domain=Domain,Type=Type,Decision=decision,Class=cls,Reason=reason,Details=Details,App=App,Country=Country,Answers=Answers,
        Endpoint=Endpoint,Device=Device,Count=Count,Logged=logged,Original=this,
    };
}

// CTRLD-04 (spec 1.180): Control D's decisions in the Traffic Monitor's graph style (NET-15, NET-54, NET-73): each
// decision's questions per slot as overlaid soft areas in the decision colors, the same grid lines and time axis.
// Hovering draws a dashed line with the slice's time and counts at the top centre, as the Traffic Monitor's ↓ and ↑,
// and the slice's top domains beside it. Dragging narrows the tab to a window; double-click, right-click or Escape
// returns to the whole range.
internal sealed class ControlDChart : FrameworkElement
{
    internal static readonly string[] Tones={"RiskHigh","NetworkAllowed","Accent","Muted"};
    static readonly string[] Names={"Blocked","Allowed","Redirected","Failed"};
    internal readonly record struct Top(string Domain,int Count,int Class);
    const double Head=26,Axis=18;
    int[,] slots=new int[0,4];Top[][] tops=[];
    int? hover;Point? pressed;double dragFrom,dragTo;
    internal int[,] Slots=>slots;
    // The shown range in Unix milliseconds: the picked range, or the window dragged on the graph.
    internal (long From,long To) Range{get;private set;}
    // The busiest decision's questions in one slot: the scale at the top left.
    internal int TopShown{get;private set;}
    internal bool Zoomed{get;set;}
    internal event Action<long,long> RangeSelected;
    internal event Action RangeCleared;
    internal ControlDChart(){Focusable=true;ClipToBounds=true;Cursor=Cursors.Cross;}
    internal void Set(int[,] values,Top[][] slotTops,long from,long to)
    {
        slots=values;tops=slotTops;Range=(from,to);hover=null;
        int max=0;for(int i=0;i<values.GetLength(0);i++)for(int c=0;c<4;c++)max=Math.Max(max,values[i,c]);
        TopShown=max;InvalidateVisual();
    }
    Rect Plot=>new(0,Head,Math.Max(0,ActualWidth),Math.Max(0,ActualHeight-Head-Axis));
    int Count=>slots.GetLength(0);
    double Fraction(double x)=>Math.Clamp(x/Math.Max(1,Plot.Width),0,1);
    int SlotAt(double x)=>Math.Clamp((int)(Fraction(x)*Count),0,Math.Max(0,Count-1));
    Brush Find(string key,Brush fallback)=>TryFindResource(key) as Brush??fallback;
    // The slice's time and its counts, each in its decision's color.
    (string When,(string Text,int Class)[] Parts) Readout(int slot)
    {
        var (from,to)=Range;long width=(to-from)/Math.Max(1,Count);
        var at=DateTimeOffset.FromUnixTimeMilliseconds(from+width*slot).ToLocalTime();
        string when=at.ToString(to-from>86_400_000?"ddd HH:mm":width<60_000?"HH:mm:ss":"HH:mm",CultureInfo.CurrentCulture);
        var parts=new[]{1,0,2,3}.Where(c=>c<3||slots[slot,c]>0).Select(c=>(Names[c]+" "+slots[slot,c].ToString("N0",CultureInfo.CurrentCulture),c)).ToArray();
        return(when,parts);
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        if(ActualWidth<120||ActualHeight<80)return;
        var plot=Plot;var (from,to)=Range;int count=Count;
        var muted=Find("Muted",Brushes.Gray);var ink=Find("Palette.E8EEF6",Brushes.White);
        var brushes=Tones.Select(t=>Find(t,Brushes.Gray)).ToArray();
        var grid=new Pen(NetworkChart.Tint(muted,0x2A),1);dc.DrawLine(grid,new(0,plot.Top),new(plot.Right,plot.Top));dc.DrawLine(grid,new(0,plot.Bottom),new(plot.Right,plot.Bottom));
        double TimeX(DateTimeOffset t)=>(t.ToUnixTimeMilliseconds()-from)*plot.Width/Math.Max(1,to-from);
        if(count==0||TopShown==0)
        {
            const string empty="No Control D decisions in this range";
            NetworkChart.DrawText(this,dc,empty,new(Math.Max(0,plot.Width/2-NetworkChart.MeasureText(this,empty,11)/2),plot.Top+plot.Height/2-8),muted);
            if(to>from)NetworkChart.Ticks(this,dc,DateTimeOffset.FromUnixTimeMilliseconds(from),DateTimeOffset.FromUnixTimeMilliseconds(to),TimeX,plot.Width,plot.Bottom,muted);
            return;
        }
        double max=TopShown*1.08,step=plot.Width/count;
        double Y(double v)=>plot.Bottom-Math.Clamp(v/max,0,1)*plot.Height;
        dc.PushClip(new RectangleGeometry(plot));
        // Failed at the back, then allowed (usually the most), redirected and blocked in front.
        foreach(int c in new[]{3,1,2,0})
        {
            var values=new float[count];bool any=false;
            for(int i=0;i<count;i++){values[i]=slots[i,c];any|=slots[i,c]>0;}
            if(any)dc.DrawGeometry(NetworkChart.Tint(brushes[c],c==1?(byte)0x78:c==3?(byte)0x50:(byte)0x8C),null,NetworkChart.Curve(values,k=>(k+0.5)*step,step,Y,plot.Bottom));
        }
        if(pressed!=null&&Math.Abs(dragTo-dragFrom)>0)
        {
            double l=Math.Min(dragFrom,dragTo)*plot.Width,r=Math.Max(dragFrom,dragTo)*plot.Width;
            dc.DrawRectangle(NetworkChart.Tint(ink,0x18),new Pen(NetworkChart.Tint(ink,0x60),1),new Rect(l,plot.Top,Math.Max(1,r-l),plot.Height));
        }
        dc.Pop();
        // The scale at the top left.
        NetworkChart.DrawText(this,dc,TopShown.ToString("N0",CultureInfo.CurrentCulture)+(TopShown==1?" question":" questions"),new(0,5),muted,11);
        if(hover is {} h&&h<count)
        {
            var (when,parts)=Readout(h);
            double ww=NetworkChart.MeasureText(this,when,11)+14;var widths=parts.Select(p=>NetworkChart.MeasureText(this,p.Text,12)+12).ToArray();
            double x0=Math.Max(0,plot.Width/2-(ww+widths.Sum())/2);
            NetworkChart.DrawText(this,dc,when,new(x0,5),ink,11);x0+=ww;
            for(int n=0;n<parts.Length;n++){NetworkChart.DrawText(this,dc,parts[n].Text,new(x0,4),brushes[parts[n].Class],12);x0+=widths[n];}
            double hx=(h+0.5)*step;dc.DrawLine(new Pen(NetworkChart.Tint(ink,0x90),1){DashStyle=DashStyles.Dash},new(hx,plot.Top),new(hx,plot.Bottom));
            if(pressed==null&&h<tops.Length&&tops[h] is {Length:>0} top)Card(dc,top,hx,plot,ink,muted,brushes);
        }
        NetworkChart.Ticks(this,dc,DateTimeOffset.FromUnixTimeMilliseconds(from),DateTimeOffset.FromUnixTimeMilliseconds(to),TimeX,plot.Width,plot.Bottom,muted);
        if(IsKeyboardFocused)dc.DrawRectangle(null,new Pen(brushes[2],1){DashStyle=DashStyles.Dot},new Rect(1,0,Math.Max(0,ActualWidth-2),Math.Max(0,ActualHeight-1)));
    }
    // The hovered slice's busiest domains beside the cursor line, as the Traffic Monitor's top apps (NET-73).
    void Card(DrawingContext dc,Top[] items,double hx,Rect plot,Brush ink,Brush muted,Brush[] brushes)
    {
        const double W=260,Row=22;double h=24+items.Length*Row;
        double x=hx+12+W<=plot.Right?hx+12:Math.Max(plot.Left,hx-12-W),y=plot.Top+4;
        if(plot.Width<W+24||plot.Height<h+4)return;
        dc.DrawRoundedRectangle(Find("Palette.1C2029",Brushes.Black),new Pen(Find("Palette.2EFFFFFF",Brushes.Gray),1),new Rect(x,y,W,h),8,8);
        NetworkChart.DrawText(this,dc,"Top domains in this slice",new(x+10,y+5),muted,11,W-20);
        int most=Math.Max(1,items.Max(i=>i.Count));
        for(int n=0;n<items.Length;n++)
        {
            var item=items[n];double ry=y+22+n*Row;var tone=brushes[Math.Clamp(item.Class,0,3)];
            string count=item.Count.ToString("N0",CultureInfo.CurrentCulture);double cw=NetworkChart.MeasureText(this,count,11);
            NetworkChart.DrawText(this,dc,count,new(x+W-10-cw,ry),tone,11);
            NetworkChart.DrawText(this,dc,item.Domain,new(x+10,ry),ink,11.5,Math.Max(20,W-32-cw));
            dc.DrawRectangle(NetworkChart.Tint(tone,0x30),null,new Rect(x+10,ry+16,W-20,2));dc.DrawRectangle(tone,null,new Rect(x+10,ry+16,Math.Max(2,(W-20)*item.Count/most),2));
        }
    }
    void Choose(double a,double b)
    {
        var (from,to)=Range;if(to<=from)return;
        long start=from+(long)((to-from)*a),end=from+(long)((to-from)*b);
        if(end-start<1000)return;
        RangeSelected?.Invoke(start,end);
    }
    void Reset(){if(Zoomed)RangeCleared?.Invoke();}
#if DEBUG
    internal string HoverForVerification(int slot){hover=slot;InvalidateVisual();var (when,parts)=Readout(slot);return when+" "+string.Join(" ",parts.Select(p=>p.Text));}
    internal Top[] HoverTopsForVerification(int slot)=>slot<tops.Length?tops[slot]:[];
    internal void LeaveForVerification(){hover=null;InvalidateVisual();}
    internal void ZoomForVerification(double a,double b)=>Choose(a,b);
    internal void ResetForVerification()=>Reset();
#endif
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);if(Count==0)return;var p=e.GetPosition(this);
        if(pressed!=null&&e.LeftButton==MouseButtonState.Pressed){dragTo=Fraction(p.X);InvalidateVisual();return;}
        int? next=Plot.Contains(p)?SlotAt(p.X):null;
        if(next!=hover){hover=next;InvalidateVisual();}
    }
    protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);hover=null;InvalidateVisual();}
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);Focus();if(Count==0)return;var p=e.GetPosition(this);
        if(e.ClickCount>=2){Reset();e.Handled=true;return;}
        if(!Plot.Contains(p))return;
        dragFrom=dragTo=Fraction(p.X);pressed=p;CaptureMouse();e.Handled=true;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);if(pressed is not {} start)return;
        var end=e.GetPosition(this);pressed=null;ReleaseMouseCapture();
        if(Math.Abs(end.X-start.X)>5)Choose(Math.Min(dragFrom,dragTo),Math.Max(dragFrom,dragTo));
        InvalidateVisual();e.Handled=true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);pressed=null;InvalidateVisual();}
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e){base.OnMouseRightButtonUp(e);if(Zoomed){Reset();e.Handled=true;}}
    protected override void OnKeyDown(KeyEventArgs e){base.OnKeyDown(e);if(e.Key==System.Windows.Input.Key.Escape&&Zoomed){Reset();e.Handled=true;}}
}

internal sealed partial class PerformancePanel
{
    Button controldCard;
    readonly TextBlock controldCardValue=new(),controldCardText=new();
    readonly Grid controldCardBar=new(){Height=6,VerticalAlignment=VerticalAlignment.Center};
    readonly Grid controldPage=new(){Margin=new(0,6,0,0)};
    readonly ComboBox controldRange=new(){MinWidth=120,MinHeight=32},controldEndpoint=new(){MinWidth=180,MinHeight=32,DisplayMemberPath="Name"},controldProfile=new(){MinWidth=180,MinHeight=32,DisplayMemberPath="Name",Visibility=Visibility.Collapsed};
    readonly TextBox controldSearch=new(){Width=220,MinHeight=32};
    readonly Button controldFollow=new();
    readonly Button[] controldPills=[new(),new(),new(),new()];
    readonly TextBlock controldStatus=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,0)};
    MaintenanceStatusBar controldBar;
    Grid controldChipsRow;
    readonly ControlDChart controldChart=new(){Height=190,Margin=new(0,0,0,6)};
    readonly ListView controldList=new(){BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    // CTRLD-10: the picker's first entry with more than one endpoint, and the column it adds.
    static readonly ControlDEndpoint ControlDAllDevices=new(null,"All devices");
    GridViewColumn controldDeviceColumn;
    int controldDecision;bool controldFollowOn=true,controldShowing,controldProfileFilling;
    Task controldChange=Task.CompletedTask;(string Text,string Tone,string Note) controldChangeResult;
    ControlDRow[] controldRows=[];bool controldCapped;(long Start,long End)[] controldGaps=[];
    CancellationTokenSource controldCancel;Task controldLoad=Task.CompletedTask,controldCardLoad=Task.CompletedTask;
    static int ControlDListLimit=5000;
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
    internal void ControlDRangeForVerification(string label)=>TimeWindows.Select(controldRange,label);
    internal string[] ControlDRangesForVerification=>(string[])controldRange.ItemsSource;
    internal string ControlDRangeTextForVerification=>controldRange.SelectedItem as string;
    internal void ControlDListLimitForVerification(int limit)=>ControlDListLimit=limit;
    internal bool ControlDEndpointShownForVerification=>controldEndpoint.Visibility==Visibility.Visible;
    internal bool ControlDProfileShownForVerification=>controldProfile.Visibility==Visibility.Visible;
    internal string[] ControlDEndpointsForVerification=>(controldEndpoint.ItemsSource as ControlDEndpoint[]??[]).Select(e=>e.Name).ToArray();
    internal void ControlDEndpointForVerification(int index)=>controldEndpoint.SelectedIndex=index;
    internal bool ControlDFollowForVerification=>controldFollowOn;
    internal void ControlDPauseForVerification()=>controldFollow.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal int ControlDChartTopForVerification=>controldChart.TopShown;
    internal (long,long) ControlDChartRangeForVerification=>controldChart.Range;
    internal ControlDChart ControlDChartForVerification=>controldChart;
    internal string ControlDSearchHintForVerification=>controldSearch.Tag as string;
    internal int[] ControlDRowsOrderForVerification=>[Grid.GetRow((UIElement)controldChart.Parent),Grid.GetRow(controldChipsRow),Grid.GetRow(controldList)];
    internal Button[] ControlDDecisionButtonsForVerification=>controldPills;
    internal Border ControlDDecisionPillForVerification=>controldDecisionPill;
    internal Grid ControlDChipsRowForVerification=>controldChipsRow;
    internal ListView ControlDListForVerification=>controldList;
    // what the closed picker draws: the text inside the SelectionText presenter, which sits in the toggle button's own template
    internal string ControlDEndpointTextForVerification=>Named(controldEndpoint,"SelectionText") is DependencyObject shown?ShownText(shown):"(no SelectionText presenter)";
    static DependencyObject Named(DependencyObject node,string name){if(node is FrameworkElement element&&element.Name==name)return node;for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)if(Named(System.Windows.Media.VisualTreeHelper.GetChild(node,i),name) is {} found)return found;return null;}
    static string ShownText(DependencyObject node){if(node is TextBlock text)return text.Text;for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)if(ShownText(System.Windows.Media.VisualTreeHelper.GetChild(node,i)) is {} found)return found;return null;}
    internal void ShowControlDCardForVerification()=>ShowControlDCard();
    internal string ControlDMenuAppliesForVerification(ControlDRow row)=>ControlDMenu(row).FirstOrDefault(i=>Equals(i.Tag,ControlDAppliesTag))?.Header as string;
    internal (string Header,bool Enabled,bool Checked)[] ControlDMenuForVerification(ControlDRow row)=>ControlDMenu(row).Where(i=>!Equals(i.Tag,ControlDAppliesTag)).Select(i=>(i.Header as string,i.IsEnabled,i.IsChecked)).ToArray();
    internal string[] ControlDColumnsForVerification=>((GridView)controldList.View).Columns.Select(c=>c.Header as string??"").ToArray();
    internal Task ControlDChangeForVerification(ControlDRow row,string kind)=>controldChange=ChangeControlDAsync(row,kind);
    internal (string Text,string Tone,string Note) ControlDChangeResultForVerification=>controldChangeResult;
#endif

    void BuildControlD()
    {
        foreach(var height in new[]{GridLength.Auto,GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star)})controldPage.RowDefinitions.Add(new(){Height=height});
        // CTRLD-04: the Traffic Monitor's and the CPU page's bar, without captions: the search at the left,
        // the decision pill in the middle, the endpoint and the range at the right.
        // The cells are placed by Grid.Column: 0 the search, 1 the pills, 2 the right group (ControlDToolbarPanel).
        var bar=new ControlDToolbarPanel();controldPage.Children.Add(bar);
        controldSearch.SetResourceReference(StyleProperty,"PerformanceFilter");controldSearch.Tag="Search domain, app or device";controldSearch.Margin=new Thickness(0,0,8,6);
        controldSearch.HorizontalAlignment=HorizontalAlignment.Left;controldSearch.VerticalAlignment=VerticalAlignment.Top;
        AutomationProperties.SetName(controldSearch,"Search Control D decisions");controldSearch.ToolTip="Search domain, reason, app or device";controldSearch.TextChanged+=(_,_)=>ShowControlD();
        bar.Children.Add(controldSearch);
        for(int i=0;i<controldPills.Length;i++)
        {
            int index=i;NetworkSegment(controldPills[i],i switch{1=>"\uE8F8",2=>"\uE73E",3=>"\uE8AB",_=>"\uE71D"},null,ControlDDecisions[i]+" decisions");
            controldPills[i].Click+=(_,_)=>{controldDecision=index;MarkControlDPills();ShowControlD();};
        }
        var pill=NetworkPill(controldPills);pill.Margin=new Thickness(8,0,0,6);pill.HorizontalAlignment=HorizontalAlignment.Right;pill.VerticalAlignment=VerticalAlignment.Top;MarkControlDPills();
        var right=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top};Grid.SetColumn(right,2);bar.Children.Add(right);
        controldEndpoint.DisplayMemberPath=nameof(ControlDEndpoint.Name);controldEndpoint.Margin=new Thickness(6,0,0,6);
        controldEndpoint.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(controldEndpoint,"Control D endpoint");controldEndpoint.ToolTip="Control D endpoint: one device, or All devices";
        controldEndpoint.SelectionChanged+=(_,_)=>{if(!controldShowing)LoadControlD();};
        right.Children.Add(controldEndpoint);
        // CTRLD-06: the Profile view picks a profile, not a device (All devices names no single profile).
        controldProfile.Margin=new Thickness(6,0,0,6);controldProfile.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(controldProfile,"Control D profile");
        controldProfile.SelectionChanged+=(_,_)=>
        {
            if(controldProfile.SelectedItem is ControlDProfileChoice c)controldProfile.ToolTip="Control D profile "+c.Name+", used by "+string.Join(", ",c.Endpoints);
            if(!controldProfileFilling&&controldMode==3)LoadControlDPolicy();
        };
        right.Children.Add(controldProfile);
        TimeWindows.Fill(controldRange,TimeSpan.FromDays(Settings.ControlDDays));controldRange.Margin=new Thickness(6,0,0,6);
        controldRange.SetResourceReference(StyleProperty,"PreviewClipCombo");AutomationProperties.SetName(controldRange,"Control D range");controldRange.ToolTip="Control D time range";
        controldRange.SelectionChanged+=(_,_)=>{if(controldShowing)return;controldZoom=null;LoadControlD();};
        right.Children.Add(controldRange);
        // The graph, with Pause at its top-right as on the Traffic Monitor's graph.
        var chartHost=new Grid{Margin=new(0,4,0,0)};Grid.SetRow(chartHost,1);controldPage.Children.Add(chartHost);
        AutomationProperties.SetName(controldChart,"Control D decisions over the range: each decision per time slice, overlaid. Drag to look at a window; double-click for the whole range.");chartHost.Children.Add(controldChart);
        controldChart.RangeSelected+=(from,to)=>{controldZoom=(from,to);ShowControlD();};controldChart.RangeCleared+=()=>{controldZoom=null;ShowControlD();};
        NetworkToggle(controldFollow,"\uE769","Pause: keep the list as it is while Pathweft collects more");controldFollow.FontFamily=new("Segoe Fluent Icons");
        controldFollow.Width=controldFollow.MinWidth=28;controldFollow.MinHeight=24;controldFollow.Padding=new Thickness(0);
        controldFollow.HorizontalAlignment=HorizontalAlignment.Right;controldFollow.VerticalAlignment=VerticalAlignment.Top;
        controldFollow.Click+=(_,_)=>{controldFollowOn=!controldFollowOn;MarkControlDFollow();if(controldFollowOn)LoadControlD();};
        chartHost.Children.Add(controldFollow);MarkControlDFollow();
        // NET-101: the chips between the graph and the list, with the icon-only decision filter pill at the right end.
        var hideEmpty=new Style(typeof(TextBlock));var empty=new Trigger{Property=TextBlock.TextProperty,Value=""};empty.Setters.Add(new Setter(VisibilityProperty,Visibility.Collapsed));hideEmpty.Triggers.Add(empty);
        controldStatus.Style=hideEmpty;controldStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        controldBar=new(controldStatus,(text,tone)=>PerformanceDetailBar.Chip(text,tone));controldBar.Root.Margin=new Thickness(0,0,0,6);
        controldChipsRow=new Grid();controldChipsRow.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});controldChipsRow.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        controldChipsRow.Children.Add(controldBar.Root);Grid.SetColumn(pill,1);controldChipsRow.Children.Add(pill);
        Grid.SetRow(controldChipsRow,2);controldPage.Children.Add(controldChipsRow);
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
        view.Columns.Add(new GridViewColumn{Header="Reason",CellTemplate=ControlDReasonCell(),Width=200});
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
        BuildControlDViews(bar,pill);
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
        // CTRLD-14: the rule goes to the device's profile, so to every device using that profile.
        items.Add(new MenuItem{Header=row.Endpoint!=null&&controldProfiles.TryGetValue(row.Endpoint,out var known)?ControlDAppliesTo(known.Profile,known.Endpoints)
            :"Applies to the device's profile and every device using it",IsEnabled=false,Tag=ControlDAppliesTag});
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
    Task ChangeControlDAsync(ControlDRow row,string kind)=>ChangeControlDRuleAsync(row.Endpoint,row.Domain,kind);

    // CTRLD-06: the Policy view's Rules use the same path, with On and Off.
    async Task ChangeControlDRuleAsync(string endpoint,string domain,string kind)
    {
        ControlDReview review;
        controldChangeResult=(kind=="edit"?"Reading the profile for the review…":"Changing the rule…","Muted",$"{domain}: reading Control D's profile");ShowControlD();
        try{review=await ControlDChanges.Review(endpoint,domain,CancellationToken.None);controldProfiles[review.Endpoint]=(review.ProfileName,review.Endpoints);}
        catch(ControlDException error){controldChangeResult=(kind=="edit"?"Review not possible":"Not applied","RiskHigh",$"{domain}: {error.Message}");ShowControlD();return;}
        ControlDChanges.Outcome outcome;
        if(kind=="edit")outcome=await ControlDChangeWindow.Ask(Window.GetWindow(this),review,kind);
        else
        {
            var current=review.Current;var wanted=ControlDChanges.Wanted(review,kind);
            if(current is {Do:2 or 3})outcome=new("Not applied","This rule spoofs or redirects; Pathweft changes only Block and Allow rules. Change it in Control D.",current);
            else if(kind=="remove"?current==null:kind is "on" or "off"?current==null||wanted==current:wanted==current)outcome=new("Nothing to change",current==null?"The profile has no rule for this domain.":$"The rule is already {ControlDChanges.State(current).Text.ToLowerInvariant()}.",current);
            else outcome=await ControlDChanges.Apply(review,wanted,kind=="remove",CancellationToken.None);
        }
        controldChangeResult=outcome==null?default:(outcome.State,outcome.Tone,$"{review.Host}: {outcome.Detail}");
        // CTRLD-09 (S207): the rows for the domain on the profile's devices show the rule read back.
        if(outcome?.State=="Confirmed"||outcome?.State=="Not confirmed"&&outcome.After!=null)
        {
            if(outcome is {State:"Confirmed",After:{Status:1,Do:1}}&&await DownloadsClientInstance.Blocks.AllowAsync(review.Host) is {} held)controldChangeResult.Note+=" "+held; // DL-32
            if(outcome.After is {Status:1,Do:0 or 1} after)controldRuleNow[review.Host]=(after,review.Endpoint,review.Endpoints);else controldRuleNow.Remove(review.Host);
            controldRows=controldRows.Select(r=>ControlDNow(r.Original??r)).ToArray();
        }
        ShowControlD();
        if(controldMode==3&&outcome?.State is "Confirmed" or "Not confirmed")LoadControlDPolicy();
    }

    // CTRLD-09 (S207, owner, 2026-12-15: 'I switched the decision to Allowed, I can see the Confirmed message but it won't change to Allowed'): a row is the decision Control D logged when the question
    // was asked, so a rule changed in Pathweft does not change it. After a change is read back, the rows for that domain on
    // the profile's devices show the rule now in force, with the logged decision in the tooltip, for the rest of the session.
    readonly Dictionary<string,(ControlDRule Rule,string Endpoint,string[] Devices)> controldRuleNow=new(StringComparer.OrdinalIgnoreCase);
    ControlDRow ControlDNow(ControlDRow row)
    {
        if(!controldRuleNow.TryGetValue(row.Domain,out var now)||!(row.Endpoint==now.Endpoint||now.Devices.Contains(row.Device)))return row;
        int cls=now.Rule.Do==0?0:1;
        return row.Now(cls,cls==0?"Blocked":"Allowed","Custom rule (changed in Pathweft)",$"Logged {row.Decision.ToLowerInvariant()} when asked ({row.Reason})");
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
        networkCards.Columns=3+(shown?1:0)+(DownloadsShown?1:0);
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

    // CTRLD-13: the reason with its details as the tooltip.
    static DataTemplate ControlDReasonCell()
    {
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding("Reason"));text.SetBinding(FrameworkElement.ToolTipProperty,new Binding("Details"));
        text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        return new DataTemplate{VisualTree=text};
    }

    // CTRLD-14: the profile each endpoint uses and the devices sharing it, as last read from Control D.
    readonly Dictionary<string,(string Profile,string[] Endpoints)> controldProfiles=new(StringComparer.Ordinal);
    const string ControlDAppliesTag="applies";
    internal static string ControlDAppliesTo(string profile,string[] endpoints)=>
        $"Applies to {(endpoints.Length==0?"the profile's devices":string.Join(", ",endpoints))} ({(string.IsNullOrEmpty(profile)?"profile":"profile "+profile)})";
    internal static string ControlDAppliesTo(ControlDPolicy policy)=>ControlDAppliesTo(policy.ProfileName,policy.Endpoints);

    // CTRLD-12: at most this many names are asked of the network monitor's lookups per load.
    const int ControlDLookupNames=2000;

    // CTRLD-13: the provider's trigger and identifier as the log gives them, and the category of a service or filter from
    // the profile's policy when Pathweft has read it; what the provider does not give says "unavailable", never a guess.
    internal static string ControlDDetails(string trigger,string value,ControlDPolicy policy)
    {
        static string Or(string text)=>string.IsNullOrWhiteSpace(text)?"unavailable":text.Trim();
        string t=(trigger??"").Trim().ToLowerInvariant();
        string category=t switch
        {
            "service" or "services"=>policy?.Services.FirstOrDefault(s=>string.Equals(s.Id,value,StringComparison.OrdinalIgnoreCase))?.Category,
            "filter" or "filters"=>policy?.Filters.FirstOrDefault(f=>string.Equals(f.Id,value,StringComparison.OrdinalIgnoreCase))?.Name,
            _=>null,
        };
        return $"Trigger: {Or(trigger)}\nRule, filter or service: {Or(value)}\nCategory: {Or(category)}";
    }

    // CTRLD-04: the reason, from the log's trigger and its value.
    internal static string ControlDReason(string trigger,string value,int action)
    {
        string Named(string text)=>string.IsNullOrEmpty(text)?"":char.ToUpperInvariant(text[0])+text[1..].Replace('_',' ');
        // Control D's filter ids that are abbreviations get their full names (owner, 2026-12-19: "Nrd" is New Registered Domains).
        string Filter(string id)=>id.ToLowerInvariant() switch
        {
            "nrd"=>"New Registered Domains",
            "ddns"=>"Dynamic DNS",
            "dnsvpn"=>"DNS and VPN",
            "iot"=>"IoT",
            "urlshortner"=>"URL shorteners",
            _=>Named(id),
        };
        string t=(trigger??"").Trim().ToLowerInvariant();
        return t switch
        {
            "filter" or "filters"=>value is {Length:>0}?"Filter: "+Filter(value):"Filter",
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
            // MONITOR-46: the windows up to the days the log keeps (Settings, Control D).
            TimeWindows.Fill(controldRange,TimeSpan.FromDays(Settings.ControlDDays));
            ControlDEndpoint[] endpoints=account?.Endpoints??[];var previous=controldEndpoint.SelectedItem as ControlDEndpoint;
            // CTRLD-10: with more than one endpoint, All devices comes first and is the default.
            ControlDEndpoint[] choices=endpoints.Length>1?[ControlDAllDevices,..endpoints]:endpoints;
            if(!(controldEndpoint.ItemsSource is ControlDEndpoint[] shown&&shown.SequenceEqual(choices)))controldEndpoint.ItemsSource=choices;
            controldEndpoint.SelectedItem=choices.FirstOrDefault(e=>previous!=null&&e.Id==previous.Id)??choices.FirstOrDefault();
            // A picker with one entry says nothing; it hides.
            controldEndpoint.Visibility=endpoints.Length>1&&controldMode!=3?Visibility.Visible:Visibility.Collapsed;
        }
        finally{controldShowing=false;}
        string endpoint=(controldEndpoint.SelectedItem as ControlDEndpoint)?.Id;
        var devices=(account?.Endpoints??[]).ToDictionary(e=>e.Id,e=>e.Name);string main=ControlDCollector.MainEndpoint(account);
        bool allDevices=endpoint==null&&devices.Count>1;
        var span=TimeWindows.Span(controldRange);
        var now=DateTimeOffset.UtcNow;long to=now.ToUnixTimeMilliseconds()+1000,from=(now-span).ToUnixTimeMilliseconds();
        var (decisions,gaps,fine)=await Task.Run(()=>
        {
            try
            {
                using var store=ControlDStore.OpenExisting();
                if(store==null)return(Array.Empty<ControlDDecision>(),Array.Empty<(long,long)>(),(int[,])null);
                var rows=store.Decisions(endpoint,from,to,ControlDListLimit+1);
                // CTRLD-11: past the list's limit the graph counts every decision of the range in the store.
                return(rows,store.Gaps(endpoint,from/1000,to/1000),rows.Length>ControlDListLimit?store.Buckets(endpoint,from,to,ControlDFineSlots):null);
            }
            catch(Exception error)when(error is Microsoft.Data.Sqlite.SqliteException or System.IO.IOException){return(Array.Empty<ControlDDecision>(),Array.Empty<(long,long)>(),(int[,])null);}
        },cancel);
        if(cancel.IsCancellationRequested||disposed)return;
        // CTRLD-05 / PC-26: join local apps only when this PC's endpoint is confirmed.
        var apps=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);bool monitor=true;
        var groups=ControlDGroups(decisions.Take(ControlDListLimit));var lookedUp=new string[groups.Count];
        if(decisions.Length>0&&main!=null)
        {
            try
            {
                NetworkHostRow[] hosts=await networkClient.RequestAsync("hosts",new{start=from/1000,end=to/1000,limit=1000},cancel) is {} answer?NetworkHostRow.Parse(answer):[];
                var ids=hosts.SelectMany(h=>h.Apps).Distinct().ToArray();var names=new Dictionary<long,string>();
                if(ids.Length>0&&await networkClient.RequestAsync("apps",new{ids},cancel) is {} found&&found.TryGetProperty("apps",out var list)&&list.ValueKind==JsonValueKind.Array)
                    foreach(var a in list.EnumerateArray())names[NetworkTraffic.Long(a,"id")]=a.TryGetProperty("name",out var name)&&name.ValueKind==JsonValueKind.String?name.GetString():null;
                foreach(var group in hosts.Where(h=>!string.IsNullOrEmpty(h.Host)&&h.Apps.Length>0).GroupBy(h=>h.Host.TrimEnd('.'),StringComparer.OrdinalIgnoreCase))
                    apps[group.Key]=string.Join(", ",group.SelectMany(h=>h.Apps).Distinct().Select(id=>names.GetValueOrDefault(id)??$"App {id}").Distinct());
                // CTRLD-12: a name no app connected to (a blocked one never leads to a connection) is matched to the
                // app whose DNS lookup of it came within seconds of the decision. Only this PC's questions (the main
                // endpoint); provider-only rows are never given an app.
                var wanted=groups.Where(g=>g.Items[0].Endpoint==main&&!apps.ContainsKey(g.Items[0].Domain)).Select(g=>g.Items[0].Domain)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(ControlDLookupNames).ToArray();
                if(wanted.Length>0&&await networkClient.RequestAsync("lookups",new{start=from/1000-LookupMatchSeconds,end=to/1000,names=wanted,detail=true},cancel) is {} looked)
                {
                    var spans=NetworkLookupSpan.Parse(looked);var missing=spans.Select(s=>s.App).Distinct().Where(id=>!names.ContainsKey(id)).ToArray();
                    if(missing.Length>0&&await networkClient.RequestAsync("apps",new{ids=missing},cancel) is {} more&&more.TryGetProperty("apps",out var moreList)&&moreList.ValueKind==JsonValueKind.Array)
                        foreach(var a in moreList.EnumerateArray())names[NetworkTraffic.Long(a,"id")]=a.TryGetProperty("name",out var name)&&name.ValueKind==JsonValueKind.String?name.GetString():null;
                    var wantedSet=wanted.ToHashSet(StringComparer.OrdinalIgnoreCase);var byName=spans.ToLookup(s=>s.Name,StringComparer.OrdinalIgnoreCase);
                    for(int i=0;i<groups.Count;i++)
                    {
                        var g=groups[i];var d=g.Items[0];
                        if(d.Endpoint!=main||!wantedSet.Contains(d.Domain))continue;
                        lookedUp[i]=LookupApp(d.Domain,g.Items.Select(x=>x.Type),g.Items.Select(x=>x.At/1000),byName[d.Domain].ToArray(),names);
                    }
                }
            }
            catch(OperationCanceledException){return;}
            catch(Exception error)when(error is InvalidOperationException or System.IO.IOException){monitor=false;}
        }
        if(cancel.IsCancellationRequested||disposed)return;
        controldCapped=decisions.Length>ControlDListLimit;controldFine=fine;
        // The same question with the same decision and reason within a minute is one row with its count and
        // record types (A and AAAA are usually asked together); the newest time shows.
        var policy=controldPolicy;
        controldRows=groups.Select((g,index)=>
        {
            var d=g.Items[0];var (text,_)=ControlDDecisionName(d.Action);
            static IEnumerable<string> Parts(string text)=>(text??"").Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            return new ControlDRow{At=d.At,Time=DateTimeOffset.FromUnixTimeMilliseconds(d.At).ToLocalTime().ToString(span.TotalHours>24?"ddd HH:mm:ss":"HH:mm:ss",CultureInfo.CurrentCulture),
                Domain=d.Domain,Type=string.Join(" ",g.Items.Select(x=>x.Type).Where(t=>!string.IsNullOrEmpty(t)).Distinct().OrderBy(t=>t.Length).ThenBy(t=>t,StringComparer.Ordinal)),
                Decision=text,Class=g.Class,Reason=g.Reason,
                // CTRLD-10 / PC-26: join local apps only when this PC's endpoint is confirmed.
                App=main==null?"Choose this PC's endpoint in Settings, Control D":d.Endpoint!=main?"Another device":apps.GetValueOrDefault(d.Domain)??lookedUp[index]??(monitor?"Not seen by the network monitor":"Network monitor not answering"),
                // CTRLD-13: the provider's own trigger, identifier and category; "unavailable" where the log or the policy has none.
                Details=ControlDDetails(d.Trigger,d.Value,policy),
                Device=d.Endpoint==null?"":devices.GetValueOrDefault(d.Endpoint)??d.Endpoint,
                Country=g.Items.Select(x=>x.Country).FirstOrDefault(c=>!string.IsNullOrEmpty(c))??"",Answers=string.Join(", ",g.Items.SelectMany(x=>Parts(x.Answers)).Select(a=>a.TrimEnd('.')).Distinct()),
                Endpoint=d.Endpoint,Count=g.Items.Count};
        }).Select(ControlDNow).ToArray();
        controldGaps=gaps;
        controldChartRange=(from,to);
        // CTRLD-10: the Device column only while All devices is picked.
        var columns=((GridView)controldList.View).Columns;
        if(allDevices&&!columns.Contains(controldDeviceColumn))columns.Insert(1,controldDeviceColumn);
        else if(!allDevices)columns.Remove(controldDeviceColumn);
        ShowControlD();
    }
    (long From,long To) controldChartRange;
    // CTRLD-11: decisions per class in ControlDFineSlots equal parts of the range, read when the list is capped.
    const int ControlDFineSlots=600;
    int[,] controldFine;
    // CTRLD-04: the window dragged on the graph, or null for the whole range.
    (long From,long To)? controldZoom;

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
        if(controldMode==3){ShowControlDPolicy();return;}
        string search=controldSearch.Text.Trim();var (from,to)=controldZoom??controldChartRange;
        // CTRLD-06: "country:XX" (from the Explorer's or the Map's double-click) matches the country code exactly.
        string country=search.StartsWith("country:",StringComparison.OrdinalIgnoreCase)?search[8..].Trim():null;
        var shown=controldRows.Where(r=>controldDecision==0||r.Class==(controldDecision switch{1=>0,2=>1,_=>2}))
            .Where(r=>controldZoom==null||r.At>=from&&r.At<to)
            .Where(r=>country!=null?string.Equals(r.Country,country,StringComparison.OrdinalIgnoreCase):search.Length==0||r.Domain.Contains(search,StringComparison.OrdinalIgnoreCase)||r.Reason.Contains(search,StringComparison.OrdinalIgnoreCase)||r.App.Contains(search,StringComparison.OrdinalIgnoreCase)||r.Device.Contains(search,StringComparison.OrdinalIgnoreCase)).ToArray();
        controldList.ItemsSource=shown;
        ShowControlDViews(shown);
        // The graph's slots add up to the list; each slot keeps its five busiest domains for the hover card.
        const int count=60;var slots=new int[count,4];var perSlot=new Dictionary<string,int[]>[count];
        // CTRLD-11: a capped list without a search draws the store's counts, so the graph covers the whole range;
        // the hover card's domains come from the listed rows.
        bool stored=controldCapped&&controldFine!=null&&search.Length==0;
        if(stored&&to>from)
        {
            var (f0,t0)=controldChartRange;
            for(int i=0;i<ControlDFineSlots;i++)
            {
                long at=f0+(t0-f0)*i/ControlDFineSlots;if(at<from||at>=to)continue;
                int slot=(int)Math.Clamp((at-from)*count/(to-from),0,count-1);
                for(int c=0;c<4;c++)if(controldDecision==0||c==(controldDecision switch{1=>0,2=>1,_=>2}))slots[slot,c]+=controldFine[i,c];
            }
        }
        if(to>from)foreach(var row in shown)
        {
            int slot=(int)Math.Clamp((row.At-from)*count/(to-from),0,count-1);int c=Math.Clamp(row.Class,0,3);
            if(!stored)slots[slot,c]+=row.Count;
            var domains=perSlot[slot]??=new(StringComparer.OrdinalIgnoreCase);
            if(!domains.TryGetValue(row.Domain,out var classes))domains[row.Domain]=classes=new int[4];
            classes[c]+=row.Count;
        }
        var tops=perSlot.Select(d=>d==null?Array.Empty<ControlDChart.Top>():d.Select(kv=>new ControlDChart.Top(kv.Key,kv.Value.Sum(),Array.IndexOf(kv.Value,kv.Value.Max())))
            .OrderByDescending(t=>t.Count).ThenBy(t=>t.Domain,StringComparer.OrdinalIgnoreCase).Take(5).ToArray()).ToArray();
        controldChart.Zoomed=controldZoom!=null;controldChart.Set(slots,tops,from,to);
        int questions=0;if(stored)foreach(int n in slots)questions+=n;else questions=shown.Sum(r=>r.Count);
        var state=ControlDCollector.State();var pills=new List<MaintenanceStatusBar.Pill>();
        pills.Add(new($"{questions:N0} decision{(questions==1?"":"s")}"+(controldCapped?$" (list: newest {ControlDListLimit:N0})":""),"Accent"));
        if(controldZoom is {} zoom)
        {
            string format=controldChartRange.To-controldChartRange.From>86_400_000?"ddd HH:mm":"HH:mm";
            string At(long ms)=>DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString(format,CultureInfo.CurrentCulture);
            pills.Add(new($"Window {At(zoom.From)}–{At(zoom.To)}","Accent"));
        }
        if(state.Collected is {} collected)pills.Add(new("Collected "+collected.ToLocalTime().ToString("HH:mm",CultureInfo.CurrentCulture),"Muted"));
        else pills.Add(new("Not collected yet","Muted"));
        if(state.Error!=null)pills.Add(new(state.Error+(state.Retry is {} retry&&retry>DateTimeOffset.UtcNow?" · retries at "+retry.ToLocalTime().ToString("HH:mm",CultureInfo.CurrentCulture):""),"RiskHigh"));
        if(state.Pending>0)pills.Add(new($"{state.Pending:N0} windows still to read","Muted"));
        string note="";
        var currentAccount=ControlDCollector.CachedAccount();
        if(currentAccount?.Endpoints.Length>1&&ControlDCollector.MainEndpoint(currentAccount)==null)
            pills.Add(new("Choose this PC's endpoint in Settings, Control D","RiskCaution"));
        if(controldChangeResult.Text!=null){pills.Add(new(controldChangeResult.Text,controldChangeResult.Tone));note=controldChangeResult.Note;}
        if(controldGaps.Length>0)
        {
            pills.Add(new(controldGaps.Length==1?"1 gap":$"{controldGaps.Length:N0} gaps","TransferWarn"));
            note=(note.Length>0?note+" · ":"")+"Over 1,000 decisions in one second, not all kept: "+string.Join(", ",controldGaps.Take(5).Select(g=>DateTimeOffset.FromUnixTimeSeconds(g.Start).ToLocalTime().ToString("HH:mm:ss",CultureInfo.CurrentCulture)))+(controldGaps.Length>5?", …":"");
        }
        controldBar.Show(new($"Control D: {questions:N0} decisions"+(state.Error!=null?" · "+state.Error:""),pills.ToArray(),note));
    }
}
