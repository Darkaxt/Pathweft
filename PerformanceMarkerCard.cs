using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

// MONITOR-34: a click on a numbered marker of the analysis graph opens a card in the network pin card's style:
// what happened, and for a usage spike the processes behind it as bars. Show in table keeps the older table view.
internal sealed partial class PerformancePanel
{
    readonly Popup markerPopup=new(){StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Relative,PopupAnimation=PopupAnimation.Fade};
    readonly StackPanel markerStrip=new(){Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center},markerBody=new();
    readonly Grid markerPager=new(){Margin=new(0,0,0,8)};
    readonly TextBlock markerWhen=new(){FontSize=12},markerTitle=new(){FontSize=14,FontWeight=FontWeights.SemiBold,Margin=new(0,1,0,8),TextWrapping=TextWrapping.Wrap},
        markerNote=new(){FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,8,6,0)};
    Button markerPrevious,markerNext;
    PerformanceFact[] markerItems=[];int markerIndex;
    readonly Dictionary<PerformanceFact,PerformanceSpikeDetail> markerDetails=new();
    CancellationTokenSource markerCancel;Task markerLoad=Task.CompletedTask;
#if DEBUG
    internal Task MarkerReadyForVerification=>markerLoad;
    internal bool MarkerOpenForVerification=>markerPopup.IsOpen;
    internal string MarkerTitleForVerification=>markerTitle.Text;
    internal int MarkerBarsForVerification=>markerBody.Children.OfType<FrameworkElement>().Count(x=>x.Tag as string=="bar");
    internal string MarkerTextForVerification=>string.Join("\n",markerBody.Children.OfType<FrameworkElement>().Select(x=>AutomationProperties.GetName(x)))+"\n"+markerNote.Text;
    internal int MarkerPagesForVerification=>markerItems.Length;
    internal void MarkerPageForVerification(int index)=>ShowMarker(index);
    internal void MarkerShowInTableForVerification()=>MarkerShowInTable();
    internal void CloseMarkerForVerification()=>markerPopup.IsOpen=false;
    internal void SetActivitySourceForVerification(string source)=>activitySource=source;
