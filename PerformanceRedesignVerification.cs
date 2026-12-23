#if DEBUG
using System.IO;
using System.Windows.Threading;

namespace FileExplorer;
public partial class MainWindow
{
    // S179 (owner on 1.1.207: "the network design in much more intuitive and consistent"; "go ahead with this first round"):
    // MONITOR-36 ranges that follow now, MONITOR-37 the window's process table and Right now, MONITOR-38 the network-style
    // bar with Graph/Events/App and one Export menu, MAINT-104 Boot times under Maintenance > Startup.
    async Task VerifyRedesign179(string root,Action<bool,string> check)
    {
        string path=Path.Combine(root,"redesign.sqlite");
        var now=DateTimeOffset.UtcNow;now=now.AddTicks(-(now.UtcTicks%TimeSpan.TicksPerSecond));
        var start=now.AddMinutes(-30);long started=start.AddMinutes(-5).UtcTicks;var peakAt=start.AddSeconds(600);
        Settings.PerformanceRetention=1;
        using(var store=new PerformanceHistory(path))
        {
            for(int i=0;i<170;i++)
            {
                var at=start.AddSeconds(i*10);double cpu=at==peakAt?96:20;
                var busy=new ProcessMetric(4321,started,"redesign-busy",at==peakAt?70:10,512L*1024*1024);
                var quiet=new ProcessMetric(4322,started+1,"redesign-quiet",2,64L*1024*1024);
                store.Record(new PerformanceSample(at,cpu,[],[],null,new(40,100)),[busy,quiet],null);
            }
            check(store.Issue==null,"S179 fixture history records two processes for 28 minutes");
        }
        string Capture(string name)
        {
            string dir=Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE");
            if(!string.IsNullOrEmpty(dir)){Directory.CreateDirectory(dir);return dir;}
            return root;
        }
        async Task Shot(string name){await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);await S1Verification.Snapshot(this,Capture(name),"s179-"+name);}

