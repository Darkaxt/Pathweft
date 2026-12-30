using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace FileExplorer;

internal sealed partial class PerformancePanel : StackPanel,IAsyncDisposable
{
    readonly PerformanceMonitor monitor;
    internal const int Cpu=0,Ram=1,Gpu=2,Drive=3,Folder=4;
    // NET-26: the performance strip has five cards; the Network card is the first of
    // the Network view's own three widgets (PerformanceNetwork.cs, networkCards).
    readonly UniformGrid cards=new(){Columns=5};
    readonly TextBlock[] values=new TextBlock[6],subtitles=new TextBlock[6];
    readonly TextBlock[] headings=new TextBlock[6];
    readonly PerformanceGraph[] graphs=new PerformanceGraph[6];
    readonly Button[] buttons=new Button[6];
    readonly Queue<(DateTimeOffset Time,double? Value)> folderHistory=new();
    IoReport lastReport;
    readonly Border details=new(){Visibility=Visibility.Collapsed};
    readonly ListView table=new(){MinHeight=90,BorderThickness=new Thickness(0),Background=Brushes.Transparent};
    readonly TextBlock detailTitle=new(){FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
    readonly TextBlock detailState=new(){FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new(0,4,0,4)};
    readonly ComboBox gpuPicker=new(){MinWidth=180,MaxWidth=310,DisplayMemberPath=nameof(GpuReading.Name)};
    readonly Button enable=new(){Content="Enable detailed I/O",Visibility=Visibility.Collapsed};
    PerformanceIoClient io;
    string folder,gpu,traceFolder,volumeRoot;
    uint? diskNumber;Task mapping=Task.CompletedTask;
    int selected=-1;bool scheduled,disposed,enabling;volatile bool presented;string traceScope;bool traceActive;Task retiring=Task.CompletedTask;
    internal bool Showing=>Visibility==Visibility.Visible&&IsVisible&&Window.GetWindow(this)?.WindowState!=WindowState.Minimized;
    internal bool AutomaticIo {get;set;}=true;
    bool permissionAttempted;
    internal void OwnerFocusChanged()=>_ = UpdateScope();
    internal async Task EndAdministratorIo(){permissionAttempted=true;await ReleaseIo();Refresh();}
    internal void AdministratorReady(){healthAt=default;if(AutomaticIo&&Showing&&!disposed){permissionAttempted=false;MaybeEnableIo();}if(!disposed)Refresh();}
    internal int Selected=>selected;
    internal string Scope=>folder;
#if DEBUG
    internal IoReport IoForVerification=>io?.Latest;
    internal Task SyncForVerification()=>UpdateScope();
    internal void FocusForVerification(int index){buttons[index].Focus();Select(index);}
    internal async Task EnableForVerification(){await ReleaseIo();io=new PerformanceIoClient();io.Changed+=Updated;await io.Enable(false);await UpdateScope();}
#endif
    internal PerformancePanel()
    {
        monitor=PerformanceMonitor.Current;Orientation=Orientation.Vertical;
        for(int i=0;i<6;i++)
        {
            int index=i;
            var body=new StackPanel();
            var title=headings[i]=new TextBlock{Text=new[]{"CPU","RAM","GPU","Drive I/O","Folder I/O","Network"}[i],FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};title.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            values[i]=new TextBlock{Text="—",FontSize=20,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
            subtitles[i]=new TextBlock{FontSize=11,Text="Waiting for a sample",TextTrimming=TextTrimming.CharacterEllipsis};subtitles[i].SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            graphs[i]=new PerformanceGraph{Height=18,Margin=new(0,5,0,0),Window=PerformanceGraph.CardWindow};
            var header=new Grid{MinHeight=27};header.RowDefinitions.Add(new(){Height=GridLength.Auto});header.RowDefinitions.Add(new(){Height=GridLength.Auto});header.ColumnDefinitions.Add(new());header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            values[i].Margin=new Thickness(5,0,0,0);
            header.Children.Add(title);header.Children.Add(values[i]);Grid.SetColumn(values[i],1);
            body.Children.Add(header);body.Children.Add(subtitles[i]);body.Children.Add(graphs[i]);
            var button=buttons[i]=new Button{Content=body,Padding=new Thickness(12,9,14,9),Margin=new Thickness(0,0,i==Folder?0:10,0),Focusable=true,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
            button.SetResourceReference(StyleProperty,"PerformanceCard");AutomationProperties.SetName(button,title.Text+(i==Network?" traffic graph":" performance details"));
            // NET-35: the Network card is the Traffic Monitor widget, the first of the Network view's tab selectors.
            button.Click+=(_,_)=>{if(index==Network)OpenNetworkTab(0);else Select(index);};(i==Network?networkCards:cards).Children.Add(button);
        }
        Children.Add(cards);Children.Add(networkCards);
        BuildAnalysis();BuildNetwork();BuildThermals();BuildBattery();
        InitPerformanceCards();
        SizeChanged+=(_,_)=>Densify();
        IsVisibleChanged+=async(_,_)=>{presented=Showing;SetDetailKind();Refresh();await UpdateScope();MaybeEnableIo();};
        monitor.Changed+=Updated;
    }

    int density=-1;
    /// The cards stack their value under the heading below this width; the seven cards of a laptop need more room than five or six.
    double CompactWidth=>cards.Children.Count>6?1300:900;
    void Densify()
    {
        bool compact=ActualWidth<CompactWidth,tight=ActualWidth<600;
        // the card layout changes only at the width thresholds (the network widgets keep their own, 900), not at every resize step
        int now=(tight?2:compact?1:0)+(ActualWidth<900?4:0);
        if(now!=density)for(int i=0;i<6;i++)
        {
            var header=(Grid)values[i].Parent;header.MinHeight=compact?42:27;
            Grid.SetRow(values[i],compact?1:0);Grid.SetColumn(values[i],compact?0:1);Grid.SetColumnSpan(values[i],compact?2:1);
            values[i].FontSize=tight?11:compact?16:20;values[i].Margin=new Thickness(compact?0:5,0,0,0);
            subtitles[i].Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            buttons[i].Padding=tight?new Thickness(6,9,6,9):new Thickness(12,9,14,9);
        }
        if(now!=density){UpdateCardMargins(tight);DensifyNetworkWidgets(ActualWidth<900,tight);DensifyThermalsCard(compact,tight);DensifyBatteryCard(compact,tight);}
        density=now;
        Refresh();
    }
    internal void SetFolder(string path)
    {
        if(folder==path)return;folder=path;folderHistory.Clear();lastReport=null;diskNumber=null;traceFolder=null;volumeRoot=null;mapping=MapFolder(path,mapping);Refresh();_ = UpdateScope();
    }
    async Task MapFolder(string path,Task previous)
    {
        await previous.ConfigureAwait(false);
        if(disposed||folder!=path)return;
        var resolved=await Task.Run(()=>WindowsPerformanceCounters.MapPath(path)).ConfigureAwait(false);
        if(!disposed&&!Dispatcher.HasShutdownStarted)_ = Dispatcher.BeginInvoke(()=>
        {
            if(disposed||folder!=path)return;
            diskNumber=resolved.Disk;traceFolder=resolved.Folder;volumeRoot=resolved.Volume;Refresh();if(selected==Drive)_ = LoadHistory();_ = UpdateScope();MaybeEnableIo();
        });
    }
#if DEBUG
    internal Task DriveMappingForVerification=>mapping;
#endif
    void Updated()
    {
        if(disposed||!presented||Dispatcher.HasShutdownStarted)return;
        lock(graphs){if(scheduled)return;scheduled=true;}
        Dispatcher.BeginInvoke(()=>{lock(graphs)scheduled=false;if(Showing)Refresh();});
    }
    internal void Select(int index)
    {
        HangLog.Doing(index switch{Cpu=>"Performance: CPU",Ram=>"Performance: memory",Gpu=>"Performance: graphics",Drive=>"Performance: drive",Folder=>"Performance: folder",Network=>"Performance: network",Thermals=>"Performance: thermals",Battery=>"Performance: battery",_=>"Performance: closed"});
        bool hadFocus=IsKeyboardFocusWithin;int previous=selected;
        if(index!=previous){hoverCancel?.Cancel();ClearInvestigation();Unpause();}
        selected=index;details.Visibility=index<0?Visibility.Collapsed:Visibility.Visible;
        sortProperty=null;
        ShowCards();
        details.Padding=new Thickness(16,index==Network?12:48,16,14);
        SetDetailKind();
        for(int i=0;i<6;i++)buttons[i].Tag=i==index?"on":null;
        thermalsCard.Tag=index==Thermals?"on":null;
        batteryCard.Tag=index==Battery?"on":null;
        if(index==Network)ShowNetwork();else{networkCancel?.Cancel();if(!networkOnly)protectCancel?.Cancel();if(index==Thermals)ShowThermals();else if(index==Battery)ShowBattery();else if(details.Child!=analysisScroll)details.Child=analysisScroll;}
        graphicsCardView.SetActive(index==Gpu);tuning.Show(index==Cpu,index==Gpu);
        MarkNetworkWidgets();
        ConfigureTable();Refresh();_ = UpdateScope();
        AnalysisChanged?.Invoke();
        if(index>=0&&index!=Network&&index!=Thermals&&index!=Battery){if(index==Drive&&analysisView==2)analysisView=0;ChangedAnalysis();}
        if(index<0||index is Network or Thermals or Battery){historyCancel?.Cancel();followTimer.Stop();}
        if(index>=0&&index!=previous)Motion.Swap(details);
        if(hadFocus){if(index>=0)table.Focus();else if(previous==Thermals)thermalsCard.Focus();else if(previous==Battery)batteryCard.Focus();else if(previous>=0)buttons[previous].Focus();}
    }
    void ConfigureTable()
    {
        var view=new GridView{AllowsColumnReorder=false};
        tableShape=null;
        if(selected is Cpu or Ram&&!Historical){ConfigureProcessTable(view);table.View=view;return;}
        void Column(string title,string property,double width)=>view.Columns.Add(new GridViewColumn{Header=title,DisplayMemberBinding=new Binding(property),Width=width});
        if(selected==Gpu)view.Columns.Add(new GridViewColumn{Header="Process",CellTemplate=ProcessCell(null),Width=200});
        else if(selected>=Drive&&!Historical)view.Columns.Add(new GridViewColumn{Header=new GridViewColumnHeader{Content="Process",Tag="Process"},CellTemplate=ProcessCell("Pin"),Width=163});
        else Column("Process","Process",145);
        Column("PID","Pid",70);
        if(selected is Cpu or Ram or Gpu){if(selected!=Ram)Column(selected==Cpu?"CPU":"GPU","Percent",100);if(selected!=Gpu)Column("Working set","MemoryText",120);}
        else
        {
            Column("File","File",360);Column("Read/s","ReadText",110);Column("Write/s","WriteText",110);Column("Total/s","TotalText",110);
        }
        table.View=view;
    }
    // MONITOR-26: a GPU or folder I/O table is replaced only for a new sample, not on
    // every panel refresh (the counter sample refreshes the cards as well).
    System.Collections.IEnumerable shownRows;object rowsSource;string rowsKey;
    void ShowRows(object source,string key,Func<System.Collections.IEnumerable> rows)
    {
        if(shownRows!=null&&ReferenceEquals(table.ItemsSource,shownRows)&&ReferenceEquals(source,rowsSource)&&key==rowsKey)return;
        rowsSource=source;rowsKey=key;table.ItemsSource=shownRows=rows();
    }
    void Refresh()
    {
        if(disposed)return;
        var sample=monitor.Latest;var history=monitor.History();
        var adapter=sample?.Gpus.FirstOrDefault(g=>g.Id==gpu)??sample?.Gpus.FirstOrDefault();gpu=adapter?.Id;
        var disk=WindowsPerformanceCounters.ForDisk(sample,diskNumber);
        values[0].Text=sample?.Cpu is {} cpu?$"{cpu:0}%":"—";
        subtitles[Cpu].Text=sample?.CpuSingleGroupOnly==true?"Primary processor group only":sample?.Issue??Observed(history);
        values[Ram].Text=sample?.Ram is {} ram?$"{ram.Usage:0}%":"—";
        subtitles[Ram].Text=sample?.Ram is {} memory?$"{MainWindow.Fmt(memory.Used)} of {MainWindow.Fmt(memory.Total)}":"Memory counters unavailable";
        values[Gpu].Text=adapter?.Usage is {} busy?$"{busy:0}%":"—";
        headings[Gpu].Text="GPU";
        subtitles[Gpu].Text=adapter==null?"GPU counters unavailable":adapter.Memory is {} bytes?$"{MainWindow.Fmt(bytes)}"+(adapter.Capacity>0?$" of {MainWindow.Fmt(adapter.Capacity)}":"")+" VRAM":"Memory counters unavailable";
        values[Drive].Text=disk is {Read:{} read,Write:{} write}?CardRate(read+write):"—";
        headings[Drive].Text=ActualWidth<CompactWidth?"Drive":"Drive I/O";
        subtitles[Drive].Text=disk==null?"No physical-drive measurement":disk.Busy is {} activity?$"{disk.Id} · {activity:0}% active":$"{disk.Id} · waiting for a sample";
        bool folderCollecting=traceActive&&traceScope==traceFolder&&traceFolder!=null;
        var report=folderCollecting?io?.Latest:null;
        values[Folder].Text=report is {Running:true}?(report.Lost>0?"≥ ":"")+CardRate(report.Rows.Sum(x=>x.Total)):"—";
        headings[Folder].Text=ActualWidth<CompactWidth?"Folder":"Folder I/O";
        subtitles[Folder].Text=report is {Running:true}?$"Read {CardRate(report.Rows.Sum(x=>x.Read))} · Write {CardRate(report.Rows.Sum(x=>x.Write))}":traceFolder==null?"File I/O unavailable for this path":enabling?"Waiting for permission":io?.Latest.State??"Windows permission required";
        if(Showing&&report!=null&&!ReferenceEquals(lastReport,report))
        {
            lastReport=report;var now=DateTimeOffset.UtcNow;
            while(folderHistory.Count>0&&(folderHistory.Count>=3600||now-folderHistory.Peek().Time>=TimeSpan.FromHours(1)))folderHistory.Dequeue();
            folderHistory.Enqueue((now,report.Running?report.Rows.Sum(x=>x.Total):null));
        }
        ThermalsSubtitles();
        buttons[Cpu].ToolTip="CPU · "+values[Cpu].Text+" · "+subtitles[Cpu].Text;
        buttons[Ram].ToolTip="Physical system RAM · "+values[Ram].Text+" · "+subtitles[Ram].Text;
        buttons[Gpu].ToolTip=(adapter?.Name??"GPU unavailable")+" · "+subtitles[Gpu].Text;
        buttons[Drive].ToolTip=(disk is {Read:{} rd,Write:{} wr}?Rate(rd+wr)+" · ":"")+"Physical device I/O; other partitions on this unit may contribute. File details show logical requests. "+subtitles[Drive].Text;
        buttons[Folder].ToolTip=folder+" · "+(report is {Running:true}?Rate(report.Rows.Sum(x=>x.Total))+" · ":"")+subtitles[Folder].Text+(report is {Lost:>0}?" · Displayed throughput is a lower bound: some Windows file events could not be attributed. Open analysis for details.":"");
        // The cards draw only their last minute, so only that part of the history is turned into points.
        var recent=history.Length==0?history:Array.FindAll(history,x=>x.Time>=history[^1].Time-PerformanceGraph.CardWindow);
        graphs[0].Set(recent.Select(x=>(x.Time,x.Cpu)).ToArray(),100);
        graphs[Ram].Set(recent.Select(x=>(x.Time,x.Ram?.Usage)).ToArray(),100);
        graphs[Gpu].Set(recent.Select(x=>(x.Time,x.Gpus.FirstOrDefault(g=>g.Id==gpu)?.Usage)).ToArray(),100);
        graphs[Drive].Set(recent.Select(x=>{var d=WindowsPerformanceCounters.ForDisk(x,diskNumber);return(x.Time,d?.Read+d?.Write);}).ToArray());
        graphs[Folder].Set(folderHistory.ToArray());
        RefreshNetworkCard();
        if(selected<0||selected is Network or Thermals or Battery)return;
        columnsButton.Visibility=selected is Cpu or Ram&&!Historical?Visibility.Visible:Visibility.Collapsed;
        processFilter.Visibility=selected is Cpu or Ram||selected==Gpu&&analysisView==2?Visibility.Visible:Visibility.Collapsed;
        UpdateNavigation();
        UpdateProcessActions();
        UpdateAnalysisGraph();
        RefreshDrive(history);
        // MONITOR-45: a picker with one adapter has nothing to choose; its name goes in the heading instead.
        var adapters=sample?.Gpus??[];bool oneAdapter=adapters.Count()==1;
        detailTitle.Text=new[]{"CPU","Physical RAM",oneAdapter?"GPU · "+adapters.First().Name:"GPU",$"Drive · {volumeRoot??PathRoot(folder)}",$"Folder · {folder}"}[selected];
        gpuPicker.Visibility=selected==Gpu&&adapters.Count()>1?Visibility.Visible:Visibility.Collapsed;
        if(selected==Gpu&&sample!=null)
        {
            if(!gpuPicker.Items.Cast<GpuReading>().Select(g=>g.Id).SequenceEqual(sample.Gpus.Select(g=>g.Id)))gpuPicker.ItemsSource=sample.Gpus;
            if(adapter!=null)gpuPicker.SelectedItem=gpuPicker.Items.Cast<GpuReading>().FirstOrDefault(g=>g.Id==gpu);
        }
        enable.Visibility=!Historical&&selected>=Drive&&io?.Connected!=true?Visibility.Visible:Visibility.Collapsed;
        enable.IsEnabled=!enabling&&traceFolder!=null;
        if(Historical)return;
        if(paused){ShowDetail();return;}
        if(selected<Drive)
        {
            liveNote=selected==Cpu?(sample?.CpuSingleGroupOnly==true?"CPU usage for primary processor group only · all-group counters unavailable":"CPU usage across all logical processors · inaccessible processes omitted"):selected==Ram?"Process working sets may share pages; their sum is not system RAM usage":"Busiest GPU engine · "+adapter?.Name;
            if(GraphFilter is {Length:>0} filter)liveNote=$"Graph sums sampled processes matching “{filter}”"+(selected==Ram?" as a share of physical RAM":"");
            if(selected is Cpu or Ram)RefreshProcessRows(monitor.Details);
            else {var details=monitor.Details;ShowRows(details,$"{selected}|{gpu}",()=>selected==Gpu?details.Where(x=>x.Adapter==gpu).ToArray():details.OrderByDescending(x=>x.Memory).ToArray());}
        }
        else
        {
            liveNote=traceFolder==null?"File I/O measurement unavailable for this path":io?.Latest.State??"Enable detailed I/O — Windows will ask for administrator permission";
            if(io?.Latest.Lost>0)liveNote+=$" · {io.Latest.Lost:N0} observations lost";
            var latest=io?.Latest;ShowRows(latest,$"{selected}|{ioPinChanges}",()=>latest==null&&ioPins.Count==0?null:IoTableRows(latest?.Rows));
        }
        SortRows();ShowDetail();
    }
    static string PathRoot(string path)=>string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)?null:Path.GetPathRoot(path);
    static string Rate(double bytes)=>MainWindow.Fmt((long)Math.Max(0,bytes))+"/s";
    string CardRate(double bytes)
    {
        if(ActualWidth>=600)return Rate(bytes);
        var units=new[]{" B/s"," KB/s"," MB/s"," GB/s"," TB/s"};int unit=0;
        while(bytes>=1000&&unit<units.Length-1){bytes/=1000;unit++;}
        return bytes.ToString("0")+units[unit];
    }
    static string Observed(PerformanceSample[] history)
    {
        if(history.Length<2)return "Waiting for history";
        var span=history[^1].Time-history[0].Time;
        // MONITOR-30: the cards show the last 60 seconds
        return span<PerformanceGraph.CardWindow?$"{span.TotalSeconds:0}s observed":"Last 60 seconds";
    }
    void SetDetailKind()=>monitor.DetailKind=Showing&&!Historical?selected switch{Cpu=>1,Gpu=>2,Ram=>3,_=>0}:0;
    async void MaybeEnableIo()
    {
        // ACCESS-04: the view never asks for permission itself. It reuses the session approved at start
        // (or by an explicit action) and AdministratorReady starts tracing when approval arrives.
        if(!AutomaticIo||permissionAttempted||!Showing||traceFolder==null||disposed||!AdministratorSession.Available)return;
        permissionAttempted=true;await EnableIo();
    }
    async Task EnableIo()
    {
        if(enabling||disposed)return;enabling=true;permissionAttempted=true;enable.IsEnabled=false;
        try
        {
            if(io?.Connected!=true){await ReleaseIo();io=new PerformanceIoClient();io.Changed+=Updated;}
            await io.Enable();await UpdateScope();Refresh();
        }
        finally{enabling=false;Refresh();}
    }
    Task scopeChanging=Task.CompletedTask;
    Task UpdateScope()
    {
        if(disposed||io?.Connected!=true)return scopeChanging;
        string target=selected==Drive?volumeRoot:traceFolder;
        bool collect=Showing&&!string.IsNullOrWhiteSpace(target)&&Path.IsPathFullyQualified(target);
        if(traceActive==collect&&traceScope==target)return scopeChanging;
        traceActive=collect;traceScope=target;
        return scopeChanging=ChangeScope(io,target,collect);
    }
    async Task ChangeScope(PerformanceIoClient client,string target,bool collect)
    {await client.SetScope(target,collect);if(!disposed&&ReferenceEquals(io,client))Refresh();}
    Task ReleaseIo()
    {
        var old=io;io=null;traceActive=false;traceScope=null;
        if(old!=null){old.Changed-=Updated;retiring=Retire(old,retiring);}
        return retiring;
    }
    static async Task Retire(PerformanceIoClient client,Task previous){await previous.ConfigureAwait(false);await client.DisposeAsync().ConfigureAwait(false);}
#if DEBUG
    internal int DisposalsForVerification;
    /// Stands in for a read of the panel that has not come back yet.
    internal void HoldReadForVerification(Task read)=>handleWork=read;
#endif
    public async ValueTask DisposeAsync()
    {
#if DEBUG
        DisposalsForVerification++;
#endif
        disposed=true;StopNetworkAlerts();DisposeThermals();ControlDCollector.Changed-=ControlDChanged;controldCancel?.Cancel();filterDelay.Stop();followTimer.Stop();networkTimer.Stop();networkDigestTimer.Stop();scannerTimer.Stop();scannerCancel?.Cancel();networkCancel?.Cancel();historyCancel?.Cancel();hoverCancel?.Cancel();metadataStopped.Cancel();appChartCancel?.Cancel();
        // Wait only for native/background reads, never their UI presentation continuation.
        try{await Task.WhenAll(historyWork,hoverWork,metadataRead,appChartRead,healthWork,handleWork).ConfigureAwait(false);}
        // These query failures already have a visible unavailable state. They
        // must not prevent retirement of an independent native I/O worker.
        catch(Exception error)when(error is OperationCanceledException or ArgumentException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception or TypeLoadException){}
        protectCancel?.Cancel();protectReader?.Dispose();alertsReader?.Dispose();columnsReader?.Dispose();hoverReader?.Dispose();networkHoverDelay.Stop();networkHoverCancel?.Cancel();
        monitor.Changed-=Updated;monitor.DetailKind=0;appChartCancel?.Dispose();
        await ReleaseIo().ConfigureAwait(false);await mapping.ConfigureAwait(false);historyCancel?.Dispose();hoverCancel?.Dispose();metadataStopped.Dispose();
    }
}

internal sealed class PerformanceGraph : FrameworkElement
{
    // MONITOR-30: a card draws a rolling window at a fixed time scale, the newest sample at the right edge,
    // so a new sample moves the line left instead of squeezing the whole history into the width again.
    internal static readonly TimeSpan CardWindow=TimeSpan.FromSeconds(60);
    internal TimeSpan? Window{get;init;}
    (DateTimeOffset Time,double? Value)[] points=Array.Empty<(DateTimeOffset,double?)>();double ceiling,gapSeconds=5;
    internal (DateTimeOffset Time,double? Value)[] Points=>points;
    internal double Ceiling=>ceiling;
    internal double GapSeconds=>gapSeconds;
    internal void Set((DateTimeOffset,double?)[] values,double maximum=0){points=values;ceiling=maximum;InvalidateVisual();}
    internal void CopyTo(PerformanceGraph graph){graph.gapSeconds=gapSeconds;graph.Set(points,ceiling);}
    internal void SetHistory((DateTimeOffset,double?)[] values,double maximum,double gap){gapSeconds=gap;Set(values,maximum);}
    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);if(ActualWidth<=0||ActualHeight<=0)return;
        var ink=TryFindResource("Accent") as Brush??Brushes.DodgerBlue;
        var muted=TryFindResource("Palette.12FFFFFF") as Brush??Brushes.Gray;
        drawing.DrawLine(new Pen(muted,1),new Point(0,ActualHeight-1),new Point(ActualWidth,ActualHeight-1));
        if(points.Length<2)return;
        var end=points[^1].Time;var start=points[0].Time;
        double seconds=Math.Max(1,(end-start).TotalSeconds);
        var shown=points;
        if(Window is {} window){seconds=window.TotalSeconds;start=end-window;shown=Array.FindAll(points,x=>x.Time>=start);if(shown.Length<2)return;}
        double max=ceiling>0?ceiling:Math.Max(1,shown.Max(x=>x.Value??0));
        var geometry=new StreamGeometry();using(var context=geometry.Open())
        {
            DateTimeOffset previous=default;bool segment=false;int pixel=-1;
            foreach(var sample in shown)
            {
                if(sample.Value is not {} value){segment=false;continue;}
                double x=ActualWidth*(sample.Time-start).TotalSeconds/seconds;
                if(x<0)continue;
                var next=new Point(x,ActualHeight-1-Math.Clamp(value/max,0,1)*(ActualHeight-2));
                if(!segment||sample.Time-previous>TimeSpan.FromSeconds(gapSeconds)){context.BeginFigure(next,false,false);segment=true;pixel=-1;}
                else if(Window!=null||(int)x!=pixel)context.LineTo(next,true,false);
                pixel=(int)x;previous=sample.Time;
            }
        }
        geometry.Freeze();drawing.DrawGeometry(null,new Pen(ink,1.4),geometry);
    }
}