#endif
    string activitySource;

    void BuildMarkerCard()
    {
        var card=new Border{CornerRadius=new(8),BorderThickness=new(1),Padding=new(14,8,8,12),Width=340,Margin=new(0,0,8,8),Focusable=true};
        card.SetResourceReference(Border.BackgroundProperty,"Palette.1C2029");card.SetResourceReference(Border.BorderBrushProperty,"Palette.2EFFFFFF");
        card.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Palette.E8EEF6");
        card.Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=14,ShadowDepth=3,Opacity=0.45};
        Button Small(string glyph,string name,Action click)
        {
            var button=Action(glyph,click);button.FontFamily=new("Segoe Fluent Icons");button.FontSize=11;button.Width=button.MinWidth=26;button.MinHeight=26;button.Padding=new Thickness(0);
            AutomationProperties.SetName(button,name);button.ToolTip=name;return button;
        }
        var top=new DockPanel();
        var close=Small("\uE711","Close",()=>markerPopup.IsOpen=false);close.VerticalAlignment=VerticalAlignment.Top;DockPanel.SetDock(close,Dock.Right);top.Children.Add(close);
        var head=new StackPanel{Margin=new(0,6,6,0)};top.Children.Add(head);
        foreach(var w in new[]{GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto})markerPager.ColumnDefinitions.Add(new(){Width=w});
        markerPrevious=Small("\uE76B","Previous marker",()=>ShowMarker(markerIndex-1));markerNext=Small("\uE76C","Next marker",()=>ShowMarker(markerIndex+1));
        Grid.SetColumn(markerStrip,1);Grid.SetColumn(markerNext,2);
        markerPager.Children.Add(markerPrevious);markerPager.Children.Add(markerStrip);markerPager.Children.Add(markerNext);
        head.Children.Add(markerPager);
        markerWhen.SetResourceReference(TextBlock.ForegroundProperty,"Muted");head.Children.Add(markerWhen);head.Children.Add(markerTitle);
        markerNote.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        var table=Action("Show in table",MarkerShowInTable);table.HorizontalAlignment=HorizontalAlignment.Left;table.Margin=new(0,10,0,0);
        AutomationProperties.SetName(table,"Show this marker in the analysis table");
        var stack=new StackPanel();stack.Children.Add(top);stack.Children.Add(markerBody);stack.Children.Add(markerNote);stack.Children.Add(table);card.Child=stack;
        card.KeyDown+=(_,e)=>
        {
            if(e.Key==Key.Escape)markerPopup.IsOpen=false;
            else if(e.Key==Key.Left)ShowMarker(markerIndex-1);
            else if(e.Key==Key.Right)ShowMarker(markerIndex+1);
            else return;
            e.Handled=true;
        };
        markerPopup.Child=card;markerPopup.PlacementTarget=analysisGraph;
        markerPopup.Closed+=(_,_)=>markerCancel?.Cancel();
        analysisGraph.MarkersOpened+=ShowMarkers;
    }
    void ShowMarkers(PerformanceFact[] items,Rect at)
    {
        if(items.Length==0)return;
        markerItems=items;markerDetails.Clear();ShowMarker(0);
        var card=(FrameworkElement)markerPopup.Child;card.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        markerPopup.HorizontalOffset=Math.Max(0,Math.Min(at.X+at.Width/2-card.DesiredSize.Width/2,analysisGraph.ActualWidth-card.DesiredSize.Width));
        markerPopup.VerticalOffset=at.Bottom+4;
        markerPopup.IsOpen=true;card.Focus();
    }
    void MarkerShowInTable()
    {
        var items=markerItems;markerPopup.IsOpen=false;
        if(items.Length>0)ShowEventsInTable(items);
    }
    void ShowMarker(int index)
    {
        if(markerItems.Length==0)return;
        markerIndex=Math.Clamp(index,0,markerItems.Length-1);var item=markerItems[markerIndex];int count=markerItems.Length;
        markerPager.Visibility=count>1?Visibility.Visible:Visibility.Collapsed;
        markerPrevious.IsEnabled=markerIndex>0;markerNext.IsEnabled=markerIndex<count-1;
        markerStrip.Children.Clear();
        int first=Math.Clamp(markerIndex-3,0,Math.Max(0,count-7));
        for(int k=first;k<Math.Min(count,first+7);k++)
        {
            int at=k;bool alert=PerformanceTimeline.Alerting(markerItems[at]);
            var dot=new Border{Width=24,Height=24,CornerRadius=new(12),Margin=new(2,0,2,0)};dot.SetResourceReference(Border.BackgroundProperty,alert?"RiskCaution":"Muted");
            var glyph=new TextBlock{Text=(at+1).ToString(CultureInfo.CurrentCulture),FontSize=11,FontWeight=FontWeights.Bold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            glyph.SetResourceReference(TextBlock.ForegroundProperty,"Palette.20242A");dot.Child=glyph;
            var line=new Border{Height=2,Margin=new(5,4,5,0),CornerRadius=new(1)};if(at==markerIndex)line.SetResourceReference(Border.BackgroundProperty,"Accent");
            var marker=new StackPanel{Cursor=Cursors.Hand,Background=Brushes.Transparent};marker.Children.Add(dot);marker.Children.Add(line);
            marker.MouseLeftButtonUp+=(_,e)=>{ShowMarker(at);e.Handled=true;};
            AutomationProperties.SetName(marker,$"{markerItems[at].Name}, {markerItems[at].Time.ToLocalTime():g}");
            markerStrip.Children.Add(marker);
        }
        var time=item.PeakAt==default?item.Time:item.PeakAt;
        markerWhen.Text=time.ToLocalTime().ToString("G",CultureInfo.CurrentCulture)+(count>1?$" · {markerIndex+1} of {count}":"");
        string metric=MarkerMetric;
        markerTitle.Text=item.Name=="Usage spike"&&item.Peak is {} peak?$"Usage spike · {MetricLabel(metric)} {peak:0.#}%":item.Name;
        markerBody.Children.Clear();markerNote.Text="";
        if(item.Name!="Usage spike"||metric=="disk"){Paragraph(item.Details);return;}
        if(markerDetails.TryGetValue(item,out var known)){ShowDetail(known);return;}
        Paragraph("Reading what was running…");
        markerCancel?.Cancel();var cancellation=markerCancel=new CancellationTokenSource();
        var query=new PerformanceQuery("get_usage_summary",60,metric,selected==Gpu?gpu:null);
        var live=includeLiveHistory?monitor.History():null;var apps=includeLiveHistory?monitor.ProcessHistory():null;string source=historySource,activity=activitySource;
        markerLoad=Load();
        async Task Load()
        {
            try
            {
                var detail=await Task.Run(()=>PerformanceInvestigation.Detail(query,item,cancellation.Token,source,live,apps,activity),cancellation.Token);
                markerDetails[item]=detail;
                if(!cancellation.IsCancellationRequested&&!disposed&&markerIndex<markerItems.Length&&ReferenceEquals(markerItems[markerIndex],item))ShowDetail(detail);
            }
            catch(OperationCanceledException)when(cancellation.IsCancellationRequested){}
            catch(Exception ex)when(ex is ArgumentException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException)
            {if(!cancellation.IsCancellationRequested&&!disposed){markerBody.Children.Clear();Paragraph("History unavailable: "+ex.Message);}}
        }
    }
    string MarkerMetric=>selected switch{Ram=>"ram",Gpu=>"gpu",Drive=>"disk",_=>"cpu"};
    static string MetricLabel(string metric)=>metric switch{"ram"=>"RAM","gpu"=>"GPU",_=>"CPU"};
    void Paragraph(string text)
    {
        var block=new TextBlock{Text=text,FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,6,4)};
        block.SetResourceReference(TextBlock.ForegroundProperty,"Muted");AutomationProperties.SetName(block,text);markerBody.Children.Add(block);
    }
    void ShowDetail(PerformanceSpikeDetail detail)
    {
        markerBody.Children.Clear();
        bool bytes=detail.Metric=="ram";double largest=Math.Max(1,detail.Shares.Concat(detail.Ended).Select(x=>x.Value).DefaultIfEmpty(1).Max());
        if(detail.Shares.Length==0)Paragraph("No process observation near this moment. Missing observations are not zero activity.");
        foreach(var share in detail.Shares)Bar(share,bytes,largest);
        if(detail.Ended.Length>0)
        {
            var heading=new TextBlock{Text="Programs that ended around then",FontSize=12,FontWeight=FontWeights.SemiBold,Margin=new(0,8,0,4)};markerBody.Children.Add(heading);
            foreach(var share in detail.Ended)Bar(share,false,100,"while running");
        }
        markerNote.Text=string.Join(" ",new[]{detail.Note,detail.EndedNote}.Where(x=>!string.IsNullOrEmpty(x)));
    }
    // One row: name, a bar (share of the whole PC, or of the largest row on the RAM graph) and the value.
    void Bar(SpikeShare share,bool bytes,double largest,string suffix=null)
    {
        string value=bytes?MainWindow.Fmt((long)share.Value):$"{share.Value:0.#}%";
        var row=new Grid{Margin=new(0,0,6,5),Tag="bar",Background=Brushes.Transparent};
        row.ColumnDefinitions.Add(new(){Width=new GridLength(118)});row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});row.ColumnDefinitions.Add(new(){Width=new GridLength(54)});
        var name=new TextBlock{Text=share.Name,FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,8,0)};
        if(share.Muted)name.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        var track=new Border{Height=8,CornerRadius=new(4),VerticalAlignment=VerticalAlignment.Center};track.SetResourceReference(Border.BackgroundProperty,"Palette.2EFFFFFF");
        var fill=new Border{Height=8,CornerRadius=new(4),HorizontalAlignment=HorizontalAlignment.Left};fill.SetResourceReference(Border.BackgroundProperty,share.Muted?"Muted":"Accent");
        double fraction=Math.Clamp(share.Value/(bytes?largest:100),0,1);
        track.SizeChanged+=(_,_)=>fill.Width=Math.Max(share.Value>0?3:0,track.ActualWidth*fraction);
        var bar=new Grid{VerticalAlignment=VerticalAlignment.Center};bar.Children.Add(track);bar.Children.Add(fill);Grid.SetColumn(bar,1);
        var number=new TextBlock{Text=value,FontSize=12,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(number,2);
        row.Children.Add(name);row.Children.Add(bar);row.Children.Add(number);
        string tip=share.Name+(share.Pid is {} pid?$" (process {pid})":"")+" · "+value+(suffix==null?"":" "+suffix)+(share.Note==null?"":"\n"+share.Note);
        row.ToolTip=tip;AutomationProperties.SetName(row,tip.Replace("\n"," · "));
        markerBody.Children.Add(row);
    }
}
