#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace FileExplorer;
public partial class MainWindow
{
    // S178 (owner on 1.1.206: "ok, I have an spike but I cannot see what caused it"; "No 30m or 3h 8h... nothing in between?"):
    // MONITOR-33 per-second CPU attribution, MONITOR-34 the marker card, MONITOR-35 the in-between ranges.
    async Task VerifyMarkers178(string root,Action<bool,string> check)
    {
        await VerifyCpuAttribution33(check);
        string path=Path.Combine(root,"markers.sqlite"),activity=Path.Combine(root,"activity.sqlite");
        var start=DateTimeOffset.UtcNow.AddMinutes(-40);start=start.AddTicks(-(start.UtcTicks%TimeSpan.TicksPerSecond));
        var measuredAt=start.AddSeconds(200);var olderAt=start.AddSeconds(400);
        Settings.PerformanceRetention=1;
        using(var store=new PerformanceHistory(path))
        {
            for(int i=0;i<60;i++)
            {
                var at=start.AddSeconds(i*10);double cpu=at==measuredAt?95:at==olderAt?92:15;
                var sample=new PerformanceSample(at,cpu,[],[],null,new(40,100));
                if(at!=olderAt)sample=sample with{CpuApps=at==measuredAt?[new("fixture-compiler",1234,41.2),new("fixture-browser",88,28.9)]:[],CpuProcesses=at==measuredAt?75:12,CpuDrivers=at==measuredAt?4:1};
                var app=new ProcessMetric(77,start.UtcTicks,"fixture-snapshot-app",at==olderAt?30:3,4096);
                store.Record(sample,[app],null);
            }
            check(store.Issue==null,"MONITOR-33 fixture history records samples with and without per-second attribution");
        }
        var saved=PerformanceInvestigation.SampleAt(measuredAt,source:path);
        check(saved?.CpuApps is {Length:2} apps&&apps[0].Name=="fixture-compiler"&&apps[0].Pid==1234&&apps[0].Usage==41.2&&saved.CpuProcesses==75&&saved.CpuDrivers==4
            &&PerformanceInvestigation.SampleAt(olderAt,source:path) is {CpuApps:null},"MONITOR-33 the per-second shares survive saving; older samples read back without them");
        var query=new PerformanceQuery(From:start.AddSeconds(-5),To:start.AddMinutes(10));
        var spikes=PerformanceInvestigation.Read(query,source:path).Events.Where(x=>x.Name=="Usage spike").OrderBy(x=>x.Time).ToArray();
        check(spikes.Length==2&&spikes[0].Details.Contains("fixture-compiler 41.2%, fixture-browser 28.9%")&&spikes[0].Details.EndsWith("measured in the same second")
            &&!spikes[1].Details.Contains("measured in the same second"),"MONITOR-33 a new spike names what ran in that same second; an older one keeps the snapshot estimate: "+string.Join(" | ",spikes.Select(x=>x.Details)));

        // MONITOR-34: the card's contents, with the app activity recorder's programs that ended around the spike.
        using(var db=ActivityRecorder.Open(activity,false))
        using(var command=db.CreateCommand())
        {
            long at=measuredAt.ToUnixTimeMilliseconds();
            command.CommandText="""
                CREATE TABLE meta(key TEXT PRIMARY KEY,value);
                CREATE TABLE processes(workload INTEGER NOT NULL,pid INTEGER NOT NULL,parent INTEGER NOT NULL,start INTEGER NOT NULL,exit INTEGER NOT NULL,path TEXT NOT NULL,cycles INTEGER NOT NULL,read INTEGER NOT NULL,write INTEGER NOT NULL,peak INTEGER NOT NULL,code INTEGER);
                INSERT INTO meta VALUES('tsc_mhz',1000);
                INSERT INTO processes VALUES(1,4321,1,$at-2000,$at+1000,'C:\Fixture\short-lived-tool.exe',1500000000,0,0,0,0);
                INSERT INTO processes VALUES(1,4322,1,$at-2000,$at+600000,'C:\Fixture\later-tool.exe',9000000000,0,0,0,0);
                """;
            command.Parameters.AddWithValue("$at",at);command.ExecuteNonQuery();
        }
        var detail=PerformanceInvestigation.Detail(query,spikes[0],source:path,activitySource:activity);
        string[] names=detail.Shares.Select(x=>x.Name).ToArray();
        check(names.SequenceEqual(["fixture-compiler","fixture-browser","Other processes","Drivers and interrupts","Not attributed"])&&detail.Shares[2].Value==4.9&&detail.Shares[4].Value==16
            &&detail.Shares.Skip(2).All(x=>x.Muted)&&detail.Note=="Measured over the same second as the total.","MONITOR-34 a spike's card lists the measured processes, the rest, drivers and what stays unattributed: "+string.Join(", ",detail.Shares.Select(x=>x.Name+" "+x.Value)));
        check(detail.Ended is [{Name:"short-lived-tool",Pid:4321} ended]&&ended.Note.StartsWith("Ran 3 s, used 1.5 s of CPU time")&&detail.EndedNote==null,"MONITOR-34 programs that ended around the spike come from the app activity recorder, read only: "+string.Join(", ",detail.Ended.Select(x=>x.Name+" "+x.Note)));
        var older=PerformanceInvestigation.Detail(query,spikes[1],source:path,activitySource:Path.Combine(root,"no-activity.sqlite"));
        check(older.Note.StartsWith("Recorded before per-second attribution")&&older.Shares.Any(x=>x.Name=="fixture-snapshot-app")&&older.Ended.Length==0&&older.EndedNote.Contains("Record app activity"),"MONITOR-34 older history says it shows the nearest snapshot, and how to list ended programs: "+older.Note+" / "+older.EndedNote);

        performance.SetHistorySourceForVerification(path);performance.SetActivitySourceForVerification(activity);
        performance.Select(PerformancePanel.Cpu);await performance.HistoryForVerification(0);
        await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
        var timeline=performance.TimelineForVerification;
        int group=Enumerable.Range(0,timeline.MarkerGroupsForVerification).FirstOrDefault(i=>timeline.MarkerGroupEventsForVerification(i).Any(x=>x.PeakAt==measuredAt||x.Time==measuredAt),-1);
        check(group>=0,"MONITOR-34 the spike is drawn as a numbered marker: "+timeline.MarkerGroupsForVerification+" groups");
        if(group>=0)
        {
            timeline.PressMarkerForVerification(group);await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
            check(!performance.MarkerOpenForVerification,"MONITOR-34 pressing a marker opens nothing until the button is released over it, so the card stays open after the click");
            timeline.OpenMarkersForVerification(group);await performance.MarkerReadyForVerification;
            await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
            string text=performance.MarkerTextForVerification;
            check(performance.MarkerTitleForVerification=="Usage spike · CPU 95%"&&performance.MarkerBarsForVerification==6&&text.Contains("fixture-compiler (process 1234) · 41.2%")&&text.Contains("Not attributed")&&text.Contains("short-lived-tool")&&text.Contains("Measured over the same second"),
                "MONITOR-34 a click on a marker opens its card with the processes as bars, instead of rerouting the table: "+performance.MarkerTitleForVerification+" / "+text.Replace("\n"," | "));
            check(performance.HistoryTextForVerification?.StartsWith("Recorded events")!=true,"MONITOR-34 opening the card leaves the analysis table as it was");
            await S1Verification.Snapshot(this,root,"marker-card");
            performance.MarkerShowInTableForVerification();await performance.InvestigationReadyForVerification;
            check(!performance.MarkerOpenForVerification&&performance.HistoryTextForVerification.StartsWith("Recorded events")&&performance.HistoryRowsForVerification>0,"MONITOR-34 Show in table closes the card and lists the marker in the table");
            performance.ResetInvestigationForVerification();await performance.InvestigationReadyForVerification;
        }

        // MONITOR-35: the ranges in between.
        var ranges=performance.RangesForVerification;
        check(ranges.Take(6).SequenceEqual(["5 minutes","15 minutes","1 hour","3 hours","8 hours","24 hours"])
            &&performance.RangeMinutesForVerification(0)==5&&performance.RangeMinutesForVerification(1)==15&&performance.RangeMinutesForVerification(2)==60&&performance.RangeMinutesForVerification(3)==180&&performance.RangeMinutesForVerification(4)==480&&performance.RangeMinutesForVerification(5)==1440,
            "MONITOR-35, MONITOR-46 the shared windows include 15 minutes, 3 hours and 8 hours between the older steps: "+string.Join(", ",ranges));
        await performance.HistoryForVerification(0);
        performance.SetHistorySourceForVerification(null);performance.SetActivitySourceForVerification(null);performance.LiveForVerification();performance.Select(-1);
    }
    // The sampler starts on first use; the live checks of the timeline need some of its app snapshots, as after the
    // sampled-history part of performance-analysis.
    static async Task WarmSampler178()
    {
        var monitor=PerformanceMonitor.Current;
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(){if(monitor.ProcessHistory().Count(x=>x.Apps.Length>0)>=3)ready.TrySetResult();}
        monitor.Changed+=Changed;try{Changed();await ready.Task;}finally{monitor.Changed-=Changed;}
    }
    // MONITOR-33: the real sampler measures every process over the same second as the total. Busy threads in this
    // process must show up under its own process ID, and the shares can never add up to more than the total.
    async Task VerifyCpuAttribution33(Action<bool,string> check)
    {
        var monitor=PerformanceMonitor.Current;var from=DateTimeOffset.UtcNow;
        using var stop=new CancellationTokenSource();
        int threads=Math.Clamp(Environment.ProcessorCount/2,1,4);
        var busy=Enumerable.Range(0,threads).Select(_=>Task.Run(()=>{double x=0;while(!stop.IsCancellationRequested)x+=Math.Sqrt(x+1);return x;})).ToArray();
        try
        {
            var seen=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Changed(){if(monitor.History().Count(x=>x.Time>from&&x.CpuApps!=null)>=3)seen.TrySetResult();}
            monitor.Changed+=Changed;try{Changed();await seen.Task;}finally{monitor.Changed-=Changed;}
        }
        finally{stop.Cancel();await Task.WhenAll(busy);}
        var samples=monitor.History().Where(x=>x.Time>from&&x.CpuApps!=null).ToArray();
        int self=Environment.ProcessId;
        check(samples.Any(x=>x.CpuApps.Any(a=>a.Pid==self&&a.Usage>=1))&&samples.All(x=>x.CpuApps.Length<=CpuTracker.Kept&&x.CpuApps.All(a=>a.Usage>=CpuTracker.Least)&&x.CpuProcesses<=x.Cpu+0.05&&x.CpuApps.Sum(a=>a.Usage)<=x.CpuProcesses+2),
            "MONITOR-33 the sampler names the busy process in the same second and its shares stay within the total: "+string.Join(" | ",samples.Select(x=>$"{x.Cpu:0.#}% = {x.CpuProcesses:0.#} processes + {x.CpuDrivers:0.#} drivers; "+string.Join(", ",x.CpuApps.Select(a=>(a.Pid==self?"self":"other")+" "+a.Usage)))));
    }
}
#endif
