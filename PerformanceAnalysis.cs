using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FileExplorer;

internal sealed partial class PerformancePanel
{
    internal Border Analysis=>details;
    readonly ScrollViewer analysisScroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    internal event Action AnalysisChanged;
    readonly PerformanceTimeline analysisGraph=new(){MinHeight=180,Margin=new(0,12,0,12)};
    readonly ComboBox range=new(){MinWidth=130};
    readonly TextBox threshold=new(){Width=150,Text="80",Tag="%",ToolTip="Events lists the moments the usage went over this value; press Enter to apply"};
    DockPanel detailBar;PerformanceDetailBar detailView;
    readonly TextBlock historyStatus=new(){TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new(0,8,0,0)};
    readonly FileExplorer.GraphicsCards.GraphicsCardView graphicsCardView=new();
    readonly FileExplorer.Tuning.TuningCards tuning=new();
    CancellationTokenSource historyCancel;Task historyQuery=Task.CompletedTask,historyWork=Task.CompletedTask;
    CancellationTokenSource hoverCancel;Task hoverQuery=Task.CompletedTask,hoverWork=Task.CompletedTask;
    bool ready;string sortProperty;ListSortDirection sortDirection;
    string historySource;bool includeLiveHistory=true;
    DateTimeOffset? investigationMoment,investigationFrom,investigationTo,historyEnd;
    bool changingRange,selectionFollows,restoringRows;
    PerformanceFact[] selectedEvents;
    // MONITOR-38: Graph, Events and App are a segmented pill like the network view's; the table bar's
    // Window / Right now pill switches the Graph view's table between the window and the live second.
    readonly Button[] viewButtons=[new(),new(),new()];int analysisView;
    readonly Button windowButton=new(),rightNowButton=new();bool rightNow;Border tableModes;
    Button nowButton,exportButton;
    // MONITOR-36: every range follows now; Previous, a selection away from now or Pause freezes it.
    readonly DispatcherTimer followTimer=new();DateTimeOffset? shownTo;
    string historyText="",liveNote="",tableShape;
    (DateTimeOffset At,string Source,List<Boot> Boots,string Changed) eventsContext;
    // MONITOR-25: Pause freezes the analysis graph and table (cards keep updating).
    Button pauseButton;bool paused;DateTimeOffset pausedAt;PerformanceGraph frozenGraph;
    readonly DispatcherTimer filterDelay=new(){Interval=TimeSpan.FromMilliseconds(350)};
    string GraphFilter=>selected is Cpu or Ram?processFilter.Text.Trim():"";
    static bool ProcessMatches(string filter,string name,int? pid)=>name?.Contains(filter,StringComparison.OrdinalIgnoreCase)==true||pid?.ToString(System.Globalization.CultureInfo.InvariantCulture)==filter;
    // The table shows live rows (the Right now list, drive and folder file I/O); otherwise it comes from history.
    internal bool TableLive=>selected==Folder||analysisView==0&&investigationMoment==null&&selectedEvents==null&&(selected==Drive||rightNow&&investigationFrom==null&&selected is Cpu or Ram or Gpu);
    internal bool Historical=>!TableLive;
    bool Following=>historyEnd==null&&!paused;
#if DEBUG
    internal void RefreshForVerification()=>Refresh();
    internal async Task HistoryForVerification(int view)
    {
        ClearInvestigation();historyEnd=null;Unpause();rightNow=false;MarkTableMode();
        changingRange=true;try{range.SelectedIndex=LastHourRange;}finally{changingRange=false;}
        SetView(view);await historyQuery;
    }
    internal string HistoryTextForVerification=>detailState.Text;
    internal (bool Picker,string Title,int Adapters) GpuHeaderForVerification=>(gpuPicker.Visibility==Visibility.Visible,detailTitle.Text,monitor.Latest?.Gpus.Length??0);
    internal PerformanceDetailBar.Shown DetailBarForVerification(string text){detailState.Text=text;UpdateLayout();return detailView.ForVerification();}
    // MONITOR-32: fixture rows in the real investigation table, frozen as history so live refreshes leave them.
    internal ListView FactsForVerification(PerformanceFact[] rows,PerformanceCells.Kind kind,string metric,string text){historyCancel?.Cancel();followTimer.Stop();historyEnd??=DateTimeOffset.Now;selectedEvents??=rows;table.View=PerformanceCells.HistoryView(kind,metric,rows);table.ItemsSource=rows;detailState.Text=text;return table;}
    internal void EndFactsForVerification(){historyEnd=null;selectedEvents=null;table.ItemsSource=null;detailState.Text="";ConfigureTable();Refresh();}
    internal int HistoryRowsForVerification=>table.Items.Count;
    // The Right now table and the last hour, as the live analysis was before MONITOR-36.
    internal void LiveForVerification()
    {
        ClearInvestigation();historyEnd=null;Unpause();
        changingRange=true;try{range.SelectedIndex=LastHourRange;}finally{changingRange=false;}
        rightNow=true;MarkTableMode();SetView(0);
    }
    internal string[] RangesForVerification=>((string[])range.ItemsSource).ToArray();
    internal int RangeMinutesForVerification(int index){changingRange=true;try{range.SelectedIndex=index;}finally{changingRange=false;}return RangeMinutes();}
    internal bool AnalysisLayoutForVerification=>analysisGraph.ActualHeight>=60&&table.ActualHeight>=80&&table.ActualHeight<details.ActualHeight;
    internal PerformanceTimeline TimelineForVerification=>analysisGraph;
    internal double TuningHeightForVerification=>tuning.ActualHeight;
    internal void SetHistorySourceForVerification(string source,bool live=false){historySource=source;includeLiveHistory=source==null||live;eventsContext=default;}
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
    // MONITOR-36..38
    internal bool FollowingForVerification=>Following&&followTimer.IsEnabled;
    internal TimeSpan FollowIntervalForVerification=>followTimer.Interval;
    internal Task FollowTickForVerification(){followTimer.Stop();_ = LoadHistory(true);return historyQuery;}
    internal string[] ViewsForVerification=>viewButtons.Where(x=>x.Visibility==Visibility.Visible).Select(x=>AutomationProperties.GetName(x)).ToArray();
    internal int ViewForVerification=>analysisView;
    internal Task ViewSetForVerification(int view){SetView(view);return historyQuery;}
    internal string[] ExportFormatsForVerification=>exportButton.ContextMenu.Items.Cast<MenuItem>().Select(x=>(string)x.Header).ToArray();
    internal int AnalysisButtonsForVerification(string name)=>Buttons(details).Count(x=>AutomationProperties.GetName(x)==name);
    static IEnumerable<Button> Buttons(DependencyObject parent)
    {
        if(parent is ContentControl {Content:DependencyObject content}&&parent is not Button)foreach(var nested in Buttons(content))yield return nested;
        if(parent is Decorator {Child:{} child}&&parent is not Button){if(child is Button button)yield return button;foreach(var nested in Buttons(child))yield return nested;}
        if(parent is Panel panel)foreach(UIElement item in panel.Children){if(item is Button button)yield return button;foreach(var nested in Buttons(item))yield return nested;}
    }
    internal Task RightNowForVerification(bool on){SetRightNow(on);return historyQuery;}
    // S180 (MONITOR-39 to MONITOR-43).
    internal string[] HeadersForVerification=>table.View is GridView grid?grid.Columns.Select(c=>c.Header is GridViewColumnHeader h?h.Content as string:c.Header as string).ToArray():[];
    internal PerformanceDetailBar.Shown DetailShownForVerification{get{UpdateLayout();return detailView.ForVerification();}}
    internal (bool Shown,string Unit,bool Styled) ThresholdForVerification=>(threshold.Visibility==Visibility.Visible,threshold.Tag as string,ReferenceEquals(threshold.Style,TryFindResource("PerformanceThreshold")));
    internal (bool EndShown,bool HandleTypesShown,bool ColumnsLast) RightNowBarForVerification=>(endProcessButton.Visibility==Visibility.Visible,handleTypesButton.Visibility==Visibility.Visible,
        columnsButton.Parent is Panel tools&&tools.Children.IndexOf(columnsButton)==tools.Children.Count-1&&columnsButton.Visibility==Visibility.Visible);
    internal bool LiveTableForVerification=>ReferenceEquals(table.ItemsSource,processItems)||selected==Gpu&&TableLive;
    internal object SelectedRowForVerification{get=>table.SelectedItem;set=>table.SelectedItem=value;}
    internal object[] RowsForVerification=>table.Items.Cast<object>().ToArray();
    internal bool NowShownForVerification=>nowButton.Visibility==Visibility.Visible;
    internal void SetProcessFilterForVerification(string text){processFilter.Text=text;filterDelay.Stop();}
#endif
    void BuildAnalysis()
    {
        details.SetResourceReference(StyleProperty,"StatCard");details.Padding=new Thickness(16,48,16,14);
        var grid=new Grid();
        foreach(var height in new[]{GridLength.Auto,GridLength.Auto,new GridLength(3,GridUnitType.Star),GridLength.Auto,GridLength.Auto,new GridLength(2,GridUnitType.Star),GridLength.Auto})grid.RowDefinitions.Add(new(){Height=height});
        // Back to files is the window's caption button (issue 112).
        var heading=new DockPanel();
        detailTitle.FontSize=18;detailTitle.VerticalAlignment=VerticalAlignment.Center;
        var title=new StackPanel();var category=new TextBlock{Text="System analysis",FontSize=11};category.SetResourceReference(TextBlock.ForegroundProperty,"Muted");title.Children.Add(category);title.Children.Add(detailTitle);BuildDriveHeader(title);BuildProcessHeader(title);heading.Children.Add(title);
        grid.Children.Add(heading);
        filterDelay.Tick+=(_,_)=>{filterDelay.Stop();if(selected>=0&&selected<Folder)_ = LoadHistory();};
        // MONITOR-38: the network view's bar. The process filter and the drive's choices at the left,
        // the views in the middle, the range, Export and the history settings at the right.
        var bar=new Grid{Margin=new(0,10,0,0)};
        bar.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});bar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});bar.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        var left=new WrapPanel{VerticalAlignment=VerticalAlignment.Top};var right=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top};
        Grid.SetColumn(right,2);bar.Children.Add(left);bar.Children.Add(right);
        Grid.SetRow(bar,1);grid.Children.Add(bar);
        void Add(Panel panel,Control control,string name)
        {
            control.Margin=new Thickness(0,0,8,6);control.MinHeight=32;AutomationProperties.SetName(control,name);control.ToolTip??=name;
            if(control is ComboBox)control.SetResourceReference(StyleProperty,"PreviewClipCombo");
            if(control is TextBox)control.SetResourceReference(StyleProperty,"PerformanceFilter");
            panel.Children.Add(control);
        }
        BuildProcessControls();
        processFilter.Width=200;left.Children.Add(processFilter);processFilter.Margin=new Thickness(0,0,8,6);processFilter.MinHeight=32;
        gpuPicker.Visibility=Visibility.Collapsed;Add(left,gpuPicker,"GPU adapter");
        gpuPicker.SelectionChanged+=(_,_)=>{gpu=(gpuPicker.SelectedItem as GpuReading)?.Id;Refresh();if(ready&&selected==Gpu)_ = LoadHistory();};
        Add(left,threshold,"Spike threshold");threshold.SetResourceReference(StyleProperty,"PerformanceThreshold");
        enable.SetResourceReference(StyleProperty,"AuxiliaryAction");enable.Click+=async(_,_)=>await EnableIo();Add(left,enable,"Enable detailed I/O");
        // The views.
        string[] names=["Graph","Events","App"];string[] glyphs=["","",""];
        string[] tips=["The graph, and the processes over the window","Usage spikes, recorded events, Windows changes and insights over the window","One app's CPU, RAM and GPU over the window"];
        for(int i=0;i<3;i++){int view=i;NetworkSegment(viewButtons[i],glyphs[i],names[i],names[i]);viewButtons[i].ToolTip=tips[i];viewButtons[i].Click+=(_,_)=>SetView(view);}
        var views=NetworkPill(viewButtons);views.Margin=new Thickness(8,0,8,6);views.VerticalAlignment=VerticalAlignment.Top;Grid.SetColumn(views,1);bar.Children.Add(views);
        Button Glyph(string glyph,Action action){var button=Action(glyph,action);button.FontFamily=new("Segoe Fluent Icons");button.FontSize=13;button.Width=button.MinWidth=32;button.Padding=new Thickness(0);return button;}
        Add(right,Glyph("",()=>MoveHistory(-1)),"Previous time range");
        Add(right,Glyph("",()=>MoveHistory(1)),"Next time range");
        nowButton=Action("Now",ResetInvestigation);Add(right,nowButton,"Clear the selection and follow now");
        pauseButton=Glyph("",()=>{if(paused)Unpause();else Pause();if(selected==Folder)Refresh();else _ = LoadHistory();});Add(right,pauseButton,"Pause the analysis");
        FillRanges();Add(right,range,"Performance time range");
        // One Export menu instead of three buttons.
        exportButton=Glyph("",()=>{});var exportMenu=new ContextMenu();
        foreach(string format in new[]{"CSV","JSON","HTML"}){var item=new MenuItem{Header=format};item.Click+=(_,_)=>ExportAnalysis(format);exportMenu.Items.Add(item);}
        exportButton.ContextMenu=exportMenu;exportButton.Click+=(_,_)=>{exportMenu.PlacementTarget=exportButton;exportMenu.Placement=PlacementMode.Bottom;exportMenu.IsOpen=true;};
        Add(right,exportButton,"Export what is shown: CSV, JSON or HTML");
        BuildAdoptionControls();
        var historyMenu=new ContextMenu();
        var keep=new MenuItem{Header="Saved history retention"};historyMenu.Items.Add(keep);
        foreach(int days in new[]{1,7,30})
        {
            var item=new MenuItem{Header=days==1?"1 day":days+" days",IsCheckable=true,IsChecked=Settings.PerformanceRetention==days};keep.Items.Add(item);
            item.Click+=(_,_)=>{Settings.PerformanceRetention=days;foreach(MenuItem sibling in keep.Items)sibling.IsChecked=ReferenceEquals(sibling,item);Settings.Save();UpdateHistoryStatus();
                string before=range.SelectedItem as string;changingRange=true;try{FillRanges();}finally{changingRange=false;}
                if(range.SelectedItem as string!=before){ClearInvestigation();historyEnd=null;ChangedAnalysis();}};
        }
        var settings=Glyph("",()=>{});settings.ToolTip="History settings";
        settings.Click+=(_,_)=>{historyMenu.PlacementTarget=settings;historyMenu.IsOpen=true;};Add(right,settings,"History retention; collection and saving are automatic");
        bar.SizeChanged+=(_,_)=>{bool narrow=bar.ActualWidth<760;range.MinWidth=narrow?100:130;range.FontSize=narrow?11:12;processFilter.Width=narrow?130:200;};
        range.SelectionChanged+=(_,_)=>{if(changingRange)return;ClearInvestigation();historyEnd=null;ChangedAnalysis();};
        threshold.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){_ = LoadHistory();e.Handled=true;}};
        followTimer.Tick+=(_,_)=>FollowTick();
        analysisGraph.MomentSelected+=time=>{investigationFrom=investigationTo=null;investigationMoment=time;selectedEvents=null;rightNow=false;MarkTableMode();SetDetailKind();_ = LoadHistory();};
        analysisGraph.RangeSelected+=(from,to)=>
        {
            investigationMoment=null;selectedEvents=null;investigationFrom=from;investigationTo=to;rightNow=false;MarkTableMode();
            // A selection that ends at now moves along with it; one that ends earlier holds the graph still.
            var end=shownTo??DateTimeOffset.UtcNow;selectionFollows=Following&&to>=end-FollowSlack;
            if(!selectionFollows&&historyEnd==null&&!paused)historyEnd=end;
            SetDetailKind();_ = LoadHistory();
        };
        analysisGraph.EventsSelected+=ShowEventsInTable;
        BuildMarkerCard();
        // Selecting a spike or growth row investigates the apps recorded at its peak.
        table.SelectionChanged+=(_,_)=>{if(!restoringRows&&selectedEvents!=null&&table.SelectedItem is PerformanceFact fact&&PerformanceTimeline.Alerting(fact)&&fact.PeakAt!=default)analysisGraph.Investigate(fact.PeakAt);};
        analysisGraph.MomentHovered+=time=>{hoverCancel?.Cancel();var previous=hoverQuery;var cancellation=new CancellationTokenSource();hoverCancel=cancellation;hoverQuery=ReadHover(previous,time,cancellation);};
        analysisGraph.SelectionCleared+=ResetInvestigation;
        var plots=new Grid();plots.Children.Add(analysisGraph);plots.Children.Add(appCharts);Grid.SetRow(plots,2);grid.Children.Add(plots);
        // MONITOR-32: the detail line is a bar of a range pill and state chips; detailState keeps the whole sentence.
        // MONITOR-36: its Selected pill clears the selection.
        detailView=new PerformanceDetailBar(detailState,ResetInvestigation);
        // Pinned-process actions, the column chooser and the table's Window / Right now pill sit on the table's own bar.
        var tableTools=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(tableTools,Dock.Right);
        void Tool(Control control,string name){control.Margin=new Thickness(8,0,0,4);control.MinHeight=32;AutomationProperties.SetName(control,name);control.ToolTip??=name;tableTools.Children.Add(control);}
        Tool(handleTypesButton,"Show handle types of the pinned process");Tool(endProcessButton,"End the pinned process");
        NetworkSegment(windowButton,"","Window","Processes over the window");windowButton.ToolTip="Processes over the shown window or selection: average, peak and when";
        NetworkSegment(rightNowButton,"","Right now","Processes right now");rightNowButton.ToolTip="The live process list of the current second, with pin and end process";
        windowButton.Click+=(_,_)=>{if(rightNow)SetRightNow(false);};rightNowButton.Click+=(_,_)=>{if(!rightNow)SetRightNow(true);};
        tableModes=NetworkPill(windowButton,rightNowButton);tableModes.Margin=new Thickness(8,0,0,4);tableTools.Children.Add(tableModes);
        // MONITOR-43: the column chooser sits at the end of the bar, at the table's right edge.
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
        tuning.Children.Insert(0,graphicsCardView);Grid.SetRow(tuning,4);grid.Children.Add(tuning);
        Grid.SetRow(table,5);grid.Children.Add(table);
        historyStatus.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Grid.SetRow(historyStatus,6);grid.Children.Add(historyStatus);
        historyStatus.TextWrapping=TextWrapping.NoWrap;historyStatus.TextTrimming=TextTrimming.CharacterEllipsis;
        void FitAnalysis()
        {
            // Star rows need a finite height even inside the small-window
            // scroller, preserving table virtualization and the whole timeline.
            grid.Height=Math.Max(analysisScroll.ActualHeight,(appCharts.IsVisible||selected==Drive?290:180)+110+heading.ActualHeight+bar.ActualHeight+detailBar.ActualHeight+historyStatus.ActualHeight+48)+tuning.ActualHeight; // its cards push the table down, not the chart together
        }
        analysisScroll.Content=grid;analysisScroll.SizeChanged+=(_,_)=>FitAnalysis();bar.SizeChanged+=(_,_)=>FitAnalysis();tuning.SizeChanged+=(_,_)=>FitAnalysis();
        details.Child=analysisScroll;ready=true;MarkViews();MarkTableMode();ChangedAnalysis();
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
        string shape=string.Join("|",processes,selected,analysisView,sortProperty,sortDirection,processFilter.Text.Trim(),processColumns["ExecutablePath"],processColumns["CommandLine"]);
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
        // In the App view the filter names the app the query already asked for.
        view.Filter=filter.Length==0||selected is not (Cpu or Ram)||analysisView==2?null:processes?item=>item is PerformanceProcessRow row&&(row.Pinned||row.Process.Contains(filter,StringComparison.OrdinalIgnoreCase)||row.Pid.ToString().Contains(filter,StringComparison.OrdinalIgnoreCase)||(processColumns["ExecutablePath"]&&row.ExecutablePath.Contains(filter,StringComparison.OrdinalIgnoreCase))||(processColumns["CommandLine"]&&row.CommandLine.Contains(filter,StringComparison.OrdinalIgnoreCase)))
            // Recorded rows: process facts must match; metric/event rows without a PID stay.
            :item=>item is not PerformanceFact fact||fact.Pid==null||ProcessMatches(filter,fact.Name,fact.Pid);
        // MONITOR-28: a pinned process's I/O rows stay above the others whatever the column sorted
        if(!processes&&sortProperty!=null&&!Historical&&selected>=Drive)view.SortDescriptions.Add(new("Pinned",ListSortDirection.Descending));
        if(!processes&&sortProperty!=null)view.SortDescriptions.Add(new(sortProperty,sortDirection));
    }
    // Pinned first, then the chosen column (default: CPU or RAM use, descending), then name,
    // PID and start time, the same order the view's sort descriptions gave.
    static Comparison<PerformanceProcessRow> ProcessKeyComparer(string property)=>property switch
    {
        nameof(PerformanceProcessRow.Pid)=>(a,b)=>a.Pid.CompareTo(b.Pid),
        nameof(PerformanceProcessRow.Started)=>(a,b)=>a.Started.CompareTo(b.Started),
        nameof(PerformanceProcessRow.Process)=>(a,b)=>string.Compare(a.Process,b.Process,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.Usage)=>(a,b)=>a.Usage.CompareTo(b.Usage),
        nameof(PerformanceProcessRow.SortUsage)=>(a,b)=>a.SortUsage.CompareTo(b.SortUsage),
        nameof(PerformanceProcessRow.Memory)=>(a,b)=>a.Memory.CompareTo(b.Memory),
        nameof(PerformanceProcessRow.Percent)=>(a,b)=>string.Compare(a.Percent,b.Percent,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.MemoryText)=>(a,b)=>string.Compare(a.MemoryText,b.MemoryText,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.Pinned)=>(a,b)=>a.Pinned.CompareTo(b.Pinned),
        nameof(PerformanceProcessRow.Pin)=>(a,b)=>string.Compare(a.Pin,b.Pin,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.Observed)=>(a,b)=>a.Observed.CompareTo(b.Observed),
        nameof(PerformanceProcessRow.State)=>(a,b)=>string.Compare(a.State,b.State,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.Handles)=>(a,b)=>a.Handles.CompareTo(b.Handles),
        nameof(PerformanceProcessRow.HandlesText)=>(a,b)=>string.Compare(a.HandlesText,b.HandlesText,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.ExecutablePath)=>(a,b)=>string.Compare(a.ExecutablePath,b.ExecutablePath,StringComparison.CurrentCulture),
        nameof(PerformanceProcessRow.CommandLine)=>(a,b)=>string.Compare(a.CommandLine,b.CommandLine,StringComparison.CurrentCulture),
        _=>null
    };
    int CompareProcessRows(PerformanceProcessRow a,PerformanceProcessRow b,Comparison<PerformanceProcessRow> key)
    {
        int c=b.Pinned.CompareTo(a.Pinned);if(c!=0)return c;
        if(key!=null)
        {
            c=key(a,b);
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
        var key=ProcessKeyComparer(sortProperty??(selected==Ram?"Memory":"SortUsage"));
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
    // MONITOR-38: the drive page has Graph and Events; the folder page is live only.
    void MarkViews()
    {
        for(int i=0;i<3;i++)viewButtons[i].Tag=i==analysisView?"on":null;
        viewButtons[2].Visibility=selected==Drive?Visibility.Collapsed:Visibility.Visible;
    }
    void MarkTableMode(){windowButton.Tag=rightNow?null:"on";rightNowButton.Tag=rightNow?"on":null;}
    void SetView(int view)
    {
        if(selected==Drive&&view==2)view=0;
        analysisView=view;investigationMoment=null;selectedEvents=null;MarkViews();ChangedAnalysis();
    }
    void SetRightNow(bool on)
    {
        rightNow=on;MarkTableMode();
        if(on){investigationMoment=null;selectedEvents=null;if(investigationFrom!=null){investigationFrom=investigationTo=null;selectionFollows=false;analysisGraph.ClearSelection();}}
        sortProperty=null;SetDetailKind();ConfigureTable();Refresh();_ = LoadHistory();
    }
    void ChangedAnalysis()
    {
        appChartCancel?.Cancel();appCharts.Visibility=Visibility.Collapsed;analysisGraph.Visibility=Visibility.Visible;displayedApp=null;displayedResult=null;
        if(!ready)return;historyCancel?.Cancel();followTimer.Stop();SetDetailKind();MarkViews();
        threshold.Visibility=analysisView==1&&selected!=Folder?Visibility.Visible:Visibility.Collapsed;threshold.Tag=selected==Drive?"B/s":"%";
        if(selected!=Drive)analysisGraph.SetDrive(null);
        sortProperty=null;historyText=liveNote="";ConfigureTable();Refresh();
        if(selected>=0&&selected<Folder)_ = LoadHistory();
        UpdateHistoryStatus();
    }
    void UpdateHistoryStatus()
    {
        // Only a recording problem earns the line; the normal retention settings live in Settings.
        historyStatus.Text=monitor.HistoryIssue??"";
        historyStatus.ToolTip=monitor.HistoryIssue;
        historyStatus.Visibility=monitor.HistoryIssue is null?Visibility.Collapsed:Visibility.Visible;
    }
    // Only the folder page draws its live samples; every other page reads history (MONITOR-36).
    void UpdateAnalysisGraph()
    {
        UpdateHistoryStatus();if(selected!=Folder)return;
        analysisGraph.SetLive(paused?frozenGraph:graphs[Folder]);
    }
    void Pause()
    {
        if(selected<0||historyEnd!=null)return;
        paused=true;pausedAt=DateTimeOffset.Now;followTimer.Stop();
        if(selected==Folder){frozenGraph=new();graphs[Folder].CopyTo(frozenGraph);}
        PauseLabel();
    }
    void Unpause(){if(!paused)return;paused=false;frozenGraph=null;PauseLabel();}
    void PauseLabel()
    {
        pauseButton.Content=paused?"":"";string name=paused?"Resume the analysis":"Pause the analysis";
        pauseButton.ToolTip=name;AutomationProperties.SetName(pauseButton,name);
    }
    // Now is offered only when there is something to return from.
    void UpdateNavigation()
    {
        bool history=selected>=0&&selected<Folder;
        nowButton.Visibility=history&&(historyEnd!=null||paused||investigationFrom!=null||investigationMoment!=null||selectedEvents!=null)?Visibility.Visible:Visibility.Collapsed;
        pauseButton.Visibility=historyEnd==null?Visibility.Visible:Visibility.Collapsed;
        range.IsEnabled=history;
        tableModes.Visibility=selected is Cpu or Ram or Gpu&&analysisView==0?Visibility.Visible:Visibility.Collapsed;
    }
    void ProcessFilterChanged()
    {
        SortRows();
        // The graph and the App view are read again from history once typing settles.
        if(selected is Cpu or Ram||selected==Gpu&&analysisView==2){filterDelay.Stop();filterDelay.Start();}
    }
    void ClearInvestigation(){investigationMoment=investigationFrom=investigationTo=null;selectedEvents=null;selectionFollows=false;analysisGraph.ClearSelection();}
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
        ClearInvestigation();historyEnd=null;Unpause();
        SetDetailKind();ConfigureTable();Refresh();if(selected>=0&&selected<Folder)_ = LoadHistory();
    }
    // Previous and Next move a selection by its own length, or else the window by the range; moving back
    // freezes the graph, and reaching now follows again.
    void MoveHistory(int direction)
    {
        if(selected<0||selected>=Folder)return;
        var now=DateTimeOffset.UtcNow;var span=TimeSpan.FromMinutes(RangeMinutes());Unpause();
        if(investigationFrom is {} from&&investigationTo is {} to)
        {
            var length=to-from;from+=length*direction;to+=length*direction;
            if(to>now){from-=to-now;to=now;}
            investigationFrom=from;investigationTo=to;investigationMoment=null;selectedEvents=null;
            var end=historyEnd??shownTo??now;
            if(from<end-span||to>end)end=to;
            selectionFollows=to>=now-FollowSlack;historyEnd=selectionFollows?null:end;
            analysisGraph.MoveSelection(from,to);
        }
        else
        {
            var end=(historyEnd??shownTo??now)+span*direction;
            historyEnd=end>=now-FollowSlack?null:end;ClearInvestigation();
        }
        SetDetailKind();_ = LoadHistory();
    }
    // MONITOR-36, MONITOR-46: the shared windows up to the days the history keeps; every one follows now, and the
    // picker opens on 3 hours.
    void FillRanges()=>TimeWindows.Fill(range,TimeSpan.FromDays(Math.Clamp(Settings.PerformanceRetention,1,30)));
    internal const int LastHourRange=2;
    int RangeMinutes()=>(int)TimeWindows.Span(range).TotalMinutes;
    // A selection within this distance of the window's end is "at now".
    TimeSpan FollowSlack=>TimeSpan.FromSeconds(Math.Max(15,RangeMinutes()*60/300d));
    // Read again every window/720 seconds: 2 s for 15 minutes, 5 s for the hour, a minute from 12 hours.
    TimeSpan FollowInterval=>TimeSpan.FromSeconds(Math.Max(analysisView==1?30:0,Math.Clamp(RangeMinutes()*60/720d,2,60)));
    void ScheduleFollow()
    {
        followTimer.Stop();
        if(disposed||!Following||selected<0||selected>=Folder)return;
        followTimer.Interval=FollowInterval;followTimer.Start();
    }
    void FollowTick()
    {
        followTimer.Stop();
        if(disposed||!Following||selected<0||selected>=Folder)return;
        // Minimized or hidden: look again shortly instead of reading for nobody.
        if(!Showing||!historyQuery.IsCompleted){followTimer.Interval=TimeSpan.FromSeconds(5);followTimer.Start();return;}
        _ = LoadHistory(true);
    }
    void ShowEventsInTable(PerformanceFact[] events){investigationFrom=investigationTo=null;selectedEvents=events;investigationMoment=null;SetDetailKind();_ = LoadHistory();}
    Task LoadHistory(bool tick=false)
    {
        historyCancel?.Cancel();followTimer.Stop();var previous=historyQuery;var cancellation=new CancellationTokenSource();historyCancel=cancellation;
        return historyQuery=ReadHistory(previous,cancellation,tick);
    }
    void ShowDetail()
    {
        string text=selected==Folder?(paused?$"Paused at {pausedAt:T} · cards keep updating; Resume or Now returns to live":liveNote)
            :TableLive&&liveNote.Length>0?historyText+(historyText.Length>0?" · ":"")+liveNote:historyText;
        if(detailState.Text!=text)detailState.Text=text;
        UpdateNavigation();
    }
    // Windows changes and the boot list for the Events view, read at most every ten minutes.
    async Task<(List<Boot> Boots,string Changed)> EventsContext(CancellationToken cancel)
    {
        if(eventsContext.At!=default&&eventsContext.Source==historySource&&DateTimeOffset.UtcNow-eventsContext.At<TimeSpan.FromMinutes(10))return(eventsContext.Boots,eventsContext.Changed);
        string changed=null;List<Boot> boots=[];
        // Fixture history never reads this PC's diagnostics.
        if(historySource==null)
        {
            changed=await PerformanceChanges.Check(monitor,cancel);
            // Boot facts need the administrator session; without it the insights leave boots out.
            boots=await ElevatedReads.Boots([],cancel)??[];
        }
        eventsContext=(DateTimeOffset.UtcNow,historySource,boots,changed);
        return(boots,changed);
    }
    static PerformanceResult Events(PerformanceQuery query,double limit,CancellationToken cancel,string source,PerformanceSample[] live,PerformanceProcessSnapshot[] apps,List<Boot> boots,string changed)
    {
        var spikes=PerformanceHistory.Query(query with{Tool="find_spikes",Threshold=limit},cancel,source,live,apps);
        var changes=PerformanceAdoptionFacts.Read(7,query,cancel,source,live,apps,changed,boots);
        var insights=PerformanceAdoptionFacts.Read(8,query,cancel,source,live,apps,null,boots);
        // MONITOR-40: a spike is a Usage spike row, so it carries the red Spike chip like the graph's markers; its metric leads the details.
        var rows=spikes.Rows.Select(x=>x with{Name="Usage spike",Details=x.Name+" · "+x.Details}).Concat(changes.Rows).Concat(insights.Rows).DistinctBy(x=>(x.Time,x.Name,x.Pid,x.Details)).OrderByDescending(x=>x.Time).ToArray();
        string what=query.Metric=="disk"?$"drive I/O above {MainWindow.Fmt((long)limit)}/s":$"usage above {limit:0.#}%";
        return new((changed is {Length:>0}?changed+" ":"")+$"Spikes ({what}), recorded events, Windows changes and insights. Missing observations are not zero.",rows.Take(query.Limit).ToArray(),[],rows.Length,rows.Length>query.Limit);
    }
    // MONITOR-37: the window's (or the selection's) average and peak, from the graph's own observations.
    static string Summary((DateTimeOffset Time,double? Value,double? Peak)[] points,DateTimeOffset from,DateTimeOffset to,string metric,bool days)
    {
        var shown=points.Where(x=>x.Time>=from&&x.Time<=to&&x.Value!=null).ToArray();if(shown.Length==0)return "";
        string Format(double value)=>metric=="disk"?MainWindow.Fmt((long)value)+"/s":$"{value:0.#}%";
        var peak=shown.MaxBy(x=>x.Peak??x.Value);
        return $"Average {Format(shown.Average(x=>x.Value.Value))} · peak {Format((peak.Peak??peak.Value).Value)} at {peak.Time.ToLocalTime().ToString(days?"g":"T")} · ";
    }
    // A reload keeps the selected row and the scroll position (MONITOR-37).
    void ReplaceRows(PerformanceFact[] rows)
    {
        bool same=table.ItemsSource is PerformanceFact[];var old=same?table.SelectedItem as PerformanceFact:null;
        var scroll=same?FindScroll(table):null;double offset=scroll?.VerticalOffset??0;
        restoringRows=true;
        try
        {
            table.ItemsSource=rows;SortRows(true);
            if(old!=null&&rows.FirstOrDefault(x=>old.Pid!=null?x.Pid==old.Pid&&x.Started==old.Started&&x.Name==old.Name:x.Pid==null&&x.Name==old.Name&&x.Time==old.Time) is {} match)
            {restoringRows=analysisView!=2;table.SelectedItem=match;}
            if(offset>0&&scroll!=null){table.UpdateLayout();scroll.ScrollToVerticalOffset(offset);}
        }
        finally{restoringRows=false;}
    }
    static ScrollViewer FindScroll(DependencyObject parent)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {var child=VisualTreeHelper.GetChild(parent,i);if(child is ScrollViewer scroll)return scroll;if(FindScroll(child) is {} found)return found;}
        return null;
    }
    async Task ReadHistory(Task previous,CancellationTokenSource cancellation,bool tick)
    {
        await previous;
        try
        {
            if(cancellation.IsCancellationRequested||disposed||selected<0||selected>=Folder)return;
            if(selected==Drive&&diskNumber==null){historyText="Physical-drive history is unavailable for this path.";ShowDetail();analysisGraph.Set([]);analysisGraph.SetDrive([]);return;}
            string metric=selected switch{Ram=>"ram",Gpu=>"gpu",Drive=>"disk",_=>"cpu"};
            if(!double.TryParse(threshold.Text,out double limit))throw new ArgumentException("Enter a numeric spike threshold");
            int minutes=RangeMinutes();
            var to=historyEnd??(paused?pausedAt:DateTimeOffset.UtcNow);var from=to-TimeSpan.FromMinutes(minutes);
            // A selection that ends at now moves along with the window.
            if(selectionFollows&&investigationFrom is {} following&&investigationTo is {} followingTo&&shownTo is {} before&&to>before)
            {
                var shift=to-before;investigationFrom=following+shift;investigationTo=followingTo+shift;analysisGraph.MoveSelection(investigationFrom.Value,investigationTo.Value);
            }
            var device=selected==Gpu?gpu:selected==Drive?diskNumber.Value.ToString(System.Globalization.CultureInfo.InvariantCulture):null;
            var window=new PerformanceQuery("get_usage_summary",minutes,metric,device,null,limit,500,from,to);
            var selectionFrom=investigationFrom;var selectionTo=investigationTo;
            var tableQuery=window with{From=selectionFrom??from,To=selectionTo??to};
            var moment=investigationMoment;var events=selectedEvents;int view=analysisView;bool tableLive=TableLive;
            string filter=metric is "cpu" or "ram"?GraphFilter:"";string appName=processFilter.Text.Trim();
            // Freeze one shared-sampler snapshot for this request. No second
            // collector, recording setting, or live/recorded source switch.
            var live=includeLiveHistory?monitor.History():null;
            var apps=includeLiveHistory?monitor.ProcessHistory():null;
            if(!tick){historyText="Reading available history…";ShowDetail();}
            long ramTotal=monitor.Latest?.Ram?.Total??0;
            var context=view==1&&!tableLive&&moment==null&&events==null?await EventsContext(cancellation.Token):default;
            var work=Task.Run(()=>
            {
                var timeline=PerformanceInvestigation.Read(window,cancellation.Token,historySource,live,apps);
                // MONITOR-25: with a process filter the activity line sums only the recorded matching processes.
                var filtered=filter.Length>0?PerformanceHistory.FilteredActivity(metric,filter,from,to,ramTotal,cancellation.Token,historySource,apps):null;
                PerformanceResult result=null;PerformanceMoment snapshot=null;
                if(!tableLive)
                {
                    if(moment is {} time){snapshot=PerformanceInvestigation.Moment(window,time,cancellation.Token,historySource,apps);result=new(snapshot.Status,snapshot.Apps,[],snapshot.Apps.Length,false);}
                    else if(events!=null)result=new("Recorded events / sampled threshold spikes · select another graph moment to inspect contemporaneous apps.",events,[],events.Length,false);
                    else if(view==1)result=Events(tableQuery,limit,cancellation.Token,historySource,live,apps,context.Boots,context.Changed);
                    else if(view==2&&appName.Length>0)result=PerformanceHistory.Query(tableQuery with{Tool="get_app_history",Name=appName},cancellation.Token,historySource,live,apps);
                    else
                    {
                        result=PerformanceHistory.Query(tableQuery with{Tool="get_top_processes"},cancellation.Token,historySource,live,apps);
                        result=result with{Rows=PerformanceHistory.PeakTimes(tableQuery with{Tool="get_top_processes"},result.Rows,cancellation.Token,historySource,apps)};
                    }
                }
                return(Timeline:timeline,Filtered:filtered,Result:result,Moment:snapshot);
            },cancellation.Token);historyWork=work;var loaded=await work;
            if(cancellation.IsCancellationRequested||disposed)return;
            shownTo=to;
            var timeline=loaded.Timeline;
            var points=loaded.Filtered?.Select(x=>(x.Item1,x.Item2,x.Item2)).ToArray()??timeline.Activity.Points.Select(x=>(x.Time,x.Value,x.Peak)).ToArray();
            analysisGraph.SetHistory(points.Select(x=>(x.Item1,x.Item3??x.Item2)).ToArray(),metric=="disk"?0:100,Math.Max(15,(to-from).TotalSeconds/600*2));
            analysisGraph.SetEvents(timeline.Events);
            analysisGraph.SetDrive(selected==Drive?timeline.Activity.DrivePoints:null);
            if(loaded.Moment is {} snapshot)analysisGraph.SetMoment(snapshot,metric);
            var result=loaded.Result;
            if(result!=null)
            {
                displayedQuery=tableQuery;displayedResult=result;
                // MONITOR-40: the columns follow the rows; a follow read that only adds a column keeps the sort.
                var kind=moment.HasValue?PerformanceCells.Kind.Moment:events!=null||view==1?PerformanceCells.Kind.Events:PerformanceCells.Kind.Window;
                string shape=PerformanceCells.Shape(kind,metric,result.Rows);
                if(shape!=tableShape||table.ItemsSource is not PerformanceFact[])
                {
                    if(tableShape==null||shape.Split('|')[0]+metric!=tableShape.Split('|')[0]+tableShape.Split('|')[1])sortProperty=null;
                    table.View=PerformanceCells.HistoryView(kind,metric,result.Rows);tableShape=shape;
                }
                ReplaceRows(result.Rows);
                if(view==2&&appName.Length>0&&table.SelectedItem==null&&result.Rows.Length>0)table.SelectedIndex=0;
            }
            else{displayedQuery=window;displayedResult=timeline.Activity;}
            if(events!=null){historyText=result.Status;ShowDetail();return;}
            string Local(DateTimeOffset time)=>time.ToLocalTime().ToString("g");
            string text=(paused?$"Paused at {pausedAt.ToLocalTime():T} · ":"")
                +(selectionFrom is {} a&&selectionTo is {} b?$"Selected {Local(a)} – {Local(b)} · ":$"{Local(from)} – {Local(to)} · ")
                +(historyEnd!=null?$"Frozen at {Local(to)} · ":"")
                +Summary(points,selectionFrom??from,selectionTo??to,metric,minutes>=1440);
            string note=result==null?(loaded.Filtered!=null?$"graph sums recorded processes matching “{filter}”":"observed peaks; gaps retained")
                :view==2&&appName.Length==0&&moment==null?"Pick an app to see its CPU, RAM and GPU over this window · "+result.Status:result.Status;
            historyText=text+note+(result?.Truncated==true?$" Showing {result.Rows.Length:N0} of {result.Total:N0} rows; refine the range.":"")+(timeline is {EventCount:>0} rail?$" · {rail.Events.Length:N0} of {rail.EventCount:N0} markers":"");
            ShowDetail();
        }
        catch(OperationCanceledException)when(cancellation.IsCancellationRequested){}
        catch(Exception ex)when(ex is ArgumentException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {if(!cancellation.IsCancellationRequested&&!disposed){historyText="History unavailable: "+ex.Message;ShowDetail();if(!TableLive)table.ItemsSource=null;analysisGraph.Set([]);}}
        finally
        {
            if(ReferenceEquals(historyCancel,cancellation)&&!cancellation.IsCancellationRequested)ScheduleFollow();
            if(!ReferenceEquals(historyCancel,cancellation))cancellation.Dispose();
        }
    }
}