        performance.SetHistorySourceForVerification(path);performance.Select(PerformancePanel.Cpu);await performance.HistoryForVerification(0);
        await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
        // MONITOR-36
        var ranges=performance.RangesForVerification;
        check(ranges.Length>=6&&ranges.SequenceEqual(TimeWindows.All.Take(ranges.Length).Select(w=>w.Label))&&!ranges.Contains("12 months")&&ranges[PerformancePanel.LastHourRange]=="1 hour",
            "MONITOR-36, MONITOR-46 the ranges are the shared windows from 5 minutes up to the kept history, with no Rolling hour or Selected interval: "+string.Join(", ",ranges));
        {
            // MONITOR-46: a picker opens on 3 hours, keeps its window while still offered, and shows the longest offered when 3 hours is not.
            var box=new System.Windows.Controls.ComboBox();TimeWindows.Fill(box,TimeSpan.FromDays(30));string opened=box.SelectedItem as string;
            TimeWindows.Select(box,"8 hours");TimeWindows.Fill(box,TimeSpan.FromDays(1));string kept=box.SelectedItem as string;
            TimeWindows.Fill(box,TimeSpan.FromHours(1));string shortest=box.SelectedItem as string;
            check(opened=="3 hours"&&kept=="8 hours"&&shortest=="1 hour"&&((string[])box.ItemsSource).Length==3&&TimeWindows.Span("12 months")==TimeSpan.FromDays(365),
                "MONITOR-46 the shared picker opens on 3 hours, keeps a still-offered window and falls back to the longest offered: "+opened+", "+kept+", "+shortest);
        }
        check(performance.FollowingForVerification&&performance.FollowIntervalForVerification==TimeSpan.FromSeconds(5)&&!performance.NowShownForVerification,
            "MONITOR-36 the last hour follows now, read again every 5 seconds, with no Now button to return to: "+performance.FollowIntervalForVerification);
        // MONITOR-37
        var rows=performance.RowsForVerification.OfType<PerformanceFact>().ToArray();
        var busyRow=rows.FirstOrDefault(x=>x.Name=="redesign-busy");
        check(rows.Length==2&&busyRow!=null&&busyRow.PeakAt==peakAt&&busyRow.Peak==70&&!performance.LiveTableForVerification,
            "MONITOR-37 the table lists the processes over the window with their peak and when it peaked: "+string.Join(", ",rows.Select(x=>$"{x.Name} peak {x.Peak} at {x.PeakAt:T}")));
        string text=performance.HistoryTextForVerification;
        check(text.Contains("Average 2")&&text.Contains("peak 96% at"),"MONITOR-37 the bar above the table gives the window's average and peak: "+text);
        var bar=performance.DetailBarForVerification(text);
        check(bar.Pills.Any(x=>x.StartsWith("Average "))&&bar.Pills.Any(x=>x.StartsWith("Peak 96%")),"MONITOR-37 average and peak are chips in the bar: "+string.Join(" | ",bar.Pills));
        await Shot("graph-window");
        double chart=performance.TimelineForVerification.ActualHeight;
        performance.Select(PerformancePanel.Gpu);await UntilTrue(()=>Task.FromResult(performance.TuningHeightForVerification>60),5000);await Shot("gpu");
        performance.Select(PerformancePanel.Ram);await UntilTrue(()=>Task.FromResult(performance.TuningHeightForVerification==0),5000);await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
        double plain=performance.TimelineForVerification.ActualHeight;
        performance.Select(PerformancePanel.Cpu);await performance.HistoryForVerification(0);
        check(chart>=plain-1&&chart>=170,$"TUNE-01 the power plan card takes no height from the chart: {chart:0} with it, {plain:0} without");
        // The selection and the table's selected row survive a follow read; a newer sample appears.
        performance.SelectedRowForVerification=busyRow;
        using(var store=new PerformanceHistory(path))store.Record(new PerformanceSample(DateTimeOffset.UtcNow,30,[],[],null,new(40,100)),[new ProcessMetric(4321,started,"redesign-busy",10,512L*1024*1024)],null);
        var newest=DateTimeOffset.UtcNow.AddSeconds(-2);
        await performance.FollowTickForVerification();
        check(performance.TimelineForVerification.To>=newest&&performance.SelectedRowForVerification is PerformanceFact {Name:"redesign-busy"},
            "MONITOR-36 a follow read draws the newer sample and keeps the selected row: "+performance.TimelineForVerification.To?.ToString("T"));
        // Previous holds the graph still; Now follows again.
        performance.MoveHistoryForVerification(-1);await performance.InvestigationReadyForVerification;
        check(performance.HistoryTextForVerification.Contains("Frozen at")&&!performance.FollowingForVerification&&performance.NowShownForVerification,
            "MONITOR-36 Previous freezes the window away from now and offers Now: "+performance.HistoryTextForVerification);
        performance.ResetInvestigationForVerification();await performance.InvestigationReadyForVerification;
        check(performance.FollowingForVerification&&!performance.HistoryTextForVerification.Contains("Frozen"),"MONITOR-36 Now follows the present again");
        // A selection ending at now follows; one in the past freezes.
        performance.TimelineForVerification.SelectRangeForVerification(start.AddSeconds(500),start.AddSeconds(700));await performance.InvestigationReadyForVerification;
        check(performance.HistoryTextForVerification.StartsWith("Selected")&&performance.HistoryTextForVerification.Contains("Frozen at")&&performance.RowsForVerification.OfType<PerformanceFact>().Any(x=>x.Name=="redesign-busy"&&x.PeakAt==peakAt),
            "MONITOR-36 a selection in the past holds the graph and lists the processes over the selection: "+performance.HistoryTextForVerification);
        performance.ResetInvestigationForVerification();await performance.InvestigationReadyForVerification;
        // Right now: the live process list; a graph moment returns to history.
        await performance.RightNowForVerification(true);
        check(performance.LiveTableForVerification,"MONITOR-37 Right now shows the live per-second process list");
        await Shot("right-now");
        performance.TimelineForVerification.SelectMomentForVerification(peakAt);await performance.InvestigationReadyForVerification;
        check(!performance.LiveTableForVerification&&performance.RowsForVerification.OfType<PerformanceFact>().Any(x=>x.Name=="redesign-busy"),"MONITOR-37 clicking a graph moment shows that moment's processes and leaves Right now");
        performance.ResetInvestigationForVerification();await performance.InvestigationReadyForVerification;
        // MONITOR-38
        check(performance.ViewsForVerification.SequenceEqual(["Graph","Events","App"])&&performance.ExportFormatsForVerification.SequenceEqual(["CSV","JSON","HTML"])
            &&performance.AnalysisButtonsForVerification("Refresh analysis")==0&&performance.AnalysisButtonsForVerification("Export what is shown: CSV, JSON or HTML")==1,
            "MONITOR-38 the bar has the Graph, Events and App pill, one Export menu with three formats and no Refresh: "+string.Join(", ",performance.ViewsForVerification)+" / "+string.Join(", ",performance.ExportFormatsForVerification));
        await performance.ViewSetForVerification(1);
        var events=performance.RowsForVerification.OfType<PerformanceFact>().ToArray();
        check(events.Any(x=>x.PeakAt==peakAt)&&performance.HistoryTextForVerification.Contains("Windows changes and insights"),
            "MONITOR-38 Events lists the window's spikes with recorded events, Windows changes and insights: "+performance.HistoryTextForVerification);
        await Shot("events");
        await performance.AdoptionForVerification(2,null,started);
        check(!performance.HistoryTextForVerification.Contains("unavailable")&&performance.HistoryTextForVerification.Contains("Pick an app")&&performance.RowsForVerification.Length==2&&performance.AppChartsVisibleForVerification,
            "MONITOR-38 App without a name lists the window's apps, and picking one shows its CPU, RAM and GPU charts: "+performance.HistoryTextForVerification);
        await Shot("app");
        await performance.AdoptionForVerification(2,"redesign-quiet");
        check(performance.RowsForVerification.OfType<PerformanceFact>().All(x=>x.Name=="redesign-quiet")&&performance.AppChartsVisibleForVerification,"MONITOR-38 the process filter names the App view's app");
        performance.SetProcessFilterForVerification("");await performance.ViewSetForVerification(0);
        performance.Select(PerformancePanel.Drive);
        check(performance.ViewsForVerification.SequenceEqual(["Graph","Events"]),"MONITOR-38 the drive page offers Graph and Events");
        performance.SetHistorySourceForVerification(null);performance.LiveForVerification();performance.Select(-1);

