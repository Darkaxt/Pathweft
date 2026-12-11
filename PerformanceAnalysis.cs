using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace FileExplorer;

internal sealed partial class PerformancePanel
{
    internal Border Analysis=>details;
    readonly ScrollViewer analysisScroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    internal event Action AnalysisChanged;
    readonly PerformanceTimeline analysisGraph=new(){MinHeight=180,Margin=new(0,12,0,12)};
    readonly ComboBox range=new(){MinWidth=130},analysisKind=new(){MinWidth=145};
    readonly TextBox appFilter=new(){MinWidth=130,MaxWidth=200,ToolTip="Observed process name"},threshold=new(){Width=65,Text="80",ToolTip="Spike threshold: percent, or bytes/s for drive I/O"};
    DockPanel detailBar;PerformanceDetailBar detailView;
    readonly TextBlock historyStatus=new(){TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new(0,8,0,0)};
    CancellationTokenSource historyCancel;Task historyQuery=Task.CompletedTask,historyWork=Task.CompletedTask;
    CancellationTokenSource hoverCancel;Task hoverQuery=Task.CompletedTask,hoverWork=Task.CompletedTask;
    bool ready;string sortProperty;ListSortDirection sortDirection;
    string historySource;bool includeLiveHistory=true;
    DateTimeOffset? investigationMoment,investigationFrom,investigationTo,historyEnd;
    TimeSpan? historyWindow;bool changingRange;
    PerformanceFact[] selectedEvents;
    // MONITOR-25: Pause freezes the live analysis graph and table (cards keep updating).
    Button pauseButton;bool paused;DateTimeOffset pausedAt;PerformanceGraph frozenGraph;PerformanceProcessSnapshot[] frozenApps;
    readonly System.Windows.Threading.DispatcherTimer filterDelay=new(){Interval=TimeSpan.FromMilliseconds(350)};
    string GraphFilter=>selected is Cpu or Ram?processFilter.Text.Trim():"";
    static bool ProcessMatches(string filter,string name,int? pid)=>name?.Contains(filter,StringComparison.OrdinalIgnoreCase)==true||pid?.ToString(System.Globalization.CultureInfo.InvariantCulture)==filter;
    internal bool Historical=>range.SelectedIndex>0||analysisKind.SelectedIndex>0||investigationMoment.HasValue||investigationFrom.HasValue||selectedEvents!=null||historyEnd.HasValue;
#if DEBUG
    internal void RefreshForVerification()=>Refresh();
    internal async Task HistoryForVerification(int kind){range.SelectedIndex=LastHourRange;analysisKind.SelectedIndex=kind;await historyQuery;}
    internal string HistoryTextForVerification=>detailState.Text;
    internal PerformanceDetailBar.Shown DetailBarForVerification(string text){detailState.Text=text;UpdateLayout();return detailView.ForVerification();}
    // MONITOR-32: fixture rows in the real investigation table, frozen as history so live refreshes leave them.
    internal ListView FactsForVerification(PerformanceFact[] rows,bool moment,string metric,string text){historyEnd??=DateTimeOffset.Now;table.View=PerformanceCells.HistoryView(moment,metric);table.ItemsSource=rows;detailState.Text=text;return table;}
    internal void EndFactsForVerification(){historyEnd=null;table.ItemsSource=null;detailState.Text="";Refresh();}
    internal int HistoryRowsForVerification=>table.Items.Count;
    internal void LiveForVerification(){range.SelectedIndex=0;analysisKind.SelectedIndex=0;}
    internal string[] RangesForVerification=>((string[])range.ItemsSource).ToArray();
    internal int RangeMinutesForVerification(int index){range.SelectedIndex=index;return RangeMinutes();}
    internal bool AnalysisLayoutForVerification=>analysisGraph.ActualHeight>=60&&table.ActualHeight>=80&&table.ActualHeight<details.ActualHeight;
    internal PerformanceTimeline TimelineForVerification=>analysisGraph;
    internal void SetHistorySourceForVerification(string source,bool live=false){historySource=source;includeLiveHistory=source==null||live;}
    internal Task InvestigationReadyForVerification=>historyQuery;
    internal Task HoverReadyForVerification=>hoverQuery;
    internal void ResetInvestigationForVerification()=>ResetInvestigation();
    internal void MoveHistoryForVerification(int direction)=>MoveHistory(direction);
    internal bool RevealTimelineForVerification()
    {
        if(analysisScroll.Content is not FrameworkElement content)return false;
        analysisScroll.ScrollToVerticalOffset(analysisGraph.TranslatePoint(new Point(),content).Y);UpdateLayout();
        var bounds=analysisGraph.TransformToAncestor(analysisScroll).TransformBounds(new Rect(analysisGraph.RenderSize));
        return bounds.Top>=-1&&bounds.Bottom<=analysisScroll.ActualHeight+1;
    }
#endif
    void BuildAnalysis()
    {
        details.SetResourceReference(StyleProperty,"StatCard");details.Padding=new Thickness(16,48,16,14);
        var grid=new Grid();
        foreach(var height in new[]{GridLength.Auto,GridLength.Auto,new GridLength(3,GridUnitType.Star),GridLength.Auto,new GridLength(2,GridUnitType.Star),GridLength.Auto})grid.RowDefinitions.Add(new(){Height=height});
        var heading=new DockPanel();
        var back=Action("Back to files",()=>Select(-1));DockPanel.SetDock(back,Dock.Right);back.VerticalAlignment=VerticalAlignment.Top;heading.Children.Add(back);
        detailTitle.FontSize=18;detailTitle.VerticalAlignment=VerticalAlignment.Center;
        var title=new StackPanel();var category=new TextBlock{Text="System analysis",FontSize=11};category.SetResourceReference(TextBlock.ForegroundProperty,"Muted");title.Children.Add(category);title.Children.Add(detailTitle);BuildDriveHeader(title);BuildProcessHeader(title);heading.Children.Add(title);
        // MONITOR-25: one process filter, top centre, narrows both the graph and the table.
        var top=new Grid();top.Children.Add(heading);
        processFilter.HorizontalAlignment=HorizontalAlignment.Center;processFilter.VerticalAlignment=VerticalAlignment.Top;processFilter.Margin=new Thickness(0,4,0,0);top.Children.Add(processFilter);
        top.SizeChanged+=(_,_)=>processFilter.Width=Math.Clamp(top.ActualWidth-2*170,120,300);
        filterDelay.Tick+=(_,_)=>{filterDelay.Stop();if(Historical&&selected>=0)_ = LoadHistory();};
        grid.Children.Add(top);
        var controls=new WrapPanel{Margin=new(0,10,0,0)};Grid.SetRow(controls,1);grid.Children.Add(controls);
        void Add(Control control,string name)
        {
            control.Margin=new Thickness(0,0,10,6);control.MinHeight=32;AutomationProperties.SetName(control,name);control.ToolTip??=name;
            if(control is ComboBox)control.SetResourceReference(StyleProperty,"PreviewClipCombo");controls.Children.Add(control);
            if(control is TextBox)control.SetResourceReference(StyleProperty,"PerformanceFilter");
        }
        range.ItemsSource=Ranges;range.SelectedIndex=0;
        analysisKind.ItemsSource=new[]{"Activity","Summary","Top apps","Spikes","App history","Events","Boot diagnostics","System changes","Insights"};analysisKind.SelectedIndex=0;
        Add(range,"Performance time range");Add(analysisKind,"Analysis section");
        BuildProcessControls();
        gpuPicker.Visibility=Visibility.Collapsed;Add(gpuPicker,"GPU adapter");
        gpuPicker.SelectionChanged+=(_,_)=>{gpu=(gpuPicker.SelectedItem as GpuReading)?.Id;Refresh();if(ready&&Historical)_ = LoadHistory();};
        Add(appFilter,"App history name");Add(threshold,"Spike threshold");
        Button Glyph(string glyph,Action action){var button=Action(glyph,action);button.FontFamily=new("Segoe Fluent Icons");button.FontSize=13;button.Width=button.MinWidth=32;button.Padding=new Thickness(0);return button;}
        Add(Glyph("\uE72C",()=>{if(Historical)_ = LoadHistory();else Refresh();}),"Refresh analysis");
        Add(Glyph("\uE76B",()=>MoveHistory(-1)),"Previous time range");
        Add(Glyph("\uE76C",()=>MoveHistory(1)),"Next time range");
        Add(Action("Now",ResetInvestigation),"Clear selection and return to now");
        pauseButton=Glyph("",()=>{if(paused)Unpause();else Pause();Refresh();});Add(pauseButton,"Pause live analysis");
        BuildAdoptionControls(controls);
        enable.SetResourceReference(StyleProperty,"AuxiliaryAction");enable.Click+=async(_,_)=>await EnableIo();Add(enable,"Enable detailed I/O");
        var historyMenu=new ContextMenu();
        var keep=new MenuItem{Header="Saved history retention"};historyMenu.Items.Add(keep);
        foreach(int days in new[]{1,7,30})
        {
            var item=new MenuItem{Header=days==1?"1 day":days+" days",IsCheckable=true,IsChecked=Settings.PerformanceRetention==days};keep.Items.Add(item);
            item.Click+=(_,_)=>{Settings.PerformanceRetention=days;foreach(MenuItem sibling in keep.Items)sibling.IsChecked=ReferenceEquals(sibling,item);Settings.Save();UpdateHistoryStatus();};
        }
        var settings=Glyph("\uE713",()=>{});settings.ToolTip="History settings";
        settings.Click+=(_,_)=>{historyMenu.PlacementTarget=settings;historyMenu.IsOpen=true;};Add(settings,"History retention; collection and saving are automatic");
        controls.SizeChanged+=(_,_)=>{bool narrow=controls.ActualWidth<420;range.MinWidth=narrow?100:130;analysisKind.MinWidth=narrow?100:145;range.FontSize=analysisKind.FontSize=narrow?11:12;};
        range.SelectionChanged+=(_,_)=>{if(changingRange)return;ClearInvestigation();historyEnd=null;historyWindow=null;ChangedAnalysis();};
        analysisKind.SelectionChanged+=(_,_)=>{investigationMoment=null;selectedEvents=null;ChangedAnalysis();};
        appFilter.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){_ = LoadHistory();e.Handled=true;}};
        threshold.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){_ = LoadHistory();e.Handled=true;}};
        analysisGraph.MomentSelected+=time=>{investigationFrom=investigationTo=null;investigationMoment=time;selectedEvents=null;SetDetailKind();_ = LoadHistory();};
        analysisGraph.RangeSelected+=(from,to)=>{investigationMoment=null;selectedEvents=null;investigationFrom=from;investigationTo=to;historyWindow=to-from;historyEnd=to;changingRange=true;try{range.SelectedIndex=SelectedRange;}finally{changingRange=false;}SetDetailKind();_ = LoadHistory();};
        analysisGraph.EventsSelected+=ShowEventsInTable;
        BuildMarkerCard();
        // Selecting a spike or growth row investigates the apps recorded at its peak.
        table.SelectionChanged+=(_,_)=>{if(selectedEvents!=null&&table.SelectedItem is PerformanceFact fact&&PerformanceTimeline.Alerting(fact)&&fact.PeakAt!=default)analysisGraph.Investigate(fact.PeakAt);};
        analysisGraph.MomentHovered+=time=>{hoverCancel?.Cancel();var previous=hoverQuery;var cancellation=new CancellationTokenSource();hoverCancel=cancellation;hoverQuery=ReadHover(previous,time,cancellation);};
        analysisGraph.SelectionCleared+=ResetInvestigation;
        var plots=new Grid();plots.Children.Add(analysisGraph);plots.Children.Add(appCharts);Grid.SetRow(plots,2);grid.Children.Add(plots);
        // MONITOR-32: the detail line is a bar of a range pill and state chips; detailState keeps the whole sentence.
        detailView=new PerformanceDetailBar(detailState);
        // Pinned-process actions and the column chooser act on the table, so they sit on its own bar.
        var tableTools=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(tableTools,Dock.Right);
        void Tool(Control control,string name){control.Margin=new Thickness(8,0,0,4);control.MinHeight=32;AutomationProperties.SetName(control,name);control.ToolTip??=name;tableTools.Children.Add(control);}
        Tool(handleTypesButton,"Show handle types of the pinned process");Tool(endProcessButton,"End the pinned process");
        columnsButton.Content="";columnsButton.FontFamily=new("Segoe Fluent Icons");columnsButton.FontSize=13;columnsButton.Width=columnsButton.MinWidth=32;columnsButton.Padding=new Thickness(0);Tool(columnsButton,"Choose columns");
        detailBar=new DockPanel{Margin=new(0,4,0,0)};detailBar.Children.Add(tableTools);detailBar.Children.Add(detailView.Root);Grid.SetRow(detailBar,3);grid.Children.Add(detailBar);
        table.SetResourceReference(Control.ForegroundProperty,"Palette.E8EEF6");AutomationProperties.SetName(table,"Performance activity");
        VirtualizingPanel.SetIsVirtualizing(table,true);VirtualizingPanel.SetVirtualizationMode(table,VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(table,true);
        table.AddHandler(GridViewColumnHeader.ClickEvent,new RoutedEventHandler((sender,e)=>
        {
            if(e.OriginalSource is not GridViewColumnHeader header)return;
            string property=header.Tag as string??(header.Column?.DisplayMemberBinding as Binding)?.Path.Path;
            if(property==null)return;
            if(ReferenceEquals(table.ItemsSource,processItems))property=property switch{"Percent"=>"SortUsage","MemoryText"=>"Memory","HandlesText"=>"Handles",_=>property};
            // I/O rates sort by their value, not their text
            else if(table.ItemsSource is PerformanceIoTableRow[])property=property switch{"ReadText"=>"Read","WriteText"=>"Write","TotalText"=>"Total",_=>property};
            sortDirection=sortProperty==property&&sortDirection==ListSortDirection.Descending?ListSortDirection.Ascending:ListSortDirection.Descending;sortProperty=property;SortRows();
        }));
        Grid.SetRow(table,4);grid.Children.Add(table);
        historyStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Grid.SetRow(historyStatus,5);grid.Children.Add(historyStatus);
        historyStatus.TextWrapping=TextWrapping.NoWrap;historyStatus.TextTrimming=TextTrimming.CharacterEllipsis;
        void FitAnalysis()
        {
            // Star rows need a finite height even inside the small-window
            // scroller, preserving table virtualization and the whole timeline.
            grid.Height=Math.Max(analysisScroll.ActualHeight,(appCharts.IsVisible||selected==Drive?290:180)+110+heading.ActualHeight+controls.ActualHeight+detailBar.ActualHeight+historyStatus.ActualHeight+48);
        }
        analysisScroll.Content=grid;analysisScroll.SizeChanged+=(_,_)=>FitAnalysis();controls.SizeChanged+=(_,_)=>FitAnalysis();
        details.Child=analysisScroll;ready=true;ChangedAnalysis();
    }
    static Button Action(string label,Action click)
    {
        var button=new Button{Content=label,MinHeight=32};button.SetResourceReference(StyleProperty,"AuxiliaryAction");button.Click+=(_,_)=>click();return button;
    }
    // MONITOR-26: sort and filter are applied when they change, not per sample. Every
    // reapplication resets the view, and a reset rebuilds the table's UI Automation
    // subtree, which costs heavily whenever an accessibility client listens. The live
    // process table is ordered in its source collection (OrderProcessItems): WPF live
    // sorting moved about 160 of 372 rows per sample, each move rebuilding a row
    // container and raising automation structure events, even for rows whose order
    // had not changed. Live filtering keeps pinned rows and late metadata current.
    ICollectionView appliedView;string appliedShape;
    void SortRows(bool force=false)
    {
        if(table.ItemsSource==null)return;
        var view=CollectionViewSource.GetDefaultView(table.ItemsSource);
        bool processes=ReferenceEquals(table.ItemsSource,processItems);
        string shape=string.Join("|",processes,selected,sortProperty,sortDirection,processFilter.Text.Trim(),processColumns["ExecutablePath"],processColumns["CommandLine"]);
        if(!force&&ReferenceEquals(view,appliedView)&&shape==appliedShape)return;
        appliedView=view;appliedShape=shape;
        if(processes&&view is ICollectionViewLiveShaping live&&live.CanChangeLiveFiltering)
        {
            if(live.CanChangeLiveSorting)live.IsLiveSorting=false;live.IsLiveFiltering=true;
            if(live.LiveFilteringProperties.Count==0)foreach(string property in new[]{"Pinned","ExecutablePath","CommandLine"})live.LiveFilteringProperties.Add(property);
        }
        ApplyView(view,processes);
        if(processes)OrderProcessItems();
    }
    void ApplyView(ICollectionView view,bool processes)
    {
        using var defer=view.DeferRefresh();view.SortDescriptions.Clear();
        string filter=processFilter.Text.Trim();
        view.Filter=filter.Length==0||selected is not (Cpu or Ram)?null:processes?item=>item is PerformanceProcessRow row&&(row.Pinned||row.Process.Contains(filter,StringComparison.OrdinalIgnoreCase)||row.Pid.ToString().Contains(filter,StringComparison.OrdinalIgnoreCase)||(processColumns["ExecutablePath"]&&row.ExecutablePath.Contains(filter,StringComparison.OrdinalIgnoreCase))||(processColumns["CommandLine"]&&row.CommandLine.Contains(filter,StringComparison.OrdinalIgnoreCase)))
            // Recorded rows: process facts must match; metric/event rows without a PID stay.
            :item=>item is not PerformanceFact fact||fact.Pid==null||ProcessMatches(filter,fact.Name,fact.Pid);
        // MONITOR-28: a pinned process's I/O rows stay above the others whatever the column sorted
        if(!processes&&sortProperty!=null&&!Historical&&selected>=Drive)view.SortDescriptions.Add(new("Pinned",ListSortDirection.Descending));
        if(!processes&&sortProperty!=null)view.SortDescriptions.Add(new(sortProperty,sortDirection));
    }
    // Pinned first, then the chosen column (default: CPU or RAM use, descending), then name,
    // PID and start time, the same order the view's sort descriptions gave.
    int CompareProcessRows(PerformanceProcessRow a,PerformanceProcessRow b,System.Reflection.PropertyInfo key)
    {
        int c=b.Pinned.CompareTo(a.Pinned);if(c!=0)return c;
        if(key!=null)
        {
            object x=key.GetValue(a),y=key.GetValue(b);
            c=x is string s&&y is string t?string.Compare(s,t,StringComparison.CurrentCulture):System.Collections.Comparer.Default.Compare(x,y);
            if(sortProperty==null||sortDirection==ListSortDirection.Descending)c=-c;
            if(c!=0)return c;
        }
        c=string.Compare(a.Process,b.Process,StringComparison.CurrentCulture);if(c!=0)return c;
        c=a.Pid.CompareTo(b.Pid);return c!=0?c:a.Started.CompareTo(b.Started);
    }
    // Moves only the rows outside the longest run already in order, each directly after its
    // ordered predecessor: one changed row is one Move, and unchanged rows stay in place.
    void OrderProcessItems()
    {
        int n=processItems.Count;if(n<2)return;
        var key=typeof(PerformanceProcessRow).GetProperty(sortProperty??(selected==Ram?"Memory":"SortUsage"));
        var target=processItems.OrderBy(x=>x,Comparer<PerformanceProcessRow>.Create((a,b)=>CompareProcessRows(a,b,key))).ToArray();
        var rank=new Dictionary<PerformanceProcessRow,int>(n);for(int i=0;i<n;i++)rank[target[i]]=i;
        var ranks=processItems.Select(x=>rank[x]).ToArray();
        // Longest increasing subsequence of the current ranks (patience sorting).
        var tails=new List<int>();var previous=new int[n];
        for(int i=0;i<n;i++)
        {
            int lo=0,hi=tails.Count;
            while(lo<hi){int mid=(lo+hi)/2;if(ranks[tails[mid]]<ranks[i])lo=mid+1;else hi=mid;}
            previous[i]=lo>0?tails[lo-1]:-1;
            if(lo==tails.Count)tails.Add(i);else tails[lo]=i;
        }
        if(tails.Count==n)return;
        var keep=new HashSet<int>();for(int i=tails[^1];i>=0;i=previous[i])keep.Add(ranks[i]);
        for(int t=0;t<n;t++)
        {
            if(keep.Contains(t))continue;
            int from=processItems.IndexOf(target[t]),to=0;
            if(t>0){int p=processItems.IndexOf(target[t-1]);to=from<p?p:p+1;}
            if(from!=to)processItems.Move(from,to);
        }
    }
    void ChangedAnalysis()
    {
        appChartCancel?.Cancel();appCharts.Visibility=Visibility.Collapsed;analysisGraph.Visibility=Visibility.Visible;displayedApp=null;displayedResult=null;
        if(!ready)return;historyCancel?.Cancel();SetDetailKind();appFilter.Visibility=analysisKind.SelectedIndex==4?Visibility.Visible:Visibility.Collapsed;
        threshold.Visibility=analysisKind.SelectedIndex==3?Visibility.Visible:Visibility.Collapsed;
        sortProperty=null;if(Historical)Unpause();if(Historical&&selected>=0)_ = LoadHistory();else {ConfigureTable();Refresh();}
        UpdateHistoryStatus();
    }
    void UpdateHistoryStatus()
    {
        // Only a recording problem earns the line; the normal retention settings live in Settings.
        historyStatus.Text=monitor.HistoryIssue??"";
        historyStatus.ToolTip=monitor.HistoryIssue;
        historyStatus.Visibility=monitor.HistoryIssue is null?Visibility.Collapsed:Visibility.Visible;
    }
    void UpdateAnalysisGraph()
    {
        UpdateHistoryStatus();if(Historical||selected<0)return;
        var source=paused?frozenGraph:graphs[selected];string filter=GraphFilter;
        if(filter.Length==0)analysisGraph.SetLive(source);
        else{analysisGraph.SetHistory(FilteredLive(paused?frozenApps:monitor.ProcessHistory(),filter),100,source.GapSeconds);analysisGraph.SetEvents([]);}
        SortRows();
    }
    // Sum of the matching processes per sample: CPU percent, or working sets as a share of physical RAM.
    (DateTimeOffset,double?)[] FilteredLive(PerformanceProcessSnapshot[] snapshots,string filter)
    {
        bool ram=selected==Ram;double total=monitor.Latest?.Ram?.Total??0;
        return snapshots.Select(snapshot=>
        {
            double sum=0;foreach(var app in snapshot.Apps)if(ProcessMatches(filter,app.Process,app.Pid))sum+=ram?app.Memory:app.Usage;
            return(snapshot.Time,ram?total>0?sum*100/total:(double?)null:sum);
        }).ToArray();
    }
    void Pause()
    {
        if(selected<0||Historical)return;
        paused=true;pausedAt=DateTimeOffset.Now;frozenApps=monitor.ProcessHistory();frozenGraph=new();graphs[selected].CopyTo(frozenGraph);PauseLabel();
    }
    void Unpause(){if(!paused)return;paused=false;frozenApps=null;frozenGraph=null;PauseLabel();}
    void PauseLabel()
    {
        pauseButton.Content=paused?"":"";string name=paused?"Resume live analysis":"Pause live analysis";
        pauseButton.ToolTip=name;AutomationProperties.SetName(pauseButton,name);
    }
    void ProcessFilterChanged()
    {
        SortRows();if(selected is not (Cpu or Ram))return;
        if(!Historical)UpdateAnalysisGraph();
        // Recorded activity is re-read once typing settles.
        else if(analysisKind.SelectedIndex==0&&investigationMoment==null&&selectedEvents==null&&investigationFrom==null){filterDelay.Stop();filterDelay.Start();}
    }
    void ClearInvestigation(){investigationMoment=investigationFrom=investigationTo=null;selectedEvents=null;analysisGraph.ClearSelection();}
    async Task ReadHover(Task previous,DateTimeOffset time,CancellationTokenSource cancellation)
    {
        await previous;
        try
        {
            if(cancellation.IsCancellationRequested||disposed||selected<0||selected==Folder)return;
            string metric=selected switch{Ram=>"ram",Gpu=>"gpu",Drive=>"disk",_=>"cpu"};
            var query=new PerformanceQuery(Metric:metric,Device:selected==Gpu?gpu:selected==Drive?diskNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture):null);
            var apps=includeLiveHistory?monitor.ProcessHistory():null;
            var work=Task.Run(()=>PerformanceInvestigation.Moment(query,time,cancellation.Token,historySource,apps),cancellation.Token);hoverWork=work;
            var moment=await work;if(!cancellation.IsCancellationRequested&&!disposed)analysisGraph.SetMoment(moment,metric);
        }
        catch(OperationCanceledException)when(cancellation.IsCancellationRequested){}
        catch(Exception ex)when(ex is ArgumentException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {if(!cancellation.IsCancellationRequested&&!disposed)analysisGraph.SetMoment(new(time,null,[],"History unavailable: "+ex.Message),"cpu");}
        finally{if(!ReferenceEquals(hoverCancel,cancellation))cancellation.Dispose();}
    }
    void ResetInvestigation()
    {
        ClearInvestigation();historyEnd=null;historyWindow=null;Unpause();
        changingRange=true;try{range.SelectedIndex=0;}finally{changingRange=false;}
        SetDetailKind();if(Historical)_ = LoadHistory();else{ConfigureTable();Refresh();}
    }
    void MoveHistory(int direction)
    {
        var span=historyWindow??TimeSpan.FromMinutes(RangeMinutes());
        var end=historyEnd??analysisGraph.To??DateTimeOffset.UtcNow;
        historyEnd=end+span*direction;if(historyEnd>DateTimeOffset.UtcNow)historyEnd=DateTimeOffset.UtcNow;
        ClearInvestigation();SetDetailKind();_ = LoadHistory();
    }
    // MONITOR-35: the steps between 15 minutes and 24 hours. Index 0 follows the live hour; the last is a graph selection.
    static readonly string[] Ranges=["Rolling hour","Last 15 minutes","Last 30 minutes","Last hour","Last 3 hours","Last 8 hours","Last 24 hours","Last 7 days","Last 30 days","Selected interval"];
    static readonly int[] Minutes=[60,15,30,60,180,480,1440,10080,43200];
    internal const int LastHourRange=3,SelectedRange=9;
    int RangeMinutes()=>range.SelectedIndex==SelectedRange?Math.Clamp((int)Math.Ceiling((historyWindow??TimeSpan.FromHours(1)).TotalMinutes),1,43200):Minutes[Math.Clamp(range.SelectedIndex,0,Minutes.Length-1)];
    void ShowEventsInTable(PerformanceFact[] events){investigationFrom=investigationTo=null;selectedEvents=events;investigationMoment=null;SetDetailKind();_ = LoadHistory();}
    Task LoadHistory()
    {
        historyCancel?.Cancel();var previous=historyQuery;var cancellation=new CancellationTokenSource();historyCancel=cancellation;
        return historyQuery=ReadHistory(previous,cancellation);
    }
    async Task ReadHistory(Task previous,CancellationTokenSource cancellation)
    {
        await previous;
        try
        {
            if(cancellation.IsCancellationRequested||disposed||selected<0)return;
            if(selected==Folder){detailState.Text="Folder/file activity is live only; no background folder I/O history is retained.";table.ItemsSource=null;analysisGraph.Set([]);return;}
            if(selected==Drive&&diskNumber==null){detailState.Text="Physical-drive history is unavailable for this path.";table.ItemsSource=null;analysisGraph.Set([]);analysisGraph.SetDrive([]);return;}
            string metric=selected switch{Ram=>"ram",Gpu=>"gpu",Drive=>"disk",_=>"cpu"};
            string tool=analysisKind.SelectedIndex switch{2=>"get_top_processes",3=>"find_spikes",4=>"get_app_history",5=>"get_events",_=>"get_usage_summary"};
            if(!double.TryParse(threshold.Text,out double limit))throw new ArgumentException("Enter a numeric spike threshold");
            int minutes=RangeMinutes();
            var to=historyEnd??DateTimeOffset.UtcNow;
            var query=new PerformanceQuery(tool,minutes,metric,selected==Gpu?gpu:selected==Drive?diskNumber.Value.ToString(System.Globalization.CultureInfo.InvariantCulture):null,appFilter.Text,limit,500,investigationFrom??to-(historyWindow??TimeSpan.FromMinutes(minutes)),investigationTo??to);
            var moment=investigationMoment;var events=selectedEvents;bool selectedRange=investigationFrom.HasValue;
            if(selectedRange&&analysisKind.SelectedIndex==0&&selected!=Drive)query=query with{Tool="get_top_processes"};
            // Freeze one shared-sampler snapshot for this request. No second
            // collector, recording setting, or live/recorded source switch.
            var live=includeLiveHistory?monitor.History():null;
            var apps=includeLiveHistory?monitor.ProcessHistory():null;
            detailState.Text="Reading available history…";
            int kind=analysisKind.SelectedIndex;
            string filter=kind==0&&metric is "cpu" or "ram"?GraphFilter:"";long ramTotal=monitor.Latest?.Ram?.Total??0;
            var work=Task.Run(async()=>
            {
                if(kind>=6)return(Result:await ReadAdoption(kind,query,cancellation.Token,live,apps),Timeline:(PerformanceTimelineData)null,Moment:(PerformanceMoment)null,Filtered:((DateTimeOffset,double?)[])null);
                if(moment is {} time)
                {
                    var snapshot=PerformanceInvestigation.Moment(query,time,cancellation.Token,historySource,apps);
                    return (Result:new PerformanceResult(snapshot.Status,snapshot.Apps,[],snapshot.Apps.Length,false),Timeline:metric=="disk"?PerformanceInvestigation.Read(query,cancellation.Token,historySource,live,apps):null,Moment:snapshot,Filtered:((DateTimeOffset,double?)[])null);
                }
                if(events!=null)return(Result:new PerformanceResult("Recorded events / sampled threshold spikes · select another graph moment to inspect contemporaneous apps.",events,[],events.Length,false),Timeline:metric=="disk"?PerformanceInvestigation.Read(query,cancellation.Token,historySource,live,apps):null,Moment:(PerformanceMoment)null,Filtered:((DateTimeOffset,double?)[])null);
                var result=PerformanceHistory.Query(query,cancellation.Token,historySource,live,apps);
                var timeline=selectedRange?null:PerformanceInvestigation.Read(query,cancellation.Token,historySource,live,apps);
                // MONITOR-25: with a process filter the activity line sums only the recorded matching processes.
                var filtered=timeline!=null&&filter.Length>0?PerformanceHistory.FilteredActivity(metric,filter,query.From.Value,query.To.Value,ramTotal,cancellation.Token,historySource,apps):null;
                return(Result:result,Timeline:timeline,Moment:(PerformanceMoment)null,Filtered:filtered);
            },cancellation.Token);historyWork=work;var loaded=await work;var result=loaded.Result;
            if(cancellation.IsCancellationRequested||disposed)return;
            displayedQuery=query;displayedResult=result;displayedApp=null;
            table.View=PerformanceCells.HistoryView(moment.HasValue,metric);table.ItemsSource=result.Rows;sortProperty=null;SortRows();
            if(kind==4&&result.Rows.Length>0)table.SelectedIndex=0;
            if(loaded.Moment is {} snapshot)analysisGraph.SetMoment(snapshot,metric);
            if(loaded.Timeline is {} timeline)
            {
                analysisGraph.SetHistory(loaded.Filtered??timeline.Activity.Points.Select(x=>(x.Time,x.Peak??x.Value)).ToArray(),metric=="disk"?0:100,Math.Max(15,(query.To.Value-query.From.Value).TotalSeconds/600*2));
                analysisGraph.SetEvents(timeline.Events);
            }
            if(selected==Drive&&kind==0)
            {
                var activity=loaded.Timeline?.Activity??result;
                analysisGraph.SetHistory(activity.Points.Select(x=>(x.Time,x.Peak??x.Value)).ToArray(),0,Math.Max(15,(query.To.Value-query.From.Value).TotalSeconds/600*2));
                analysisGraph.SetDrive(activity.DrivePoints);
            }
            string status=loaded.Timeline is {}?$"{query.From.Value.ToLocalTime():g} – {query.To.Value.ToLocalTime():g} · "+(loaded.Filtered!=null?$"graph sums recorded processes matching “{filter}”":"observed peaks")+"; gaps retained":result.Status;
            detailState.Text=(selectedRange?$"Selected {query.From.Value.ToLocalTime():g} – {query.To.Value.ToLocalTime():g} · ":"")+status+(result.Truncated?$" Showing {result.Rows.Length:N0} of {result.Total:N0} rows; refine the range.":"")+(loaded.Timeline is {EventCount:>0} rail?$" · {rail.Events.Length:N0} of {rail.EventCount:N0} markers":"");
        }
        catch(OperationCanceledException)when(cancellation.IsCancellationRequested){}
        catch(Exception ex)when(ex is ArgumentException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {if(!cancellation.IsCancellationRequested&&!disposed){detailState.Text="History unavailable: "+ex.Message;table.ItemsSource=null;analysisGraph.Set([]);}}
        finally {if(!ReferenceEquals(historyCancel,cancellation))cancellation.Dispose();}
    }
}