        // MAINT-104: fixture boots only; never this PC's boot log.
        var boots=new List<Boot>
        {
            new(now.UtcDateTime.AddDays(-2),48,31,12,[]),
            new(now.UtcDateTime.AddDays(-1),95,72,14,[new("fixture-driver",4.2),new("fixture-updater",2.5)]),
            new(now.UtcDateTime.AddHours(-3),40,28,12,[]),
        };
        // The view Maintenance > Startup shows (MaintenancePanel.ShowPage), drawn on its own so this test reads no startup data.
        var bootView=new BootTimesView{Width=640,Background=Background};bootView.Resources.MergedDictionaries.Add(Resources);
        var shown=bootView.ForVerification(boots);
        check(shown.Bars==3&&shown.Text.Contains("28 s to the desktop")&&shown.Text.Contains("nothing slowed it"),"MAINT-104 Boot times draws a bar per start and describes the newest: "+shown.Text);
        string slow=bootView.SelectForVerification(1);
        check(slow.Contains("72 s to the desktop")&&slow.Contains("settled after 95 s")&&slow.Contains("slowed by fixture-driver +4.2 s, fixture-updater +2.5 s"),"MAINT-104 selecting a start names what slowed it: "+slow);
        bootView.Measure(new System.Windows.Size(640,double.PositiveInfinity));bootView.Arrange(new System.Windows.Rect(bootView.DesiredSize));bootView.UpdateLayout();
        var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(640*dpi.DpiScaleX),(int)Math.Ceiling(bootView.DesiredSize.Height*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,System.Windows.Media.PixelFormats.Pbgra32);
        image.Render(bootView);var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using(var stream=File.Create(Path.Combine(Capture("boot"),"s179-boot-times.png")))png.Save(stream);
        check(bootView.ActualHeight>90,"MAINT-104 the boot bars take their height: "+bootView.ActualHeight);
        var none=bootView.ForVerification([]);
        check(none.Bars==0&&none.Text=="Windows has no boot times recorded yet.","MAINT-104 no recorded boots is one line, not an empty chart: "+none.Text);
    }
    // S180 (owner on 1.1.208: "much cleaner"; "can we translate the metrics into actual units?"): MONITOR-39 units in the
    // table, MONITOR-40 only the columns the rows fill, MONITOR-41 the note and the graph how-to as tooltips,
    // MONITOR-42 the spike threshold with its unit, MONITOR-43 End process once pinned and the column chooser at the end.
    async Task VerifyRedesign180(string root,Action<bool,string> check)
    {
        string path=Path.Combine(root,"redesign180.sqlite");
        var now=DateTimeOffset.UtcNow;now=now.AddTicks(-(now.UtcTicks%TimeSpan.TicksPerSecond));
        var start=now.AddMinutes(-30);long started=start.AddMinutes(-5).UtcTicks;var peakAt=start.AddSeconds(600);
        using(var store=new PerformanceHistory(path))
        {
            for(int i=0;i<170;i++)
            {
                var at=start.AddSeconds(i*10);
                var hot=new ProcessMetric(4331,started,"units-busy",at==peakAt?70:10,512L*1024*1024);
                var calm=new ProcessMetric(4332,started+1,"units-quiet",2,64L*1024*1024);
                store.Record(new PerformanceSample(at,at==peakAt?96:20,[],[],null,new(40,100)),[hot,calm],null);
            }
            check(store.Issue==null,"S180 fixture history records two processes for 28 minutes");
        }
        string Capture(){string dir=Environment.GetEnvironmentVariable("PATHWEFT_NETWORK_CAPTURE");if(!string.IsNullOrEmpty(dir)){Directory.CreateDirectory(dir);return dir;}return root;}
        async Task Shot(string name){await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);await S1Verification.Snapshot(this,Capture(),"s180-"+name);}
        PerformanceFact Row(string name)=>performance.RowsForVerification.OfType<PerformanceFact>().FirstOrDefault(x=>x.Name==name);

        performance.SetHistorySourceForVerification(path);performance.Select(PerformancePanel.Cpu);await performance.HistoryForVerification(0);
        await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
        var busy=Row("units-busy");
        check(busy!=null&&PerformanceCells.Format(busy,"cpu",true)==70.ToString("0.#")+"%"&&PerformanceCells.Format(busy,"cpu",false).EndsWith("%"),
            "MONITOR-39 the CPU window shows average and peak in percent: "+(busy==null?"no row":PerformanceCells.Format(busy,"cpu",false)+" / "+PerformanceCells.Format(busy,"cpu",true)));
        var headers=performance.HeadersForVerification;
        check(headers.SequenceEqual(["Peak at","Process","PID","Average","Peak","Samples","Started"]),
            "MONITOR-40 the window table names its columns plainly and leaves out Signal, Handles, Parent and Details when no row fills them: "+string.Join(", ",headers));
        var bar=performance.DetailShownForVerification;
        check(bar.Note.Length>0&&bar.NoteIcon&&bar.Pills.Any(x=>x.StartsWith("Average ")),"MONITOR-41 after the chips the note is an info icon with the note as its tooltip: "+string.Join(" | ",bar.Pills)+" | icon: "+bar.Note);
        string graphTip=performance.TimelineForVerification.ToolTip as string??"";
        check(graphTip.Contains("Drag or scroll to zoom")&&graphTip.Contains("right-drag to move"),"MONITOR-41 how to use the graph is its tooltip: "+graphTip.Replace("\n"," / "));
        await Shot("cpu-window");

        performance.Select(PerformancePanel.Ram);await performance.HistoryForVerification(0);
        var ram=Row("units-busy");
        check(ram!=null&&PerformanceCells.Format(ram,"ram",false)==MainWindow.Fmt(512L*1024*1024)&&PerformanceCells.Format(ram,"ram",true)==MainWindow.Fmt(512L*1024*1024),
            "MONITOR-39 the RAM window shows a process's memory in KB/MB/GB, not bytes: "+(ram==null?"no row":PerformanceCells.Format(ram,"ram",false)));
        await Shot("ram-window");

        performance.Select(PerformancePanel.Cpu);await performance.ViewSetForVerification(1);
        var threshold=performance.ThresholdForVerification;
        var spike=performance.RowsForVerification.OfType<PerformanceFact>().FirstOrDefault(x=>x.PeakAt==peakAt);
        check(threshold.Shown&&threshold.Unit=="%"&&threshold.Styled,"MONITOR-42 Events shows the spike threshold as Spikes over … % instead of a search box: "+threshold);
        check(spike!=null&&PerformanceCells.Format(spike,"cpu",true)==96.ToString("0.#")+"%"&&performance.HeadersForVerification.Take(3).SequenceEqual(["Signal","Time","Event"]),
            "MONITOR-39/40 Events lists the spike's peak in percent under Signal, Time and Event: "+string.Join(", ",performance.HeadersForVerification));
        await Shot("events");
        await performance.ViewSetForVerification(0);

        await performance.RightNowForVerification(true);
        var tools=performance.RightNowBarForVerification;
        check(!tools.EndShown&&!tools.HandleTypesShown&&tools.ColumnsLast,"MONITOR-43 with nothing pinned Right now shows no End process button, and the column chooser ends the bar: "+tools);
        await Shot("right-now");
        await performance.RightNowForVerification(false);
        performance.SetHistorySourceForVerification(null);performance.LiveForVerification();performance.Select(-1);
    }
    // S181 (owner on the GPU page: "quite a few gaps isn't it?"; "Is there any point in having a dropdown item with just
    // one entry"): MONITOR-44 live and saved samples break the graph on one rule, GPU rows without the adapter ID;
    // MONITOR-45 no picker with a single adapter.
    async Task VerifyRedesign181(string root,Action<bool,string> check)
    {
        var now=DateTimeOffset.UtcNow;var live=new List<PerformanceSample>();
        for(int i=0;i<600;i++)
        {
            if(i is >100 and <107||i is >300 and <340)continue;
            live.Add(new PerformanceSample(now.AddMinutes(-10).AddSeconds(i),20,[],[],null,new(40,100)));
        }
        var query=new PerformanceQuery("get_usage_summary",180,"cpu",From:now.AddHours(-3),To:now);
        string none=Path.Combine(root,"no-history-181.sqlite");
        int breaks=PerformanceHistory.Query(query,source:none,live:live.ToArray()).Points.Count(x=>x.Value==null);
        check(breaks==1,"MONITOR-44 over 3 hours a 7-second pause in the live samples is not drawn as a gap, a 40-second one is: "+breaks+" break(s)");
        int gaps=PerformanceHistory.Query(query with{Tool="get_events"},source:none,live:live.ToArray()).Rows.Count(x=>x.Name=="Collection gap");
        check(gaps==1,"MONITOR-44 Events lists only the 40-second pause as a collection gap: "+gaps);
        var gpuRow=new PerformanceFact(now,"busy-gpu",7,30,40,5,"Started 2026-12-12T10:00:00.0000000Z; observed from 2026-12-12T10:00:00.0000000+00:00; usage % · luid_0x00000000_0x0001e734_phys_0"){Started=now.AddHours(-1).UtcTicks};
        check(gpuRow.Note.Length==0,"MONITOR-44 a GPU process row does not repeat the adapter ID in Details: '"+gpuRow.Note+"'");
        performance.Select(PerformancePanel.Gpu);performance.RefreshForVerification();
        await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
        var header=performance.GpuHeaderForVerification;
        check(header.Adapters>0&&header.Picker==(header.Adapters>1)&&(header.Adapters>1||header.Title.StartsWith("GPU · ",StringComparison.Ordinal)),
            "MONITOR-45 the adapter picker shows only with more than one adapter; one adapter is named in the heading: "+header);
        performance.Select(-1);
    }
}
#endif
